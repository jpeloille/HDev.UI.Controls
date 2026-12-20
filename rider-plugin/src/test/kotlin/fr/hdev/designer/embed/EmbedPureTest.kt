package fr.hdev.designer.embed

import com.google.gson.JsonObject
import fr.hdev.designer.HostCommand
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.ByteArrayInputStream
import java.io.ByteArrayOutputStream
import java.io.DataInputStream
import java.io.DataOutputStream
import java.nio.ByteBuffer

class EmbedPureTest {

    @Test
    fun `svg rectangles and lines become a path of the right size`() {
        val b = SvgPath.parse("M4 4h16v16H4z M4 12h16 M12 4v16").bounds2D
        assertEquals(4.0, b.x, 1e-6)
        assertEquals(16.0, b.width, 1e-6)
        assertEquals(16.0, b.height, 1e-6)
    }

    @Test
    fun `svg arcs with packed flags draw a full circle`() {
        // Deux demi-arcs, drapeaux collés comme dans les pictogrammes de l'hôte
        val b = SvgPath.parse("M12 4a8 8 0 110 16a8 8 0 110-16z").bounds2D
        assertEquals(4.0, b.x, 0.05)
        assertEquals(4.0, b.y, 0.05)
        assertEquals(16.0, b.width, 0.05)
        assertEquals(16.0, b.height, 0.05)
    }

    @Test
    fun `svg curves and relative moves are read`() {
        val b = SvgPath.parse("M8 17c1-2 7-2 8 0 m-4-9l2 2").bounds2D
        assertTrue(b.width >= 8.0)
    }

    @Test
    fun `frames decode BGRA bytes into ARGB ints`() {
        val buf = ByteBuffer.allocate(20 + 8)
        buf.putInt(9).putInt(2).putInt(5).putInt(3).putInt(1)
        // pixel 1 : B=1 G=2 R=3 A=255 ; pixel 2 : B=0x10 G=0x20 R=0x30 A=0x80
        buf.put(byteArrayOf(1, 2, 3, -1, 0x10, 0x20, 0x30, 0x80.toByte()))
        val frame = EmbedWire.decodeFrame(buf.array())
        assertEquals(9, frame.session); assertEquals(2, frame.width); assertEquals(5, frame.height); assertEquals(3, frame.firstRow); assertEquals(1, frame.rows)
        assertEquals(0xFF030201.toInt(), frame.pixels[0])
        assertEquals(0x80302010.toInt(), frame.pixels[1])
    }

    @Test
    fun `json messages round trip with a big endian length`() {
        val bytes = ByteArrayOutputStream()
        EmbedWire.writeJson(DataOutputStream(bytes), JsonObject().apply { addProperty("type", "select") })
        val raw = bytes.toByteArray()
        assertEquals(EmbedWire.JSON, raw[0].toInt())
        assertEquals(raw.size - 5, ByteBuffer.wrap(raw, 1, 4).int)
        val input = DataInputStream(ByteArrayInputStream(raw))
        val message = EmbedWire.read(input) as HostMessage.Json
        assertEquals("select", message.type)
        assertNull(EmbedWire.read(input))
    }

    @Test
    fun `text diff replaces only what changed`() {
        val old = "<A>\n  <B Text=\"Nom\"/>\n</A>"
        val new = "<A>\n  <B Text=\"Nom de famille\"/>\n</A>"
        val r = TextDiff.between(old, new)!!
        assertEquals(old.substring(0, r.start) + r.text + old.substring(r.endInOld), new)
        assertEquals(" de famille", r.text)
        assertNull(TextDiff.between(old, old))
        val all = TextDiff.between("abc", "")!!
        assertEquals(0, all.start); assertEquals(3, all.endInOld); assertEquals("", all.text)
    }

    @Test
    fun `embed command passes the port`() {
        val cmd = HostCommand.buildEmbed("hdev-designer", 4567, { "/usr/bin/hdev-designer" }, { false }, "/home/u", false)
        assertEquals(listOf("/usr/bin/hdev-designer", "--embed", "4567"), cmd)
        val dll = HostCommand.buildEmbed("/opt/h/hdev-designer.dll", 1, { "/usr/bin/dotnet" }, { true }, "/home/u", false)
        assertEquals(listOf("/usr/bin/dotnet", "/opt/h/hdev-designer.dll", "--embed", "1"), dll)
    }

    @Test
    fun `colors are read from hex and names`() {
        assertEquals(java.awt.Color(0xE95420), PropertiesPanel.parseColor("#E95420"))
        assertEquals(0x80, PropertiesPanel.parseColor("#80FFFFFF")!!.alpha)
        assertNull(PropertiesPanel.parseColor("{StaticResource Fond}"))
    }

    @Test
    fun `alignment glyphs parse inside the 16 px grid`() {
        for (path in listOf(GlyphIcon.ALIGN_LEFT, GlyphIcon.ALIGN_CENTER_X, GlyphIcon.ALIGN_RIGHT, GlyphIcon.ALIGN_TOP,
            GlyphIcon.ALIGN_CENTER_Y, GlyphIcon.ALIGN_BOTTOM, GlyphIcon.SAME_WIDTH, GlyphIcon.SAME_HEIGHT, GlyphIcon.SAME_SIZE)) {
            val b = SvgPath.parse(path).bounds2D
            assertTrue(path, b.width > 4 && b.height > 4 && b.minX >= 0 && b.maxX <= 16 && b.minY >= 0 && b.maxY <= 16)
        }
    }
}
