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

- Un seul script par usage, en Windows PowerShell 5.1, sans NTLike : l'ordinateur, la tâche planifiée, un partage et FOG lancent le même texte.
- `InstalledHost.RunAsync` compose un modèle avec ses variables, l'exécute, puis lit la ligne `##ntlike result <base64 JSON>`.
- Le plan nomme l'ordinateur ; le script reçoit ce nom (`-Computer`) et s'arrête s'il n'est pas le bon.
- Les retraits sont ceux d'une image (`Templates/Components`). La comparaison remplace `Invoke-NtlRemoval` par une fonction qui note.
- Ordre d'une correction : retraits, capacités, fonctionnalités, mises à jour, retraits que celles-ci ont ramenés, pilotes, chemins, tâches, services,
  applications, logo OEM, registre, logiciels. Aucune étape n'en arrête une autre, et chaque logiciel rend compte de lui-même.
- Rien n'est dit fait sans relecture : une valeur du registre est relue avec son type. Ce qui n'a pas pu être lu rend la comparaison incomplète (code 10).
- `HKCU\Software\Classes` : `UsrClass.dat` des comptes fermés, et `Classes.ps1` à la première session des nouveaux.
- Aucun secret dans le script. Une valeur secrète passe par `-SecretFile`, écrit `Sensitive`, lu puis supprimé.
- Un Windows installé n'a ni retour arrière ni reprise : une correction arrêtée se relance, ce qui est fait n'est pas refait.
- Un disque virtuel est lu à travers un disque enfant temporaire (`CreateVirtualDisk`, `Temp\Installed\lecture-*`) : monter un volume et charger ses ruches
  écrit, et modifier un parent rend ses points de contrôle inutilisables. `ReopenAsync` attache le disque lui-même, à la même lettre, le temps d'un plan ; les
  disques enfants trouvés à côté sont nommés avant la confirmation.
- .NET Framework 3.5 : fonctionnalité `NetFx3` jusqu'à la build 27999, programme `features.netFx3Installer` ensuite.
- Codes des scripts : 0, 3010 redémarrage, 7 en partie, 9 occupé, 10 différences ou impossible. `ntlike` rend 11 pour 3010.

## Retirer de nouveau

`components.removeAgain` écrit `Setup\NTLike\Installed\Installed.ps1` et enregistre `\NTLike\Keep` (SYSTEM) : cinq minutes après le démarrage, et quinze après
un paquet installé (journal « Installation » de la pile de maintenance, 2) ou une mise à jour (client Windows Update, 19). `Again` attend la fin de TiWorker,
refait les seuls retraits et note la version dans `state.json` ; avec `-IfUpdated`, celle de la tâche, seulement si la version a changé ou après un échec. Snapins FOG : `FogInstalledSnapin`, jamais associés aux groupes du preset.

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

Les codes `NTL-HOST-1xx` du validateur sont dans `docs/presets.md`.
