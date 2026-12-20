package fr.hdev.designer.embed

import com.google.gson.JsonObject
import com.intellij.icons.AllIcons
import com.intellij.ui.JBColor
import com.intellij.ui.SearchTextField
import com.intellij.ui.components.JBLabel
import com.intellij.ui.components.JBScrollPane
import com.intellij.util.ui.JBUI
import com.intellij.util.ui.UIUtil
import java.awt.BasicStroke
import java.awt.BorderLayout
import java.awt.Cursor
import java.awt.Dimension
import java.awt.Font
import java.awt.Graphics
import java.awt.Graphics2D
import java.awt.GridLayout
import java.awt.RenderingHints
import java.awt.datatransfer.DataFlavor
import java.awt.datatransfer.Transferable
import java.awt.event.MouseAdapter
import java.awt.event.MouseEvent
import java.awt.geom.AffineTransform
import java.awt.geom.Path2D
import javax.swing.BoxLayout
import javax.swing.JComponent
import javax.swing.JPanel
import javax.swing.Scrollable
import javax.swing.SwingConstants
import javax.swing.TransferHandler
import javax.swing.event.DocumentEvent
import javax.swing.event.DocumentListener

/**
 * La boîte à outils, en panneau Rider : recherche, rubriques repliables (nom et nombre),
 * deux tuiles par ligne. Clic = outil armé (re-clic : désarmé), double-clic = insertion
 * dans la sélection, glisser une tuile sur la surface = pose là où elle tombe.
 */
class PalettePanel(private val sink: (JsonObject) -> Unit) : JPanel(BorderLayout()) {

    data class Item(val id: String, val category: String, val name: String, val typeName: String, val glyph: Path2D?)

    private val search = SearchTextField(false)
    private val content = ScrollablePanel()
    private val collapsed = mutableSetOf<String>()
    private val tiles = mutableMapOf<String, Tile>()
    private var items: List<Item> = emptyList()
    private var armed: String? = null

    init {
        background = JBColor.PanelBackground
        content.layout = BoxLayout(content, BoxLayout.Y_AXIS)
        content.background = JBColor.PanelBackground
        search.textEditor.emptyText.text = "Chercher un contrôle…"
        search.addDocumentListener(object : DocumentListener {
            override fun insertUpdate(e: DocumentEvent) = rebuild()
            override fun removeUpdate(e: DocumentEvent) = rebuild()
            override fun changedUpdate(e: DocumentEvent) = rebuild()
        })
        val title = JBLabel("BOÎTE À OUTILS").apply {
            font = JBUI.Fonts.smallFont().deriveFont(Font.BOLD)
            foreground = UIUtil.getContextHelpForeground()
            border = JBUI.Borders.empty(8, 10, 6, 10)
        }
        val top = JPanel(BorderLayout()).apply {
            isOpaque = false
            add(title, BorderLayout.NORTH)
            add(search, BorderLayout.CENTER)
            border = JBUI.Borders.empty(0, 4, 6, 4)
        }
        add(top, BorderLayout.NORTH)
        add(JBScrollPane(content).apply { border = JBUI.Borders.empty(); horizontalScrollBarPolicy = JBScrollPane.HORIZONTAL_SCROLLBAR_NEVER }, BorderLayout.CENTER)
        minimumSize = Dimension(JBUI.scale(180), 0)
    }

    /** Message « catalog » de l'hôte. */
    fun setCatalog(message: JsonObject) {
        items = message.getAsJsonArray("items")?.map { it.asJsonObject }?.map { o ->
            Item(
                id = o.get("id").asString,
                category = o.get("category").asString,
                name = o.get("name").asString,
                typeName = o.get("typeName")?.asString.orEmpty(),
                glyph = runCatching { SvgPath.parse(o.get("glyph").asString) }.getOrNull(),
            )
        }.orEmpty()
        rebuild()
    }

    /** Outil armé d'après l'état de l'hôte (null : aucun). */
    fun setArmed(id: String?) {
        if (armed == id) return
        armed = id
        tiles.values.forEach { it.repaint() }
    }

    private fun rebuild() {
        content.removeAll()
        tiles.clear()
        val filter = search.text.trim()
        val matching = items.filter {
            filter.isEmpty() || it.name.contains(filter, ignoreCase = true) || it.typeName.contains(filter, ignoreCase = true)
        }
        for ((category, group) in matching.groupBy { it.category }) {
            val open = filter.isNotEmpty() || category !in collapsed
            content.add(header(category, group.size, open))
            if (!open) continue
            val grid = JPanel(GridLayout(0, 2, JBUI.scale(4), JBUI.scale(4))).apply {
                isOpaque = false
                border = JBUI.Borders.empty(2, 8, 8, 8)
                alignmentX = LEFT_ALIGNMENT
            }
            for (item in group) grid.add(Tile(item).also { tiles[item.id] = it })
            grid.maximumSize = Dimension(Int.MAX_VALUE, grid.preferredSize.height)
            content.add(grid)
        }
        content.revalidate()
        content.repaint()
    }

    private fun header(category: String, count: Int, open: Boolean): JComponent {
        val label = JBLabel(category, if (open) AllIcons.General.ArrowDown else AllIcons.General.ArrowRight, SwingConstants.LEFT).apply {
            font = font.deriveFont(Font.BOLD)
        }
        val number = JBLabel(count.toString()).apply { foreground = UIUtil.getContextHelpForeground() }
        return JPanel(BorderLayout()).apply {
            isOpaque = false
            border = JBUI.Borders.empty(6, 10, 4, 12)
            add(label, BorderLayout.CENTER)
            add(number, BorderLayout.EAST)
            alignmentX = LEFT_ALIGNMENT
            maximumSize = Dimension(Int.MAX_VALUE, preferredSize.height)
            cursor = Cursor.getPredefinedCursor(Cursor.HAND_CURSOR)
            addMouseListener(object : MouseAdapter() {
                override fun mouseClicked(e: MouseEvent) {
                    if (!collapsed.remove(category)) collapsed += category
                    rebuild()
                }
            })
        }
    }

    /** Une tuile : pictogramme et nom. */
    private inner class Tile(val item: Item) : JComponent() {
        private var hover = false

        init {
            toolTipText = "${item.name} (${item.typeName}) : cliquer pour armer, glisser sur la vue, double-cliquer pour insérer"
            preferredSize = Dimension(JBUI.scale(96), JBUI.scale(58))
            cursor = Cursor.getPredefinedCursor(Cursor.HAND_CURSOR)
            transferHandler = object : TransferHandler() {
                override fun getSourceActions(c: JComponent) = COPY
                override fun createTransferable(c: JComponent): Transferable = ItemTransferable(item.id)
            }
            val mouse = object : MouseAdapter() {
                private var pressX = 0
                private var pressY = 0
                override fun mousePressed(e: MouseEvent) { pressX = e.x; pressY = e.y }
                override fun mouseDragged(e: MouseEvent) {
                    if (Math.abs(e.x - pressX) + Math.abs(e.y - pressY) > 4)
                        transferHandler.exportAsDrag(this@Tile, e, TransferHandler.COPY)
                }
                override fun mouseClicked(e: MouseEvent) {
                    if (e.clickCount >= 2) {
                        sink(JsonObject().apply { addProperty("type", "insert"); addProperty("item", item.id) })
                    } else {
                        val next = if (armed == item.id) null else item.id
                        sink(JsonObject().apply { addProperty("type", "tool"); addProperty("item", next) })
                    }
                }
                override fun mouseEntered(e: MouseEvent) { hover = true; repaint() }
                override fun mouseExited(e: MouseEvent) { hover = false; repaint() }
            }
            addMouseListener(mouse)
            addMouseMotionListener(mouse)
        }

        override fun paintComponent(g: Graphics) {
            val g2 = g.create() as Graphics2D
            try {
                g2.setRenderingHint(RenderingHints.KEY_TEXT_ANTIALIASING, RenderingHints.VALUE_TEXT_ANTIALIAS_ON)
                g2.setRenderingHint(RenderingHints.KEY_ANTIALIASING, RenderingHints.VALUE_ANTIALIAS_ON)
                g2.setRenderingHint(RenderingHints.KEY_STROKE_CONTROL, RenderingHints.VALUE_STROKE_PURE)
                val selected = armed == item.id
                val arc = JBUI.scale(8)
                g2.color = when {
                    selected -> JBColor(0xFBE4DA, 0x4A2A1F)
                    hover -> JBColor(0xE9E9E9, 0x3A3D41)
                    else -> JBColor(0xF3F3F3, 0x2F3134)
                }
                g2.fillRoundRect(0, 0, width - 1, height - 1, arc, arc)
                if (selected) {
                    g2.color = ACCENT
                    g2.drawRoundRect(0, 0, width - 1, height - 1, arc, arc)
                }
                item.glyph?.let { glyph ->
                    val size = JBUI.scale(22).toDouble()
                    val scale = size / 24.0
                    val t = AffineTransform()
                    t.translate((width - size) / 2.0, JBUI.scale(8).toDouble())
                    t.scale(scale, scale)
                    g2.color = if (selected) ACCENT else UIUtil.getContextHelpForeground()
                    g2.stroke = BasicStroke((1.6 * JBUI.scale(1f)).toFloat(), BasicStroke.CAP_ROUND, BasicStroke.JOIN_ROUND)
                    g2.draw(t.createTransformedShape(glyph))
                }
                g2.color = UIUtil.getLabelForeground()
                g2.font = JBUI.Fonts.smallFont()
                val fm = g2.fontMetrics
                var text = item.name
                while (text.length > 3 && fm.stringWidth(text) > width - JBUI.scale(8)) text = text.dropLast(2) + "…"
                g2.drawString(text, (width - fm.stringWidth(text)) / 2, height - JBUI.scale(8))
            } finally {
                g2.dispose()
            }
        }
    }

    /** Le panneau défilant s'adapte à la largeur (pas de défilement horizontal). */
    private class ScrollablePanel : JPanel(), Scrollable {
        override fun getPreferredScrollableViewportSize(): Dimension = preferredSize
        override fun getScrollableUnitIncrement(r: java.awt.Rectangle, o: Int, d: Int) = JBUI.scale(16)
        override fun getScrollableBlockIncrement(r: java.awt.Rectangle, o: Int, d: Int) = r.height
        override fun getScrollableTracksViewportWidth() = true
        override fun getScrollableTracksViewportHeight() = false
    }

    private class ItemTransferable(val id: String) : Transferable {
        override fun getTransferDataFlavors() = arrayOf(SurfacePanel.ITEM_FLAVOR)
        override fun isDataFlavorSupported(flavor: DataFlavor) = flavor == SurfacePanel.ITEM_FLAVOR
        override fun getTransferData(flavor: DataFlavor): Any = id
    }

    companion object {
        val ACCENT = JBColor(0xE95420, 0xE95420)

        /** L'identifiant de tuile porté par un glisser, null s'il ne vient pas de la boîte à outils. */
        fun itemOf(transferable: Transferable): String? =
            if (transferable.isDataFlavorSupported(SurfacePanel.ITEM_FLAVOR)) transferable.getTransferData(SurfacePanel.ITEM_FLAVOR) as? String else null
    }
}
