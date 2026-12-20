package fr.hdev.designer.embed

import com.google.gson.JsonObject
import com.intellij.execution.configurations.GeneralCommandLine
import com.intellij.openapi.Disposable
import com.intellij.openapi.application.ApplicationManager
import com.intellij.openapi.diagnostic.thisLogger
import com.intellij.openapi.util.SystemInfo
import fr.hdev.designer.HDevDesignerSettings
import fr.hdev.designer.HostCommand
import java.io.BufferedInputStream
import java.io.BufferedOutputStream
import java.io.DataInputStream
import java.io.DataOutputStream
import java.io.File
import java.io.IOException
import java.net.InetAddress
import java.net.ServerSocket
import java.net.Socket
import java.net.SocketTimeoutException
import java.nio.charset.StandardCharsets

/**
 * La liaison avec un hôte `hdev-designer --embed` : le plugin ouvre une socket locale
 * (127.0.0.1, port libre), lance l'hôte qui s'y connecte, puis les messages circulent
 * dans les deux sens. Les messages reçus sont remis au [listener] sur le fil Swing ;
 * les bandes d'image, elles, sur le fil de lecture (elles sont copiées dans l'image
 * de la surface sous verrou, puis la surface est redessinée).
 */
class DesignerConnection(private val listener: Listener, private val workDirectory: String?) : Disposable {

    interface Listener {
        /** Socket établie : envoyer « open ». Fil Swing. */
        fun connected()
        /** Message JSON de l'hôte. Fil Swing. */
        fun message(message: HostMessage.Json)
        /** Bande d'image. Fil de lecture. */
        fun frame(frame: HostMessage.Frame)
        /** L'hôte n'a pas pu démarrer ou s'est arrêté ; [detail] pour l'utilisateur. Fil Swing. */
        fun failed(detail: String)
    }

    @Volatile private var disposed = false
    private var server: ServerSocket? = null
    private var socket: Socket? = null
    private var process: Process? = null
    private var output: DataOutputStream? = null
    private val stderr = StringBuffer()

    fun start() {
        val settings = HDevDesignerSettings.getInstance().state
        val server = ServerSocket(0, 1, InetAddress.getLoopbackAddress()).also { this.server = it }
        val command = HostCommand.buildEmbed(
            command = settings.command,
            port = server.localPort,
            findInPath = { name -> HostCommand.findInPath(name, System.getenv("PATH"), SystemInfo.isWindows) { File(it).canExecute() } },
            exists = { File(it).isFile },
            home = System.getProperty("user.home"),
            isWindows = SystemInfo.isWindows,
        )
        if (command == null) {
            server.close()
            fail(NOT_FOUND)
            return
        }
        ApplicationManager.getApplication().executeOnPooledThread { run(server, command) }
    }

    private fun run(server: ServerSocket, command: List<String>) {
        try {
            val process = GeneralCommandLine(command)
                .withWorkDirectory(workDirectory)
                .withCharset(StandardCharsets.UTF_8)
                .withParentEnvironmentType(GeneralCommandLine.ParentEnvironmentType.CONSOLE)
                .createProcess()
            this.process = process
            drain(process)

            server.soTimeout = 30_000
            val socket = try {
                server.accept()
            } catch (e: SocketTimeoutException) {
                fail("L'hôte du designer ne répond pas.\n" + stderr.toString().takeLast(600))
                return
            } finally {
                server.close()
            }
            this.socket = socket
            socket.tcpNoDelay = true
            output = DataOutputStream(BufferedOutputStream(socket.getOutputStream(), 1 shl 16))
            val input = DataInputStream(BufferedInputStream(socket.getInputStream(), 1 shl 20))
            onEdt { listener.connected() }

            while (!disposed) {
                when (val message = EmbedWire.read(input) ?: break) {
                    is HostMessage.Json -> onEdt { listener.message(message) }
                    is HostMessage.Frame -> listener.frame(message)
                }
            }
            if (!disposed) fail("Le designer s'est arrêté.\n" + stderr.toString().takeLast(600))
        } catch (e: IOException) {
            if (!disposed) {
                thisLogger().info("HDev Designer : liaison interrompue", e)
                fail("Le designer s'est arrêté : ${e.message}\n" + stderr.toString().takeLast(600))
            }
        } catch (e: Exception) {
            if (!disposed) {
                thisLogger().warn("HDev Designer : erreur de liaison", e)
                fail("Erreur du designer : ${e.message}")
            }
        }
    }

    /** La sortie d'erreur de l'hôte est gardée (pour le message d'échec) et la sortie standard ignorée. */
    private fun drain(process: Process) {
        ApplicationManager.getApplication().executeOnPooledThread {
            process.errorStream.bufferedReader().forEachLine {
                if (stderr.length < 20_000) stderr.append(it).append('\n')
            }
        }
        ApplicationManager.getApplication().executeOnPooledThread {
            process.inputStream.bufferedReader().forEachLine { }
        }
    }

    /** Envoie un message à l'hôte (sans effet tant que la liaison n'est pas établie). */
    fun send(message: JsonObject) {
        val out = output ?: return
        try {
            EmbedWire.writeJson(out, message)
        } catch (e: IOException) {
            thisLogger().info("HDev Designer : message non transmis", e)
        }
    }

    fun send(type: String, build: JsonObject.() -> Unit = {}) = send(JsonObject().apply { addProperty("type", type); build() })

    val isConnected: Boolean get() = output != null && !disposed

    private fun fail(detail: String) = onEdt { if (!disposed) listener.failed(detail) }

    private fun onEdt(action: () -> Unit) = ApplicationManager.getApplication().invokeLater {
        if (!disposed) action()
    }

    override fun dispose() {
        disposed = true
        runCatching { server?.close() }
        runCatching { socket?.close() }
        process?.let { p ->
            // La fermeture de la socket arrête l'hôte ; on ne le laisse pas traîner au-delà
            ApplicationManager.getApplication().executeOnPooledThread {
                if (!p.waitFor(3, java.util.concurrent.TimeUnit.SECONDS)) p.destroyForcibly()
            }
        }
    }

    companion object {
        const val NOT_FOUND = "not-found"
    }
}
