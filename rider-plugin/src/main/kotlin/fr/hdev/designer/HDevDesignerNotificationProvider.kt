package fr.hdev.designer

import com.intellij.openapi.fileEditor.FileEditor
import com.intellij.openapi.project.DumbAware
import com.intellij.openapi.project.Project
import com.intellij.openapi.vfs.VirtualFile
import com.intellij.ui.EditorNotificationPanel
import com.intellij.ui.EditorNotificationProvider
import com.intellij.ui.EditorNotifications
import java.util.function.Function
import javax.swing.JComponent

/** Bandeau en tête des fichiers .axaml : « Ouvrir dans le designer HDev ». */
class HDevDesignerNotificationProvider : EditorNotificationProvider, DumbAware {

    override fun collectNotificationData(project: Project, file: VirtualFile): Function<in FileEditor, out JComponent?>? {
        if (!file.name.endsWith(".axaml", ignoreCase = true)) return null
        val options = HDevDesignerSettings.getInstance().state
        // Le designer est déjà dans l'onglet du fichier : pas besoin de bandeau
        if (options.embedEditor || !options.showBanner) return null
        val head = runCatching { String(file.contentsToByteArray().take(4096).toByteArray(), Charsets.UTF_8) }.getOrDefault("")
        if (!HostCommand.isViewContent(head)) return null
        return Function { editor ->
            EditorNotificationPanel(editor, EditorNotificationPanel.Status.Info).apply {
                text = HDevDesignerBundle.message("banner.text")
                icon(HDevDesignerIcons.Designer)
                createActionLabel(HDevDesignerBundle.message("banner.open")) {
                    HDevDesignerLauncher.getInstance(project).open(file)
                }
                createActionLabel(HDevDesignerBundle.message("banner.hide")) {
                    HDevDesignerSettings.getInstance().state.showBanner = false
                    EditorNotifications.getInstance(project).updateAllNotifications()
                }
            }
        }
    }
}
