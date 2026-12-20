using Avalonia.Media;
using HDev.UI.Designer.Model;

namespace HDev.UI.Designer.Toolbox;

/// <summary>
/// Les pictogrammes des tuiles de la boîte à outils : un trait, grille de 24 unités,
/// un dessin par famille de contrôle (le nom du type choisit le dessin).
/// </summary>
public static class ToolboxGlyphs
{
    /// <summary>Taille de la grille de dessin des chemins.</summary>
    public const double GridSize = 24;

    private static readonly Dictionary<string, string> Paths = new()
    {
        ["Grid"] = "M4 4h16v16H4z M4 12h16 M12 4v16",
        ["StackPanel"] = "M4 4h16v5H4z M4 11h16v4H4z M4 17h16v3H4z",
        ["Canvas"] = "M4 4h16v16H4z M8 8h5v4H8z",
        ["DockPanel"] = "M4 4h16v16H4z M9 4v16 M9 9h11",
        ["WrapPanel"] = "M4 6h7 M14 6h6 M4 12h11 M4 18h5 M12 18h8",
        ["Border"] = "M5 5h14v14H5z",
        ["ScrollViewer"] = "M4 4h12v16H4z M19 5v6",
        ["HDevCard"] = "M4 6h16v12H4z M4 10h16",
        ["HDevButton"] = "M3 8h18v8H3z M8 12h8",
        ["HDevIconButton"] = "M6 6h12v12H6z M12 9v6 M9 12h6",
        ["HDevToggleButtonGroup"] = "M3 8h18v8H3z M9 8v8 M15 8v8",
        ["HDevChip"] = "M7 8h10a4 4 0 0 1 0 8H7a4 4 0 0 1 0-8z",
        ["HDevBadge"] = "M8 9h8a3 3 0 0 1 0 6H8a3 3 0 0 1 0-6z",
        ["HDevTextBox"] = "M3 7h18v10H3z M7 10v4",
        ["HDevSpinEdit"] = "M3 7h18v10H3z M15 11l2-2 2 2 M15 13l2 2 2-2",
        ["HDevDateEdit"] = "M4 6h16v14H4z M4 10h16 M8 3v4 M16 3v4",
        ["HDevTimeEdit"] = "M12 4a8 8 0 1 1 0 16a8 8 0 1 1 0-16z M12 8v4l3 2",
        ["HDevComboBox"] = "M3 7h18v10H3z M14 11l2 2 2-2",
        ["HDevLookUpEdit"] = "M3 7h18v10H3z M14 10a2 2 0 1 1 0 4a2 2 0 1 1 0-4z M16 14l2 2",
        ["HDevSearchControl"] = "M10 5a5 5 0 1 1 0 10a5 5 0 1 1 0-10z M14 14l5 5",
        ["HDevTokenEdit"] = "M3 7h18v10H3z M6 10h5v4H6z M13 10h4v4h-4z",
        ["HDevCheckBox"] = "M4 4h16v16H4z M8 12l3 3 5-6",
        ["HDevRadioButton"] = "M12 4a8 8 0 1 1 0 16a8 8 0 1 1 0-16z M12 10a2 2 0 1 1 0 4a2 2 0 1 1 0-4z",
        ["HDevRadioCard"] = "M3 6h18v12H3z M8 10a2 2 0 1 1 0 4a2 2 0 1 1 0-4z M12 12h6",
        ["HDevToggleSwitch"] = "M7 8h10a4 4 0 0 1 0 8H7a4 4 0 0 1 0-8z M16 10a2 2 0 1 1 0 4a2 2 0 1 1 0-4z",
        ["HDevSlider"] = "M3 12h18 M9 9v6",
        ["TextBlock"] = "M5 6h14 M12 6v13 M9 19h6",
        ["HDevAvatar"] = "M12 4a8 8 0 1 1 0 16a8 8 0 1 1 0-16z M12 8a2.5 2.5 0 1 1 0 5a2.5 2.5 0 1 1 0-5z M8 17c1-2 7-2 8 0",
        ["HDevProgressBar"] = "M3 10h18v4H3z M3 12h10",
        ["HDevIconView"] = "M12 4l2.5 5 5.5 1-4 4 1 5.5-5-2.5-5 2.5 1-5.5-4-4 5.5-1z",
        ["HDevMonthCalendar"] = "M4 5h16v15H4z M4 9h16 M8 13h1 M12 13h1 M16 13h1 M8 16h1 M12 16h1",
        ["HDevHtmlView"] = "M4 5h16v14H4z M9 10l-2 2 2 2 M15 10l2 2-2 2",
        ["HDevMenuBar"] = "M3 5h18v4H3z M6 7h3 M11 7h3",
        ["HDevToolbar"] = "M3 7h18v6H3z M6 10h2 M10 10h2 M14 10h2",
        ["HDevRibbon"] = "M3 5h18v12H3z M3 9h18 M7 12v3 M12 12v3",
        ["HDevStatusBar"] = "M3 5h18v14H3z M3 16h18",
        ["HDevTabControl"] = "M3 8h18v11H3z M3 8V5h6v3 M9 5h6v3",
        ["HDevAccordion"] = "M4 4h16v4H4z M4 10h16v4H4z M4 16h16v4H4z",
        ["HDevNavBar"] = "M4 4h5v16H4z M6 8h1 M6 12h1 M6 16h1",
        ["HDevTreeView"] = "M5 5h4 M9 10h4 M9 15h4 M7 7v10h2 M7 10h2",
        ["HDevListView"] = "M4 6h16 M4 12h16 M4 18h16",
        ["HDevGantt"] = "M4 6h8 M8 11h9 M6 16h7 M4 4v16",
        ["HDevScheduler"] = "M4 5h16v15H4z M4 9h16 M10 9v11 M15 9v11",
        ["HDevRoster"] = "M4 5h16v14H4z M4 9h16 M4 13h16 M9 5v14",
        ["HDevMindMap"] = "M12 10a2 2 0 1 1 0 4a2 2 0 1 1 0-4z M5 6a1.5 1.5 0 1 1 0 3a1.5 1.5 0 1 1 0-3z M19 15a1.5 1.5 0 1 1 0 3a1.5 1.5 0 1 1 0-3z M6.5 8l4 3 M13.5 13l4 2.5",
        ["HDevRichEdit"] = "M4 6h16 M4 10h10 M4 14h16 M4 18h8",
    };

    /// <summary>Dessin générique (vue de l'application, contrôle inconnu).</summary>
    public const string Fallback = "M4 5h16v14H4z M8 9h8 M8 13h5";

    private static readonly Dictionary<string, Geometry> Cache = new();

    /// <summary>Le chemin (grille 24) du pictogramme de <paramref name="item"/>.</summary>
    public static string PathFor(ToolboxItem item)
    {
        for (var t = item.Type; t != null; t = t.BaseType)
            if (Paths.TryGetValue(t.Name, out var path)) return path;
        return Fallback;
    }

    /// <summary>La géométrie du pictogramme, mise en cache.</summary>
    public static Geometry GeometryFor(ToolboxItem item)
    {
        var path = PathFor(item);
        if (!Cache.TryGetValue(path, out var geometry))
            Cache[path] = geometry = Geometry.Parse(path);
        return geometry;
    }
}
