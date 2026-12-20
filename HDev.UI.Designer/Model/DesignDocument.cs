using System.Xml;
using System.Xml.Linq;

namespace HDev.UI.Designer.Model;

/// <summary>
/// Le fichier .axaml en cours de conception.
///
/// Le document EST l'arbre XML du fichier (<see cref="XDocument"/> chargé en
/// préservant les blancs) : le designer ne réécrit que ce qu'on modifie. Tout ce
/// qu'il ne comprend pas — liaisons, ressources, styles, éléments de propriété,
/// commentaires — reste intact, octet pour octet, d'un enregistrement à l'autre.
/// C'est la condition pour qu'un designer et un éditeur de texte puissent
/// travailler sur le même fichier.
///
/// Toute mutation passe par <see cref="Edit"/> : un instantané pour l'annulation,
/// puis un seul <see cref="Changed"/>.
/// </summary>
public sealed class DesignDocument
{
    public const string Indent = "    ";

    private XDocument _xml;
    private XamlSource.SourceInfo _info;
    private int _editDepth;
    private bool _changedDuringEdit;

    public DesignDocument(XDocument xml) : this(xml, XamlSource.SourceInfo.Default) { }

    private DesignDocument(XDocument xml, XamlSource.SourceInfo info)
    {
        _xml = xml;
        _info = info;
        if (_xml.Root == null) throw new ArgumentException("Le document XAML n'a pas d'élément racine.");
    }

    /// <summary>Levé après chaque modification (y compris annuler/rétablir et rechargement).</summary>
    public event EventHandler? Changed;

    public XDocument Xml => _xml;
    public XElement Root => _xml.Root!;
    public DesignHistory History { get; } = new();

    /// <summary>Faux tant que rien n'a changé depuis le dernier <see cref="MarkSaved"/>.</summary>
    public bool IsDirty { get; private set; }

    public void MarkSaved() => IsDirty = false;

    // ═══════════════════════════════════════════════════════════════
    // CHARGEMENT / ÉCRITURE
    // ═══════════════════════════════════════════════════════════════

    public static DesignDocument Parse(string text)
    {
        var (xml, info) = XamlSource.Parse(text);
        return new DesignDocument(xml, info);
    }

    /// <summary>Vue vierge : un UserControl contenant une grille.</summary>
    public static DesignDocument CreateNew()
        => Parse(
            "<UserControl xmlns=\"https://github.com/avaloniaui\"\n" +
            "             xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"\n" +
            "             xmlns:hdev=\"clr-namespace:HDev.UI.Controls;assembly=HDev.UI.Controls\"\n" +
            "             Width=\"640\" Height=\"420\">\n" +
            "    <Canvas/>\n" +
            "</UserControl>\n");

    /// <summary>Texte du fichier. Les parties non touchées gardent leur mise en forme d'origine (cf. <see cref="XamlSource"/>).</summary>
    public string Serialize() => XamlSource.Write(_xml, _info);

    /// <summary>
    /// Remplace tout le contenu (fichier rechargé, XAML modifié à la main, annuler).
    /// Lève <see cref="XmlException"/> si le texte n'est pas du XML valide — le document reste alors intact.
    /// </summary>
    public void Load(string text, bool recordUndo = true)
    {
        var (xml, info) = XamlSource.Parse(text);
        if (recordUndo) History.Push(Serialize());
        _xml = xml;
        _info = info;
        IsDirty = true;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Recharge sans entrée d'annulation ni marque « modifié » (fichier relu sur disque).</summary>
    public void Reload(string text)
    {
        (_xml, _info) = XamlSource.Parse(text);
        History.Clear();
        IsDirty = false;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    // ═══════════════════════════════════════════════════════════════
    // TRANSACTIONS ET HISTORIQUE
    // ═══════════════════════════════════════════════════════════════

    /// <summary>
    /// Exécute une modification : instantané pour l'annulation, puis un seul
    /// <see cref="Changed"/>. Réentrant : une modification imbriquée n'ajoute rien.
    /// </summary>
    public void Edit(Action mutation)
    {
        if (_editDepth == 0)
        {
            History.Push(Serialize());
            _changedDuringEdit = false;
        }
        _editDepth++;
        try
        {
            mutation();
            _changedDuringEdit = true;
        }
        finally
        {
            _editDepth--;
        }
        if (_editDepth == 0 && _changedDuringEdit)
        {
            IsDirty = true;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    public bool CanUndo => History.CanUndo;
    public bool CanRedo => History.CanRedo;

    public bool Undo()
    {
        var previous = History.Undo(Serialize());
        if (previous == null) return false;
        Replace(previous);
        return true;
    }

    public bool Redo()
    {
        var next = History.Redo(Serialize());
        if (next == null) return false;
        Replace(next);
        return true;
    }

    private void Replace(string text)
    {
        (_xml, _info) = XamlSource.Parse(text);
        IsDirty = true;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    // ═══════════════════════════════════════════════════════════════
    // ARBRE
    // ═══════════════════════════════════════════════════════════════

    /// <summary>Élément de propriété (<c>&lt;Grid.RowDefinitions&gt;</c>) plutôt qu'un contrôle.</summary>
    public static bool IsPropertyElement(XElement e) => e.Name.LocalName.Contains('.');

    /// <summary>Enfants « contrôles » d'un élément (sans les éléments de propriété).</summary>
    public static IEnumerable<XElement> ContentChildren(XElement e)
        => e.Elements().Where(c => !IsPropertyElement(c));

    /// <summary>Tous les éléments contrôles du document, dans l'ordre du fichier.</summary>
    public IEnumerable<XElement> AllElements()
    {
        var stack = new Stack<XElement>();
        stack.Push(Root);
        while (stack.Count > 0)
        {
            var e = stack.Pop();
            yield return e;
            foreach (var c in ContentChildren(e).Reverse()) stack.Push(c);
        }
    }

    /// <summary>Chemin d'index depuis la racine : identité d'un élément qui survit à annuler/rétablir.</summary>
    public static int[] PathOf(XElement element)
    {
        var path = new List<int>();
        for (var e = element; e.Parent != null; e = e.Parent)
            path.Add(ContentChildren(e.Parent).ToList().IndexOf(e));
        path.Reverse();
        return path.ToArray();
    }

    public XElement? FindByPath(IReadOnlyList<int> path)
    {
        var e = Root;
        foreach (var i in path)
        {
            var children = ContentChildren(e).ToList();
            if (i < 0 || i >= children.Count) return null;
            e = children[i];
        }
        return e;
    }

    public static bool IsAncestorOf(XElement ancestor, XElement element)
    {
        for (var e = element.Parent; e != null; e = e.Parent)
            if (e == ancestor) return true;
        return false;
    }

    // ═══════════════════════════════════════════════════════════════
    // ATTRIBUTS (propriétés XAML)
    // ═══════════════════════════════════════════════════════════════

    /// <summary>
    /// Nom XML d'un attribut écrit comme en XAML : <c>Width</c>, <c>Grid.Row</c>,
    /// <c>x:Name</c>, <c>hdev:Foo.Bar</c>.
    /// </summary>
    public XName AttributeName(XElement element, string xamlName)
    {
        var colon = xamlName.IndexOf(':');
        if (colon < 0) return XName.Get(xamlName);
        var prefix = xamlName[..colon];
        var ns = element.GetNamespaceOfPrefix(prefix)
                 ?? (prefix == "x" ? XNamespace.Get(XamlTypeResolver.XamlNs) : null)
                 ?? throw new ArgumentException($"Préfixe XML non déclaré : {prefix}");
        return ns + xamlName[(colon + 1)..];
    }

    /// <summary>Nom XAML d'un attribut (inverse de <see cref="AttributeName"/>).</summary>
    public static string XamlNameOf(XAttribute attribute)
    {
        if (attribute.Name.Namespace == XNamespace.None) return attribute.Name.LocalName;
        var prefix = attribute.Parent?.GetPrefixOfNamespace(attribute.Name.Namespace);
        return prefix == null ? attribute.Name.LocalName : prefix + ":" + attribute.Name.LocalName;
    }

    /// <summary>Attributs « propriétés » d'un élément (ni déclarations xmlns, ni directives de compilation).</summary>
    public static IEnumerable<XAttribute> PropertyAttributes(XElement element)
        => element.Attributes().Where(a => !a.IsNamespaceDeclaration && !IsDirective(a));

    private static bool IsDirective(XAttribute a)
    {
        if (a.Name.NamespaceName == XamlTypeResolver.XamlNs)
            return a.Name.LocalName is "Class" or "DataType" or "CompileBindings" or "ClassModifier";
        // d:DesignWidth, mc:Ignorable… : espaces de noms de conception
        return a.Name.NamespaceName.StartsWith("http://schemas.microsoft.com/expression/", StringComparison.Ordinal)
               || a.Name.NamespaceName.StartsWith("http://schemas.openxmlformats.org/markup-compatibility", StringComparison.Ordinal);
    }

    public string? GetAttribute(XElement element, string xamlName)
        => element.Attribute(AttributeName(element, xamlName))?.Value;

    /// <summary>Pose (ou retire, si <paramref name="value"/> est null) un attribut.</summary>
    public void SetAttribute(XElement element, string xamlName, string? value)
        => Edit(() => element.SetAttributeValue(AttributeName(element, xamlName), value));

    /// <summary>Pose plusieurs attributs en une seule entrée d'annulation.</summary>
    public void SetAttributes(XElement element, IEnumerable<KeyValuePair<string, string?>> values)
        => Edit(() =>
        {
            foreach (var (name, value) in values)
                element.SetAttributeValue(AttributeName(element, name), value);
        });

    // ═══════════════════════════════════════════════════════════════
    // ESPACES DE NOMS
    // ═══════════════════════════════════════════════════════════════

    /// <summary>
    /// Nom d'élément à écrire pour <paramref name="name"/> : réutilise le préfixe déjà
    /// déclaré sur la racine, sinon en déclare un (<c>hdev</c> pour HDev.UI.Controls).
    /// </summary>
    public XName EnsureNamespace(XName name)
    {
        var ns = name.Namespace;
        if (Root.Name.Namespace == ns || Root.GetPrefixOfNamespace(ns) != null) return name;
        var prefix = SuggestPrefix(ns.NamespaceName);
        var candidate = prefix;
        for (var i = 2; Root.GetNamespaceOfPrefix(candidate) != null; i++) candidate = prefix + i;
        Root.SetAttributeValue(XNamespace.Xmlns + candidate, ns.NamespaceName);
        return name;
    }

    private static string SuggestPrefix(string uri)
    {
        if (uri == XamlTypeResolver.XamlNs) return "x";
        if (!XamlTypeResolver.TryParseClrNamespace(uri, out var clrNs, out _)) return "ns";
        if (clrNs == "HDev.UI.Controls") return "hdev";
        var last = clrNs.Split('.').Last();
        return last.Length == 0 ? "ns" : char.ToLowerInvariant(last[0]) + last[1..];
    }

    // ═══════════════════════════════════════════════════════════════
    // STRUCTURE : insérer, retirer, déplacer
    // ═══════════════════════════════════════════════════════════════

    /// <summary>Crée un élément <paramref name="name"/> et l'insère comme <paramref name="index"/>-ième enfant contrôle.</summary>
    public XElement Insert(XElement parent, XName name, int index, IEnumerable<KeyValuePair<string, string?>>? attributes = null)
    {
        XElement element = null!;
        Edit(() =>
        {
            element = new XElement(EnsureNamespace(name));
            InsertNode(parent, element, index);
            if (attributes != null)
                foreach (var (attr, value) in attributes)
                    element.SetAttributeValue(AttributeName(element, attr), value);
        });
        return element;
    }

    /// <summary>Retire un élément et le blanc d'indentation qui le précède.</summary>
    public void Remove(XElement element)
    {
        if (element == Root) throw new InvalidOperationException("La racine ne se supprime pas.");
        Edit(() => Detach(element));
    }

    /// <summary>Déplace un élément sous <paramref name="newParent"/>, à la position <paramref name="index"/>.</summary>
    public void Move(XElement element, XElement newParent, int index, IEnumerable<KeyValuePair<string, string?>>? attributes = null)
    {
        if (element == Root) throw new InvalidOperationException("La racine ne se déplace pas.");
        if (element == newParent || IsAncestorOf(element, newParent))
            throw new InvalidOperationException("Un élément ne peut pas entrer dans sa propre descendance.");
        Edit(() =>
        {
            // L'index cible est exprimé AVANT retrait : décaler si on remonte dans le même parent
            if (element.Parent == newParent)
            {
                var current = ContentChildren(newParent).ToList().IndexOf(element);
                if (current < index) index--;
            }
            var oldIndent = IndentOf(element);
            Detach(element);
            Reindent(element, oldIndent, IndentOf(newParent) + Indent);
            InsertNode(newParent, element, index);
            if (attributes != null)
                foreach (var (attr, value) in attributes)
                    element.SetAttributeValue(AttributeName(element, attr), value);
        });
    }

    /// <summary>Copie un élément (et sa descendance) juste après lui ; les x:Name sont retirés de la copie.</summary>
    public XElement Duplicate(XElement element)
    {
        if (element == Root) throw new InvalidOperationException("La racine ne se duplique pas.");
        XElement copy = null!;
        Edit(() =>
        {
            copy = new XElement(element);
            foreach (var e in copy.DescendantsAndSelf())
                e.Attribute(XName.Get("Name", XamlTypeResolver.XamlNs))?.Remove();
            var parent = element.Parent!;
            InsertNode(parent, copy, ContentChildren(parent).ToList().IndexOf(element) + 1);
        });
        return copy;
    }

    // ═══════════════════════════════════════════════════════════════
    // COLLECTIONS : éléments de <Contrôle.Propriété>
    // ═══════════════════════════════════════════════════════════════

    /// <summary>L'élément de propriété <c>&lt;Owner.Name&gt;</c> d'une collection, s'il existe.</summary>
    public static XElement? CollectionElement(XElement owner, string collection)
        => owner.Elements().FirstOrDefault(e => e.Name.Namespace == owner.Name.Namespace
                                                && e.Name.LocalName == owner.Name.LocalName + "." + collection);

    /// <summary>Les éléments d'une collection, dans l'ordre du fichier.</summary>
    public static IReadOnlyList<XElement> CollectionItems(XElement owner, string collection)
        => CollectionElement(owner, collection)?.Elements().ToList() ?? new List<XElement>();

    /// <summary>
    /// Ajoute un élément <paramref name="name"/> à la collection (l'élément de propriété est créé
    /// au besoin, en tête des enfants). <paramref name="text"/> : contenu d'un <c>&lt;x:String&gt;</c>.
    /// </summary>
    public XElement InsertItem(XElement owner, string collection, XName name, int index,
        IEnumerable<KeyValuePair<string, string?>>? attributes = null, string? text = null)
    {
        XElement item = null!;
        Edit(() =>
        {
            var holder = CollectionElement(owner, collection);
            if (holder == null)
            {
                holder = new XElement(owner.Name.Namespace + (owner.Name.LocalName + "." + collection));
                InsertAmong(owner, holder, owner.Elements().ToList(), 0);
            }
            item = new XElement(EnsureNamespace(name));
            if (text != null) item.Value = text;
            InsertAmong(holder, item, holder.Elements().ToList(), index);
            if (attributes != null)
                foreach (var (attr, value) in attributes)
                    item.SetAttributeValue(AttributeName(item, attr), value);
        });
        return item;
    }

    /// <summary>Retire un élément de collection ; l'élément de propriété vidé disparaît aussi.</summary>
    public void RemoveItem(XElement item)
    {
        Edit(() =>
        {
            var holder = item.Parent;
            Detach(item);
            if (holder != null && holder != Root && IsPropertyElement(holder) && !holder.Elements().Any())
                Detach(holder);
        });
    }

    /// <summary>Change la place d'un élément de collection (index après déplacement).</summary>
    public void MoveItem(XElement item, int index)
    {
        var holder = item.Parent ?? throw new InvalidOperationException("Élément sans parent.");
        Edit(() =>
        {
            Detach(item);
            InsertAmong(holder, item, holder.Elements().ToList(), index);
        });
    }

    /// <summary>Remplace le texte d'un élément (<c>&lt;x:String&gt;</c>, ou texte d'un contrôle).</summary>
    public void SetText(XElement element, string text)
        => Edit(() =>
        {
            foreach (var t in element.Nodes().OfType<XText>().ToList()) t.Remove();
            if (element.Elements().Any()) element.AddFirst(new XText(text));
            else element.Value = text;
        });

    /// <summary>
    /// Déclare le ViewModel de la vue, à la manière Avalonia : <c>x:DataType="vm:X"</c> sur la
    /// racine (liaisons compilées) et <c>&lt;Design.DataContext&gt;&lt;vm:X/&gt;&lt;/Design.DataContext&gt;</c>
    /// pour les données de conception. Null retire les deux.
    /// </summary>
    public void SetViewModel(XName? viewModel)
    {
        Edit(() =>
        {
            foreach (var old in Root.Elements().Where(e => e.Name.LocalName == "Design.DataContext").ToList()) Detach(old);
            var dataType = XName.Get("DataType", XamlTypeResolver.XamlNs);
            if (viewModel == null)
            {
                Root.SetAttributeValue(dataType, null);
                return;
            }
            EnsureNamespace(viewModel);
            EnsureNamespace(XName.Get("x", XamlTypeResolver.XamlNs));
            var prefix = Root.GetPrefixOfNamespace(viewModel.Namespace);
            Root.SetAttributeValue(dataType, prefix == null ? viewModel.LocalName : prefix + ":" + viewModel.LocalName);
            var holder = new XElement(XName.Get("Design.DataContext", XamlTypeResolver.AvaloniaNs));
            InsertAmong(Root, holder, Root.Elements().ToList(), 0);
            InsertAmong(holder, new XElement(viewModel), Array.Empty<XElement>(), 0);
        });
    }

    /// <summary>Insère <paramref name="element"/> avant le <paramref name="index"/>-ième de <paramref name="siblings"/>, indenté.</summary>
    private static void InsertAmong(XElement parent, XElement element, IReadOnlyList<XElement> siblings, int index)
    {
        var parentIndent = IndentOf(parent);
        var childIndent = parentIndent + Indent;
        index = Math.Clamp(index, 0, siblings.Count);
        if (index < siblings.Count)
        {
            siblings[index].AddBeforeSelf(element);
            siblings[index].AddBeforeSelf(new XText("\n" + childIndent));
            return;
        }
        var last = parent.Elements().LastOrDefault();
        if (last == null)
        {
            var text = parent.Nodes().OfType<XText>().Where(t => !string.IsNullOrWhiteSpace(t.Value)).ToList();
            if (text.Count > 0) { parent.Add(element); return; }
            parent.RemoveNodes();
            parent.Add(new XText("\n" + childIndent), element, new XText("\n" + parentIndent));
            return;
        }
        last.AddAfterSelf(new XText("\n" + childIndent), element);
    }

    private static void Detach(XElement element)
    {
        if (element.PreviousNode is XText ws && string.IsNullOrWhiteSpace(ws.Value))
            ws.Remove();
        var parent = element.Parent;
        element.Remove();
        // Parent devenu vide : on le referme proprement (<Canvas/> plutôt que <Canvas>\n    </Canvas>)
        if (parent != null && !parent.Elements().Any() && parent.Nodes().All(n => n is XText t && string.IsNullOrWhiteSpace(t.Value)))
            parent.RemoveNodes();
    }

    private static void InsertNode(XElement parent, XElement element, int index)
    {
        var parentIndent = IndentOf(parent);
        var childIndent = parentIndent + Indent;
        var children = ContentChildren(parent).ToList();
        index = Math.Clamp(index, 0, children.Count);

        if (index < children.Count)
        {
            var reference = children[index];
            reference.AddBeforeSelf(element);
            reference.AddBeforeSelf(new XText("\n" + childIndent));
            return;
        }

        var last = parent.Elements().LastOrDefault();
        if (last == null)
        {
            // Parent vide ou auto-fermant : on ouvre le bloc
            parent.RemoveNodes();
            parent.Add(new XText("\n" + childIndent), element, new XText("\n" + parentIndent));
            return;
        }
        last.AddAfterSelf(new XText("\n" + childIndent), element);
    }

    /// <summary>Indentation de la ligne d'un élément (le blanc qui suit le dernier saut de ligne avant lui).</summary>
    internal static string IndentOf(XElement element)
    {
        if (element.PreviousNode is XText t)
        {
            var nl = t.Value.LastIndexOf('\n');
            if (nl >= 0 && string.IsNullOrWhiteSpace(t.Value[(nl + 1)..])) return t.Value[(nl + 1)..];
        }
        if (element.Parent == null) return "";
        return IndentOf(element.Parent) + Indent;
    }

    /// <summary>Réindente un sous-arbre déplacé à une autre profondeur.</summary>
    private static void Reindent(XElement element, string oldIndent, string newIndent)
    {
        if (oldIndent == newIndent) return;
        foreach (var text in element.DescendantNodes().OfType<XText>().ToList())
        {
            if (!string.IsNullOrWhiteSpace(text.Value) || !text.Value.Contains('\n')) continue;
            var nl = text.Value.LastIndexOf('\n');
            var tail = text.Value[(nl + 1)..];
            var replaced = tail.StartsWith(oldIndent, StringComparison.Ordinal)
                ? newIndent + tail[oldIndent.Length..]
                : newIndent;
            text.Value = text.Value[..(nl + 1)] + replaced;
        }
    }
}
