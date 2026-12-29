# Module T : assistants et historique des modifications

Un serveur MCP pour les assistants, et l'annulation de tout changement du preset. Le code est dans `src/Ntlike.Cli/Mcp/`, `src/Ntlike.Core/Assistants/`,
`src/Ntlike.Core/Import/History/PresetUndo.cs`, `src/Ntlike.Core/Import/Anonymous/{PresetView,PresetPatch}.cs` et `src/Ntlike.App/Services/History/`.
L'interface est décrite dans `docs/dev/ui/history.md`.

## Serveur (`ntlike mcp`)

- **Bibliothèque** : `ModelContextProtocol.Core` 2.5.0 (Apache-2.0), sans le paquet qui apporte un hôte complet. Versions du protocole 2025-11-25 et
  2026-07-28. L'entrée et la sortie standard n'appartiennent qu'au protocole ; le journal va sur la sortie d'erreur, sans le texte des erreurs.
- **Peu d'outils** : neuf pour lire, cinq pour changer, chacun avec une `action`. Une action est une commande existante, lancée dans le même
  programme (`CommandHost`) : même contrôle, même résultat JSON. `CommandAction.Of<TCommand>` tire le schéma des options de la commande, et la liste
  des options permises est écrite à la main : une option ajoutée à une commande n'est pas offerte à un assistant sans qu'on l'écrive ici.
- **Deux droits**, donnés par la personne seule : lire, ou lire et changer. Sans `--allow-changes`, les outils qui changent n'existent pas dans la liste,
  et rien de ce que l'assistant reçoit, documentation comprise, ne dit comment obtenir ce droit. Les droits par application sont dans les réglages de
  l'utilisateur (`assistants`), relus à chaque lancement ; la fenêtre ne les écrase jamais.
- **Accord** (`PersonConsent`) : question posée par l'application (elicitation). Toujours pour FOG et ce Windows, l'accord ne se retient pas. Pour une construction :
  quand elle remplace un fichier, modifie l'original, publie ou lance une commande. Pour une modification du preset : quand un secret changerait de
  destination. Une application qui ne sait pas demander reçoit un refus avec la commande à lancer.
- **Secrets** (`SafeOutput`) : une seule porte, par où passent les réponses, les erreurs et les ressources. Les valeurs de chaque preset lu y sont connues
  et retirées, sous toutes leurs formes ; `PresetView` remplace un secret par sa nature et un nom par un masque. Un masque renvoyé dans une modification
  garde la valeur d'origine : l'assistant change un compte sans en lire le mot de passe.
- **Données et instructions** : un résultat dit d'où il vient (`preset`, `image`, `server`, `file`), et le serveur annonce que ce texte est une donnée.
- **Opérations longues** (`BackgroundJobs`) : le premier appel attend vingt secondes, puis `build state` suit. Quand l'application ferme l'entrée, la
  construction va à son terme.

## Preset ouvert dans la fenêtre

- `PresetLink` : canal nommé, `PipeOptions.CurrentUserOnly`, un nom par utilisateur. Trois demandes : lire, écrire, annuler.
- L'écriture porte la version lue : si la personne a changé le preset entre-temps, elle est refusée et l'assistant relit.
- Essayé sous Wine avec les programmes publiés : preset de la fenêtre lu, modifié, annulé. `tests/EndToEnd/Test-Assistant.ps1 -Window` refait la même
  chose sous Windows.
- La modification s'appelle « Assistant : … » dans « Annuler ». L'assistant n'annule que la sienne, et seulement si c'est la dernière.

## Annulation

- `PresetUndo` garde ce qui sépare deux états du texte du preset, pas le preset : 500 modifications au plus, 32 millions de caractères au-delà de 50.
- Mesuré avec un preset de 431 000 caractères : 25 ms par modification, 8 ms par annulation, 1 700 caractères gardés pour cent modifications.
- `PresetComparison.Revert` remet une différence : les actions sont relevées pendant la comparaison même, donc pour toute propriété. Dans une liste,
  l'élément revient après celui qui le précédait. `PresetRevertTests` l'essaie sur chaque réglage, un par un.

## Limites

- Une application réglée pour accepter seule les questions répond à la place de la personne : le serveur ne peut pas le savoir.
- Un assistant qui a aussi un terminal ou l'accès aux fichiers peut agir en dehors de NTLike.
- Le canal demande le même utilisateur et le même niveau d'élévation que la fenêtre.
- Une construction demande que l'application soit lancée en administrateur sous Windows.
- `fog api` n'est pas offert : ce qu'une demande libre ferait ne se vérifie pas.
- Les erreurs d'un outil ne sont pas des problèmes de validation : ce module n'a pas de code `NTL-…`.

## Sources

- Protocole : modelcontextprotocol.io/specification/2026-07-28 (changelog, client/elicitation) et 2025-11-25.
- Bibliothèque : nuget.org/packages/ModelContextProtocol.Core, licence Apache-2.0.
