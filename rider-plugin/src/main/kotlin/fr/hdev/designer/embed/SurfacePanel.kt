package fr.hdev.designer.embed

import com.intellij.ui.JBColor
import com.intellij.ui.components.JBTextField
import com.intellij.ui.scale.JBUIScale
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
 * et les dépôts de tuiles de la boîte à outils. Les coordonnées envoyées sont en points
 * logiques du composant ; l'hôte rend l'image en pixels de l'écran ([pixelRatio] par
 * point), que l'on dessine ici un pour un : nette sur un écran HiDPI.
 */
class SurfacePanel(private val sink: (com.google.gson.JsonObject) -> Unit) : JComponent() {

    private val lock = Any()
    private var image: BufferedImage? = null
    var placeholder: String? = "Démarrage du designer…"
        set(value) { field = value; repaint() }

    /** Double-clic sur la surface (points logiques) : saisir le texte du contrôle. */
    var onDoubleClick: ((Int, Int) -> Unit)? = null

    private var inlineEditor: JBTextField? = null

    /** Vrai pendant la saisie d'un texte sur place (les raccourcis de la surface se taisent). */
    val isEditingText: Boolean get() = inlineEditor != null

    /** Appelé quand la taille change (pour « resize »), et quand l'échelle de l'écran change. */
    var onResize: ((Int, Int) -> Unit)? = null

    /** Pixels de l'écran par point logique (1 ; 1,25 ; 2…). */
    val pixelRatio: Double get() = JBUIScale.sysScale(this).toDouble().coerceIn(0.5, 4.0)

    /** Agrandissement du contenu de la vue : écran HiDPI et échelle de l'interface de Rider. */
    val contentScale: Double get() = pixelRatio * JBUIScale.scale(1f).toDouble()

    /** Ajoute l'échelle à un message « open » ou « resize ». */
    fun addScale(message: com.google.gson.JsonObject) {
        message.addProperty("pixelRatio", pixelRatio)
        message.addProperty("scale", contentScale)
    }

    init {
        layout = null
        isFocusable = true
        isOpaque = true
        background = JBColor.PanelBackground

        val mouse = object : MouseAdapter() {
            override fun mousePressed(e: MouseEvent) {
                if (inlineEditor != null) closeInlineEditor(commit = true)
                requestFocusInWindow()
                send("down", e)
            }
            override fun mouseClicked(e: MouseEvent) {
                if (e.clickCount == 2 && SwingUtilities.isLeftMouseButton(e)) onDoubleClick?.invoke(e.x, e.y)
            }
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
        // Fenêtre déplacée sur un écran d'une autre échelle
        addPropertyChangeListener("graphicsConfiguration") {
            if (width > 0 && height > 0) onResize?.invoke(width, height)
        }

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

    private var inlineCommit: ((String) -> Unit)? = null

    /**
     * Zone de saisie posée sur le contrôle (rectangle en points logiques) : Entrée ou un clic
     * ailleurs écrivent le texte, Échap annule.
     */
    fun showInlineEditor(x: Double, y: Double, w: Double, h: Double, fontSize: Double, value: String, commit: (String) -> Unit) {
        closeInlineEditor(commit = false)
        val field = JBTextField(value)
        field.font = JBUI.Fonts.label().deriveFont(fontSize.toFloat().coerceIn(9f, 40f))
        val height = maxOf(h.toInt(), field.preferredSize.height)
        field.setBounds(x.toInt(), (y + (h - height) / 2).toInt(), maxOf(w.toInt(), JBUI.scale(80)), height)
        field.addActionListener { closeInlineEditor(commit = true) }
        field.addKeyListener(object : KeyAdapter() {
            override fun keyPressed(e: KeyEvent) {
                if (e.keyCode == KeyEvent.VK_ESCAPE) { closeInlineEditor(commit = false); e.consume() }
            }
        })
        field.addFocusListener(object : java.awt.event.FocusAdapter() {
            override fun focusLost(e: java.awt.event.FocusEvent) {
                if (inlineEditor === field) closeInlineEditor(commit = true)
            }
        })
        inlineEditor = field
        inlineCommit = commit
        add(field)
        revalidate()
        repaint()
        field.requestFocusInWindow()
        field.selectAll()
    }

    fun closeInlineEditor(commit: Boolean) {
        val field = inlineEditor ?: return
        val onCommit = inlineCommit
        inlineEditor = null
        inlineCommit = null
        remove(field)
        repaint()
        if (commit) onCommit?.invoke(field.text)
        requestFocusInWindow()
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
        val ratio = pixelRatio
        val top = Math.floor(frame.firstRow / ratio).toInt()
        repaint(0, top, width, Math.ceil(frame.rows / ratio).toInt() + 2)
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
            val img = image ?: return
            val g = g2.create() as Graphics2D
            try {
                // L'image est en pixels de l'écran : à l'échelle 1/ratio, un pixel d'image = un pixel d'écran
                val ratio = pixelRatio
                g.scale(1 / ratio, 1 / ratio)
                g.drawImage(img, 0, 0, null)
            } finally {
                g.dispose()
            }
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
            KeyEvent.VK_F2 -> "F2"
            else -> null
        }
    }
}
