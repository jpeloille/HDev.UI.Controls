package fr.hdev.designer

import java.io.File

/**
 * Construit la ligne de commande de l'hôte du designer. Pur et testable : l'accès
 * au système de fichiers et au PATH est injecté.
 */
object HostCommand {
    const val DEFAULT_COMMAND = "hdev-designer"
    const val PROTOCOL = "hdev-designer:"

    /**
     * @param command réglage de l'utilisateur (vide = [DEFAULT_COMMAND])
     * @param findInPath résout un nom d'exécutable dans le PATH, null s'il est absent
     * @param exists teste l'existence d'un fichier
     * @param home dossier personnel (outils .NET globaux dans ~/.dotnet/tools)
     * @return la commande, ou null si l'exécutable est introuvable
     */
    fun build(
        command: String?,
        extraArguments: List<String>,
        file: String,
        dark: Boolean,
        findInPath: (String) -> String?,
        exists: (String) -> Boolean,
        home: String,
        isWindows: Boolean,
    ): List<String>? {
        val head = resolve(command, findInPath, exists, home, isWindows) ?: return null
        return head + file + (if (dark) listOf("--dark") else emptyList()) + extraArguments
    }

    /** Commande du mode intégré : l'hôte se connecte à la socket locale [port] ouverte par le plugin. */
    fun buildEmbed(
        command: String?,
        port: Int,
        findInPath: (String) -> String?,
        exists: (String) -> Boolean,
        home: String,
        isWindows: Boolean,
    ): List<String>? {
        val head = resolve(command, findInPath, exists, home, isWindows) ?: return null
        return head + listOf("--embed", port.toString())
    }

    /** L'exécutable (ou « dotnet hdev-designer.dll ») désigné par le réglage, null s'il est introuvable. */
    fun resolve(
        command: String?,
        findInPath: (String) -> String?,
        exists: (String) -> Boolean,
        home: String,
        isWindows: Boolean,
    ): List<String>? {
        val cmd = command?.trim().orEmpty().ifEmpty { DEFAULT_COMMAND }
        return when {
            cmd.endsWith(".dll", ignoreCase = true) ->
                if (exists(cmd)) listOf(findInPath("dotnet") ?: "dotnet", cmd) else return null
            cmd.contains('/') || cmd.contains('\\') ->
                if (exists(cmd)) listOf(cmd) else return null
            else -> {
                val inPath = findInPath(cmd)
                val dotnetTool = listOf(home, ".dotnet", "tools", if (isWindows) "$cmd.exe" else cmd)
                    .joinToString(File.separator)
                listOf(inPath ?: dotnetTool.takeIf(exists) ?: return null)
            }
        }
    }

    /** Cherche un exécutable dans les dossiers du PATH (sous Windows, essaie aussi .exe et .cmd). */
    fun findInPath(name: String, pathVariable: String?, isWindows: Boolean, exists: (String) -> Boolean): String? {
        val separator = if (isWindows) ';' else ':'
        val candidates = if (isWindows) listOf(name, "$name.exe", "$name.cmd") else listOf(name)
        return pathVariable.orEmpty().split(separator).filter { it.isNotBlank() }.firstNotNullOfOrNull { dir ->
            candidates.map { File(dir, it).path }.firstOrNull(exists)
        }
    }

    /** Message de l'hôte (« hdev-designer:saved /chemin ») : (verbe, argument), ou null pour une ligne ordinaire. */
    fun parseMessage(line: String): Pair<String, String>? {
        val text = line.trim()
        if (!text.startsWith(PROTOCOL)) return null
        val body = text.removePrefix(PROTOCOL)
        val space = body.indexOf(' ')
        return if (space < 0) body to "" else body.substring(0, space) to body.substring(space + 1)
    }

    /**
     * Le fichier décrit-il une vue ? App.axaml (Application), un fichier de styles ou de
     * ressources n'ont rien à dessiner : pas de bandeau dessus.
     */
    fun isViewContent(head: String): Boolean {
        val root = Regex("""<\s*([\w.:]+)""").findAll(head)
            .map { it.groupValues[1] }
            .firstOrNull { !it.startsWith("?") && !it.startsWith("!") } ?: return true
        val local = root.substringAfter(':')
        return local !in setOf("Application", "Styles", "Style", "ResourceDictionary", "ControlTheme")
    }

    fun isDesignableFile(name: String): Boolean =
        name.endsWith(".axaml", ignoreCase = true) || name.endsWith(".xaml", ignoreCase = true)
}
