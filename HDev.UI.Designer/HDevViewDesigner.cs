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
using HDev.UI.Designer.Inspector;
using HDev.UI.Designer.Model;
using HDev.UI.Designer.Surface;

namespace HDev.UI.Designer;

/// <summary>
/// Le designer de vues complet, façon DevExpress : boîte à outils à gauche,
/// surface au centre (ou le XAML), structure et propriétés à droite.
///
/// Utilisation :
/// <code>
/// var designer = new HDevViewDesigner();
/// designer.Open("Views/ClientView.axaml");
/// </code>
/// Raccourcis : Ctrl+S enregistrer, Ctrl+Z / Ctrl+Y annuler / rétablir, Suppr,
/// Ctrl+D dupliquer, flèches (Maj : ×10) pour décaler dans un Canvas, Échap.
/// Boîte à outils : clic = outil armé (cliquer ou tracer sur la surface ;
/// Maj garde l'outil), double-clic = insertion dans le conteneur sélectionné.
/// </summary>
public sealed class HDevViewDesigner : UserControl
{
    private readonly XamlTypeResolver _resolver;
    private readonly ControlCatalog _catalog;
    private readonly HDevDesignSurface _surface;
    private readonly HDevPropertyGrid _inspector = new();
    private readonly HDevTreeView _toolbox = new();
    private readonly HDevTreeView _outline = new();
    private readonly HDevToolbar _toolbar = new();
    private readonly HDevStatusBar _status = new();
    private readonly TextBox _xamlEditor;
    private readonly ContentControl _center = new();
    private readonly HDevStatusBarPanel _statusMain;
    private readonly HDevStatusBarPanel _statusFile;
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

        _statusMain = _status.AddPanel("Prêt");
        _statusFile = _status.AddPanel("", HDevStatusBarPanelAlignment.Right);

        BuildToolbar();
        BuildToolbox();

        _surface.SelectionChanged += (_, _) => { SyncOutlineSelection(); UpdateInspector(); UpdateStatus(); };
        _surface.ViewRebuilt += (_, _) => { RebuildOutline(); UpdateInspector(); UpdateStatus(); };
        _surface.ActiveToolChanged += (_, _) =>
        {
            if (_surface.ActiveTool == null && _toolbox.SelectedNode?.Tag is ToolboxItem) _toolbox.SelectedNode = null;
            UpdateStatus();
        };
        _outline.SelectedNodeChanged += (_, _) =>
        {
            if (!_syncingOutline && _outline.SelectedNode?.Tag is XElement e) _surface.SelectedElement = e;
        };

        _center.Content = _surface;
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
        Document = doc;
        Document.MarkSaved();
        ShowDesign();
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
        _xamlToggle.Click += (_, _) => { if (_xamlToggle.IsChecked) ShowXaml(); else ShowDesign(); };
        var snap = _toolbar.AddToggle(null, "Aimanter", isChecked: true);
        snap.VectorIcon = HDevIcon.Pin;
        snap.Tooltip = "Aimanter les positions et tailles sur une grille de 4 px (Canvas)";
        snap.Click += (_, _) => _surface.SnapSize = snap.IsChecked ? 4 : 0;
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
        foreach (var group in _catalog.ByCategory())
        {
            var category = new HDevTreeNode(group.Key) { IsExpanded = true };
            foreach (var item in group)
                category.Children.Add(new HDevTreeNode(item.DisplayName) { Tag = item });
            _toolbox.Nodes.Add(category);
        }
        _toolbox.SelectedNodeChanged += (_, _) =>
            _surface.ActiveTool = _toolbox.SelectedNode?.Tag as ToolboxItem;
        _toolbox.NodeDoubleClicked += (_, node) =>
        {
            if (node.Tag is ToolboxItem item) InsertIntoSelection(item);
        };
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
        var toolboxPane = Pane("Boîte à outils", new ScrollViewer { Content = _toolbox });
        var outlinePane = Pane("Structure", new ScrollViewer { Content = _outline });

        var right = new Grid { RowDefinitions = new RowDefinitions("2*,4,3*") };
        Grid.SetRow(outlinePane, 0);
        var rightSplitter = new GridSplitter { ResizeDirection = GridResizeDirection.Rows };
        Grid.SetRow(rightSplitter, 1);
        Grid.SetRow(_inspector, 2);
        right.Children.Add(outlinePane);
        right.Children.Add(rightSplitter);
        right.Children.Add(_inspector);

        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("220,4,*,4,320") };
        var s1 = new GridSplitter { ResizeDirection = GridResizeDirection.Columns };
        var s2 = new GridSplitter { ResizeDirection = GridResizeDirection.Columns };
        Grid.SetColumn(toolboxPane, 0);
        Grid.SetColumn(s1, 1);
        Grid.SetColumn(_center, 2);
        Grid.SetColumn(s2, 3);
        Grid.SetColumn(right, 4);
        body.Children.Add(toolboxPane);
        body.Children.Add(s1);
        body.Children.Add(_center);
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
            Text = title,
            FontSize = HDevTheme.Typography.FontSizeCaption,
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(10, 8, 10, 6),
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
        DocumentChanged?.Invoke(this, EventArgs.Empty);
    }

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
            main = $"Sélection : {sel.Name.LocalName}";
        else
            main = "Prêt";
        _statusMain.Text = main;
        _statusFile.Text = (FilePath != null ? Path.GetFileName(FilePath) : "Nouvelle vue") + (Document.IsDirty ? " — modifié" : "");
        _status.InvalidateVisual();
    }

    // ═══════════════════════════════════════════════════════════════
    // VUE XAML
    // ═══════════════════════════════════════════════════════════════

    private void ShowXaml()
    {
        _xamlAtSwitch = Document.Serialize();
        _xamlEditor.Text = _xamlAtSwitch;
        _center.Content = _xamlEditor;
        _xamlToggle.IsChecked = true;
        _toolbar.InvalidateVisual();
    }

    private void ShowDesign()
    {
        if (!CommitXamlEditor()) return;
        _center.Content = _surface;
        _xamlToggle.IsChecked = false;
        _toolbar.InvalidateVisual();
    }

    /// <summary>Reporte dans le document le XAML tapé à la main. Faux (et on reste en vue XAML) s'il est invalide.</summary>
    private bool CommitXamlEditor()
    {
        if (_center.Content != _xamlEditor) return true;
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
            _xamlToggle.IsChecked = true;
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
