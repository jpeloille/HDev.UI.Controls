package fr.hdev.designer.embed

import com.intellij.openapi.fileEditor.FileEditor
import com.intellij.openapi.fileEditor.FileEditorPolicy
import com.intellij.openapi.fileEditor.FileEditorProvider
import com.intellij.openapi.fileEditor.TextEditor
import com.intellij.openapi.fileEditor.TextEditorWithPreview
import com.intellij.openapi.fileEditor.impl.text.TextEditorProvider
import com.intellij.openapi.project.DumbAware
import com.intellij.openapi.project.Project
import com.intellij.openapi.vfs.VirtualFile
import fr.hdev.designer.HDevDesignerSettings
import fr.hdev.designer.HostCommand

/**
 * Les vues .axaml (Window, UserControl…) s'ouvrent dans un éditeur double : le texte de
 * Rider et le designer HDev, avec les boutons Texte / Partagé / Design de Rider en haut
 * à droite. App.axaml, les styles et les dictionnaires de ressources gardent l'éditeur
 * de texte seul.
 */
class DesignEditorProvider : FileEditorProvider, DumbAware {

    override fun accept(project: Project, file: VirtualFile): Boolean {
        if (!file.isInLocalFileSystem || !file.name.endsWith(".axaml", ignoreCase = true)) return false
        if (!HDevDesignerSettings.getInstance().state.embedEditor) return false
        val head = runCatching { String(file.contentsToByteArray().take(4096).toByteArray(), Charsets.UTF_8) }.getOrDefault("")
        return HostCommand.isViewContent(head)
    }

    override fun createEditor(project: Project, file: VirtualFile): FileEditor {
        val text = TextEditorProvider.getInstance().createEditor(project, file) as TextEditor
        val design = DesignEditor(project, file)
        design.linkTextEditor(text.editor)
        return TextEditorWithPreview(text, design, "HDev Designer", TextEditorWithPreview.Layout.SHOW_PREVIEW, false)
    }

    override fun getEditorTypeId(): String = "hdev-designer"

    override fun getPolicy(): FileEditorPolicy = FileEditorPolicy.HIDE_DEFAULT_EDITOR
}
