package fr.hdev.designer.embed

import com.intellij.ui.JBColor
import com.intellij.util.ui.JBUI
import com.intellij.util.ui.UIUtil
import java.awt.Graphics
import java.awt.Graphics2D
import java.awt.RenderingHints
import java.awt.datatransfer.DataFlavor
import java.awt.dnd.DnDConstants
import java.awt.dnd.DropTarget
import java.awt.dnd.DropTargetAdapter
import java.awt.dnd.DropTargetDragEvent
import java.awt.dnd.DropTargetDropEvent
import java.awt.dnd.DropTargetEvent
import java.awt.event.ComponentAdapter
import java.awt.event.ComponentEvent
import java.awt.event.InputEvent
import java.awt.event.KeyAdapter
import java.awt.event.KeyEvent
import java.awt.event.MouseAdapter
import java.awt.event.MouseEvent
import java.awt.event.MouseWheelEvent
import java.awt.image.BufferedImage
import java.awt.image.DataBufferInt
import javax.swing.JComponent
import javax.swing.SwingUtilities

/**
 * La surface diffusée : l'image envoyée par l'hôte, et en retour la souris, le clavier
 * et les dépôts de tuiles de la boîte à outils. Les coordonnées sont celles de l'image
 * (l'hôte rend à la taille logique du composant).
 */
class SurfacePanel(private val sink: (com.google.gson.JsonObject) -> Unit) : JComponent() {

    private val lock = Any()
    private var image: BufferedImage? = null
    var placeholder: String? = "Démarrage du designer…"
        set(value) { field = value; repaint() }

    /** Appelé quand la taille change (pour « resize »). */
    var onResize: ((Int, Int) -> Unit)? = null

    init {
        isFocusable = true
        isOpaque = true
        background = JBColor.PanelBackground

        val mouse = object : MouseAdapter() {
            override fun mousePressed(e: MouseEvent) { requestFocusInWindow(); send("down", e) }
            override fun mouseReleased(e: MouseEvent) = send("up", e)
            override fun mouseMoved(e: MouseEvent) = send("move", e)
            override fun mouseDragged(e: MouseEvent) = send("move", e)
            override fun mouseWheelMoved(e: MouseWheelEvent) {
                val m = event("wheel", e)
                val delta = -e.preciseWheelRotation
                if (e.isShiftDown) m.addProperty("dx", delta) else m.addProperty("dy", delta)
                sink(m)
            }
        }
        addMouseListener(mouse)
        addMouseMotionListener(mouse)
        addMouseWheelListener(mouse)

        addKeyListener(object : KeyAdapter() {
            override fun keyPressed(e: KeyEvent) {
                val key = avaloniaKey(e.keyCode) ?: return
                sink(com.google.gson.JsonObject().apply {
                    addProperty("type", "key")
                    addProperty("key", key)
                    modifiers(this, e)
                })
                e.consume()
            }
        })

        addComponentListener(object : ComponentAdapter() {
            override fun componentResized(e: ComponentEvent) {
                if (width > 0 && height > 0) onResize?.invoke(width, height)
            }
        })

        dropTarget = DropTarget(this, DnDConstants.ACTION_COPY, object : DropTargetAdapter() {
            override fun dragEnter(e: DropTargetDragEvent) = dragOver(e)
            override fun dragOver(e: DropTargetDragEvent) {
                val item = PalettePanel.itemOf(e.transferable) ?: return e.rejectDrag()
                e.acceptDrag(DnDConstants.ACTION_COPY)
                sink(drop(item, e.location.x, e.location.y, commit = false))
            }
            override fun dragExit(e: DropTargetEvent) = sink(com.google.gson.JsonObject().apply { addProperty("type", "dropCancel") })
            override fun drop(e: DropTargetDropEvent) {
                val item = PalettePanel.itemOf(e.transferable)
                if (item == null) { e.rejectDrop(); return }
                e.acceptDrop(DnDConstants.ACTION_COPY)
                sink(drop(item, e.location.x, e.location.y, commit = true))
                e.dropComplete(true)
                requestFocusInWindow()
            }
        }, true)
    }

    private fun drop(item: String, x: Int, y: Int, commit: Boolean) = com.google.gson.JsonObject().apply {
        addProperty("type", "drop")
        addProperty("item", item)
        addProperty("x", x)
        addProperty("y", y)
        addProperty("commit", commit)
    }

    private fun event(kind: String, e: MouseEvent) = com.google.gson.JsonObject().apply {
        addProperty("type", "mouse")
        addProperty("kind", kind)
        addProperty("x", e.x)
        addProperty("y", e.y)
        addProperty("button", when {
            SwingUtilities.isRightMouseButton(e) -> "right"
            SwingUtilities.isMiddleMouseButton(e) -> "middle"
            else -> "left"
        })
        modifiers(this, e)
        if (e.modifiersEx and InputEvent.BUTTON1_DOWN_MASK != 0) addProperty("left", true)
        if (e.modifiersEx and InputEvent.BUTTON3_DOWN_MASK != 0) addProperty("rightButton", true)
    }

    private fun send(kind: String, e: MouseEvent) = sink(event(kind, e))

    private fun modifiers(m: com.google.gson.JsonObject, e: InputEvent) {
        if (e.isControlDown) m.addProperty("ctrl", true)
        if (e.isShiftDown) m.addProperty("shift", true)
        if (e.isAltDown) m.addProperty("alt", true)
        if (e.isMetaDown) m.addProperty("meta", true)
    }

    /** Copie une bande dans l'image (fil de lecture), puis redessine. */
    fun apply(frame: HostMessage.Frame) {
        synchronized(lock) {
            var target = image
            if (target == null || target.width != frame.width || target.height != frame.height) {
                target = BufferedImage(frame.width, frame.height, BufferedImage.TYPE_INT_ARGB_PRE)
                image = target
            }
            val data = (target.raster.dataBuffer as DataBufferInt).data
            System.arraycopy(frame.pixels, 0, data, frame.firstRow * frame.width, frame.pixels.size)
        }
        placeholder = null
        repaint(0, frame.firstRow, frame.width, frame.rows)
    }

    override fun paintComponent(g: Graphics) {
        val g2 = g as Graphics2D
        g2.color = background
        g2.fillRect(0, 0, width, height)
        val text = placeholder
        if (text != null) {
            g2.setRenderingHint(RenderingHints.KEY_TEXT_ANTIALIASING, RenderingHints.VALUE_TEXT_ANTIALIAS_ON)
            g2.color = JBColor.GRAY
            g2.font = JBUI.Fonts.label()
            val lines = text.lines()
            val fm = g2.fontMetrics
            var y = height / 2 - lines.size * fm.height / 2 + fm.ascent
            for (line in lines) {
                g2.drawString(line, (width - fm.stringWidth(line)) / 2, y)
                y += fm.height
            }
            return
        }
        synchronized(lock) {
            image?.let { g2.drawImage(it, 0, 0, it.width, it.height, null) }
        }
    }

    companion object {
        /** Type MIME propre : un glisser de texte ordinaire n'est pas pris pour une tuile. */
        val ITEM_FLAVOR = DataFlavor("application/x-hdev-designer-item;class=java.lang.String", "HDev Designer toolbox item")

        /** Touches utiles sur la surface, au nom de l'énumération Avalonia.Input.Key. */
        fun avaloniaKey(code: Int): String? = when (code) {
            KeyEvent.VK_DELETE -> "Delete"
            KeyEvent.VK_BACK_SPACE -> "Back"
            KeyEvent.VK_ESCAPE -> "Escape"
            KeyEvent.VK_LEFT -> "Left"
            KeyEvent.VK_RIGHT -> "Right"
            KeyEvent.VK_UP -> "Up"
            KeyEvent.VK_DOWN -> "Down"
            KeyEvent.VK_D -> "D"
            else -> null
        }
    }
}
