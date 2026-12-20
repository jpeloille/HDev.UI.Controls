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

        Surface.SelectionChanged += (_, _) =>
        {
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

    private void SetProperty(string? name, string? value)
    {
        if (Document == null || Surface.SelectedElement is not { } element || string.IsNullOrEmpty(name)) return;
        if (value is { Length: 0 }) value = null;
        if (value != null && !XamlValues.IsMarkupExtension(value) && PropertyOf(element, name) is { } property
            && !XamlValues.TryParse(value, property.PropertyType, out _, out var error))
        {
            SendPropertyError(name, error ?? "Valeur invalide");
            return;
        }
        try
        {
            if (Document.GetAttribute(element, name) == value) return;
            Document.SetAttribute(element, name, value);
        }
        catch (ArgumentException ex)
        {
            SendPropertyError(name, ex.Message);
        }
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
            items.Add(new JsonObject
            {
                ["id"] = ItemId(item),
                ["category"] = item.Category,
                ["name"] = item.DisplayName,
                ["typeName"] = item.Type.Name,
                ["glyph"] = Toolbox.ToolboxGlyphs.PathFor(item),
            });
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

        state["outline"] = OutlineNode(doc.Root);
        var diagnostics = new JsonArray();
        foreach (var d in Surface.View?.Diagnostics ?? new List<DesignDiagnostic>()) diagnostics.Add(d.Message);
        state["diagnostics"] = diagnostics;

        var selected = Surface.SelectedElement;
        if (selected == null) return state;
        state["selection"] = PathJson(selected);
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

    private JsonArray Properties(DesignDocument doc, XElement element)
    {
        var rows = new JsonArray();
        var type = Surface.View?.TypeOf(element);
        var parentType = element.Parent != null ? Surface.View?.TypeOf(element.Parent) : null;
        var live = Surface.View?.ControlOf(element);
        var listed = new HashSet<string>();

        void Add(string name, string category, Type valueType, DesignProperty? property)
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
                ["kind"] = underlying == typeof(bool) ? "bool"
                    : underlying.IsEnum ? "enum"
                    : underlying == typeof(Color) || typeof(IBrush).IsAssignableFrom(underlying) ? "color"
                    : "text",
                ["value"] = value,
                ["effective"] = effective != null ? XamlValues.Format(effective) : null,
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

        Add("x:Name", "", typeof(string), null);
        if (type != null)
            foreach (var p in PropertyCatalog.For(type, parentType))
                Add(p.XamlName, p.Category, p.PropertyType, p);
        foreach (var attribute in DesignDocument.PropertyAttributes(element).ToList())
        {
            var name = DesignDocument.XamlNameOf(attribute);
            if (!listed.Contains(name)) Add(name, "Autres attributs", typeof(string), null);
        }
        return rows;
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
