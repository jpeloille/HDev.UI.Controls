using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Windows.Input;
using System.Xml.Linq;
using Avalonia.Controls;

namespace HDev.UI.Designer.Model;

/// <summary>Une propriété du ViewModel proposée dans le sélecteur de liaison.</summary>
/// <param name="Kind">value, collection ou command.</param>
public sealed record BindableMember(string Path, string TypeName, string Kind);

/// <summary>
/// Données de conception : le ViewModel de la vue et un exemplaire rempli pour que la surface
/// montre des listes, des grilles et des textes réalistes.
///
/// Le ViewModel est lu, dans l'ordre, dans <c>&lt;Design.DataContext&gt;</c> (la manière
/// Avalonia), dans <c>d:DataContext="{d:DesignInstance vm:X}"</c>, puis dans <c>x:DataType</c>.
/// L'exemplaire est construit par le constructeur sans paramètre du ViewModel (ses propres
/// données d'exemple sont gardées) ; ce qui reste vide est rempli : textes, nombres, dates,
/// et 5 éléments générés dans chaque collection vide.
/// </summary>
public static class DesignData
{
    public const int SampleCount = 5;
    private const int MaxDepth = 3;

    private static readonly string[] People = { "Marie Dupont", "Jean Martin", "Léa Bernard", "Paul Thomas", "Anna Petit" };
    private static readonly string[] Cities = { "Nouméa", "Koné", "Lifou", "Bourail", "Maré" };
    private static readonly string[] Words = { "Alpha", "Bravo", "Charlie", "Delta", "Écho" };

    /// <summary>Le type du ViewModel de la vue (null s'il n'est pas déclaré ou pas trouvé).</summary>
    public static Type? ViewModelType(XElement root, XamlTypeResolver resolver)
    {
        // <Design.DataContext><vm:X/></Design.DataContext>
        var holder = root.Elements().FirstOrDefault(e => e.Name.LocalName == "Design.DataContext");
        if (holder?.Elements().FirstOrDefault() is { } instance && resolver.Resolve(instance.Name) is { } t1) return t1;

        // d:DataContext="{d:DesignInstance vm:X, IsDesignTimeCreatable=True}"
        var d = root.Attributes().FirstOrDefault(a => a.Name.LocalName == "DataContext" && a.Name.Namespace != XNamespace.None)?.Value;
        if (d != null)
        {
            var m = Regex.Match(d, @"DesignInstance\s+(?:Type\s*=\s*)?(?<t>[\w.:]+)");
            if (m.Success && ResolveQualified(root, m.Groups["t"].Value, resolver) is { } t2) return t2;
        }

        // x:DataType="vm:X"
        var dataType = root.Attribute(XName.Get("DataType", XamlTypeResolver.XamlNs))?.Value;
        if (dataType != null && !XamlValues.IsMarkupExtension(dataType) && ResolveQualified(root, dataType, resolver) is { } t3) return t3;
        return null;
    }

    /// <summary>« vm:ClientViewModel » → le type, d'après les préfixes déclarés.</summary>
    public static Type? ResolveQualified(XElement scope, string qualified, XamlTypeResolver resolver)
    {
        var colon = qualified.IndexOf(':');
        var ns = colon < 0 ? scope.GetDefaultNamespace() : scope.GetNamespaceOfPrefix(qualified[..colon]);
        return ns == null ? null : resolver.Resolve(ns.NamespaceName, qualified[(colon + 1)..]);
    }

    /// <summary>Un exemplaire rempli de <paramref name="type"/> ; null si on ne sait pas en faire un.</summary>
    public static object? Create(Type type, out string? error)
    {
        error = null;
        try
        {
            return Sample(type, 0, 0) ?? throw new InvalidOperationException("type non instanciable");
        }
        catch (Exception ex)
        {
            error = (ex is TargetInvocationException { InnerException: { } inner } ? inner : ex).Message;
            return null;
        }
    }

    private static object? Sample(Type type, int index, int depth)
    {
        if (Simple(type, "", index) is { } simple) return simple;
        if (type.IsAbstract || type.IsInterface)
        {
            // IEnumerable<T>, IList<T>… : une liste
            if (ElementTypeOf(type) is { } et && type.IsAssignableFrom(typeof(List<>).MakeGenericType(et)))
                return FillList((IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(et))!, et, depth);
            return null;
        }
        if (typeof(Control).IsAssignableFrom(type) || type.IsPointer || type.ContainsGenericParameters) return null;

        object instance;
        if (type.GetConstructor(Type.EmptyTypes) != null) instance = Activator.CreateInstance(type)!;
        else if (type.IsValueType) instance = Activator.CreateInstance(type)!;
        else instance = RuntimeHelpers.GetUninitializedObject(type);

        if (instance is IList list && ElementTypeOf(type) is { } elementType)
        {
            if (list.Count == 0 && depth < MaxDepth) FillList(list, elementType, depth);
            return instance;
        }
        if (depth < MaxDepth) Fill(instance, index, depth);
        return instance;
    }

    private static IList FillList(IList list, Type elementType, int depth)
    {
        for (var i = 0; i < SampleCount; i++)
        {
            object? item;
            try { item = Sample(elementType, i, depth + 1); }
            catch (Exception) { item = null; }
            if (item == null) break;
            try { list.Add(item); }
            catch (Exception) { break; }
        }
        return list;
    }

    /// <summary>Remplit ce que le constructeur a laissé vide.</summary>
    private static void Fill(object instance, int index, int depth)
    {
        foreach (var p in instance.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (p.GetIndexParameters().Length > 0 || p.GetMethod == null) continue;
            object? current;
            try { current = p.GetValue(instance); }
            catch (Exception) { continue; }
            var canWrite = p.SetMethod?.IsPublic == true;

            try
            {
                if (current is IList existing && ElementTypeOf(p.PropertyType) is { } itemType)
                {
                    if (existing.Count == 0 && !existing.IsReadOnly && !existing.IsFixedSize) FillList(existing, itemType, depth);
                    continue;
                }
                // Un objet déjà créé par le constructeur (Address = new()) : on remplit ce qu'il a de vide
                if (current != null && depth + 1 < MaxDepth && IsComposite(p.PropertyType) && current is not System.Collections.IEnumerable)
                {
                    Fill(current, index, depth + 1);
                    continue;
                }
                if (!canWrite || !IsEmpty(current, p.PropertyType)) continue;
                if (Simple(p.PropertyType, p.Name, index) is { } value) p.SetValue(instance, value);
                else if (current == null && typeof(ICommand) != p.PropertyType && Sample(p.PropertyType, index, depth + 1) is { } nested)
                    p.SetValue(instance, nested);
            }
            catch (Exception)
            {
                // Un setter qui refuse : la propriété garde sa valeur
            }
        }
    }

    private static bool IsComposite(Type type)
        => type.IsClass && type != typeof(string) && type != typeof(object) && !typeof(ICommand).IsAssignableFrom(type)
           && !typeof(Control).IsAssignableFrom(type) && type.Namespace?.StartsWith("System", StringComparison.Ordinal) != true
           && type.Namespace?.StartsWith("Avalonia", StringComparison.Ordinal) != true;

    private static bool IsEmpty(object? value, Type type)
        => value switch
        {
            null => true,
            string s => s.Length == 0,
            _ when type.IsValueType && Nullable.GetUnderlyingType(type) == null && !type.IsEnum && type != typeof(bool)
                => value.Equals(Activator.CreateInstance(type)),
            _ => false,
        };

    /// <summary>Valeur d'exemple d'un type simple, choisie d'après le nom de la propriété ; null pour un type composé.</summary>
    private static object? Simple(Type type, string name, int index)
    {
        var t = Nullable.GetUnderlyingType(type) ?? type;
        var n = name.ToLowerInvariant();
        if (t == typeof(string))
        {
            if (n.Contains("mail")) return $"contact{index + 1}@exemple.nc";
            if (n.Contains("phone") || n.Contains("tel")) return $"+687 25 {10 + index:00} {30 + index:00}";
            if (n.Contains("ville") || n.Contains("city")) return Cities[index % Cities.Length];
            if (n.Contains("nom") || n.Contains("name") || n.Contains("client") || n.Contains("auteur") || n.Contains("author"))
                return People[index % People.Length];
            if (n.Contains("title") || n.Contains("titre") || n.Contains("libelle") || n.Contains("label"))
                return $"{Words[index % Words.Length]} {index + 1}";
            return name.Length == 0 ? Words[index % Words.Length] : $"{name} {index + 1}";
        }
        if (t == typeof(int) || t == typeof(long) || t == typeof(short)) return Convert.ChangeType(index + 1 + (n.Contains("age") ? 30 : n.Contains("qt") || n.Contains("quant") ? 2 : 0), t, CultureInfo.InvariantCulture);
        if (t == typeof(double) || t == typeof(float) || t == typeof(decimal))
            return Convert.ChangeType(n.Contains("pourc") || n.Contains("percent") || n.Contains("progress") ? 20.0 * (index + 1) % 100 : 1250.5 * (index + 1), t, CultureInfo.InvariantCulture);
        if (t == typeof(bool)) return index % 2 == 0;
        if (t == typeof(DateTime)) return new DateTime(2026, 12, 1).AddDays(index * 3);
        if (t == typeof(DateTimeOffset)) return new DateTimeOffset(new DateTime(2026, 12, 1).AddDays(index * 3));
        if (t == typeof(DateOnly)) return new DateOnly(2026, 12, 1).AddDays(index * 3);
        if (t == typeof(TimeSpan)) return TimeSpan.FromMinutes(30 * (index + 1));
        if (t == typeof(Guid)) return new Guid(index + 1, 0, 0, new byte[8]);
        if (t.IsEnum) { var v = Enum.GetValues(t); return v.Length == 0 ? null : v.GetValue(index % v.Length); }
        if (t == typeof(object)) return name.Length == 0 ? Words[index % Words.Length] : null;
        return null;
    }

    private static Type? ElementTypeOf(Type collection)
    {
        if (collection == typeof(string)) return null;
        foreach (var i in collection.GetInterfaces().Prepend(collection))
            if (i.IsGenericType && (i.GetGenericTypeDefinition() == typeof(IEnumerable<>) || i.GetGenericTypeDefinition() == typeof(IList<>)))
                return i.GetGenericArguments()[0];
        return null;
    }

    // ═══════════════════════════════════════════════════════════════
    // LIAISONS
    // ═══════════════════════════════════════════════════════════════

    /// <summary>Le chemin d'une liaison simple : {Binding X}, {Binding Path=X.Y, Mode=…}, {CompiledBinding X}. Null sinon.</summary>
    public static string? BindingPath(string text)
    {
        var m = Regex.Match(text.Trim(), @"^\{\s*(?:\w+:)?(?:Binding|CompiledBinding|ReflectionBinding)(?<args>[^{}]*)\}$");
        if (!m.Success) return null;
        var args = m.Groups["args"].Value.Trim();
        if (args.Contains("ElementName") || args.Contains("RelativeSource") || args.Contains("Source=")) return null;
        if (args.Length == 0) return ".";
        foreach (var part in args.Split(','))
        {
            var p = part.Trim();
            if (p.StartsWith("Path", StringComparison.Ordinal) && p.Contains('=')) return p[(p.IndexOf('=') + 1)..].Trim();
            if (!p.Contains('=')) return p;
        }
        return ".";
    }

    /// <summary>Valeur d'un chemin (A.B.C) sur un objet, par réflexion ; null si un maillon manque.</summary>
    public static object? Evaluate(object? source, string path)
    {
        if (path is "." or "") return source;
        foreach (var segment in path.Split('.'))
        {
            if (source == null) return null;
            var p = source.GetType().GetProperty(segment, BindingFlags.Public | BindingFlags.Instance);
            if (p == null || p.GetIndexParameters().Length > 0) return null;
            try { source = p.GetValue(source); }
            catch (Exception) { return null; }
        }
        return source;
    }

    /// <summary>Les chemins proposés pour une liaison : propriétés publiques, et un niveau en dessous pour les objets.</summary>
    public static IReadOnlyList<BindableMember> Members(Type type)
    {
        var list = new List<BindableMember>();
        Collect(type, "", 0, list);
        return list;
    }

    private static void Collect(Type type, string prefix, int depth, List<BindableMember> into)
    {
        foreach (var p in type.GetProperties(BindingFlags.Public | BindingFlags.Instance).OrderBy(p => p.Name, StringComparer.Ordinal))
        {
            if (p.GetIndexParameters().Length > 0 || p.GetMethod?.IsPublic != true) continue;
            var t = p.PropertyType;
            var kind = typeof(ICommand).IsAssignableFrom(t) ? "command"
                : t != typeof(string) && typeof(IEnumerable).IsAssignableFrom(t) ? "collection"
                : "value";
            into.Add(new BindableMember(prefix + p.Name, FriendlyName(t), kind));
            if (kind == "value" && depth == 0 && !t.IsValueType && t != typeof(string) && t != typeof(object)
                && t.Namespace?.StartsWith("System", StringComparison.Ordinal) != true)
                Collect(t, prefix + p.Name + ".", depth + 1, into);
        }
    }

    private static string FriendlyName(Type t)
    {
        if (Nullable.GetUnderlyingType(t) is { } u) return FriendlyName(u) + "?";
        if (!t.IsGenericType) return t.Name;
        var name = t.Name[..t.Name.IndexOf('`')];
        return $"{name}<{string.Join(", ", t.GetGenericArguments().Select(FriendlyName))}>";
    }

    /// <summary>Les ViewModels candidats d'un assemblage : classes publiques nommées *ViewModel ou notifiant leurs changements.</summary>
    public static IReadOnlyList<Type> ViewModelCandidates(IEnumerable<System.Reflection.Assembly> assemblies)
    {
        var result = new List<Type>();
        foreach (var asm in assemblies)
        {
            Type[] types;
            try { types = asm.GetExportedTypes(); }
            catch (Exception) { continue; }
            foreach (var t in types)
            {
                if (!t.IsClass || t.IsAbstract || t.IsGenericTypeDefinition || typeof(Control).IsAssignableFrom(t)) continue;
                if (t.Name.EndsWith("ViewModel", StringComparison.Ordinal)
                    || (typeof(System.ComponentModel.INotifyPropertyChanged).IsAssignableFrom(t) && t.Name.EndsWith("Model", StringComparison.Ordinal)))
                    result.Add(t);
            }
        }
        return result.OrderBy(t => t.Name, StringComparer.Ordinal).Take(80).ToList();
    }
}
