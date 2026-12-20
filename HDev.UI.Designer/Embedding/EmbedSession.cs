using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using HDev.UI.Controls.Theme;
using HDev.UI.Designer.Model;
using HDev.UI.Designer.Surface;

namespace HDev.UI.Designer.Embedding;

/// <summary>
/// Le designer intégré à Rider : seule la surface est dessinée ici, dans une fenêtre
/// hors écran (Avalonia.Headless) dont l'image part vers Rider. La boîte à outils, la
/// structure et l'inspecteur sont des panneaux Rider qui reçoivent l'<c>état</c> en JSON
/// et renvoient des commandes.
///
/// Le texte du fichier appartient à l'éditeur de Rider : chaque modification faite sur
/// la surface est renvoyée en entier (message <c>text</c>) et Rider l'applique à son
/// document ; ce que l'on tape dans Rider revient par le même message.
///
/// Messages reçus : open, resize, mouse, key, text, select, caret, set, tool, insert, drop,
/// dropCancel, command, theme. Messages émis : catalog, state, text, propertyError,
/// parseError, et les bandes d'image (<see cref="EmbedProtocol.Frame"/>).
///
/// Écrans HiDPI : Rider donne sa taille et ses coordonnées en points logiques, avec
/// <c>pixelRatio</c> (pixels de l'écran par point) et <c>scale</c> (agrandissement du
/// contenu, qui ajoute l'échelle de l'interface de Rider). L'image est rendue en pixels
/// de l'écran, la vue agrandie d'autant : elle reste nette.
/// </summary>
public sealed class EmbedSession
{
    /// <summary>Après une sollicitation, on regarde encore l'image ce temps-là (mises en page différées).</summary>
    private static readonly TimeSpan SettleTime = TimeSpan.FromMilliseconds(250);

    private readonly Window _window;
    private readonly ControlCatalog _catalog;
    private readonly Action<JsonObject> _sendJson;
    private readonly FrameSink _sendFrame;
    private readonly DispatcherTimer _renderTimer;
    private byte[] _previous = Array.Empty<byte>();
    private int _previousWidth;
    private int _previousHeight;
    private DateTime _renderUntil;
    private bool _statePending;
    private bool _applyingRemoteText;
    private bool _selectingFromCaret;
    private bool _disposed;
    private bool _revealPending;
    private readonly LayoutTransformControl _scaleHost;
    private double _pixelRatio = 1;
    private double _scale = 1;
    private string? _viewClass;
    private (string Collection, int Index)? _activeItem;

    /// <summary>Envoie une bande d'image : largeur, hauteur totale, première ligne, nombre de lignes, pixels.</summary>
    public delegate void FrameSink(int width, int height, int firstRow, int rows, ReadOnlySpan<byte> pixels);

    public EmbedSession(Window window, XamlTypeResolver resolver, ControlCatalog catalog,
        Action<JsonObject> sendJson, FrameSink sendFrame)
    {
        _window = window;
        _catalog = catalog;
        _sendJson = sendJson;
        _sendFrame = sendFrame;
        Resolver = resolver;
        Surface = new HDevDesignSurface(resolver);
        _scaleHost = new LayoutTransformControl { Child = Surface };
        _window.Content = _scaleHost;

        // Rider gère lui-même le double-clic et affiche sa propre zone de saisie
        Surface.DoubleClickEditsText = false;
        Surface.InlineEditRequested += (_, e) =>
        {
            e.Handled = true;
            SendInlineEdit(e);
        };

        Surface.SelectionChanged += (_, _) =>
        {
            _activeItem = null;
            // Rider place son curseur sur la balise, sauf si la sélection vient justement du curseur ou de la frappe
            if (!_selectingFromCaret && !_applyingRemoteText) _revealPending = true;
            QueueState();
        };
        Surface.ViewRebuilt += (_, _) => QueueState();
        Surface.ActiveToolChanged += (_, _) => QueueState();
        Surface.ZoomChanged += (_, _) => QueueState();
        _window.LayoutUpdated += (_, _) => Invalidate();

        _renderTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _renderTimer.Tick += (_, _) =>
        {
            if (DateTime.UtcNow <= _renderUntil) RenderFrame();
        };
        _renderTimer.Start();
    }

    public XamlTypeResolver Resolver { get; }
    public HDevDesignSurface Surface { get; }
    public DesignDocument? Document => Surface.Document;

    /// <summary>Pixels de l'écran par point logique de Rider.</summary>
    public double PixelRatio => _pixelRatio;

    /// <summary>Agrandissement du contenu (pixels de l'image par pixel de la vue).</summary>
    public double Scale => _scale;

    /// <summary>Renvoie l'état et regarde l'image (le thème a changé dans un autre onglet).</summary>
    public void Refresh()
    {
        QueueState();
        Invalidate();
    }

    /// <summary>Fin de la session : plus d'image ni d'état.</summary>
    public void Dispose()
    {
        _renderTimer.Stop();
        if (Surface.Document != null) Surface.Document.Changed -= OnDocumentChanged;
        _disposed = true;
    }

    /// <summary>Demande de regarder l'image dans les prochaines millisecondes.</summary>
    public void Invalidate() => _renderUntil = DateTime.UtcNow + SettleTime;

    // ═══════════════════════════════════════════════════════════════
    // MESSAGES REÇUS
    // ═══════════════════════════════════════════════════════════════

    public void Handle(JsonObject message)
    {
        var type = (string?)message["type"];
        switch (type)
        {
            case "open": Open(message); break;
            case "resize": ReadScale(message); Resize(Double(message, "width", 800), Double(message, "height", 600)); break;
            case "mouse": Mouse(message); break;
            case "key": Key(message); break;
            case "text": RemoteText((string?)message["text"] ?? ""); break;
            case "select": Surface.SelectedElement = Find(message["path"]); break;
            case "selectMany": SelectMany(message); break;
            case "editText": EditText(message); break;
            case "inlineText": InlineText(message); break;
            case "collectionItem": ActivateItem((string?)message["collection"], Int(message, "index", -1)); break;
            case "collectionAdd": CollectionAdd((string?)message["collection"], (string?)message["itemType"]); break;
            case "collectionRemove": CollectionRemove((string?)message["collection"], Int(message, "index", -1)); break;
            case "collectionMove": CollectionMove((string?)message["collection"], Int(message, "index", -1), Int(message, "to", -1)); break;
            case "collectionSet": CollectionSet((string?)message["collection"], Int(message, "index", -1), (string?)message["name"], (string?)message["value"]); break;
            case "caret": SelectAtCaret(Int(message, "line", 1), Int(message, "column", 1)); break;
            case "set": SetProperty((string?)message["name"], (string?)message["value"]); break;
            case "tool": Surface.ActiveTool = Item((string?)message["item"]); break;
            case "insert": if (Item((string?)message["item"]) is { } toInsert) Insert(toInsert); break;
            case "drop": Drop(message); break;
            case "dropCancel": Surface.ClearExternalDrop(); break;
            case "command": Command((string?)message["name"], message["value"]); break;
            case "theme": HDevTheme.Variant = (bool?)message["dark"] == true ? HDevThemeVariant.Dark : HDevThemeVariant.Light; break;
        }
        Invalidate();
    }

    private void Open(JsonObject message)
    {
        var path = (string?)message["path"];
        if (path != null && FindProjectDirectory(path) is { } project)
            Resolver.AddProbeDirectory(Path.Combine(project, "bin"));
        // Les UserControls du projet (s'il est compilé) rejoignent la boîte à outils
        if (path != null)
        {
            try { ProjectControls.AddTo(_catalog, Resolver, path); }
            catch (Exception ex) { Console.Error.WriteLine("hdev-designer : contrôles du projet : " + ex.Message); }
        }
        if ((bool?)message["dark"] == true) HDevTheme.Variant = HDevThemeVariant.Dark;
        ReadScale(message);
        Resize(Double(message, "width", 800), Double(message, "height", 600));
        var text = (string?)message["text"] ?? "";
        DesignDocument document;
        try
        {
            document = DesignDocument.Parse(text);
        }
        catch (XmlException ex)
        {
            SendParseError(ex);
            document = DesignDocument.CreateNew();
        }
        Attach(document);
        _viewClass = ProjectControls.ClassOf(document.Root);
        SendCatalog();
        QueueState();
    }

    private void Attach(DesignDocument document)
    {
        if (Surface.Document != null) Surface.Document.Changed -= OnDocumentChanged;
        Surface.Document = document;
        document.Changed += OnDocumentChanged;
        document.MarkSaved();
    }

    private void OnDocumentChanged(object? sender, EventArgs e)
    {
        if (!_applyingRemoteText && Document != null)
            _sendJson(new JsonObject { ["type"] = "text", ["text"] = Document.Serialize() });
        QueueState();
        Invalidate();
    }

    /// <summary>Le texte de l'éditeur de Rider a changé : la surface le suit (sans renvoyer d'écho).</summary>
    private void RemoteText(string text)
    {
        if (Document == null || text == Document.Serialize()) return;
        _applyingRemoteText = true;
        try
        {
            Document.Load(text);
            _sendJson(new JsonObject { ["type"] = "parseError", ["message"] = null });
        }
        catch (XmlException ex)
        {
            SendParseError(ex);
        }
        finally
        {
            _applyingRemoteText = false;
        }
    }

    private void SendParseError(XmlException ex)
        => _sendJson(new JsonObject
        {
            ["type"] = "parseError",
            ["message"] = $"XAML invalide (ligne {ex.LineNumber}) : {ex.Message}",
            ["line"] = ex.LineNumber,
        });

    private void ReadScale(JsonObject message)
    {
        _pixelRatio = Math.Clamp(Double(message, "pixelRatio", _pixelRatio), 0.5, 4);
        _scale = Math.Clamp(Double(message, "scale", _pixelRatio), 0.5, 6);
        _scaleHost.LayoutTransform = Math.Abs(_scale - 1) < 0.001 ? null : new ScaleTransform(_scale, _scale);
    }

    /// <summary>Taille en points logiques de Rider ; la fenêtre, elle, est en pixels de l'écran.</summary>
    private void Resize(double width, double height)
    {
        _window.Width = Math.Clamp(Math.Ceiling(width * _pixelRatio), 50, 8000);
        _window.Height = Math.Clamp(Math.Ceiling(height * _pixelRatio), 50, 8000);
        _window.UpdateLayout();
        Invalidate();
    }

    /// <summary>Point logique de Rider → pixel de la fenêtre.</summary>
    private Point ToWindow(JsonObject m) => new(Double(m, "x") * _pixelRatio, Double(m, "y") * _pixelRatio);

    private void Mouse(JsonObject m)
    {
        var point = ToWindow(m);
        var modifiers = Modifiers(m);
        var button = ((string?)m["button"]) switch
        {
            "right" => MouseButton.Right,
            "middle" => MouseButton.Middle,
            _ => MouseButton.Left,
        };
        switch ((string?)m["kind"])
        {
            case "move": _window.MouseMove(point, modifiers); break;
            case "down": _window.MouseDown(point, button, modifiers); break;
            case "up": _window.MouseUp(point, button, modifiers); break;
            case "wheel": _window.MouseWheel(point, new Vector(Double(m, "dx"), Double(m, "dy")), modifiers); break;
        }
    }

    private void Key(JsonObject m)
    {
        if (!Enum.TryParse<Key>((string?)m["key"], ignoreCase: false, out var key)) return;
        var modifiers = Modifiers(m);
        Surface.Overlay.Focus();
        _window.KeyPress(key, modifiers, PhysicalKey.None, null);
        _window.KeyRelease(key, modifiers, PhysicalKey.None, null);
    }

    private static RawInputModifiers Modifiers(JsonObject m)
    {
        var r = RawInputModifiers.None;
        if ((bool?)m["ctrl"] == true) r |= RawInputModifiers.Control;
        if ((bool?)m["shift"] == true) r |= RawInputModifiers.Shift;
        if ((bool?)m["alt"] == true) r |= RawInputModifiers.Alt;
        if ((bool?)m["meta"] == true) r |= RawInputModifiers.Meta;
        if ((bool?)m["left"] == true) r |= RawInputModifiers.LeftMouseButton;
        if ((bool?)m["rightButton"] == true) r |= RawInputModifiers.RightMouseButton;
        return r;
    }

    /// <summary>Pose une propriété sur l'élément principal, et sur les autres éléments sélectionnés qui l'ont aussi.</summary>
    private void SetProperty(string? name, string? value)
    {
        if (Document is not { } doc || Surface.SelectedElement is not { } element || string.IsNullOrEmpty(name)) return;
        if (value is { Length: 0 }) value = null;
        if (value != null && !XamlValues.IsMarkupExtension(value) && PropertyOf(element, name) is { } property
            && !XamlValues.TryParse(value, property.PropertyType, out _, out var error))
        {
            SendPropertyError(name, error ?? "Valeur invalide");
            return;
        }
        var targets = new List<XElement> { element };
        if (name != "x:Name")
            targets.AddRange(Surface.SelectedElements.Where(e => e != element && PropertyOf(e, name) is { } p
                && (value == null || XamlValues.IsMarkupExtension(value) || XamlValues.TryParse(value, p.PropertyType, out _, out _))));
        try
        {
            var changed = targets.Where(e => doc.GetAttribute(e, name) != value).ToList();
            if (changed.Count == 0) return;
            doc.Edit(() =>
            {
                foreach (var e in changed) doc.SetAttribute(e, name, value);
            });
        }
        catch (ArgumentException ex)
        {
            SendPropertyError(name, ex.Message);
        }
    }

    private void SelectMany(JsonObject m)
    {
        if (m["paths"] is not JsonArray paths) return;
        var elements = paths.Select(Find).OfType<XElement>().ToList();
        var primary = Find(m["primary"]) ?? elements.LastOrDefault();
        Surface.SetSelection(elements, primary);
    }

    // ── Texte sur place ───────────────────────────────────────────

    /// <summary>Double-clic ou F2 dans Rider : x et y (points) désignent le contrôle, sinon la sélection.</summary>
    private void EditText(JsonObject m)
    {
        XElement? element = Surface.SelectedElement;
        if (m["x"] != null && m["y"] != null)
        {
            var point = _window.TranslatePoint(ToWindow(m), Surface.Overlay) ?? default;
            element = Surface.HitTest(point);
        }
        if (element == null || element == Document?.Root && Surface.TextOf(element) == null) return;
        Surface.BeginInlineEdit(element);
    }

    private void SendInlineEdit(InlineEditEventArgs e)
    {
        var topLeft = Surface.Overlay.TranslatePoint(e.Bounds.TopLeft, _window) ?? default;
        var bottomRight = Surface.Overlay.TranslatePoint(e.Bounds.BottomRight, _window) ?? default;
        _sendJson(new JsonObject
        {
            ["type"] = "inlineEdit",
            ["path"] = PathJson(e.Element),
            ["property"] = e.Property,
            ["value"] = e.Value,
            ["x"] = topLeft.X / _pixelRatio,
            ["y"] = topLeft.Y / _pixelRatio,
            ["width"] = (bottomRight.X - topLeft.X) / _pixelRatio,
            ["height"] = (bottomRight.Y - topLeft.Y) / _pixelRatio,
            ["fontSize"] = HDevTheme.Typography.FontSizeBody * Surface.Zoom * _scale / _pixelRatio,
        });
    }

    private void InlineText(JsonObject m)
    {
        if (Find(m["path"]) is not { } element || (string?)m["property"] is not { } property) return;
        Surface.SetInlineText(element, property, (string?)m["value"] ?? "");
    }

    // ── Collections (onglets, items, colonnes) ────────────────────

    private (DesignCollection Collection, XElement Owner)? CollectionOf(string? name)
    {
        if (name == null || Surface.SelectedElement is not { } owner) return null;
        return CollectionCatalog.Find(Surface.View?.TypeOf(owner), name) is { } c ? (c, owner) : null;
    }

    private XElement? ItemAt(string? collection, int index)
    {
        if (CollectionOf(collection) is not { } c) return null;
        var items = DesignDocument.CollectionItems(c.Owner, c.Collection.Name);
        return index >= 0 && index < items.Count ? items[index] : null;
    }

    private void ActivateItem(string? collection, int index)
    {
        _activeItem = collection != null && index >= 0 ? (collection, index) : null;
        QueueState();
    }

    private void CollectionAdd(string? name, string? itemTypeId)
    {
        if (Document is not { } doc || CollectionOf(name) is not { } c) return;
        var count = DesignDocument.CollectionItems(c.Owner, c.Collection.Name).Count;
        var label = (c.Collection.Name == "Columns" ? "Colonne " : "Élément ") + (count + 1).ToString(CultureInfo.InvariantCulture);
        if (c.Collection.TextItems)
        {
            doc.InsertItem(c.Owner, c.Collection.Name, CollectionCatalog.StringElement, count, text: label);
        }
        else
        {
            var type = c.Collection.ItemTypes.FirstOrDefault(t => t.FullName == itemTypeId) ?? c.Collection.ItemTypes.FirstOrDefault();
            if (type == null) return;
            var attributes = new List<KeyValuePair<string, string?>>();
            var labelProperty = new[] { "Header", "Text", "Title", "DisplayText" }
                .FirstOrDefault(n => PropertyCatalog.Find(type, n) is { } p && p.PropertyType == typeof(string));
            if (labelProperty != null) attributes.Add(new(labelProperty, label));
            if (PropertyCatalog.Find(type, "FieldName") != null)
                attributes.Add(new("FieldName", "Champ" + (count + 1).ToString(CultureInfo.InvariantCulture)));
            doc.InsertItem(c.Owner, c.Collection.Name, Resolver.XamlNameFor(type), count, attributes);
        }
        _activeItem = (c.Collection.Name, count);
    }

    private void CollectionRemove(string? name, int index)
    {
        if (Document is not { } doc || ItemAt(name, index) is not { } item) return;
        doc.RemoveItem(item);
        var left = CollectionOf(name) is { } c ? DesignDocument.CollectionItems(c.Owner, c.Collection.Name).Count : 0;
        _activeItem = left == 0 ? null : (name!, Math.Min(index, left - 1));
        QueueState();
    }

    private void CollectionMove(string? name, int index, int to)
    {
        if (Document is not { } doc || ItemAt(name, index) is not { } item || to < 0 || to == index) return;
        doc.MoveItem(item, to);
        _activeItem = (name!, to);
    }

    private void CollectionSet(string? name, int index, string? property, string? value)
    {
        if (Document is not { } doc || ItemAt(name, index) is not { } item || string.IsNullOrEmpty(property)) return;
        if (property == "#text")
        {
            doc.SetText(item, value ?? "");
            return;
        }
        if (value is { Length: 0 }) value = null;
        var type = Resolver.Resolve(item.Name);
        if (value != null && !XamlValues.IsMarkupExtension(value) && type != null && PropertyCatalog.Find(type, property) is { } p
            && !XamlValues.TryParse(value, p.PropertyType, out _, out var error))
        {
            SendPropertyError(property, error ?? "Valeur invalide");
            return;
        }
        if (doc.GetAttribute(item, property) != value) doc.SetAttribute(item, property, value);
    }

    private void SendPropertyError(string name, string message)
        => _sendJson(new JsonObject { ["type"] = "propertyError", ["name"] = name, ["message"] = message });

    private DesignProperty? PropertyOf(XElement element, string name)
    {
        var type = Surface.View?.TypeOf(element);
        if (type == null) return null;
        var parentType = element.Parent != null ? Surface.View?.TypeOf(element.Parent) : null;
        return PropertyCatalog.For(type, parentType).FirstOrDefault(p => p.XamlName == name);
    }

    /// <summary>Double-clic dans la boîte à outils : dans le conteneur sélectionné, ou le premier qui l'accepte en remontant.</summary>
    private void Insert(ToolboxItem item)
    {
        if (Document == null) return;
        var container = Surface.SelectedElement ?? Document.Root;
        while (container != null && !Accepts(container)) container = container.Parent;
        if (container == null) return;
        var index = DesignDocument.ContentChildren(container).Count();
        var canvas = Surface.View?.ControlOf(container) is Canvas;
        Surface.Place(item, new DropTarget(container, index, default, false,
            CanvasPosition: canvas ? new Point(16 + 8 * (index % 10), 16 + 8 * (index % 10)) : null));
        Surface.ActiveTool = null;
    }

    private bool Accepts(XElement container)
        => Surface.KindOf(container) switch
        {
            ContainerKind.Multiple => true,
            ContainerKind.Single => !DesignDocument.ContentChildren(container).Any(),
            _ => false,
        };

    /// <summary>Glisser depuis la boîte à outils de Rider : coordonnées dans l'image de la surface.</summary>
    private void Drop(JsonObject m)
    {
        if (Item((string?)m["item"]) is not { } item) return;
        var point = _window.TranslatePoint(ToWindow(m), Surface.Overlay) ?? default;
        if ((bool?)m["commit"] == true)
        {
            Surface.CommitExternalDrop(item, point);
            Surface.ActiveTool = null;
        }
        else
        {
            Surface.PreviewExternalDrop(item, point);
        }
    }

    private void Command(string? name, JsonNode? value)
    {
        var doc = Document;
        switch (name)
        {
            case "undo": doc?.Undo(); break;
            case "redo": doc?.Redo(); break;
            case "delete": Surface.DeleteSelection(); break;
            case "duplicate": Surface.DuplicateSelection(); break;
            case "zoomIn": Surface.ZoomIn(); break;
            case "zoomOut": Surface.ZoomOut(); break;
            case "zoomReset": Surface.Zoom = 1; break;
            case "align" when Enum.TryParse<AlignMode>((string?)value, out var mode): Surface.Align(mode); break;
            case "sameSize":
                var which = (string?)value ?? "both";
                Surface.MakeSameSize(which != "height", which != "width");
                break;
            case "designData":
                if (value is JsonValue) Surface.UseDesignData = (bool?)value != false; else Surface.ResetDesignData();
                QueueState();
                break;
            case "setViewModel":
                if (Document is { } vmDoc)
                {
                    var id = (string?)value;
                    var vm = string.IsNullOrEmpty(id) ? null : DesignData.ViewModelCandidates(Resolver.Assemblies).FirstOrDefault(t => t.FullName == id);
                    if (vm != null || string.IsNullOrEmpty(id)) vmDoc.SetViewModel(vm == null ? null : Resolver.XamlNameFor(vm));
                }
                break;
            case "selectAll":
                // Les enfants du conteneur de l'élément principal
                if (Surface.SelectedElement is { } current && Document is { } d)
                {
                    var container = current == d.Root ? current : current.Parent!;
                    var siblings = DesignDocument.ContentChildren(container).ToList();
                    if (siblings.Count > 0) Surface.SetSelection(siblings, siblings.Contains(current) ? current : siblings[^1]);
                }
                break;
            case "snap": Surface.SnapSize = (bool?)value == false ? 0 : 4; QueueState(); break;
            case "escape":
                if (Surface.ActiveTool != null) Surface.ActiveTool = null;
                else if (Surface.SelectedElement?.Parent is { } parent) Surface.SelectedElement = parent;
                break;
        }
    }

    // ═══════════════════════════════════════════════════════════════
    // MESSAGES ÉMIS
    // ═══════════════════════════════════════════════════════════════

    private void SendCatalog()
    {
        var items = new JsonArray();
        foreach (var item in _catalog.Items)
        {
            // Une vue ne se pose pas dans elle-même
            if (_viewClass != null && item.Type.FullName == _viewClass) continue;
            items.Add(new JsonObject
            {
                ["id"] = ItemId(item),
                ["category"] = item.Category,
                ["name"] = item.DisplayName,
                ["typeName"] = item.Type.Name,
                ["glyph"] = Toolbox.ToolboxGlyphs.PathFor(item),
            });
        }
        _sendJson(new JsonObject { ["type"] = "catalog", ["items"] = items });
    }

    public static string ItemId(ToolboxItem item) => item.Type.FullName ?? item.Type.Name;

    private ToolboxItem? Item(string? id) => id == null ? null : _catalog.Items.FirstOrDefault(i => ItemId(i) == id);

    /// <summary>Plusieurs changements dans le même tour ne font qu'un message d'état.</summary>
    private void QueueState()
    {
        if (_statePending) return;
        _statePending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _statePending = false;
            if (!_disposed) SendState();
        }, DispatcherPriority.Background);
    }

    /// <summary>Envoie l'état tout de suite (tests).</summary>
    public void SendState() => _sendJson(BuildState());

    public JsonObject BuildState()
    {
        var doc = Document;
        var state = new JsonObject
        {
            ["type"] = "state",
            ["canUndo"] = doc?.CanUndo ?? false,
            ["canRedo"] = doc?.CanRedo ?? false,
            ["zoom"] = Surface.Zoom,
            ["snap"] = Surface.SnapSize > 0,
            ["dark"] = HDevTheme.IsDark,
            ["tool"] = Surface.ActiveTool is { } tool ? ItemId(tool) : null,
        };
        if (doc == null) return state;

        AddDesignData(state, doc);
        state["outline"] = OutlineNode(doc.Root);
        var diagnostics = new JsonArray();
        foreach (var d in Surface.View?.Diagnostics ?? new List<DesignDiagnostic>()) diagnostics.Add(d.Message);
        state["diagnostics"] = diagnostics;

        var selected = Surface.SelectedElement;
        if (selected == null) return state;
        state["selection"] = PathJson(selected);
        var all = new JsonArray();
        foreach (var e in Surface.SelectedElements) all.Add(PathJson(e));
        state["selections"] = all;
        state["selectionCount"] = Surface.SelectedElements.Count;
        state["canEditText"] = Surface.TextOf(selected) != null;
        var chain = new JsonArray();
        for (var e = selected; e != null; e = e.Parent)
            chain.Insert(0, new JsonObject { ["name"] = e.Name.LocalName, ["path"] = PathJson(e) });
        state["chain"] = chain;
        state["selectionType"] = selected.Name.LocalName;
        state["selectionFullType"] = Surface.View?.TypeOf(selected)?.FullName;
        state["selectionName"] = XName(selected);
        if (Surface.RectOf(selected) is { } r)
        {
            var origin = Surface.RectOf(doc.Root)?.TopLeft ?? default;
            state["geometry"] = $"X {Math.Round(r.X - origin.X)} · Y {Math.Round(r.Y - origin.Y)} · {Math.Round(r.Width)} × {Math.Round(r.Height)}";
        }
        state["properties"] = Properties(doc, selected);
        AddCollections(state, doc, selected);
        if (_revealPending)
        {
            _revealPending = false;
            if (XamlPositions.Locate(doc, selected) is { } at)
                state["reveal"] = new JsonObject { ["line"] = at.Line, ["column"] = at.Column };
        }
        return state;
    }

    /// <summary>Le curseur de l'éditeur de texte a bougé : la surface sélectionne l'élément où il se trouve.</summary>
    private void SelectAtCaret(int line, int column)
    {
        if (Document is not { } doc || XamlPositions.ElementAt(doc, line, column) is not { } element) return;
        _selectingFromCaret = true;
        try { Surface.SelectedElement = element; }
        finally { _selectingFromCaret = false; }
    }

    /// <summary>ViewModel, données de conception et chemins proposés au sélecteur de liaison.</summary>
    private void AddDesignData(JsonObject state, DesignDocument doc)
    {
        var view = Surface.View;
        var vmType = view?.DesignDataType ?? DesignData.ViewModelType(doc.Root, Resolver);
        state["designData"] = new JsonObject
        {
            ["enabled"] = Surface.UseDesignData,
            ["type"] = vmType?.Name,
            ["fullType"] = vmType?.FullName,
            ["error"] = view?.DesignDataError,
            ["bindings"] = view?.BindingCount ?? 0,
        };
        if (vmType != null)
        {
            var members = new JsonArray();
            foreach (var m in DesignData.Members(vmType))
                members.Add(new JsonObject { ["path"] = m.Path, ["type"] = m.TypeName, ["kind"] = m.Kind });
            state["bindingSource"] = new JsonObject { ["type"] = vmType.Name, ["members"] = members };
        }
        var candidates = new JsonArray();
        foreach (var t in DesignData.ViewModelCandidates(Resolver.Assemblies.Where(a => !IsFrameworkAssembly(a))))
            candidates.Add(new JsonObject { ["id"] = t.FullName, ["name"] = t.Name, ["namespace"] = t.Namespace });
        state["viewModels"] = candidates;
    }

    private static bool IsFrameworkAssembly(System.Reflection.Assembly a)
    {
        var name = a.GetName().Name ?? "";
        return name.StartsWith("Avalonia", StringComparison.Ordinal) || name.StartsWith("System", StringComparison.Ordinal)
               || name.StartsWith("Microsoft", StringComparison.Ordinal)
               || name is "HDev.UI.Controls" or "HDev.UI.DataGrid" or "HDev.UI.Designer" or "hdev-designer";
    }

    private void AddCollections(JsonObject state, DesignDocument doc, XElement owner)
    {
        var collections = CollectionCatalog.For(Surface.View?.TypeOf(owner));
        if (collections.Count == 0) return;
        var array = new JsonArray();
        foreach (var c in collections)
        {
            var types = new JsonArray();
            foreach (var t in c.ItemTypes) types.Add(new JsonObject { ["id"] = t.FullName, ["name"] = t.Name });
            var items = new JsonArray();
            foreach (var item in DesignDocument.CollectionItems(owner, c.Name))
                items.Add(new JsonObject { ["label"] = CollectionCatalog.Label(item), ["type"] = item.Name.LocalName });
            array.Add(new JsonObject { ["name"] = c.Name, ["text"] = c.TextItems, ["itemTypes"] = types, ["items"] = items });
        }
        state["collections"] = array;

        if (_activeItem is not { } active || ItemAt(active.Collection, active.Index) is not { } itemElement) return;
        JsonArray rows;
        if (itemElement.Name == CollectionCatalog.StringElement)
        {
            rows = new JsonArray
            {
                new JsonObject { ["name"] = "#text", ["category"] = "", ["kind"] = "text", ["value"] = itemElement.Value, ["typeName"] = "String" },
            };
        }
        else
        {
            var itemType = Resolver.Resolve(itemElement.Name);
            object? live = Surface.View?.Items.GetValueOrDefault(itemElement);
            rows = Properties(doc, itemElement, itemType, null, live, includeName: false);
        }
        state["collectionItem"] = new JsonObject
        {
            ["collection"] = active.Collection,
            ["index"] = active.Index,
            ["type"] = itemElement.Name.LocalName,
            ["properties"] = rows,
        };
    }

    private JsonArray Properties(DesignDocument doc, XElement element)
    {
        var type = Surface.View?.TypeOf(element);
        var parentType = element.Parent != null ? Surface.View?.TypeOf(element.Parent) : null;
        return Properties(doc, element, type, parentType, Surface.View?.ControlOf(element), includeName: true);
    }

    private static JsonArray Properties(DesignDocument doc, XElement element, Type? type, Type? parentType, object? live, bool includeName)
    {
        var rows = new JsonArray();
        var listed = new HashSet<string>();

        void Add(string name, string category, Type valueType, DesignProperty? property, bool bindingOnly = false)
        {
            listed.Add(name);
            var underlying = Nullable.GetUnderlyingType(valueType) ?? valueType;
            string? value;
            try { value = doc.GetAttribute(element, name); }
            catch (ArgumentException) { value = null; }
            var effective = property != null && live != null ? property.GetValue(live) : null;
            var row = new JsonObject
            {
                ["name"] = name,
                ["category"] = category,
                ["kind"] = bindingOnly ? "binding"
                    : underlying == typeof(bool) ? "bool"
                    : underlying.IsEnum ? "enum"
                    : underlying == typeof(Color) || typeof(IBrush).IsAssignableFrom(underlying) ? "color"
                    : "text",
                ["value"] = value,
                ["effective"] = effective != null ? Describe(effective) : null,
                ["binding"] = value != null && XamlValues.IsMarkupExtension(value) ? DesignData.BindingPath(value) : null,
                ["typeName"] = underlying.Name,
            };
            if (underlying.IsEnum)
            {
                var options = new JsonArray();
                foreach (var n in Enum.GetNames(underlying)) options.Add(n);
                row["options"] = options;
            }
            rows.Add(row);
        }

        if (includeName) Add("x:Name", "", typeof(string), null);
        if (type != null)
        {
            foreach (var p in PropertyCatalog.For(type, parentType))
                Add(p.XamlName, p.Category, p.PropertyType, p);
            // ItemsSource, SelectedItem, Command… : se lient, ne se saisissent pas
            foreach (var p in PropertyCatalog.BindableOnly(type))
                Add(p.XamlName, p.Category, p.PropertyType, p, bindingOnly: true);
        }
        foreach (var attribute in DesignDocument.PropertyAttributes(element).ToList())
        {
            var name = DesignDocument.XamlNameOf(attribute);
            if (!listed.Contains(name)) Add(name, "Autres attributs", typeof(string), null);
        }
        return rows;
    }

    /// <summary>Valeur effective lisible : une collection liée s'affiche « 5 éléments ».</summary>
    private static string? Describe(object value)
    {
        if (value is System.Collections.ICollection c) return $"{c.Count} élément{(c.Count > 1 ? "s" : "")}";
        if (value is System.Windows.Input.ICommand) return "commande";
        if (value is System.Collections.IEnumerable and not string) return "collection";
        return XamlValues.Format(value);
    }

    private static JsonObject OutlineNode(XElement element)
    {
        var children = new JsonArray();
        foreach (var child in DesignDocument.ContentChildren(element)) children.Add(OutlineNode(child));
        var hint = element.Attribute("Text")?.Value ?? element.Attribute("Title")?.Value
                   ?? element.Attribute("Label")?.Value ?? element.Attribute("Content")?.Value;
        return new JsonObject
        {
            ["type"] = element.Name.LocalName,
            ["name"] = XName(element),
            ["hint"] = hint != null && !XamlValues.IsMarkupExtension(hint) ? hint : null,
            ["path"] = PathJson(element),
            ["children"] = children,
        };
    }

    private static string? XName(XElement element) => element.Attribute(System.Xml.Linq.XName.Get("Name", XamlTypeResolver.XamlNs))?.Value;

    private static JsonArray PathJson(XElement element)
    {
        var array = new JsonArray();
        foreach (var i in DesignDocument.PathOf(element)) array.Add(i);
        return array;
    }

    private XElement? Find(JsonNode? path)
    {
        if (Document == null || path is not JsonArray array) return null;
        return Document.FindByPath(array.Select(n => (int)n!).ToList());
    }

    // ═══════════════════════════════════════════════════════════════
    // IMAGE
    // ═══════════════════════════════════════════════════════════════

    /// <summary>Capture la fenêtre et envoie les lignes qui ont changé depuis la dernière image. Vrai si quelque chose est parti.</summary>
    public bool RenderFrame()
    {
        using var bitmap = _window.CaptureRenderedFrame();
        if (bitmap == null) return false;
        using var buffer = bitmap.Lock();
        var width = buffer.Size.Width;
        var height = buffer.Size.Height;
        var stride = width * 4;
        var current = new byte[stride * height];
        for (var y = 0; y < height; y++)
            Marshal.Copy(buffer.Address + y * buffer.RowBytes, current, y * stride, stride);

        int first, last;
        if (width != _previousWidth || height != _previousHeight)
        {
            first = 0;
            last = height - 1;
        }
        else
        {
            first = -1;
            last = -1;
            for (var y = 0; y < height; y++)
            {
                if (current.AsSpan(y * stride, stride).SequenceEqual(_previous.AsSpan(y * stride, stride))) continue;
                if (first < 0) first = y;
                last = y;
            }
        }
        _previous = current;
        _previousWidth = width;
        _previousHeight = height;
        if (first < 0) return false;
        var rows = last - first + 1;
        _sendFrame(width, height, first, rows, current.AsSpan(first * stride, rows * stride));
        return true;
    }

    // ═══════════════════════════════════════════════════════════════

    private static int Int(JsonObject m, string key, int fallback) => (int)Math.Round(Double(m, key, fallback));

    private static double Double(JsonObject m, string key, double fallback = 0)
        => m[key] is JsonValue n && double.TryParse(n.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : fallback;

    private static string? FindProjectDirectory(string file)
    {
        try
        {
            for (var dir = Path.GetDirectoryName(Path.GetFullPath(file)); dir != null; dir = Path.GetDirectoryName(dir))
                if (Directory.Exists(dir) && Directory.EnumerateFiles(dir, "*.csproj").Any()) return dir;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return null;
    }
}
