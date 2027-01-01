# Interface — Composants, tâches planifiées et fichiers

Pages du groupe « Alléger ». Sections écrites : `components`, `additions.tasks`, `settings.files`, `settings.oemFolder`.

## Décisions

- Un motif `!` conserve, quelle que soit sa place dans la liste, y compris contre un ensemble. `RemovalListEditor` (noms) et
  `PathRemovals` (chemins) calculent l'état affiché et la plus petite modification de la liste ; ils ne décident pas de ce que fait le plan.
- « Rétablir » retire ce qui a été écrit pour l'élément ; si un motif plus large ou un ensemble le retire encore, un `!` est ajouté.
- Décocher un ensemble retire son identifiant ; s'il est exigé par un autre, chaque ligne de son contenu est conservée.
- Les pages montrent ce que le plan fera : `RemovalOutcome` lit `EffectiveRemovals`. Un retrait écarté par une fonction protégée n'est pas coché
  et dit « Conservé pour … » ; il reste écrit dans le preset et revient dès que la protection est décochée.
- Un ensemble dont une protection ou le niveau laisse tout en place n'est ni coché ni compté ; la taille retirée ne compte que les fichiers qui
  partent. Ce que seule l'image dit (services dont un service protégé dépend, et leurs fichiers) vient de `ServiceNeeds`.
- Le niveau cache les onglets, colonnes et options qu'il écarte ; une remarque compte les retraits déjà écrits qui le dépassent.
- « Nécessaire à » et « Dépend de » ne portent que sur la ligne choisie. L'avertissement apparaît quand un élément retiré manque à un autre qui
  reste ; « Les retirer aussi » et « Garder » (`DependencyEdits`) écrivent dans le preset, rien n'est bloqué. Le programme de l'élément lui-même
  n'est pas cité.
- La recherche trouve aussi un élément par ceux qui en ont besoin.
- Les liens et les tailles sont lus en arrière-plan et gardés par image (`ImageContentsCache`).
- Un élément protégé ou dangereux porte un badge ou une icône ; il n'est ni bloqué ni confirmé.
- Sans image montée, les pages montrent les catalogues, les tâches connues (`KnownTasks`) et ce que le preset contient.
- Un dossier de tâches s'écrit `\Dossier\*`. « Conserver » écrit dans `disableTasks` seulement si quelque chose désactive la tâche.
  « Activer » lève aussi ce qui retire ou désactive la tâche ; l'inverse lève `enableTasks`.
- L'explorateur lit un dossier à son ouverture. Une copie du preset y apparaît (« Ajouté », « Remplacé ») si elle est active et vise
  l'image d'installation. Un chemin complet collé (`C:\…`, dossier de montage) est rendu relatif à l'image.
- Un fichier ajouté à la racine est écrit avec son nom : la racine seule n'est pas une destination valable.
- Un fichier caché ou système a un nom grisé et ses attributs en infobulle.
- `BulkCollection` notifie ligne par ligne jusqu'à 300 changements, pour garder la sélection, et en bloc au-delà.
- `RemoveStyles.xaml` réunit les styles des trois pages ; chaque vue le fusionne.

## Limites

- `FileCopy` n'a pas d'option d'écrasement : une copie remplace toujours.
- Les tailles sont celles des fichiers de l'image. DISM n'en donne pas : une capacité n'a de taille que si ses paquets la déclarent.
