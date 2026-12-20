using System.Buffers.Binary;
using System.Text;
using System.Text.Json.Nodes;

namespace HDev.UI.Designer.Embedding;

/// <summary>
/// Le format des messages entre l'hôte et Rider sur la socket locale.
///
/// Chaque message : 1 octet de genre, 4 octets de longueur (gros-boutiste, comme
/// <c>DataInputStream.readInt</c> côté Java), puis le contenu.
/// <list type="bullet">
/// <item><see cref="Json"/> : un objet JSON en UTF-8, avec un champ <c>type</c>.</item>
/// <item><see cref="Frame"/> : une bande d'image de la surface : session, largeur, hauteur
/// totale, première ligne, nombre de lignes (5 entiers gros-boutistes), puis les pixels BGRA
/// prémultipliés de ces lignes. Seules les lignes qui ont changé sont envoyées.</item>
/// </list>
/// </summary>
public static class EmbedProtocol
{
    public const byte Json = 1;
    public const byte Frame = 2;

    /// <summary>En-tête d'une bande d'image : session, largeur, hauteur, première ligne, lignes.</summary>
    public const int FrameHeader = 20;

    /// <summary>Taille maximale d'un message lu (garde-fou contre un flux corrompu).</summary>
    public const int MaxMessage = 256 * 1024 * 1024;

    public static void WriteJson(Stream stream, JsonObject message)
    {
        var bytes = Encoding.UTF8.GetBytes(message.ToJsonString());
        WriteHeader(stream, Json, bytes.Length);
        stream.Write(bytes);
        stream.Flush();
    }

    public static void WriteFrame(Stream stream, int session, int width, int height, int firstRow, int rows, ReadOnlySpan<byte> pixels)
    {
        WriteHeader(stream, Frame, FrameHeader + pixels.Length);
        Span<byte> head = stackalloc byte[FrameHeader];
        BinaryPrimitives.WriteInt32BigEndian(head, session);
        BinaryPrimitives.WriteInt32BigEndian(head[4..], width);
        BinaryPrimitives.WriteInt32BigEndian(head[8..], height);
        BinaryPrimitives.WriteInt32BigEndian(head[12..], firstRow);
        BinaryPrimitives.WriteInt32BigEndian(head[16..], rows);
        stream.Write(head);
        stream.Write(pixels);
        stream.Flush();
    }

    private static void WriteHeader(Stream stream, byte kind, int length)
    {
        Span<byte> head = stackalloc byte[5];
        head[0] = kind;
        BinaryPrimitives.WriteInt32BigEndian(head[1..], length);
        stream.Write(head);
    }

    /// <summary>Lit un message ; null en fin de flux. Seuls les messages JSON sont attendus dans ce sens.</summary>
    public static JsonObject? ReadJson(Stream stream)
    {
        Span<byte> head = stackalloc byte[5];
        if (!ReadExactly(stream, head)) return null;
        var length = BinaryPrimitives.ReadInt32BigEndian(head[1..]);
        if (length < 0 || length > MaxMessage) throw new InvalidDataException($"Message de {length} octets refusé");
        var body = new byte[length];
        if (!ReadExactly(stream, body)) return null;
        if (head[0] != Json) return new JsonObject { ["type"] = "ignored" };
        return JsonNode.Parse(body) as JsonObject ?? throw new InvalidDataException("Message JSON qui n'est pas un objet");
    }

    private static bool ReadExactly(Stream stream, Span<byte> buffer)
    {
        var read = 0;
        while (read < buffer.Length)
        {
            var n = stream.Read(buffer[read..]);
            if (n == 0) return false;
            read += n;
        }
        return true;
    }
}
