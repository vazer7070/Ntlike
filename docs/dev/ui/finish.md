# Images de démarrage, Sortie, Appliquer

## Décisions

- `bootImage.enabled` n'a pas de case : il suit les deux index de `boot.wim` (`processWinPE`, `processSetup`).
- Les numéros de la colonne « Image finale » et de l'édition du disque virtuel sont ceux de l'image produite, après la
  suppression des autres éditions.
- Un plan avec des erreurs se simule sans question et s'applique après une confirmation (`AllowPlanWithErrors`). Restent
  bloquants : pas de source, pas de Windows, pas de droits d'administrateur, pas de `dism.exe`.
- « Appliquer » ne pose de question que si le plan contient des erreurs, si la source est modifiée sur place ou si un fichier
  existant est remplacé.
- La progression compte les étapes à parts égales, puis l'avancement de l'action en cours. Elle ne recule jamais.
- Une annulation demandée pendant un montage est retenue jusqu'à la fin de l'opération.
- La reprise part de l'étape choisie dans la liste. Une étape faite dans une image montée est ramenée au montage, car l'image
  a été démontée à la fin de l'exécution.
- Une construction interrompue est en haut de la page, avec « Reprendre », « Abandonner » et son journal. La reprise ne pose de question
  que si des étapes finies sont à refaire ou si quelque chose a changé ; « Appliquer » demande d'abord de l'abandonner.
- L'onglet des constructions réunit celles de l'espace de travail (journal et rapport sur le disque) et les simulations de la session.
- Le script exporté d'un plan avec des erreurs se lance avec `-AllowPlanErrors`, ajouté à la commande affichée.

## Limites

- Une construction en échec ou annulée, si c'est la dernière, a « Reprendre » sur sa ligne de l'historique. Elle ne bloque pas une
  nouvelle construction.
- « Reprendre » d'une construction interrompue rouvre son preset et sa source. Un preset jamais enregistré doit être ouvert avant.
- Les fichiers produits sont cherchés à l'endroit prévu par le preset ; ils ne sont pas relus.
