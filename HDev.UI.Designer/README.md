# HDev Designer — designer visuel de vues

Concevoir une vue Avalonia (`.axaml`) à la souris, avec les contrôles HDev, comme dans les
designers DevExpress : **boîte à outils** en tuiles à gauche, **surface** au centre (avec
l'onglet du fichier, le zoom, le XAML à côté si on veut, et le fil d'Ariane de la sélection),
**structure** et **inspecteur de propriétés** à droite.

Depuis la v0.3, le designer s'ouvre **dans l'onglet du `.axaml` de Rider** : palette, structure
et propriétés sont des panneaux Rider natifs, et seule la surface est dessinée par l'hôte
Avalonia (`hdev-designer --embed`), qui la transmet image par image. Le texte reste celui de
l'éditeur Rider : Ctrl+Z de Rider annule aussi les modifications faites à la souris. L'ancienne
fenêtre séparée reste disponible (bouton *Ouvrir dans une fenêtre*, ou réglage décoché).

Depuis la v0.4 : un seul hôte sert tous les onglets de la solution (arrêté une minute après
la fermeture du dernier), l'image est rendue en pixels de l'écran (nette en HiDPI), et la
surface est reliée au texte : sélectionner un contrôle place le curseur sur sa balise,
déplacer le curseur dans le texte (vue *Partagé* de Rider) sélectionne le contrôle.

Depuis la v0.5 :

- **Texte sur place** : double-clic (ou F2) sur un bouton, un libellé, un texte… une zone de
  saisie s'ouvre dessus ; Entrée écrit `Text`, `Content`, `Label`, `Header`, `Title` ou le texte
  entre les balises, Échap annule.
- **Sélection multiple** : Ctrl+clic, cadre tracé sur le fond (ou avec Maj), Ctrl+A pour les
  voisins, ou Ctrl+clic dans la structure. Supprimer, dupliquer, décaler et glisser (dans un
  Canvas) agissent sur tous ; une propriété saisie s'applique à tous ceux qui l'ont ; menu
  *Aligner* (gauche, centre, droite, haut, milieu, bas, même largeur, hauteur ou taille) sur
  l'élément principal, le dernier cliqué.
- **Éditeurs de collections** : sous l'en-tête des propriétés, « Items (3)… » ou
  « Columns (5)… » ouvre la liste des onglets d'un `HDevTabControl`, des items d'un
  `HDevComboBox` (`<x:String>`), des colonnes d'une `HDevDataGrid`… : ajouter (avec choix du
  type), retirer, monter, descendre, et propriétés de chaque élément. Les collections sont
  trouvées par réflexion (`Model/CollectionCatalog.cs`), écrites en élément de propriété
  (`<hdev:HDevTabControl.Items>`) et dessinées sur la surface.
- **Contrôles du projet** : les UserControls et contrôles publics de l'application rejoignent
  la boîte à outils (rubrique « Projet · Nom »), lus dans la dernière compilation (`bin/`) ; il
  faut donc avoir compilé au moins une fois. La vue ouverte ne se propose pas à elle-même.

Depuis la v0.6 :

- **Données de conception** : le ViewModel de la vue est lu dans `<Design.DataContext>`, dans
  `d:DataContext="{d:DesignInstance vm:X}"` ou dans `x:DataType`. Le designer en crée un
  exemplaire (constructeur sans paramètre ; ses propres données d'exemple sont gardées) et
  remplit ce qui reste vide : noms, e-mails, villes, nombres, dates, et **5 éléments** dans
  chaque collection vide. Les liaisons simples (`{Binding Chemin}`, `{CompiledBinding …}`)
  sont appliquées sur la surface : listes et grilles apparaissent remplies, les textes liés
  montrent une valeur. Rien n'est écrit dans le fichier. Bouton *Données de conception* de la
  barre d'outils : afficher ou non, régénérer (après une recompilation), choisir le ViewModel.
- **Sélecteur de liaison** : chaque propriété a un bouton « maillon » qui liste les propriétés
  du ViewModel (un niveau de sous-propriétés compris), celles du bon genre en premier
  (collections pour `ItemsSource`, commandes pour `Command`, valeurs sinon) ; le choix écrit
  `{Binding Chemin}`. Une propriété liée a son nom en orange ; le maillon permet de retirer la
  liaison ou de saisir un chemin. `ItemsSource`, `SelectedItem`, `Command`… apparaissent dans
  une rubrique *Données*. Sans ViewModel, le maillon propose d'en choisir un parmi les classes
  `…ViewModel` du projet compilé : le designer écrit `x:DataType` et `<Design.DataContext>`.

![Designer](../docs/designer/designer-clair.png)

| Thème sombre | Mode *Partagé* (surface et XAML synchronisés) |
|---|---|
| ![Sombre](../docs/designer/designer-sombre.png) | ![Partagé](../docs/designer/designer-partage.png) |

## Installer

1. **L'hôte** (outil .NET global, commande `hdev-designer`) :

   ```sh
   dotnet pack HDev.UI.Designer.Host -c Release -o ./artifacts/nupkg
   dotnet tool install -g HDev.UI.Designer.Host --add-source ./artifacts/nupkg
   ```

2. **Le plugin Rider** (Rider 2026.3 ou plus récent) :

   ```sh
   cd rider-plugin && ./gradlew buildPlugin     # JDK 25 requis
   ```

   puis *Settings › Plugins › ⚙ › Install Plugin from Disk…* →
   `rider-plugin/build/distributions/hdev-designer-rider-0.6.0.zip`.

   Si `hdev-designer` n'est pas dans le PATH (ni dans `~/.dotnet/tools`), indiquer la commande
   dans *Settings › Tools › HDev Designer* : un exécutable, ou le chemin de `hdev-designer.dll`
   (lancé avec `dotnet`).

## Utiliser

Sur un fichier `.axaml` : bandeau en haut de l'éditeur, clic droit (éditeur, onglet, vue
Projet), ou menu *Tools* → *Ouvrir dans le designer HDev* (sans raccourci par défaut : à associer dans Keymap si besoin).

| Geste | Effet |
|---|---|
| Clic sur un contrôle | Sélection (aussi par l'arbre *Structure*) |
| Glisser | Déplacer : dans un Canvas, au pixel (aimanté 4 px) ; dans un StackPanel/WrapPanel/DockPanel, réordonner ; dans une Grid, choisir la cellule ; vers un autre conteneur, re-parenter |
| Poignées | Redimensionner (Width/Height, et Canvas.Left/Top par les bords gauche/haut) |
| Glisser une tuile de la boîte à outils sur la surface | Poser le contrôle où il tombe ; une étiquette dit où (« StackPanel, position 3 », « Grid, ligne 1, colonne 0 ») |
| Clic sur une tuile, puis clic ou tracé sur la surface | Poser le contrôle (tracé = taille, dans un Canvas) ; le point de dépôt suit la souris ; Maj garde l'outil |
| Double-clic sur une tuile | Insérer dans le conteneur sélectionné |
| Recherche de la boîte à outils | Filtrer par nom affiché ou par type (`HDevSpin`) ; clic sur une rubrique : la replier |
| Fil d'Ariane sous la surface | Cliquer un maillon sélectionne ce conteneur |
| Ctrl+molette · − / % / + | Zoom de 25 à 400 % (clic sur le pourcentage : 100 %) |
| Suppr · Ctrl+D · flèches (Maj ×10) · Échap | Supprimer · dupliquer · décaler dans un Canvas · remonter au parent / lâcher l'outil |
| Ctrl+Z · Ctrl+Y · Ctrl+S | Annuler · rétablir · enregistrer (Rider recharge le fichier) |
| *Design* · *Partagé* · *XAML* | Surface seule ; surface et XAML l'un sous l'autre (le XAML suit la surface, et ce qu'on y tape est appliqué après 0,6 s de pause s'il est valide) ; XAML seul. On ne quitte pas le XAML tant qu'il est invalide |
| Bouton *Sombre* | Prévisualiser la vue en thème sombre |

L'inspecteur range les propriétés par rubrique (*Propriétés* du contrôle, *Disposition*,
*Apparence*, *Comportement*) et propose les propriétés attachées du parent (`Grid.Row`,
`Canvas.Left`, `DockPanel.Dock`). Une propriété posée est en gras avec un **×** pour la retirer ;
une propriété non posée montre sa valeur effective en filigrane ; une saisie invalide passe le
champ en erreur et n'écrit rien. La pastille *Définies* ne garde que les propriétés écrites
dans le fichier.

Les modifications faites dans Rider pendant que le designer est ouvert sont reprises
automatiquement (si le designer n'a rien de non enregistré).

## Principes

- **Les vrais contrôles.** La surface instancie `HDevButton`, `Grid`… et non une imitation :
  le rendu est celui de l'application, au pixel. Les contrôles ne reçoivent pas la souris
  (un bouton se sélectionne, il ne se clique pas).
- **Le fichier est la vérité, et il reste propre.** Le document est l'arbre XML du fichier ;
  `XamlSource` retient le texte brut de chaque balise, si bien qu'un fichier ouvert puis
  enregistré est **identique octet pour octet**, et qu'une modification ne touche que
  l'attribut concerné (alignement multi-lignes, guillemets, commentaires, fins de ligne CRLF
  conservés). Diff git minimal.
- **Ce qui n'est pas compris est préservé.** `{Binding}`, ressources, styles, éléments de
  propriété : affichés dans l'inspecteur, jamais évalués, jamais perdus.
- **Rien ne casse la vue.** Un type inconnu ou un contrôle qui lève à la construction devient
  un cadre « ? Type » (placé quand même) et un avertissement dans la barre d'état.
- **Une modification = une entrée d'annulation.** Pendant un glisser, seul le contrôle vivant
  bouge ; le fichier change au relâcher.

## Architecture

| Fichier | Rôle |
|---|---|
| `Model/DesignDocument.cs` | Le fichier : insertion/retrait/déplacement/duplication avec indentation, attributs, annuler/rétablir par instantanés |
| `Model/XamlSource.cs` | Lecture/écriture qui préserve la mise en forme d'origine |
| `Model/XamlTypeResolver.cs` | Nom XAML ⇄ type CLR (`https://github.com/avaloniaui`, `clr-namespace:`, `using:`) ; assemblages de l'app cherchés dans son `bin/` |
| `Model/XamlValues.cs` | Texte XAML ⇄ valeur typée, en culture invariante |
| `Model/ControlCatalog.cs` | Boîte à outils (familles, valeurs posées par défaut), nature des conteneurs |
| `Model/CollectionCatalog.cs` | Collections modifiables d'un contrôle (onglets, items, colonnes) |
| `Model/ProjectControls.cs` | Contrôles de l'application (son assemblage compilé) dans la boîte à outils |
| `Model/PropertyCatalog.cs` | Propriétés éditables d'un type (Avalonia + CLR), rubriques, propriétés attachées |
| `Surface/DesignMaterializer.cs` | XML → contrôles vivants ; fenêtre simulée ; éléments inconnus |
| `Surface/HDevDesignSurface.cs` | Géométrie, cibles de dépôt, commandes (poser, déplacer, supprimer, dupliquer, décaler) |
| `Surface/DesignOverlay.cs` | Couche d'édition : souris, poignées, rendu des sélections et cibles |
| `Inspector/HDevPropertyGrid.cs` | Inspecteur de propriétés |
| `HDevViewDesigner.cs` | Le designer complet (barre d'outils, panneaux, raccourcis, fichier) |
| `Embedding/EmbedProtocol.cs` | Trames du mode intégré (JSON, images) |
| `Embedding/EmbedHost.cs` | Un hôte, plusieurs onglets : une session (fenêtre hors écran) par onglet |
| `Embedding/EmbedSession.cs` | Session intégrée : surface hors écran, messages Rider, état, images (lignes modifiées seulement), échelle HiDPI |
| `Embedding/XamlPositions.cs` | Élément ⇄ ligne et colonne de sa balise dans le texte |
| `../HDev.UI.Designer.Host` | L'exécutable `hdev-designer` lancé par Rider (`Embedded.cs` : mode `--embed`) |
| `../rider-plugin` | Le plugin Rider (Kotlin) |

**Mode intégré (v0.3).** Le plugin ouvre un port local (127.0.0.1) et lance
`hdev-designer --embed <port>`. Chaque trame : 1 octet de nature (1 = JSON, 2 = image),
longueur sur 4 octets gros-boutiste, corps. Chaque message porte le numéro de `session` de son
onglet (une bande d'image aussi, en tête). Rider → hôte : `open` et `resize` (taille en points,
`pixelRatio`, `scale`), `close`, `mouse`, `key`, `text`, `select`, `caret`, `set`, `tool`,
`insert`, `drop`, `command` (dont `align`, `sameSize`, `selectAll`), `theme`, `selectMany`,
`editText`, `inlineText`, `collectionItem`, `collectionAdd`, `collectionRemove`, `collectionMove`,
`collectionSet`. Hôte → Rider : `catalog`, `state` (structure, sélection,
propriétés, `selections`, `collections`, `collectionItem`, et `reveal` : ligne et colonne de la
balise sélectionnée), `inlineEdit` (où poser la zone de saisie), `text`, `propertyError`,
`parseError`, et les images BGRA de la surface. Le document Rider est la référence : l'hôte renvoie le texte complet après
chaque modification, le plugin l'applique par un remplacement minimal.

**Fenêtre séparée.** Dialogue Rider ⇄ hôte, une ligne par message : l'hôte écrit `hdev-designer:ready` et
`hdev-designer:saved <chemin>` sur sa sortie standard ; il lit `activate`, `reload` et `quit`
sur son entrée standard.

Capture hors écran (documentation, contrôle visuel) :

```sh
hdev-designer Vue.axaml --screenshot apercu.png [--select 0/1] [--dark] [--width 1400 --height 860]
```

## Tests

`dotnet test HDev.UI.Designer.Tests` (94 tests : préservation du fichier, structure,
annulation, catalogues, valeurs, et interactions réelles à la souris et au clavier sur
Avalonia.Headless, et session intégrée) ; `cd rider-plugin && ./gradlew test` (17 tests :
commande, protocole, tracés SVG, et un essai de bout en bout avec le vrai `hdev-designer.dll`
s'il est compilé en Debug).

Captures de cette page : `hdev-designer vue.axaml --screenshot x.png --select 0/1/0/0
[--dark] [--view design|partage|xaml] --width 1440 --height 900`.

## Limites connues (v0.6)

- Pas de copier/coller entre vues. Aligner ne déplace que les contrôles posés dans un Canvas.
- Le contenu d'un onglet est dessiné mais ne se conçoit pas encore à la souris (XAML).
- Données de conception : convertisseurs, `StringFormat`, ressources, `ElementName` et
  `RelativeSource` ne sont pas évalués ; pour les propriétés non Avalonia (simples propriétés
  C#), la valeur est lue sur le ViewModel de la vue, même sous un `DataContext` imbriqué. Le
  ViewModel doit être compilé (dernière compilation dans `bin/`).
- Onglet Rider : pas encore essayé dans un vrai Rider (testé de bout en bout par socket
  seulement). La surface est une image : pas d'infobulles Avalonia, et la saisie au clavier
  directement sur la surface se limite aux raccourcis d'édition.
