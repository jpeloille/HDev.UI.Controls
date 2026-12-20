package fr.hdev.designer.embed

import com.google.gson.JsonObject
import com.intellij.openapi.project.Project
import com.intellij.openapi.ui.DialogWrapper
import com.intellij.openapi.ui.popup.JBPopupFactory
import com.intellij.openapi.ui.popup.PopupStep
import com.intellij.openapi.ui.popup.util.BaseListPopupStep
import com.intellij.ui.ColoredListCellRenderer
import com.intellij.ui.CollectionListModel
import com.intellij.ui.OnePixelSplitter
import com.intellij.ui.SimpleTextAttributes
import com.intellij.ui.ToolbarDecorator
import com.intellij.ui.components.JBList
import com.intellij.util.ui.JBUI
import java.awt.Dimension
import javax.swing.JComponent
import javax.swing.JList
import javax.swing.ListSelectionModel

/**
 * L'éditeur d'une collection du contrôle sélectionné (onglets d'un HDevTabControl, items
 * d'une liste déroulante, colonnes d'une grille), façon DevExpress : la liste des éléments
 * à gauche (ajouter, retirer, monter, descendre), les propriétés de l'élément choisi à droite.
 * Non modale : la surface se met à jour pendant qu'on modifie. Chaque modification est une
 * commande du fichier, annulable dans Rider.
 */
class CollectionEditorDialog(
    project: Project,
    private val ownerType: String,
    val collection: String,
    private val sink: (JsonObject) -> Unit,
) : DialogWrapper(project, null, true, IdeModalityType.MODELESS) {

    private data class Item(val label: String, val type: String)

    private val model = CollectionListModel<Item>()
    private val list = JBList(model)
    private val properties = PropertiesPanel { message ->
        // « set » de l'inspecteur → propriété de l'élément de collection
        if (message.str("type") != "set") return@PropertiesPanel
        sink(command("collectionSet") {
            addProperty("index", list.selectedIndex)
            addProperty("name", message.str("name"))
            addProperty("value", message.str("value"))
        })
    }
    private var itemTypes: List<Pair<String, String>> = emptyList()
    private var syncing = false

    init {
        title = "$ownerType.$collection"
        setOKButtonText("Fermer")
        list.selectionMode = ListSelectionModel.SINGLE_SELECTION
        list.cellRenderer = object : ColoredListCellRenderer<Item>() {
            override fun customizeCellRenderer(list: JList<out Item>, value: Item?, index: Int, selected: Boolean, hasFocus: Boolean) {
                value ?: return
                append(value.label.ifEmpty { "(sans libellé)" }, if (value.label.isEmpty()) SimpleTextAttributes.GRAYED_ATTRIBUTES else SimpleTextAttributes.REGULAR_ATTRIBUTES)
                if (value.type != "String") append("   ${value.type}", SimpleTextAttributes.GRAYED_ATTRIBUTES)
            }
        }
        list.addListSelectionListener {
            if (it.valueIsAdjusting || syncing) return@addListSelectionListener
            sink(command("collectionItem") { addProperty("index", list.selectedIndex) })
        }
        init()
    }

    override fun createCenterPanel(): JComponent {
        val left = ToolbarDecorator.createDecorator(list)
            .setAddAction { button -> add(button.preferredPopupPoint) }
            .setRemoveAction { sink(command("collectionRemove") { addProperty("index", list.selectedIndex) }) }
            .setMoveUpAction { move(-1) }
            .setMoveDownAction { move(+1) }
            .createPanel()
        return OnePixelSplitter(false, 0.4f).apply {
            firstComponent = left
            secondComponent = properties
            preferredSize = Dimension(JBUI.scale(720), JBUI.scale(460))
        }
    }

    override fun createActions() = arrayOf(okAction)

    private fun add(point: com.intellij.ui.awt.RelativePoint?) {
        if (itemTypes.size <= 1) {
            sink(command("collectionAdd") { itemTypes.firstOrNull()?.let { addProperty("itemType", it.first) } })
            return
        }
        // Plusieurs types possibles (colonne texte, case à cocher…) : on choisit
        val step = object : BaseListPopupStep<Pair<String, String>>("Ajouter", itemTypes) {
            override fun getTextFor(value: Pair<String, String>) = value.second
            override fun onChosen(selectedValue: Pair<String, String>, finalChoice: Boolean): PopupStep<*>? {
                sink(command("collectionAdd") { addProperty("itemType", selectedValue.first) })
                return FINAL_CHOICE
            }
        }
        val popup = JBPopupFactory.getInstance().createListPopup(step)
        if (point != null) popup.show(point) else popup.showInCenterOf(list)
    }

    private fun move(delta: Int) {
        val index = list.selectedIndex
        val to = index + delta
        if (index < 0 || to < 0 || to >= model.size) return
        sink(command("collectionMove") { addProperty("index", index); addProperty("to", to) })
    }

    /** Message « state » : la collection et l'élément actif. Faux si la collection n'existe plus (fermer). */
    fun update(state: JsonObject): Boolean {
        val c = state.getAsJsonArray("collections")?.map { it.asJsonObject }?.firstOrNull { it.str("name") == collection } ?: return false
        itemTypes = c.getAsJsonArray("itemTypes")?.map { it.asJsonObject }?.map { (it.str("id") ?: "") to (it.str("name") ?: "") } ?: emptyList()
        val items = c.getAsJsonArray("items")?.map { it.asJsonObject }?.map { Item(it.str("label").orEmpty(), it.str("type").orEmpty()) } ?: emptyList()
        val active = state.getAsJsonObject("collectionItem")?.takeIf { it.str("collection") == collection }
        syncing = true
        try {
            if (model.items != items) model.replaceAll(items)
            val index = active?.get("index")?.asInt ?: -1
            if (index in items.indices) list.selectedIndex = index else list.clearSelection()
        } finally {
            syncing = false
        }
        if (active != null) {
            properties.update(JsonObject().apply {
                addProperty("selectionType", active.str("type"))
                addProperty("selectionFullType", "Élément ${active.get("index").asInt + 1} de $collection")
                add("selection", com.google.gson.JsonPrimitive("$collection#${active.get("index").asInt}"))
                add("properties", active.getAsJsonArray("properties"))
                state.get("bindingSource")?.let { add("bindingSource", it) }
            })
        } else {
            properties.update(JsonObject())
        }
        // Premier affichage : on montre le premier élément
        if (active == null && items.isNotEmpty() && list.selectedIndex < 0 && !shownOnce) {
            shownOnce = true
            sink(command("collectionItem") { addProperty("index", 0) })
        }
        return true
    }

    private var shownOnce = false

    /** Appelé à la fermeture (la surface oublie l'élément actif). */
    var onClosed: (() -> Unit)? = null

    override fun dispose() {
        onClosed?.invoke()
        onClosed = null
        super.dispose()
    }

    fun propertyError(name: String, message: String) = properties.error(name, message)

    private fun command(type: String, build: JsonObject.() -> Unit) = JsonObject().apply {
        addProperty("type", type)
        addProperty("collection", collection)
        build()
    }
}
