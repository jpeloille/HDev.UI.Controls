package fr.hdev.designer.embed

import com.google.gson.JsonObject
import com.intellij.openapi.Disposable
import com.intellij.openapi.components.Service
import com.intellij.openapi.components.service
import com.intellij.openapi.project.Project
import com.intellij.openapi.util.Disposer
import com.intellij.util.Alarm
import java.util.concurrent.ConcurrentHashMap

/**
 * Un seul hôte `hdev-designer --embed` pour toute la solution : chaque onglet .axaml
 * ouvert en mode designer est une session de cet hôte. Le premier onglet le démarre ;
 * quand le dernier se ferme, il est arrêté après une minute (rouvrir une vue juste après
 * reste instantané). Si l'hôte tombe, tous les onglets l'affichent ; le prochain onglet
 * ouvert, ou le bouton « Relancer », le redémarre et chaque onglet rouvre sa vue.
 */
@Service(Service.Level.PROJECT)
class DesignerHostService(private val project: Project) : Disposable, DesignerConnection.Listener {

    /** Un onglet : mêmes appels que [DesignerConnection.Listener], pour sa seule session. */
    interface Client {
        fun connected()
        fun message(message: HostMessage.Json)
        fun frame(frame: HostMessage.Frame)
        fun failed(detail: String)
    }

    private val clients = ConcurrentHashMap<Int, Client>()
    private var nextId = 1
    private var connection: DesignerConnection? = null
    private var connected = false
    private val idleAlarm = Alarm(Alarm.ThreadToUse.SWING_THREAD, this)

    /** Nombre d'onglets servis (diagnostic). */
    val sessionCount: Int get() = clients.size

    /** Inscrit un onglet ; démarre l'hôte au besoin. Renvoie le numéro de session. Fil Swing. */
    fun attach(client: Client): Int {
        idleAlarm.cancelAllRequests()
        val id = nextId++
        clients[id] = client
        when {
            connection == null -> start()
            connected -> client.connected()
        }
        return id
    }

    /** L'onglet se ferme : sa session est fermée dans l'hôte. Fil Swing. */
    fun detach(id: Int) {
        clients.remove(id) ?: return
        if (connected) connection?.send("close") { addProperty("session", id) }
        if (clients.isEmpty()) idleAlarm.addRequest({ if (clients.isEmpty()) stop() }, IDLE_MS)
    }

    fun send(id: Int, message: JsonObject) {
        if (!connected) return
        message.addProperty("session", id)
        connection?.send(message)
    }

    /** Arrête l'hôte et en relance un : chaque onglet rouvre sa vue. Fil Swing. */
    fun restart() {
        stop()
        if (clients.isNotEmpty()) start()
    }

    private fun start() {
        val c = DesignerConnection(this, project.basePath)
        connection = c
        Disposer.register(this, c)
        c.start()
    }

    private fun stop() {
        connection?.let(Disposer::dispose)
        connection = null
        connected = false
    }

    // Rappels de la liaison : la session de chaque message dit à quel onglet il revient

    override fun connected() {
        connected = true
        clients.values.forEach { it.connected() }
    }

    override fun message(message: HostMessage.Json) {
        val id = message.body.get("session")?.takeIf { it.isJsonPrimitive }?.asInt ?: return
        clients[id]?.message(message)
    }

    override fun frame(frame: HostMessage.Frame) {
        clients[frame.session]?.frame(frame)
    }

    override fun failed(detail: String) {
        stop()
        clients.values.forEach { it.failed(detail) }
    }

    override fun dispose() {
        clients.clear()
        connected = false
        connection = null
    }

    companion object {
        private const val IDLE_MS = 60_000

        fun getInstance(project: Project): DesignerHostService = project.service()
    }
}
