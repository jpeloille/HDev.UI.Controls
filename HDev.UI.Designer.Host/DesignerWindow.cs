using System.Xml;
using Avalonia.Controls;
using Avalonia.Threading;
using HDev.UI.Controls;
using HDev.UI.Designer;

namespace HDev.UI.Designer.Host;

/// <summary>
/// Fenêtre de l'hôte : le designer, le titre « vue.axaml • modifié », la garde
/// de fermeture, et la surveillance du fichier pour suivre les modifications
/// faites dans Rider pendant que le designer est ouvert.
/// </summary>
internal sealed class DesignerWindow : HDevWindow
{
    private readonly FileSystemWatcher? _watcher;
    private bool _closingConfirmed;
    private DispatcherTimer? _reloadDebounce;

    public DesignerWindow(Options options)
    {
        Width = 1400;
        Height = 860;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Designer = new HDevViewDesigner();
        foreach (var dir in options.ProbeDirectories) Designer.Resolver.AddProbeDirectory(dir);
        Content = Designer;

        if (options.File != null)
        {
            try
            {
                Designer.Open(options.File);
                _watcher = Watch(Designer.FilePath!);
            }
            catch (XmlException ex)
            {
                Console.Error.WriteLine($"XAML illisible : {ex.Message}");
            }
        }

        Designer.DocumentChanged += (_, _) => UpdateTitle();
        Designer.Saved += (_, path) => Program.Send("saved " + path);
        UpdateTitle();
        Opened += (_, _) => Program.Send("ready");
    }

    public HDevViewDesigner Designer { get; }

    private void UpdateTitle()
    {
        var name = Designer.FilePath != null ? Path.GetFileName(Designer.FilePath) : "Nouvelle vue";
        Title = $"{name}{(Designer.IsDirty ? " • modifié" : "")} — HDev Designer";
    }

    /// <summary>Commande reçue de l'IDE.</summary>
    public void HandleCommand(string command)
    {
        switch (command)
        {
            case "activate":
                if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
                Activate();
                break;
            case "reload":
                if (!Designer.IsDirty) Designer.ReloadFromDisk();
                break;
            case "quit":
                Close();
                break;
        }
    }

    // ── Fichier modifié dans Rider ───────────────────────────────────

    private FileSystemWatcher Watch(string path)
    {
        var watcher = new FileSystemWatcher(Path.GetDirectoryName(path)!, Path.GetFileName(path))
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
            EnableRaisingEvents = true,
        };
        // Les éditeurs écrivent souvent en plusieurs temps (fichier temporaire, renommage) : on attend le calme
        void OnChange(object? s, FileSystemEventArgs e) => Dispatcher.UIThread.Post(ScheduleReload);
        watcher.Changed += OnChange;
        watcher.Created += OnChange;
        watcher.Renamed += (s, e) => Dispatcher.UIThread.Post(ScheduleReload);
        return watcher;
    }

    private void ScheduleReload()
    {
        _reloadDebounce ??= new DispatcherTimer(TimeSpan.FromMilliseconds(300), DispatcherPriority.Background, (_, _) =>
        {
            _reloadDebounce!.Stop();
            // Modifications locales non enregistrées : on ne les écrase pas, le designer garde la main
            if (!Designer.IsDirty) Designer.ReloadFromDisk();
        });
        _reloadDebounce.Stop();
        _reloadDebounce.Start();
    }

    // ── Fermeture ────────────────────────────────────────────────────

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (_closingConfirmed || !Designer.IsDirty) return;
        e.Cancel = true;
        var answer = await HDevMessageBox.ShowAsync(this,
            "La vue a été modifiée. Enregistrer avant de fermer ?", "HDev Designer",
            HDevMessageBoxButtons.YesNoCancel, HDevMessageBoxIcon.Question);
        if (answer == HDevDialogResult.Cancel || answer == HDevDialogResult.None) return;
        if (answer == HDevDialogResult.Yes && !Designer.Save()) return;
        _closingConfirmed = true;
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        _watcher?.Dispose();
        base.OnClosed(e);
    }
}
