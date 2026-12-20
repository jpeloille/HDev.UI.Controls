using System.Globalization;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using HDev.UI.Controls;
using HDev.UI.Controls.Theme;

namespace HDev.UI.Designer.Shell;

/// <summary>
/// Le fil d'Ariane sous la surface : la chaîne des conteneurs de la racine jusqu'à
/// la sélection. Un clic sur un maillon sélectionne ce conteneur.
/// </summary>
public sealed class SelectionBreadcrumb : Control
{
    private const double BarHeight = 30;
    private const double SegmentPadding = 6;
    private const double SeparatorWidth = 16;

    private readonly List<(Rect Rect, XElement Element)> _segments = new();
    private IReadOnlyList<XElement> _chain = Array.Empty<XElement>();
    private XElement? _hover;

    public SelectionBreadcrumb()
    {
        HDevTheme.VariantChanged += (_, _) => InvalidateVisual();
    }

    /// <summary>Levé quand un maillon est cliqué.</summary>
    public event EventHandler<XElement>? ElementClicked;

    /// <summary>La chaîne affichée, de la racine à la sélection.</summary>
    public IReadOnlyList<XElement> Chain => _chain;

    /// <summary>Affiche la chaîne de <paramref name="selected"/> (null : vide).</summary>
    public void Show(XElement? selected)
    {
        var chain = new List<XElement>();
        for (var e = selected; e != null; e = e.Parent) chain.Insert(0, e);
        _chain = chain;
        _hover = null;
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize)
        => new(double.IsInfinity(availableSize.Width) ? 400 : availableSize.Width, BarHeight);

    public Rect? SegmentRect(XElement element)
    {
        foreach (var (rect, e) in _segments)
            if (e == element) return rect;
        return null;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var hover = Hit(e.GetPosition(this));
        if (hover == _hover) return;
        _hover = hover;
        Cursor = hover != null ? new Cursor(StandardCursorType.Hand) : Cursor.Default;
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _hover = null;
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (Hit(e.GetPosition(this)) is { } element)
        {
            e.Handled = true;
            ElementClicked?.Invoke(this, element);
        }
    }

    private XElement? Hit(Point p)
    {
        foreach (var (rect, element) in _segments)
            if (rect.Contains(p)) return element;
        return null;
    }

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        context.FillRectangle(new SolidColorBrush(HDevTheme.Background.Panel), bounds);
        context.FillRectangle(new SolidColorBrush(HDevTheme.Border.Default), new Rect(0, 0, bounds.Width, 1));
        _segments.Clear();

        var typeface = new Typeface(HDevTheme.Typography.FontFamily);
        var x = 10.0;
        if (_chain.Count == 0)
        {
            var empty = Text("Aucune sélection", typeface, HDevTheme.Text.Secondary);
            context.DrawText(empty, new Point(x, (BarHeight - empty.Height) / 2));
            return;
        }

        for (var i = 0; i < _chain.Count; i++)
        {
            var element = _chain[i];
            var last = i == _chain.Count - 1;
            var label = Text(element.Name.LocalName, typeface,
                last ? HDevTheme.Accent.Foreground : _hover == element ? HDevTheme.Text.Primary : HDevTheme.Text.Secondary);
            var rect = new Rect(x, 5, label.Width + 2 * SegmentPadding, BarHeight - 10);
            if (last)
                context.DrawRectangle(new SolidColorBrush(HDevTheme.Background.Selection), null, rect, 4, 4);
            else if (_hover == element)
                context.DrawRectangle(new SolidColorBrush(HDevTheme.Background.ControlHover), null, rect, 4, 4);
            context.DrawText(label, new Point(rect.X + SegmentPadding, rect.Center.Y - label.Height / 2));
            _segments.Add((rect, element));
            x = rect.Right;
            if (!last)
            {
                HDevIcons.Draw(context, HDevIcon.ChevronRight, new Point(x + SeparatorWidth / 2, rect.Center.Y), 10, HDevTheme.Text.Tertiary);
                x += SeparatorWidth;
            }
        }
    }

    private static FormattedText Text(string text, Typeface typeface, Color color)
        => new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, HDevTheme.Typography.FontSizeCaption, new SolidColorBrush(color));
}
