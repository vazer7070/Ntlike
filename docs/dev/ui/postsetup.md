# Pages « Logiciels », « Post-installation » et « Commandes »

## Décisions

- L'ordre affiché est l'ordre d'exécution : phase (ou étape de la construction), puis position. Au premier changement, la liste du preset est réécrite dans cet ordre et `order` est remis à 0. Une simple ouverture ne modifie rien.
- Le glisser d'une ligne utilise la capture de la souris et non le glisser-déposer OLE, retiré des fenêtres élevées. Les fichiers déposés passent par `FileDrop`.
- Passer de « Texte » à « Fichier » n'efface l'autre valeur du preset qu'une fois la nouvelle saisie.
- Un `.reg` devient un script PowerShell (texte incorporé, `reg.exe import`) : le preset n'a pas de type `.reg`. Il apparaît donc dans « Post-installation », même ajouté depuis « Logiciels ».
- Les arguments silencieux sont écrits à l'ajout ; pour un logiciel déjà présent, ils sont proposés sous le champ.
- Les nombres illisibles restent affichés avec une erreur et ne sont pas écrits dans le preset.
- Les erreurs viennent de `PostSetupAnalyzer` et de `PresetValidator` ; `PostSetupText` les raccourcit, le texte complet est dans l'infobulle.
- L'aperçu vient du plan de construction. Un fichier sensible n'y est jamais affiché ni copié.
- « Essayer » exécute la commande sur cet ordinateur, avec les vraies valeurs des variables. Sa sortie reste dans la page et n'entre pas dans le journal.

## Limites

- « Essayer » n'est pas proposé à l'étape du registre chargé, ni si la commande utilise l'image alors que celle de son étape n'est pas montée.
- Un installateur est reconnu par les marques présentes dans ses premiers mégaoctets : un installateur inconnu ne reçoit aucun argument.
- Le code produit d'un `.msi` est affiché, sans être enregistré : le preset n'a pas de champ de détection.
- `CommandTester` a sa propre liste de variables : elle doit rester celle du moteur de construction.
