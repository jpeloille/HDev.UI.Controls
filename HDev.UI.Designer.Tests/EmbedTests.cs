using System.Buffers.Binary;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using HDev.UI.Designer.Embedding;
using HDev.UI.Designer.Model;

namespace HDev.UI.Designer.Tests;

/// <summary>Le mode intégré à Rider : messages JSON reçus, état et texte renvoyés, bandes d'image.</summary>
public class EmbedTests
{
    private const string View =
        "<UserControl xmlns=\"https://github.com/avaloniaui\"\n" +
        "             xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"\n" +
        "             xmlns:hdev=\"clr-namespace:HDev.UI.Controls;assembly=HDev.UI.Controls\"\n" +
        "             Width=\"400\" Height=\"300\">\n" +
        "    <StackPanel Spacing=\"8\" Margin=\"20\">\n" +
        "        <hdev:HDevTextBox x:Name=\"NameBox\" Placeholder=\"Nom\"/>\n" +
        "        <hdev:HDevCheckBox Label=\"Actif\"/>\n" +
        "    </StackPanel>\n" +
        "</UserControl>\n";

    private sealed class Rig
    {
        public readonly List<JsonObject> Sent = new();
        public readonly List<(int Width, int Height, int First, int Rows, int Bytes)> Frames = new();
        public Window Window = null!;
        public EmbedSession Session = null!;

        public static Rig Open(string text = View)
        {
            var rig = new Rig();
            rig.Window = new Window { Width = 900, Height = 600 };
            rig.Session = new EmbedSession(rig.Window, new XamlTypeResolver(), ControlCatalog.CreateDefault(),
                json => rig.Sent.Add((JsonObject)JsonNode.Parse(json.ToJsonString())!),
                (w, h, first, rows, pixels) => rig.Frames.Add((w, h, first, rows, pixels.Length)));
            rig.Window.Show();
            rig.Send(new JsonObject { ["type"] = "open", ["path"] = "/tmp/Vue.axaml", ["text"] = text, ["width"] = 900, ["height"] = 600 });
            return rig;
        }

        /// <summary>Comme sur la socket : le message passe par du texte JSON.</summary>
        public void Send(JsonObject message)
        {
            Session.Handle((JsonObject)JsonNode.Parse(message.ToJsonString())!);
            Pump();
        }

        public void Pump()
        {
            for (var i = 0; i < 3; i++)
            {
                Dispatcher.UIThread.RunJobs();
                Window.UpdateLayout();
            }
        }

        public JsonObject Last(string type) => Sent.Last(m => (string?)m["type"] == type);
        public int Count(string type) => Sent.Count(m => (string?)m["type"] == type);
        public DesignDocument Doc => Session.Document!;

        public JsonObject Point(int[] path, double dx = 0, double dy = 0)
        {
            var element = Doc.FindByPath(path)!;
            var r = Session.Surface.RectOf(element)!.Value;
            var p = Session.Surface.Overlay.TranslatePoint(new Point(r.Center.X + dx, r.Center.Y + dy), Window)!.Value;
            return new JsonObject { ["x"] = p.X, ["y"] = p.Y };
        }
    }

    [AvaloniaFact]
    public void Open_sends_the_catalog_and_the_outline_without_touching_the_text()
    {
        var rig = Rig.Open();
        var catalog = rig.Last("catalog")["items"]!.AsArray();
        Assert.Contains(catalog, i => (string?)i!["name"] == "Liste déroulante" && ((string?)i["glyph"])!.StartsWith('M'));

        var outline = rig.Last("state")["outline"]!;
        Assert.Equal("UserControl", (string?)outline["type"]);
        var stack = outline["children"]![0]!;
        Assert.Equal("NameBox", (string?)stack["children"]![0]!["name"]);
        Assert.Equal("[0,0]", stack["children"]![0]!["path"]!.ToJsonString());
        Assert.Equal(0, rig.Count("text")); // l'ouverture n'écrit rien dans l'éditeur
        Assert.Equal(View, rig.Doc.Serialize());
    }

    [AvaloniaFact]
    public void Selecting_sends_the_properties_and_the_chain()
    {
        var rig = Rig.Open();
        rig.Send(new JsonObject { ["type"] = "select", ["path"] = new JsonArray(0, 0) });
        var state = rig.Last("state");
        Assert.Equal("HDevTextBox", (string?)state["selectionType"]);
        Assert.Equal("NameBox", (string?)state["selectionName"]);
        Assert.Equal(new[] { "UserControl", "StackPanel", "HDevTextBox" },
            state["chain"]!.AsArray().Select(c => (string?)c!["name"]));
        var props = state["properties"]!.AsArray();
        var placeholder = props.Single(p => (string?)p!["name"] == "Placeholder")!;
        Assert.Equal("Nom", (string?)placeholder["value"]);
        Assert.Equal("text", (string?)placeholder["kind"]);
        Assert.Equal("bool", (string?)props.Single(p => (string?)p!["name"] == "IsReadOnly")!["kind"]);
        var align = props.Single(p => (string?)p!["name"] == "HorizontalAlignment")!;
        Assert.Equal("enum", (string?)align["kind"]);
        Assert.Contains("Stretch", align["options"]!.AsArray().Select(o => (string?)o));
        Assert.Contains(props, p => (string?)p!["name"] == "x:Name" && (string?)p["value"] == "NameBox");
        Assert.NotNull((string?)state["geometry"]);
    }

    [AvaloniaFact]
    public void Setting_a_property_sends_the_new_text_and_bad_values_come_back_as_errors()
    {
        var rig = Rig.Open();
        rig.Send(new JsonObject { ["type"] = "select", ["path"] = new JsonArray(0, 0) });
        rig.Send(new JsonObject { ["type"] = "set", ["name"] = "Placeholder", ["value"] = "Nom de famille" });
        var text = (string?)rig.Last("text")["text"];
        Assert.Contains("Placeholder=\"Nom de famille\"", text);
        Assert.Equal(View.Replace("Placeholder=\"Nom\"", "Placeholder=\"Nom de famille\""), text);

        var texts = rig.Count("text");
        rig.Send(new JsonObject { ["type"] = "set", ["name"] = "MaxLength", ["value"] = "beaucoup" });
        Assert.Equal("MaxLength", (string?)rig.Last("propertyError")["name"]);
        Assert.Equal(texts, rig.Count("text")); // rien d'écrit

        rig.Send(new JsonObject { ["type"] = "set", ["name"] = "Placeholder", ["value"] = null });
        Assert.DoesNotContain("Placeholder", (string?)rig.Last("text")["text"]);
    }

    [AvaloniaFact]
    public void Text_typed_in_Rider_updates_the_surface_without_echo()
    {
        var rig = Rig.Open();
        var edited = View.Replace("<hdev:HDevCheckBox Label=\"Actif\"/>", "<hdev:HDevCheckBox Label=\"Actif\"/>\n        <hdev:HDevButton Text=\"OK\"/>");
        rig.Send(new JsonObject { ["type"] = "text", ["text"] = edited });
        Assert.Equal(0, rig.Count("text"));
        Assert.Equal(3, rig.Last("state")["outline"]!["children"]![0]!["children"]!.AsArray().Count);

        rig.Send(new JsonObject { ["type"] = "text", ["text"] = "<UserControl" });
        Assert.NotNull((string?)rig.Last("parseError")["message"]);
        Assert.Equal(edited, rig.Doc.Serialize()); // la surface garde la dernière version valide
    }

    [AvaloniaFact]
    public void Mouse_and_keys_drive_the_surface()
    {
        var rig = Rig.Open();
        var p = rig.Point(new[] { 0, 1 });
        rig.Send(new JsonObject { ["type"] = "mouse", ["kind"] = "move", ["x"] = (double)p["x"]!, ["y"] = (double)p["y"]! });
        rig.Send(new JsonObject { ["type"] = "mouse", ["kind"] = "down", ["x"] = (double)p["x"]!, ["y"] = (double)p["y"]!, ["button"] = "left" });
        rig.Send(new JsonObject { ["type"] = "mouse", ["kind"] = "up", ["x"] = (double)p["x"]!, ["y"] = (double)p["y"]!, ["button"] = "left" });
        Assert.Equal("HDevCheckBox", (string?)rig.Last("state")["selectionType"]);

        rig.Send(new JsonObject { ["type"] = "key", ["key"] = "Delete" });
        Assert.DoesNotContain("HDevCheckBox", (string?)rig.Last("text")["text"]);

        rig.Send(new JsonObject { ["type"] = "command", ["name"] = "undo" });
        Assert.Equal(View, (string?)rig.Last("text")["text"]);
    }

    [AvaloniaFact]
    public void A_tile_dragged_from_Rider_lands_where_it_is_dropped()
    {
        var rig = Rig.Open();
        var p = rig.Point(new[] { 0, 1 }, dy: -6); // haut de la case à cocher : avant elle
        var drop = new JsonObject
        {
            ["type"] = "drop", ["item"] = "HDev.UI.Controls.HDevComboBox",
            ["x"] = (double)p["x"]!, ["y"] = (double)p["y"]!, ["commit"] = false,
        };
        rig.Send(drop);
        Assert.Equal("Déposer « Liste déroulante » · StackPanel, position 2", rig.Session.Surface.Overlay.DropLabel ?? RenderLabel(rig));

        drop["commit"] = true;
        rig.Send(drop);
        var children = rig.Last("state")["outline"]!["children"]![0]!["children"]!.AsArray();
        Assert.Equal(new[] { "HDevTextBox", "HDevComboBox", "HDevCheckBox" }, children.Select(c => (string?)c!["type"]));
        Assert.Contains("<hdev:HDevComboBox", (string?)rig.Last("text")["text"]);
    }

    private static string? RenderLabel(Rig rig)
    {
        rig.Session.RenderFrame(); // l'étiquette est calculée au rendu
        return rig.Session.Surface.Overlay.DropLabel;
    }

    [AvaloniaFact]
    public void Double_click_in_the_toolbox_inserts_into_the_selection()
    {
        var rig = Rig.Open();
        rig.Send(new JsonObject { ["type"] = "select", ["path"] = new JsonArray(0, 1) });
        rig.Send(new JsonObject { ["type"] = "insert", ["item"] = "HDev.UI.Controls.HDevButton" });
        var children = rig.Last("state")["outline"]!["children"]![0]!["children"]!.AsArray();
        Assert.Equal("HDevButton", (string?)children[^1]!["type"]);
        Assert.Equal("[0,2]", rig.Last("state")["selection"]!.ToJsonString());
    }

    [AvaloniaFact]
    public void Frames_send_only_the_rows_that_changed()
    {
        var rig = Rig.Open();
        Assert.True(rig.Session.RenderFrame());
        var full = rig.Frames.Last();
        Assert.Equal((900, 600, 0, 600), (full.Width, full.Height, full.First, full.Rows));
        Assert.Equal(900 * 600 * 4, full.Bytes);

        Assert.False(rig.Session.RenderFrame()); // rien n'a bougé : rien n'est envoyé

        // La minuterie de rendu peut avoir déjà envoyé la bande pendant le pompage : on compte les images
        var before = rig.Frames.Count;
        rig.Send(new JsonObject { ["type"] = "select", ["path"] = new JsonArray(0, 1) });
        rig.Session.RenderFrame();
        Assert.True(rig.Frames.Count > before);
        var band = rig.Frames.Last();
        Assert.True(band.Rows < 600, $"bande de {band.Rows} lignes");
        Assert.True(band.First > 0);

        rig.Send(new JsonObject { ["type"] = "resize", ["width"] = 700, ["height"] = 500 });
        rig.Session.RenderFrame();
        Assert.Equal((700, 500, 0, 500), (rig.Frames.Last().Width, rig.Frames.Last().Height, rig.Frames.Last().First, rig.Frames.Last().Rows));
    }

    [AvaloniaFact]
    public void Protocol_frames_are_big_endian_and_round_trip()
    {
        using var stream = new MemoryStream();
        EmbedProtocol.WriteJson(stream, new JsonObject { ["type"] = "select", ["path"] = new JsonArray(1, 2) });
        EmbedProtocol.WriteFrame(stream, 2, 1, 0, 1, new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 });
        var bytes = stream.ToArray();
        Assert.Equal(EmbedProtocol.Json, bytes[0]);
        var jsonLength = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(1));
        Assert.Equal(EmbedProtocol.Frame, bytes[5 + jsonLength]);
        Assert.Equal(16 + 8, BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(6 + jsonLength)));

        stream.Position = 0;
        var back = EmbedProtocol.ReadJson(stream)!;
        Assert.Equal("[1,2]", back["path"]!.ToJsonString());
        Assert.Equal("ignored", (string?)EmbedProtocol.ReadJson(stream)!["type"]);
        Assert.Null(EmbedProtocol.ReadJson(stream));
    }
}
