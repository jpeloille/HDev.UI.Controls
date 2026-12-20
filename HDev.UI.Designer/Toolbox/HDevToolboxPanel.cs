using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using HDev.UI.Controls;
using HDev.UI.Controls.Theme;
using HDev.UI.Designer.Model;

namespace HDev.UI.Designer.Toolbox;

/// <summary>Le volet de gauche : titre, recherche, tuiles par catégorie.</summary>
public sealed class HDevToolboxPanel : UserControl
{
    private readonly TextBlock _title = new()
    {
        Text = "BOÎTE À OUTILS",
        FontSize = HDevTheme.Typography.FontSizeMicro,
        FontWeight = FontWeight.Bold,
        LetterSpacing = 0.6,
        Margin = new Thickness(12, 12, 12, 8),
    };

    public HDevToolboxPanel(ControlCatalog catalog)
    {
        Tiles = new ToolboxTiles(catalog);
        Search = new HDevTextBox { Placeholder = "Chercher un contrôle…", Margin = new Thickness(10, 0, 10, 8) };
        Search.TextChanged += (_, _) => Tiles.Filter = Search.Text ?? "";

        var top = new StackPanel { Children = { _title, Search } };
        var layout = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        layout.Children.Add(top);
        layout.Children.Add(new ScrollViewer
        {
            Content = Tiles,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        });
        Content = layout;
        ApplyTheme();
        HDevTheme.VariantChanged += (_, _) => ApplyTheme();
    }

    public ToolboxTiles Tiles { get; }
    public HDevTextBox Search { get; }

    private void ApplyTheme()
    {
        Background = new SolidColorBrush(HDevTheme.Background.Panel);
        _title.Foreground = new SolidColorBrush(HDevTheme.Text.Secondary);
    }
}
