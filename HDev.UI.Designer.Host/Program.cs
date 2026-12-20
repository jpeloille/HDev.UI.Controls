using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Threading;
using Avalonia.Themes.Fluent;
using HDev.UI.Controls.Theme;

namespace HDev.UI.Designer.Host;

/// <summary>
/// hdev-designer — hôte du designer de vues, lancé par le plugin Rider.
///
///   hdev-designer [vue.axaml] [--probe &lt;dossier&gt;]… [--dark]
///   hdev-designer --embed &lt;port&gt;     (intégré à Rider : surface hors écran, socket locale)
///   hdev-designer vue.axaml --screenshot apercu.png [--select 0/1] [--view design|partage|xaml] [--width 1400 --height 860]
///
/// Dialogue avec l'IDE, une ligne par message :
///   sortie standard : « hdev-designer:ready », « hdev-designer:saved &lt;chemin&gt; »
///   entrée standard : « activate » (premier plan), « reload » (relire le fichier), « quit »
/// </summary>
public static class Program
{
    public const string Protocol = "hdev-designer:";

    internal static Options Options { get; private set; } = new();

    [STAThread]
    public static int Main(string[] args)
    {
        Options = Options.Parse(args);
        if (Options.Error != null)
        {
            Console.Error.WriteLine(Options.Error);
            Console.Error.WriteLine(Options.Usage);
            return 2;
        }
        if (Options.Screenshot != null) return Screenshot.Run(Options);
        if (Options.EmbedPort != null) return Embedded.Run(Options.EmbedPort.Value);

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        return 0;
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<DesignerApp>()
            .UsePlatformDetect()
            // Mêmes options que les apps hôtes de la suite : popups en overlay (X11/XWayland)
            .With(new X11PlatformOptions { OverlayPopups = true })
            .WithInterFont()
            .LogToTrace();

    internal static void Send(string message)
    {
        Console.Out.WriteLine(Protocol + message);
        Console.Out.Flush();
    }
}

internal sealed class Options
{
    public const string Usage =
        "Usage : hdev-designer [vue.axaml] [--probe <dossier>]... [--dark] | --embed <port> [--screenshot <png> [--select 0/1] [--view design|partage|xaml] [--width N --height N]]";

    public string? File { get; private set; }
    public List<string> ProbeDirectories { get; } = new();
    public bool Dark { get; private set; }
    public string? Screenshot { get; private set; }
    public int[]? Select { get; private set; }
    public HDev.UI.Designer.Shell.DesignerViewMode View { get; private set; }
    public int Width { get; private set; } = 1400;
    public int Height { get; private set; } = 860;
    public string? Error { get; private set; }
    public int? EmbedPort { get; private set; }

    public static Options Parse(string[] args)
    {
        var o = new Options();
        for (var i = 0; i < args.Length; i++)
        {
            string? Next() => i + 1 < args.Length ? args[++i] : null;
            switch (args[i])
            {
                case "--probe":
                    if (Next() is { } dir) o.ProbeDirectories.Add(dir);
                    break;
                case "--embed":
                    if (int.TryParse(Next(), NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port is > 0 and < 65536)
                        o.EmbedPort = port;
                    else
                        o.Error = "--embed attend un numéro de port";
                    break;
                case "--dark":
                    o.Dark = true;
                    break;
                case "--screenshot":
                    o.Screenshot = Next();
                    break;
                case "--select":
                    o.Select = Next()?.Split('/', StringSplitOptions.RemoveEmptyEntries)
                        .Select(s => int.Parse(s, CultureInfo.InvariantCulture)).ToArray();
                    break;
                case "--view":
                    switch (Next())
                    {
                        case "design": o.View = HDev.UI.Designer.Shell.DesignerViewMode.Design; break;
                        case "partage": o.View = HDev.UI.Designer.Shell.DesignerViewMode.Split; break;
                        case "xaml": o.View = HDev.UI.Designer.Shell.DesignerViewMode.Xaml; break;
                        default: o.Error = "--view attend design, partage ou xaml"; break;
                    }
                    break;
                case "--width":
                    o.Width = int.Parse(Next() ?? "1400", CultureInfo.InvariantCulture);
                    break;
                case "--height":
                    o.Height = int.Parse(Next() ?? "860", CultureInfo.InvariantCulture);
                    break;
                default:
                    if (args[i].StartsWith("--", StringComparison.Ordinal)) o.Error = $"Option inconnue : {args[i]}";
                    else o.File = args[i];
                    break;
            }
        }
        if (o.File != null && !System.IO.File.Exists(o.File)) o.Error = $"Fichier introuvable : {o.File}";
        return o;
    }
}

/// <summary>Même amorçage que les apps de la suite (cf. HDev.UI.Controls.Demo/App.axaml).</summary>
internal sealed class DesignerApp : Application
{
    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        Styles.Add(new StyleInclude(new Uri("avares://hdev-designer/"))
        {
            Source = new Uri("avares://HDev.UI.Controls/Theme/DataGrid/Index.axaml"),
        });
        HDevTheme.ApplyTo(this);
        if (Program.Options.Dark) HDevTheme.Variant = HDevThemeVariant.Dark;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new DesignerWindow(Program.Options);
            desktop.MainWindow = window;
            StdinListener.Start(window);
        }
        base.OnFrameworkInitializationCompleted();
    }
}

/// <summary>Lit les commandes de l'IDE sur l'entrée standard (fil d'arrière-plan).</summary>
internal static class StdinListener
{
    public static void Start(DesignerWindow window)
    {
        if (!Console.IsInputRedirected) return;
        var thread = new Thread(() =>
        {
            string? line;
            while ((line = Console.In.ReadLine()) != null)
            {
                var command = line.Trim();
                Dispatcher.UIThread.Post(() => window.HandleCommand(command));
            }
        }) { IsBackground = true, Name = "hdev-designer stdin" };
        thread.Start();
    }
}

/// <summary>Rendu hors écran du designer (documentation, contrôle visuel, tests).</summary>
internal static class Screenshot
{
    public static int Run(Options options)
    {
        AppBuilder.Configure<DesignerApp>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .WithInterFont()
            .SetupWithoutStarting();

        var window = new DesignerWindow(options) { Width = options.Width, Height = options.Height };
        window.Show();
        Pump(window);
        if (options.Select != null && window.Designer.Document.FindByPath(options.Select) is { } element)
            window.Designer.Surface.SelectedElement = element;
        window.Designer.ViewMode = options.View;
        Pump(window);
        using var frame = window.CaptureRenderedFrame()
            ?? throw new InvalidOperationException("Aucun rendu");
        frame.Save(options.Screenshot!, new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        Console.WriteLine(options.Screenshot);
        return 0;
    }

    private static void Pump(Window window)
    {
        for (var i = 0; i < 4; i++)
        {
            Dispatcher.UIThread.RunJobs();
            window.Measure(new Size(window.Width, window.Height));
            window.Arrange(new Rect(0, 0, window.Width, window.Height));
        }
        Dispatcher.UIThread.RunJobs();
    }
}
