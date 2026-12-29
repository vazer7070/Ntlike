# Module Q : import et échanges de presets

Lire n'importe quel fichier de réglages, et comparer, fusionner, garder ou anonymiser un preset. Le code est dans `src/Ntlike.Core/Import/`, les commandes
dans `src/Ntlike.Cli/Commands/Presets/`, les fenêtres dans `src/Ntlike.App/ViewModels/Exchange/` et `src/Ntlike.Gui/Views/Exchange/`. Tests :
`tests/Ntlike.Core.Tests/Import/`, `PresetExchangeCommandTests`, `PresetExchangeViewModelTests`, `ExchangeWindowTests`, `tests/EndToEnd/Test-Import.ps1`.

## Fichier de réponses (`AnswerFiles/`)

- **Analyse par synthèse.** Les éléments connus deviennent des réglages, puis `UnattendGenerator` réécrit le fichier : ce qui diffère de l'original
  (`AnswerFileComparer`, comparaison XML sans tenir compte de l'ordre des listes numérotées) devient un fragment. Un réglage n'est donc jamais perdu, et ce
  que NTLike ajoute de lui-même est retiré par un fragment `wcm:action="remove"`.
- Une différence qui reste est `NTL-IMP-001`. Les blocs et scripts écrits par NTLike sont reconnus mot pour mot ; ceux d'un autre outil restent des commandes.
- `AnswerFileRoundTripTests` : pour chaque scénario, 250 presets tirés au hasard parmi des valeurs de chaque propriété de `unattend` et `domain`, et tous les
  modèles : aller et retour identiques.
- Essayé avec 36 fichiers publics (dockur/windows, tiny11builder, windows-deployment-services-vagrant, documentation de Microsoft) : aucune différence.
- Un réglage de fichier de réponses sans équivalent s'ajoute au lecteur en écrivant d'abord l'option et sa génération : la lecture suit.

## Moteurs communs (`Presets/`, `History/`, `Anonymous/`)

- `PresetParts`, `PresetComparison`, `PresetMerger`, `PresetMergeSelection` et `PresetAnonymizer` parcourent `PresetContract` : une propriété ajoutée au preset
  est comparée, fusionnée, gardée et anonymisée sans rien écrire. `PresetFiller` (tests) remplit chaque propriété de chaque section et le prouve.
- Une liste se compare par la clé de ses éléments (`PresetElementKey` : `id`, `name`, chemin…) ; un objet facultatif et un élément de liste se prennent entiers.
- Compléter : une valeur encore à celle d'origine est remplie, deux valeurs différentes sont un conflit. Un secret ne se mélange jamais à un autre compte.
- `PresetHistory` : une version par enregistrement, 50 et un an au plus. Un champ de mot de passe en clair y est chiffré, ou demandé à la construction ; un script ou une valeur de registre y reste tel quel. Une version qui ne diffère que par un mot de passe est gardée quand l'ordinateur sait le chiffrer.
- `PresetAutosave` : une copie par NTLike en cours (numéro et instant de démarrage du processus) ; celle d'un programme arrêté est proposée.
- `PresetAnonymizer` : `PrivacyKind` donne la nature de chaque propriété ; une propriété de texte absente de la table est remplacée, et un essai la réclame.

## Autres sources (`Sources/`)

| Lecteur | Format | Essayé avec |
|---|---|---|
| `NtlitePresetReader` | Une ligne par élément dans `Elements` | **Aucun preset NTLite complet** : extraits publiés sur le forum de l'éditeur |
| `DeploymentToolkitReader` | `CustomSettings.ini` | Exemples de la documentation de Microsoft |
| `SoftwareListReader` | Export winget, `packages.config` | Exemples des documentations |
| `UpdateFolderReader` | Dossier de `.msu` et `.cab` | Noms de paquets de Microsoft |
| `ComputerReader`, `WifiProfileReader` | Registre en lecture seule, `netsh wlan export profile` | Ruches d'essai ; un vrai Windows par `Test-Import.ps1` |
| `RegistryFile` (existant) | `.reg` | Fichiers publics de Win11Debloat |

- Un preset de NTLite n'est lu que là où Windows donne le nom (paquet, application, fonctionnalité, capacité, composant de fichier de réponses). Les
  identifiants propres à NTLite sont listés « non repris », jamais devinés.
- Lire cet ordinateur n'écrit rien. Les clés Wi-Fi ne sortent que sur demande : `netsh` les écrit dans un dossier privé, supprimé aussitôt.

## Sources

- Valeurs par défaut des écrans d'installation : learn.microsoft.com, « Unattended Windows Setup Reference » (`WillShowUI` : `OnError` ;
  `HideWirelessSetupInOOBE`, `HideEULAPage`, `HideOnlineAccountScreens` : `false`).
- MDT : learn.microsoft.com/intune/configmgr/mdt/properties.
- Chocolatey : docs.chocolatey.org/en-us/choco/commands/install. winget : `doc/windows/package-manager/winget/export.md` du dépôt winget-cli.
- NTLite : ntlite.com/docs/post-setup, et les extraits des discussions 6210, 2238, 5931 et 1748 du forum.
