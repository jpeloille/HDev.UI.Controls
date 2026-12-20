package fr.hdev.designer

import com.intellij.execution.configurations.GeneralCommandLine
import com.intellij.execution.process.OSProcessHandler
import com.intellij.execution.process.ProcessEvent
import com.intellij.execution.process.ProcessListener
import com.intellij.execution.process.ProcessOutputTypes
import com.intellij.notification.NotificationAction
import com.intellij.notification.NotificationGroupManager
import com.intellij.notification.NotificationType
import com.intellij.openapi.Disposable
import com.intellij.openapi.application.ApplicationManager
import com.intellij.openapi.components.Service
import com.intellij.openapi.components.service
import com.intellij.openapi.diagnostic.thisLogger
import com.intellij.openapi.fileEditor.FileDocumentManager
import com.intellij.openapi.options.ShowSettingsUtil
import com.intellij.openapi.project.Project
import com.intellij.openapi.util.Key
import com.intellij.openapi.util.SystemInfo
import com.intellij.openapi.vfs.LocalFileSystem
import com.intellij.openapi.vfs.VfsUtil
import com.intellij.openapi.vfs.VirtualFile
import com.intellij.ui.JBColor
import com.intellij.util.execution.ParametersListUtil
import java.io.File
import java.nio.charset.StandardCharsets
import java.util.concurrent.ConcurrentHashMap

/**
 * Lance un hôte de designer par fichier et dialogue avec lui :
 * - l'hôte annonce « hdev-designer:saved chemin » → le fichier est rafraîchi dans Rider ;
 * - relancer la commande sur un fichier déjà ouvert ramène sa fenêtre au premier plan (« activate ») ;
 * - à la fermeture du projet, les hôtes reçoivent « quit » (ils demandent s'il faut enregistrer).
 */
@Service(Service.Level.PROJECT)
class HDevDesignerLauncher(private val project: Project) : Disposable {

    private val running = ConcurrentHashMap<String, OSProcessHandler>()

    fun open(file: VirtualFile) {
        val path = file.path
        running[path]?.let { handler ->
            if (!handler.isProcessTerminated) {
                send(handler, "activate")
                return
            }
        }

        // Le designer lit le fichier sur disque : ce qui est tapé dans Rider doit y être
        FileDocumentManager.getInstance().getDocument(file)?.let { FileDocumentManager.getInstance().saveDocument(it) }

        val settings = HDevDesignerSettings.getInstance().state
        val commandLine = HostCommand.build(
            command = settings.command,
            extraArguments = ParametersListUtil.parse(settings.extraArguments.orEmpty()),
            file = path,
            dark = settings.followIdeTheme && !JBColor.isBright(),
            findInPath = { name -> HostCommand.findInPath(name, System.getenv("PATH"), SystemInfo.isWindows) { File(it).canExecute() } },
            exists = { File(it).isFile },
            home = System.getProperty("user.home"),
            isWindows = SystemInfo.isWindows,
        )
        if (commandLine == null) {
            notify(HDevDesignerBundle.message("notify.notFound", settings.command ?: HostCommand.DEFAULT_COMMAND), withSettings = true)
            return
        }

        try {
            val handler = OSProcessHandler(
                GeneralCommandLine(commandLine)
                    .withWorkDirectory(file.parent?.path)
                    .withCharset(StandardCharsets.UTF_8)
                    .withParentEnvironmentType(GeneralCommandLine.ParentEnvironmentType.CONSOLE)
            )
            handler.addProcessListener(Listener(path))
            running[path] = handler
            handler.startNotify()
        } catch (e: Exception) {
            thisLogger().warn("HDev Designer : lancement impossible", e)
            notify(HDevDesignerBundle.message("notify.failed", e.message ?: e.javaClass.simpleName), withSettings = true)
        }
    }

    private inner class Listener(private val path: String) : ProcessListener {
        private val errors = StringBuilder()

        override fun onTextAvailable(event: ProcessEvent, outputType: Key<*>) {
            if (outputType == ProcessOutputTypes.STDERR) {
                if (errors.length < 4000) errors.append(event.text)
                return
            }
            if (outputType != ProcessOutputTypes.STDOUT) return
            event.text.lineSequence().forEach { line ->
                val (verb, argument) = HostCommand.parseMessage(line) ?: return@forEach
                if (verb == "saved") refresh(argument.ifEmpty { path })
            }
        }

        override fun processTerminated(event: ProcessEvent) {
            running.remove(path)
            refresh(path)
            if (event.exitCode != 0 && !project.isDisposed) {
                val detail = errors.toString().trim().takeLast(600)
                notify(HDevDesignerBundle.message("notify.exited", event.exitCode, if (detail.isEmpty()) "" else "\n$detail"), withSettings = false)
            }
        }
    }

    /** Fichier écrit par le designer : Rider le relit (un document non modifié est rechargé automatiquement). */
    private fun refresh(path: String) {
        ApplicationManager.getApplication().invokeLater {
            if (project.isDisposed) return@invokeLater
            LocalFileSystem.getInstance().refreshAndFindFileByPath(path)?.let { VfsUtil.markDirtyAndRefresh(false, false, false, it) }
        }
    }

    private fun send(handler: OSProcessHandler, command: String) {
        try {
            val input = handler.processInput
            input.write("$command\n".toByteArray(StandardCharsets.UTF_8))
            input.flush()
        } catch (e: Exception) {
            thisLogger().info("HDev Designer : commande « $command » non transmise", e)
        }
    }

    private fun notify(content: String, withSettings: Boolean) {
        val notification = NotificationGroupManager.getInstance()
            .getNotificationGroup("HDev Designer")
            .createNotification(HDevDesignerBundle.message("notify.title"), content, NotificationType.WARNING)
        if (withSettings) {
            notification.addAction(NotificationAction.createSimpleExpiring(HDevDesignerBundle.message("notify.settings")) {
                ShowSettingsUtil.getInstance().showSettingsDialog(project, HDevDesignerConfigurable::class.java)
            })
        }
        notification.notify(project)
    }

    override fun dispose() {
        running.values.forEach { send(it, "quit") }
        running.clear()
    }

    companion object {
        fun getInstance(project: Project): HDevDesignerLauncher = project.service()
    }
}
