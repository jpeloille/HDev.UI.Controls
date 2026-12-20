package fr.hdev.designer.embed

import com.google.gson.JsonElement
import com.google.gson.JsonObject
import com.google.gson.JsonParser
import java.io.DataInputStream
import java.io.DataOutputStream
import java.io.EOFException
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.nio.charset.StandardCharsets

/** Un message de l'hôte : du JSON, ou une bande d'image de la surface. */
sealed interface HostMessage {
    data class Json(val body: JsonObject) : HostMessage {
        val type: String get() = body.get("type")?.takeIf { it.isJsonPrimitive }?.asString.orEmpty()
    }

    /** Lignes [firstRow, firstRow + rows) d'une image [width] × [height] de l'onglet [session], pixels ARGB prémultipliés. */
    class Frame(val session: Int, val width: Int, val height: Int, val firstRow: Int, val rows: Int, val pixels: IntArray) : HostMessage
}

/**
 * Le format de la socket entre Rider et l'hôte (voir EmbedProtocol.cs) : 1 octet de genre,
 * longueur sur 4 octets gros-boutistes, contenu. Pur et testable.
 */
object EmbedWire {
    const val JSON: Int = 1
    const val FRAME: Int = 2

    /** Session, largeur, hauteur, première ligne, nombre de lignes. */
    const val FRAME_HEADER: Int = 20
    private const val MAX_MESSAGE = 256 * 1024 * 1024

    fun writeJson(out: DataOutputStream, message: JsonObject) {
        val bytes = message.toString().toByteArray(StandardCharsets.UTF_8)
        synchronized(out) {
            out.writeByte(JSON)
            out.writeInt(bytes.size)
            out.write(bytes)
            out.flush()
        }
    }

    /** Lit un message ; null en fin de flux. */
    fun read(input: DataInputStream): HostMessage? {
        val kind = input.read()
        if (kind < 0) return null
        val length = try { input.readInt() } catch (_: EOFException) { return null }
        require(length in 0..MAX_MESSAGE) { "Message de $length octets refusé" }
        val body = ByteArray(length)
        try { input.readFully(body) } catch (_: EOFException) { return null }
        return when (kind) {
            JSON -> HostMessage.Json(JsonParser.parseString(String(body, StandardCharsets.UTF_8)).asJsonObject)
            FRAME -> decodeFrame(body)
            else -> HostMessage.Json(JsonObject().apply { addProperty("type", "ignored") })
        }
    }

    /** BGRA prémultiplié lu en petit-boutiste = un entier 0xAARRGGBB, le format TYPE_INT_ARGB_PRE de Java2D. */
    fun decodeFrame(body: ByteArray): HostMessage.Frame {
        require(body.size >= FRAME_HEADER) { "Bande d'image tronquée" }
        val head = ByteBuffer.wrap(body, 0, FRAME_HEADER).order(ByteOrder.BIG_ENDIAN)
        val session = head.int
        val width = head.int
        val height = head.int
        val first = head.int
        val rows = head.int
        require(width > 0 && height > 0 && rows >= 0 && first >= 0 && first + rows <= height) { "Bande d'image incohérente" }
        require(body.size - FRAME_HEADER == width * rows * 4) { "Bande d'image tronquée" }
        val pixels = IntArray(width * rows)
        ByteBuffer.wrap(body, FRAME_HEADER, body.size - FRAME_HEADER).order(ByteOrder.LITTLE_ENDIAN).asIntBuffer().get(pixels)
        return HostMessage.Frame(session, width, height, first, rows, pixels)
    }
}

/** Le plus petit remplacement qui fait passer de [old] à [new] : (début, fin dans old, texte inséré). */
object TextDiff {
    data class Replacement(val start: Int, val endInOld: Int, val text: String)

    fun between(old: CharSequence, new: String): Replacement? {
        if (old.contentEquals(new)) return null
        var start = 0
        val max = minOf(old.length, new.length)
        while (start < max && old[start] == new[start]) start++
        var endOld = old.length
        var endNew = new.length
        while (endOld > start && endNew > start && old[endOld - 1] == new[endNew - 1]) { endOld--; endNew-- }
        return Replacement(start, endOld, new.substring(start, endNew))
    }
}

/** Champ texte d'un message, null s'il est absent ou nul. */
internal fun JsonObject.str(key: String): String? = get(key)?.takeUnless(JsonElement::isJsonNull)?.asString
