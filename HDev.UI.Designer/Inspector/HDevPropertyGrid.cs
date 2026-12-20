using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using HDev.UI.Controls;
using HDev.UI.Controls.Theme;
using HDev.UI.Designer.Model;
using HDev.UI.Designer.Surface;

namespace HDev.UI.Designer.Inspector;

/// <summary>
/// L'inspecteur de propriétés (équivalent PropertyGridControl) : les propriétés
/// de l'élément sélectionné, rangées par rubrique, éditées avec les contrôles HDev.
///
/// Une propriété posée dans le fichier s'affiche en gras avec un bouton « × » qui
/// la retire ; une propriété non posée montre sa valeur effective en filigrane.
/// Une saisie invalide passe le champ en erreur et n'écrit rien dans le fichier.
/// </summary>
public sealed class HDevPropertyGrid : UserControl
{
    private const double LabelWidth = 132;

    private readonly StackPanel _rows = new() { Spacing = 2, Margin = new Thickness(8, 4, 8, 12) };
    private readonly TextBlock _header = new();
    private readonly TextBlock _subHeader = new();
    private readonly HDevTextBox _filter = new() { Placeholder = "Filtrer les propriétés" };
    private readonly HDevChip _onlySet = new() { Text = "Définies", IsCheckable = true, Margin = new Thickness(6, 0, 0, 0) };
    private readonly List<PropertyRow> _propertyRows = new();
    private DesignDocument? _document;
    private XElement? _element;
    private Type? _type;
    private Type? _parentType;
    private Control? _live;

    public HDevPropertyGrid()
    {
        _header.FontSize = HDevTheme.Typography.FontSizeSubtitle;
        _header.FontWeight = FontWeight.SemiBold;
        _header.Margin = new Thickness(10, 10, 10, 0);
        _subHeader.FontSize = HDevTheme.Typography.FontSizeCaption;
        _subHeader.Margin = new Thickness(10, 0, 10, 8);
        _subHeader.TextTrimming = TextTrimming.CharacterEllipsis;
        _filter.TextChanged += (_, _) => ApplyFilter();
        _onlySet.CheckedChanged += (_, _) => ApplyFilter();
        ToolTip.SetTip(_onlySet, "N'afficher que les propriétés écrites dans le fichier");

        var filterRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(8, 0, 8, 6) };
        Grid.SetColumn(_onlySet, 1);
        filterRow.Children.Add(_filter);
        filterRow.Children.Add(_onlySet);

        var layout = new DockPanel();
        var top = new StackPanel { Children = { _header, _subHeader, filterRow } };
        DockPanel.SetDock(top, Dock.Top);
        layout.Children.Add(top);
        layout.Children.Add(new ScrollViewer
        {
            Content = _rows,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        });
        Content = layout;
        ApplyTheme();
        HDevTheme.VariantChanged += (_, _) => { ApplyTheme(); Rebuild(); };
    }

    private void ApplyTheme()
    {
        Background = new SolidColorBrush(HDevTheme.Background.Panel);
        _header.Foreground = new SolidColorBrush(HDevTheme.Text.Primary);
        _subHeader.Foreground = new SolidColorBrush(HDevTheme.Text.Secondary);
    }

    /// <summary>Affiche les propriétés de <paramref name="element"/> (null : inspecteur vide).</summary>
    public void Show(DesignDocument? document, XElement? element, MaterializedView? view)
    {
        var type = element != null ? view?.TypeOf(element) : null;
        var parentType = element?.Parent != null ? view?.TypeOf(element.Parent) : null;
        var live = element != null ? view?.ControlOf(element) : null;
        var sameShape = element == _element && type == _type && parentType == _parentType && document == _document;
        _document = document;
        _element = element;
        _type = type;
        _parentType = parentType;
        _live = live;
        if (sameShape && _propertyRows.Count > 0) Refresh();
        else Rebuild();
    }

    private void Rebuild()
    {
        _rows.Children.Clear();
        _propertyRows.Clear();
        if (_document == null || _element == null)
        {
            _header.Text = "Aucune sélection";
            _subHeader.Text = "Cliquez un contrôle sur la surface";
            return;
        }

        _header.Text = _element.Name.LocalName;
        _subHeader.Text = _type?.FullName ?? "Type inconnu du designer : propriétés en lecture seule";

        // x:Name d'abord : c'est par lui que le code-behind retrouve le contrôle
        AddRow(new PropertyRow(this, "x:Name", typeof(string), null), null);

        if (_type == null)
        {
            foreach (var a in DesignDocument.PropertyAttributes(_element))
                AddRow(new PropertyRow(this, DesignDocument.XamlNameOf(a), typeof(string), null), null);
            Refresh();
            return;
        }

        string? category = null;
        foreach (var property in PropertyCatalog.For(_type, _parentType))
        {
            if (property.Category != category)
            {
                category = property.Category;
                _rows.Children.Add(CategoryHeader(category));
            }
            AddRow(new PropertyRow(this, property.XamlName, property.PropertyType, property), category);
        }

        // Attributs posés que le catalogue ne propose pas ({Binding} sur un événement, propriété exotique) : visibles quand même
        var known = _propertyRows.Select(r => r.XamlName).ToHashSet();
        var extra = DesignDocument.PropertyAttributes(_element).Select(DesignDocument.XamlNameOf).Where(n => !known.Contains(n)).ToList();
        if (extra.Count > 0)
        {
            _rows.Children.Add(CategoryHeader("Autres attributs"));
            foreach (var name in extra)
                AddRow(new PropertyRow(this, name, typeof(string), null), "Autres attributs");
        }
        Refresh();
        ApplyFilter();
    }

    private void AddRow(PropertyRow row, string? category)
    {
        row.Category = category;
        _propertyRows.Add(row);
        _rows.Children.Add(row.Root);
    }

    private static Control CategoryHeader(string text) => new TextBlock
    {
        Text = text.ToUpperInvariant(),
        FontSize = HDevTheme.Typography.FontSizeMicro,
        FontWeight = FontWeight.SemiBold,
        Foreground = new SolidColorBrush(HDevTheme.Text.Secondary),
        Margin = new Thickness(2, 12, 0, 4),
        Tag = "category",
    };

    /// <summary>Remet les valeurs à jour sans reconstruire (le champ en cours de saisie est préservé).</summary>
    private void Refresh()
    {
        foreach (var row in _propertyRows) row.Refresh();
        if (_onlySet.IsChecked) ApplyFilter();
    }

    /// <summary>N'afficher que les propriétés écrites dans le fichier.</summary>
    public bool ShowOnlySet
    {
        get => _onlySet.IsChecked;
        set { _onlySet.IsChecked = value; ApplyFilter(); }
    }

    /// <summary>Noms des lignes visibles (tests).</summary>
    internal IEnumerable<string> VisibleRows => _propertyRows.Where(r => r.Root.IsVisible).Select(r => r.XamlName);

    private void ApplyFilter()
    {
        var f = _filter.Text?.Trim() ?? "";
        var onlySet = _onlySet.IsChecked;
        foreach (var row in _propertyRows)
            row.Root.IsVisible = (f.Length == 0 || row.XamlName.Contains(f, StringComparison.OrdinalIgnoreCase))
                                 && (!onlySet || row.IsSet);
        // Une rubrique sans ligne visible disparaît
        Control? header = null;
        var anyVisible = false;
        foreach (var child in _rows.Children)
        {
            if (child is TextBlock { Tag: "category" })
            {
                if (header != null) header.IsVisible = anyVisible;
                header = child;
                anyVisible = false;
            }
            else if (child.IsVisible) anyVisible = true;
        }
        if (header != null) header.IsVisible = anyVisible;
    }

    // ═══════════════════════════════════════════════════════════════
    // UNE LIGNE
    // ═══════════════════════════════════════════════════════════════

    private sealed class PropertyRow
    {
        private readonly HDevPropertyGrid _owner;
        private readonly DesignProperty? _property;
        private readonly Type _type;
        private readonly TextBlock _label;
        private readonly HDevIconButton _reset;
        private readonly HDevTextBox? _text;
        private readonly HDevCheckBox? _check;
        private readonly HDevComboBox? _combo;
        private readonly Border? _swatch;
        private bool _updating;

        public PropertyRow(HDevPropertyGrid owner, string xamlName, Type type, DesignProperty? property)
        {
            _owner = owner;
            XamlName = xamlName;
            _property = property;
            _type = Nullable.GetUnderlyingType(type) ?? type;

            _label = new TextBlock
            {
                Text = xamlName,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                FontSize = HDevTheme.Typography.FontSizeDense,
                Margin = new Thickness(2, 0, 6, 0),
            };
            ToolTip.SetTip(_label, $"{xamlName} : {FriendlyName(type)}");

            _reset = new HDevIconButton { Icon = HDevIcon.Close, Variant = ButtonVariant.Ghost, Size = ButtonSize.Small, VerticalAlignment = VerticalAlignment.Center };
            ToolTip.SetTip(_reset, "Retirer l'attribut (revenir à la valeur par défaut)");
            _reset.Click += (_, _) => Commit(null);

            Control editor;
            if (_type == typeof(bool))
            {
                _check = new HDevCheckBox { VerticalAlignment = VerticalAlignment.Center };
                _check.CheckedChanged += (_, value) =>
                {
                    if (!_updating) Commit(value == true ? "True" : "False");
                };
                editor = _check;
            }
            else if (_type.IsEnum)
            {
                _combo = new HDevComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
                _combo.Properties.Items.AddRange(Enum.GetNames(_type));
                _combo.EditValueChanged += (_, _) =>
                {
                    if (!_updating && _combo.EditValue is string s) Commit(s);
                };
                editor = _combo;
            }
            else
            {
                _text = new HDevTextBox();
                _text.AddHandler(InputElement.KeyDownEvent, (_, e) =>
                {
                    if (e.Key == Key.Enter) { CommitText(); e.Handled = true; }
                    else if (e.Key == Key.Escape) { Refresh(force: true); e.Handled = true; }
                }, RoutingStrategies.Tunnel);
                _text.AddHandler(InputElement.LostFocusEvent, (_, _) => CommitText(), RoutingStrategies.Bubble);

                if (_type == typeof(Color) || typeof(IBrush).IsAssignableFrom(_type))
                {
                    _swatch = new Border
                    {
                        Width = 18, Height = 18, CornerRadius = new CornerRadius(3),
                        BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 6, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    var dock = new DockPanel();
                    DockPanel.SetDock(_swatch, Dock.Left);
                    dock.Children.Add(_swatch);
                    dock.Children.Add(_text);
                    editor = dock;
                }
                else editor = _text;
            }

            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions($"{LabelWidth},*,28"), MinHeight = 30 };
            Grid.SetColumn(editor, 1);
            Grid.SetColumn(_reset, 2);
            grid.Children.Add(_label);
            grid.Children.Add(editor);
            grid.Children.Add(_reset);
            Root = grid;
        }

        public string XamlName { get; }

        /// <summary>La propriété est écrite dans le fichier.</summary>
        public bool IsSet => FileValue != null;
        public string? Category { get; set; }
        public Control Root { get; }

        private string? FileValue
            => _owner._element == null || _owner._document == null ? null : SafeGet();

        private string? SafeGet()
        {
            try { return _owner._document!.GetAttribute(_owner._element!, XamlName); }
            catch (ArgumentException) { return null; }
        }

        public void Refresh(bool force = false)
        {
            var value = FileValue;
            var isSet = value != null;
            _label.FontWeight = isSet ? FontWeight.SemiBold : FontWeight.Normal;
            _label.Foreground = new SolidColorBrush(isSet ? HDevTheme.Text.Primary : HDevTheme.Text.Secondary);
            _reset.IsVisible = isSet;
            var effective = _property != null && _owner._live != null ? _property.GetValue(_owner._live) : null;

            _updating = true;
            try
            {
                if (_check != null)
                {
                    var b = value != null ? bool.TryParse(value, out var parsed) && parsed : effective is true;
                    _check.IsChecked = b;
                }
                else if (_combo != null)
                {
                    var text = value ?? (effective != null ? effective.ToString() : null);
                    _combo.EditValue = text;
                }
                else if (_text != null && (force || !_text.IsKeyboardFocusWithin))
                {
                    _text.Text = value ?? "";
                    _text.Placeholder = value == null ? XamlValues.Format(effective) : null;
                    _text.HasError = false;
                    ToolTip.SetTip(_text, null);
                    if (_swatch != null)
                    {
                        var color = TryColor(value) ?? (effective is ISolidColorBrush sb ? sb.Color : effective is Color c ? c : (Color?)null);
                        _swatch.Background = color != null ? new SolidColorBrush(color.Value) : null;
                        _swatch.BorderBrush = new SolidColorBrush(HDevTheme.Border.Input);
                    }
                }
            }
            finally
            {
                _updating = false;
            }
        }

        private static Color? TryColor(string? text)
            => text != null && !XamlValues.IsMarkupExtension(text) && Color.TryParse(text, out var c) ? c : null;

        private void CommitText()
        {
            if (_text == null || _updating) return;
            var text = _text.Text ?? "";
            if (text == (FileValue ?? "")) return;
            if (text.Length == 0)
            {
                Commit(null);
                return;
            }
            if (!XamlValues.IsMarkupExtension(text) && _property != null
                && !XamlValues.TryParse(text, _property.PropertyType, out _, out var error))
            {
                _text.HasError = true;
                ToolTip.SetTip(_text, error);
                return;
            }
            Commit(text);
        }

        private void Commit(string? value)
        {
            if (_owner._document == null || _owner._element == null) return;
            if (value == FileValue) return;
            try
            {
                _owner._document.SetAttribute(_owner._element, XamlName, value);
            }
            catch (ArgumentException ex)
            {
                if (_text != null)
                {
                    _text.HasError = true;
                    ToolTip.SetTip(_text, ex.Message);
                }
            }
        }

        private static string FriendlyName(Type type)
        {
            var u = Nullable.GetUnderlyingType(type);
            return u != null ? u.Name + "?" : type.Name;
        }
    }
}
