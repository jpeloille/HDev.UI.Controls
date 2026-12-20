package fr.hdev.designer

import com.intellij.openapi.components.BaseState
import com.intellij.openapi.components.SimplePersistentStateComponent
import com.intellij.openapi.components.State
import com.intellij.openapi.components.Storage
import com.intellij.openapi.components.service

/** Réglages du plugin (niveau application) : comment lancer le designer. */
@State(name = "HDevDesignerSettings", storages = [Storage("hdevDesigner.xml")])
class HDevDesignerSettings : SimplePersistentStateComponent<HDevDesignerSettings.Options>(Options()) {

    class Options : BaseState() {
        /** « hdev-designer » (outil .NET global), un exécutable, ou le chemin de hdev-designer.dll. */
        var command by string(HostCommand.DEFAULT_COMMAND)
        var extraArguments by string("")
        var followIdeTheme by property(true)
        var showBanner by property(true)
        /** Le designer s'ouvre dans l'onglet du fichier .axaml (sinon : fenêtre séparée seulement). */
        var embedEditor by property(true)
    }

    companion object {
        fun getInstance(): HDevDesignerSettings = service()
    }
}
