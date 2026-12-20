using System.Xml.Linq;

namespace HDev.UI.Designer.Model;

/// <summary>
/// Les contrôles de l'application elle-même (ses UserControls, ses contrôles maison) dans la
/// boîte à outils : l'assemblage du projet est cherché dans son <c>bin/</c> (la dernière
/// compilation), puis ses contrôles publics sont ajoutés dans une rubrique « Projet · Nom ».
/// Il faut donc avoir compilé le projet au moins une fois.
/// </summary>
public static class ProjectControls
{
    public const string CategoryPrefix = "Projet · ";

    /// <summary>Le .csproj le plus proche au-dessus de <paramref name="viewPath"/>.</summary>
    public static string? FindProjectFile(string viewPath)
    {
        try
        {
            for (var dir = Path.GetDirectoryName(Path.GetFullPath(viewPath)); dir != null; dir = Path.GetDirectoryName(dir))
            {
                if (!Directory.Exists(dir)) continue;
                var project = Directory.EnumerateFiles(dir, "*.csproj").OrderBy(p => p, StringComparer.Ordinal).FirstOrDefault();
                if (project != null) return project;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return null;
    }

    /// <summary>Nom de l'assemblage produit : &lt;AssemblyName&gt; s'il est fixé, sinon le nom du projet.</summary>
    public static string AssemblyNameOf(string projectFile)
    {
        try
        {
            var name = XDocument.Load(projectFile).Descendants()
                .FirstOrDefault(e => e.Name.LocalName == "AssemblyName")?.Value.Trim();
            if (!string.IsNullOrEmpty(name) && !name.Contains("$(")) return name;
        }
        catch (Exception) { }
        return Path.GetFileNameWithoutExtension(projectFile);
    }

    /// <summary>
    /// Ajoute au catalogue les contrôles du projet de <paramref name="viewPath"/>. Renvoie la
    /// rubrique créée, ou null si le projet n'est pas compilé ou n'a pas de contrôle public.
    /// </summary>
    public static string? AddTo(ControlCatalog catalog, XamlTypeResolver resolver, string viewPath)
    {
        var project = FindProjectFile(viewPath);
        if (project == null) return null;
        resolver.AddProbeDirectory(Path.Combine(Path.GetDirectoryName(project)!, "bin"));
        var name = AssemblyNameOf(project);
        var assembly = resolver.LoadAssembly(name);
        if (assembly == null) return null;
        var category = CategoryPrefix + name;
        catalog.AddAssembly(assembly, category);
        return catalog.Items.Any(i => i.Category == category) ? category : null;
    }

    /// <summary>Le x:Class d'une vue : elle ne doit pas se proposer à elle-même.</summary>
    public static string? ClassOf(XElement root) => root.Attribute(XName.Get("Class", XamlTypeResolver.XamlNs))?.Value;
}
