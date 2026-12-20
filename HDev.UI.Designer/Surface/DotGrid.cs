using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using HDev.UI.Controls.Theme;

namespace HDev.UI.Designer.Surface;

/// <summary>Le fond de la surface : une trame de points tous les 16 px, discrète, comme une table de montage.</summary>
public sealed class DotGrid : Control
{
    public const double Step = 16;

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        var background = HDevTheme.Background.PanelAlt;
        context.FillRectangle(new SolidColorBrush(background), bounds);
        var dot = new SolidColorBrush(HDevTheme.IsDark
            ? Color.FromArgb(40, 255, 255, 255)
            : Color.FromArgb(46, 0, 0, 0));
        for (var y = Step / 2; y < bounds.Height; y += Step)
            for (var x = Step / 2; x < bounds.Width; x += Step)
                context.FillRectangle(dot, new Rect(x - 0.75, y - 0.75, 1.5, 1.5));
    }
}
