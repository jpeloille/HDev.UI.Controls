using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;

namespace HDev.UI.Designer.Model;

/// <summary>Une propriété éditable dans l'inspecteur.</summary>
/// <param name="XamlName">Nom de l'attribut : <c>Width</c>, <c>Grid.Row</c>.</param>
/// <param name="PropertyType">Type de la valeur.</param>
/// <param name="Category">Rubrique de l'inspecteur.</param>
/// <param name="Avalonia">Propriété Avalonia (stylée, directe ou attachée), si c'en est une.</param>
/// <param name="Clr">Propriété CLR simple (contrôles HDev sans StyledProperty), sinon null.</param>
public sealed record DesignProperty(string XamlName, Type PropertyType, string Category, AvaloniaProperty? Avalonia, PropertyInfo? Clr)
{
    public bool IsAttached => XamlName.Contains('.');

    /// <summary>Valeur effective sur un contrôle vivant, ou sur un élément de collection (onglet, colonne).</summary>
    public object? GetValue(object target)
    {
        try
        {
            if (Avalonia != null) return target is AvaloniaObject ao ? ao.GetValue(Avalonia) : null;
            return Clr?.GetValue(target);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Applique une valeur à un contrôle vivant ou à un élément de collection. Faux s'il la refuse.</summary>
    public bool TrySetValue(object target, object? value)
    {
        try
        {
            if (Avalonia != null)
            {
                if (target is not AvaloniaObject ao) return false;
                ao.SetValue(Avalonia, value);
            }
            else Clr?.SetValue(target, value);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}

/// <summary>
/// Les propriétés qu'on propose dans l'inspecteur pour un type de contrôle :
/// ses propriétés Avalonia et CLR éditables en texte, plus les propriétés
/// attachées de son parent (Grid.Row, Canvas.Left, DockPanel.Dock).
/// </summary>
public static class PropertyCatalog
{
    public const string CategoryControl = "Propriétés";
    public const string CategoryLayout = "Disposition";
    public const string CategoryAppearance = "Apparence";
    public const string CategoryBehavior = "Comportement";

    public static readonly string[] CategoryOrder = { CategoryControl, "Données", CategoryLayout, CategoryAppearance, CategoryBehavior };

    // Bruit pour un designer de vues : modèles, transformations, ressources…
    private static readonly HashSet<string> Hidden = new(StringComparer.Ordinal)
    {
        "Name", "DataContext", "Template", "Theme", "Clip", "OpacityMask", "RenderTransform",
        "RenderTransformOrigin", "Effect", "Classes", "Styles", "Resources", "FocusAdorner",
        "ContextMenu", "ContextFlyout", "Cursor", "ContentTemplate", "ItemTemplate", "ItemsSource",
        "ItemsPanel", "DisplayMemberBinding", "Tag", "ClipToBounds", "UseLayoutRounding",
        "ZIndex", "IsHitTestVisible", "Transitions", "FlowDirection", "IsKeyboardFocusWithin",
        "IsPointerOver", "IsFocused", "IsEffectivelyEnabled", "IsArrangeValid", "IsMeasureValid",
        "TemplatedParent", "Parent", "Bounds", "DesiredSize", "InputScope", "TextInputMethodClient",
        "HorizontalContentAlignment", "VerticalContentAlignment", "Inlines", "TextDecorations",
        "LetterSpacing", "BaselineOffset", "FontStretch", "FontFeatures", "BackgroundSizing",
        "BoxShadow", "Child", "Content",
    };

    private static readonly HashSet<string> LayoutNames = new(StringComparer.Ordinal)
    {
        "Width", "Height", "MinWidth", "MinHeight", "MaxWidth", "MaxHeight", "Margin", "Padding",
        "HorizontalAlignment", "VerticalAlignment", "Orientation", "Spacing", "RowDefinitions",
        "ColumnDefinitions", "LastChildFill", "ItemWidth", "ItemHeight", "RowSpacing", "ColumnSpacing",
    };

    private static readonly HashSet<string> AppearanceNames = new(StringComparer.Ordinal)
    {
        "Background", "Foreground", "BorderBrush", "BorderThickness", "CornerRadius", "Opacity",
        "FontFamily", "FontSize", "FontWeight", "FontStyle", "TextWrapping", "TextAlignment",
        "TextTrimming", "LineHeight", "MaxLines",
    };

    // Propriétés attachées proposées selon le parent
    private static readonly (Type Owner, string Name)[] AttachedByParent =
    {
        (typeof(Grid), "Row"), (typeof(Grid), "Column"), (typeof(Grid), "RowSpan"), (typeof(Grid), "ColumnSpan"),
        (typeof(Canvas), "Left"), (typeof(Canvas), "Top"), (typeof(Canvas), "Right"), (typeof(Canvas), "Bottom"),
        (typeof(DockPanel), "Dock"),
    };

    private static readonly Dictionary<(Type, Type?), IReadOnlyList<DesignProperty>> Cache = new();

    /// <summary>Propriétés de <paramref name="type"/>, plus les attachées de <paramref name="parentType"/>.</summary>
    public static IReadOnlyList<DesignProperty> For(Type type, Type? parentType = null)
    {
        if (Cache.TryGetValue((type, parentType), out var cached)) return cached;

        EnsureRegistered(type);
        var list = new List<DesignProperty>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        // Éléments de collection (onglet, colonne) : pas forcément des objets Avalonia
        var avaloniaProperties = typeof(AvaloniaObject).IsAssignableFrom(type)
            ? AvaloniaPropertyRegistry.Instance.GetRegistered(type)
            : (IReadOnlyList<AvaloniaProperty>)Array.Empty<AvaloniaProperty>();
        foreach (var p in avaloniaProperties)
        {
            if (p.IsReadOnly || Hidden.Contains(p.Name) || !XamlValues.IsEditable(p.PropertyType)) continue;
            if (!seen.Add(p.Name)) continue;
            list.Add(new DesignProperty(p.Name, p.PropertyType, CategoryOf(p.Name, p.OwnerType), p, null));
        }

        // Contrôles HDev à propriétés CLR (HDevChip.Text, HDevSpinEdit.Increment…)
        foreach (var pi in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (pi.GetIndexParameters().Length > 0 || pi.SetMethod?.IsPublic != true) continue;
            if (IsAvaloniaAssembly(pi.DeclaringType) || Hidden.Contains(pi.Name) || seen.Contains(pi.Name)) continue;
            if (!XamlValues.IsEditable(pi.PropertyType) || pi.PropertyType == typeof(object)) continue;
            seen.Add(pi.Name);
            list.Add(new DesignProperty(pi.Name, pi.PropertyType, CategoryOf(pi.Name, pi.DeclaringType!), null, pi));
        }

        if (parentType != null)
        {
            foreach (var (owner, name) in AttachedByParent)
            {
                if (!owner.IsAssignableFrom(parentType)) continue;
                EnsureRegistered(owner);
                var attached = AvaloniaPropertyRegistry.Instance.GetRegisteredAttached(typeof(Control))
                    .FirstOrDefault(p => p.OwnerType == owner && p.Name == name);
                if (attached != null)
                    list.Add(new DesignProperty(owner.Name + "." + name, attached.PropertyType, CategoryLayout, attached, null));
            }
        }

        var ordered = list
            .OrderBy(p => Array.IndexOf(CategoryOrder, p.Category))
            .ThenBy(p => p.IsAttached ? 0 : 1)
            .ThenBy(p => p.XamlName, StringComparer.Ordinal)
            .ToList();
        Cache[(type, parentType)] = ordered;
        return ordered;
    }

    public const string CategoryData = "Données";

    private static readonly HashSet<string> BindableNames = new(StringComparer.Ordinal)
    {
        "ItemsSource", "SelectedItem", "SelectedItems", "SelectedValue", "Command", "CommandParameter",
        "DataContext", "EditValue", "Content", "Value", "Source",
    };

    /// <summary>
    /// Propriétés qui ne se saisissent pas en texte mais se lient au ViewModel : ItemsSource,
    /// SelectedItem, Command, DataContext… (rubrique « Données » de l'inspecteur).
    /// </summary>
    public static IReadOnlyList<DesignProperty> BindableOnly(Type type)
    {
        EnsureRegistered(type);
        var listed = For(type).Select(p => p.XamlName).ToHashSet(StringComparer.Ordinal);
        var list = new List<DesignProperty>();
        static bool DataType(Type t) => t == typeof(object) || typeof(System.Windows.Input.ICommand).IsAssignableFrom(t)
                                        || t != typeof(string) && typeof(System.Collections.IEnumerable).IsAssignableFrom(t);
        if (typeof(AvaloniaObject).IsAssignableFrom(type))
            foreach (var p in AvaloniaPropertyRegistry.Instance.GetRegistered(type))
                if (!p.IsReadOnly && BindableNames.Contains(p.Name) && !listed.Contains(p.Name) && list.All(x => x.XamlName != p.Name))
                    list.Add(new DesignProperty(p.Name, p.PropertyType, CategoryData, p, null));
        foreach (var pi in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (pi.GetIndexParameters().Length > 0 || pi.SetMethod?.IsPublic != true || IsAvaloniaAssembly(pi.DeclaringType)) continue;
            if (listed.Contains(pi.Name) || list.Any(x => x.XamlName == pi.Name) || !DataType(pi.PropertyType)) continue;
            if (!BindableNames.Contains(pi.Name) && pi.PropertyType == typeof(object)) continue;
            list.Add(new DesignProperty(pi.Name, pi.PropertyType, CategoryData, null, pi));
        }
        return list.OrderBy(p => p.XamlName, StringComparer.Ordinal).ToList();
    }

    /// <summary>Une propriété par son nom XAML (attachée comprise : « Grid.Row »).</summary>
    public static DesignProperty? Find(Type type, string xamlName, Type? parentType = null)
    {
        var found = For(type, parentType).FirstOrDefault(p => p.XamlName == xamlName);
        if (found != null || !xamlName.Contains('.')) return found;
        return FindAttached(xamlName, null);
    }

    /// <summary>Propriété attachée « Owner.Name » dont le propriétaire est un type Avalonia connu ou fourni.</summary>
    public static DesignProperty? FindAttached(string xamlName, Func<string, Type?>? resolveOwner)
    {
        var dot = xamlName.IndexOf('.');
        if (dot <= 0) return null;
        var ownerName = xamlName[..dot];
        var name = xamlName[(dot + 1)..];
        var owner = resolveOwner?.Invoke(ownerName)
                    ?? typeof(Control).Assembly.GetType("Avalonia.Controls." + ownerName, throwOnError: false);
        if (owner == null) return null;
        EnsureRegistered(owner);
        var p = AvaloniaPropertyRegistry.Instance.GetRegisteredAttached(typeof(Control))
            .FirstOrDefault(a => a.OwnerType == owner && a.Name == name);
        return p == null ? null : new DesignProperty(xamlName, p.PropertyType, CategoryLayout, p, null);
    }

    private static string CategoryOf(string name, Type owner)
    {
        if (LayoutNames.Contains(name)) return CategoryLayout;
        if (AppearanceNames.Contains(name)) return CategoryAppearance;
        if (!IsAvaloniaAssembly(owner)) return CategoryControl;
        return name is "Text" or "Title" or "Header" or "Value" or "IsChecked" or "Watermark" or "PlaceholderText"
            ? CategoryControl
            : CategoryBehavior;
    }

    private static bool IsAvaloniaAssembly(Type? type)
        => type?.Assembly.GetName().Name?.StartsWith("Avalonia", StringComparison.Ordinal) == true;

    private static void EnsureRegistered(Type type)
    {
        // Un constructeur statique qui exige la plateforme (curseurs…) ne doit pas
        // empêcher de lister les propriétés déjà enregistrées
        for (var t = type; t != null && t != typeof(object); t = t.BaseType)
        {
            try { RuntimeHelpers.RunClassConstructor(t.TypeHandle); }
            catch (TypeInitializationException) { }
        }
    }
}
