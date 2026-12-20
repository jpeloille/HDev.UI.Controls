using System.Globalization;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using HDev.UI.Controls.Theme;
using HDev.UI.Designer.Model;

namespace HDev.UI.Designer.Surface;

/// <summary>Où un contrôle déplacé ou créé va atterrir.</summary>
public sealed record DropTarget(XElement Container, int Index, Rect Indicator, bool IndicatorIsLine,
    Point? CanvasPosition = null, int? GridRow = null, int? GridColumn = null);

/// <summary>
/// La surface de conception : les vrais contrôles de la vue, et par-dessus une
/// couche d'édition qui gère sélection, déplacement, redimensionnement et pose
/// depuis la boîte à outils.
///
/// Les contrôles vivants ne reçoivent jamais la souris (IsHitTestVisible = false) :
/// un bouton ne se clique pas, il se sélectionne. Toute modification passe par le
/// <see cref="DesignDocument"/> ; la surface se reconstruit à chaque changement.
/// Pendant un glisser, seul le contrôle vivant bouge (aperçu) ; le fichier n'est
/// modifié qu'au relâcher, en une seule entrée d'annulation.
/// </summary>
public sealed class HDevDesignSurface : UserControl
{
    public const double ArtboardMargin = 32;

    private readonly ScrollViewer _scroll;
    private readonly LayoutTransformControl _zoomHost;
    private readonly DotGrid _dots;
    private double _zoom = 1;
    private readonly Border _artboard;
    private readonly DesignOverlay _overlay;
    private readonly DesignMaterializer _materializer;
    private DesignDocument? _document;
    private XElement? _selected;
    private ToolboxItem? _activeTool;

    public HDevDesignSurface(XamlTypeResolver resolver)
    {
        Resolver = resolver;
        _materializer = new DesignMaterializer(resolver);
        _artboard = new Border
        {
            Margin = new Thickness(ArtboardMargin),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            BoxShadow = new BoxShadows(new BoxShadow { OffsetY = 1, Blur = 6, Color = Color.FromArgb(40, 0, 0, 0) }),
        };
        _overlay = new DesignOverlay(this);
        var content = new Grid();
        content.Children.Add(_artboard);
        content.Children.Add(_overlay);
        // Le zoom s'applique à la vue ET à la couche d'édition : les coordonnées de la souris
        // restent dans le repère de la vue, rien d'autre n'a à connaître le facteur.
        _zoomHost = new LayoutTransformControl { Child = content };
        _scroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Content = _zoomHost,
            Background = Brushes.Transparent,
        };
        _dots = new DotGrid();
        Content = new Panel { Children = { _dots, _scroll } };
        AddHandler(PointerWheelChangedEvent, OnWheel, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        ApplyTheme();
        HDevTheme.VariantChanged += (_, _) => { ApplyTheme(); Rebuild(); };
    }

    public XamlTypeResolver Resolver { get; }

    /// <summary>Pas de la grille d'aimantation dans un Canvas (0 = désactivée).</summary>
    public double SnapSize { get; set; } = 4;

    public MaterializedView? View { get; private set; }

    public event EventHandler? SelectionChanged;
    public event EventHandler? ActiveToolChanged;
    public event EventHandler? ViewRebuilt;

    public DesignDocument? Document
    {
        get => _document;
        set
        {
            if (_document == value) return;
            if (_document != null) _document.Changed -= OnDocumentChanged;
            _document = value;
            if (_document != null) _document.Changed += OnDocumentChanged;
            _selected = null;
            Rebuild();
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public XElement? SelectedElement
    {
        get => _selected;
        set
        {
            if (_selected == value) return;
            _selected = value;
            _selectedPath = value != null ? DesignDocument.PathOf(value) : null;
            _overlay.InvalidateVisual();
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Outil armé depuis la boîte à outils : le prochain clic sur la surface le pose.</summary>
    public ToolboxItem? ActiveTool
    {
        get => _activeTool;
        set
        {
            if (_activeTool == value) return;
            _activeTool = value;
            _overlay.Cursor = value == null ? Cursor.Default : new Cursor(StandardCursorType.Cross);
            ActiveToolChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    internal DesignOverlay Overlay => _overlay;

    private void ApplyTheme()
    {
        _artboard.Background = new SolidColorBrush(HDevTheme.Background.Window);
        _dots.InvalidateVisual();
    }

    // ═══════════════════════════════════════════════════════════════
    // ZOOM
    // ═══════════════════════════════════════════════════════════════

    /// <summary>Paliers du zoom (Ctrl+molette, boutons − et +).</summary>
    public static readonly double[] ZoomLevels = { 0.25, 0.33, 0.5, 0.67, 0.75, 0.9, 1, 1.1, 1.25, 1.5, 2, 3, 4 };

    /// <summary>Facteur d'affichage de la vue (1 = 100 %), borné à 25–400 %.</summary>
    public double Zoom
    {
        get => _zoom;
        set
        {
            var z = Math.Clamp(value, ZoomLevels[0], ZoomLevels[^1]);
            if (Math.Abs(z - _zoom) < 0.001) return;
            _zoom = z;
            _zoomHost.LayoutTransform = Math.Abs(z - 1) < 0.001 ? null : new ScaleTransform(z, z);
            ZoomChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public event EventHandler? ZoomChanged;

    public void ZoomIn() => Zoom = ZoomLevels.FirstOrDefault(l => l > _zoom + 0.001, ZoomLevels[^1]);

    public void ZoomOut() => Zoom = ZoomLevels.LastOrDefault(l => l < _zoom - 0.001, ZoomLevels[0]);

    private void OnWheel(object? sender, PointerWheelEventArgs e)
    {
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control)) return;
        if (e.Delta.Y > 0) ZoomIn(); else if (e.Delta.Y < 0) ZoomOut();
        e.Handled = true;
    }

    // ═══════════════════════════════════════════════════════════════
    // DÉPÔT DEPUIS LA BOÎTE À OUTILS
    // ═══════════════════════════════════════════════════════════════

    /// <summary>Montre où tomberait <paramref name="item"/> lâché en <paramref name="point"/> (repère de la couche d'édition).</summary>
    public void PreviewExternalDrop(ToolboxItem item, Point point)
    {
        var inside = new Rect(_overlay.Bounds.Size).Contains(point);
        _overlay.SetExternalDrop(item, inside ? ComputeDrop(point, null) : null);
    }

    /// <summary>Pose <paramref name="item"/> en <paramref name="point"/> ; null si le point n'est sur aucun conteneur libre.</summary>
    public XElement? CommitExternalDrop(ToolboxItem item, Point point)
    {
        _overlay.SetExternalDrop(null, null);
        if (!new Rect(_overlay.Bounds.Size).Contains(point)) return null;
        var target = ComputeDrop(point, null);
        if (target == null) return null;
        var element = Place(item, target);
        _overlay.Focus();
        return element;
    }

    public void ClearExternalDrop() => _overlay.SetExternalDrop(null, null);

    /// <summary>Phrase qui décrit un point de dépôt : « StackPanel, position 3 », « Grid, ligne 1, colonne 2 »…</summary>
    public string DescribeDrop(DropTarget drop)
    {
        var name = drop.Container.Name.LocalName;
        if (drop.CanvasPosition is { } p)
            return $"{name}, X {Format(p.X)} · Y {Format(p.Y)}";
        if (drop.GridRow is { } row)
            return $"{name}, ligne {row}, colonne {drop.GridColumn ?? 0}";
        if (!drop.IndicatorIsLine) return $"dans {name}";
        return $"{name}, position {drop.Index + 1}";
    }

    private void OnDocumentChanged(object? sender, EventArgs e)
    {
        Rebuild();
        // Annuler/rétablir et rechargement remplacent tout l'arbre XML : la sélection
        // est retrouvée par son chemin d'index depuis la racine.
        if (_selected != null && _selected.Document != _document!.Xml)
        {
            _selected = _selectedPath != null ? _document.FindByPath(_selectedPath) : null;
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
        _selectedPath = _selected != null ? DesignDocument.PathOf(_selected) : null;
    }

    private int[]? _selectedPath;

    /// <summary>Reconstruit les contrôles vivants depuis le document.</summary>
    public void Rebuild()
    {
        if (View?.Root != null) View.Root.LayoutUpdated -= OnViewLayoutUpdated;
        if (_document == null)
        {
            View = null;
            _artboard.Child = null;
        }
        else
        {
            View = _materializer.Build(_document);
            View.Root.IsHitTestVisible = false;
            View.Root.LayoutUpdated += OnViewLayoutUpdated;
            _artboard.Child = View.Root;
        }
        _overlay.InvalidateVisual();
        ViewRebuilt?.Invoke(this, EventArgs.Empty);
    }

    private void OnViewLayoutUpdated(object? sender, EventArgs e) => _overlay.InvalidateVisual();

    // ═══════════════════════════════════════════════════════════════
    // GÉOMÉTRIE
    // ═══════════════════════════════════════════════════════════════

    /// <summary>Rectangle d'un élément dans le repère de la couche d'édition, ou null s'il n'est pas affiché.</summary>
    public Rect? RectOf(XElement element)
    {
        var control = View?.ControlOf(element);
        if (control == null || !control.IsEffectivelyVisible) return null;
        var origin = control.TranslatePoint(new Point(0, 0), _overlay);
        return origin == null ? null : new Rect(origin.Value, control.Bounds.Size);
    }

    public ContainerKind KindOf(XElement element) => ControlCatalog.ContainerKindOf(View?.TypeOf(element));

    /// <summary>Élément le plus profond sous <paramref name="point"/>.</summary>
    public XElement? HitTest(Point point, XElement? excludeSubtree = null, bool containersOnly = false)
    {
        if (_document == null || View == null) return null;
        XElement? hit = null;
        foreach (var element in _document.AllElements())
        {
            if (excludeSubtree != null && (element == excludeSubtree || DesignDocument.IsAncestorOf(excludeSubtree, element)))
                continue;
            if (containersOnly && !AcceptsChild(element, excludeSubtree)) continue;
            if (RectOf(element) is { } r && r.Contains(point)) hit = element;
        }
        return hit;
    }

    private bool AcceptsChild(XElement container, XElement? moving)
        => KindOf(container) switch
        {
            ContainerKind.Multiple => true,
            ContainerKind.Single => !DesignDocument.ContentChildren(container).Any(c => c != moving),
            _ => false,
        };

    /// <summary>Où atterrirait un contrôle lâché en <paramref name="point"/> (<paramref name="moving"/> : celui qu'on déplace).</summary>
    public DropTarget? ComputeDrop(Point point, XElement? moving, Vector grabOffset = default)
    {
        if (_document == null || View == null) return null;
        var container = HitTest(point, moving, containersOnly: true);
        if (container == null) return null;
        var rect = RectOf(container)!.Value;
        var control = View.ControlOf(container)!;
        var children = DesignDocument.ContentChildren(container).ToList();

        if (KindOf(container) == ContainerKind.Single)
            return new DropTarget(container, 0, rect, IndicatorIsLine: false);

        if (control is Canvas)
        {
            var pos = Snap(point - grabOffset - rect.TopLeft);
            return new DropTarget(container, children.Count, rect, false, CanvasPosition: new Point(Math.Max(0, pos.X), Math.Max(0, pos.Y)));
        }

        if (control is Grid grid)
        {
            var (row, rowRect) = Cell(grid.RowDefinitions.Select(d => d.ActualHeight).ToList(), point.Y - rect.Y, rect.Height);
            var (col, colRect) = Cell(grid.ColumnDefinitions.Select(d => d.ActualWidth).ToList(), point.X - rect.X, rect.Width);
            var cell = new Rect(rect.X + colRect.Start, rect.Y + rowRect.Start, colRect.Length, rowRect.Length);
            return new DropTarget(container, children.Count, cell, false, GridRow: row, GridColumn: col);
        }

        // Panneaux à flux (StackPanel, WrapPanel, DockPanel) : position d'insertion entre deux enfants
        var horizontal = control is StackPanel { Orientation: Orientation.Horizontal } or WrapPanel;
        var others = children.Where(c => c != moving).Select(c => (Element: c, Rect: RectOf(c))).Where(c => c.Rect != null).ToList();
        foreach (var (element, r) in others)
        {
            var before = horizontal
                ? control is WrapPanel ? point.Y < r!.Value.Bottom && point.X < r.Value.Center.X : point.X < r!.Value.Center.X
                : point.Y < r!.Value.Center.Y;
            if (!before) continue;
            var line = horizontal
                ? new Rect(r.Value.X - 1, r.Value.Y, 2, r.Value.Height)
                : new Rect(r.Value.X, r.Value.Y - 1, r.Value.Width, 2);
            return new DropTarget(container, children.IndexOf(element), line, IndicatorIsLine: true);
        }
        var lastRect = others.Count > 0 ? others[^1].Rect!.Value : (Rect?)null;
        var endLine = lastRect == null
            ? horizontal ? new Rect(rect.X + 2, rect.Y, 2, rect.Height) : new Rect(rect.X, rect.Y + 2, rect.Width, 2)
            : horizontal ? new Rect(lastRect.Value.Right + 1, lastRect.Value.Y, 2, lastRect.Value.Height)
                         : new Rect(lastRect.Value.X, lastRect.Value.Bottom + 1, lastRect.Value.Width, 2);
        return new DropTarget(container, children.Count, endLine, IndicatorIsLine: true);
    }

    private static (int Index, (double Start, double Length) Span) Cell(IReadOnlyList<double> sizes, double offset, double total)
    {
        if (sizes.Count == 0) return (0, (0, total));
        double start = 0;
        for (var i = 0; i < sizes.Count; i++)
        {
            if (offset < start + sizes[i] || i == sizes.Count - 1) return (i, (start, sizes[i]));
            start += sizes[i];
        }
        return (0, (0, total));
    }

    internal Point Snap(Point p)
        => SnapSize <= 0 ? p : new Point(Math.Round(p.X / SnapSize) * SnapSize, Math.Round(p.Y / SnapSize) * SnapSize);

    internal double Snap(double v) => SnapSize <= 0 ? v : Math.Round(v / SnapSize) * SnapSize;

    // ═══════════════════════════════════════════════════════════════
    // COMMANDES
    // ═══════════════════════════════════════════════════════════════

    /// <summary>Pose <paramref name="item"/> à l'endroit décrit par <paramref name="target"/> et le sélectionne.</summary>
    public XElement? Place(ToolboxItem item, DropTarget target, Size? drawnSize = null)
    {
        if (_document == null) return null;
        var attributes = new List<KeyValuePair<string, string?>>();
        foreach (var (name, value) in item.Defaults)
        {
            if (drawnSize != null && name is "Width" or "Height") continue;
            attributes.Add(new(name, value));
        }
        if (drawnSize is { } size)
        {
            attributes.Add(new("Width", Format(size.Width)));
            attributes.Add(new("Height", Format(size.Height)));
        }
        attributes.AddRange(PlacementAttributes(target, item.Type));
        var element = _document.Insert(target.Container, Resolver.XamlNameFor(item.Type), target.Index, attributes);
        SelectedElement = element;
        return element;
    }

    /// <summary>Déplace <paramref name="element"/> vers <paramref name="target"/>.</summary>
    public void MoveTo(XElement element, DropTarget target)
    {
        if (_document == null || element == _document.Root) return;
        var attributes = new List<KeyValuePair<string, string?>>();
        foreach (var attribute in DesignDocument.PropertyAttributes(element).ToList())
        {
            var name = DesignDocument.XamlNameOf(attribute);
            if (IsPlacementAttribute(name)) attributes.Add(new(name, null));
        }
        foreach (var a in PlacementAttributes(target, View?.TypeOf(element)))
        {
            attributes.RemoveAll(x => x.Key == a.Key);
            attributes.Add(a);
        }
        if (element.Parent == target.Container && target.CanvasPosition != null)
            _document.SetAttributes(element, attributes);
        else
            _document.Move(element, target.Container, target.Index, attributes);
    }

    private IEnumerable<KeyValuePair<string, string?>> PlacementAttributes(DropTarget target, Type? _)
    {
        if (target.CanvasPosition is { } p)
        {
            yield return new("Canvas.Left", Format(p.X));
            yield return new("Canvas.Top", Format(p.Y));
        }
        if (target.GridRow is { } row) yield return new("Grid.Row", row == 0 ? null : row.ToString(CultureInfo.InvariantCulture));
        if (target.GridColumn is { } col) yield return new("Grid.Column", col == 0 ? null : col.ToString(CultureInfo.InvariantCulture));
    }

    private static bool IsPlacementAttribute(string name)
        => name.StartsWith("Canvas.", StringComparison.Ordinal) || name.StartsWith("Grid.", StringComparison.Ordinal)
           || name.StartsWith("DockPanel.", StringComparison.Ordinal);

    public void DeleteSelection()
    {
        if (_document == null || _selected == null || _selected == _document.Root) return;
        var parent = _selected.Parent;
        _document.Remove(_selected);
        SelectedElement = parent;
    }

    public void DuplicateSelection()
    {
        if (_document == null || _selected == null || _selected == _document.Root) return;
        var copy = _document.Duplicate(_selected);
        // Dans un Canvas, la copie est décalée pour ne pas masquer l'original
        if (copy.Parent != null && View?.ControlOf(_selected)?.Parent is Canvas)
        {
            var left = ParseDouble(_document.GetAttribute(copy, "Canvas.Left")) + 16;
            var top = ParseDouble(_document.GetAttribute(copy, "Canvas.Top")) + 16;
            _document.SetAttributes(copy, new KeyValuePair<string, string?>[] { new("Canvas.Left", Format(left)), new("Canvas.Top", Format(top)) });
        }
        SelectedElement = copy;
    }

    /// <summary>Décale la sélection (Canvas seulement : ailleurs, c'est le panneau qui place).</summary>
    public void Nudge(double dx, double dy)
    {
        if (_document == null || _selected == null || View?.ControlOf(_selected)?.Parent is not Canvas) return;
        var left = ParseDouble(_document.GetAttribute(_selected, "Canvas.Left")) + dx;
        var top = ParseDouble(_document.GetAttribute(_selected, "Canvas.Top")) + dy;
        _document.SetAttributes(_selected, new KeyValuePair<string, string?>[]
        {
            new("Canvas.Left", Format(Math.Max(0, left))), new("Canvas.Top", Format(Math.Max(0, top))),
        });
    }

    internal static double ParseDouble(string? text)
        => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && !double.IsNaN(v) ? v : 0;

    internal static string Format(double value) => Math.Round(value, 1).ToString(CultureInfo.InvariantCulture);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        var step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 10 : 1;
        switch (e.Key)
        {
            case Key.Delete:
            case Key.Back:
                DeleteSelection();
                e.Handled = true;
                break;
            case Key.Escape:
                if (ActiveTool != null) ActiveTool = null;
                else if (_selected?.Parent != null) SelectedElement = _selected.Parent;
                _overlay.CancelGesture();
                e.Handled = true;
                break;
            case Key.D when e.KeyModifiers.HasFlag(KeyModifiers.Control):
                DuplicateSelection();
                e.Handled = true;
                break;
            case Key.Left: Nudge(-step, 0); e.Handled = true; break;
            case Key.Right: Nudge(step, 0); e.Handled = true; break;
            case Key.Up: Nudge(0, -step); e.Handled = true; break;
            case Key.Down: Nudge(0, step); e.Handled = true; break;
        }
        if (!e.Handled) base.OnKeyDown(e);
    }
}
