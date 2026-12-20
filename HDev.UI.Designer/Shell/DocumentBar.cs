using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using HDev.UI.Controls;
using HDev.UI.Controls.Theme;

namespace HDev.UI.Designer.Shell;

/// <summary>Ce que montre la zone centrale du designer.</summary>
public enum DesignerViewMode
{
    /// <summary>La surface seule.</summary>
    Design,
    /// <summary>La surface en haut, le XAML en bas, synchronisés.</summary>
    Split,
    /// <summary>Le XAML seul.</summary>
    Xaml,
}

/// <summary>
/// La barre au-dessus de la surface : l'onglet du fichier (point orange s'il est
/// modifié), le zoom et le choix Design / Partagé / XAML.
/// </summary>
public sealed class DocumentBar : UserControl
{
    private readonly TextBlock _fileName = new() { VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeight.Medium };
    private readonly Ellipse _dirtyDot = new() { Width = 7, Height = 7, Margin = new Thickness(8, 1, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _tab = new() { BorderThickness = new Thickness(0, 0, 0, 2), Padding = new Thickness(4, 0) };
    private readonly HDevIconButton _zoomOut = new() { Icon = HDevIcon.Minus, Variant = ButtonVariant.Ghost, Size = ButtonSize.Small };
    private readonly HDevIconButton _zoomIn = new() { Icon = HDevIcon.Plus, Variant = ButtonVariant.Ghost, Size = ButtonSize.Small };
    private readonly HDevButton _zoomValue = new() { Variant = ButtonVariant.Ghost, Size = ButtonSize.Small, MinWidth = 56 };
    private readonly HDevToggleButtonGroup _modes = new() { Margin = new Thickness(12, 0, 0, 0) };
    private readonly Border _bottomLine = new() { Height = 1, VerticalAlignment = VerticalAlignment.Bottom };
    private DesignerViewMode _mode;
    private bool _syncing;

    public DocumentBar()
    {
        _modes.Add("Design", isSelected: true);
        _modes.Add("Partagé");
        _modes.Add("XAML");
        _modes.SelectionChanged += (_, _) =>
        {
            if (_syncing || _modes.SelectedIndex < 0) return;
            Mode = (DesignerViewMode)_modes.SelectedIndex;
        };
        ToolTip.SetTip(_modes, "Surface, surface et XAML côte à côte, ou XAML seul");
        _zoomOut.Click += (_, _) => ZoomOutRequested?.Invoke(this, EventArgs.Empty);
        _zoomIn.Click += (_, _) => ZoomInRequested?.Invoke(this, EventArgs.Empty);
        _zoomValue.Click += (_, _) => ZoomResetRequested?.Invoke(this, EventArgs.Empty);
        ToolTip.SetTip(_zoomOut, "Zoom arrière (Ctrl+molette)");
        ToolTip.SetTip(_zoomIn, "Zoom avant (Ctrl+molette)");
        ToolTip.SetTip(_zoomValue, "Revenir à 100 %");

        _tab.Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { _fileName, _dirtyDot } };
        var zoom = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _zoomOut, _zoomValue, _zoomIn },
        };

        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"), Margin = new Thickness(12, 0, 10, 0) };
        Grid.SetColumn(_tab, 0);
        Grid.SetColumn(zoom, 2);
        Grid.SetColumn(_modes, 3);
        row.Children.Add(_tab);
        row.Children.Add(zoom);
        row.Children.Add(_modes);

        var root = new Grid { Height = 40 };
        root.Children.Add(_bottomLine);
        root.Children.Add(row);
        Content = root;

        FileName = "Nouvelle vue";
        Zoom = 1;
        ApplyTheme();
        HDevTheme.VariantChanged += (_, _) => ApplyTheme();
    }

    public event EventHandler? ModeChanged;
    public event EventHandler? ZoomInRequested;
    public event EventHandler? ZoomOutRequested;
    public event EventHandler? ZoomResetRequested;

    public string FileName
    {
        get => _fileName.Text ?? "";
        set => _fileName.Text = value;
    }

    public bool IsDirty
    {
        get => _dirtyDot.IsVisible;
        set
        {
            _dirtyDot.IsVisible = value;
            ToolTip.SetTip(_tab, value ? "Modifications non enregistrées" : null);
        }
    }

    public double Zoom
    {
        set => _zoomValue.Text = Math.Round(value * 100).ToString(CultureInfo.CurrentCulture) + " %";
    }

    public string ZoomText => _zoomValue.Text ?? "";

    public DesignerViewMode Mode
    {
        get => _mode;
        set
        {
            if (_mode == value && _modes.SelectedIndex == (int)value) return;
            _mode = value;
            _syncing = true;
            try { _modes.SelectedIndex = (int)value; }
            finally { _syncing = false; }
            _modes.InvalidateVisual();
            ModeChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void ApplyTheme()
    {
        Background = new SolidColorBrush(HDevTheme.Background.Panel);
        _bottomLine.Background = new SolidColorBrush(HDevTheme.Border.Default);
        _tab.BorderBrush = new SolidColorBrush(HDevTheme.Accent.Primary);
        _dirtyDot.Fill = new SolidColorBrush(HDevTheme.Accent.Primary);
        _fileName.Foreground = new SolidColorBrush(HDevTheme.Text.Primary);
    }
}
