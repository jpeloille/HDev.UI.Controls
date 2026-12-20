using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using HDev.UI.Controls;

namespace HDev.UI.Designer.Model;

/// <summary>Un contrôle de la boîte à outils.</summary>
public sealed record ToolboxItem(Type Type, string Category, string DisplayName, IReadOnlyDictionary<string, string> Defaults)
{
    public override string ToString() => DisplayName;
}

/// <summary>Comment un contrôle accueille des enfants posés par le designer.</summary>
public enum ContainerKind
{
    /// <summary>Feuille : n'accueille rien.</summary>
    None,
    /// <summary>Un seul enfant (ContentControl, Border, ScrollViewer…).</summary>
    Single,
    /// <summary>Liste d'enfants (Panel : Grid, StackPanel, Canvas…).</summary>
    Multiple,
}

/// <summary>
/// Le catalogue de la boîte à outils : les contrôles HDev rangés par famille,
/// les conteneurs Avalonia de base, et ce qu'on pose par défaut quand on les
/// dépose (un bouton arrive avec un texte, pas vide).
/// </summary>
public sealed class ControlCatalog
{
    private readonly List<ToolboxItem> _items = new();

    public IReadOnlyList<ToolboxItem> Items => _items;

    public IEnumerable<IGrouping<string, ToolboxItem>> ByCategory()
        => _items.GroupBy(i => i.Category);

    public ToolboxItem? Find(Type type) => _items.FirstOrDefault(i => i.Type == type);

    public static ControlCatalog CreateDefault()
    {
        var c = new ControlCatalog();

        const string layout = "Conteneurs";
        c.Add<Grid>(layout, "Grid", ("RowDefinitions", "Auto,*"), ("ColumnDefinitions", "*,*"), ("MinHeight", "80"));
        c.Add<StackPanel>(layout, "StackPanel", ("Spacing", "8"));
        c.Add<Canvas>(layout, "Canvas", ("Width", "240"), ("Height", "160"));
        c.Add<DockPanel>(layout, "DockPanel");
        c.Add<WrapPanel>(layout, "WrapPanel");
        c.Add<Border>(layout, "Border", ("Padding", "12"), ("BorderThickness", "1"), ("BorderBrush", "#D0D0D0"), ("CornerRadius", "6"));
        c.Add<ScrollViewer>(layout, "ScrollViewer");
        c.Add<HDevCard>(layout, "Carte", ("Title", "Carte"));

        const string buttons = "Boutons";
        c.Add<HDevButton>(buttons, "Bouton", ("Text", "Bouton"));
        c.Add<HDevIconButton>(buttons, "Bouton-icône", ("Icon", "Plus"));
        c.Add<HDevToggleButtonGroup>(buttons, "Segments");
        c.Add<HDevChip>(buttons, "Chip", ("Text", "Étiquette"));
        c.Add<HDevBadge>(buttons, "Badge", ("Text", "Nouveau"));

        const string input = "Saisie";
        c.Add<HDevTextBox>(input, "Zone de texte", ("Placeholder", "Saisir…"), ("Width", "220"));
        c.Add<HDevSpinEdit>(input, "Numérique", ("Width", "140"));
        c.Add<HDevDateEdit>(input, "Date", ("Width", "160"));
        c.Add<HDevTimeEdit>(input, "Heure", ("Width", "120"));
        c.Add<HDevComboBox>(input, "Liste déroulante", ("Width", "200"));
        c.Add<HDevLookUpEdit>(input, "Recherche (LookUp)", ("Width", "220"));
        c.Add<HDevSearchControl>(input, "Recherche", ("Placeholder", "Rechercher"), ("Width", "220"));
        c.Add<HDevTokenEdit>(input, "Jetons", ("Width", "260"));
        c.Add<HDevCheckBox>(input, "Case à cocher", ("Label", "Case à cocher"));
        c.Add<HDevRadioButton>(input, "Bouton radio", ("Label", "Option"));
        c.Add<HDevRadioCard>(input, "Carte-radio", ("Title", "Option"), ("Width", "280"));
        c.Add<HDevToggleSwitch>(input, "Interrupteur");
        c.Add<HDevSlider>(input, "Curseur", ("Width", "200"));

        const string display = "Affichage";
        c.Add<TextBlock>(display, "Texte", ("Text", "Texte"));
        c.Add<HDevAvatar>(display, "Avatar", ("FullName", "Julien Peloille"));
        c.Add<HDevProgressBar>(display, "Progression", ("Value", "40"), ("Width", "200"));
        c.Add<HDevIconView>(display, "Icône", ("Icon", "Info"));
        c.Add<HDevMonthCalendar>(display, "Calendrier");
        c.Add<HDevHtmlView>(display, "Vue HTML", ("Width", "320"), ("Height", "200"));

        const string nav = "Navigation et barres";
        c.Add<HDevMenuBar>(nav, "Barre de menus");
        c.Add<HDevToolbar>(nav, "Barre d'outils");
        c.Add<HDevRibbon>(nav, "Ruban");
        c.Add<HDevStatusBar>(nav, "Barre d'état");
        c.Add<HDevTabControl>(nav, "Onglets", ("Width", "360"), ("Height", "220"));
        c.Add<HDevAccordion>(nav, "Accordéon", ("Width", "260"));
        c.Add<HDevNavBar>(nav, "Rail de navigation");
        c.Add<HDevTreeView>(nav, "Arborescence", ("Width", "220"), ("Height", "200"));
        c.Add<HDevListView>(nav, "Liste", ("Width", "220"), ("Height", "200"));

        const string data = "Données et planification";
        c.Add<HDev.UI.DataGrid.HDevDataGrid>(data, "Grille de données", ("Width", "520"), ("Height", "260"));
        c.Add<HDevGantt>(data, "Gantt", ("Width", "600"), ("Height", "300"));
        c.Add<HDevScheduler>(data, "Planning", ("Width", "600"), ("Height", "360"));
        c.Add<HDevRoster>(data, "Roster", ("Width", "600"), ("Height", "300"));
        c.Add<HDevMindMap>(data, "Carte mentale", ("Width", "480"), ("Height", "300"));
        c.Add<HDevRichEdit>(data, "Texte riche", ("Width", "480"), ("Height", "260"));

        return c;
    }

    /// <summary>
    /// Ajoute à la boîte à outils les contrôles publics d'un assemblage de l'application
    /// (ses UserControls), rangés dans la catégorie <paramref name="category"/>.
    /// </summary>
    public void AddAssembly(Assembly assembly, string category)
    {
        foreach (var type in SafeTypes(assembly))
        {
            if (!type.IsPublic || type.IsAbstract || type.IsGenericTypeDefinition) continue;
            if (!typeof(Control).IsAssignableFrom(type) || typeof(Window).IsAssignableFrom(type)) continue;
            if (type.GetConstructor(Type.EmptyTypes) == null || _items.Any(i => i.Type == type)) continue;
            _items.Add(new ToolboxItem(type, category, type.Name, new Dictionary<string, string>()));
        }
    }

    private static IEnumerable<Type> SafeTypes(Assembly assembly)
    {
        try { return assembly.GetExportedTypes(); }
        catch (ReflectionTypeLoadException ex) { return ex.Types.OfType<Type>(); }
        catch (Exception) { return Array.Empty<Type>(); }
    }

    private void Add<T>(string category, string displayName, params (string Name, string Value)[] defaults) where T : Control
    {
        // Une valeur par défaut ne survit que si la propriété existe vraiment : le catalogue
        // ne doit pas écrire dans le fichier un attribut que le compilateur XAML refuserait.
        var valid = defaults
            .Where(d => PropertyCatalog.Find(typeof(T), d.Name) != null)
            .ToDictionary(d => d.Name, d => d.Value);
        _items.Add(new ToolboxItem(typeof(T), category, displayName, valid));
    }

    /// <summary>Comment <paramref name="type"/> accueille des enfants.</summary>
    public static ContainerKind ContainerKindOf(Type? type)
    {
        if (type == null) return ContainerKind.None;
        if (typeof(Panel).IsAssignableFrom(type))
            // Les barres dérivées de Panel (HDevMenuBar) gèrent elles-mêmes leurs enfants
            return type.Assembly == typeof(Panel).Assembly ? ContainerKind.Multiple : ContainerKind.None;
        if (typeof(ContentControl).IsAssignableFrom(type)) return ContainerKind.Single;
        // Border, Viewbox… oui ; mais les éditeurs HDev dérivent de Border pour leur chrome
        // (HDevTextBox, HDevEditorBase, HDevTokenEdit) : leur Child est interne, pas un contenu
        if (typeof(Decorator).IsAssignableFrom(type))
            return type.Assembly == typeof(Decorator).Assembly ? ContainerKind.Single : ContainerKind.None;
        return ContainerKind.None;
    }
}
