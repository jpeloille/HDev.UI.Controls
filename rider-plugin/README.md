# HDev Designer — plugin Rider

Ouvre les vues `.axaml` dans le designer visuel HDev, **dans l'onglet de l'éditeur** (palette,
structure, propriétés en panneaux natifs ; surface rendue par `hdev-designer --embed`), ou dans
la fenêtre séparée de `hdev-designer`. Documentation complète : [`../HDev.UI.Designer/README.md`](../HDev.UI.Designer/README.md).

```sh
./gradlew buildPlugin   # → build/distributions/hdev-designer-rider-<version>.zip
./gradlew test
./gradlew runIde        # Rider de bac à sable avec le plugin
```

- Cible : **Rider 2026.3+** (build 263), compilé contre Rider 2026.3.1, JDK 25.
- Réglages : *Settings › Tools › HDev Designer* (commande, arguments, thème, bandeau).
- `HostCommand.kt` est pur (testé) ; `HDevDesignerLauncher.kt` gère la fenêtre séparée.
- `embed/` : `DesignEditorProvider` (onglet *HDev Designer* + texte), `DesignEditor`,
  `DesignerHostService` (un hôte par solution, une session par onglet),
  `DesignerConnection` (socket + processus), `SurfacePanel`, `PalettePanel`, `StructurePanel`,
  `PropertiesPanel` (dont le sélecteur de liaison), `CollectionEditorDialog` (collections), `GlyphIcon` (icônes d'alignement, maillon de liaison), `EmbedWire` (trames, diff de texte), `SvgPath` (pictogrammes).
- `./gradlew runIde -PrunIdeProject=/chemin` ouvre un projet dans le Rider de bac à sable.
