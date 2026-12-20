using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.Themes.Fluent;
using HDev.UI.Controls;
using HDev.UI.Designer.Model;
using HDev.UI.Designer.Surface;

[assembly: AvaloniaTestApplication(typeof(HDev.UI.Designer.Tests.TestApp))]
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace HDev.UI.Designer.Tests;

public sealed class TestApp : Application
{
    public override void Initialize() => Styles.Add(new FluentTheme());

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<TestApp>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

public class SurfaceTests
{
    private const string CanvasView =
        "<UserControl xmlns=\"https://github.com/avaloniaui\"\n" +
        "             xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"\n" +
        "             xmlns:hdev=\"clr-namespace:HDev.UI.Controls;assembly=HDev.UI.Controls\"\n" +
        "             Width=\"600\" Height=\"400\">\n" +
        "    <Canvas>\n" +
        "        <hdev:HDevButton Text=\"OK\" Width=\"100\" Canvas.Left=\"40\" Canvas.Top=\"40\"/>\n" +
        "    </Canvas>\n" +
        "</UserControl>\n";

    private const string StackView =
        "<UserControl xmlns=\"https://github.com/avaloniaui\"\n" +
        "             xmlns:hdev=\"clr-namespace:HDev.UI.Controls;assembly=HDev.UI.Controls\"\n" +
        "             Width=\"400\" Height=\"300\">\n" +
        "    <StackPanel Spacing=\"8\" Margin=\"20\">\n" +
        "        <hdev:HDevButton Text=\"Un\"/>\n" +
        "        <hdev:HDevButton Text=\"Deux\"/>\n" +
        "        <hdev:HDevButton Text=\"Trois\"/>\n" +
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

        /// <summary>Point de la fenêtre au centre (ou décalé) d'un élément.</summary>
        public Point At(XElement element, double dx = 0, double dy = 0)
        {
            var r = Surface.RectOf(element)!.Value;
            return Surface.Overlay.TranslatePoint(new Point(r.Center.X + dx, r.Center.Y + dy), Window)!.Value;
        }

        public Point OverlayToWindow(Point p) => Surface.Overlay.TranslatePoint(p, Window)!.Value;

        public void Drag(Point from, Point to)
        {
            Window.MouseMove(from);
            Window.MouseDown(from, MouseButton.Left);
            var steps = 5;
            for (var i = 1; i <= steps; i++)
                Window.MouseMove(new Point(from.X + (to.X - from.X) * i / steps, from.Y + (to.Y - from.Y) * i / steps), RawInputModifiers.LeftMouseButton);
            Window.MouseUp(to, MouseButton.Left);
            Pump();
        }

        public void Click(Point p)
        {
            Window.MouseMove(p);
            Window.MouseDown(p, MouseButton.Left);
            Window.MouseUp(p, MouseButton.Left);
            Pump();
        }
    }

    private static XElement Canvas(DesignDocument d) => DesignDocument.ContentChildren(d.Root).Single();

    [AvaloniaFact]
    public void Materializer_builds_real_controls_and_skips_bindings()
    {
        var doc = DesignDocument.Parse(DesignDocumentTests.Sample);
        var view = new DesignMaterializer(new XamlTypeResolver()).Build(doc);
        var stack = DesignDocument.ContentChildren(DesignDocument.ContentChildren(doc.Root).Single()).ElementAt(1);
        var ok = DesignDocument.ContentChildren(stack).First();
        var button = Assert.IsType<HDevButton>(view.ControlOf(ok));
        Assert.Equal("OK", button.Text);
        Assert.Equal("Ok", button.Name);
        Assert.Equal(1, Grid.GetRow(view.ControlOf(stack)!));
        Assert.Empty(view.Diagnostics);
    }

    [AvaloniaFact]
    public void Unknown_types_become_placeholders_with_a_diagnostic()
    {
        var doc = DesignDocument.Parse("<StackPanel xmlns=\"https://github.com/avaloniaui\"><Inexistant Grid.Row=\"2\"/><TextBlock Text=\"ok\" Pouet=\"1\"/></StackPanel>");
        var view = new DesignMaterializer(new XamlTypeResolver()).Build(doc);
        var placeholder = Assert.IsType<UnknownElementPlaceholder>(view.ControlOf(DesignDocument.ContentChildren(doc.Root).First()));
        Assert.Equal(2, Grid.GetRow(placeholder)); // placé là où le fichier le met
        Assert.Equal(2, view.Diagnostics.Count);
        Assert.Equal(2, ((StackPanel)view.Root).Children.Count);
    }

    [AvaloniaFact]
    public void Application_files_say_they_are_not_views()
    {
        var doc = DesignDocument.Parse("<Application xmlns=\"https://github.com/avaloniaui\"><Application.Styles/></Application>");
        var view = new DesignMaterializer(new XamlTypeResolver()).Build(doc);
        Assert.IsType<UnknownElementPlaceholder>(view.Root);
        Assert.Contains("pas une vue", view.Diagnostics.Single().Message);
    }

    [AvaloniaFact]
    public void Window_roots_are_simulated_by_a_frame()
    {
        var doc = DesignDocument.Parse("<Window xmlns=\"https://github.com/avaloniaui\" Title=\"Clients\" Width=\"500\" Height=\"300\"><TextBlock Text=\"x\"/></Window>");
        var view = new DesignMaterializer(new XamlTypeResolver()).Build(doc);
        var frame = Assert.IsType<DesignWindowFrame>(view.Root);
        Assert.Equal("Clients", frame.Title);
        Assert.Equal(500, frame.Width);
        Assert.Equal(300 + DesignWindowFrame.TitleBarHeight, frame.Height); // Height = zone cliente
        Assert.IsType<TextBlock>(frame.Content);
    }

    [AvaloniaFact]
    public void Clicking_selects_the_deepest_control()
    {
        var rig = Rig.Open(CanvasView);
        var button = DesignDocument.ContentChildren(Canvas(rig.Doc)).Single();
        rig.Click(rig.At(button));
        Assert.Same(button, rig.Surface.SelectedElement);
        rig.Click(rig.At(Canvas(rig.Doc), 200, 120));
        Assert.Same(Canvas(rig.Doc), rig.Surface.SelectedElement);
    }

    [AvaloniaFact]
    public void Dragging_in_a_canvas_moves_by_the_snapped_delta_in_one_undo_step()
    {
        var rig = Rig.Open(CanvasView);
        var button = DesignDocument.ContentChildren(Canvas(rig.Doc)).Single();
        var from = rig.At(button);
        rig.Drag(from, new Point(from.X + 61, from.Y + 30));
        button = DesignDocument.ContentChildren(Canvas(rig.Doc)).Single();
        Assert.Equal("100", rig.Doc.GetAttribute(button, "Canvas.Left"));
        Assert.Equal("72", rig.Doc.GetAttribute(button, "Canvas.Top"));
        rig.Designer.Undo();
        Assert.Equal(CanvasView, rig.Doc.Serialize());
    }

    [AvaloniaFact]
    public void Resizing_from_the_right_handle_sets_the_width()
    {
        var rig = Rig.Open(CanvasView);
        var button = DesignDocument.ContentChildren(Canvas(rig.Doc)).Single();
        rig.Surface.SelectedElement = button;
        rig.Pump();
        var r = rig.Surface.RectOf(button)!.Value;
        var handle = rig.OverlayToWindow(new Point(r.Right, r.Center.Y));
        rig.Drag(handle, new Point(handle.X + 40, handle.Y));
        Assert.Equal("140", rig.Doc.GetAttribute(DesignDocument.ContentChildren(Canvas(rig.Doc)).Single(), "Width"));
    }

    [AvaloniaFact]
    public void An_armed_tool_is_placed_where_clicked()
    {
        var rig = Rig.Open(CanvasView);
        rig.Surface.ActiveTool = rig.Designer.Catalog.Find(typeof(HDevCheckBox));
        var canvasRect = rig.Surface.RectOf(Canvas(rig.Doc))!.Value;
        rig.Click(rig.OverlayToWindow(new Point(canvasRect.X + 200, canvasRect.Y + 120)));
        var added = DesignDocument.ContentChildren(Canvas(rig.Doc)).Last();
        Assert.Equal("HDevCheckBox", added.Name.LocalName);
        Assert.Equal("Case à cocher", rig.Doc.GetAttribute(added, "Label"));
        Assert.Equal("200", rig.Doc.GetAttribute(added, "Canvas.Left"));
        Assert.Equal("120", rig.Doc.GetAttribute(added, "Canvas.Top"));
        Assert.Same(added, rig.Surface.SelectedElement);
        Assert.Null(rig.Surface.ActiveTool);
    }

    [AvaloniaFact]
    public void Drawing_a_rectangle_with_a_tool_sizes_the_new_control()
    {
        var rig = Rig.Open(CanvasView);
        rig.Surface.ActiveTool = rig.Designer.Catalog.Find(typeof(HDevTextBox));
        var c = rig.Surface.RectOf(Canvas(rig.Doc))!.Value;
        rig.Drag(rig.OverlayToWindow(new Point(c.X + 100, c.Y + 200)), rig.OverlayToWindow(new Point(c.X + 340, c.Y + 232)));
        var added = DesignDocument.ContentChildren(Canvas(rig.Doc)).Last();
        Assert.Equal("240", rig.Doc.GetAttribute(added, "Width"));
        Assert.Equal("32", rig.Doc.GetAttribute(added, "Height"));
    }

    [AvaloniaFact]
    public void Dragging_in_a_stack_panel_reorders()
    {
        var rig = Rig.Open(StackView);
        var stack = DesignDocument.ContentChildren(rig.Doc.Root).Single();
        var buttons = DesignDocument.ContentChildren(stack).ToList();
        // « Trois » lâché sur la moitié haute de « Un » : il passe en tête
        rig.Drag(rig.At(buttons[2]), rig.At(buttons[0], 0, -6));
        Assert.Equal(new[] { "Trois", "Un", "Deux" },
            DesignDocument.ContentChildren(DesignDocument.ContentChildren(rig.Doc.Root).Single()).Select(e => e.Attribute("Text")!.Value));
    }

    [AvaloniaFact]
    public void Moving_out_of_a_canvas_drops_canvas_coordinates()
    {
        const string xaml =
            "<UserControl xmlns=\"https://github.com/avaloniaui\" Width=\"600\" Height=\"400\">\n" +
            "    <Grid ColumnDefinitions=\"*,*\">\n" +
            "        <Canvas>\n" +
            "            <TextBlock Text=\"Bonjour\" Canvas.Left=\"20\" Canvas.Top=\"20\"/>\n" +
            "        </Canvas>\n" +
            "        <StackPanel Grid.Column=\"1\"/>\n" +
            "    </Grid>\n" +
            "</UserControl>\n";
        var rig = Rig.Open(xaml);
        var grid = DesignDocument.ContentChildren(rig.Doc.Root).Single();
        var text = DesignDocument.ContentChildren(DesignDocument.ContentChildren(grid).First()).Single();
        var stack = DesignDocument.ContentChildren(grid).Last();
        rig.Drag(rig.At(text), rig.At(stack));
        stack = DesignDocument.ContentChildren(DesignDocument.ContentChildren(rig.Doc.Root).Single()).Last();
        var moved = DesignDocument.ContentChildren(stack).Single();
        Assert.Null(rig.Doc.GetAttribute(moved, "Canvas.Left"));
        Assert.Null(rig.Doc.GetAttribute(moved, "Canvas.Top"));
        Assert.Equal("Bonjour", rig.Doc.GetAttribute(moved, "Text"));
    }

    [AvaloniaFact]
    public void Keyboard_delete_duplicate_nudge()
    {
        var rig = Rig.Open(CanvasView);
        var button = DesignDocument.ContentChildren(Canvas(rig.Doc)).Single();
        rig.Click(rig.At(button));
        rig.Window.KeyPress(Key.Right, RawInputModifiers.Shift, PhysicalKey.ArrowRight, null);
        rig.Pump();
        button = DesignDocument.ContentChildren(Canvas(rig.Doc)).Single();
        Assert.Equal("50", rig.Doc.GetAttribute(button, "Canvas.Left"));
        rig.Window.KeyPress(Key.D, RawInputModifiers.Control, PhysicalKey.D, null);
        rig.Pump();
        Assert.Equal(2, DesignDocument.ContentChildren(Canvas(rig.Doc)).Count());
        rig.Window.KeyPress(Key.Delete, RawInputModifiers.None, PhysicalKey.Delete, null);
        rig.Pump();
        Assert.Single(DesignDocument.ContentChildren(Canvas(rig.Doc)));
    }

    [AvaloniaFact]
    public void Selection_survives_undo()
    {
        var rig = Rig.Open(StackView);
        var stack = DesignDocument.ContentChildren(rig.Doc.Root).Single();
        var second = DesignDocument.ContentChildren(stack).ElementAt(1);
        rig.Surface.SelectedElement = second;
        rig.Doc.SetAttribute(second, "Text", "Modifié");
        rig.Designer.Undo();
        rig.Pump();
        Assert.Equal("Deux", rig.Surface.SelectedElement!.Attribute("Text")!.Value);
    }

    [AvaloniaFact]
    public void Save_writes_the_file_and_reload_follows_external_edits()
    {
        var rig = Rig.Open(CanvasView);
        string? saved = null;
        rig.Designer.Saved += (_, p) => saved = p;
        var button = DesignDocument.ContentChildren(Canvas(rig.Doc)).Single();
        rig.Doc.SetAttribute(button, "Text", "Valider");
        Assert.True(rig.Designer.Save());
        Assert.Equal(rig.Designer.FilePath, saved);
        Assert.Contains("Text=\"Valider\"", File.ReadAllText(saved!));
        Assert.False(rig.Designer.IsDirty);

        File.WriteAllText(saved!, CanvasView.Replace("OK", "Externe"));
        Assert.True(rig.Designer.ReloadFromDisk());
        Assert.Contains("Externe", rig.Doc.Serialize());
        Assert.False(rig.Designer.ReloadFromDisk());
    }
}
