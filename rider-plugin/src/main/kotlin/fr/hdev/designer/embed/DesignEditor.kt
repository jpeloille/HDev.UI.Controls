package fr.hdev.designer.embed

import com.google.gson.JsonArray
import com.google.gson.JsonObject
import com.intellij.icons.AllIcons
import com.intellij.openapi.actionSystem.ActionManager
import com.intellij.openapi.actionSystem.ActionUpdateThread
import com.intellij.openapi.actionSystem.AnActionEvent
import com.intellij.openapi.actionSystem.CustomShortcutSet
import com.intellij.openapi.actionSystem.DefaultActionGroup
import com.intellij.openapi.actionSystem.KeyboardShortcut
import com.intellij.openapi.command.WriteCommandAction
import com.intellij.openapi.editor.Document
import com.intellij.openapi.editor.Editor
import com.intellij.openapi.editor.ScrollType
import com.intellij.openapi.editor.event.CaretEvent
import com.intellij.openapi.editor.event.CaretListener
import com.intellij.openapi.editor.event.DocumentEvent
import com.intellij.openapi.editor.event.DocumentListener
import com.intellij.openapi.fileEditor.FileDocumentManager
import com.intellij.openapi.fileEditor.FileEditor
import com.intellij.openapi.fileEditor.FileEditorState
import com.intellij.openapi.options.ShowSettingsUtil
import com.intellij.openapi.project.DumbAwareAction
import com.intellij.openapi.project.DumbAwareToggleAction
import com.intellij.openapi.project.Project
import com.intellij.openapi.ui.DialogWrapper
import com.intellij.openapi.ui.popup.JBPopupFactory
import com.intellij.openapi.ui.popup.ListSeparator
import com.intellij.openapi.ui.popup.PopupStep
import com.intellij.openapi.ui.popup.util.BaseListPopupStep
import com.intellij.openapi.util.UserDataHolderBase
import com.intellij.openapi.vfs.VirtualFile
import com.intellij.ui.JBColor
import com.intellij.ui.OnePixelSplitter
import com.intellij.ui.components.ActionLink
import com.intellij.ui.components.JBLabel
import com.intellij.util.Alarm
import com.intellij.util.ui.JBUI
import com.intellij.util.ui.UIUtil
import fr.hdev.designer.HDevDesignerConfigurable
import fr.hdev.designer.HDevDesignerLauncher
import fr.hdev.designer.HDevDesignerSettings
import java.awt.BorderLayout
import java.awt.FlowLayout
import java.awt.event.HierarchyEvent
import java.awt.event.InputEvent
import java.awt.event.KeyEvent
import java.beans.PropertyChangeListener
import javax.swing.JComponent
import javax.swing.JPanel
import javax.swing.KeyStroke

/**
 * Le designer dans l'onglet du fichier .axaml : boîte à outils à gauche, surface diffusée
 * par l'hôte au centre (barre d'outils, fil d'Ariane, barre d'état), structure et
 * propriétés à droite. Le texte reste celui de l'éditeur Rider : ce que fait la surface
 * y est écrit comme une commande (Ctrl+Z de Rider l'annule), ce qu'on y tape revient
 * sur la surface après une courte pause.
 */
class DesignEditor(private val project: Project, private val file: VirtualFile) :
    UserDataHolderBase(), FileEditor, DesignerHostService.Client {

    private val document: Document? = FileDocumentManager.getInstance().getDocument(file)
    private val host = DesignerHostService.getInstance(project)
    private var session = 0
    private val surface = SurfacePanel(::send)
    private val palette = PalettePanel(::send)
    private val structure = StructurePanel(::send)
    private val properties = PropertiesPanel(::send)
    private val breadcrumb = JPanel(FlowLayout(FlowLayout.LEFT, JBUI.scale(2), JBUI.scale(3)))
    private val status = JBLabel()
    private val textAlarm = Alarm(Alarm.ThreadToUse.SWING_THREAD, this)
    private val caretAlarm = Alarm(Alarm.ThreadToUse.SWING_THREAD, this)
    private var textEditor: Editor? = null
    private var collectionDialog: CollectionEditorDialog? = null
    private var movingCaret = false
    private val root = JPanel(BorderLayout())
    private var started = false
    private var connected = false
    private var applyingHostText = false
    private var state = JsonObject()
    private var dark = HDevDesignerSettings.getInstance().state.followIdeTheme && !JBColor.isBright()
    private var parseError: String? = null

    init {
        val center = JPanel(BorderLayout())
        val toolbar = ActionManager.getInstance().createActionToolbar("HDevDesigner", toolbarActions(), true)
        toolbar.targetComponent = surface
        center.add(toolbar.component.apply { border = JBUI.Borders.customLineBottom(JBColor.border()) }, BorderLayout.NORTH)
        center.add(surface, BorderLayout.CENTER)
        val bottom = JPanel(BorderLayout()).apply {
            border = JBUI.Borders.customLineTop(JBColor.border())
            add(breadcrumb, BorderLayout.NORTH)
            add(status.apply { border = JBUI.Borders.empty(2, 8, 3, 8); foreground = UIUtil.getContextHelpForeground() }, BorderLayout.SOUTH)
        }
        center.add(bottom, BorderLayout.SOUTH)

        val right = OnePixelSplitter(true, 0.4f).apply {
            firstComponent = structure
            secondComponent = properties
        }
        val inner = OnePixelSplitter(false, 0.72f).apply {
            firstComponent = center
            secondComponent = right
        }
        val outer = OnePixelSplitter(false, 0.17f).apply {
            firstComponent = palette
            secondComponent = inner
            setHonorComponentsMinimumSize(true)
        }
        root.add(outer, BorderLayout.CENTER)

        installShortcuts()
        surface.onDoubleClick = { x, y ->
            send(JsonObject().apply { addProperty("type", "editText"); addProperty("x", x); addProperty("y", y) })
        }
        properties.onEditCollection = ::openCollection
        properties.onChooseViewModel = { anchor -> chooseViewModel(anchor) }
        surface.onResize = { w, h ->
            if (connected) send(JsonObject().apply {
                addProperty("type", "resize"); addProperty("width", w); addProperty("height", h)
                surface.addScale(this)
            })
        }

        document?.addDocumentListener(object : DocumentListener {
            override fun documentChanged(event: DocumentEvent) {
                if (applyingHostText || !connected) return
                textAlarm.cancelAllRequests()
                textAlarm.addRequest({ sendText() }, 350)
            }
        }, this)

        // L'hôte ne démarre que quand l'onglet est affiché pour la première fois
        root.addHierarchyListener { e ->
            if (e.changeFlags and HierarchyEvent.SHOWING_CHANGED.toLong() != 0L && root.isShowing) start()
        }
    }

    private fun start() {
        if (started) return
        started = true
        session = host.attach(this)
    }

    /**
     * L'éditeur de texte de l'onglet (vue Texte ou Partagé de Rider). La sélection de la
     * surface y place le curseur sur la balise, et le curseur, quand on y clique ou s'y
     * déplace, sélectionne le contrôle sur la surface.
     */
    fun linkTextEditor(editor: Editor) {
        textEditor = editor
        editor.caretModel.addCaretListener(object : CaretListener {
            override fun caretPositionChanged(event: CaretEvent) {
                if (movingCaret || applyingHostText || !connected || !editor.component.isShowing) return
                caretAlarm.cancelAllRequests()
                caretAlarm.addRequest({ sendCaret() }, 150)
            }
        }, this)
    }

    private fun sendCaret() {
        val editor = textEditor ?: return
        // Le texte tapé doit arriver avant la position, qui s'y rapporte
        if (!textAlarm.isEmpty) {
            caretAlarm.addRequest({ sendCaret() }, 100)
            return
        }
        val doc = editor.document
        val offset = editor.caretModel.offset.coerceIn(0, doc.textLength)
        val line = doc.getLineNumber(offset)
        send(JsonObject().apply {
            addProperty("type", "caret")
            addProperty("line", line + 1)
            addProperty("column", offset - doc.getLineStartOffset(line) + 1)
        })
    }

    /** La sélection a changé sur la surface : le curseur du texte va sur sa balise. */
    private fun reveal(line: Int, column: Int) {
        val editor = textEditor ?: return
        val doc = editor.document
        if (doc.lineCount == 0) return
        val l = (line - 1).coerceIn(0, doc.lineCount - 1)
        val offset = (doc.getLineStartOffset(l) + column - 1).coerceIn(doc.getLineStartOffset(l), doc.getLineEndOffset(l))
        movingCaret = true
        try {
            editor.caretModel.removeSecondaryCarets()
            editor.caretModel.moveToOffset(offset)
            editor.selectionModel.removeSelection()
            editor.scrollingModel.scrollToCaret(ScrollType.MAKE_VISIBLE)
        } finally {
            movingCaret = false
        }
    }

    // ═══════════════════════════════════════════════════════════════
    // LIAISON
    // ═══════════════════════════════════════════════════════════════

    private fun send(message: JsonObject) {
        if (connected && session != 0) host.send(session, message)
    }

    private fun command(name: String, value: Boolean? = null) = send(JsonObject().apply {
        addProperty("type", "command")
        addProperty("name", name)
        if (value != null) addProperty("value", value)
    })

    override fun connected() {
        connected = true
        surface.placeholder = "Chargement de la vue…"
        send(JsonObject().apply {
            addProperty("type", "open")
            addProperty("path", file.path)
            addProperty("text", document?.text ?: String(file.contentsToByteArray(), file.charset))
            addProperty("width", surface.width.coerceAtLeast(200))
            addProperty("height", surface.height.coerceAtLeast(200))
            surface.addScale(this)
            addProperty("dark", dark)
        })
    }

    override fun message(message: HostMessage.Json) {
        val body = message.body
        when (message.type) {
            "catalog" -> palette.setCatalog(body)
            "state" -> applyState(body)
            "text" -> applyHostText(body.str("text") ?: return)
            "propertyError" -> {
                val name = body.str("name") ?: return
                properties.error(name, body.str("message").orEmpty())
                collectionDialog?.propertyError(name, body.str("message").orEmpty())
            }
            "inlineEdit" -> showInlineEditor(body)
            "parseError" -> { parseError = body.str("message"); updateStatus() }
        }
    }

    override fun frame(frame: HostMessage.Frame) = surface.apply(frame)

    override fun failed(detail: String) {
        connected = false
        status.text = ""
        palette.setArmed(null)
        surface.placeholder = if (detail == DesignerConnection.NOT_FOUND)
            "L'outil hdev-designer est introuvable.\n" +
                "Installez-le : dotnet tool install -g HDev.UI.Designer.Host\n" +
                "ou indiquez son chemin dans Réglages › Outils › HDev Designer."
        else detail.trim()
    }

    private fun sendText() {
        val text = document?.text ?: return
        send(JsonObject().apply { addProperty("type", "text"); addProperty("text", text) })
    }

    /** Une modification faite sur la surface : écrite dans le document de Rider, en une commande annulable. */
    private fun applyHostText(text: String) {
        val doc = document ?: return
        val change = TextDiff.between(doc.immutableCharSequence, text) ?: return
        if (!doc.isWritable) {
            status.text = "Fichier en lecture seule : la modification n'est pas enregistrée"
            return
        }
        WriteCommandAction.runWriteCommandAction(project, "HDev Designer", "HDev Designer", {
            applyingHostText = true
            try {
                doc.replaceString(change.start, change.endInOld, change.text)
            } finally {
                applyingHostText = false
            }
        })
    }

    /** L'hôte a trouvé le texte du contrôle : zone de saisie posée dessus, sur la surface. */
    private fun showInlineEditor(body: JsonObject) {
        val path = body.get("path") ?: return
        val property = body.str("property") ?: return
        surface.showInlineEditor(
            body.get("x").asDouble, body.get("y").asDouble, body.get("width").asDouble, body.get("height").asDouble,
            body.get("fontSize")?.asDouble ?: 13.0, body.str("value").orEmpty(),
        ) { text ->
            send(JsonObject().apply {
                addProperty("type", "inlineText"); add("path", path); addProperty("property", property); addProperty("value", text)
            })
        }
    }

    private fun openCollection(name: String) {
        collectionDialog?.let { if (it.collection == name) { it.toFront(); return } else it.close(DialogWrapper.OK_EXIT_CODE) }
        val dialog = CollectionEditorDialog(project, state.str("selectionType") ?: "", name, ::send)
        dialog.onClosed = {
            if (collectionDialog === dialog) collectionDialog = null
            send(JsonObject().apply { addProperty("type", "collectionItem"); addProperty("index", -1) })
        }
        collectionDialog = dialog
        dialog.update(state)
        dialog.show()
    }

    private fun applyState(body: JsonObject) {
        state = body
        collectionDialog?.let { if (!it.update(body)) it.close(DialogWrapper.OK_EXIT_CODE) }
        body.getAsJsonObject("reveal")?.let { reveal(it.get("line").asInt, it.get("column").asInt) }
        palette.setArmed(body.str("tool"))
        structure.update(body)
        properties.update(body)
        updateBreadcrumb()
        updateStatus()
    }

    private fun updateBreadcrumb() {
        breadcrumb.removeAll()
        val chain = state.getAsJsonArray("chain") ?: JsonArray()
        if (chain.isEmpty) breadcrumb.add(JBLabel("Aucune sélection").apply { foreground = UIUtil.getContextHelpForeground() })
        chain.forEachIndexed { i, element ->
            val o = element.asJsonObject
            val name = o.str("name").orEmpty()
            if (i == chain.size() - 1) {
                breadcrumb.add(JBLabel(name).apply { foreground = PalettePanel.ACCENT })
            } else {
                breadcrumb.add(ActionLink(name) {
                    send(JsonObject().apply { addProperty("type", "select"); add("path", o.get("path")) })
                })
                breadcrumb.add(JBLabel("›").apply { foreground = UIUtil.getContextHelpForeground() })
            }
        }
        breadcrumb.revalidate()
        breadcrumb.repaint()
    }

    private fun updateStatus() {
        val parts = mutableListOf<String>()
        parseError?.let { parts += it }
        state.str("selectionType")?.let { type ->
            parts += "Sélection : $type" + (state.str("selectionName")?.let { " · $it" } ?: "")
        }
        state.str("geometry")?.let { parts += it }
        state.getAsJsonArray("diagnostics")?.takeIf { !it.isEmpty }?.let { parts += "${it.size()} avertissement(s) : ${it[0].asString}" }
        state.getAsJsonObject("designData")?.let { data ->
            val type = data.str("type")
            when {
                type == null -> {}
                data.get("enabled")?.asBoolean == false -> parts += "Données de conception désactivées"
                data.str("error") != null -> parts += "Données : $type impossible à créer (${data.str("error")})"
                else -> parts += "Données : $type · " + (data.get("bindings")?.asInt ?: 0).let { if (it <= 1) "$it liaison" else "$it liaisons" }
            }
        }
        parts += if (state.get("snap")?.asBoolean != false) "Aimanter : 4 px" else "Aimantation désactivée"
        parts += "Zoom " + Math.round((state.get("zoom")?.asDouble ?: 1.0) * 100) + " %"
        status.text = parts.joinToString("   ·   ")
    }

    // ═══════════════════════════════════════════════════════════════
    // ACTIONS
    // ═══════════════════════════════════════════════════════════════

    private fun toolbarActions() = DefaultActionGroup().apply {
        add(simple("Supprimer", "Supprimer la sélection (Suppr)", AllIcons.General.Remove) { command("delete") })
        add(simple("Dupliquer", "Dupliquer la sélection (Ctrl+D)", AllIcons.Actions.Copy) { command("duplicate") })
        add(object : DumbAwareAction("Modifier le texte", "Saisir le texte du contrôle sur la surface (F2 ou double-clic)", AllIcons.Actions.Edit) {
            override fun actionPerformed(e: AnActionEvent) = send(JsonObject().apply { addProperty("type", "editText") })
            override fun update(e: AnActionEvent) { e.presentation.isEnabled = state.get("canEditText")?.asBoolean == true }
            override fun getActionUpdateThread() = ActionUpdateThread.EDT
        })
        addSeparator()
        add(alignGroup())
        addSeparator()
        add(simple("Zoom arrière", "Zoom arrière (Ctrl+molette)", AllIcons.General.ZoomOut) { command("zoomOut") })
        add(simple("Zoom 100 %", "Revenir à 100 %", AllIcons.General.ActualZoom) { command("zoomReset") })
        add(simple("Zoom avant", "Zoom avant (Ctrl+molette)", AllIcons.General.ZoomIn) { command("zoomIn") })
        addSeparator()
        add(object : DumbAwareToggleAction("Aimanter", "Aimanter positions et tailles sur 4 px (Canvas)", AllIcons.Graph.SnapToGrid) {
            override fun isSelected(e: AnActionEvent) = state.get("snap")?.asBoolean != false
            override fun setSelected(e: AnActionEvent, selected: Boolean) = command("snap", selected)
            override fun getActionUpdateThread() = ActionUpdateThread.EDT
        })
        add(object : DumbAwareToggleAction("Thème sombre", "Prévisualiser la vue en thème sombre", AllIcons.Actions.Preview) {
            override fun isSelected(e: AnActionEvent) = dark
            override fun setSelected(e: AnActionEvent, selected: Boolean) {
                dark = selected
                send(JsonObject().apply { addProperty("type", "theme"); addProperty("dark", selected) })
            }
            override fun getActionUpdateThread() = ActionUpdateThread.EDT
        })
        addSeparator()
        add(dataGroup())
        addSeparator()
        add(simple("Ouvrir dans une fenêtre", "Ouvrir ce fichier dans le designer en fenêtre séparée", AllIcons.Actions.MoveToWindow) {
            FileDocumentManager.getInstance().saveDocument(document ?: return@simple)
            HDevDesignerLauncher.getInstance(project).open(file)
        })
        add(simple("Relancer le designer", "Redémarrer l'hôte du designer (tous les onglets rouvrent leur vue)", AllIcons.Actions.Restart) {
            surface.placeholder = "Démarrage du designer…"
            host.restart()
        })
        add(simple("Réglages", "Réglages du designer HDev", AllIcons.General.Settings) {
            ShowSettingsUtil.getInstance().showSettingsDialog(project, HDevDesignerConfigurable::class.java)
        })
    }

    /** Données de conception : ViewModel de la vue, exemplaire affiché sur la surface. */
    private fun dataGroup() = DefaultActionGroup("Données de conception", true).apply {
        templatePresentation.icon = AllIcons.Nodes.DataTables
        templatePresentation.description = "ViewModel de la vue et données d'exemple affichées sur la surface"
        add(object : DumbAwareAction("ViewModel de la vue…", "Choisir le ViewModel (x:DataType et Design.DataContext)", AllIcons.Nodes.Class) {
            override fun actionPerformed(e: AnActionEvent) = chooseViewModel(e.inputEvent?.component as? JComponent ?: root)
            override fun getActionUpdateThread() = ActionUpdateThread.EDT
        })
        add(object : DumbAwareToggleAction("Afficher les données de conception", "Remplir listes, grilles et textes liés avec un exemplaire du ViewModel", AllIcons.Nodes.DataTables) {
            override fun isSelected(e: AnActionEvent) = state.getAsJsonObject("designData")?.get("enabled")?.asBoolean != false
            override fun setSelected(e: AnActionEvent, selected: Boolean) = command("designData", selected)
            override fun getActionUpdateThread() = ActionUpdateThread.EDT
        })
        add(object : DumbAwareAction("Régénérer les données", "Recréer l'exemplaire du ViewModel (après une recompilation)", AllIcons.Actions.Refresh) {
            override fun actionPerformed(e: AnActionEvent) = command("designData")
            override fun update(e: AnActionEvent) { e.presentation.isEnabled = state.getAsJsonObject("designData")?.str("type") != null }
            override fun getActionUpdateThread() = ActionUpdateThread.EDT
        })
    }

    /** Liste des ViewModels du projet ; le choix écrit x:DataType et Design.DataContext dans la vue. */
    private fun chooseViewModel(anchor: JComponent) {
        val current = state.getAsJsonObject("designData")?.str("fullType")
        val candidates = state.getAsJsonArray("viewModels")?.map { it.asJsonObject } ?: emptyList()
        data class Vm(val id: String, val text: String, val icon: javax.swing.Icon?, val separator: String?)
        val choices = mutableListOf<Vm>()
        if (current != null) choices += Vm("", "Aucun (retirer le ViewModel)", AllIcons.Actions.Close, null)
        candidates.forEachIndexed { i, c ->
            val id = c.str("id") ?: return@forEachIndexed
            choices += Vm(id, (if (id == current) "✓ " else "") + c.str("name") + "   " + c.str("namespace").orEmpty(), AllIcons.Nodes.Class,
                if (i == 0) "ViewModels du projet" else null)
        }
        if (candidates.isEmpty()) {
            com.intellij.openapi.ui.Messages.showInfoMessage(root,
                "Aucun ViewModel trouvé dans les assemblages du projet. Compilez le projet (les classes nommées …ViewModel sont proposées), puis réessayez.",
                "ViewModel de la vue")
            return
        }
        val step = object : BaseListPopupStep<Vm>("ViewModel de la vue", choices) {
            override fun getTextFor(value: Vm) = value.text
            override fun getIconFor(value: Vm) = value.icon
            override fun getSeparatorAbove(value: Vm) = value.separator?.let { ListSeparator(it) }
            override fun isSpeedSearchEnabled() = true
            override fun onChosen(selectedValue: Vm, finalChoice: Boolean): PopupStep<*>? = doFinalStep {
                send(JsonObject().apply {
                    addProperty("type", "command")
                    addProperty("name", "setViewModel")
                    addProperty("value", selectedValue.id)
                })
            }
        }
        JBPopupFactory.getInstance().createListPopup(step).showUnderneathOf(anchor)
    }

    /** Aligner et uniformiser une sélection multiple, sur l'élément principal (le dernier cliqué). */
    private fun alignGroup() = DefaultActionGroup("Aligner", true).apply {
        templatePresentation.icon = GlyphIcon(GlyphIcon.ALIGN_LEFT)
        templatePresentation.description = "Aligner la sélection sur l'élément principal (Canvas)"
        fun multi(text: String, glyph: String, run: () -> Unit) = object : DumbAwareAction(text, null, GlyphIcon(glyph)) {
            override fun actionPerformed(e: AnActionEvent) = run()
            override fun update(e: AnActionEvent) { e.presentation.isEnabled = (state.get("selectionCount")?.asInt ?: 0) >= 2 }
            override fun getActionUpdateThread() = ActionUpdateThread.EDT
        }
        fun align(mode: String) = send(JsonObject().apply { addProperty("type", "command"); addProperty("name", "align"); addProperty("value", mode) })
        fun size(which: String) = send(JsonObject().apply { addProperty("type", "command"); addProperty("name", "sameSize"); addProperty("value", which) })
        add(multi("Aligner à gauche", GlyphIcon.ALIGN_LEFT) { align("Left") })
        add(multi("Centrer horizontalement", GlyphIcon.ALIGN_CENTER_X) { align("CenterX") })
        add(multi("Aligner à droite", GlyphIcon.ALIGN_RIGHT) { align("Right") })
        addSeparator()
        add(multi("Aligner en haut", GlyphIcon.ALIGN_TOP) { align("Top") })
        add(multi("Centrer verticalement", GlyphIcon.ALIGN_CENTER_Y) { align("CenterY") })
        add(multi("Aligner en bas", GlyphIcon.ALIGN_BOTTOM) { align("Bottom") })
        addSeparator()
        add(multi("Même largeur", GlyphIcon.SAME_WIDTH) { size("width") })
        add(multi("Même hauteur", GlyphIcon.SAME_HEIGHT) { size("height") })
        add(multi("Même taille", GlyphIcon.SAME_SIZE) { size("both") })
        addSeparator()
        add(object : DumbAwareAction("Tout sélectionner", "Sélectionner les contrôles du même conteneur (Ctrl+A)", AllIcons.Actions.Selectall) {
            override fun actionPerformed(e: AnActionEvent) = command("selectAll")
            override fun getActionUpdateThread() = ActionUpdateThread.EDT
        })
    }

    private fun simple(text: String, description: String, icon: javax.swing.Icon, run: () -> Unit) =
        object : DumbAwareAction(text, description, icon) {
            override fun actionPerformed(e: AnActionEvent) = run()
            override fun getActionUpdateThread() = ActionUpdateThread.EDT
        }

    /**
     * Suppr, Ctrl+D, Ctrl+A, F2 et Échap sur la surface : prioritaires sur les actions de Rider du
     * même raccourci, sauf pendant la saisie d'un texte sur place (la touche va au champ).
     */
    private fun installShortcuts() {
        fun bind(stroke: KeyStroke, run: () -> Unit) =
            object : DumbAwareAction() {
                override fun actionPerformed(e: AnActionEvent) = run()
                override fun update(e: AnActionEvent) { e.presentation.isEnabled = !surface.isEditingText }
                override fun getActionUpdateThread() = ActionUpdateThread.EDT
            }.registerCustomShortcutSet(CustomShortcutSet(KeyboardShortcut(stroke, null)), surface, this)
        bind(KeyStroke.getKeyStroke(KeyEvent.VK_DELETE, 0)) { command("delete") }
        bind(KeyStroke.getKeyStroke(KeyEvent.VK_BACK_SPACE, 0)) { command("delete") }
        bind(KeyStroke.getKeyStroke(KeyEvent.VK_D, InputEvent.CTRL_DOWN_MASK)) { command("duplicate") }
        bind(KeyStroke.getKeyStroke(KeyEvent.VK_ESCAPE, 0)) { command("escape") }
        bind(KeyStroke.getKeyStroke(KeyEvent.VK_A, InputEvent.CTRL_DOWN_MASK)) { command("selectAll") }
        bind(KeyStroke.getKeyStroke(KeyEvent.VK_F2, 0)) { send(JsonObject().apply { addProperty("type", "editText") }) }
    }

    // ═══════════════════════════════════════════════════════════════
    // FILE EDITOR
    // ═══════════════════════════════════════════════════════════════

    override fun getComponent(): JComponent = root
    override fun getPreferredFocusedComponent(): JComponent = surface
    override fun getName(): String = "HDev Designer"
    override fun setState(state: FileEditorState) {}
    override fun isModified(): Boolean = false
    override fun isValid(): Boolean = file.isValid
    override fun addPropertyChangeListener(listener: PropertyChangeListener) {}
    override fun removePropertyChangeListener(listener: PropertyChangeListener) {}
    override fun getFile(): VirtualFile = file
    override fun dispose() {
        collectionDialog?.close(DialogWrapper.CANCEL_EXIT_CODE)
        collectionDialog = null
        if (session != 0) host.detach(session)
        session = 0
        connected = false
    }
}
