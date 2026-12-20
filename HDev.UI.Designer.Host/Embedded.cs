using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using HDev.UI.Designer.Embedding;
using HDev.UI.Designer.Model;

namespace HDev.UI.Designer.Host;

/// <summary>
/// Mode intégré à Rider : l'hôte se connecte à la socket ouverte par le plugin
/// (127.0.0.1 seulement), dessine la surface hors écran et dialogue selon
/// <see cref="EmbedProtocol"/>. Il s'arrête quand Rider ferme la socket.
/// </summary>
internal static class Embedded
{
    public static int Run(int port)
    {
        AppBuilder.Configure<DesignerApp>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .WithInterFont()
            .SetupWithoutStarting();

        using var client = new TcpClient();
        client.NoDelay = true;
        client.Connect(IPAddress.Loopback, port);
        var stream = client.GetStream();
        var writeLock = new object();
        var stop = new CancellationTokenSource();

        var window = new Window { Width = 800, Height = 600 };
        var session = new EmbedSession(window, new XamlTypeResolver(), ControlCatalog.CreateDefault(),
            json => Write(() => EmbedProtocol.WriteJson(stream, json)),
            (w, h, first, rows, pixels) =>
            {
                var copy = pixels.ToArray();
                Write(() => EmbedProtocol.WriteFrame(stream, w, h, first, rows, copy));
            });
        window.Show();

        var reader = new Thread(() =>
        {
            try
            {
                while (EmbedProtocol.ReadJson(stream) is { } message)
                    Dispatcher.UIThread.Post(() => Safe(() => session.Handle(message)));
            }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
            finally
            {
                Dispatcher.UIThread.Post(stop.Cancel);
            }
        }) { IsBackground = true, Name = "hdev-designer embed" };
        reader.Start();

        Dispatcher.UIThread.MainLoop(stop.Token);
        return 0;

        void Write(Action action)
        {
            try
            {
                lock (writeLock) action();
            }
            catch (IOException) { stop.Cancel(); }
            catch (ObjectDisposedException) { stop.Cancel(); }
        }

        // Une commande qui lève ne doit pas tuer le designer : l'erreur part sur stderr (journal de Rider)
        static void Safe(Action action)
        {
            try { action(); }
            catch (Exception ex) { Console.Error.WriteLine("hdev-designer : " + ex); }
        }
    }
}
