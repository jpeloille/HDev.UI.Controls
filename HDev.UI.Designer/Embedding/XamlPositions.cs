using System.Xml;
using System.Xml.Linq;
using HDev.UI.Designer.Model;

namespace HDev.UI.Designer.Embedding;

/// <summary>
/// Correspondance entre un élément du document et sa place dans le texte (ligne, colonne
/// du « &lt; » ouvrant, à partir de 1), dans les deux sens. Le texte est celui que
/// <see cref="DesignDocument.Serialize"/> produit, qui est aussi celui de l'éditeur Rider.
/// </summary>
public static class XamlPositions
{
    public readonly record struct Position(int Line, int Column);

    /// <summary>Position de la balise ouvrante de <paramref name="element"/>, ou null si le texte ne se relit pas.</summary>
    public static Position? Locate(DesignDocument document, XElement element)
    {
        var copy = Reparse(document);
        if (copy?.Root is not { } root) return null;
        var target = Follow(root, IndexPath(element));
        if (target is not IXmlLineInfo info || !info.HasLineInfo()) return null;
        // La position donnée par le lecteur XML est celle du nom : le « < » est juste avant
        return new Position(info.LineNumber, Math.Max(1, info.LinePosition - 1));
    }

    /// <summary>
    /// Le contrôle dont la balise contient le point (ligne, colonne) : le dernier élément qui
    /// commence avant ce point, remonté jusqu'à un contrôle (pas un élément de propriété
    /// comme <c>&lt;Grid.RowDefinitions&gt;</c> ni son contenu).
    /// </summary>
    public static XElement? ElementAt(DesignDocument document, int line, int column)
    {
        var copy = Reparse(document);
        if (copy?.Root is not { } root) return null;
        XElement? found = null;
        foreach (var e in root.DescendantsAndSelf())
        {
            var info = (IXmlLineInfo)e;
            var startLine = info.LineNumber;
            var startColumn = info.LinePosition - 1;
            if (startLine > line || (startLine == line && startColumn > column)) break;
            found = e;
        }
        if (found == null) return document.Root;
        var original = Follow(document.Root, IndexPath(found));
        while (original != null && original.Parent != null && !IsControl(original)) original = original.Parent;
        return original;
    }

    /// <summary>Un contrôle : ni élément de propriété, ni à l'intérieur d'un élément de propriété.</summary>
    private static bool IsControl(XElement element)
    {
        for (var e = element; e != null; e = e.Parent)
            if (DesignDocument.IsPropertyElement(e)) return false;
        return true;
    }

    private static XDocument? Reparse(DesignDocument document)
    {
        try
        {
            return XDocument.Parse(document.Serialize(), LoadOptions.PreserveWhitespace | LoadOptions.SetLineInfo);
        }
        catch (XmlException)
        {
            return null;
        }
    }

    /// <summary>Rang de chaque ancêtre parmi tous les éléments de son parent (éléments de propriété compris).</summary>
    private static List<int> IndexPath(XElement element)
    {
        var path = new List<int>();
        for (var e = element; e.Parent != null; e = e.Parent)
            path.Add(e.ElementsBeforeSelf().Count());
        path.Reverse();
        return path;
    }

    private static XElement? Follow(XElement root, List<int> path)
    {
        var e = root;
        foreach (var i in path)
        {
            e = e.Elements().ElementAtOrDefault(i);
            if (e == null) return null;
        }
        return e;
    }
}
