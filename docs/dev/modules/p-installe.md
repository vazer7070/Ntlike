# Module P : Windows installé

Comparer, corriger, réparer, mettre à jour et mettre à niveau un Windows déjà installé : cet ordinateur, un autre volume ou un disque virtuel. Le code est
dans `src/Ntlike.Core/Installed/`, les scripts dans `src/Ntlike.Core/Templates/Installed/`, les commandes dans `src/Ntlike.Cli/Commands/Host/`, la page dans
`ViewModels/Installed/` et `Views/Installed/`. Tests : `Core.Tests/Installed/`, `HostCommandTests`, `InstalledViewModelTests`, `InstalledScenarios`.

## Types

| Type | Rôle |
|---|---|
| `InstalledWindows` | Le Windows choisi : racine, `Online`, nom, édition, version. |
| `IInstalledHost` / `InstalledHost` | Ouvre une cible, compare, vérifie, contrôle une mise à niveau, lit les mises à jour et la tâche. Ne modifie rien. |
| `InstalledRequest` (`BuildRequest.Installed`) | `PlanBuilder` rend alors le plan d'`InstalledPlanBuilder`. `UpdatesOnly` : seulement `updates`. |
| `InstalledReference` | Ce que le preset demande à un Windows installé, en données simples : sert au script et au plan. |
| `InstalledScript` | Script autonome d'un preset : `Check`, `Apply`, `Again`, `Register`, `Unregister`. |
| `InstalledRepair`, `InstalledUpgrade`, `InstalledUpdates`, `InstalledKeep` | Un plan et un script chacun. |
| `InstalledDraft` | Preset d'après un Windows et son image d'origine. |
| `ThisComputerHives` (`ILiveHives`) | `reg save` des ruches que Windows tient : `OfflineImageInventory` lit alors `C:\` comme une image. |

## Décisions

- Un seul script par usage, en Windows PowerShell (4.0 et suivants), sans NTLike : l'ordinateur, la tâche planifiée, un partage et FOG lancent le même texte.
- `InstalledHost.RunAsync` compose un modèle avec ses variables, l'exécute, puis lit la ligne `##ntlike result <base64 JSON>`.
- Le plan nomme l'ordinateur ; le script reçoit ce nom (`-Computer`) et s'arrête s'il n'est pas le bon.
- Les retraits sont ceux d'une image (`Templates/Components`). La comparaison remplace `Invoke-NtlRemoval` par une fonction qui note.
- Ordre d'une correction : retraits, capacités, fonctionnalités, langues, mises à jour, retraits que celles-ci ont ramenés, pilotes, chemins, tâches, services,
  applications, logo OEM, registre, logiciels, édition. Aucune étape n'en arrête une autre, et chaque logiciel rend compte de lui-même.
- Rien n'est dit fait sans relecture : une valeur du registre est relue avec son type. Ce qui n'a pas pu être lu rend la comparaison incomplète (code 10).
- `HKCU\Software\Classes` : `UsrClass.dat` des comptes fermés, et `Classes.ps1` à la première session des nouveaux.
- Aucun secret dans le script. Une valeur secrète passe par `-SecretFile`, écrit `Sensitive`, lu puis supprimé : une ligne `identifiant=valeur` par secret.
- Un Windows installé n'a ni retour arrière ni reprise : une correction arrêtée se relance, ce qui est fait n'est pas refait.
- Un disque virtuel est lu à travers un disque enfant temporaire (`CreateVirtualDisk`, `Temp\Installed\lecture-*`) : monter un volume et charger ses ruches
  écrit, et modifier un parent rend ses points de contrôle inutilisables. `ReopenAsync` attache le disque lui-même, à la même lettre, le temps d'un plan ; les
  disques enfants trouvés à côté sont nommés avant la confirmation.
- Windows éteint : DISM charge lui-même les ruches, et refuse tant qu'un autre programme les tient. `Invoke-NtlDism` les lui rend pendant chaque appel, puis les
  recharge (dix essais d'une seconde). Une liste que DISM refuse alors que le registre est illisible est une erreur, jamais une liste vide. Une partie illisible
  est dite « non lue » par la comparaison, refusée au rapport d'une correction. Banc : `InstalledSandbox.SwitchOff`.
- La racine d'un disque garde son séparateur : « C: » seul est le dossier courant de ce disque. `PathScriptTests` tient la liste des `TrimEnd` des modèles.
- .NET Framework 3.5 : fonctionnalité `NetFx3` jusqu'à la build 27999, programme `features.netFx3Installer` ensuite.
- Codes des scripts : 0, 3010 redémarrage, 7 en partie, 9 occupé, 10 différences ou impossible. `ntlike` rend 11 pour 3010.

## Langues d'un Windows démarré

- Fichiers (dossier, ISO, support déjà téléchargé) : `Add-WindowsPackage` et `Add-WindowsCapability -Source`, documentés en ligne (« Add languages to a
  Windows 11 Enterprise image », Azure Virtual Desktop). Sans fichier : `Install-Language -ExcludeFeatures`, puis chaque composant par `Add-WindowsCapability`.
  `Install-Language` prend tout dans Windows Update et n'existe que sur un client récent : il ne sert que là. `Uninstall-Language` rend la main avant la fin
  et ne peut donc pas être mis au rapport : les retraits passent par `Remove-WindowsPackage` et `Remove-WindowsCapability`, dans l'ordre de `Languages/Remove.ps1`.
- Langue du système : `Set-SystemPreferredUILanguage` ; DISM ne règle les langues que hors ligne. Lecture : `GetSystemPreferredUILanguages`.
- Écran d'accueil et nouveaux comptes : SYSTEM règle sa propre langue, puis la copie (`Copy-UserInternationalSettingsToSystem`, Windows 11 ; sinon un fichier
  d'`intl.cpl`). Une tâche planifiée d'une seule exécution, dans un dossier réservé, relance le script (`-Action System`). Comptes existants : avec `Users`,
  `AccountLanguage.ps1` à leur prochaine session.
- Le retrait par motif épargne la langue du système et celle qu'un compte existant affiche. Un retrait nommé épargne celle du système tant que la langue qui la
  remplace n'est pas réglée, dans la tâche qui refait les retraits aussi ; il ne garde pas celle d'un compte, mais nomme ce compte.
- Une région (fr-BE) par défaut n'a pas d'interface : formats, clavier et programmes non Unicode seulement.
- Une source introuvable n'ouvre pas Windows Update quand `features.limitAccess` réserve les ajouts aux sources.
- Tâche et dossier de SYSTEM : ceux d'un NTLike arrêté en cours de route partent avant les suivants, sauf si l'une de ces tâches tourne encore.
- Rapport d'une image : pas de comparaison des langues avec `imagePerLanguage`, ni de `settings.productKey` si le fichier de réponses donne une autre clé.
- `-Marker` : le script écrit ce fichier s'il a ajouté une langue ou une capacité prise dans un fichier. `UpdatePackageGuard.AddedMarker` ajoute alors de nouveau
  la même mise à jour cumulative ; si Windows en a une plus récente, le journal le dit.
- Tâches et stratégies de `languages.keepUnused` : celles d'une image.

## Magasin endommagé pendant une mise à jour

`0x80073712` (14098) et `0x8007371B` (14107) seulement : `0x800F081F` dit une source absente. `UpdatePackageGuard.StoreRepair` donne l'action
(`InstalledRepair.ForUpdates` : le script des réparations, `store` seul, sans analyse car `$NtlDamaged`) ; `ActionGuard.RepairFor` la propose et l'exécuteur ne
la fait qu'une fois par plan, puis refait l'action une fois. Avertissement avec l'échec, ligne « Réparation » puis ligne de la mise à jour au rapport.

- Source : `features.featureSource` si elle a été changée et qu'elle est un .wim, un .esd, une ISO ou un dossier qui contient install.wim ou install.esd ;
  sinon Windows Update. Une autre source avec `features.limitAccess` (valeur par défaut) interdit Windows Update : pas de réparation.
- Agent Windows Update (`Updates.ps1`, `Repair-NtlStoreForUpdate`) : même règle, avec Windows Update, qui vient de servir à télécharger.
- Image construite : rien. Elle est copiée de sa propre source, qui a le même défaut, et le preset n'a pas de champ pour en donner une autre.
- Script exporté (`PowerShellScriptExporter`) : les contrôles d'avant action n'y sont pas, cette réparation non plus.

## Édition d'un Windows démarré

- Client : pont WMI de la gestion des appareils (`MDM_WindowsLicensing`), par SYSTEM. La clé est un `CimMethodParameter` : ni ligne de commande, ni
  paramètre de cmdlet (événement 4103). `UpgradeEditionWithProductKeyMethod` lance `changepk.exe` ; Windows redémarre seul deux heures après, d'où la dernière
  place dans le plan. Seul un redémarrage pendant `changepk.exe` fait échouer le changement (Microsoft, « WindowsLicensing CSP »).
- Une clé publique décide de l'édition, même seule ou à côté d'une autre `settings.edition` : elle suit ce chemin, jamais `InstallProductKey`. Une clé
  propre à l'organisation ne dit pas la sienne : l'édition est relue après, et le script dit si elle a changé.
- État 1 ou 2 : changement en cours, rien n'est relancé. État 3 : de même si un redémarrage est en attente (`RebootPending`) ; sinon c'est celui d'un ancien
  changement.
- `WindowsEditions.CanReturn` : « sans retour » n'est écrit que si Microsoft ne permet pas de revenir (« Windows edition upgrade », deux tableaux).
- `CheckApplicabilityMethod` d'abord. Microsoft ne dit pas ce que rend un refus : la réponse à une clé KMS publique de Windows Server, qu'aucun client
  n'accepte, sert de témoin. Même réponse, ou erreur : rien n'est écrit.
- `-Action System -Section edition-check -Output <fichier>`, lancé par SYSTEM, ne fait que ce contrôle (`Test-Host.ps1`).
- Même édition, clé donnée : `InstallProductKey` (`SoftwareLicensingService`), relue par ses cinq derniers caractères parmi les clés de Windows, sans celles des modules complémentaires (ESU).
- Serveur : la classe n'existe pas, et `DISM /Online /Set-Edition` veut la clé sur sa ligne de commande. NTLike donne la commande, sans la clé.
- `InstalledConfirmation.EditionChange` : phrase de la confirmation, dans la page, `host apply` et `host upgrade` (le preset appliqué
  après la mise à niveau change aussi l'édition). Le snapin de mise à niveau n'en a pas : sa description nomme l'édition.

## WinRE de l'ordinateur démarré

- `bootImage.serviceWinRE`, comme pour une image : `InstalledRecovery` met dans le WinRE de l'ordinateur les mises à jour et les pilotes du preset qui visent
  `winRE`, sauf la mise à jour cumulative (la partition est petite, et Windows Update n'y met lui aussi que la mise à jour Safe OS). `host updates --preset` le
  fait aussi, pilotes compris.
- Une seule étape, suite de Microsoft (« Add an update to Windows RE ») : `reagentc /info`, `/mountre`, DISM, `/StartComponentCleanup /ResetBase`,
  `/unmountre /commit`, puis `/disable` et `/enable` si le disque est chiffré (protection suspendue comprise). Sa fin abandonne ce qui est resté monté
  (`/discard`) : une étape arrêtée laisse l'ancien WinRE. Après l'enregistrement, seul un échec de `/enable` laisse WinRE désactivé, et l'erreur le dit.
- Place libre lue avant le montage, comme le script de Microsoft (`Get-Partition`, `Win32_Volume`) : sous 250 Mo, rien n'est monté et l'erreur donne les deux
  nombres. Aucune partition n'est redimensionnée.
- WinRE désactivé, ou Windows éteint : rien n'est fait, et le plan ou l'étape le dit. Le script d'un preset sans NTLike et les snapins FOG ne traitent pas WinRE.

## Retirer de nouveau

`components.removeAgain` écrit `Setup\NTLike\Installed\Installed.ps1` et enregistre `\NTLike\Keep` (SYSTEM) : cinq minutes après le démarrage, et quinze après
un paquet installé (journal « Installation » de la pile de maintenance, 2) ou une mise à jour (client Windows Update, 19). `Again` attend la fin de TiWorker,
refait les seuls retraits (rien n'est ajouté, réglé, démarré ni activé : ni Sysmon, ni `enableTasks`) et note la version dans `state.json` ; avec `-IfUpdated`, celle de la tâche, seulement si la version a changé ou après un échec. Snapins FOG : `FogInstalledSnapin`, jamais associés aux groupes du preset.

## Réparer

Ordre : magasin (DISM), fichiers (SFC, hors ligne compris), Windows Update, applications, WinRE, démarrage (`bcdboot`), WMI. Windows Update et
démarrage sont refaits quand ils sont choisis ; quand tout est demandé (`-IfNeeded`), seulement si leur vérification n'est pas saine. Un Windows démarré
répare la partition qui l'a démarré (`IsSystem`). `Templates/Installed/Repair.ps1` : une fonction par étape, qui rend `healthy`, `damaged`, `repaired`, `failed` ou `skipped`.

## Mettre à niveau

`setup.exe /Auto Upgrade /Quiet …` : pas de fichier de réponses avec `/Auto`. Contrôles du script : langue, architecture, édition, build, place, BitLocker,
redémarrage en attente, espace. Une autre édition n'est qu'un avertissement : l'image prise est la plus proche de la même famille. `Scan` ajoute
`/Compat ScanOnly` et remet le registre comme il était (`Save-NtlBypass`, `Restore-NtlBypass`). `/PostOOBE` lance un `setupcomplete.cmd` qui remet `Setup\NTLike` depuis `Windows.old` et
applique le preset. Résultat : codes de Setup, `SetupDiagResults.xml`, `CompatData*.xml`. État dans `%ProgramData%\NTLike\Upgrade`, réservé aux administrateurs.

## Codes du plan

| Code | Sens |
|---|---|
| `NTL-HOST-001` | Parties du preset sans effet sur un Windows installé |
| `NTL-HOST-002` | Preset Linux |
| `NTL-HOST-003` | Le preset ne demande rien |
| `NTL-HOST-004` | Retrait définitif |
| `NTL-HOST-005` | Demande un Windows démarré |
| `NTL-HOST-006` | Pas de point de restauration |
| `NTL-HOST-007` | Image d'origine des réparations introuvable |
| `NTL-HOST-008` | Parties qu'une mise à niveau ne lit pas |
| `NTL-HOST-009` | Support de mise à niveau absent |
| `NTL-HOST-010` | Contrôle fait avant une mise à niveau |
| `NTL-HOST-011` | Changement d'édition, avec les deux éditions |
| `NTL-HOST-012` | Édition sans clé connue : rien n'est changé |
| `NTL-HOST-013` | Changement d'édition à faire à la main (Windows Server démarré, évaluation éteinte), ou impossible (de Datacenter à Standard) |
| `NTL-HOST-014` | Clé KMS publique : elle n'active pas Windows |
| `NTL-HOST-015` | Clé d'une autre édition |
| `NTL-HOST-016` | Langues prises dans Windows Update |
| `NTL-HOST-017` | Langues sans source |
| `NTL-HOST-018` | Les comptes existants gardent leur langue |
| `NTL-HOST-020` | WinRE demandé, sans mise à jour Safe OS ni pilote pour lui |

Les codes `NTL-HOST-1xx` du validateur sont dans `docs/presets.md`.
