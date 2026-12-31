# Module T : assistants et historique des modifications

Un serveur MCP pour les assistants, et l'annulation de tout changement du preset. Le code est dans `src/Ntlike.Cli/Mcp/`, `src/Ntlike.Core/Assistants/`,
`src/Ntlike.Core/Import/History/PresetUndo.cs`, `src/Ntlike.Core/Import/Anonymous/{PresetView,PresetPatch}.cs` et `src/Ntlike.App/Services/History/`.
L'interface est décrite dans `docs/dev/ui/history.md`.

## Serveur (`ntlike mcp`)

- **Bibliothèque** : `ModelContextProtocol.Core` 2.5.0 (Apache-2.0), sans le paquet qui apporte un hôte complet. Versions du protocole 2025-11-25 et
  2026-07-28. L'entrée et la sortie standard n'appartiennent qu'au protocole ; le journal va sur la sortie d'erreur, sans le texte des erreurs.
- **Peu d'outils** : onze pour lire, sept pour changer, chacun avec une `action`. Une action est une commande existante, lancée dans le même
  programme (`CommandHost`) : même contrôle, même résultat JSON. `CommandAction.Of<TCommand>` tire le schéma des options de la commande, et la liste
  des options permises est écrite à la main : une option ajoutée à une commande n'est pas offerte à un assistant sans qu'on l'écrive ici.
- **Deux droits**, donnés par la personne seule : lire, ou lire et changer. Sans `--allow-changes`, les outils qui changent n'existent pas dans la liste,
  et rien de ce que l'assistant reçoit, documentation comprise, ne dit comment obtenir ce droit. Les droits par application sont dans les réglages de
  l'utilisateur (`assistants`), relus à chaque lancement ; la fenêtre ne les écrase jamais.
- **Accord** (`PersonConsent`) : question posée par l'application (elicitation). Toujours pour FOG et ce Windows, l'accord ne se retient pas. Pour une construction :
  quand elle remplace un fichier ou un dossier, modifie l'original, écrit ailleurs, publie ou lance une commande, d'après `OutsideEffects`. Pour une
  modification du preset : quand un secret changerait de destination ou que des réglages inconnus seraient effacés. Une application qui ne sait pas
  demander reçoit la commande à lancer. Compositions (`compose_run`) : toujours, car une tâche planifiée les refera sans personne devant l'écran ;
  la question dit l'image remplacée et ce que le preset publie ou lance, d'après son plan ; la composition est relue après l'accord, et
  son preset est figé. `compose build --all` n'est pas offert : la question doit nommer ce qui est remplacé. Essais (`trial_run`) : toujours.
  `trial host --enable` n'est pas offert, ni `--user` et `--password-env`, qui enverraient une variable choisie par l'assistant. La question montre chaque option ; seule une longue valeur est raccourcie, par le milieu. Les arguments sont
  contrôlés avant la question (`CommandHost.CheckAsync`), et l'accord vaut pour le contenu du preset lu à ce moment (`PresetFiles.Pin`).
- **Secret à saisir** : la commande n'a pas de console ; rien ne démarre et la personne la lance elle-même.
- **Fichiers** (`PresetEdits`) : une écriture à la fois, seulement si le fichier est encore celui qui a été lu, sinon la modification est refaite.
  L'annulation remet les octets d'avant, secrets compris, une modification à la fois.
- **Secrets** (`SafeOutput`) : une seule porte, par où passent les réponses, les erreurs et les ressources. Les valeurs de chaque preset lu y sont connues
  et retirées, sous toutes leurs formes ; `PresetView` remplace un secret par sa nature et un nom par un masque. Un masque renvoyé dans une modification
  garde la valeur d'origine : l'assistant change un compte sans en lire le mot de passe.
- **Données et instructions** : un résultat dit d'où il vient (`preset`, `image`, `server`, `file`), et le serveur annonce que ce texte est une donnée.
- **Opérations longues** (`BackgroundJobs`) : le premier appel attend vingt secondes, puis `build state` suit. Quand l'application ferme l'entrée, la
  construction va à son terme.

## Preset ouvert dans la fenêtre

- `PresetLink` : canal nommé, `PipeOptions.CurrentUserOnly`, un nom par utilisateur et par fenêtre. Trois demandes : lire, écrire, annuler.
- Lister les canaux montre aussi une fenêtre qui refuse la connexion, lancée en administrateur par exemple : elle n'est pas prise pour une fenêtre
  fermée, et un fichier ne change dans son dos qu'avec l'accord de la personne. La fenêtre prévient si son fichier a changé quand elle l'enregistre.
- L'écriture porte la version lue : si la personne a changé le preset entre-temps, elle est refusée et l'assistant relit.
- Essayé sous Wine avec les programmes publiés : preset de la fenêtre lu, modifié, annulé. `tests/EndToEnd/Test-Assistant.ps1 -Window` refait la même
  chose sous Windows, à la fin de la CI ; `AssistantTrialTests` le joue sans la fenêtre à chaque suite. Un outil ajouté s'inscrit aussi dans sa liste.
- La modification s'appelle « Assistant : … » dans « Annuler ». L'assistant n'annule que la sienne, et seulement si c'est la dernière.

## Annulation

- `PresetUndo` garde ce qui sépare deux états du texte du preset, pas le preset : 500 modifications au plus, 32 millions de caractères au-delà de 50.
- Mesuré avec un preset de 431 000 caractères, sans les pages : 25 ms par modification, 8 ms par annulation, 1 700 caractères gardés pour cent
  modifications.
- Relire les pages coûte bien plus : la page affichée est relue tout de suite, les autres une par une quand la fenêtre n'a rien à faire, ou quand on
  les montre (`PageViewModel.ReloadWithPreset`). Elles partagent une validation (`PresetSectionValidator`). Toutes les pages ouvertes,
  5 000 chemins retirés : 16 ms avant de rendre la main, puis 0,3 s pour la plus longue des pages cachées, celle qui valide.
- `PresetComparison.Revert` remet une différence : les actions sont relevées pendant la comparaison même, donc pour toute propriété. Dans une liste,
  l'élément revient après celui qui le précédait. `PresetRevertTests` l'essaie sur chaque réglage, un par un.

## Limites

- Une application réglée pour accepter seule les questions répond à la place de la personne : le serveur ne peut pas le savoir.
- Un assistant qui a aussi un terminal ou l'accès aux fichiers peut agir en dehors de NTLike.
- Le canal demande le même utilisateur et le même niveau d'élévation que la fenêtre.
- Une valeur tapée dans un script n'est masquée que sous les formes que `AnonymousNames.Tools` connaît.
- Une construction demande que l'application soit lancée en administrateur sous Windows.
- `fog api` n'est pas offert : ce qu'une demande libre ferait ne se vérifie pas.
- Les erreurs d'un outil ne sont pas des problèmes de validation : ce module n'a pas de code `NTL-…`.

## Sources

- Protocole : modelcontextprotocol.io/specification/2026-07-28 (changelog, client/elicitation) et 2025-11-25.
- Bibliothèque : nuget.org/packages/ModelContextProtocol.Core, licence Apache-2.0.
