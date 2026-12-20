using System.Collections;
using System.Reflection;
using System.Xml.Linq;
using Avalonia.Controls;

namespace HDev.UI.Designer.Model;

/// <summary>
/// Une collection modifiable d'un contrôle : les onglets d'un <c>HDevTabControl</c>, les
/// items d'un <c>HDevComboBox</c>, les colonnes d'une grille… En XAML, ses éléments sont
/// écrits dans un élément de propriété : <c>&lt;hdev:HDevTabControl.Items&gt;</c>.
/// </summary>
/// <param name="Name">Nom de la propriété (Items, Columns).</param>
/// <param name="ItemTypes">Types qu'on peut y ajouter ; vide pour une collection de textes.</param>
/// <param name="TextItems">Collection d'objets ou de chaînes : chaque élément est un <c>&lt;x:String&gt;</c>.</param>
public sealed record DesignCollection(string Name, PropertyInfo Property, Type ItemType, IReadOnlyList<Type> ItemTypes, bool TextItems)
{
    /// <summary>Le nom local de l'élément de propriété sous <paramref name="owner"/> : « HDevTabControl.Items ».</summary>
    public string ElementName(XElement owner) => owner.Name.LocalName + "." + Name;
}

/// <summary>Les collections modifiables d'un type de contrôle, trouvées par réflexion.</summary>
public static class CollectionCatalog
{
    /// <summary>Le <c>&lt;x:String&gt;</c> des collections de textes.</summary>
    public static readonly XName StringElement = XName.Get("String", XamlTypeResolver.XamlNs);

    private static readonly Dictionary<Type, IReadOnlyList<DesignCollection>> Cache = new();

    public static IReadOnlyList<DesignCollection> For(Type? type)
    {
        if (type == null) return Array.Empty<DesignCollection>();
        if (Cache.TryGetValue(type, out var cached)) return cached;
        var list = new List<DesignCollection>();
        foreach (var p in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (p.GetIndexParameters().Length > 0 || p.GetMethod?.IsPublic != true) continue;
            // Les collections d'Avalonia (Children, Classes, Styles, KeyBindings…) ne sont pas de ce ressort
            if (p.DeclaringType?.Assembly.GetName().Name?.StartsWith("Avalonia", StringComparison.Ordinal) == true) continue;
            if (!typeof(IList).IsAssignableFrom(p.PropertyType) || p.PropertyType == typeof(string)) continue;
            var itemType = ItemTypeOf(p.PropertyType);
            if (itemType == null || typeof(Control).IsAssignableFrom(itemType)) continue;
            var text = itemType == typeof(object) || itemType == typeof(string);
            var types = text ? Array.Empty<Type>() : ConcreteTypes(itemType);
            if (!text && types.Count == 0) continue;
            list.Add(new DesignCollection(p.Name, p, itemType, types, text));
        }
        Cache[type] = list;
        return list;
    }

    public static DesignCollection? Find(Type? type, string name) => For(type).FirstOrDefault(c => c.Name == name);

    /// <summary>Libellé d'un élément de collection dans les listes : son en-tête, son texte, son champ…</summary>
    public static string Label(XElement item)
    {
        if (item.Name == StringElement) return item.Value;
        foreach (var name in new[] { "Header", "Text", "Title", "DisplayText", "Content", "FieldName", "Label", "Name" })
            if (item.Attribute(name)?.Value is { Length: > 0 } v) return v;
        return item.Attribute(XName.Get("Name", XamlTypeResolver.XamlNs))?.Value ?? "";
    }

    private static Type? ItemTypeOf(Type collection)
    {
        foreach (var i in collection.GetInterfaces().Prepend(collection))
            if (i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IList<>))
                return i.GetGenericArguments()[0];
        return null;
    }

    /// <summary>Le type lui-même s'il s'instancie, et ses dérivés publics du même assemblage.</summary>
    private static IReadOnlyList<Type> ConcreteTypes(Type itemType)
    {
        static bool Creatable(Type t) => t.IsPublic && !t.IsAbstract && !t.IsGenericTypeDefinition && t.GetConstructor(Type.EmptyTypes) != null;
        var result = new List<Type>();
        if (Creatable(itemType)) result.Add(itemType);
        Type[] all;
        try { all = itemType.Assembly.GetExportedTypes(); }
        catch (Exception) { all = Array.Empty<Type>(); }
        result.AddRange(all.Where(t => t != itemType && itemType.IsAssignableFrom(t) && Creatable(t)).OrderBy(t => t.Name));
        return result;
    }
}
