package fr.hdev.designer.embed

import com.google.gson.JsonObject
import com.intellij.icons.AllIcons
import com.intellij.openapi.ui.ComboBox
import com.intellij.ui.JBColor
import com.intellij.ui.SearchTextField
import com.intellij.ui.components.JBCheckBox
import com.intellij.ui.components.JBLabel
import com.intellij.ui.components.JBScrollPane
import com.intellij.ui.components.JBTextField
import com.intellij.ui.components.fields.ExtendableTextField
import com.intellij.util.ui.JBUI
import com.intellij.util.ui.UIUtil
import java.awt.BorderLayout
import java.awt.Color
import java.awt.Dimension
import java.awt.Font
import java.awt.GridBagConstraints
import java.awt.GridBagLayout
import java.awt.event.FocusAdapter
import java.awt.event.FocusEvent
import javax.swing.BorderFactory
import javax.swing.JButton
import javax.swing.JComponent
import javax.swing.JPanel
import javax.swing.Scrollable
import javax.swing.event.DocumentEvent
import javax.swing.event.DocumentListener

/**
 * L'inspecteur de propriétés, en panneau Rider : rubriques, une ligne par propriété
 * (case à cocher, liste, couleur ou texte). Une propriété écrite dans le fichier est en
 * gras, avec « × » pour la retirer ; sinon la valeur effective est en filigrane.
 * Une saisie est envoyée à l'hôte à Entrée ou à la sortie du champ ; une valeur refusée
 * revient en erreur sur le champ.
 */
class PropertiesPanel(private val sink: (JsonObject) -> Unit) : JPanel(BorderLayout()) {

    private val header = JBLabel("Aucune sélection").apply { font = JBUI.Fonts.label(15f).deriveFont(Font.BOLD) }
    private val subHeader = JBLabel("Cliquez un contrôle sur la surface").apply {
        foreground = UIUtil.getContextHelpForeground()
        font = JBUI.Fonts.smallFont()
    }
    private val filter = SearchTextField(false)
    private val collectionsBar = JPanel(java.awt.FlowLayout(java.awt.FlowLayout.LEFT, 0, JBUI.scale(2))).apply { isOpaque = false }
    private var collectionsKey: String? = null

    /** « Modifier… » d'une collection (onglets, items, colonnes) : ouvre son éditeur. */
    var onEditCollection: ((String) -> Unit)? = null
    private val onlySet = JBCheckBox("Définies").apply { toolTipText = "N'afficher que les propriétés écrites dans le fichier" }
    private val rowsPanel = RowsPanel()
    private val rows = mutableListOf<Row>()
    private val categoryLabels = mutableListOf<Pair<String, JComponent>>()
    private var shapeKey: String? = null

    init {
        filter.textEditor.emptyText.text = "Filtrer les propriétés"
        filter.addDocumentListener(object : DocumentListener {
            override fun insertUpdate(e: DocumentEvent) = applyFilter()
            override fun removeUpdate(e: DocumentEvent) = applyFilter()
            override fun changedUpdate(e: DocumentEvent) = applyFilter()
        })
        onlySet.addActionListener { applyFilter() }

        val top = JPanel(BorderLayout()).apply {
            border = JBUI.Borders.empty(8, 10, 6, 10)
            val titles = JPanel(BorderLayout()).apply {
                isOpaque = false
                add(header, BorderLayout.NORTH)
                add(subHeader, BorderLayout.SOUTH)
                border = JBUI.Borders.emptyBottom(6)
            }
            add(titles, BorderLayout.NORTH)
            add(filter, BorderLayout.CENTER)
            add(onlySet, BorderLayout.EAST)
            add(collectionsBar, BorderLayout.SOUTH)
        }
        rowsPanel.layout = GridBagLayout()
        rowsPanel.border = JBUI.Borders.empty(0, 10, 12, 6)
        add(top, BorderLayout.NORTH)
        add(JBScrollPane(rowsPanel).apply {
            border = JBUI.Borders.empty()
            horizontalScrollBarPolicy = JBScrollPane.HORIZONTAL_SCROLLBAR_NEVER
        }, BorderLayout.CENTER)
    }

    /** Message « state » de l'hôte. */
    fun update(state: JsonObject) {
        val props = state.getAsJsonArray("properties")
        val type = state.str("selectionType")
        if (props == null || type == null) {
            updateCollections(JsonObject())
            header.text = "Aucune sélection"
            subHeader.text = "Cliquez un contrôle sur la surface"
            shapeKey = null
            rows.clear()
            categoryLabels.clear()
            rowsPanel.removeAll()
            rowsPanel.revalidate()
            rowsPanel.repaint()
            return
        }
        val count = state.get("selectionCount")?.asInt ?: 1
        header.text = if (count > 1) "$type  + ${count - 1}" else type
        subHeader.text = if (count > 1) "$count éléments : une valeur saisie s'applique à tous ceux qui ont la propriété"
        else state.str("selectionFullType") ?: "Type inconnu du designer : valeurs en texte"
        updateCollections(state)
        val list = props.map { it.asJsonObject }
        val key = state.get("selection").toString() + "|" + list.joinToString(",") { it.str("name") + ":" + it.str("kind") }
        if (key != shapeKey) {
            shapeKey = key
            rebuild(list)
        } else {
            list.forEachIndexed { i, o -> rows.getOrNull(i)?.refresh(o) }
        }
        applyFilter()
    }

    private fun updateCollections(state: JsonObject) {
        val collections = state.getAsJsonArray("collections")?.map { it.asJsonObject } ?: emptyList()
        val key = collections.joinToString("|") { it.str("name") + ":" + (it.getAsJsonArray("items")?.size() ?: 0) }
        if (key == collectionsKey) return
        collectionsKey = key
        collectionsBar.removeAll()
        for (c in collections) {
            val name = c.str("name") ?: continue
            val n = c.getAsJsonArray("items")?.size() ?: 0
            collectionsBar.add(com.intellij.ui.components.ActionLink("$name ($n)…") { onEditCollection?.invoke(name) }.apply {
                toolTipText = "Modifier la collection $name"
                border = JBUI.Borders.emptyRight(12)
            })
        }
        collectionsBar.isVisible = collections.isNotEmpty()
        collectionsBar.revalidate()
        collectionsBar.repaint()
    }

    /** Message « propertyError » : la ligne passe en erreur. */
    fun error(name: String, message: String) {
        rows.firstOrNull { it.name == name }?.showError(message)
    }

    private fun rebuild(list: List<JsonObject>) {
        rowsPanel.removeAll()
        rows.clear()
        categoryLabels.clear()
        var category: String? = null
        var y = 0
        for (o in list) {
            val cat = o.str("category").orEmpty()
            if (cat.isNotEmpty() && cat != category) {
                category = cat
                val label = JBLabel(cat.uppercase()).apply {
                    font = JBUI.Fonts.smallFont().deriveFont(Font.BOLD)
                    foreground = UIUtil.getContextHelpForeground()
                    border = JBUI.Borders.empty(10, 0, 4, 0)
                }
                rowsPanel.add(label, GridBagConstraints().apply { gridx = 0; gridy = y++; gridwidth = 3; anchor = GridBagConstraints.WEST; fill = GridBagConstraints.HORIZONTAL })
                categoryLabels += cat to label
            }
            val row = Row(o)
            row.place(y++)
            row.refresh(o)
            rows += row
        }
        // Pousse les lignes vers le haut
        rowsPanel.add(JPanel().apply { isOpaque = false }, GridBagConstraints().apply { gridx = 0; gridy = y; weighty = 1.0; fill = GridBagConstraints.VERTICAL })
        rowsPanel.revalidate()
        rowsPanel.repaint()
    }

    private fun applyFilter() {
        val f = filter.text.trim()
        val only = onlySet.isSelected
        for (row in rows) row.show((f.isEmpty() || row.name.contains(f, ignoreCase = true)) && (!only || row.isSet))
        for ((cat, label) in categoryLabels) label.isVisible = rows.any { it.category == cat && it.shown }
        rowsPanel.revalidate()
        rowsPanel.repaint()
    }

    private inner class Row(o: JsonObject) {
        val name: String = o.str("name")!!
        val category: String = o.str("category").orEmpty()
        val kind: String = o.str("kind") ?: "text"
        var isSet = false
        var shown = true
        private var value: String? = null
        private var updating = false
        private val label = JBLabel(if (name == "#text") "Texte" else name).apply { toolTipText = "$name : ${o.str("typeName")}" }
        private val reset = JButton(AllIcons.Actions.Close).apply {
            toolTipText = "Retirer l'attribut (revenir à la valeur par défaut)"
            isBorderPainted = false
            isContentAreaFilled = false
            preferredSize = Dimension(JBUI.scale(22), JBUI.scale(22))
            addActionListener { commit(null) }
        }
        private val check: JBCheckBox?
        private val combo: ComboBox<String>?
        private val text: JBTextField?
        private val swatch: JComponent?
        private val editor: JComponent

        init {
            when (kind) {
                "bool" -> {
                    check = JBCheckBox().apply { addActionListener { if (!updating) commit(if (isSelected) "True" else "False") } }
                    combo = null; text = null; swatch = null
                    editor = check
                }
                "enum" -> {
                    val options = listOf("") + (o.getAsJsonArray("options")?.map { it.asString } ?: emptyList())
                    combo = ComboBox(options.toTypedArray()).apply {
                        addActionListener { if (!updating) commit((selectedItem as? String)?.ifEmpty { null }) }
                    }
                    check = null; text = null; swatch = null
                    editor = combo
                }
                else -> {
                    val field = ExtendableTextField()
                    text = field
                    check = null; combo = null
                    field.addActionListener { commitText() }
                    field.addFocusListener(object : FocusAdapter() {
                        override fun focusLost(e: FocusEvent) = commitText()
                    })
                    if (kind == "color") {
                        swatch = JPanel().apply {
                            preferredSize = Dimension(JBUI.scale(20), JBUI.scale(20))
                            border = BorderFactory.createLineBorder(JBColor.border())
                        }
                        editor = JPanel(BorderLayout(JBUI.scale(6), 0)).apply {
                            isOpaque = false
                            add(swatch, BorderLayout.WEST)
                            add(field, BorderLayout.CENTER)
                        }
                    } else {
                        swatch = null
                        editor = field
                    }
                }
            }
        }

        fun place(y: Int) {
            rowsPanel.add(label, GridBagConstraints().apply {
                gridx = 0; gridy = y; anchor = GridBagConstraints.WEST; insets = JBUI.insets(2, 0, 2, 8)
            })
            rowsPanel.add(editor, GridBagConstraints().apply {
                gridx = 1; gridy = y; weightx = 1.0; fill = GridBagConstraints.HORIZONTAL; insets = JBUI.insets(2, 0)
            })
            rowsPanel.add(reset, GridBagConstraints().apply { gridx = 2; gridy = y; insets = JBUI.insetsLeft(2) })
        }

        fun show(show: Boolean) {
            shown = show
            label.isVisible = show
            editor.isVisible = show
            reset.isVisible = show && isSet
        }

        fun refresh(o: JsonObject) {
            value = o.str("value")
            isSet = value != null
            val effective = o.str("effective")
            label.font = label.font.deriveFont(if (isSet) Font.BOLD else Font.PLAIN)
            label.foreground = if (isSet) UIUtil.getLabelForeground() else UIUtil.getContextHelpForeground()
            reset.isVisible = shown && isSet
            updating = true
            try {
                check?.isSelected = (value ?: effective).equals("True", ignoreCase = true)
                combo?.selectedItem = value ?: ""
                if (text != null && !text.hasFocus()) {
                    text.text = value.orEmpty()
                    text.emptyText.text = if (value == null) effective.orEmpty() else ""
                    clearError()
                }
                swatch?.background = parseColor(value ?: effective)
                swatch?.isOpaque = swatch?.background != null
            } finally {
                updating = false
            }
        }

        private fun commitText() {
            val field = text ?: return
            if (updating) return
            val typed = field.text
            if (typed == value.orEmpty()) return
            commit(typed.ifEmpty { null })
        }

        private fun commit(newValue: String?) {
            if (newValue == value) return
            sink(JsonObject().apply {
                addProperty("type", "set")
                addProperty("name", name)
                addProperty("value", newValue)
            })
        }

        fun showError(message: String) {
            val target = text ?: combo ?: return
            target.putClientProperty("JComponent.outline", "error")
            target.toolTipText = message
            target.repaint()
        }

        private fun clearError() {
            text?.putClientProperty("JComponent.outline", null)
            text?.toolTipText = null
        }
    }

    private class RowsPanel : JPanel(), Scrollable {
        override fun getPreferredScrollableViewportSize(): Dimension = preferredSize
        override fun getScrollableUnitIncrement(r: java.awt.Rectangle, o: Int, d: Int) = JBUI.scale(16)
        override fun getScrollableBlockIncrement(r: java.awt.Rectangle, o: Int, d: Int) = r.height
        override fun getScrollableTracksViewportWidth() = true
        override fun getScrollableTracksViewportHeight() = false
    }

    companion object {
        /** « #RRGGBB », « #AARRGGBB » ou un nom courant ; null sinon. */
        fun parseColor(text: String?): Color? {
            val t = text?.trim() ?: return null
            if (t.startsWith("#")) {
                val hex = t.substring(1)
                return runCatching {
                    when (hex.length) {
                        6 -> Color(hex.toInt(16))
                        8 -> { val v = hex.toLong(16); Color((v shr 16 and 0xFF).toInt(), (v shr 8 and 0xFF).toInt(), (v and 0xFF).toInt(), (v shr 24 and 0xFF).toInt()) }
                        3 -> Color(hex.map { "$it$it" }.joinToString("").toInt(16))
                        else -> null
                    }
                }.getOrNull()
            }
            return when (t.lowercase()) {
                "white" -> Color.WHITE
                "black" -> Color.BLACK
                "red" -> Color.RED
                "green" -> Color(0, 128, 0)
                "blue" -> Color.BLUE
                "transparent" -> Color(0, 0, 0, 0)
                else -> null
            }
        }
    }
}

