package fr.hdev.designer.embed

import com.google.gson.JsonArray
import com.google.gson.JsonObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Assume.assumeTrue
import org.junit.Test
import java.io.BufferedInputStream
import java.io.DataInputStream
import java.io.DataOutputStream
import java.io.File
import java.net.InetAddress
import java.net.ServerSocket
import java.util.concurrent.TimeUnit

/**
 * Bout en bout avec le vrai hôte (hdev-designer.dll construit par dotnet build) : même
 * socket, mêmes messages que l'éditeur de Rider. Ignoré si l'hôte n'est pas construit.
 */
class EmbedHostTest {

    private val view = """
        <UserControl xmlns="https://github.com/avaloniaui"
                     xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                     xmlns:hdev="clr-namespace:HDev.UI.Controls;assembly=HDev.UI.Controls"
                     Width="400" Height="300">
            <StackPanel Spacing="8" Margin="20">
                <hdev:HDevTextBox x:Name="NameBox" Placeholder="Nom"/>
            </StackPanel>
        </UserControl>
    """.trimIndent() + "\n"

    @Test
    fun `the host draws the view and writes property changes back`() {
        val dll = System.getProperty("hdev.host.dll")?.let(::File)
        assumeTrue("hôte non construit", dll != null && dll.isFile)

        ServerSocket(0, 1, InetAddress.getLoopbackAddress()).use { server ->
            server.soTimeout = 60_000
            val process = ProcessBuilder("dotnet", dll!!.path, "--embed", server.localPort.toString())
                .redirectErrorStream(true).redirectOutput(ProcessBuilder.Redirect.DISCARD).start()
            try {
                server.accept().use { socket ->
                    socket.soTimeout = 60_000
                    val out = DataOutputStream(socket.getOutputStream())
                    val input = DataInputStream(BufferedInputStream(socket.getInputStream()))
                    fun send(type: String, session: Int = 1, build: JsonObject.() -> Unit = {}) =
                        EmbedWire.writeJson(out, JsonObject().apply { addProperty("type", type); addProperty("session", session); build() })

                    // Écran HiDPI : 640 × 480 points, image de 1280 × 960 pixels
                    send("open") {
                        addProperty("path", "/tmp/Vue.axaml"); addProperty("text", view)
                        addProperty("width", 640); addProperty("height", 480)
                        addProperty("pixelRatio", 2.0); addProperty("scale", 2.0)
                    }

                    val seen = mutableSetOf<String>()
                    var frameRows = 0
                    var state: JsonObject? = null
                    while (!(seen.contains("catalog") && state?.has("outline") == true && frameRows >= 960)) {
                        when (val m = EmbedWire.read(input)!!) {
                            is HostMessage.Json -> {
                                assertEquals(1, m.body.get("session").asInt)
                                seen += m.type; if (m.type == "state") state = m.body
                            }
                            is HostMessage.Frame -> { assertEquals(1, m.session); assertEquals(1280, m.width); frameRows += m.rows }
                        }
                    }
                    assertEquals("UserControl", state!!.getAsJsonObject("outline").get("type").asString)

                    send("select") { add("path", JsonArray().apply { add(0); add(0) }) }
                    send("set") { addProperty("name", "Placeholder"); addProperty("value", "Nom de famille") }
                    var text: String? = null
                    while (text == null) {
                        val m = EmbedWire.read(input)!!
                        if (m is HostMessage.Json && m.type == "text") text = m.body.get("text").asString
                    }
                    assertEquals(view.replace("Placeholder=\"Nom\"", "Placeholder=\"Nom de famille\""), text)

                    // Curseur du texte sur la ligne du StackPanel : il est sélectionné sur la surface
                    send("caret") { addProperty("line", 5); addProperty("column", 8) }
                    var selected: String? = null
                    while (selected != "StackPanel") {
                        val m = EmbedWire.read(input)!!
                        if (m is HostMessage.Json && m.type == "state") selected = m.body.get("selectionType")?.asString
                    }
                    send("close")
                }
                assertTrue("l'hôte doit s'arrêter quand la socket se ferme", process.waitFor(20, TimeUnit.SECONDS))
            } finally {
                process.destroyForcibly()
            }
        }
    }
}
