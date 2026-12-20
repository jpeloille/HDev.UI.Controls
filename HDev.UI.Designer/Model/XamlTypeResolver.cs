using System.Reflection;
using System.Xml.Linq;
using Avalonia.Controls;
using Avalonia.Metadata;

namespace HDev.UI.Designer.Model;

/// <summary>
/// Résout un nom d'élément XAML (espace de noms XML + nom local) en type CLR, et
/// l'inverse : quel nom XAML écrire pour un type posé depuis la boîte à outils.
///
/// Trois formes d'espace de noms sont comprises, celles qu'Avalonia accepte :
/// <list type="bullet">
/// <item><c>https://github.com/avaloniaui</c> (et tout URI déclaré par <see cref="XmlnsDefinitionAttribute"/>) ;</item>
/// <item><c>clr-namespace:Ns;assembly=Asm</c> ;</item>
/// <item><c>using:Ns</c> (assemblage cherché parmi ceux chargés).</item>
/// </list>
/// Les assemblages des contrôles de l'application (ses propres UserControls) peuvent
/// être ajoutés par <see cref="AddProbeDirectory"/> : ils sont chargés à la demande.
/// </summary>
public sealed class XamlTypeResolver
{
    public const string AvaloniaNs = "https://github.com/avaloniaui";
    public const string XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";

    private readonly List<Assembly> _assemblies = new();
    private readonly List<string> _probeDirectories = new();
    private readonly Dictionary<string, List<string>> _uriToClr = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Type?> _cache = new(StringComparer.Ordinal);

    public XamlTypeResolver()
    {
        // Avalonia.Controls (Grid, StackPanel, TextBlock…) et Avalonia.Base (Visual…)
        AddAssembly(typeof(Control).Assembly);
        AddAssembly(typeof(Avalonia.AvaloniaObject).Assembly);
        AddAssembly(typeof(HDev.UI.Controls.HDevButton).Assembly);
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            if (asm.GetName().Name?.StartsWith("Avalonia", StringComparison.Ordinal) == true)
                AddAssembly(asm);
    }

    public IReadOnlyList<Assembly> Assemblies => _assemblies;

    public void AddAssembly(Assembly assembly)
    {
        if (_assemblies.Contains(assembly)) return;
        _assemblies.Add(assembly);
        foreach (var def in assembly.GetCustomAttributes<XmlnsDefinitionAttribute>())
        {
            if (!_uriToClr.TryGetValue(def.XmlNamespace, out var list))
                _uriToClr[def.XmlNamespace] = list = new List<string>();
            if (!list.Contains(def.ClrNamespace)) list.Add(def.ClrNamespace);
        }
        _cache.Clear();
    }

    /// <summary>Répertoire où chercher les assemblages nommés par <c>clr-namespace:…;assembly=X</c>.</summary>
    public void AddProbeDirectory(string directory)
    {
        if (Directory.Exists(directory) && !_probeDirectories.Contains(directory))
            _probeDirectories.Add(directory);
        _cache.Clear();
    }

    /// <summary>Type d'un élément XAML, ou null s'il est inconnu.</summary>
    public Type? Resolve(XName name) => Resolve(name.NamespaceName, name.LocalName);

    public Type? Resolve(string xmlNamespace, string localName)
    {
        var key = xmlNamespace + "|" + localName;
        if (_cache.TryGetValue(key, out var cached)) return cached;
        var type = ResolveCore(xmlNamespace, localName);
        _cache[key] = type;
        return type;
    }

    private Type? ResolveCore(string xmlNamespace, string localName)
    {
        if (TryParseClrNamespace(xmlNamespace, out var clrNs, out var asmName))
        {
            if (asmName != null)
            {
                var asm = FindAssembly(asmName);
                return asm?.GetType(clrNs + "." + localName, throwOnError: false);
            }
            foreach (var asm in _assemblies)
                if (asm.GetType(clrNs + "." + localName, throwOnError: false) is { } t)
                    return t;
            return null;
        }

        if (_uriToClr.TryGetValue(xmlNamespace, out var namespaces))
            foreach (var ns in namespaces)
                foreach (var asm in _assemblies)
                    if (asm.GetType(ns + "." + localName, throwOnError: false) is { } t)
                        return t;
        return null;
    }

    /// <summary>
    /// Nom XAML (espace de noms + nom local) à écrire pour <paramref name="type"/> :
    /// l'URI Avalonia si le type y est publié, sinon <c>clr-namespace:…;assembly=…</c>.
    /// </summary>
    public XName XamlNameFor(Type type)
    {
        foreach (var (uri, namespaces) in _uriToClr)
            if (uri == AvaloniaNs && namespaces.Contains(type.Namespace ?? ""))
                return XName.Get(type.Name, AvaloniaNs);
        return XName.Get(type.Name, ClrNamespaceUri(type));
    }

    public static string ClrNamespaceUri(Type type)
        => $"clr-namespace:{type.Namespace};assembly={type.Assembly.GetName().Name}";

    internal static bool TryParseClrNamespace(string uri, out string clrNamespace, out string? assembly)
    {
        clrNamespace = "";
        assembly = null;
        if (uri.StartsWith("using:", StringComparison.Ordinal))
        {
            clrNamespace = uri["using:".Length..].Trim();
            return true;
        }
        if (!uri.StartsWith("clr-namespace:", StringComparison.Ordinal)) return false;
        foreach (var part in uri["clr-namespace:".Length..].Split(';'))
        {
            var p = part.Trim();
            if (p.StartsWith("assembly=", StringComparison.Ordinal)) assembly = p["assembly=".Length..].Trim();
            else if (clrNamespace.Length == 0) clrNamespace = p;
        }
        return true;
    }

    /// <summary>Un assemblage par son nom : déjà chargé, ou cherché dans les répertoires sondés.</summary>
    public Assembly? LoadAssembly(string name) => FindAssembly(name);

    private Assembly? FindAssembly(string name)
    {
        foreach (var asm in _assemblies)
            if (asm.GetName().Name == name) return asm;
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            if (asm.GetName().Name == name) { AddAssembly(asm); return asm; }

        // Assemblage de l'application : le plus récent des répertoires sondés (bin/Debug, bin/Release…)
        var candidate = _probeDirectories
            .SelectMany(d => SafeEnumerate(d, name + ".dll"))
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();
        if (candidate == null) return null;
        try
        {
            var asm = Assembly.LoadFrom(candidate);
            AddAssembly(asm);
            return asm;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static IEnumerable<string> SafeEnumerate(string directory, string fileName)
    {
        try
        {
            return Directory.EnumerateFiles(directory, fileName, SearchOption.AllDirectories)
                .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                .ToList();
        }
        catch (Exception)
        {
            return Array.Empty<string>();
        }
    }
}
