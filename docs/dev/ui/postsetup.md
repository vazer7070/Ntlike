# Pages « Logiciels », « Post-installation » et « Commandes »

## Décisions

- L'ordre affiché est l'ordre d'exécution : phase (ou étape de la construction), puis position. Au premier changement, la liste du preset est réécrite dans cet ordre et `order` est remis à 0. Une simple ouverture ne modifie rien.
- Le glisser d'une ligne utilise la capture de la souris et non le glisser-déposer OLE, retiré des fenêtres élevées. Les fichiers déposés passent par `FileDrop`.
- La recherche porte sur le nom et la seconde ligne. Un élément caché n'est jamais sélectionné : une action groupée ne touche que ce qui est visible.
- Plusieurs lignes sélectionnées (Ctrl, Maj, Ctrl+A) remplacent le détail par `BatchEditViewModel` : phase, délai, activation, échec toléré. Une valeur qui diffère est vide ; rien n'est écrit avant un choix. Monter, descendre, dupliquer et supprimer portent sur la sélection.
- « Dossier… » parcourt les sous-dossiers. Un sous-dossier qui contient `setup.exe` ou `install.exe` donne un seul élément, avec tout son dossier.
- Passer de « Texte » à « Fichier » n'efface l'autre valeur du preset qu'une fois la nouvelle saisie.
- Un `.reg` est un type à part entière, pour un logiciel comme pour un script ; dans « Commandes », il devient `reg.exe import`.
- Les arguments silencieux sont écrits à l'ajout ; pour un logiciel déjà présent, ils sont proposés sous le champ, comme la détection par le code de produit d'un `.msi`.
- Exécution, conditions, détection et options rares sont des groupes repliés ; leur titre indique ce qui est réglé.
- Les arguments secrets sont chiffrés par Windows si c'est possible, sinon saisis à la construction ; « en clair » est un choix explicite. Une valeur enregistrée n'est jamais relue à l'écran.
- Les nombres illisibles restent affichés avec une erreur et ne sont pas écrits dans le preset.
- Les erreurs viennent de `PostSetupAnalyzer` et de `PresetValidator` ; `PostSetupText` n'en retire que le nom de l'élément, le détail est dans l'infobulle.
- « Lancement » reprend les noms de `PostSetupTriggers.Label` ; son problème s'affiche sous la liste, et l'aperçu nomme les déclencheurs du plan.
- L'aperçu vient du plan de construction. Un fichier sensible n'y est jamais affiché ni copié.
- « Essayer » exécute la commande sur cet ordinateur : lignes, variables et codes de réussite viennent de `BuildCommandPlanner.Prepare`, comme dans la construction. Sa sortie reste dans la page et n'entre pas dans le journal.

## Limites

- « Essayer » n'est pas proposé à l'étape du registre chargé, ni si la commande utilise l'image alors que celle de son étape n'est pas montée.
- Un installateur est reconnu par les marques présentes dans ses premiers mégaoctets : un installateur inconnu ne reçoit aucun argument.
