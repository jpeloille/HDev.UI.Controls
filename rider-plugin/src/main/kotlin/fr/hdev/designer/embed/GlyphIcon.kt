package fr.hdev.designer.embed

import com.intellij.util.ui.JBUI
import com.intellij.util.ui.UIUtil
import java.awt.Component
import java.awt.Graphics
import java.awt.Graphics2D
import java.awt.RenderingHints
import java.awt.geom.AffineTransform
import javax.swing.Icon

/** Petite icône de barre d'outils tracée d'après un chemin SVG sur une grille de 16 (alignements). */
class GlyphIcon(private val path: String, private val color: java.awt.Color? = null) : Icon {
    private val shape by lazy { SvgPath.parse(path) }

    override fun getIconWidth() = JBUI.scale(16)
    override fun getIconHeight() = JBUI.scale(16)

    override fun paintIcon(c: Component?, g: Graphics, x: Int, y: Int) {
        val g2 = g.create() as Graphics2D
        try {
            g2.setRenderingHint(RenderingHints.KEY_ANTIALIASING, RenderingHints.VALUE_ANTIALIAS_ON)
            g2.color = if (c?.isEnabled == false) UIUtil.getLabelDisabledForeground() else color ?: UIUtil.getLabelForeground()
            g2.translate(x, y)
            val s = JBUI.scale(16) / 16.0
            g2.fill(AffineTransform.getScaleInstance(s, s).createTransformedShape(shape))
        } finally {
            g2.dispose()
        }
    }

    companion object {
        // Un trait de repère (1 px) et des blocs alignés dessus
        const val ALIGN_LEFT = "M2 1H3V15H2Z M4 3H13V7H4Z M4 9H10V13H4Z"
        const val ALIGN_CENTER_X = "M7.5 1H8.5V15H7.5Z M3 3H13V7H3Z M5 9H11V13H5Z"
        const val ALIGN_RIGHT = "M13 1H14V15H13Z M3 3H12V7H3Z M6 9H12V13H6Z"
        const val ALIGN_TOP = "M1 2H15V3H1Z M3 4H7V13H3Z M9 4H13V10H9Z"
        const val ALIGN_CENTER_Y = "M1 7.5H15V8.5H1Z M3 3H7V13H3Z M9 5H13V11H9Z"
        const val ALIGN_BOTTOM = "M1 13H15V14H1Z M3 3H7V12H3Z M9 6H13V12H9Z"
        const val SAME_WIDTH = "M2 2H14V6H2Z M2 9H14V13H2Z M1 7.5H15V8.5H1Z"
        const val SAME_HEIGHT = "M2 2H6V14H2Z M9 2H13V14H9Z M7.5 1H8.5V15H7.5Z"
        // Deux maillons et leur barre : la liaison de données
        const val LINK = "M1 5H7V7H3V9H7V11H1Z M9 5H15V11H9V9H13V7H9Z M5 7.25H11V8.75H5Z"
        const val SAME_SIZE = "M2 2H7V7H2Z M9 9H14V14H9Z M9 2H14V7H9Z M2 9H7V14H2Z"
    }
}
