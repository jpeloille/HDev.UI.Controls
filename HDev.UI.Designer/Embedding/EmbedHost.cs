using System.Text.Json.Nodes;
using Avalonia.Controls;
using HDev.UI.Designer.Model;

namespace HDev.UI.Designer.Embedding;

/// <summary>
/// Un seul hôte pour toute la solution ouverte dans Rider : chaque onglet .axaml est une
/// session, repérée par le champ <c>session</c> de chaque message. « open » crée la
/// session (sa propre fenêtre hors écran), « close » la ferme ; les messages émis par
/// une session portent son numéro, et ses bandes d'image aussi
/// (<see cref="EmbedProtocol.WriteFrame"/>).
/// </summary>
public sealed class EmbedHost
{
    private readonly Dictionary<int, (Window Window, EmbedSession Session)> _sessions = new();
    private readonly XamlTypeResolver _resolver;
    private readonly ControlCatalog _catalog;
    private readonly Action<JsonObject> _sendJson;
    private readonly FrameSink _sendFrame;

    /// <summary>Envoie une bande d'image d'une session.</summary>
    public delegate void FrameSink(int session, int width, int height, int firstRow, int rows, ReadOnlySpan<byte> pixels);

    public EmbedHost(XamlTypeResolver resolver, ControlCatalog catalog, Action<JsonObject> sendJson, FrameSink sendFrame)
    {
        _resolver = resolver;
        _catalog = catalog;
        _sendJson = sendJson;
        _sendFrame = sendFrame;
    }

    public int SessionCount => _sessions.Count;

    public EmbedSession? Session(int id) => _sessions.TryGetValue(id, out var s) ? s.Session : null;

    public void Handle(JsonObject message)
    {
        var id = message["session"] is JsonValue n && int.TryParse(n.ToJsonString(), out var parsed) ? parsed : 0;
        var type = (string?)message["type"];
        if (type == "close")
        {
            Close(id);
            return;
        }
        if (!_sessions.TryGetValue(id, out var entry))
        {
            if (type != "open") return;
            entry = Create(id);
        }
        entry.Session.Handle(message);

        // Le thème est commun à toutes les vues : les autres onglets suivent
        if (type == "theme")
            foreach (var (other, s) in _sessions)
                if (other != id) s.Session.Refresh();
    }

    private (Window, EmbedSession) Create(int id)
    {
        var window = new Window { Width = 800, Height = 600 };
        var session = new EmbedSession(window, _resolver, _catalog,
            json =>
            {
                json["session"] = id;
                _sendJson(json);
            },
            (w, h, first, rows, pixels) => _sendFrame(id, w, h, first, rows, pixels));
        window.Show();
        _sessions[id] = (window, session);
        return (window, session);
    }

    private void Close(int id)
    {
        if (!_sessions.Remove(id, out var entry)) return;
        entry.Session.Dispose();
        entry.Window.Close();
    }

    public void CloseAll()
    {
        foreach (var id in _sessions.Keys.ToList()) Close(id);
    }
}
