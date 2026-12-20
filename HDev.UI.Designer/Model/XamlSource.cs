using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace HDev.UI.Designer.Model;

/// <summary>
/// Lecture et écriture du XAML qui préservent la mise en forme d'origine.
///
/// <see cref="XDocument"/> garde les blancs ENTRE les éléments mais pas ceux de
/// l'intérieur d'une balise : alignement des attributs sur plusieurs lignes,
/// <c>/&gt;</c> contre <c> /&gt;</c>, guillemets simples… Réécrire tel quel un fichier
/// soigné le reformaterait entièrement, et chaque passage dans le designer
/// polluerait l'historique git.
///
/// Au chargement, on retient donc le texte brut de chaque balise ouvrante
/// (attribut par attribut, avec le blanc qui le précède). À l'écriture, une balise
/// dont rien n'a changé est recopiée à l'identique ; un attribut modifié garde sa
/// place et son blanc ; seul ce qui est nouveau est généré. Résultat : un fichier
/// ouvert puis enregistré sans modification est identique octet pour octet, et
/// une modification ne produit qu'un diff minimal.
/// </summary>
public static class XamlSource
{
    /// <summary>Ce qui entoure l'élément racine, et le style de fin de ligne du fichier.</summary>
    public sealed record SourceInfo(string Prologue, string Epilogue, bool CrLf)
    {
        public static readonly SourceInfo Default = new("", "\n", false);
    }

    /// <summary>Texte brut d'une balise ouvrante lue sur disque (annotation d'un <see cref="XElement"/>).</summary>
    private sealed class SourceTag
    {
        public required List<(XName Name, string Value, string Leading, string Raw)> Attributes { get; init; }
        public required string Tail { get; init; }
        public required bool SelfClosing { get; init; }
        public required bool HadContent { get; init; }
    }

    public static (XDocument Xml, SourceInfo Info) Parse(string text)
    {
        var crlf = text.Contains("\r\n", StringComparison.Ordinal);
        var source = crlf ? text.Replace("\r\n", "\n", StringComparison.Ordinal) : text;
        var xml = XDocument.Parse(source, LoadOptions.PreserveWhitespace | LoadOptions.SetLineInfo);
        if (xml.Root == null) throw new XmlException("Élément racine manquant.");

        var lineStarts = new List<int> { 0 };
        for (var i = 0; i < source.Length; i++)
            if (source[i] == '\n') lineStarts.Add(i + 1);

        var rootStart = 0;
        foreach (var element in xml.Root.DescendantsAndSelf())
        {
            var start = TagStart(element, lineStarts);
            if (element == xml.Root) rootStart = start ?? 0;
            if (start is { } s && ReadTag(source, s, element) is { } tag) element.AddAnnotation(tag);
        }

        var lastGt = source.LastIndexOf('>');
        var info = new SourceInfo(source[..rootStart], lastGt >= 0 ? source[(lastGt + 1)..] : "", crlf);
        return (xml, info);
    }

    public static string Write(XDocument xml, SourceInfo info)
    {
        var sb = new StringBuilder(info.Prologue);
        WriteElement(sb, xml.Root!);
        sb.Append(info.Epilogue);
        var text = sb.ToString();
        return info.CrLf ? text.Replace("\n", "\r\n", StringComparison.Ordinal) : text;
    }

    // ═══════════════════════════════════════════════════════════════
    // LECTURE DES BALISES BRUTES
    // ═══════════════════════════════════════════════════════════════

    private static int? TagStart(XElement element, List<int> lineStarts)
    {
        var info = (IXmlLineInfo)element;
        if (!info.HasLineInfo() || info.LineNumber - 1 >= lineStarts.Count) return null;
        // La position pointe sur le premier caractère du nom : le « < » est juste avant
        return lineStarts[info.LineNumber - 1] + info.LinePosition - 2;
    }

    private static SourceTag? ReadTag(string source, int start, XElement element)
    {
        if (start < 0 || start >= source.Length || source[start] != '<') return null;
        var i = start + 1;
        while (i < source.Length && !char.IsWhiteSpace(source[i]) && source[i] != '>' && source[i] != '/') i++;

        var attributes = new List<(string Leading, string Raw)>();
        while (i < source.Length)
        {
            var wsStart = i;
            while (i < source.Length && char.IsWhiteSpace(source[i])) i++;
            if (i >= source.Length) return null;
            if (source[i] == '>' || source[i] == '/')
            {
                var end = source.IndexOf('>', i);
                if (end < 0) return null;
                var tail = source[wsStart..(end + 1)];
                var current = element.Attributes().ToList();
                if (current.Count != attributes.Count) return null;
                return new SourceTag
                {
                    Attributes = current.Select((a, k) => (a.Name, a.Value, attributes[k].Leading, attributes[k].Raw)).ToList(),
                    Tail = tail,
                    SelfClosing = tail.TrimEnd().EndsWith("/>", StringComparison.Ordinal),
                    HadContent = element.Nodes().Any(),
                };
            }
            var nameStart = i;
            while (i < source.Length && source[i] != '=' && !char.IsWhiteSpace(source[i])) i++;
            while (i < source.Length && source[i] != '"' && source[i] != '\'') i++;
            if (i >= source.Length) return null;
            var quote = source[i];
            var close = source.IndexOf(quote, i + 1);
            if (close < 0) return null;
            i = close + 1;
            attributes.Add((source[wsStart..nameStart], source[nameStart..i]));
        }
        return null;
    }

    // ═══════════════════════════════════════════════════════════════
    // ÉCRITURE
    // ═══════════════════════════════════════════════════════════════

    private static void WriteElement(StringBuilder sb, XElement element)
    {
        var tag = element.Annotation<SourceTag>();
        var hasContent = element.Nodes().Any();
        var name = QualifiedName(element, element.Name, isAttribute: false);

        sb.Append('<').Append(name);
        var used = new bool[tag?.Attributes.Count ?? 0];
        foreach (var attribute in element.Attributes())
        {
            var index = -1;
            if (tag != null)
                for (var k = 0; k < tag.Attributes.Count; k++)
                    if (!used[k] && tag.Attributes[k].Name == attribute.Name) { index = k; break; }

            if (index >= 0)
            {
                used[index] = true;
                var original = tag!.Attributes[index];
                sb.Append(original.Leading);
                if (original.Value == attribute.Value) sb.Append(original.Raw);
                else AppendAttribute(sb, element, attribute);
            }
            else
            {
                sb.Append(' ');
                AppendAttribute(sb, element, attribute);
            }
        }

        // Une balise qui avait du contenu et n'en a plus se referme : <StackPanel />
        var selfClose = !hasContent && (tag == null || tag.SelfClosing || tag.HadContent);
        if (tag != null && selfClose == tag.SelfClosing) sb.Append(tag.Tail);
        else if (selfClose) sb.Append(" />");
        else sb.Append(tag != null ? tag.Tail[..tag.Tail.LastIndexOf('/')].TrimEnd() + ">" : ">");
        if (selfClose) return;

        foreach (var node in element.Nodes())
        {
            switch (node)
            {
                case XElement child: WriteElement(sb, child); break;
                case XCData cdata: sb.Append("<![CDATA[").Append(cdata.Value).Append("]]>"); break;
                case XText text: sb.Append(EscapeText(text.Value)); break;
                case XComment comment: sb.Append("<!--").Append(comment.Value).Append("-->"); break;
                case XProcessingInstruction pi: sb.Append("<?").Append(pi.Target).Append(' ').Append(pi.Data).Append("?>"); break;
            }
        }
        sb.Append("</").Append(name).Append('>');
    }

    private static void AppendAttribute(StringBuilder sb, XElement element, XAttribute attribute)
    {
        string name;
        if (attribute.IsNamespaceDeclaration)
            name = attribute.Name.Namespace == XNamespace.None ? "xmlns" : "xmlns:" + attribute.Name.LocalName;
        else
            name = QualifiedName(element, attribute.Name, isAttribute: true);
        sb.Append(name).Append("=\"").Append(EscapeAttribute(attribute.Value)).Append('"');
    }

    private static string QualifiedName(XElement scope, XName name, bool isAttribute)
    {
        if (name.Namespace == XNamespace.None) return name.LocalName;
        if (!isAttribute && scope.GetDefaultNamespace() == name.Namespace) return name.LocalName;
        if (name.Namespace == XNamespace.Xml) return "xml:" + name.LocalName;
        var prefix = scope.GetPrefixOfNamespace(name.Namespace);
        return prefix == null ? name.LocalName : prefix + ":" + name.LocalName;
    }

    private static string EscapeText(string text)
        => text.Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal);

    private static string EscapeAttribute(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
            sb.Append(c switch
            {
                '&' => "&amp;",
                '<' => "&lt;",
                '"' => "&quot;",
                '\n' => "&#10;",
                '\r' => "&#13;",
                '\t' => "&#9;",
                _ => c.ToString(),
            });
        return sb.ToString();
    }
}
