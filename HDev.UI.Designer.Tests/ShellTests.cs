using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using HDev.UI.Controls;
using HDev.UI.Designer.Model;
using HDev.UI.Designer.Shell;

namespace HDev.UI.Designer.Tests;

/// <summary>L'habillage du designer : boîte à outils en tuiles, modes d'affichage, zoom, fil d'Ariane, inspecteur.</summary>
public class ShellTests
{
    private const string FormView =
        "<UserControl xmlns=\"https://github.com/avaloniaui\"\n" +
        "             xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"\n" +
        "             xmlns:hdev=\"clr-namespace:HDev.UI.Controls;assembly=HDev.UI.Controls\"\n" +
        "             Width=\"500\" Height=\"360\">\n" +
        "    <StackPanel Spacing=\"8\" Margin=\"20\">\n" +
        "        <hdev:HDevTextBox x:Name=\"NameBox\" Placeholder=\"Nom\"/>\n" +
        "        <hdev:HDevTextBox x:Name=\"FirstNameBox\" Placeholder=\"Prénom\"/>\n" +
        "        <hdev:HDevCheckBox Label=\"Client actif\"/>\n" +
        "    </StackPanel>\n" +
        "</UserControl>\n";

    private sealed class Rig
    {
        public required Window Window { get; init; }
        public required HDevViewDesigner Designer { get; init; }
        public DesignDocument Doc => Designer.Document;
        public XElement Stack => DesignDocument.ContentChildren(Doc.Root).Single();
        public XElement Child(int i) => DesignDocument.ContentChildren(Stack).ElementAt(i);

        public static Rig Open(string xaml = FormView)
        {
            var path = Path.Combine(Path.GetTempPath(), $"hdev-shell-{Guid.NewGuid():N}.axaml");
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

        public Point Tile(ToolboxItem item)
        {
            var tiles = Designer.Toolbox.Tiles;
            var r = tiles.TileRect(item) ?? throw new InvalidOperationException($"tuile {item} absente");
            return tiles.TranslatePoint(r.Center, Window)!.Value;
        }

        public ToolboxItem Item(string name) => Designer.Catalog.Items.Single(i => i.DisplayName == name);
    }

    [AvaloniaFact]
    public void Toolbox_search_keeps_matching_tiles_only()
    {
        var rig = Rig.Open();
        var tiles = rig.Designer.Toolbox.Tiles;
        rig.Designer.Toolbox.Search.Text = "date";
        rig.Pump();
        Assert.Equal(new[] { "Date" }, tiles.MatchingItems().Select(i => i.DisplayName));
        Assert.NotNull(tiles.TileRect(rig.Item("Date")));
        Assert.Null(tiles.TileRect(rig.Item("Grid")));
        Assert.Null(tiles.HeaderRect("Conteneurs")); // rubrique sans résultat : masquée

        // Le nom du type compte aussi
        rig.Designer.Toolbox.Search.Text = "HDevSpin";
        rig.Pump();
        Assert.Equal(new[] { "Numérique" }, tiles.MatchingItems().Select(i => i.DisplayName));
    }

    [AvaloniaFact]
    public void Clicking_a_category_header_folds_its_tiles()
    {
        var rig = Rig.Open();
        var tiles = rig.Designer.Toolbox.Tiles;
        var header = tiles.HeaderRect("Conteneurs")!.Value;
        var p = tiles.TranslatePoint(header.Center, rig.Window)!.Value;
        rig.Window.MouseDown(p, MouseButton.Left);
        rig.Window.MouseUp(p, MouseButton.Left);
        rig.Pump();
        Assert.True(tiles.IsCollapsed("Conteneurs"));
        Assert.Null(tiles.TileRect(rig.Item("Grid")));
        Assert.NotNull(tiles.TileRect(rig.Item("Date")));
    }

    [AvaloniaFact]
    public void Clicking_a_tile_arms_the_tool_and_double_clicking_inserts_it()
    {
        var rig = Rig.Open();
        var p = rig.Tile(rig.Item("Bouton"));
        rig.Window.MouseDown(p, MouseButton.Left);
        rig.Window.MouseUp(p, MouseButton.Left);
        rig.Pump();
        Assert.Equal("Bouton", rig.Designer.Surface.ActiveTool?.DisplayName);

        // Second clic rapproché : double-clic, le bouton va dans le conteneur de la sélection
        rig.Designer.Surface.SelectedElement = rig.Child(2);
        rig.Window.MouseDown(p, MouseButton.Left);
        rig.Window.MouseUp(p, MouseButton.Left);
        rig.Pump();
        Assert.Equal("HDevButton", DesignDocument.ContentChildren(rig.Stack).Last().Name.LocalName);
        Assert.Null(rig.Designer.Surface.ActiveTool);
        Assert.Null(rig.Designer.Toolbox.Tiles.SelectedItem);
    }

    [AvaloniaFact]
    public void Dragging_a_tile_onto_the_view_drops_it_between_the_fields()
    {
        var rig = Rig.Open();
        var surface = rig.Designer.Surface;
        var start = rig.Tile(rig.Item("Liste déroulante"));
        // Entre « Prénom » et la case à cocher : juste au-dessus du milieu de la case
        var checkRect = surface.RectOf(rig.Child(2))!.Value;
        var target = surface.Overlay.TranslatePoint(new Point(checkRect.Center.X, checkRect.Top + 2), rig.Window)!.Value;

        rig.Window.MouseMove(start);
        rig.Window.MouseDown(start, MouseButton.Left);
        for (var i = 1; i <= 6; i++)
            rig.Window.MouseMove(new Point(start.X + (target.X - start.X) * i / 6, start.Y + (target.Y - start.Y) * i / 6), RawInputModifiers.LeftMouseButton);
        rig.Pump();
        Assert.Equal("Déposer « Liste déroulante » · StackPanel, position 3", surface.Overlay.DropLabel);

        rig.Window.MouseUp(target, MouseButton.Left);
        rig.Pump();
        var children = DesignDocument.ContentChildren(rig.Stack).Select(e => e.Name.LocalName).ToList();
        Assert.Equal(new[] { "HDevTextBox", "HDevTextBox", "HDevComboBox", "HDevCheckBox" }, children);
        Assert.Equal(rig.Child(2), surface.SelectedElement);
        Assert.Null(surface.ActiveTool); // le glisser ne laisse pas d'outil armé
    }

    [AvaloniaFact]
    public void Dropping_a_tile_outside_the_view_changes_nothing()
    {
        var rig = Rig.Open();
        var before = rig.Doc.Serialize();
        var start = rig.Tile(rig.Item("Bouton"));
        var outside = new Point(start.X + 20, start.Y + 30); // toujours dans la boîte à outils
        rig.Window.MouseDown(start, MouseButton.Left);
        rig.Window.MouseMove(outside, RawInputModifiers.LeftMouseButton);
        rig.Window.MouseUp(outside, MouseButton.Left);
        rig.Pump();
        Assert.Equal(before, rig.Doc.Serialize());
        Assert.Null(rig.Designer.Surface.Overlay.DropLabel);
    }

    [AvaloniaFact]
    public void An_armed_tool_shows_its_drop_point_before_the_click()
    {
        var rig = Rig.Open();
        var surface = rig.Designer.Surface;
        surface.ActiveTool = rig.Item("Case à cocher");
        var first = surface.RectOf(rig.Child(0))!.Value;
        rig.Window.MouseMove(surface.Overlay.TranslatePoint(new Point(first.Center.X, first.Top + 2), rig.Window)!.Value);
        rig.Pump();
        Assert.Equal("Déposer « Case à cocher » · StackPanel, position 1", surface.Overlay.DropLabel);
    }

    [AvaloniaFact]
    public void Split_view_follows_the_surface_and_takes_typed_xaml()
    {
        var rig = Rig.Open();
        rig.Designer.ViewMode = DesignerViewMode.Split;
        rig.Pump();
        Assert.True(rig.Designer.XamlEditor.IsVisible);
        Assert.True(rig.Designer.Surface.IsVisible);
        Assert.Equal(rig.Doc.Serialize(), rig.Designer.XamlEditor.Text);

        // Une modification sur la surface arrive dans le XAML
        rig.Designer.Surface.SelectedElement = rig.Child(0);
        rig.Designer.Surface.DeleteSelection();
        rig.Pump();
        Assert.DoesNotContain("\"NameBox\"", rig.Designer.XamlEditor.Text);

        // Du XAML tapé revient sur la surface en quittant le mode
        rig.Designer.XamlEditor.Text = rig.Designer.XamlEditor.Text!.Replace("Prénom", "Surnom");
        rig.Designer.ViewMode = DesignerViewMode.Design;
        rig.Pump();
        Assert.Equal("Surnom", rig.Doc.GetAttribute(rig.Child(0), "Placeholder"));
        Assert.False(rig.Designer.XamlEditor.IsVisible);
    }

    [AvaloniaFact]
    public void Invalid_xaml_keeps_the_editor_open()
    {
        var rig = Rig.Open();
        rig.Designer.ViewMode = DesignerViewMode.Xaml;
        rig.Pump();
        Assert.False(rig.Designer.Surface.IsVisible);
        rig.Designer.XamlEditor.Text = "<UserControl";
        rig.Designer.ViewMode = DesignerViewMode.Design;
        rig.Pump();
        Assert.Equal(DesignerViewMode.Xaml, rig.Designer.ViewMode);
        Assert.Equal(DesignerViewMode.Xaml, rig.Designer.DocumentBar.Mode);
        Assert.True(rig.Designer.XamlEditor.IsVisible);
    }

    [AvaloniaFact]
    public void Zoom_scales_the_view_and_drops_still_land_in_place()
    {
        var rig = Rig.Open();
        var surface = rig.Designer.Surface;
        var before = surface.Overlay.TranslatePoint(surface.RectOf(rig.Child(1))!.Value.BottomRight, rig.Window)!.Value;
        rig.Designer.DocumentBar.Zoom = 1;
        surface.ZoomIn();
        surface.ZoomIn();
        rig.Pump();
        Assert.Equal(1.25, surface.Zoom);
        Assert.Equal("125 %", rig.Designer.DocumentBar.ZoomText);
        var after = surface.Overlay.TranslatePoint(surface.RectOf(rig.Child(1))!.Value.BottomRight, rig.Window)!.Value;
        Assert.True(after.X > before.X + 50, $"la vue doit grossir ({before} → {after})");

        // Le dépôt se calcule dans le repère de la vue : le zoom n'y change rien
        var check = surface.RectOf(rig.Child(2))!.Value;
        surface.CommitExternalDrop(rig.Item("Bouton"), new Point(check.Center.X, check.Top + 2));
        Assert.Equal("HDevButton", rig.Child(2).Name.LocalName);

        surface.Zoom = 10;
        Assert.Equal(4, surface.Zoom); // borné
    }

    [AvaloniaFact]
    public void Breadcrumb_shows_the_chain_and_selects_a_parent()
    {
        var rig = Rig.Open();
        rig.Designer.Surface.SelectedElement = rig.Child(1);
        rig.Pump();
        var crumb = rig.Designer.Breadcrumb;
        Assert.Equal(new[] { "UserControl", "StackPanel", "HDevTextBox" }, crumb.Chain.Select(e => e.Name.LocalName));

        var r = crumb.SegmentRect(rig.Stack)!.Value;
        var p = crumb.TranslatePoint(r.Center, rig.Window)!.Value;
        rig.Window.MouseDown(p, MouseButton.Left);
        rig.Window.MouseUp(p, MouseButton.Left);
        rig.Pump();
        Assert.Equal(rig.Stack, rig.Designer.Surface.SelectedElement);
    }

    [AvaloniaFact]
    public void Inspector_can_show_only_the_properties_written_in_the_file()
    {
        var rig = Rig.Open();
        rig.Designer.Surface.SelectedElement = rig.Child(0);
        rig.Pump();
        rig.Designer.Inspector.ShowOnlySet = true;
        Assert.Equal(new[] { "x:Name", "Placeholder" }, rig.Designer.Inspector.VisibleRows.ToArray());

        rig.Doc.SetAttribute(rig.Child(0), "Text", "Dupont");
        rig.Pump();
        Assert.Contains("Text", rig.Designer.Inspector.VisibleRows);

        rig.Designer.Inspector.ShowOnlySet = false;
        Assert.True(rig.Designer.Inspector.VisibleRows.Count() > 10);
    }

    [AvaloniaFact]
    public void Document_bar_shows_the_file_and_its_modified_dot()
    {
        var rig = Rig.Open();
        Assert.EndsWith(".axaml", rig.Designer.DocumentBar.FileName);
        Assert.False(rig.Designer.DocumentBar.IsDirty);
        rig.Doc.SetAttribute(rig.Child(0), "Placeholder", "Nom de famille");
        rig.Pump();
        Assert.True(rig.Designer.DocumentBar.IsDirty);
    }
}
