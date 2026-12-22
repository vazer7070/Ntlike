# Interface — Composants, tâches planifiées et fichiers

Pages du groupe « Alléger ». Sections écrites : `components`, `additions.tasks`, `settings.files`, `settings.oemFolder`.

## Décisions

- Un motif `!` conserve, quelle que soit sa place dans la liste, y compris contre un ensemble. `RemovalListEditor` (noms) et
  `PathRemovals` (chemins) calculent l'état affiché et la plus petite modification de la liste ; ils ne décident pas de ce que fait le plan.
- « Rétablir » retire ce qui a été écrit pour l'élément ; si un motif plus large ou un ensemble le retire encore, un `!` est ajouté.
- Décocher un ensemble retire son identifiant ; s'il est exigé par un autre, chaque ligne de son contenu est conservée.
- Un élément protégé ou dangereux porte un badge ou une icône ; il n'est ni bloqué ni confirmé.
- Sans image montée, les pages montrent les catalogues, les tâches connues (`KnownTasks`) et ce que le preset contient.
- Un dossier de tâches s'écrit `\Dossier\*`. « Conserver » écrit dans `disableTasks` seulement si quelque chose désactive la tâche.
- L'explorateur lit un dossier à son ouverture. Une copie du preset y apparaît (« Ajouté », « Remplacé ») si elle est active et vise
  l'image d'installation. Un chemin complet collé (`C:\…`, dossier de montage) est rendu relatif à l'image.
- Un fichier ajouté à la racine est écrit avec son nom : la racine seule n'est pas une destination valable.
- `BulkCollection` notifie ligne par ligne jusqu'à 300 changements, pour garder la sélection, et en bloc au-delà.
- `RemoveStyles.xaml` réunit les styles des trois pages ; chaque vue le fusionne.

## Limites

- `FileCopy` n'a pas d'option d'écrasement : une copie remplace toujours.
- `ImageFileInfo` ne donne pas les attributs « caché » et « système » : ces fichiers sont listés sans signe distinctif.
- Les tailles viennent de l'image pour les applications système et les ensembles ; DISM ne les donne pas pour le reste.
- `FileCopyViewModel` reste utilisé par la page « Paramètres système ».
