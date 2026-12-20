package fr.hdev.designer

import com.intellij.openapi.fileChooser.FileChooserDescriptorFactory
import com.intellij.openapi.options.BoundConfigurable
import com.intellij.openapi.ui.DialogPanel
import com.intellij.ui.dsl.builder.AlignX
import com.intellij.ui.dsl.builder.bindSelected
import com.intellij.ui.dsl.builder.bindText
import com.intellij.ui.dsl.builder.panel

/** Réglages › Outils › HDev Designer. */
class HDevDesignerConfigurable : BoundConfigurable("HDev Designer") {

    private val options get() = HDevDesignerSettings.getInstance().state

    override fun createPanel(): DialogPanel = panel {
        row(HDevDesignerBundle.message("settings.command")) {
            textFieldWithBrowseButton(FileChooserDescriptorFactory.singleFile().withTitle("HDev Designer"))
                .bindText({ options.command ?: HostCommand.DEFAULT_COMMAND }, { options.command = it })
                .align(AlignX.FILL)
                .comment(HDevDesignerBundle.message("settings.command.comment"))
        }
        row(HDevDesignerBundle.message("settings.args")) {
            textField()
                .bindText({ options.extraArguments.orEmpty() }, { options.extraArguments = it })
                .align(AlignX.FILL)
                .comment(HDevDesignerBundle.message("settings.args.comment"))
        }
        row {
            checkBox(HDevDesignerBundle.message("settings.embed"))
                .bindSelected({ options.embedEditor }, { options.embedEditor = it })
                .comment(HDevDesignerBundle.message("settings.embed.comment"))
        }
        row {
            checkBox(HDevDesignerBundle.message("settings.followTheme"))
                .bindSelected({ options.followIdeTheme }, { options.followIdeTheme = it })
        }
        row {
            checkBox(HDevDesignerBundle.message("settings.banner"))
                .bindSelected({ options.showBanner }, { options.showBanner = it })
        }
    }
}
