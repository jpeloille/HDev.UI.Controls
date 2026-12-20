using System.Reflection;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Metadata;
using HDev.UI.Controls.Theme;
using HDev.UI.Designer.Model;

namespace HDev.UI.Designer.Surface;

/// <summary>Un problème rencontré en construisant l'aperçu (affiché dans la barre d'état).</summary>
public sealed record DesignDiagnostic(XElement? Element, string Message);

/// <summary>Résultat d'une construction : l'arbre vivant et la correspondance élément XML ⇄ contrôle.</summary>
public sealed class MaterializedView
{
    public Control Root { get; internal set; } = null!;
    public Dictionary<XElement, Control> Controls { get; } = new();
    public Dictionary<XElement, Type?> Types { get; } = new();
    public List<DesignDiagnostic> Diagnostics { get; } = new();

    /// <summary>ViewModel de la vue (données de conception), s'il est déclaré et trouvé.</summary>
    public Type? DesignDataType { get; internal set; }

    /// <summary>L'exemplaire rempli posé en DataContext de la racine.</summary>
    public object? DesignDataContext { get; internal set; }

    /// <summary>Pourquoi le ViewModel n'a pas pu être construit.</summary>
    public string? DesignDataError { get; internal set; }

    /// <summary>Nombre de liaisons évaluées sur la surface.</summary>
    public int BindingCount { get; internal set; }

    /// <summary>Objets vivants des éléments de collection (onglets, colonnes…).</summary>
    public Dictionary<XElement, object> Items { get; } = new();

    public Control? ControlOf(XElement element) => Controls.GetValueOrDefault(element);
    public Type? TypeOf(XElement element) => Types.GetValueOrDefault(element);
}

/// <summary>
/// Construit, à partir du XML, les VRAIS contrôles (HDevButton, Grid…) : c'est ce
/// qui fait qu'un designer de contrôles dessinés en C# montre exactement le rendu
/// de l'application. Les extensions de balisage ({Binding}, {StaticResource}) ne
/// sont pas évaluées : le contrôle garde sa valeur par défaut.
///
/// Un type inconnu ou un constructeur qui lève ne casse pas la vue : l'élément est
/// remplacé par un cadre « type inconnu » et le reste s'affiche.
/// </summary>
public sealed class DesignMaterializer
{
    private readonly XamlTypeResolver _resolver;

    private readonly Dictionary<Type, (object? Instance, string? Error)> _designData = new();

    public DesignMaterializer(XamlTypeResolver resolver) => _resolver = resolver;

    /// <summary>Données de conception : liaisons évaluées sur un exemplaire rempli du ViewModel.</summary>
    public bool UseDesignData { get; set; } = true;

    /// <summary>Oublie les exemplaires construits (projet recompilé, rechargement demandé).</summary>
    public void ResetDesignData() => _designData.Clear();

    public MaterializedView Build(DesignDocument document)
    {
        var rootElement = document.Root;
        var rootType = _resolver.Resolve(rootElement.Name);

        var view = new MaterializedView();
        if (UseDesignData && DesignData.ViewModelType(rootElement, _resolver) is { } vmType)
        {
            if (!_designData.TryGetValue(vmType, out var data))
            {
                var instance = DesignData.Create(vmType, out var error);
                _designData[vmType] = data = (instance, error);
            }
            view.DesignDataType = vmType;
            view.DesignDataContext = data.Instance;
            view.DesignDataError = data.Error;
        }
        if (rootType != null && typeof(Window).IsAssignableFrom(rootType))
        {
            // Une fenêtre ne s'imbrique pas : on la simule par un cadre de même taille
            var frame = new DesignWindowFrame { Title = rootElement.Attribute("Title")?.Value ?? rootType.Name };
            view.Root = frame;
            view.Types[rootElement] = rootType;
            view.Controls[rootElement] = frame;
            ApplyAttributes(view, rootElement, frame, typeof(ContentControl), null);
            // Width/Height d'une fenêtre décrivent sa zone cliente : la barre de titre simulée s'y ajoute
            if (!double.IsNaN(frame.Height)) frame.Height += DesignWindowFrame.TitleBarHeight;
            BuildChildren(view, rootElement, frame, typeof(ContentControl));
            if (view.DesignDataContext != null) frame.DataContext = view.DesignDataContext;
            return view;
        }

        view.Root = Create(view, rootElement, parentType: null);
        if (view.DesignDataContext != null) view.Root.DataContext = view.DesignDataContext;
        return view;
    }

    private Control Create(MaterializedView view, XElement element, Type? parentType)
    {
        var type = _resolver.Resolve(element.Name);
        view.Types[element] = type;

        Control control;
        if (type == null || !typeof(Control).IsAssignableFrom(type) || type.IsAbstract)
        {
            control = new UnknownElementPlaceholder(element.Name.LocalName);
            view.Diagnostics.Add(new DesignDiagnostic(element, type != null && element.Parent == null
                // App.axaml, Styles, ResourceDictionary : rien à dessiner
                ? $"Ce fichier décrit un {type.Name}, pas une vue : ouvrez une Window ou un UserControl"
                : $"Type inconnu : {element.Name.LocalName}"));
        }
        else
        {
            try
            {
                control = (Control)Activator.CreateInstance(type)!;
            }
            catch (Exception ex)
            {
                control = new UnknownElementPlaceholder(element.Name.LocalName);
                view.Diagnostics.Add(new DesignDiagnostic(element, $"{type.Name} : {(ex.InnerException ?? ex).Message}"));
            }
        }

        view.Controls[element] = control;
        if (control is UnknownElementPlaceholder)
        {
            // Placé quand même là où le fichier le met (Canvas.Left, Grid.Row…)
            ApplyAttachedOnly(view, element, control);
            return control;
        }

        ApplyAttributes(view, element, control, type!, parentType);
        ApplyPropertyElements(element, control);
        ApplyCollections(view, element, control, type!);
        BuildChildren(view, element, control, type!);
        ApplyDesignTimeSize(element, control, type!);
        return control;
    }

    private void BuildChildren(MaterializedView view, XElement element, Control control, Type type)
    {
        var children = DesignDocument.ContentChildren(element).ToList();
        var text = string.Concat(element.Nodes().OfType<XText>().Select(t => t.Value)).Trim();

        if (children.Count == 0)
        {
            if (text.Length > 0) SetContent(control, text);
            return;
        }

        foreach (var child in children)
        {
            var childControl = Create(view, child, type);
            if (!AddChild(control, childControl))
                view.Diagnostics.Add(new DesignDiagnostic(child, $"{type.Name} n'accepte pas d'enfant ici"));
        }
    }

    private static bool AddChild(Control parent, Control child)
    {
        try
        {
            switch (parent)
            {
                case Panel panel:
                    panel.Children.Add(child);
                    return true;
                case ContentControl cc when cc.Content == null:
                    cc.Content = child;
                    return true;
                case Decorator d when d.Child == null:
                    d.Child = child;
                    return true;
            }

            var contentProperty = ContentPropertyOf(parent.GetType());
            if (contentProperty == null) return false;
            var current = contentProperty.GetValue(parent);
            if (current is System.Collections.IList list)
            {
                list.Add(child);
                return true;
            }
            if (current == null && contentProperty.CanWrite && contentProperty.PropertyType.IsInstanceOfType(child))
            {
                contentProperty.SetValue(parent, child);
                return true;
            }
        }
        catch (Exception)
        {
            // Un parent qui refuse l'enfant : signalé par l'appelant
        }
        return false;
    }

    private static void SetContent(Control control, string text)
    {
        switch (control)
        {
            case TextBlock tb: tb.Text = text; break;
            case ContentControl cc: cc.Content = text; break;
        }
    }

    internal static PropertyInfo? ContentPropertyOf(Type type)
        => type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .FirstOrDefault(p => p.GetCustomAttribute<ContentAttribute>(inherit: true) != null);

    private void ApplyAttributes(MaterializedView view, XElement element, Control control, Type type, Type? parentType)
    {
        foreach (var attribute in DesignDocument.PropertyAttributes(element))
        {
            if (attribute.Name.NamespaceName == XamlTypeResolver.XamlNs)
            {
                if (attribute.Name.LocalName == "Name") control.Name = attribute.Value;
                continue;
            }
            if (XamlValues.IsMarkupExtension(attribute.Value))
            {
                if (view.DesignDataContext != null) ApplyBinding(view, element, control, type, parentType, DesignDocument.XamlNameOf(attribute), attribute.Value);
                continue;
            }
            if (control is DesignWindowFrame && attribute.Name.LocalName is "Title" or "WindowStartupLocation"
                    or "SizeToContent" or "CanResize" or "SystemDecorations" or "ExtendClientAreaToDecorationsHint"
                    or "Icon" or "ShowInTaskbar" or "Topmost" or "WindowState")
                continue;

            var xamlName = DesignDocument.XamlNameOf(attribute);
            var property = ResolveProperty(element, type, parentType, xamlName);
            if (property == null)
            {
                view.Diagnostics.Add(new DesignDiagnostic(element, $"{element.Name.LocalName}.{xamlName} : propriété inconnue du designer"));
                continue;
            }
            if (!XamlValues.TryParse(attribute.Value, property.PropertyType, out var value, out var error)
                || !property.TrySetValue(control, value))
                view.Diagnostics.Add(new DesignDiagnostic(element, $"{element.Name.LocalName}.{xamlName} : {error ?? "valeur refusée"}"));
        }
    }

    /// <summary>
    /// Une liaison {Binding Chemin} : sur une propriété Avalonia, une vraie liaison (le DataContext
    /// hérité de la racine est l'exemplaire du ViewModel) ; sur une propriété CLR, la valeur du
    /// chemin lue sur l'exemplaire. Convertisseurs et ressources ne sont pas évalués.
    /// </summary>
    private void ApplyBinding(MaterializedView view, XElement element, Control control, Type type, Type? parentType, string xamlName, string text)
    {
        var path = DesignData.BindingPath(text);
        if (path == null || xamlName == "DataContext" && path == ".") return;
        try
        {
            var avalonia = !xamlName.Contains('.') && !xamlName.Contains(':')
                ? AvaloniaPropertyRegistry.Instance.GetRegistered(type).FirstOrDefault(p => p.Name == xamlName && !p.IsReadOnly)
                : ResolveProperty(element, type, parentType, xamlName)?.Avalonia;
            if (avalonia != null)
            {
                control.Bind(avalonia, new Avalonia.Data.ReflectionBinding(path) { Mode = Avalonia.Data.BindingMode.OneWay });
                view.BindingCount++;
                return;
            }
            var clr = type.GetProperty(xamlName, BindingFlags.Public | BindingFlags.Instance);
            if (clr?.SetMethod?.IsPublic != true) return;
            var value = DesignData.Evaluate(view.DesignDataContext, path);
            if (value == null || clr.PropertyType.IsInstanceOfType(value))
            {
                clr.SetValue(control, value);
                view.BindingCount++;
            }
            else if (clr.PropertyType == typeof(string))
            {
                clr.SetValue(control, Convert.ToString(value, System.Globalization.CultureInfo.CurrentCulture));
                view.BindingCount++;
            }
        }
        catch (Exception ex)
        {
            view.Diagnostics.Add(new DesignDiagnostic(element, $"{element.Name.LocalName}.{xamlName} : liaison non évaluée ({(ex.InnerException ?? ex).Message})"));
        }
    }

    private void ApplyAttachedOnly(MaterializedView view, XElement element, Control control)
    {
        foreach (var attribute in DesignDocument.PropertyAttributes(element))
        {
            var xamlName = DesignDocument.XamlNameOf(attribute);
            if (!xamlName.Contains('.') || XamlValues.IsMarkupExtension(attribute.Value)) continue;
            if (ResolveProperty(element, typeof(Control), null, xamlName) is { } p
                && XamlValues.TryParse(attribute.Value, p.PropertyType, out var value, out _))
                p.TrySetValue(control, value);
        }
    }

    private DesignProperty? ResolveProperty(XElement element, Type type, Type? parentType, string xamlName)
    {
        if (!xamlName.Contains('.') && !xamlName.Contains(':'))
            return PropertyCatalog.Find(type, xamlName, parentType)
                   ?? FindAnyAvalonia(type, xamlName);

        var local = xamlName.Contains(':') ? xamlName[(xamlName.IndexOf(':') + 1)..] : xamlName;
        var prefix = xamlName.Contains(':') ? xamlName[..xamlName.IndexOf(':')] : null;
        return PropertyCatalog.FindAttached(local, ownerName =>
        {
            var ns = prefix == null ? element.GetDefaultNamespace() : element.GetNamespaceOfPrefix(prefix);
            return ns == null ? null : _resolver.Resolve(ns.NamespaceName, ownerName);
        });
    }

    // Propriétés masquées dans l'inspecteur (Content, Tag…) mais à appliquer quand le fichier les pose
    private static DesignProperty? FindAnyAvalonia(Type type, string name)
    {
        var p = AvaloniaPropertyRegistry.Instance.GetRegistered(type).FirstOrDefault(x => x.Name == name && !x.IsReadOnly);
        if (p != null && XamlValues.IsEditable(p.PropertyType))
            return new DesignProperty(name, p.PropertyType, PropertyCatalog.CategoryBehavior, p, null);
        var pi = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
        if (pi?.SetMethod?.IsPublic == true && XamlValues.IsEditable(pi.PropertyType))
            return new DesignProperty(name, pi.PropertyType, PropertyCatalog.CategoryBehavior, null, pi);
        return null;
    }

    /// <summary>
    /// Collections écrites en éléments de propriété (onglets, items, colonnes) : chaque élément
    /// est instancié, ses attributs appliqués, et il est ajouté à la collection du contrôle vivant.
    /// </summary>
    private void ApplyCollections(MaterializedView view, XElement element, Control control, Type type)
    {
        foreach (var collection in CollectionCatalog.For(type))
        {
            var holder = DesignDocument.CollectionElement(element, collection.Name);
            if (holder == null) continue;
            System.Collections.IList? list;
            try { list = collection.Property.GetValue(control) as System.Collections.IList; }
            catch (Exception) { list = null; }
            if (list == null)
            {
                view.Diagnostics.Add(new DesignDiagnostic(element, $"{type.Name}.{collection.Name} : collection absente"));
                continue;
            }
            try { list.Clear(); }
            catch (Exception) { /* collection qui refuse Clear : on ajoute à la suite */ }
            foreach (var itemElement in holder.Elements())
            {
                var item = CreateItem(view, itemElement, collection);
                if (item == null) continue;
                try { list.Add(item); }
                catch (Exception ex)
                {
                    view.Diagnostics.Add(new DesignDiagnostic(itemElement, $"{collection.Name} : {(ex.InnerException ?? ex).Message}"));
                }
            }
        }
    }

    private object? CreateItem(MaterializedView view, XElement itemElement, DesignCollection collection)
    {
        if (itemElement.Name == CollectionCatalog.StringElement) return itemElement.Value;
        var itemType = _resolver.Resolve(itemElement.Name);
        if (itemType == null || !collection.ItemType.IsAssignableFrom(itemType))
        {
            view.Diagnostics.Add(new DesignDiagnostic(itemElement, $"{collection.Name} : type inattendu {itemElement.Name.LocalName}"));
            return null;
        }
        object item;
        try { item = Activator.CreateInstance(itemType)!; }
        catch (Exception ex)
        {
            view.Diagnostics.Add(new DesignDiagnostic(itemElement, $"{itemType.Name} : {(ex.InnerException ?? ex).Message}"));
            return null;
        }
        view.Items[itemElement] = item;
        foreach (var attribute in DesignDocument.PropertyAttributes(itemElement))
        {
            if (attribute.Name.NamespaceName == XamlTypeResolver.XamlNs || XamlValues.IsMarkupExtension(attribute.Value)) continue;
            var name = DesignDocument.XamlNameOf(attribute);
            var property = PropertyCatalog.Find(itemType, name);
            if (property == null)
            {
                view.Diagnostics.Add(new DesignDiagnostic(itemElement, $"{itemType.Name}.{name} : propriété inconnue du designer"));
                continue;
            }
            if (XamlValues.TryParse(attribute.Value, property.PropertyType, out var value, out var error) && property.TrySetValue(item, value))
                continue;
            view.Diagnostics.Add(new DesignDiagnostic(itemElement, $"{itemType.Name}.{name} : {error ?? "valeur refusée"}"));
        }
        // Contenu d'un onglet : dessiné, pas sélectionnable (il n'est pas dans la structure)
        if (itemElement.Elements().FirstOrDefault(e => !DesignDocument.IsPropertyElement(e)) is { } child
            && itemType.GetProperty("Content") is { CanWrite: true } content && typeof(Control).IsAssignableFrom(content.PropertyType))
        {
            try { content.SetValue(item, Create(view, child, null)); }
            catch (Exception) { }
        }
        return item;
    }

    /// <summary>Éléments de propriété compris : définitions de lignes/colonnes de Grid.</summary>
    private static void ApplyPropertyElements(XElement element, Control control)
    {
        if (control is not Grid grid) return;
        foreach (var pe in element.Elements().Where(DesignDocument.IsPropertyElement))
        {
            if (pe.Name.LocalName == "Grid.RowDefinitions")
            {
                grid.RowDefinitions.Clear();
                foreach (var def in pe.Elements())
                    grid.RowDefinitions.Add(new RowDefinition(ParseLength(def.Attribute("Height")?.Value)));
            }
            else if (pe.Name.LocalName == "Grid.ColumnDefinitions")
            {
                grid.ColumnDefinitions.Clear();
                foreach (var def in pe.Elements())
                    grid.ColumnDefinitions.Add(new ColumnDefinition(ParseLength(def.Attribute("Width")?.Value)));
            }
        }

        static GridLength ParseLength(string? text)
        {
            if (text == null || XamlValues.IsMarkupExtension(text)) return GridLength.Star;
            try { return GridLength.Parse(text); }
            catch (FormatException) { return GridLength.Star; }
        }
    }

    /// <summary>
    /// Un conteneur vide sans taille fixée s'effondrerait à zéro : impossible d'y déposer
    /// quoi que ce soit. On lui donne une taille de conception (sur le contrôle vivant
    /// seulement, jamais dans le fichier).
    /// </summary>
    private static void ApplyDesignTimeSize(XElement element, Control control, Type type)
    {
        if (ControlCatalog.ContainerKindOf(type) == ContainerKind.None) return;
        if (DesignDocument.ContentChildren(element).Any()) return;
        if (element.Attribute("Height") == null && element.Attribute("MinHeight") == null) control.MinHeight = 48;
        if (element.Attribute("Width") == null && element.Attribute("MinWidth") == null) control.MinWidth = 48;
    }
}

/// <summary>Cadre qui tient lieu d'élément inconnu ou impossible à instancier.</summary>
public sealed class UnknownElementPlaceholder : Control
{
    private readonly string _typeName;

    public UnknownElementPlaceholder(string typeName)
    {
        _typeName = typeName;
    }

    private FormattedText Label() => new("? " + _typeName, System.Globalization.CultureInfo.CurrentCulture,
        FlowDirection.LeftToRight, new Typeface(HDevTheme.Typography.FontFamily), HDevTheme.Typography.FontSizeCaption,
        new SolidColorBrush(HDevTheme.Text.Error));

    protected override Size MeasureOverride(Size availableSize) => new(Math.Max(120, Math.Ceiling(Label().Width) + 16), 32);

    public override void Render(DrawingContext context)
    {
        var rect = new Rect(Bounds.Size).Deflate(0.5);
        context.DrawRectangle(new SolidColorBrush(HDevTheme.Background.PanelAlt),
            new Pen(new SolidColorBrush(HDevTheme.Text.Error), 1) { DashStyle = new DashStyle(new double[] { 3, 2 }, 0) },
            rect, 3, 3);
        var text = Label();
        context.DrawText(text, new Point(8, (Bounds.Height - text.Height) / 2));
    }
}

/// <summary>Simulation d'une fenêtre : barre de titre + zone de contenu à la taille déclarée.</summary>
public sealed class DesignWindowFrame : ContentControl
{
    public const double TitleBarHeight = 34;

    public static readonly StyledProperty<string> TitleProperty =
        AvaloniaProperty.Register<DesignWindowFrame, string>(nameof(Title), "");

    public string Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public DesignWindowFrame()
    {
        Padding = new Thickness(0, TitleBarHeight, 0, 0);
        Background = new SolidColorBrush(HDevTheme.Background.Window);
        HorizontalAlignment = HorizontalAlignment.Left;
        VerticalAlignment = VerticalAlignment.Top;
        if (double.IsNaN(Width)) Width = 800;
        if (double.IsNaN(Height)) Height = 600;
        Template = new Avalonia.Controls.Templates.FuncControlTemplate<DesignWindowFrame>((frame, _) =>
            new ContentPresenter
            {
                Name = "PART_ContentPresenter",
                [!ContentPresenter.ContentProperty] = frame[!ContentProperty],
                [!ContentPresenter.PaddingProperty] = frame[!PaddingProperty],
            });
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Background ?? Brushes.Transparent, new Rect(Bounds.Size));
        var bar = new Rect(0, 0, Bounds.Width, TitleBarHeight);
        context.FillRectangle(new SolidColorBrush(HDevTheme.Background.Toolbar), bar);
        context.DrawLine(new Pen(new SolidColorBrush(HDevTheme.Border.Default), 1),
            new Point(0, TitleBarHeight - 0.5), new Point(Bounds.Width, TitleBarHeight - 0.5));
        var text = new FormattedText(Title, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(HDevTheme.Typography.FontFamily, FontStyle.Normal, FontWeight.SemiBold),
            HDevTheme.Typography.FontSizeBody, new SolidColorBrush(HDevTheme.Text.Primary));
        context.DrawText(text, new Point((Bounds.Width - text.Width) / 2, (TitleBarHeight - text.Height) / 2));
    }
}
