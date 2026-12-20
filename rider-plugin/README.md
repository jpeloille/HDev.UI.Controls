# HDev Designer — plugin Rider

Ouvre les vues `.axaml` dans le designer visuel HDev (`hdev-designer`) et recharge le fichier
quand le designer enregistre. Documentation complète : [`../HDev.UI.Designer/README.md`](../HDev.UI.Designer/README.md).

```sh
./gradlew buildPlugin   # → build/distributions/hdev-designer-rider-<version>.zip
./gradlew test
./gradlew runIde        # Rider de bac à sable avec le plugin
```

- Cible : **Rider 2026.3+** (build 263), compilé contre Rider 2026.3.1, JDK 25.
- Réglages : *Settings › Tools › HDev Designer* (commande, arguments, thème, bandeau).
- `HostCommand.kt` est pur (testé) ; `HDevDesignerLauncher.kt` gère un processus par fichier.
