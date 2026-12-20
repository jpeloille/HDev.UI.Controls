package fr.hdev.designer

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Assert.assertFalse
import org.junit.Test

class HostCommandTest {

    private fun build(
        command: String?,
        inPath: Map<String, String> = emptyMap(),
        files: Set<String> = emptySet(),
        dark: Boolean = false,
        args: List<String> = emptyList(),
    ) = HostCommand.build(command, args, "/p/Vue.axaml", dark, { inPath[it] }, { it in files }, "/home/j", isWindows = false)

    @Test
    fun `outil global trouvé dans le PATH`() =
        assertEquals(listOf("/usr/bin/hdev-designer", "/p/Vue.axaml"), build(null, inPath = mapOf("hdev-designer" to "/usr/bin/hdev-designer")))

    @Test
    fun `outil global hors PATH dans dotnet tools`() =
        assertEquals(listOf("/home/j/.dotnet/tools/hdev-designer", "/p/Vue.axaml", "--dark"),
            build("", files = setOf("/home/j/.dotnet/tools/hdev-designer"), dark = true))

    @Test
    fun `une dll se lance avec dotnet`() =
        assertEquals(listOf("/usr/bin/dotnet", "/x/hdev-designer.dll", "/p/Vue.axaml", "--probe", "/lib"),
            build("/x/hdev-designer.dll", inPath = mapOf("dotnet" to "/usr/bin/dotnet"), files = setOf("/x/hdev-designer.dll"), args = listOf("--probe", "/lib")))

    @Test
    fun `introuvable donne null`() {
        assertNull(build(null))
        assertNull(build("/absent/hdev-designer"))
        assertNull(build("/absent/hdev-designer.dll"))
    }

    @Test
    fun `messages du protocole`() {
        assertEquals("saved" to "/p/Vue.axaml", HostCommand.parseMessage("hdev-designer:saved /p/Vue.axaml\n"))
        assertEquals("ready" to "", HostCommand.parseMessage("hdev-designer:ready"))
        assertNull(HostCommand.parseMessage("Avalonia: trace ordinaire"))
    }

    @Test
    fun `recherche dans le PATH`() {
        val files = setOf("/opt/b/hdev-designer")
        assertEquals("/opt/b/hdev-designer", HostCommand.findInPath("hdev-designer", "/usr/bin::/opt/b", false) { it in files })
        assertNull(HostCommand.findInPath("hdev-designer", null, false) { true })
    }

    @Test
    fun `seules les vues ont le bandeau`() {
        assertFalse(HostCommand.isViewContent("<?xml version=\"1.0\"?>\n<Application xmlns=\"https://github.com/avaloniaui\">"))
        assertFalse(HostCommand.isViewContent("<!-- styles -->\n<Styles xmlns=\"https://github.com/avaloniaui\">"))
        assertTrue(HostCommand.isViewContent("<UserControl xmlns=\"https://github.com/avaloniaui\">"))
        assertTrue(HostCommand.isViewContent("<hdev:HDevWindow xmlns:hdev=\"x\">"))
    }

    @Test
    fun `fichiers concevables`() {
        assertTrue(HostCommand.isDesignableFile("MainWindow.axaml"))
        assertTrue(HostCommand.isDesignableFile("Ancien.XAML"))
        assertFalse(HostCommand.isDesignableFile("MainWindow.axaml.cs"))
    }
}
