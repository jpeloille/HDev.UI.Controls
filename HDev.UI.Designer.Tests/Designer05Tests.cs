using System.Text.Json.Nodes;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using HDev.UI.Controls;
using HDev.UI.Designer.Embedding;
using HDev.UI.Designer.Model;
using HDev.UI.Designer.Surface;

namespace HDev.UI.Designer.Tests;

/// <summary>Un contrôle « du projet » pour l'essai de la boîte à outils (le projet, ici, c'est l'assemblage de tests).</summary>
public class SampleProjectCard : UserControl
{
}

/// <summary>v0.5 : texte sur place, sélection multiple, collections, contrôles du projet.</summary>
public class Designer05Tests
{
    private const string CanvasView =
        "<UserControl xmlns=\"https://github.com/avaloniaui\"\n" +
        "             xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"\n" +
        "             xmlns:hdev=\"clr-namespace:HDev.UI.Controls;assembly=HDev.UI.Controls\"\n" +
        "             Width=\"600\" Height=\"400\">\n" +
        "    <Canvas>\n" +
        "        <hdev:HDevButton Text=\"Un\" Width=\"100\" Canvas.Left=\"40\" Canvas.Top=\"40\"/>\n" +
        "        <hdev:HDevButton Text=\"Deux\" Width=\"140\" Canvas.Left=\"80\" Canvas.Top=\"120\"/>\n" +
        "        <TextBlock Canvas.Left=\"300\" Canvas.Top=\"40\">Bonjour</TextBlock>\n" +
        "    </Canvas>\n" +
        "</UserControl>\n";

    private const string TabsView =
        "<UserControl xmlns=\"https://github.com/avaloniaui\"\n" +
        "             xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"\n" +
        "             xmlns:hdev=\"clr-namespace:HDev.UI.Controls;assembly=HDev.UI.Controls\"\n" +
        "             Width=\"600\" Height=\"400\">\n" +
        "    <StackPanel>\n" +
        "        <hdev:HDevTabControl Width=\"360\" Height=\"220\"/>\n" +
        "        <hdev:HDevComboBox Width=\"200\"/>\n" +
        "    </StackPanel>\n" +
        "</UserControl>\n";

    private sealed class Rig
    {
        public required Window Window { get; init; }
        public required HDevViewDesigner Designer { get; init; }
        public HDevDesignSurface Surface => Designer.Surface;
        public DesignDocument Doc => Designer.Document;

        public static Rig Open(string xaml)
        {
            var path = Path.Combine(Path.GetTempPath(), $"hdev-designer-{Guid.NewGuid():N}.axaml");
            File.WriteAllText(path, xaml);
            var designer = new HDevViewDesigner();
            var window = new Window { Width = 1400, Height = 900, Content = designer };
            window.Show();
            designer.Open(path);
            var rig = new Rig { Window = window, Designer = designer };
            rig.Pump();
            return rig;
        }

        public void Pump()
        {
            for (var i = 0; i < 3; i++)
            {
                Dispatcher.UIThread.RunJobs();
                Window.UpdateLayout();
            }
        }

        public Point At(XElement element, double dx = 0, double dy = 0)
        {
            var r = Surface.RectOf(element)!.Value;
            return Surface.Overlay.TranslatePoint(new Point(r.Center.X + dx, r.Center.Y + dy), Window)!.Value;
        }

        public Point OverlayToWindow(Point p) => Surface.Overlay.TranslatePoint(p, Window)!.Value;

        public void Click(Point p, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            Window.MouseMove(p, modifiers);
            Window.MouseDown(p, MouseButton.Left, modifiers);
            Window.MouseUp(p, MouseButton.Left, modifiers);
            Pump();
        }

        public void Drag(Point from, Point to)
        {
            Window.MouseMove(from);
            Window.MouseDown(from, MouseButton.Left);
            for (var i = 1; i <= 5; i++)
                Window.MouseMove(new Point(from.X + (to.X - from.X) * i / 5, from.Y + (to.Y - from.Y) * i / 5), RawInputModifiers.LeftMouseButton);
            Window.MouseUp(to, MouseButton.Left);
            Pump();
        }

        public List<XElement> Children => DesignDocument.ContentChildren(DesignDocument.ContentChildren(Doc.Root).Single()).ToList();
    }

    // ═══════════════════════════════════════════════════════════════
    // SÉLECTION MULTIPLE
    // ═══════════════════════════════════════════════════════════════

    [AvaloniaFact]
    public void Ctrl_click_and_band_select_several_controls()
    {
        var rig = Rig.Open(CanvasView);
        var (un, deux, texte) = (rig.Children[0], rig.Children[1], rig.Children[2]);
        rig.Click(rig.At(un));
        rig.Click(rig.At(deux), RawInputModifiers.Control);
        Assert.Equal(new[] { un, deux }, rig.Surface.SelectedElements);
        Assert.Same(deux, rig.Surface.SelectedElement);

        // Ctrl+clic sur un élément déjà pris : il sort de la sélection
        rig.Click(rig.At(un), RawInputModifiers.Control);
        Assert.Equal(new[] { deux }, rig.Surface.SelectedElements);

        // Cadre tracé avec Maj depuis le coin du Canvas : les deux boutons, pas le texte
        var canvasRect = rig.Surface.RectOf(DesignDocument.ContentChildren(rig.Doc.Root).Single())!.Value;
        var from = rig.OverlayToWindow(canvasRect.TopLeft + new Vector(10, 10));
        var to = rig.OverlayToWindow(canvasRect.TopLeft + new Vector(260, 200));
        rig.Window.MouseMove(from, RawInputModifiers.Shift);
        rig.Window.MouseDown(from, MouseButton.Left, RawInputModifiers.Shift);
        rig.Window.MouseMove(to, RawInputModifiers.LeftMouseButton | RawInputModifiers.Shift);
        rig.Window.MouseUp(to, MouseButton.Left, RawInputModifiers.Shift);
        rig.Pump();
        Assert.Contains(un, rig.Surface.SelectedElements);
        Assert.Contains(deux, rig.Surface.SelectedElements);
        Assert.DoesNotContain(texte, rig.Surface.SelectedElements);
    }

    [AvaloniaFact]
    public void Align_same_size_delete_and_move_work_on_the_whole_selection()
    {
        var rig = Rig.Open(CanvasView);
        var (un, deux) = (rig.Children[0], rig.Children[1]);
        rig.Surface.SetSelection(new[] { deux, un }, un);
        rig.Pump();

        Assert.Equal(1, rig.Surface.Align(AlignMode.Left));
        Assert.Equal("40", rig.Doc.GetAttribute(rig.Children[1], "Canvas.Left"));
        rig.Pump();
        Assert.Equal(1, rig.Surface.MakeSameSize(width: true, height: false));
        Assert.Equal("100", rig.Doc.GetAttribute(rig.Children[1], "Width"));

        // Glisser l'un déplace les deux, en une seule annulation
        rig.Pump();
        var history = rig.Doc.History;
        var from = rig.At(rig.Children[0]);
        rig.Drag(from, new Point(from.X + 20, from.Y + 12));
        Assert.Equal("60", rig.Doc.GetAttribute(rig.Children[0], "Canvas.Left"));
        Assert.Equal("60", rig.Doc.GetAttribute(rig.Children[1], "Canvas.Left"));
        Assert.Equal("52", rig.Doc.GetAttribute(rig.Children[0], "Canvas.Top"));
        Assert.Equal("132", rig.Doc.GetAttribute(rig.Children[1], "Canvas.Top"));
        Assert.Equal(2, rig.Surface.SelectedElements.Count);
        rig.Designer.Undo();
        Assert.Equal("40", rig.Doc.GetAttribute(rig.Children[0], "Canvas.Left"));
        Assert.Equal("40", rig.Doc.GetAttribute(rig.Children[1], "Canvas.Left"));

        // Supprimer : les deux d'un coup
        rig.Surface.SetSelection(new[] { rig.Children[0], rig.Children[1] });
        rig.Surface.DeleteSelection();
        Assert.Single(rig.Children);
        rig.Designer.Undo();
        Assert.Equal(3, rig.Children.Count);
    }

    // ═══════════════════════════════════════════════════════════════
    // TEXTE SUR PLACE
    // ═══════════════════════════════════════════════════════════════

    [AvaloniaFact]
    public void Text_of_a_control_is_found_and_edited_in_place()
    {
        var rig = Rig.Open(CanvasView);
        var (un, texte) = (rig.Children[0], rig.Children[2]);
        Assert.Equal(("Text", "Un"), rig.Surface.TextOf(un));
        Assert.Equal(("#text", "Bonjour"), rig.Surface.TextOf(texte));
        Assert.Null(rig.Surface.TextOf(DesignDocument.ContentChildren(rig.Doc.Root).Single())); // Canvas

        // Double-clic : une zone de saisie s'ouvre sur le bouton ; Entrée écrit le texte
        var p = rig.At(un);
        rig.Window.MouseDown(p, MouseButton.Left);
        rig.Window.MouseUp(p, MouseButton.Left);
        rig.Window.MouseDown(p, MouseButton.Left);
        rig.Window.MouseUp(p, MouseButton.Left);
        rig.Pump();
        Assert.True(rig.Surface.IsEditingInline);
        var box = rig.Surface.GetVisualDescendants().OfType<TextBox>().Single();
        Assert.Equal("Un", box.Text);
        box.Text = "Valider";
        rig.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        rig.Pump();
        Assert.False(rig.Surface.IsEditingInline);
        Assert.Equal("Valider", rig.Doc.GetAttribute(rig.Children[0], "Text"));

        // Texte entre les balises
        rig.Surface.SetInlineText(rig.Children[2], "#text", "Au revoir");
        Assert.Contains(">Au revoir</TextBlock>", rig.Doc.Serialize());
    }

    // ═══════════════════════════════════════════════════════════════
    // COLLECTIONS
    // ═══════════════════════════════════════════════════════════════

    [AvaloniaFact]
    public void Collections_are_found_by_reflection()
    {
        var tabs = CollectionCatalog.Find(typeof(HDevTabControl), "Items")!;
        Assert.Contains(typeof(HDevTabPage), tabs.ItemTypes);
        Assert.False(tabs.TextItems);
        Assert.True(CollectionCatalog.Find(typeof(HDevComboBox), "Items")!.TextItems);
        var columns = CollectionCatalog.Find(typeof(HDev.UI.DataGrid.HDevDataGrid), "Columns")!;
        Assert.Contains(typeof(HDev.UI.DataGrid.Models.GridColumn), columns.ItemTypes);
        Assert.Empty(CollectionCatalog.For(typeof(StackPanel))); // Children : affaire de la surface
    }

    [AvaloniaFact]
    public void Collection_items_are_written_in_a_property_element_and_drawn()
    {
        var doc = DesignDocument.Parse(TabsView);
        var stack = DesignDocument.ContentChildren(doc.Root).Single();
        var tabs = DesignDocument.ContentChildren(stack).First();
        var resolver = new XamlTypeResolver();
        doc.InsertItem(tabs, "Items", resolver.XamlNameFor(typeof(HDevTabPage)), 0, new[] { new KeyValuePair<string, string?>("Header", "Général") });
        doc.InsertItem(tabs, "Items", resolver.XamlNameFor(typeof(HDevTabPage)), 1, new[] { new KeyValuePair<string, string?>("Header", "Adresse") });
        Assert.Contains(
            "        <hdev:HDevTabControl Width=\"360\" Height=\"220\">\n" +
            "            <hdev:HDevTabControl.Items>\n" +
            "                <hdev:HDevTabPage Header=\"Général\" />\n" +
            "                <hdev:HDevTabPage Header=\"Adresse\" />\n" +
            "            </hdev:HDevTabControl.Items>\n" +
            "        </hdev:HDevTabControl>\n", doc.Serialize());

        var combo = DesignDocument.ContentChildren(stack).Last();
        doc.InsertItem(combo, "Items", CollectionCatalog.StringElement, 0, text: "Paris");
        Assert.Contains("<x:String>Paris</x:String>", doc.Serialize());

        var view = new DesignMaterializer(resolver).Build(doc);
        var liveTabs = (HDevTabControl)view.ControlOf(tabs)!;
        Assert.Equal(new[] { "Général", "Adresse" }, liveTabs.Items.Select(p => p.Header));
        Assert.Equal(new object[] { "Paris" }, ((HDevComboBox)view.ControlOf(combo)!).Items.ToArray());
        Assert.Empty(view.Diagnostics);

        // Déplacer puis retirer : l'élément de propriété vidé disparaît
        var items = DesignDocument.CollectionItems(tabs, "Items");
        doc.MoveItem(items[1], 0);
        Assert.Equal("Adresse", CollectionCatalog.Label(DesignDocument.CollectionItems(tabs, "Items")[0]));
        foreach (var item in DesignDocument.CollectionItems(tabs, "Items")) doc.RemoveItem(item);
        Assert.Contains("<hdev:HDevTabControl Width=\"360\" Height=\"220\"/>", doc.Serialize());
    }

    // ═══════════════════════════════════════════════════════════════
    // MODE INTÉGRÉ (RIDER)
    // ═══════════════════════════════════════════════════════════════

    private sealed class EmbedRig
    {
        public readonly List<JsonObject> Sent = new();
        public Window Window = null!;
        public EmbedSession Session = null!;
        public DesignDocument Doc => Session.Document!;

        public static EmbedRig Open(string text, string path = "/tmp/Vue.axaml")
        {
            var rig = new EmbedRig();
            rig.Window = new Window { Width = 900, Height = 600 };
            rig.Session = new EmbedSession(rig.Window, new XamlTypeResolver(), ControlCatalog.CreateDefault(),
                json => rig.Sent.Add((JsonObject)JsonNode.Parse(json.ToJsonString())!), (_, _, _, _, _) => { });
            rig.Window.Show();
            rig.Send(new JsonObject { ["type"] = "open", ["path"] = path, ["text"] = text, ["width"] = 900, ["height"] = 600 });
            return rig;
        }

        public void Send(JsonObject message)
        {
            Session.Handle((JsonObject)JsonNode.Parse(message.ToJsonString())!);
            for (var i = 0; i < 3; i++)
            {
                Dispatcher.UIThread.RunJobs();
                Window.UpdateLayout();
            }
        }

        public JsonObject Last(string type) => Sent.Last(m => (string?)m["type"] == type);
    }

    [AvaloniaFact]
    public void Embedded_collection_editor_adds_edits_moves_and_removes()
    {
        var rig = EmbedRig.Open(TabsView);
        rig.Send(new JsonObject { ["type"] = "select", ["path"] = new JsonArray(0, 0) });
        var collections = rig.Last("state")["collections"]!.AsArray();
        var items = collections.Single(c => (string?)c!["name"] == "Items")!;
        Assert.Contains(items["itemTypes"]!.AsArray(), t => (string?)t!["name"] == "HDevTabPage");

        rig.Send(new JsonObject { ["type"] = "collectionAdd", ["collection"] = "Items" });
        rig.Send(new JsonObject { ["type"] = "collectionAdd", ["collection"] = "Items" });
        var state = rig.Last("state");
        Assert.Equal(2, state["collections"]![0]!["items"]!.AsArray().Count);
        var active = state["collectionItem"]!;
        Assert.Equal(1, (int)active["index"]!);
        Assert.Contains(active["properties"]!.AsArray(), p => (string?)p!["name"] == "Header" && (string?)p["value"] == "Élément 2");

        rig.Send(new JsonObject { ["type"] = "collectionSet", ["collection"] = "Items", ["index"] = 1, ["name"] = "Header", ["value"] = "Adresse" });
        rig.Send(new JsonObject { ["type"] = "collectionMove", ["collection"] = "Items", ["index"] = 1, ["to"] = 0 });
        Assert.Contains("<hdev:HDevTabPage Header=\"Adresse\" />\n                <hdev:HDevTabPage Header=\"Élément 1\" />", (string?)rig.Last("text")["text"]);
        Assert.Equal(0, (int)rig.Last("state")["collectionItem"]!["index"]!);

        rig.Send(new JsonObject { ["type"] = "collectionRemove", ["collection"] = "Items", ["index"] = 0 });
        rig.Send(new JsonObject { ["type"] = "collectionRemove", ["collection"] = "Items", ["index"] = 0 });
        Assert.Equal(TabsView, (string?)rig.Last("text")["text"]);

        // Liste déroulante : des textes
        rig.Send(new JsonObject { ["type"] = "select", ["path"] = new JsonArray(0, 1) });
        rig.Send(new JsonObject { ["type"] = "collectionAdd", ["collection"] = "Items" });
        rig.Send(new JsonObject { ["type"] = "collectionSet", ["collection"] = "Items", ["index"] = 0, ["name"] = "#text", ["value"] = "Nouméa" });
        Assert.Contains("<x:String>Nouméa</x:String>", (string?)rig.Last("text")["text"]);
    }

    [AvaloniaFact]
    public void Embedded_inline_edit_and_multi_selection()
    {
        var rig = EmbedRig.Open(CanvasView);
        rig.Send(new JsonObject { ["type"] = "select", ["path"] = new JsonArray(0, 1) });
        Assert.True((bool)rig.Last("state")["canEditText"]!);

        // F2 dans Rider : l'hôte dit où ouvrir la saisie et avec quel texte
        rig.Send(new JsonObject { ["type"] = "editText" });
        var edit = rig.Last("inlineEdit");
        Assert.Equal(("Text", "Deux"), ((string?)edit["property"], (string?)edit["value"]));
        Assert.True((double)edit["width"]! >= 139 && (double)edit["x"]! > 0);
        rig.Send(new JsonObject { ["type"] = "inlineText", ["path"] = edit["path"]!.DeepClone(), ["property"] = "Text", ["value"] = "Annuler" });
        Assert.Contains("Text=\"Annuler\"", (string?)rig.Last("text")["text"]);

        // Double-clic en coordonnées : le contrôle sous la souris
        var r = rig.Session.Surface.RectOf(DesignDocument.ContentChildren(DesignDocument.ContentChildren(rig.Doc.Root).Single()).First())!.Value;
        var p = rig.Session.Surface.Overlay.TranslatePoint(r.Center, rig.Window)!.Value;
        rig.Send(new JsonObject { ["type"] = "editText", ["x"] = p.X, ["y"] = p.Y });
        Assert.Equal("Un", (string?)rig.Last("inlineEdit")["value"]);

        // Sélection multiple venue de la structure, propriété posée sur tous
        rig.Send(new JsonObject { ["type"] = "selectMany", ["paths"] = new JsonArray(new JsonArray(0, 0), new JsonArray(0, 1)), ["primary"] = new JsonArray(0, 1) });
        Assert.Equal(2, (int)rig.Last("state")["selectionCount"]!);
        rig.Send(new JsonObject { ["type"] = "set", ["name"] = "Height", ["value"] = "36" });
        var text = (string?)rig.Last("text")["text"];
        Assert.Equal(2, text!.Split("Height=\"36\"").Length - 1);
        rig.Send(new JsonObject { ["type"] = "command", ["name"] = "undo" });
        Assert.DoesNotContain("Height=\"36\"", rig.Doc.Serialize());
        Assert.Equal(2, (int)rig.Last("state")["selectionCount"]!);

        rig.Send(new JsonObject { ["type"] = "command", ["name"] = "align", ["value"] = "Top" });
        Assert.Equal(2, rig.Doc.Serialize().Split("Canvas.Top=\"120\"").Length - 1);
        rig.Send(new JsonObject { ["type"] = "command", ["name"] = "selectAll" });
        Assert.Equal(3, (int)rig.Last("state")["selectionCount"]!);
    }

    [AvaloniaFact]
    public void Project_controls_join_the_toolbox_but_not_the_view_itself()
    {
        // Un « projet » dont l'assemblage est celui des tests (déjà chargé)
        var dir = Path.Combine(Path.GetTempPath(), "hdev-projet-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, "Views"));
        File.WriteAllText(Path.Combine(dir, "Demo.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><AssemblyName>HDev.UI.Designer.Tests</AssemblyName></PropertyGroup></Project>");
        Assert.Equal("HDev.UI.Designer.Tests", ProjectControls.AssemblyNameOf(Path.Combine(dir, "Demo.csproj")));

        var view = CanvasView.Replace("Width=\"600\"", "x:Class=\"HDev.UI.Designer.Tests.SampleProjectCard\" Width=\"600\"");
        var rig = EmbedRig.Open(view, Path.Combine(dir, "Views", "Vue.axaml"));
        // La vue ouverte (x:Class) ne se propose pas à elle-même
        Assert.DoesNotContain(rig.Last("catalog")["items"]!.AsArray(), i => (string?)i!["id"] == typeof(SampleProjectCard).FullName);

        var other = EmbedRig.Open(CanvasView, Path.Combine(dir, "Views", "Autre.axaml"));
        Assert.Contains(other.Last("catalog")["items"]!.AsArray(),
            i => (string?)i!["id"] == typeof(SampleProjectCard).FullName && (string?)i["category"] == "Projet · HDev.UI.Designer.Tests");
    }
}
