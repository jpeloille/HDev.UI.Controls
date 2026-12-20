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

/// <summary>Alignement d'une sélection multiple sur l'élément principal.</summary>
public enum AlignMode { Left, CenterX, Right, Top, CenterY, Bottom }

/// <summary>Demande d'édition du texte d'un contrôle sur place (double-clic, F2).</summary>
public sealed class InlineEditEventArgs(XElement element, string property, string value, Rect bounds) : EventArgs
{
    public XElement Element { get; } = element;
    /// <summary>Attribut édité (Text, Content, Label…), ou « #text » pour le texte de l'élément.</summary>
    public string Property { get; } = property;
    public string Value { get; } = value;
    /// <summary>Rectangle du contrôle dans le repère de la couche d'édition.</summary>
    public Rect Bounds { get; } = bounds;
    /// <summary>Mis à vrai par un abonné qui affiche lui-même l'éditeur (Rider).</summary>
    public bool Handled { get; set; }
}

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
    private readonly List<XElement> _selection = new();
    private List<int[]> _selectionPaths = new();
    private ToolboxItem? _activeTool;
    private readonly Canvas _inlineLayer = new() { IsHitTestVisible = true };
    private TextBox? _inlineBox;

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
        content.Children.Add(_inlineLayer);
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

    /// <summary>Données de conception : liaisons évaluées sur un exemplaire rempli du ViewModel.</summary>
    public bool UseDesignData
    {
        get => _materializer.UseDesignData;
        set
        {
            if (_materializer.UseDesignData == value) return;
            _materializer.UseDesignData = value;
            Rebuild();
        }
    }

    /// <summary>Reconstruit l'exemplaire du ViewModel (projet recompilé).</summary>
    public void ResetDesignData()
    {
        _materializer.ResetDesignData();
        Rebuild();
    }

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
            _selection.Clear();
            _selectionPaths.Clear();
            CloseInlineEditor(commit: false);
            Rebuild();
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>L'élément principal de la sélection (celui de l'inspecteur et des poignées).</summary>
    public XElement? SelectedElement
    {
        get => _selected;
        set
        {
            if (_selected == value && _selection.Count == (value == null ? 0 : 1)) return;
            SetSelection(value == null ? Array.Empty<XElement>() : new[] { value }, value);
        }
    }

    /// <summary>Tous les éléments sélectionnés (le principal en dernier).</summary>
    public IReadOnlyList<XElement> SelectedElements => _selection;

    /// <summary>Remplace la sélection ; <paramref name="primary"/> (sinon le dernier) devient l'élément principal.</summary>
    public void SetSelection(IEnumerable<XElement> elements, XElement? primary = null)
    {
        var list = elements.Distinct().ToList();
        if (primary != null && !list.Contains(primary)) list.Add(primary);
        primary ??= list.LastOrDefault();
        if (primary != null)
        {
            list.Remove(primary);
            list.Add(primary);
        }
        if (_selected == primary && list.SequenceEqual(_selection)) return;
        _selection.Clear();
        _selection.AddRange(list);
        _selected = primary;
        _selectedPath = primary != null ? DesignDocument.PathOf(primary) : null;
        _selectionPaths = _selection.Select(DesignDocument.PathOf).ToList();
        _overlay.InvalidateVisual();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Ctrl+clic : ajoute l'élément à la sélection, ou l'en retire.</summary>
    public void ToggleSelection(XElement element)
    {
        if (_selection.Contains(element))
        {
            var rest = _selection.Where(e => e != element).ToList();
            SetSelection(rest, rest.LastOrDefault());
        }
        else
        {
            // La racine ne se mélange pas aux autres
            var rest = _selection.Where(e => e != _document?.Root && e != element
                                             && !DesignDocument.IsAncestorOf(e, element) && !DesignDocument.IsAncestorOf(element, e));
            SetSelection(element == _document?.Root ? new[] { element } : rest.Append(element), element);
        }
    }

    /// <summary>Sélection sans la racine ni les éléments dont un ancêtre est déjà sélectionné.</summary>
    internal List<XElement> TopLevelSelection()
        => _selection.Where(e => e != _document?.Root && !_selection.Any(o => o != e && DesignDocument.IsAncestorOf(o, e))).ToList();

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
        if (_selection.Any(e => e.Document != _document!.Xml) || (_selected != null && _selected.Document != _document!.Xml))
        {
            var found = _selectionPaths.Select(p => _document!.FindByPath(p)).OfType<XElement>().ToList();
            _selected = _selectedPath != null ? _document!.FindByPath(_selectedPath) : null;
            _selection.Clear();
            _selection.AddRange(found.Where(e => e != _selected));
            if (_selected != null) _selection.Add(_selected);
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
        // Éléments retirés du document : ils quittent la sélection
        if (_selection.RemoveAll(e => e.Document == null) > 0 && _selected?.Document == null)
            _selected = _selection.LastOrDefault();
        _selectedPath = _selected != null ? DesignDocument.PathOf(_selected) : null;
        _selectionPaths = _selection.Select(DesignDocument.PathOf).ToList();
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
        if (_document == null) return;
        var targets = TopLevelSelection();
        if (targets.Count == 0) return;
        var parent = (_selected != null && targets.Contains(_selected) ? _selected : targets[^1]).Parent;
        _document.Edit(() =>
        {
            foreach (var e in targets) _document.Remove(e);
        });
        SelectedElement = parent?.Document != null ? parent : _document.Root;
    }

    public void DuplicateSelection()
    {
        if (_document == null) return;
        var targets = TopLevelSelection();
        if (targets.Count == 0) return;
        var copies = new List<XElement>();
        XElement? primaryCopy = null;
        _document.Edit(() =>
        {
            foreach (var original in targets)
            {
                var copy = _document.Duplicate(original);
                // Dans un Canvas, la copie est décalée pour ne pas masquer l'original
                if (copy.Parent != null && View?.ControlOf(original)?.Parent is Canvas)
                {
                    var left = ParseDouble(_document.GetAttribute(copy, "Canvas.Left")) + 16;
                    var top = ParseDouble(_document.GetAttribute(copy, "Canvas.Top")) + 16;
                    _document.SetAttributes(copy, new KeyValuePair<string, string?>[] { new("Canvas.Left", Format(left)), new("Canvas.Top", Format(top)) });
                }
                copies.Add(copy);
                if (original == _selected) primaryCopy = copy;
            }
        });
        SetSelection(copies, primaryCopy ?? copies[^1]);
    }

    /// <summary>Décale la sélection (Canvas seulement : ailleurs, c'est le panneau qui place).</summary>
    public void Nudge(double dx, double dy)
    {
        if (_document == null) return;
        var targets = TopLevelSelection().Where(e => View?.ControlOf(e)?.Parent is Canvas).ToList();
        if (targets.Count == 0) return;
        MoveInCanvas(targets, new Vector(dx, dy));
    }

    /// <summary>Déplace des éléments posés dans des Canvas d'un même décalage, en une seule modification.</summary>
    public void MoveInCanvas(IReadOnlyList<XElement> elements, Vector delta)
    {
        if (_document == null || elements.Count == 0) return;
        _document.Edit(() =>
        {
            foreach (var e in elements)
            {
                var left = ParseDouble(_document.GetAttribute(e, "Canvas.Left")) + delta.X;
                var top = ParseDouble(_document.GetAttribute(e, "Canvas.Top")) + delta.Y;
                _document.SetAttributes(e, new KeyValuePair<string, string?>[]
                {
                    new("Canvas.Left", Format(Math.Max(0, left))), new("Canvas.Top", Format(Math.Max(0, top))),
                });
            }
        });
    }

    /// <summary>
    /// Aligne les éléments sélectionnés sur l'élément principal. Seuls ceux posés dans un Canvas
    /// bougent : ailleurs, c'est le panneau qui décide de la place. Renvoie le nombre d'éléments déplacés.
    /// </summary>
    public int Align(AlignMode mode)
    {
        if (_document == null || _selected == null || RectOf(_selected) is not { } anchor) return 0;
        var moved = 0;
        _document.Edit(() =>
        {
            foreach (var e in TopLevelSelection())
            {
                if (e == _selected || View?.ControlOf(e)?.Parent is not Canvas || RectOf(e) is not { } r) continue;
                var dx = mode switch
                {
                    AlignMode.Left => anchor.Left - r.Left,
                    AlignMode.CenterX => anchor.Center.X - r.Center.X,
                    AlignMode.Right => anchor.Right - r.Right,
                    _ => 0,
                };
                var dy = mode switch
                {
                    AlignMode.Top => anchor.Top - r.Top,
                    AlignMode.CenterY => anchor.Center.Y - r.Center.Y,
                    AlignMode.Bottom => anchor.Bottom - r.Bottom,
                    _ => 0,
                };
                if (Math.Abs(dx) < 0.05 && Math.Abs(dy) < 0.05) continue;
                MoveInCanvas(new[] { e }, new Vector(dx, dy));
                moved++;
            }
        });
        return moved;
    }

    /// <summary>Donne aux éléments sélectionnés la largeur et/ou la hauteur de l'élément principal.</summary>
    public int MakeSameSize(bool width, bool height)
    {
        if (_document == null || _selected == null || RectOf(_selected) is not { } anchor) return 0;
        var changed = 0;
        _document.Edit(() =>
        {
            foreach (var e in TopLevelSelection())
            {
                if (e == _selected) continue;
                var values = new List<KeyValuePair<string, string?>>();
                if (width) values.Add(new("Width", Format(anchor.Width)));
                if (height) values.Add(new("Height", Format(anchor.Height)));
                _document.SetAttributes(e, values);
                changed++;
            }
        });
        return changed;
    }

    // ═══════════════════════════════════════════════════════════════
    // TEXTE SUR PLACE
    // ═══════════════════════════════════════════════════════════════

    /// <summary>Double-clic sur un contrôle : saisir son texte sur place (désactivé quand Rider gère le double-clic).</summary>
    public bool DoubleClickEditsText { get; set; } = true;

    /// <summary>Demande d'édition du texte ; sans abonné qui la prend, la surface ouvre sa propre zone de saisie.</summary>
    public event EventHandler<InlineEditEventArgs>? InlineEditRequested;

    /// <summary>
    /// Le texte « visible » d'un contrôle et l'attribut qui le porte : Text, Content, Label,
    /// Header, Title… ou « #text » quand il est écrit entre les balises. Null s'il n'en a pas.
    /// </summary>
    public (string Property, string Value)? TextOf(XElement element)
    {
        if (_document == null) return null;
        var type = View?.TypeOf(element);
        if (type == null) return null;
        var hasChildren = DesignDocument.ContentChildren(element).Any();
        var inner = string.Concat(element.Nodes().OfType<XText>().Select(t => t.Value)).Trim();
        if (!hasChildren && inner.Length > 0) return ("#text", inner);
        foreach (var name in new[] { "Text", "Content", "Label", "Header", "Title", "Placeholder", "Watermark" })
        {
            if (name == "Content")
            {
                if (!typeof(ContentControl).IsAssignableFrom(type) || hasChildren) continue;
            }
            else if (PropertyCatalog.Find(type, name) is not { } p || (Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType) != typeof(string)
                     && p.PropertyType != typeof(object))
            {
                continue;
            }
            var value = _document.GetAttribute(element, name);
            if (value != null && XamlValues.IsMarkupExtension(value)) return null; // {Binding} : pas de saisie sur place
            return (name, value ?? "");
        }
        return null;
    }

    /// <summary>Ouvre l'édition du texte de <paramref name="element"/> (ou de la sélection). Faux s'il n'a pas de texte.</summary>
    public bool BeginInlineEdit(XElement? element = null)
    {
        element ??= _selected;
        if (element == null || TextOf(element) is not { } text || RectOf(element) is not { } rect) return false;
        SelectedElement = element;
        var args = new InlineEditEventArgs(element, text.Property, text.Value, rect);
        InlineEditRequested?.Invoke(this, args);
        if (!args.Handled) OpenInlineEditor(args);
        return true;
    }

    /// <summary>Écrit le texte saisi sur place.</summary>
    public void SetInlineText(XElement element, string property, string value)
    {
        if (_document == null || element.Document == null) return;
        if (property == "#text") _document.SetText(element, value);
        else _document.SetAttribute(element, property, value.Length == 0 && property != "Text" ? null : value);
    }

    private XElement? _inlineElement;
    private string _inlineProperty = "";

    private void OpenInlineEditor(InlineEditEventArgs args)
    {
        CloseInlineEditor(commit: false);
        _inlineElement = args.Element;
        _inlineProperty = args.Property;
        var box = new TextBox
        {
            Text = args.Value,
            MinWidth = Math.Max(60, args.Bounds.Width),
            MinHeight = Math.Max(24, args.Bounds.Height),
            FontSize = HDevTheme.Typography.FontSizeBody,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        Canvas.SetLeft(box, args.Bounds.X);
        Canvas.SetTop(box, args.Bounds.Y);
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { CloseInlineEditor(commit: true); e.Handled = true; }
            else if (e.Key == Key.Escape) { CloseInlineEditor(commit: false); e.Handled = true; }
        };
        box.LostFocus += (_, _) => CloseInlineEditor(commit: true);
        _inlineBox = box;
        _inlineLayer.Children.Add(box);
        box.Focus();
        box.SelectAll();
    }

    /// <summary>Vrai pendant la saisie sur place (la surface ne traite pas les touches).</summary>
    public bool IsEditingInline => _inlineBox != null;

    /// <summary>Ferme la zone de saisie sur place, en écrivant le texte ou non.</summary>
    public void CloseInlineEditor(bool commit)
    {
        var box = _inlineBox;
        if (box == null) return;
        _inlineBox = null;
        _inlineLayer.Children.Remove(box);
        if (commit && _inlineElement != null) SetInlineText(_inlineElement, _inlineProperty, box.Text ?? "");
        _inlineElement = null;
        _overlay.Focus();
    }

    internal static double ParseDouble(string? text)
        => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && !double.IsNaN(v) ? v : 0;

    internal static string Format(double value) => Math.Round(value, 1).ToString(CultureInfo.InvariantCulture);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (IsEditingInline)
        {
            base.OnKeyDown(e);
            return;
        }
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
            case Key.F2:
                BeginInlineEdit();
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
