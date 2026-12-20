package fr.hdev.designer.embed

import com.google.gson.JsonArray
import com.google.gson.JsonObject
import com.intellij.ui.ColoredTreeCellRenderer
import com.intellij.ui.SimpleTextAttributes
import com.intellij.ui.components.JBLabel
import com.intellij.ui.components.JBScrollPane
import com.intellij.ui.treeStructure.Tree
import com.intellij.util.ui.JBUI
import com.intellij.util.ui.UIUtil
import com.intellij.util.ui.tree.TreeUtil
import java.awt.BorderLayout
import java.awt.Font
import javax.swing.JPanel
import javax.swing.JTree
import javax.swing.tree.DefaultMutableTreeNode
import javax.swing.tree.DefaultTreeModel
import javax.swing.tree.TreePath
import javax.swing.tree.TreeSelectionModel

/** L'arbre « Structure » de la vue : type, x:Name et texte de chaque élément. Cliquer sélectionne, Ctrl+clic ajoute. */
class StructurePanel(private val sink: (JsonObject) -> Unit) : JPanel(BorderLayout()) {

    data class Node(val type: String, val name: String?, val hint: String?, val path: List<Int>)

    private val root = DefaultMutableTreeNode()
    private val model = DefaultTreeModel(root)
    private val tree = Tree(model)
    private var outlineJson: String? = null
    private var syncing = false

    init {
        tree.isRootVisible = true
        tree.showsRootHandles = true
        tree.selectionModel.selectionMode = TreeSelectionModel.DISCONTIGUOUS_TREE_SELECTION
        tree.cellRenderer = object : ColoredTreeCellRenderer() {
            override fun customizeCellRenderer(tree: JTree, value: Any?, selected: Boolean, expanded: Boolean, leaf: Boolean, row: Int, hasFocus: Boolean) {
                val node = (value as? DefaultMutableTreeNode)?.userObject as? Node ?: return
                append(node.type, SimpleTextAttributes.REGULAR_ATTRIBUTES)
                node.name?.let { append("  $it", SimpleTextAttributes.GRAYED_ATTRIBUTES) }
                node.hint?.let { append("  « $it »", SimpleTextAttributes.GRAYED_ITALIC_ATTRIBUTES) }
            }
        }
        tree.addTreeSelectionListener {
            if (syncing) return@addTreeSelectionListener
            val nodes = tree.selectionPaths.orEmpty().mapNotNull { ((it.lastPathComponent as? DefaultMutableTreeNode)?.userObject as? Node) }
            val lead = (tree.leadSelectionPath?.lastPathComponent as? DefaultMutableTreeNode)?.userObject as? Node
            if (nodes.isEmpty()) return@addTreeSelectionListener
            fun json(path: List<Int>) = JsonArray().apply { path.forEach { add(it) } }
            if (nodes.size == 1) {
                sink(JsonObject().apply { addProperty("type", "select"); add("path", json(nodes[0].path)) })
            } else {
                sink(JsonObject().apply {
                    addProperty("type", "selectMany")
                    add("paths", JsonArray().apply { nodes.forEach { add(json(it.path)) } })
                    add("primary", json((lead?.takeIf { it in nodes } ?: nodes.last()).path))
                })
            }
        }
        val title = JBLabel("STRUCTURE").apply {
            font = JBUI.Fonts.smallFont().deriveFont(Font.BOLD)
            foreground = UIUtil.getContextHelpForeground()
            border = JBUI.Borders.empty(8, 10, 6, 10)
        }
        add(title, BorderLayout.NORTH)
        add(JBScrollPane(tree).apply { border = JBUI.Borders.empty() }, BorderLayout.CENTER)
    }

    /** Message « state » : l'arbre n'est reconstruit que s'il a changé, puis la sélection suit. */
    fun update(state: JsonObject) {
        val outline = state.getAsJsonObject("outline")
        val json = outline?.toString()
        syncing = true
        try {
            if (json != outlineJson) {
                outlineJson = json
                root.removeAllChildren()
                root.userObject = outline?.let { node(it, root) }
                model.reload()
                TreeUtil.expandAll(tree)
            }
            val selection = state.get("selection")?.takeIf { it.isJsonArray }?.asJsonArray?.map { it.asInt }
            val all = state.getAsJsonArray("selections")?.mapNotNull { e -> e.takeIf { it.isJsonArray }?.asJsonArray?.map { it.asInt } }
                ?: listOfNotNull(selection)
            val primary = selection?.let { find(root, it) }
            if (primary == null) {
                tree.clearSelection()
            } else {
                // Le principal en dernier : il devient la sélection « de tête » de l'arbre
                val paths = (all.filter { it != selection } + listOf(selection)).mapNotNull { find(root, it) }.map { TreePath(it.path) }
                tree.selectionPaths = paths.toTypedArray()
                tree.scrollPathToVisible(TreePath(primary.path))
            }
        } finally {
            syncing = false
        }
    }

    private fun node(o: JsonObject, into: DefaultMutableTreeNode): Node {
        val node = Node(
            type = o.get("type").asString,
            name = o.get("name")?.takeUnless { it.isJsonNull }?.asString,
            hint = o.get("hint")?.takeUnless { it.isJsonNull }?.asString,
            path = o.getAsJsonArray("path").map { it.asInt },
        )
        for (child in o.getAsJsonArray("children") ?: JsonArray()) {
            val childNode = DefaultMutableTreeNode()
            childNode.userObject = node(child.asJsonObject, childNode)
            into.add(childNode)
        }
        return node
    }

    private fun find(node: DefaultMutableTreeNode, path: List<Int>): DefaultMutableTreeNode? {
        if ((node.userObject as? Node)?.path == path) return node
        for (i in 0 until node.childCount) find(node.getChildAt(i) as DefaultMutableTreeNode, path)?.let { return it }
        return null
    }
}
