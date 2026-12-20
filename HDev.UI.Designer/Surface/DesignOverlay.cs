using System.Globalization;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using HDev.UI.Controls.Theme;
using HDev.UI.Designer.Model;

namespace HDev.UI.Designer.Surface;

/// <summary>Poignée de redimensionnement (bords et coins de la sélection).</summary>
[Flags]
public enum ResizeEdge
{
    None = 0,
    Left = 1,
    Top = 2,
    Right = 4,
    Bottom = 8,
}

/// <summary>
/// La couche d'édition posée sur la vue : elle reçoit la souris à la place des
/// contrôles, et dessine survol, sélection, poignées, cibles de dépôt et cadre
/// de tracé.
/// </summary>
internal sealed class DesignOverlay : Control
{
    private const double HandleSize = 7;
    private const double DragThreshold = 4;

    private enum Gesture { None, PendingMove, Moving, Resizing, Placing, Selecting }

    private readonly HDevDesignSurface _surface;
    private Gesture _gesture;
    private Point _start;
    private Point _current;
    private Vector _grabOffset;
    private XElement? _subject;
    private Rect _startRect;
    private ResizeEdge _edge;
    private DropTarget? _drop;
    private XElement? _hover;
    private bool _livePreview;
    private DropTarget? _armedDrop;
    private ToolboxItem? _externalItem;
    private DropTarget? _externalDrop;
    private bool _collapseOnRelease;
    private List<(XElement Element, Control Control, double Left, double Top)>? _group;

    public DesignOverlay(HDevDesignSurface surface)
    {
        _surface = surface;
        Focusable = true;
        ClipToBounds = true;
    }

    // ═══════════════════════════════════════════════════════════════
    // SOURIS
    // ═══════════════════════════════════════════════════════════════

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        var point = e.GetPosition(this);
        var props = e.GetCurrentPoint(this).Properties;
        if (!props.IsLeftButtonPressed)
        {
            if (props.IsRightButtonPressed) _surface.SelectedElement = _surface.HitTest(point);
            return;
        }

        _start = _current = point;
        e.Pointer.Capture(this);
        e.Handled = true;

        if (_surface.ActiveTool != null)
        {
            _gesture = Gesture.Placing;
            _drop = _surface.ComputeDrop(point, null);
            InvalidateVisual();
            return;
        }

        var selected = _surface.SelectedElement;
        if (selected != null && _surface.RectOf(selected) is { } selRect)
        {
            var edge = EdgeAt(selRect, point, IsRoot(selected));
            if (edge != ResizeEdge.None)
            {
                _gesture = Gesture.Resizing;
                _subject = selected;
                _startRect = selRect;
                _edge = edge;
                return;
            }
        }

        var hit = _surface.HitTest(point);

        // Double-clic : le texte du contrôle se saisit sur place
        if (e.ClickCount == 2 && _surface.DoubleClickEditsText && hit != null && !IsRoot(hit) && _surface.TextOf(hit) != null)
        {
            e.Pointer.Capture(null);
            _surface.BeginInlineEdit(hit);
            return;
        }

        // Ctrl+clic : ajoute à la sélection ou en retire
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && hit != null)
        {
            _surface.ToggleSelection(hit);
            return;
        }

        // Maj, ou clic hors de tout contrôle : cadre de sélection
        if (hit == null || IsRoot(hit) || e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            if (hit != null && !e.KeyModifiers.HasFlag(KeyModifiers.Shift)) _surface.SelectedElement = hit;
            _gesture = Gesture.Selecting;
            return;
        }

        // Clic sur un élément d'une sélection multiple : on la garde (pour la déplacer d'un bloc)
        if (_surface.SelectedElements.Count > 1 && _surface.SelectedElements.Contains(hit))
        {
            _surface.SetSelection(_surface.SelectedElements, hit);
            _collapseOnRelease = true;
        }
        else
        {
            _surface.SelectedElement = hit;
        }
        if (!IsRoot(hit) && _surface.RectOf(hit) is { } hitRect)
        {
            _gesture = Gesture.PendingMove;
            _subject = hit;
            _startRect = hitRect;
            _grabOffset = point - hitRect.TopLeft;
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        _current = e.GetPosition(this);
        switch (_gesture)
        {
            case Gesture.None:
                UpdateHover();
                UpdateArmedPreview();
                return;
            case Gesture.PendingMove:
                if (Distance(_current, _start) < DragThreshold) return;
                _gesture = Gesture.Moving;
                goto case Gesture.Moving;
            case Gesture.Moving:
                UpdateMove();
                break;
            case Gesture.Resizing:
                UpdateResize();
                break;
            case Gesture.Placing:
                _drop = _surface.ComputeDrop(_start, null);
                break;
            case Gesture.Selecting:
                break;
        }
        InvalidateVisual();
    }

    /// <summary>Éléments entièrement dans le cadre de sélection (les plus hauts seulement).</summary>
    private List<XElement> ElementsInBand(Rect band)
    {
        var doc = _surface.Document!;
        var inside = doc.AllElements()
            .Where(el => el != doc.Root && _surface.RectOf(el) is { } r && band.Contains(r))
            .ToList();
        return inside.Where(el => !inside.Any(o => o != el && DesignDocument.IsAncestorOf(o, el))).ToList();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        e.Pointer.Capture(null);
        var gesture = _gesture;
        var subject = _subject;
        var drop = _drop;
        if (gesture == Gesture.Resizing && subject != null) CommitResize(subject);
        var group = _group;
        var collapse = _collapseOnRelease;
        // Décalage du bloc lu sur l'aperçu vivant, avant que ResetGesture ne le remette en place
        Vector? groupDelta = null;
        if (gesture == Gesture.Moving && subject != null && group != null
            && _surface.View?.ControlOf(subject) is { } moved && group.FirstOrDefault(g => g.Element == subject) is { Control: not null } anchor)
            groupDelta = new Vector(Canvas.GetLeft(moved) - anchor.Left, Canvas.GetTop(moved) - anchor.Top);
        ResetGesture();

        switch (gesture)
        {
            case Gesture.Selecting:
                var frame = new Rect(_start, _current).Normalize();
                if (frame.Width > DragThreshold || frame.Height > DragThreshold)
                {
                    var found = ElementsInBand(frame);
                    if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                        found = _surface.SelectedElements.Where(x => x != _surface.Document?.Root).Concat(found).ToList();
                    if (found.Count > 0) _surface.SetSelection(found, found[^1]);
                }
                else if (_surface.HitTest(_start) is null)
                {
                    _surface.SelectedElement = null;
                }
                break;
            case Gesture.Moving when subject != null && group != null:
                // Déplacement d'un bloc dans un Canvas : même décalage pour tous
                if (groupDelta is { } delta)
                {
                    var selection = _surface.SelectedElements.ToList();
                    _surface.MoveInCanvas(group.Select(g => g.Element).ToList(), delta);
                    _surface.SetSelection(selection.Where(x => x.Document != null), subject);
                }
                else
                {
                    _surface.Rebuild();
                }
                break;
            case Gesture.PendingMove when collapse && subject != null:
                _surface.SelectedElement = subject;
                break;
            case Gesture.Moving when subject != null && drop != null:
                _surface.MoveTo(subject, drop);
                break;
            case Gesture.Moving:
                _surface.Rebuild();
                break;
            case Gesture.Placing when _surface.ActiveTool is { } tool:
                var target = _surface.ComputeDrop(_start, null);
                if (target != null)
                {
                    Size? drawn = null;
                    var band = new Rect(_start, _current).Normalize();
                    if (target.CanvasPosition != null && band.Width > 8 && band.Height > 8)
                    {
                        var p = _surface.Snap(band.TopLeft);
                        var containerRect = _surface.RectOf(target.Container)!.Value;
                        target = target with { CanvasPosition = new Point(Math.Max(0, p.X - containerRect.X), Math.Max(0, p.Y - containerRect.Y)) };
                        drawn = new Size(_surface.Snap(band.Width), _surface.Snap(band.Height));
                    }
                    _surface.Place(tool, target, drawn);
                }
                if (!e.KeyModifiers.HasFlag(KeyModifiers.Shift)) _surface.ActiveTool = null;
                break;
        }
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_hover == null && _armedDrop == null) return;
        _hover = null;
        _armedDrop = null;
        InvalidateVisual();
    }

    /// <summary>Outil armé : le point de dépôt suit la souris avant même le clic.</summary>
    private void UpdateArmedPreview()
    {
        var drop = _surface.ActiveTool != null ? _surface.ComputeDrop(_current, null) : null;
        if (drop == _armedDrop) return;
        _armedDrop = drop;
        InvalidateVisual();
    }

    /// <summary>Tuile glissée depuis la boîte à outils : où elle tomberait (null : rien à montrer).</summary>
    internal void SetExternalDrop(ToolboxItem? item, DropTarget? drop)
    {
        _externalItem = item;
        _externalDrop = item != null ? drop : null;
        InvalidateVisual();
    }

    /// <summary>Texte de l'étiquette de dépôt affichée en ce moment (null : aucune). Pour les tests.</summary>
    internal string? DropLabel { get; private set; }

    /// <summary>Échap : abandonne le geste en cours et remet l'aperçu d'aplomb.</summary>
    public void CancelGesture()
    {
        var hadPreview = _livePreview;
        ResetGesture();
        if (hadPreview) _surface.Rebuild();
        InvalidateVisual();
    }

    private void ResetGesture()
    {
        _gesture = Gesture.None;
        _subject = null;
        _drop = null;
        _edge = ResizeEdge.None;
        _livePreview = false;
        _collapseOnRelease = false;
        if (_group != null)
        {
            // Aperçu vivant d'un bloc abandonné : chacun reprend sa place
            foreach (var g in _group)
            {
                Canvas.SetLeft(g.Control, g.Left);
                Canvas.SetTop(g.Control, g.Top);
            }
            _group = null;
        }
    }

    private void UpdateHover()
    {
        var hit = _surface.ActiveTool != null ? null : _surface.HitTest(_current);
        var selected = _surface.SelectedElement;
        var edge = selected != null && _surface.RectOf(selected) is { } r ? EdgeAt(r, _current, IsRoot(selected)) : ResizeEdge.None;
        Cursor = _surface.ActiveTool != null ? new Cursor(StandardCursorType.Cross) : CursorFor(edge);
        if (hit == _hover) return;
        _hover = hit;
        InvalidateVisual();
    }

    // ── Déplacement ───────────────────────────────────────────────

    private void UpdateMove()
    {
        var subject = _subject!;
        var control = _surface.View?.ControlOf(subject);
        _drop = _surface.ComputeDrop(_current, subject, _grabOffset);

        // Même Canvas : le contrôle suit la souris (aperçu vivant)
        if (control != null && control.Parent is Canvas && _drop?.Container == subject.Parent && _drop?.CanvasPosition is { } pos)
        {
            // Sélection multiple posée dans des Canvas : le bloc entier suit
            if (_group == null && _surface.SelectedElements.Count > 1)
            {
                var members = _surface.TopLevelSelection()
                    .Select(el => (Element: el, Control: _surface.View?.ControlOf(el)))
                    .Where(x => x.Control?.Parent is Canvas)
                    .Select(x => (x.Element, x.Control!, Left(x.Control!), Top(x.Control!)))
                    .ToList();
                if (members.Count > 1 && members.Any(m => m.Element == subject)) _group = members;
            }
            Canvas.SetLeft(control, pos.X);
            Canvas.SetTop(control, pos.Y);
            if (_group != null)
            {
                var anchor = _group.First(g => g.Element == subject);
                var delta = new Vector(pos.X - anchor.Left, pos.Y - anchor.Top);
                foreach (var g in _group.Where(g => g.Element != subject))
                {
                    Canvas.SetLeft(g.Control, Math.Max(0, g.Left + delta.X));
                    Canvas.SetTop(g.Control, Math.Max(0, g.Top + delta.Y));
                }
            }
            _livePreview = true;
        }
        else if (_group != null)
        {
            foreach (var g in _group)
            {
                Canvas.SetLeft(g.Control, g.Left);
                Canvas.SetTop(g.Control, g.Top);
            }
            _group = null;
        }

        static double Left(Control c) => double.IsNaN(Canvas.GetLeft(c)) ? 0 : Canvas.GetLeft(c);
        static double Top(Control c) => double.IsNaN(Canvas.GetTop(c)) ? 0 : Canvas.GetTop(c);
    }

    // ── Redimensionnement ─────────────────────────────────────────

    private Rect ResizedRect()
    {
        var d = _current - _start;
        double left = _startRect.Left, top = _startRect.Top, right = _startRect.Right, bottom = _startRect.Bottom;
        if (_edge.HasFlag(ResizeEdge.Left)) left = Math.Min(right - 8, left + d.X);
        if (_edge.HasFlag(ResizeEdge.Right)) right = Math.Max(left + 8, right + d.X);
        if (_edge.HasFlag(ResizeEdge.Top)) top = Math.Min(bottom - 8, top + d.Y);
        if (_edge.HasFlag(ResizeEdge.Bottom)) bottom = Math.Max(top + 8, bottom + d.Y);
        var w = _surface.Snap(right - left);
        var h = _surface.Snap(bottom - top);
        if (_edge.HasFlag(ResizeEdge.Left)) left = right - w;
        if (_edge.HasFlag(ResizeEdge.Top)) top = bottom - h;
        return new Rect(left, top, w, h);
    }

    private void UpdateResize()
    {
        var control = _surface.View?.ControlOf(_subject!);
        if (control == null) return;
        var r = ResizedRect();
        if (_edge.HasFlag(ResizeEdge.Left) || _edge.HasFlag(ResizeEdge.Right)) control.Width = r.Width;
        if (_edge.HasFlag(ResizeEdge.Top) || _edge.HasFlag(ResizeEdge.Bottom)) control.Height = r.Height;
        if (control.Parent is Canvas)
        {
            if (_edge.HasFlag(ResizeEdge.Left)) Canvas.SetLeft(control, CanvasStart(true) + r.Left - _startRect.Left);
            if (_edge.HasFlag(ResizeEdge.Top)) Canvas.SetTop(control, CanvasStart(false) + r.Top - _startRect.Top);
        }
        _livePreview = true;
    }

    private double CanvasStart(bool horizontal)
    {
        var doc = _surface.Document!;
        return HDevDesignSurface.ParseDouble(doc.GetAttribute(_subject!, horizontal ? "Canvas.Left" : "Canvas.Top"));
    }

    private void CommitResize(XElement subject)
    {
        var doc = _surface.Document!;
        var r = ResizedRect();
        var values = new List<KeyValuePair<string, string?>>();
        if (_edge.HasFlag(ResizeEdge.Left) || _edge.HasFlag(ResizeEdge.Right))
            values.Add(new("Width", HDevDesignSurface.Format(r.Width)));
        if (_edge.HasFlag(ResizeEdge.Top) || _edge.HasFlag(ResizeEdge.Bottom))
        {
            // Fenêtre simulée : Height décrit la zone cliente, sans la barre de titre
            var chrome = _surface.View?.ControlOf(subject) is DesignWindowFrame ? DesignWindowFrame.TitleBarHeight : 0;
            values.Add(new("Height", HDevDesignSurface.Format(r.Height - chrome)));
        }
        if (_surface.View?.ControlOf(subject)?.Parent is Canvas)
        {
            if (_edge.HasFlag(ResizeEdge.Left))
                values.Add(new("Canvas.Left", HDevDesignSurface.Format(CanvasStart(true) + r.Left - _startRect.Left)));
            if (_edge.HasFlag(ResizeEdge.Top))
                values.Add(new("Canvas.Top", HDevDesignSurface.Format(CanvasStart(false) + r.Top - _startRect.Top)));
        }
        if (values.Count > 0) doc.SetAttributes(subject, values);
    }

    // ═══════════════════════════════════════════════════════════════
    // RENDU
    // ═══════════════════════════════════════════════════════════════

    public override void Render(DrawingContext context)
    {
        // Fond transparent : la couche reçoit la souris partout
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        var doc = _surface.Document;
        if (doc == null || _surface.View == null) return;

        var accent = HDevTheme.Accent.Primary;
        var subtle = new Pen(new SolidColorBrush(HDevTheme.Border.Strong), 1) { DashStyle = new DashStyle(new double[] { 3, 3 }, 0) };

        // Contours des panneaux : la structure de la vue reste lisible même vide
        foreach (var element in doc.AllElements())
        {
            if (element == doc.Root || _surface.KindOf(element) != ContainerKind.Multiple) continue;
            if (_surface.RectOf(element) is { } r) context.DrawRectangle(null, subtle, r.Deflate(0.5));
        }

        if (_hover != null && _hover != _surface.SelectedElement && _gesture == Gesture.None && _surface.RectOf(_hover) is { } hr)
            context.DrawRectangle(null, new Pen(new SolidColorBrush(HDevTheme.WithOpacity(accent, 140)), 1), hr.Deflate(0.5));

        DrawArtboardCaption(context, doc);

        DropLabel = null;
        if (_drop != null && _gesture == Gesture.Moving && _subject != null)
            DrawDrop(context, _drop, accent, $"Déplacer « {_subject.Name.LocalName} »");
        else if (_drop != null && _gesture == Gesture.Placing && _surface.ActiveTool is { } placing)
            DrawDrop(context, _drop, accent, $"Déposer « {placing.DisplayName} »");
        else if (_externalDrop != null && _externalItem != null)
            DrawDrop(context, _externalDrop, accent, $"Déposer « {_externalItem.DisplayName} »");
        else if (_armedDrop != null && _gesture == Gesture.None && _surface.ActiveTool is { } armed)
            DrawDrop(context, _armedDrop, accent, $"Déposer « {armed.DisplayName} »");

        if (_gesture == Gesture.Placing && _drop?.CanvasPosition != null)
        {
            var band = new Rect(_start, _current).Normalize();
            if (band.Width > 2 || band.Height > 2)
                context.DrawRectangle(new SolidColorBrush(HDevTheme.WithOpacity(accent, 24)),
                    new Pen(new SolidColorBrush(accent), 1) { DashStyle = new DashStyle(new double[] { 4, 2 }, 0) }, band);
        }

        // Sélection multiple : les autres éléments, encadrés sans poignées
        if (_gesture != Gesture.Moving)
            foreach (var other in _surface.SelectedElements)
                if (other != _surface.SelectedElement && _surface.RectOf(other) is { } or)
                {
                    context.DrawRectangle(new SolidColorBrush(HDevTheme.WithOpacity(accent, 18)), new Pen(new SolidColorBrush(accent), 1), or.Deflate(0.5));
                }

        if (_gesture == Gesture.Selecting)
        {
            var band = new Rect(_start, _current).Normalize();
            if (band.Width > 1 || band.Height > 1)
                context.DrawRectangle(new SolidColorBrush(HDevTheme.WithOpacity(accent, 20)),
                    new Pen(new SolidColorBrush(accent), 1) { DashStyle = new DashStyle(new double[] { 4, 2 }, 0) }, band);
        }

        var selected = _surface.SelectedElement;
        if (selected != null && _surface.RectOf(selected) is { } sr && _gesture != Gesture.Moving)
        {
            var rect = _gesture == Gesture.Resizing ? ResizedRect() : sr;
            context.DrawRectangle(null, new Pen(new SolidColorBrush(accent), 1), rect.Deflate(0.5));
            foreach (var (edge, handle) in Handles(rect, IsRoot(selected)))
            {
                _ = edge;
                context.DrawRectangle(new SolidColorBrush(HDevTheme.Background.Panel), new Pen(new SolidColorBrush(accent), 1), handle);
            }
            DrawTag(context, rect, TagFor(selected, rect), accent);
        }
        else if (_gesture == Gesture.Moving && _subject != null && _surface.RectOf(_subject) is { } mr)
        {
            context.DrawRectangle(null, new Pen(new SolidColorBrush(accent), 1) { DashStyle = new DashStyle(new double[] { 4, 2 }, 0) }, mr.Deflate(0.5));
        }
    }

    private void DrawDrop(DrawingContext context, DropTarget drop, Color accent, string verb)
    {
        var label = $"{verb} · {_surface.DescribeDrop(drop)}";
        DropLabel = label;
        if (drop.IndicatorIsLine)
        {
            // Trait épais de 3 px, centré sur la position d'insertion
            var line = drop.Indicator.Width <= drop.Indicator.Height
                ? new Rect(drop.Indicator.Center.X - 1.5, drop.Indicator.Y, 3, drop.Indicator.Height)
                : new Rect(drop.Indicator.X, drop.Indicator.Center.Y - 1.5, drop.Indicator.Width, 3);
            context.DrawRectangle(new SolidColorBrush(accent), null, line, 1.5, 1.5);
            if (_surface.RectOf(drop.Container) is { } cr)
                context.DrawRectangle(null, new Pen(new SolidColorBrush(HDevTheme.WithOpacity(accent, 120)), 1), cr.Deflate(0.5));
            DrawDropLabel(context, line, label);
            return;
        }
        if (drop.CanvasPosition is not null && drop.Container == _subject?.Parent) return;
        context.DrawRectangle(new SolidColorBrush(HDevTheme.WithOpacity(accent, 28)),
            new Pen(new SolidColorBrush(accent), 1.5), drop.Indicator.Deflate(0.75));
        DrawDropLabel(context, drop.Indicator, label);
    }

    /// <summary>L'étiquette sombre (claire en thème sombre) au-dessus du repère de dépôt, calée à droite.</summary>
    private void DrawDropLabel(DrawingContext context, Rect anchor, string text)
    {
        var background = HDevTheme.Text.Primary;
        var foreground = HDevTheme.Background.Panel;
        var ft = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(HDevTheme.Typography.FontFamily), HDevTheme.Typography.FontSizeMicro, new SolidColorBrush(foreground));
        var w = ft.Width + 12;
        var h = ft.Height + 4;
        var x = Math.Max(2, Math.Min(anchor.Right - w, Bounds.Width - w - 2));
        var y = anchor.Top - h - 4 >= 0 ? anchor.Top - h - 4 : anchor.Bottom + 4;
        var rect = new Rect(x, y, w, h);
        context.DrawRectangle(new SolidColorBrush(background), null, rect, 4, 4);
        context.DrawText(ft, new Point(rect.X + 6, rect.Y + 2));
    }

    /// <summary>Au-dessus de la vue : « UserControl · 640 × 420 ».</summary>
    private void DrawArtboardCaption(DrawingContext context, DesignDocument doc)
    {
        if (_surface.SelectedElement == doc.Root || _surface.RectOf(doc.Root) is not { } r) return;
        var text = $"{doc.Root.Name.LocalName} · {Math.Round(r.Width)} × {Math.Round(r.Height)}";
        var ft = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(HDevTheme.Typography.FontFamily), HDevTheme.Typography.FontSizeMicro,
            new SolidColorBrush(HDevTheme.Text.Secondary));
        var y = r.Top - ft.Height - 6;
        if (y < 0) return;
        context.DrawText(ft, new Point(r.Left, y));
    }

    private string TagFor(XElement element, Rect rect)
    {
        var name = element.Attribute(XName.Get("Name", XamlTypeResolver.XamlNs))?.Value;
        var label = name != null ? $"{element.Name.LocalName} · {name}" : element.Name.LocalName;
        var others = _surface.SelectedElements.Count - 1;
        var more = others > 0 ? $"  + {others}" : "";
        return $"{label}  {Math.Round(rect.Width)} × {Math.Round(rect.Height)}{more}";
    }

    private static void DrawTag(DrawingContext context, Rect anchor, string text, Color accent)
    {
        var ft = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(HDevTheme.Typography.FontFamily), HDevTheme.Typography.FontSizeMicro,
            new SolidColorBrush(HDevTheme.Text.OnAccent));
        var h = ft.Height + 4;
        var y = anchor.Top - h - 2 >= 0 ? anchor.Top - h - 2 : anchor.Bottom + 2;
        var tag = new Rect(anchor.Left, y, ft.Width + 10, h);
        context.DrawRectangle(new SolidColorBrush(HDevTheme.Accent.Fill), null, tag, 3, 3);
        context.DrawText(ft, new Point(tag.X + 5, tag.Y + 2));
    }

    // ═══════════════════════════════════════════════════════════════
    // POIGNÉES
    // ═══════════════════════════════════════════════════════════════

    private static IEnumerable<(ResizeEdge Edge, Rect Handle)> Handles(Rect r, bool rootOnly)
    {
        var s = HandleSize;
        Rect At(double x, double y) => new(x - s / 2, y - s / 2, s, s);
        if (!rootOnly)
        {
            yield return (ResizeEdge.Left | ResizeEdge.Top, At(r.Left, r.Top));
            yield return (ResizeEdge.Top, At(r.Center.X, r.Top));
            yield return (ResizeEdge.Right | ResizeEdge.Top, At(r.Right, r.Top));
            yield return (ResizeEdge.Left, At(r.Left, r.Center.Y));
            yield return (ResizeEdge.Left | ResizeEdge.Bottom, At(r.Left, r.Bottom));
        }
        yield return (ResizeEdge.Right, At(r.Right, r.Center.Y));
        yield return (ResizeEdge.Bottom, At(r.Center.X, r.Bottom));
        yield return (ResizeEdge.Right | ResizeEdge.Bottom, At(r.Right, r.Bottom));
    }

    private ResizeEdge EdgeAt(Rect selection, Point p, bool rootOnly)
    {
        foreach (var (edge, handle) in Handles(selection, rootOnly))
            if (handle.Inflate(3).Contains(p))
                return edge;
        return ResizeEdge.None;
    }

    private static Cursor CursorFor(ResizeEdge edge) => edge switch
    {
        ResizeEdge.Left or ResizeEdge.Right => new Cursor(StandardCursorType.SizeWestEast),
        ResizeEdge.Top or ResizeEdge.Bottom => new Cursor(StandardCursorType.SizeNorthSouth),
        ResizeEdge.Left | ResizeEdge.Top or ResizeEdge.Right | ResizeEdge.Bottom => new Cursor(StandardCursorType.TopLeftCorner),
        ResizeEdge.Right | ResizeEdge.Top or ResizeEdge.Left | ResizeEdge.Bottom => new Cursor(StandardCursorType.TopRightCorner),
        _ => Cursor.Default,
    };

    private bool IsRoot(XElement element) => element == _surface.Document?.Root;

    private static double Distance(Point a, Point b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
}
