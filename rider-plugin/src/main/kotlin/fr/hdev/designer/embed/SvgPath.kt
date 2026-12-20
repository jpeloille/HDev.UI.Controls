package fr.hdev.designer.embed

import java.awt.geom.AffineTransform
import java.awt.geom.Arc2D
import java.awt.geom.Path2D
import kotlin.math.abs
import kotlin.math.acos
import kotlin.math.sqrt

/**
 * Lecture des chemins SVG des pictogrammes de la boîte à outils (envoyés par l'hôte) :
 * commandes M L H V C A Z, absolues ou relatives. Pur et testable.
 */
object SvgPath {

    fun parse(data: String): Path2D.Double {
        val path = Path2D.Double()
        val tokens = tokenize(data)
        var i = 0
        var command = ' '
        var x = 0.0
        var y = 0.0
        var startX = 0.0
        var startY = 0.0

        fun number(): Double = (tokens[i++] as Double)
        fun hasNumber() = i < tokens.size && tokens[i] is Double

        while (i < tokens.size) {
            val token = tokens[i]
            if (token is Char) {
                command = token
                i++
            } else if (command == ' ') {
                throw IllegalArgumentException("Chemin SVG sans commande initiale : $data")
            }
            val relative = command.isLowerCase()
            val ox = if (relative) x else 0.0
            val oy = if (relative) y else 0.0
            when (command.uppercaseChar()) {
                'M' -> {
                    x = ox + number(); y = oy + number()
                    path.moveTo(x, y)
                    startX = x; startY = y
                    // Les paires suivantes sont des L implicites
                    command = if (relative) 'l' else 'L'
                }
                'L' -> { x = ox + number(); y = oy + number(); path.lineTo(x, y) }
                'H' -> { x = ox + number(); path.lineTo(x, y) }
                'V' -> { y = oy + number(); path.lineTo(x, y) }
                'C' -> {
                    val x1 = ox + number(); val y1 = oy + number()
                    val x2 = ox + number(); val y2 = oy + number()
                    x = ox + number(); y = oy + number()
                    path.curveTo(x1, y1, x2, y2, x, y)
                }
                'A' -> {
                    val rx = number(); val ry = number(); val rotation = number()
                    val large = number() != 0.0; val sweep = number() != 0.0
                    val ex = ox + number(); val ey = oy + number()
                    arcTo(path, x, y, rx, ry, rotation, large, sweep, ex, ey)
                    x = ex; y = ey
                }
                'Z' -> { path.closePath(); x = startX; y = startY }
                else -> throw IllegalArgumentException("Commande SVG non prise en charge : $command")
            }
            if (command.uppercaseChar() == 'Z' && hasNumber()) throw IllegalArgumentException("Nombre après Z : $data")
        }
        return path
    }

    private fun tokenize(data: String): List<Any> {
        val tokens = mutableListOf<Any>()
        val number = Regex("""[-+]?(?:\d+\.?\d*|\.\d+)(?:[eE][-+]?\d+)?""")
        var i = 0
        while (i < data.length) {
            val c = data[i]
            when {
                c.isWhitespace() || c == ',' -> i++
                c.isLetter() && c != 'e' && c != 'E' -> { tokens += c; i++ }
                else -> {
                    // Drapeaux d'arc collés (« 0 110 16 ») : un seul chiffre 0/1 par drapeau
                    val inFlags = isArcFlagPosition(tokens)
                    if (inFlags && (c == '0' || c == '1')) {
                        tokens += (c - '0').toDouble(); i++
                    } else {
                        val match = number.find(data, i)?.takeIf { it.range.first == i }
                            ?: throw IllegalArgumentException("Caractère inattendu « $c » dans $data")
                        tokens += match.value.toDouble()
                        i = match.range.last + 1
                    }
                }
            }
        }
        return tokens
    }

    /** Le prochain nombre est-il un drapeau d'arc (4ᵉ ou 5ᵉ argument d'un A) ? */
    private fun isArcFlagPosition(tokens: List<Any>): Boolean {
        var count = 0
        for (k in tokens.indices.reversed()) {
            val t = tokens[k]
            if (t is Char) {
                if (t.uppercaseChar() != 'A') return false
                val position = count % 7
                return position == 3 || position == 4
            }
            count++
        }
        return false
    }

    /** Arc elliptique SVG (paramètres d'extrémités) converti en arc Java2D (paramètres de centre). */
    private fun arcTo(path: Path2D.Double, x0: Double, y0: Double, rxIn: Double, ryIn: Double, angle: Double,
                      large: Boolean, sweep: Boolean, x: Double, y: Double) {
        if (x0 == x && y0 == y) return
        var rx = abs(rxIn)
        var ry = abs(ryIn)
        if (rx == 0.0 || ry == 0.0) { path.lineTo(x, y); return }
        val phi = Math.toRadians(angle % 360.0)
        val cos = Math.cos(phi)
        val sin = Math.sin(phi)
        val dx2 = (x0 - x) / 2.0
        val dy2 = (y0 - y) / 2.0
        val x1 = cos * dx2 + sin * dy2
        val y1 = -sin * dx2 + cos * dy2
        val lambda = (x1 * x1) / (rx * rx) + (y1 * y1) / (ry * ry)
        if (lambda > 1) { rx *= sqrt(lambda); ry *= sqrt(lambda) }
        val sign = if (large == sweep) -1.0 else 1.0
        val num = rx * rx * ry * ry - rx * rx * y1 * y1 - ry * ry * x1 * x1
        val coef = sign * sqrt(maxOf(0.0, num / (rx * rx * y1 * y1 + ry * ry * x1 * x1)))
        val cx1 = coef * (rx * y1 / ry)
        val cy1 = coef * -(ry * x1 / rx)
        val cx = cos * cx1 - sin * cy1 + (x0 + x) / 2.0
        val cy = sin * cx1 + cos * cy1 + (y0 + y) / 2.0
        val ux = (x1 - cx1) / rx
        val uy = (y1 - cy1) / ry
        val vx = (-x1 - cx1) / rx
        val vy = (-y1 - cy1) / ry
        val start = Math.toDegrees(angleBetween(1.0, 0.0, ux, uy))
        var extent = Math.toDegrees(angleBetween(ux, uy, vx, vy)) % 360.0
        if (!sweep && extent > 0) extent -= 360.0 else if (sweep && extent < 0) extent += 360.0
        // Java2D compte les angles dans le sens inverse (axe Y vers le bas)
        val arc = Arc2D.Double(cx - rx, cy - ry, rx * 2, ry * 2, -start, -extent, Arc2D.OPEN)
        val shape = AffineTransform.getRotateInstance(phi, cx, cy).createTransformedShape(arc)
        path.append(shape, true)
    }

    private fun angleBetween(ux: Double, uy: Double, vx: Double, vy: Double): Double {
        val dot = ux * vx + uy * vy
        val len = sqrt((ux * ux + uy * uy) * (vx * vx + vy * vy))
        var a = acos((dot / len).coerceIn(-1.0, 1.0))
        if (ux * vy - uy * vx < 0) a = -a
        return a
    }
}
