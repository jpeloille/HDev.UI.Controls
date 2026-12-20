using System.Text;
using System.Xml;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using HDev.UI.Controls;
using HDev.UI.Controls.Theme;
using Avalonia.Threading;
using HDev.UI.Designer.Inspector;
using HDev.UI.Designer.Model;
using HDev.UI.Designer.Shell;
using HDev.UI.Designer.Surface;
using HDev.UI.Designer.Toolbox;

namespace HDev.UI.Designer;

/// <summary>
/// Le designer de vues complet, façon DevExpress : boîte à outils en tuiles à gauche,
/// au centre l'onglet du fichier, la surface (ou le XAML, ou les deux) et le fil
/// d'Ariane de la sélection, à droite la structure et les propriétés.
///
/// Utilisation :
/// <code>
/// var designer = new HDevViewDesigner();
/// designer.Open("Views/ClientView.axaml");
/// </code>
/// Raccourcis : Ctrl+S enregistrer, Ctrl+Z / Ctrl+Y annuler / rétablir, Suppr,
/// Ctrl+D dupliquer, flèches (Maj : ×10) pour décaler dans un Canvas, Échap.
/// Boîte à outils : glisser une tuile sur la surface la pose où elle tombe ; clic =
/// outil armé (cliquer ou tracer sur la surface ; Maj garde l'outil) ; double-clic =
/// insertion dans le conteneur sélectionné. Ctrl+molette : zoom.
/// </summary>
public sealed class HDevViewDesigner : UserControl
{
    private readonly XamlTypeResolver _resolver;
    private readonly ControlCatalog _catalog;
    private readonly HDevDesignSurface _surface;
    private readonly HDevPropertyGrid _inspector = new();
    private readonly HDevToolboxPanel _toolbox;
    private readonly HDevTreeView _outline = new();
    private readonly HDevToolbar _toolbar = new();
    private readonly HDevStatusBar _status = new();
    private readonly DocumentBar _documentBar = new();
    private readonly SelectionBreadcrumb _breadcrumb = new();
    private readonly TextBox _xamlEditor;
    private readonly Grid _work = new() { RowDefinitions = new RowDefinitions("*,0,0") };
    private readonly GridSplitter _workSplitter = new() { ResizeDirection = GridResizeDirection.Rows, IsVisible = false };
    private readonly DispatcherTimer _xamlTyping = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private readonly HDevStatusBarPanel _statusMain;
    private readonly HDevStatusBarPanel _statusGeometry;
    private readonly HDevStatusBarPanel _statusSnap;
    private readonly HDevStatusBarPanel _statusFile;
    private DesignerViewMode _appliedMode = DesignerViewMode.Design;
    private bool _settingEditorText;
    private DateTime? _lastReload;
    private HDevToolbarButton _undoButton = null!;
    private HDevToolbarButton _redoButton = null!;
    private HDevToolbarButton _xamlToggle = null!;
    private bool _syncingOutline;
    private string? _xamlAtSwitch;

    public HDevViewDesigner() : this(new XamlTypeResolver(), ControlCatalog.CreateDefault()) { }

    public HDevViewDesigner(XamlTypeResolver resolver, ControlCatalog catalog)
    {
        _resolver = resolver;
        _catalog = catalog;
        _surface = new HDevDesignSurface(resolver);
        _xamlEditor = new TextBox
        {
            AcceptsReturn = true,
            AcceptsTab = true,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = new FontFamily("Cascadia Mono, JetBrains Mono, DejaVu Sans Mono, monospace"),
            FontSize = 13,
            BorderThickness = new Thickness(0),
        };

        _toolbox = new HDevToolboxPanel(catalog);
        _statusMain = _status.AddPanel("Prêt");
        _statusGeometry = _status.AddPanel("");
        _statusFile = _status.AddPanel("", HDevStatusBarPanelAlignment.Right);
        _statusSnap = _status.AddPanel("", HDevStatusBarPanelAlignment.Right);

        BuildToolbar();
        BuildToolbox();

        _surface.SelectionChanged += (_, _) => { SyncOutlineSelection(); UpdateInspector(); UpdateBreadcrumb(); UpdateStatus(); };
        _surface.ViewRebuilt += (_, _) => { RebuildOutline(); UpdateInspector(); UpdateBreadcrumb(); UpdateStatus(); };
        _surface.ActiveToolChanged += (_, _) =>
        {
            if (_surface.ActiveTool == null) _toolbox.Tiles.SelectedItem = null;
            UpdateStatus();
        };
        _surface.ZoomChanged += (_, _) => _documentBar.Zoom = _surface.Zoom;
        _outline.SelectedNodeChanged += (_, _) =>
        {
            if (!_syncingOutline && _outline.SelectedNode?.Tag is XElement e) _surface.SelectedElement = e;
        };
        _breadcrumb.ElementClicked += (_, element) => _surface.SelectedElement = element;
        _documentBar.ModeChanged += (_, _) => ApplyViewMode();
        _documentBar.ZoomInRequested += (_, _) => _surface.ZoomIn();
        _documentBar.ZoomOutRequested += (_, _) => _surface.ZoomOut();
        _documentBar.ZoomResetRequested += (_, _) => _surface.Zoom = 1;
        _xamlEditor.TextChanged += (_, _) =>
        {
            if (_settingEditorText || _appliedMode != DesignerViewMode.Split) return;
            _xamlTyping.Stop();
            _xamlTyping.Start();
        };
        _xamlTyping.Tick += (_, _) =>
        {
            _xamlTyping.Stop();
            CommitXamlEditor();
        };

        Content = BuildLayout();
        ApplyTheme();
        HDevTheme.VariantChanged += (_, _) => ApplyTheme();

        Document = DesignDocument.CreateNew();
        Document.MarkSaved();
    }

    // ═══════════════════════════════════════════════════════════════
    // API
    // ═══════════════════════════════════════════════════════════════

    public XamlTypeResolver Resolver => _resolver;
    public ControlCatalog Catalog => _catalog;
    public HDevDesignSurface Surface => _surface;

    /// <summary>Fichier ouvert (null pour une vue nouvelle pas encore enregistrée).</summary>
    public string? FilePath { get; private set; }

    /// <summary>Levé après chaque enregistrement, avec le chemin écrit.</summary>
    public event EventHandler<string>? Saved;

    /// <summary>Levé quand le document change (titre de fenêtre, indicateur « modifié »).</summary>
    public event EventHandler? DocumentChanged;

    public DesignDocument Document
    {
        get => _surface.Document!;
        private set
        {
            if (_surface.Document != null) _surface.Document.Changed -= OnDocumentChanged;
            _surface.Document = value;
            value.Changed += OnDocumentChanged;
            UpdateCommands();
            DocumentChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public bool IsDirty => Document.IsDirty;

    /// <summary>Surface seule, surface et XAML, ou XAML seul.</summary>
    public DesignerViewMode ViewMode
    {
        get => _appliedMode;
        set => _documentBar.Mode = value;
    }

    /// <summary>La boîte à outils (recherche et tuiles).</summary>
    public HDevToolboxPanel Toolbox => _toolbox;

    /// <summary>Le fil d'Ariane de la sélection.</summary>
    public SelectionBreadcrumb Breadcrumb => _breadcrumb;

    /// <summary>L'inspecteur de propriétés.</summary>
    public HDevPropertyGrid Inspector => _inspector;

    /// <summary>La barre du document (onglet, zoom, mode d'affichage).</summary>
    public DocumentBar DocumentBar => _documentBar;

    /// <summary>L'éditeur XAML (visible en mode Partagé et XAML).</summary>
    public TextBox XamlEditor => _xamlEditor;

    public void New()
    {
        FilePath = null;
        Document = DesignDocument.CreateNew();
        Document.MarkSaved();
    }

    /// <summary>Ouvre un fichier .axaml. Lève <see cref="XmlException"/> si le fichier n'est pas du XML valide.</summary>
    public void Open(string path)
    {
        var text = File.ReadAllText(path);
        var doc = DesignDocument.Parse(text);
        FilePath = Path.GetFullPath(path);
        // Les contrôles de l'application (clr-namespace:…;assembly=MonApp) sont cherchés dans son bin/
        var project = FindProjectDirectory(FilePath);
        if (project != null) _resolver.AddProbeDirectory(Path.Combine(project, "bin"));
        // Ses UserControls dans la boîte à outils (projet compilé)
        if (ProjectControls.AddTo(_catalog, _resolver, FilePath) != null) _toolbox.Tiles.Refresh();
        Document = doc;
        Document.MarkSaved();
        if (_appliedMode != DesignerViewMode.Design) SetEditorText(Document.Serialize());
    }

    /// <summary>Relit le fichier sur disque (modifié par l'éditeur de texte). Sans effet s'il n'a pas changé.</summary>
    public bool ReloadFromDisk()
    {
        if (FilePath == null || !File.Exists(FilePath)) return false;
        var text = File.ReadAllText(FilePath);
        if (text == Document.Serialize()) return false;
        try
        {
            Document.Reload(text);
            _lastReload = DateTime.Now;
            SetStatus("Fichier rechargé depuis le disque");
            return true;
        }
        catch (XmlException ex)
        {
            SetStatus("Le fichier sur disque n'est pas du XAML valide : " + ex.Message);
            return false;
        }
    }

    /// <summary>Enregistre dans <see cref="FilePath"/> (écriture atomique : fichier temporaire puis remplacement).</summary>
    public bool Save()
    {
        if (!CommitXamlEditor()) return false;
        if (FilePath == null) return false;
        var temp = FilePath + ".hdev-tmp";
        File.WriteAllText(temp, Document.Serialize(), new UTF8Encoding(false));
        File.Move(temp, FilePath, overwrite: true);
        Document.MarkSaved();
        SetStatus("Enregistré");
        UpdateStatus();
        Saved?.Invoke(this, FilePath);
        DocumentChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public async Task<bool> SaveAsAsync()
    {
        var top = TopLevel.GetTopLevel(this);
        if (top == null) return false;
        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Enregistrer la vue",
            DefaultExtension = "axaml",
            SuggestedFileName = FilePath != null ? Path.GetFileName(FilePath) : "NouvelleVue.axaml",
            FileTypeChoices = new[] { new FilePickerFileType("Vue Avalonia") { Patterns = new[] { "*.axaml", "*.xaml" } } },
        });
        var path = file?.TryGetLocalPath();
        if (path == null) return false;
        FilePath = path;
        return Save();
    }

    public async Task OpenWithDialogAsync()
    {
        var top = TopLevel.GetTopLevel(this);
        if (top == null) return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Ouvrir une vue",
            AllowMultiple = false,
            FileTypeFilter = new[] { new FilePickerFileType("Vue Avalonia") { Patterns = new[] { "*.axaml", "*.xaml" } } },
        });
        var path = files.Count > 0 ? files[0].TryGetLocalPath() : null;
        if (path == null) return;
        try { Open(path); }
        catch (XmlException ex) { SetStatus("Fichier illisible : " + ex.Message); }
    }

    private static string? FindProjectDirectory(string file)
    {
        for (var dir = Path.GetDirectoryName(file); dir != null; dir = Path.GetDirectoryName(dir))
            if (Directory.EnumerateFiles(dir, "*.csproj").Any()) return dir;
        return null;
    }

    // ═══════════════════════════════════════════════════════════════
    // CONSTRUCTION DE L'INTERFACE
    // ═══════════════════════════════════════════════════════════════

    private void BuildToolbar()
    {
        Button(HDevIcon.Plus, "Nouveau", New, "Nouvelle vue");
        Button(HDevIcon.Document, "Ouvrir", () => _ = OpenWithDialogAsync(), "Ouvrir un fichier .axaml");
        Button(HDevIcon.Check, "Enregistrer", () => { if (FilePath == null) _ = SaveAsAsync(); else Save(); }, "Enregistrer (Ctrl+S)");
        _toolbar.AddSeparator();
        _undoButton = Button(HDevIcon.ChevronLeft, "Annuler", () => Undo(), "Annuler (Ctrl+Z)");
        _redoButton = Button(HDevIcon.ChevronRight, "Rétablir", () => Redo(), "Rétablir (Ctrl+Y)");
        _toolbar.AddSeparator();
        Button(HDevIcon.More, "Dupliquer", _surface.DuplicateSelection, "Dupliquer la sélection (Ctrl+D)");
        Button(HDevIcon.Trash, "Supprimer", _surface.DeleteSelection, "Supprimer la sélection (Suppr)");
        _toolbar.AddSeparator();
        _xamlToggle = _toolbar.AddToggle(null, "XAML");
        _xamlToggle.VectorIcon = HDevIcon.Pencil;
        _xamlToggle.Tooltip = "Basculer entre la surface et le code XAML";
        _xamlToggle.Click += (_, _) => ViewMode = _xamlToggle.IsChecked ? DesignerViewMode.Xaml : DesignerViewMode.Design;
        var snap = _toolbar.AddToggle(null, "Aimanter", isChecked: true);
        snap.VectorIcon = HDevIcon.Pin;
        snap.Tooltip = "Aimanter les positions et tailles sur une grille de 4 px (Canvas)";
        snap.Click += (_, _) => { _surface.SnapSize = snap.IsChecked ? 4 : 0; UpdateStatus(); };
        var dark = _toolbar.AddToggle(null, "Sombre", HDevTheme.IsDark);
        dark.VectorIcon = HDevIcon.Settings;
        dark.Tooltip = "Prévisualiser la vue en thème sombre";
        dark.Click += (_, _) => HDevTheme.Variant = dark.IsChecked ? HDevThemeVariant.Dark : HDevThemeVariant.Light;

        HDevToolbarButton Button(HDevIcon icon, string label, Action action, string tooltip)
        {
            var b = _toolbar.AddButton(null, label, action);
            b.VectorIcon = icon;
            b.Tooltip = tooltip;
            return b;
        }
    }

    private void BuildToolbox()
    {
        var tiles = _toolbox.Tiles;
        tiles.SelectedItemChanged += (_, _) => _surface.ActiveTool = tiles.SelectedItem;
        tiles.ItemActivated += (_, item) => InsertIntoSelection(item);
        tiles.DragMoved += (_, e) => _surface.PreviewExternalDrop(e.Item, e.Pointer.GetPosition(_surface.Overlay));
        tiles.DragEnded += (_, e) =>
        {
            var placed = _surface.CommitExternalDrop(e.Item, e.Pointer.GetPosition(_surface.Overlay));
            tiles.SelectedItem = null;
            if (placed == null) SetStatus($"« {e.Item.DisplayName} » : lâchez-le sur un conteneur de la vue");
        };
        tiles.DragCancelled += (_, _) => { _surface.ClearExternalDrop(); tiles.SelectedItem = null; };
    }

    /// <summary>Insère <paramref name="item"/> dans le conteneur sélectionné (ou celui qui contient la sélection).</summary>
    public void InsertIntoSelection(ToolboxItem item)
    {
        var doc = Document;
        XElement? container = _surface.SelectedElement ?? doc.Root;
        while (container != null && !Accepts(container)) container = container.Parent;
        if (container == null)
        {
            SetStatus("Aucun conteneur libre : sélectionnez un panneau (Grid, StackPanel, Canvas…)");
            return;
        }
        var index = DesignDocument.ContentChildren(container).Count();
        var target = new DropTarget(container, index, default, false,
            CanvasPosition: _surface.View?.ControlOf(container) is Canvas ? new Point(16 + 8 * (index % 10), 16 + 8 * (index % 10)) : null);
        _surface.Place(item, target);
        _surface.ActiveTool = null;
        _surface.Overlay.Focus();
    }

    private bool Accepts(XElement container)
        => _surface.KindOf(container) switch
        {
            ContainerKind.Multiple => true,
            ContainerKind.Single => !DesignDocument.ContentChildren(container).Any(),
            _ => false,
        };

    private Control BuildLayout()
    {
        var toolboxPane = _toolbox;
        var outlinePane = Pane("Structure", new ScrollViewer { Content = _outline });

        var right = new Grid { RowDefinitions = new RowDefinitions("2*,4,3*") };
        Grid.SetRow(outlinePane, 0);
        var rightSplitter = new GridSplitter { ResizeDirection = GridResizeDirection.Rows };
        Grid.SetRow(rightSplitter, 1);
        Grid.SetRow(_inspector, 2);
        right.Children.Add(outlinePane);
        right.Children.Add(rightSplitter);
        right.Children.Add(_inspector);

        // Centre : onglet du fichier, surface et/ou XAML, fil d'Ariane
        Grid.SetRow(_surface, 0);
        Grid.SetRow(_workSplitter, 1);
        Grid.SetRow(_xamlEditor, 2);
        _xamlEditor.IsVisible = false;
        _work.Children.Add(_surface);
        _work.Children.Add(_workSplitter);
        _work.Children.Add(_xamlEditor);
        var center = new DockPanel();
        DockPanel.SetDock(_documentBar, Dock.Top);
        DockPanel.SetDock(_breadcrumb, Dock.Bottom);
        center.Children.Add(_documentBar);
        center.Children.Add(_breadcrumb);
        center.Children.Add(_work);

        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("248,4,*,4,340") };
        var s1 = new GridSplitter { ResizeDirection = GridResizeDirection.Columns };
        var s2 = new GridSplitter { ResizeDirection = GridResizeDirection.Columns };
        Grid.SetColumn(toolboxPane, 0);
        Grid.SetColumn(s1, 1);
        Grid.SetColumn(center, 2);
        Grid.SetColumn(s2, 3);
        Grid.SetColumn(right, 4);
        body.Children.Add(toolboxPane);
        body.Children.Add(s1);
        body.Children.Add(center);
        body.Children.Add(s2);
        body.Children.Add(right);

        var root = new DockPanel();
        DockPanel.SetDock(_toolbar, Dock.Top);
        DockPanel.SetDock(_status, Dock.Bottom);
        root.Children.Add(_toolbar);
        root.Children.Add(_status);
        root.Children.Add(body);
        return root;
    }

    private readonly List<(Border Pane, TextBlock Title)> _panes = new();

    private Control Pane(string title, Control content)
    {
        var header = new TextBlock
        {
            Text = title.ToUpperInvariant(),
            FontSize = HDevTheme.Typography.FontSizeMicro,
            FontWeight = FontWeight.Bold,
            LetterSpacing = 0.6,
            Margin = new Thickness(12, 12, 12, 6),
        };
        var dock = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        dock.Children.Add(header);
        dock.Children.Add(content);
        var border = new Border { Child = dock };
        _panes.Add((border, header));
        return border;
    }

    private void ApplyTheme()
    {
        Background = new SolidColorBrush(HDevTheme.Background.Window);
        foreach (var (pane, title) in _panes)
        {
            pane.Background = new SolidColorBrush(HDevTheme.Background.Panel);
            title.Foreground = new SolidColorBrush(HDevTheme.Text.Secondary);
        }
        _xamlEditor.Background = new SolidColorBrush(HDevTheme.Background.Panel);
        _xamlEditor.Foreground = new SolidColorBrush(HDevTheme.Text.Primary);
    }

    // ═══════════════════════════════════════════════════════════════
    // SYNCHRONISATION
    // ═══════════════════════════════════════════════════════════════

    private void OnDocumentChanged(object? sender, EventArgs e)
    {
        UpdateCommands();
        // Mode Partagé : le XAML suit la surface, sauf pendant qu'on le tape
        if (_appliedMode == DesignerViewMode.Split && !_xamlEditor.IsKeyboardFocusWithin)
            SetEditorText(Document.Serialize());
        UpdateStatus();
        DocumentChanged?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateBreadcrumb() => _breadcrumb.Show(_surface.SelectedElement);

    private void UpdateInspector() => _inspector.Show(Document, _surface.SelectedElement, _surface.View);

    private void RebuildOutline()
    {
        _syncingOutline = true;
        try
        {
            _outline.Nodes.Clear();
            if (_surface.Document == null) return;
            _outline.Nodes.Add(OutlineNode(Document.Root));
            _outline.ExpandAll();
        }
        finally
        {
            _syncingOutline = false;
        }
        SyncOutlineSelection();
    }

    private HDevTreeNode OutlineNode(XElement element)
    {
        var node = new HDevTreeNode(OutlineText(element)) { Tag = element };
        foreach (var child in DesignDocument.ContentChildren(element))
            node.Children.Add(OutlineNode(child));
        return node;
    }

    private static string OutlineText(XElement element)
    {
        var name = element.Attribute(XName.Get("Name", XamlTypeResolver.XamlNs))?.Value;
        var hint = element.Attribute("Text")?.Value ?? element.Attribute("Title")?.Value
                   ?? element.Attribute("Label")?.Value ?? element.Attribute("Content")?.Value;
        var text = element.Name.LocalName;
        if (name != null) text += "  " + name;
        if (hint != null && !XamlValues.IsMarkupExtension(hint)) text += $"  « {hint} »";
        return text;
    }

    private void SyncOutlineSelection()
    {
        _syncingOutline = true;
        try
        {
            _outline.SelectedNode = Find(_outline.Nodes, _surface.SelectedElement);
        }
        finally
        {
            _syncingOutline = false;
        }

        static HDevTreeNode? Find(IEnumerable<HDevTreeNode> nodes, XElement? element)
        {
            if (element == null) return null;
            foreach (var n in nodes)
            {
                if (n.Tag == element) return n;
                if (Find(n.Children, element) is { } found) return found;
            }
            return null;
        }
    }

    private void UpdateCommands()
    {
        _undoButton.IsEnabled = Document.CanUndo;
        _redoButton.IsEnabled = Document.CanRedo;
        _toolbar.InvalidateVisual();
    }

    private string? _transientStatus;

    private void SetStatus(string text)
    {
        _transientStatus = text;
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        var diagnostics = _surface.View?.Diagnostics ?? new List<DesignDiagnostic>();
        string main;
        if (_transientStatus != null)
        {
            main = _transientStatus;
            _transientStatus = null;
        }
        else if (_surface.ActiveTool is { } tool)
            main = $"Outil : {tool.DisplayName} — cliquez ou tracez sur la surface (Échap pour annuler)";
        else if (diagnostics.Count > 0)
            main = $"{diagnostics.Count} avertissement(s) : {diagnostics[0].Message}";
        else if (_surface.SelectedElement is { } sel)
            main = sel.Attribute(XName.Get("Name", XamlTypeResolver.XamlNs))?.Value is { } selName
                ? $"Sélection : {sel.Name.LocalName} · {selName}"
                : $"Sélection : {sel.Name.LocalName}";
        else
            main = "Prêt";
        _statusMain.Text = main;
        _statusGeometry.Text = GeometryText() ?? "";
        _statusSnap.Text = _surface.SnapSize > 0 ? $"Aimanter : {_surface.SnapSize:0} px" : "Aimantation désactivée";
        var state = Document.IsDirty ? "Modifié" : FilePath != null ? "Enregistré" : "Nouvelle vue";
        if (_lastReload is { } reload) state += $" · rechargé à {reload:HH:mm:ss}";
        _statusFile.Text = state;
        _status.InvalidateVisual();
        var fileName = FilePath != null ? Path.GetFileName(FilePath) : "Nouvelle vue";
        _documentBar.FileName = fileName;
        _documentBar.IsDirty = Document.IsDirty;
    }

    /// <summary>« X 16 · Y 52 · 566 × 32 » : la sélection, dans le repère de la vue.</summary>
    private string? GeometryText()
    {
        if (_surface.SelectedElement is not { } sel || _surface.RectOf(sel) is not { } r) return null;
        var origin = _surface.RectOf(Document.Root)?.TopLeft ?? default;
        return $"X {Math.Round(r.X - origin.X)} · Y {Math.Round(r.Y - origin.Y)} · {Math.Round(r.Width)} × {Math.Round(r.Height)}";
    }

    // ═══════════════════════════════════════════════════════════════
    // VUE XAML
    // ═══════════════════════════════════════════════════════════════

    private void ApplyViewMode()
    {
        var mode = _documentBar.Mode;
        if (mode == _appliedMode) return;
        // On quitte le XAML : ce qui a été tapé doit être valide, sinon on y reste
        if (_appliedMode != DesignerViewMode.Design && !CommitXamlEditor())
        {
            _documentBar.Mode = _appliedMode;
            return;
        }
        _appliedMode = mode;
        if (mode != DesignerViewMode.Design) SetEditorText(Document.Serialize());

        var rows = _work.RowDefinitions;
        rows[0].Height = mode == DesignerViewMode.Xaml ? new GridLength(0) : GridLength.Star;
        rows[1].Height = mode == DesignerViewMode.Split ? new GridLength(4) : new GridLength(0);
        rows[2].Height = mode == DesignerViewMode.Design ? new GridLength(0) : GridLength.Star;
        _surface.IsVisible = mode != DesignerViewMode.Xaml;
        _workSplitter.IsVisible = mode == DesignerViewMode.Split;
        _xamlEditor.IsVisible = mode != DesignerViewMode.Design;
        _breadcrumb.IsVisible = mode != DesignerViewMode.Xaml;
        _xamlToggle.IsChecked = mode == DesignerViewMode.Xaml;
        _toolbar.InvalidateVisual();
    }

    private void SetEditorText(string text)
    {
        _settingEditorText = true;
        try
        {
            _xamlAtSwitch = text;
            _xamlEditor.Text = text;
        }
        finally
        {
            _settingEditorText = false;
        }
    }

    /// <summary>Reporte dans le document le XAML tapé à la main. Faux (et on reste en vue XAML) s'il est invalide.</summary>
    private bool CommitXamlEditor()
    {
        if (_appliedMode == DesignerViewMode.Design) return true;
        var text = _xamlEditor.Text ?? "";
        if (text == _xamlAtSwitch) return true;
        try
        {
            Document.Load(text);
            _xamlAtSwitch = text;
            return true;
        }
        catch (XmlException ex)
        {
            SetStatus($"XAML invalide (ligne {ex.LineNumber}) : {ex.Message}");
            return false;
        }
    }

    // ═══════════════════════════════════════════════════════════════
    // CLAVIER
    // ═══════════════════════════════════════════════════════════════

    public bool Undo()
    {
        if (!Document.Undo()) return false;
        UpdateCommands();
        return true;
    }

    public bool Redo()
    {
        if (!Document.Redo()) return false;
        UpdateCommands();
        return true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var inText = e.Source is TextBox;
        if (ctrl && e.Key == Key.S)
        {
            if (FilePath == null) _ = SaveAsAsync(); else Save();
            e.Handled = true;
        }
        else if (ctrl && !inText && (e.Key == Key.Y || e.Key == Key.Z && e.KeyModifiers.HasFlag(KeyModifiers.Shift)))
        {
            Redo();
            e.Handled = true;
        }
        else if (ctrl && !inText && e.Key == Key.Z)
        {
            Undo();
            e.Handled = true;
        }
        if (!e.Handled) base.OnKeyDown(e);
    }
}
