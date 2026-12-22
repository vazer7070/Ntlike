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
- Le script exporté d'un plan avec des erreurs se lance avec `-AllowPlanErrors`, ajouté à la commande affichée.

## Limites

- La reprise garde le plan de l'exécution : les modifications faites depuis dans le preset n'en font pas partie.
- La reprise n'est possible que tant que NTLike reste ouvert ; ensuite, `-StartAtStep` du script exporté.
- Les fichiers produits sont cherchés à l'endroit prévu par le preset ; ils ne sont pas relus.
