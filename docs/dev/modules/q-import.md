# Module Q : import et échanges de presets

Lire n'importe quel fichier de réglages, et comparer, fusionner, garder ou anonymiser un preset. Le code est dans `src/Ntlike.Core/Import/`, les commandes
dans `src/Ntlike.Cli/Commands/Presets/`, les fenêtres dans `src/Ntlike.App/ViewModels/Exchange/` et `src/Ntlike.Gui/Views/Exchange/`. Tests :
`tests/Ntlike.Core.Tests/Import/`, `PresetExchangeCommandTests`, `PresetExchangeViewModelTests`, `ExchangeWindowTests`, `tests/EndToEnd/Test-Import.ps1`.

## Fichier de réponses (`AnswerFiles/`)

- **Analyse par synthèse.** Les éléments connus deviennent des réglages, puis `UnattendGenerator` réécrit le fichier : ce qui diffère de l'original
  (`AnswerFileComparer`, comparaison XML sans tenir compte de l'ordre des listes numérotées) devient un fragment. Un réglage n'est donc jamais perdu, et ce
  que NTLike ajoute de lui-même est retiré par un fragment `wcm:action="remove"`.
- Un client WDS est aussi comparé à ce qu'une construction écrira : sans compte, et avec une image nommée.
- Un XML de plus de 256 niveaux est refusé avant d'être construit (`XmlDepth`) : ses éléments se parcourent par appels emboîtés.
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
- Une valeur importée égale à celle d'un preset neuf ne dit rien, sauf si le lecteur la nomme dans `PresetImport.Given`. Dans un élément de liste, seul un
  champ vide se complète : un mode, un oui ou non et un nombre sont des choix.
- `PresetFolder` : `{preset}` et les chemins relatifs d'un preset repris dans un autre dossier deviennent le chemin de son dossier. Un essai compare la liste
  de ces chemins à celle de `PresetValidator` (`NTL-PRESET-028`).
- `PresetHistory` : une version par enregistrement, 50 et un an au plus. Un champ de mot de passe en clair y est chiffré, ou demandé à la construction ; un
  script ou une valeur de registre y reste tel quel. Une version qui ne diffère que par un mot de passe est gardée quand l'ordinateur sait le chiffrer.
- `PresetAutosave` : une copie par NTLike en cours (numéro et instant de démarrage du processus) ; celle d'un programme arrêté est proposée.
- `PresetAnonymizer` : `PrivacyKind` donne la nature de chaque propriété ; une propriété de texte absente de la table est remplacée, et un essai la réclame.
  `KnownNames` garde les noms des catalogues ; les fragments XML sont lus comme un texte, valides ou non (`AnonymousNames.Xml.cs`).

## Noms des réglages (`Presets/PresetNames*`)

- `PresetNames.txt` (embarqué) est la seule table : nom de chaque réglage, de chaque liste et de son élément, texte de chaque valeur, dans l'ordre des pages.
  Les parties ont le leur dans `PresetParts`. Le format est décrit en tête du fichier.
- `PresetNamesTests` réclame le nom d'une propriété ou d'une valeur ajoutée, et refuse un nom mort, long, répété dans une partie, anglais ou du JSON.
- `PageNameTests` relie les libellés des vues aux réglages : chaque champ est changé dans le vrai ViewModel, et la différence du preset dit lequel il porte.
  `PageNameTests.txt` garde les noms raccourcis à dessein, avec le texte de la page, et les réglages qu'aucun libellé ne nomme (listes, cases de lignes).
- Un réglage ajouté : une ligne dans `PresetNames.txt`, à sa place dans la page, avec le texte de la page. « Bloc : nom » quand la partie a deux fois le même,
  ou quand le nom ne se comprend pas sans son bloc : « Langues : tout en une fois ». Une valeur 0 qui veut dire « jamais » ou « aucun » a sa ligne `réglage=0`.
- `PresetDifference`, `PresetConflict`, `PresetMergeItem` et `AnonymizedSetting` portent les deux formes : `Path`, `Before`, `After` pour le JSON ; `Name`,
  `BeforeText`, `AfterText` pour les yeux. `PresetNamesText` les écrit : clé d'un élément, puis ce qui diffère ; titres des catalogues ; première ligne différente
  d'un texte. Un réglage que `sensitive` ou `containsSecret` déclare secret, ou que son nom annonce (`PresetComparison.SecretsOf`), est masqué dans les deux formes,
  des deux côtés si un seul le dit. Dans les textes, `PresetComparison.Masked` cache les mots de passe des commandes et des adresses.
- `PresetNamesText.Pair` écrit deux valeurs face à face : jamais deux fois le même texte, sauf deux secrets. Seul ce qui diffère d'un élément ou d'une liste y est.
- `PresetChangeText.Of(differences)` résume une modification en 60 caractères au plus : « Fuseau horaire », « 12 retraits », « Compte Alice : 2 changements ».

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
