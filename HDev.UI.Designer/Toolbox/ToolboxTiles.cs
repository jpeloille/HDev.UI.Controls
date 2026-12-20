using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using HDev.UI.Controls;
using HDev.UI.Controls.Theme;
using HDev.UI.Designer.Model;

namespace HDev.UI.Designer.Toolbox;

/// <summary>
/// Les tuiles de la boîte à outils : une rubrique repliable par catégorie (nom et
/// nombre de contrôles), deux tuiles par ligne (pictogramme et nom).
///
/// Clic sur une tuile : l'outil est armé (re-clic : désarmé). Double-clic : demande
/// d'insertion dans la sélection. Glisser une tuile : <see cref="DragMoved"/> pendant
/// le geste, <see cref="DragEnded"/> au relâcher, l'hôte pose le contrôle où il tombe.
/// </summary>
public sealed class ToolboxTiles : Control
{
    public const double HeaderHeight = 30;
    public const double TileHeight = 58;
    public const double Gap = 4;
    public const double Padding = 10;
    private const double DragThreshold = 4;

    private readonly ControlCatalog _catalog;
    private readonly HashSet<string> _collapsed = new();
    private readonly List<(Rect Rect, string Category, ToolboxItem? Item, int Count)> _layout = new();
    private string _filter = "";
    private ToolboxItem? _selected;
    private object? _hover;
    private ToolboxItem? _pressed;
    private Point _pressPoint;
    private bool _dragging;

    public ToolboxTiles(ControlCatalog catalog)
    {
        _catalog = catalog;
        ClipToBounds = true;
        HDevTheme.VariantChanged += (_, _) => InvalidateVisual();
    }

    /// <summary>L'outil armé (null : aucun).</summary>
    public ToolboxItem? SelectedItem
    {
        get => _selected;
        set
        {
            if (_selected == value) return;
            _selected = value;
            InvalidateVisual();
            SelectedItemChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public event EventHandler? SelectedItemChanged;

    /// <summary>Double-clic sur une tuile.</summary>
    public event EventHandler<ToolboxItem>? ItemActivated;

    /// <summary>Une tuile est glissée (après le seuil de 4 px).</summary>
    public event EventHandler<ToolboxDragEventArgs>? DragMoved;

    /// <summary>La tuile glissée est relâchée.</summary>
    public event EventHandler<ToolboxDragEventArgs>? DragEnded;

    /// <summary>Le glisser est abandonné (capture perdue).</summary>
    public event EventHandler? DragCancelled;

    /// <summary>Texte de recherche : nom affiché ou nom du type. Les rubriques s'ouvrent toutes pendant une recherche.</summary>
    public string Filter
    {
        get => _filter;
        set
        {
            _filter = value?.Trim() ?? "";
            InvalidateMeasure();
            InvalidateVisual();
        }
    }

    /// <summary>Le catalogue a changé (contrôles du projet ajoutés) : on redessine.</summary>
    public void Refresh()
    {
        InvalidateMeasure();
        InvalidateVisual();
    }

    public bool IsCollapsed(string category) => _collapsed.Contains(category);

    public void SetCollapsed(string category, bool collapsed)
    {
        if (collapsed) _collapsed.Add(category); else _collapsed.Remove(category);
        InvalidateMeasure();
        InvalidateVisual();
    }

    /// <summary>Les contrôles visibles avec le filtre courant (rubriques repliées comprises).</summary>
    public IEnumerable<ToolboxItem> MatchingItems() => _catalog.Items.Where(Matches);

    private bool Matches(ToolboxItem item)
        => _filter.Length == 0
           || item.DisplayName.Contains(_filter, StringComparison.CurrentCultureIgnoreCase)
           || item.Type.Name.Contains(_filter, StringComparison.OrdinalIgnoreCase);

    // ═══════════════════════════════════════════════════════════════
    // DISPOSITION
    // ═══════════════════════════════════════════════════════════════

    private double BuildLayout(double width)
    {
        _layout.Clear();
        var y = 0.0;
        var tileWidth = Math.Max(40, (width - 2 * Padding - Gap) / 2);
        foreach (var group in _catalog.ByCategory())
        {
            var items = group.Where(Matches).ToList();
            if (items.Count == 0) continue;
            _layout.Add((new Rect(0, y, width, HeaderHeight), group.Key, null, items.Count));
            y += HeaderHeight;
            if (_filter.Length == 0 && _collapsed.Contains(group.Key)) continue;
            for (var i = 0; i < items.Count; i++)
            {
                var col = i % 2;
                var row = i / 2;
                var rect = new Rect(Padding + col * (tileWidth + Gap), y + row * (TileHeight + Gap), tileWidth, TileHeight);
                _layout.Add((rect, group.Key, items[i], 0));
            }
            y += (items.Count + 1) / 2 * (TileHeight + Gap) + 6;
        }
        return y + 8;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? 248 : availableSize.Width;
        return new Size(width, BuildLayout(width));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        BuildLayout(finalSize.Width);
        return finalSize;
    }

    /// <summary>Rectangle d'une tuile (pour les tests et l'accessibilité), null si elle n'est pas affichée.</summary>
    public Rect? TileRect(ToolboxItem item)
    {
        foreach (var entry in _layout)
            if (entry.Item == item) return entry.Rect;
        return null;
    }

    public Rect? HeaderRect(string category)
    {
        foreach (var entry in _layout)
            if (entry.Item == null && entry.Category == category) return entry.Rect;
        return null;
    }

    private (string Category, ToolboxItem? Item)? EntryAt(Point p)
    {
        foreach (var entry in _layout)
            if (entry.Rect.Contains(p)) return (entry.Category, entry.Item);
        return null;
    }

    // ═══════════════════════════════════════════════════════════════
    // SOURIS
    // ═══════════════════════════════════════════════════════════════

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var point = e.GetPosition(this);
        if (EntryAt(point) is not { } entry) return;
        e.Handled = true;
        if (entry.Item == null)
        {
            SetCollapsed(entry.Category, !_collapsed.Contains(entry.Category));
            return;
        }
        if (e.ClickCount >= 2)
        {
            _pressed = null;
            ItemActivated?.Invoke(this, entry.Item);
            return;
        }
        _pressed = entry.Item;
        _pressPoint = point;
        _dragging = false;
        e.Pointer.Capture(this);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var point = e.GetPosition(this);
        if (_pressed != null)
        {
            if (!_dragging && Distance(point, _pressPoint) >= DragThreshold)
            {
                _dragging = true;
                SelectedItem = _pressed;
            }
            if (_dragging) DragMoved?.Invoke(this, new ToolboxDragEventArgs(_pressed, e));
            return;
        }
        var hover = EntryAt(point) is { } entry ? (object?)entry.Item ?? entry.Category : null;
        if (!Equals(hover, _hover))
        {
            _hover = hover;
            Cursor = hover != null ? new Cursor(StandardCursorType.Hand) : Cursor.Default;
            InvalidateVisual();
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        var item = _pressed;
        var dragging = _dragging;
        // Les drapeaux tombent avant de rendre la capture : sa perte ne doit pas passer pour un abandon
        _pressed = null;
        _dragging = false;
        e.Pointer.Capture(null);
        if (item == null) return;
        if (dragging)
        {
            DragEnded?.Invoke(this, new ToolboxDragEventArgs(item, e));
            return;
        }
        SelectedItem = SelectedItem == item ? null : item;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_dragging) DragCancelled?.Invoke(this, EventArgs.Empty);
        _dragging = false;
        _pressed = null;
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_hover == null) return;
        _hover = null;
        InvalidateVisual();
    }

    private static double Distance(Point a, Point b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    // ═══════════════════════════════════════════════════════════════
    // RENDU
    // ═══════════════════════════════════════════════════════════════

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(new SolidColorBrush(HDevTheme.Background.Panel), new Rect(Bounds.Size));
        var typeface = new Typeface(HDevTheme.Typography.FontFamily);
        var bold = new Typeface(HDevTheme.Typography.FontFamily, FontStyle.Normal, FontWeight.SemiBold);
        var text = HDevTheme.Text.Primary;
        var secondary = HDevTheme.Text.Secondary;
        var accent = HDevTheme.Accent.Primary;

        foreach (var (rect, category, item, count) in _layout)
        {
            if (item == null)
            {
                if (Equals(_hover, category))
                    context.FillRectangle(new SolidColorBrush(HDevTheme.Background.ControlHover), rect);
                var open = _filter.Length > 0 || !_collapsed.Contains(category);
                HDevIcons.Draw(context, open ? HDevIcon.ChevronDown : HDevIcon.ChevronRight,
                    new Point(rect.X + Padding + 6, rect.Center.Y), 12, secondary);
                var title = Text(category, bold, HDevTheme.Typography.FontSizeDense, text);
                context.DrawText(title, new Point(rect.X + Padding + 18, rect.Center.Y - title.Height / 2));
                var n = Text(count.ToString(CultureInfo.CurrentCulture), typeface, HDevTheme.Typography.FontSizeMicro, secondary);
                context.DrawText(n, new Point(rect.Right - Padding - n.Width, rect.Center.Y - n.Height / 2));
                continue;
            }

            var selected = item == _selected;
            var hovered = Equals(_hover, item);
            var fill = selected ? HDevTheme.Background.Selection
                : hovered ? HDevTheme.Background.ControlHover
                : HDevTheme.Background.PanelAlt;
            var border = selected ? new Pen(new SolidColorBrush(accent), 1) : null;
            context.DrawRectangle(new SolidColorBrush(fill), border, rect.Deflate(0.5), 6, 6);

            var glyph = ToolboxGlyphs.GeometryFor(item);
            const double glyphSize = 22;
            var scale = glyphSize / ToolboxGlyphs.GridSize;
            var origin = new Point(rect.Center.X - glyphSize / 2, rect.Y + 9);
            using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(origin.X, origin.Y)))
            {
                var pen = new Pen(new SolidColorBrush(selected ? accent : secondary), 1.6 / scale)
                {
                    LineCap = PenLineCap.Round,
                    LineJoin = PenLineJoin.Round,
                };
                context.DrawGeometry(null, pen, glyph);
            }

            var label = Text(item.DisplayName, typeface, HDevTheme.Typography.FontSizeCaption, text);
            label.MaxTextWidth = rect.Width - 8;
            label.MaxLineCount = 1;
            label.Trimming = TextTrimming.CharacterEllipsis;
            label.TextAlignment = TextAlignment.Center;
            context.DrawText(label, new Point(rect.X + 4, rect.Bottom - label.Height - 7));
        }
    }

    private static FormattedText Text(string text, Typeface typeface, double size, Color color)
        => new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, size, new SolidColorBrush(color));
}

/// <summary>Un glisser de tuile : le contrôle et l'événement souris (pour situer le point sur la surface).</summary>
public sealed class ToolboxDragEventArgs(ToolboxItem item, PointerEventArgs pointer) : EventArgs
{
    public ToolboxItem Item { get; } = item;
    public PointerEventArgs Pointer { get; } = pointer;
}
