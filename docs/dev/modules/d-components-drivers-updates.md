# Module D — Composants, pilotes et mises à jour

Le module planifie tout ce qui ajoute ou retire du contenu Windows dans les images servies hors ligne :

- suppression d'applications provisionnées, de capacités, de fonctionnalités, de paquets CBS et de fichiers de l'image,
  avec des catalogues qui signalent les composants indispensables et risqués ;
- retrait du contenu système que DISM ne sait pas retirer (applications système, tâches planifiées, services, pilotes fournis
  avec Windows, magasin de composants) et ensembles qui retirent une partie de Windows en entier ;
- activation de fonctionnalités, ajout de capacités et provisionnement d'applications ;
- intégration des mises à jour dans install.wim, WinRE et boot.wim, dans l'ordre documenté par Microsoft, y compris la
  procédure des points de contrôle de Windows 11 24H2 et la mise à jour dynamique du programme d'installation ;
- intégration et suppression de pilotes, avec lecture des fichiers INF (UTF‑16 compris) et filtrage par architecture.

Les planificateurs sont purs : ils lisent le preset, la cible courante (`PlanContext.Target`) et les fichiers d'entrée
par `PlanContext.Inputs`, et ne produisent que des étapes de plan. Toutes les commandes DISM passent par
`DismCommand.Create` et `DismArgs` ; les chemins Windows par `WinPath`.

## Fichiers du module

| Fichier | Contenu |
|---|---|
| `src/Ntlike.Core/Components/ComponentCatalogEntry.cs` | Entrées de catalogue : `ComponentKind`, `ComponentCatalogEntry` et ses quatre sous-classes (`AppxCatalogEntry`, `CapabilityCatalogEntry`, `FeatureCatalogEntry`, `PackageCatalogEntry`), `FeatureDefaultState`. |
| `Components/ComponentCatalogs.cs` | Catalogues (`AppxCatalog`, `CapabilityCatalog`, `FeatureCatalog`, `PackageCatalog`), point d'accès `ComponentCatalogs`, validation `ComponentCatalogValidator`. |
| `Components/CatalogMatcher.cs`, `Components/PatternOverlap.cs` | Correspondance motif ↔ entrée, conflits avec les composants protégés, intersection de motifs à jokers. |
| `Components/RemovalPatterns.cs` | Motifs à retirer et motifs `!` à conserver ; mêmes fonctions en PowerShell (`PowerShellFunctions`). |
| `Components/RemovalLists.cs`, `Components/RemovalAdvice.cs` | Listes de retrait du preset (`RemovalList`) ; avis communs au validateur et aux planificateurs. |
| `Components/RemovalCoverage.cs` | Ensembles et entrées couverts par un preset, éléments d'un inventaire que retirent des motifs. |
| `Components/Bundles/**`, `Catalog/Data/bundles.json` | Ensembles (`RemovalBundle`, `BundleCatalog`) et ajout de leur contenu au preset (`BundleExpansion`). |
| `Components/Protections/**`, `Catalog/Data/protections.json` | Fonctions protégées (`ProtectionCatalog`), retraits réellement faits (`EffectiveRemovals`), contrôle du résultat (`VerifyProtectionsAction`, `ProtectionReport`). |
| `Components/Dependencies/**` | Qui a besoin de quoi (`DependencyGraph`), à partir des faits lus par l'inventaire (module J). |
| `Components/System/**`, `Templates/Components/*.ps1` | Contenu système : planification (`SystemContentPlanner`), scripts, éléments dont Windows dépend (`CriticalContent`). |
| `Components/ImagePathGuard.cs` | Contrôle des chemins à supprimer de l'image (`ImagePathCheck`, `ImagePathVerdict`). |
| `Components/ComponentPlanner.cs` | `RemoveComponents`, `EnableFeatures` et `ProvisionApps`. |
| `Components/ComponentIssueCodes.cs` | Codes `NTL-COMP-001` à `NTL-COMP-029`. |
| `Components/PlanningSupport.cs` (interne) | Aides communes aux trois planificateurs (problèmes sans doublon, chemins, architecture et build connues, scripts CRLF). |
| `src/Ntlike.Core/Updates/UpdateClassifier.cs` | `UpdateClassifier`, `UpdateFileInfo`, `UpdateKindSource`. |
| `Updates/UpdateScheduler.cs` (interne) | Calcul pur du calendrier d'intégration d'une image. |
| `Updates/UpdatePlanner.cs`, `Updates/UpdateIssueCodes.cs` | `IntegrateUpdates`, `Cleanup` ; codes `NTL-UPD-001` à `NTL-UPD-019` (la suite : `m-online-updates.md`). |
| `Updates/UpdatePackageGuard.cs`, `SetupFilesGuard.cs` | Contrôles avant et après l'ajout : « déjà présent », une ligne de rapport par fichier (`ActionGuard`). |
| `Updates/CbsIdentity.cs`, `InstalledUpdate.cs`, `ImageUpdateReader.cs`, `VerifyUpdatesAction.cs` | Mises à jour lues dans une image : sur demande, avant l'ajout, à la fin. |
| `Updates/PackageCache.cs`, `UpdateStorage.cs`, `Dism/ServicedImages.cs` | Fichiers extraits gardés, place occupée, éditions gardées. |
| `Updates/DefenderPackages.cs`, `ComponentUpdates.cs`, `FirstStartUpdates.cs` | Microsoft Defender, composants publiés à part, `/ResetBase` laissé au poste. |
| `Updates/WindowsSupport.cs`, `EditionSelector.cs` | Fin du support d'une édition ; choix des éditions d'un paquet. |
| `src/Ntlike.Core/Drivers/InfParser.cs` | `InfParser`, `InfDocument`, `InfLine`. |
| `Drivers/InfDriverInfo.cs` | `InfDriverInfo`, `DriverScanner`, `DriverScanResult`. |
| `Drivers/DriverPlanner.cs`, `Drivers/DriverIssueCodes.cs` | `AddDrivers` ; codes `NTL-DRV-001` à `NTL-DRV-010` et `NTL-DRV-032` à `NTL-DRV-038`. |
| `Drivers/InfModels.cs`, `Drivers/InfDates.cs` | Modèles retenus pour un système (`InfModels.For`) ; dates de `DriverVer`. |
| `Drivers/DriverDatabase.cs`, `Drivers/ImageDrivers.cs`, `Inventory/DriverStoreReader.cs` | Pilotes de Windows lus dans une image. |
| `Drivers/DriverChoice.cs` | Pilotes écartés d'une source : sans usage, en double. |
| `Drivers/DriverExport.cs` | Export des pilotes tiers d'un ordinateur ou d'une image. |
| `Drivers/VerifyDriversAction.cs` | Couverture du matériel relue dans l'image finie. |
| `Drivers/Hardware/**`, `Templates/Drivers/**` | Listes de matériel (relevé, importation, fusion), couverture (`DriverCoverage`, `PresetCoverage`), tri (`DriverSelection`). |
| `Drivers/Signing/**` | Signature d'un catalogue `.cat` et de son `.inf`. |
| `src/Ntlike.Core/Catalog/Data/{appx,capabilities,features,packages}.json` | Catalogues intégrés (ressources incorporées). |
| `tests/Ntlike.Core.Tests/{Components,Updates,Drivers}/**` | Tests du module. |

Ajouts au preset (`Presets/ComponentOptions.cs`, uniquement additifs) : voir « Ajouts au preset ».

## Place dans le plan

`PlanBuilder` remplace d'abord les retraits du preset par ceux qui seront faits (`EffectiveRemovals.Of` : contenu des ensembles ajouté,
niveau et fonctions protégées appliqués), puis appelle le module, pour chaque édition d'install.wim, dans cet ordre :

1. `ComponentPlanner.RemoveComponents` (après `RegistryPlanner.UnhidePackages`), les seuls retraits faits par DISM ;
2. `UpdatePlanner.IntegrateUpdates`, suivi de `RemoveReturnedFeatures` s'il a ajouté quelque chose ;
3. `ComponentPlanner.EnableFeatures` (fonctionnalités, capacités non intégrées avant la mise à jour cumulative, étapes
   reportées après NetFx3), suivi de `RemoveReturned` si l'une de ces deux étapes a ajouté quelque chose ;
4. `DriverPlanner.AddDrivers` ;
5. `SystemContentPlanner.Remove` (fichiers, applications système, tâches, services), puis `DriverPlanner.RemoveInboxDrivers` :
   une mise à jour ou une fonctionnalité remettrait ce contenu s'il était retiré avant ;
6. `ComponentPlanner.ProvisionApps`, après ces retraits, dont les motifs ne doivent pas atteindre une application ajoutée, puis
   `SystemContentPlanner.CleanApps` ;
7. si `bootImage.serviceWinRE` : WinRE (`AddDrivers`, `IntegrateUpdates`, `RemoveInboxDrivers`) avec la première édition de chaque version ;
   le fichier traité est ensuite recopié dans les autres (module A, « WinRE avec plusieurs éditions ») ;
8. en fin d'édition, `UpdatePlanner.Cleanup` (nettoyage du magasin de composants s'il n'a pas dû être avancé), puis
   `SystemContentPlanner.Finish` (réduction du magasin de composants), juste avant le démontage.

Avec des fonctions protégées, `protections-source` lit l'image dès son montage et `protections-verify` la relit juste avant le démontage.

Pour boot.wim (`bootImage.enabled`, source avec support), chaque index traité reçoit `AddDrivers`,
`IntegrateUpdates` puis `RemoveInboxDrivers`. Chaque planificateur vérifie `context.Target` et son type, et ne renvoie rien quand il ne s'applique
pas : les suppressions et les ajouts de composants ne concernent qu'install.wim (les pilotes, toutes les images).

Les identifiants d'étape viennent de `context.StepId(nom)` :

| Planificateur | Noms d'étape |
|---|---|
| `RemoveComponents` | `appx-remove`, `capabilities-remove`, `features-disable`, `packages-unhide`, `packages-remove` |
| `RemoveReturnedFeatures`, `RemoveReturned` | `features-returned`, `returned-unhide`, `returned-remove` |
| `VerifyProtectionsAction` | `protections-source`, `protections-verify` |
| `SystemContentPlanner` | `paths-remove`, `system-apps-remove`, `tasks-remove`, `services-remove`, `paths-remove-late`, `component-store-trim`, `appx-old-remove`, `appx-optimize` |
| `EnableFeatures` | `feature-enable`, `capabilities-add`, `updates-cu-netfx3`, `updates-dotnet` |
| `ProvisionApps` | `appx-add` |
| `IntegrateUpdates` | `updates-ssu`, `updates-cu-ssu`, `updates-lp`, `updates-fod`, `capabilities-add`, `updates-cu`, `updates-winpe`, `updates-safeos`, `updates-other`, `updates-dotnet`, `updates-folder`, `updates-manual`, `updates-cleanup`, `setup-du`, `setup-files` |
| `Cleanup` | `updates-cleanup` |
| `AddDrivers` | `drivers-remove`, `drivers-add` |
| `RemoveInboxDrivers` | `drivers-inbox-remove` |

## Catalogues de composants

Quatre fichiers JSON incorporés (`schemaVersion` 1) décrivent les composants connus : 78 applications, 25 capacités,
23 fonctionnalités et 5 familles de paquets CBS. Chaque entrée dérive de `CatalogEntry` (identifiant, nom et
description en français, catégorie, risque, builds minimale et maximale, notes, étiquettes) et ajoute :

- le nom technique (`packageName`, `capabilityName`, `featureName`, `identityPattern`), éventuellement à jokers pour une
  famille (ex. `Microsoft.VCLibs.*`), et des noms alternatifs ;
- `protected` : composant dont Windows dépend, signalé quand un motif le retire (Microsoft Store, App Installer, frameworks VCLibs, UI.Xaml, .NET Native et
  Windows App Runtime, hôtes du shell, pile de maintenance, paquets de base) ; une entrée protégée à jokers fournit des
  exemples concrets (`samples`) ;
- selon le type : `requiredByWinget` (Appx), `identity`, `perLanguage`, `canAdd` (capacités), `defaultState`,
  `children`, `canEnable` (fonctionnalités).

`ComponentCatalogValidator` vérifie les catalogues (identifiants uniques et préfixés `appx-`, `capability-`, `feature-`,
`package-`, noms valides, cohérence identité/nom, risque minimal d'une entrée protégée, exemples des familles protégées,
noms non partagés, builds ordonnées) ; un test l'exécute sur les catalogues intégrés. `FromJson` permet de charger un
catalogue personnalisé avec les mêmes contrôles de forme.

### Correspondance des motifs

Les presets désignent les composants par des motifs à jokers (`*`, `?`) insensibles à la casse. `CatalogMatcher.Matches`
décide si un motif peut retenir un élément décrit par une entrée :

- un nom concret (sans joker avant le séparateur `~` d'une identité) doit être couvert par un nom de l'entrée ;
- un motif à jokers retient une entrée si un nom concret de l'entrée (nom, alternatif, exemple) lui correspond, ou si
  l'entrée est une famille dont le préfixe fixe (3 caractères au moins) est repris par le motif et dont l'intersection
  avec le motif n'est pas vide (`PatternOverlap.Intersects`, intersection exacte de deux motifs).

Ainsi `Microsoft.*` touche le Microsoft Store (protégé) et donne un avertissement, alors que `*Weather*` ne touche aucun
framework. Un motif précédé de `!` conserve ce qu'il désigne, quelle que soit sa place : `RemovalPatterns` sépare les deux
sortes de motifs, pour l'exécution native, le script exporté, les avis et les aperçus. « Motifs sans correspondance » ne cite que
ceux qui ne désignent aucun élément : ni ceux dont l'élément est aussi désigné par un autre, ni ceux dont tout est conservé.

## Suppression de composants

`RemoveComponents` produit une étape par type, avec les actions dynamiques du socle (`RemoveProvisionedAppxAction`,
`RemoveCapabilitiesAction`, `DisableFeaturesAction` avec `/Remove` selon `removeFeaturePayload`,
`RemovePackagesAction`) : le module E résout les motifs à l'exécution contre le contenu réel de l'image. Tout ce qui est
demandé est planifié ; un élément que DISM refuse de retirer est signalé et le plan continue. Avant cela, chaque motif donne un
avis (`RemovalAdvice`, mêmes phrases que la validation du preset ; `PlanBuilder` ne les montre qu'une fois) :

| Contrôle | Résultat |
|---|---|
| Motif presque sans lettre ni chiffre (`*`, `?.*`) | Avertissement `NTL-COMP-003`. |
| Motif qui touche un composant protégé | Avertissement `NTL-COMP-001` (avec les composants concernés). |
| Motif qui touche un composant requis par winget alors que la post-installation utilise winget | Avertissement `NTL-COMP-018`. |
| Motif qui touche un composant de risque élevé ou dangereux | Avertissement `NTL-COMP-002`, avec la note du catalogue. |

Les doublons (insensibles à la casse) sont ignorés et chaque problème n'est signalé qu'une fois pour tout le plan. Un motif
apporté par un ensemble n'est pas signalé : la conséquence de l'ensemble l'est déjà.

### Paquets masqués

`packages-unhide` (`HiddenPackages.ps1`) rend supprimables, dans la ruche SOFTWARE, les seuls paquets que désigne
`removePackages` : `Visibility` à 1, sous-clé `Owners` supprimée. Avec `unhidePackages`, `RegistryPlanner.UnhidePackages` le
fait pour tous et cette étape est omise.

### Fichiers et dossiers (`components.removePaths`)

Chaque chemin, relatif à la racine de l'image, passe par `ImagePathGuard.Check` :

- erreur (`NTL-COMP-004`) : chemin absolu (lecteur, flux de données alternatif), réseau, jeton, éléments `.` et `..`,
  caractères interdits ou de contrôle, noms de périphériques réservés, noms courts 8.3, espaces ou points en bordure,
  liens de compatibilité de Windows (`ImagePathGuard.CompatibilityLinks` :
  `Documents and Settings`, `Users\All Users`, `ProgramData\Start Menu`…, dont les noms français). La cible de ces jonctions
  est un chemin absolu (`C:\ProgramData`) : dans une image montée, elle peut être un dossier de l'ordinateur. Le message
  indique le chemin réel à utiliser ;
- avertissement (`NTL-COMP-005`) : racine de l'image, dossiers indispensables et leurs parents (`Windows`, `System32`,
  `SysWOW64`, pilotes, `Program Files`, `ProgramData`, profils…), arborescences entières
  (`Windows\WinSxS`, `Windows\servicing`, `Windows\System32\config`, `DriverStore`, `Boot`, `EFI`…), fichiers critiques
  (amorçage, noyau, processus critiques) et motifs qui en désigneraient un ;
- avertissement (`NTL-COMP-019`) : Winre.wim (ou un dossier parent) quand WinRE est servi plus loin dans le plan ; la
  suppression attend alors la fin de l'édition (`paths-remove-late`).

Un chemin exact devient une `DeletePathAction` (prise de possession, récursive, absence tolérée). Les jokers, à n'importe quel
niveau, et les dossiers dont un motif `!` conserve une partie sont résolus par `Paths.ps1` : un dossier qui contient un élément
conservé est vidé du reste ; d'un lien (jonction, lien symbolique), seul le lien est supprimé, jamais sa cible. Le script passe avant
les `DeletePathAction`, et cherche tout avant de retirer : un motif trouve ce qu'un autre chemin emporte. Avec une fonction protégée (ou le
niveau « Mises à jour conservées »), tous les chemins passent par lui, ruche SYSTEM chargée : il y lit les fichiers des services à garder.

### Contenu système

Ces étapes chargent les ruches nécessaires par `RegistryPlanner.BuildHiveStep` et exécutent un script commun (`Common.ps1`) suivi
de celui de la liste. Les motifs sont résolus sur l'image montée ; le script écrit « N éléments retirés » et les motifs sans
correspondance. Un élément qui résiste donne une ligne `AVERTISSEMENT : …`, reprise en avertissement de l'étape.

| Liste | Retiré |
|---|---|
| `components.removeSystemApps` | Clé `InboxApplications` (et `Applications`) d'`AppxAllUserStore`, dossier de l'application ; clé `Deprovisioned` créée pour qu'une mise à niveau ne la remette pas. Motif comparé au dossier, à la famille, au nom complet et à l'identité. |
| `components.removeTasks` | Fichier de `System32\Tasks`, dossiers devenus vides, clés `Tree`, `Tasks`, `Boot`, `Logon`, `Plain` et `Maintenance` de `TaskCache`. |
| `components.disableTasks`, `components.enableTasks` | Rien dans l'image : les tâches sont désactivées, puis activées, au début et à la fin de la post-installation (`SwitchTasks.ps1`), car modifier leur XML hors ligne rendrait fausse l'empreinte gardée par `TaskCache`. |
| `services.remove` | Clé du service dans chaque `ControlSet`. Les services qui en dépendent sont signalés. |
| `drivers.removeInboxDrivers` | Dossier de `DriverStore\FileRepository`, .inf, .pnf et .inf_loc de `Windows\INF`, références de `DriverDatabase` (ruches SYSTEM et DRIVERS). Images de `removeDriverTargets`. |
| `components.trimComponentStore` | `WinSxS`, sauf les catalogues, les manifestes, la pile de maintenance et les assemblys que les programmes chargent (contrôles communs, GdiPlus, bibliothèques Visual C++…). |

Les clés et les fichiers de TrustedInstaller sont retirés avec les privilèges de sauvegarde et de restauration (`RegCreateKeyEx`
et `REG_OPTION_BACKUP_RESTORE`, `CreateFile` et `FILE_FLAG_BACKUP_SEMANTICS`), sans modifier leurs droits : les fichiers de
`WinSxS` sont des liens physiques qui partagent leur descripteur de sécurité avec ceux de `System32`.

### Fonctions protégées et niveau

`components.protect` cite des fonctions de `protections.json` (36 : impression, domaine, sysprep…), avec leur source. Rien n'est protégé par
défaut. `EffectiveRemovals.Of(preset)` rend une copie du preset avec les retraits réellement faits ; plan, validation, pages, `preset show`
et ligne de commande lisent tous ce résultat, donc disent la même chose :

- un motif que la fonction couvre en entier devient une entrée vide, à la même place (les chemins JSON des messages restent justes) ;
  un motif plus large reçoit des `!` ;
- les services dont un service protégé dépend sont protégés avec lui, et avec eux leur programme, leur bibliothèque ou leur pilote.
  Seule l'image les nomme : `ServiceNeeds`, passé à `EffectiveRemovals.Of` quand ses services sont lus (pages, `image dependencies --preset`),
  et `Common.ps1` (`Get-NtlNeededServices`, `Get-NtlServiceFiles`), à la construction, suivent la même règle. Sans image, la validation et
  `preset show` ne connaissent que le catalogue ;
- un paquet n'est dans une fonction qu'avec la capacité ou la fonctionnalité qui l'installe : protégé seul, il lui manquerait dès que le preset
  retire celle-ci (console de gestion de l'impression) ;
- un service que l'utilisateur désactive lui-même reste désactivé (`NTL-COMP-127`) ;
- `components.level` écarte des listes entières : « Natif » garde applications, capacités, fonctionnalités, pilotes tiers et tâches
  désactivées ; « Mises à jour conservées » ajoute fichiers, applications système, tâches et services, sauf les listes propres de `servicing` et
  `windows-update` (pas les fonctions dont elles dépendent : partages et pare-feu restent supprimables) et, dans l'image, les services dont
  les leurs dépendent ; ni paquets, ni magasin réduit ;
- un ensemble que « Natif » ampute (`BundleExpansion.IsCut`) n'écrit pas ses valeurs de registre et ne désactive pas ses services : elles
  bloqueraient ce qui reste. À « Mises à jour conservées », seules celles qui touchent `windows-update` sont laissées : un ensemble y perd
  bien ses fichiers et ses services.

Éléments retirés de Windows 11 Entreprise 25H2 (26200.6584) par niveau, calculés sur les listes et la ruche SYSTEM relevées dans cette image, services requis
par `DependOnService` compris :

| Preset | Niveau | Applications | Appl. système | Capacités | Fonctionnalités | Paquets | Tâches | Services |
|---|---|---|---|---|---|---|---|---|
| (image) | — | 47 | 46 | 48 | 14 | 81 | 268 | 656 |
| Tous les ensembles | Sans limite | 36 | 11 | 12 | 5 | 2 | 76 | 53 |
| | Mises à jour conservées | 36 | 11 | 12 | 5 | 0 | 61 | 49 |
| | Natif | 36 | 0 | 12 | 5 | 0 | 0 | 0 |
| | Sans limite, tout protégé | 31 | 7 | 7 | 1 | 1 | 34 | 16 |
| `*` partout | Sans limite | 47 | 46 | 48 | 14 | 81 | 268 | 656 |
| | Mises à jour conservées | 47 | 46 | 48 | 14 | 0 | 248 | 645 |
| | Sans limite, tout protégé | 40 | 23 | 14 | 3 | 37 | 156 | 411 |

43 motifs du catalogue ne désignent rien dans ces listes : noms de Windows 10, applications du Store, paquets masqués que DISM ne liste pas,
services de fonctionnalités désactivées.

`protections-verify` compare l'image avec son contenu d'origine et écrit `Logs\protections-<index>.json` (`ProtectionReport.Read`). Il signale,
sans arrêter la construction. Ce que l'image n'avait pas au départ n'est pas une perte. Le contenu d'origine reste dans
`Constructions\<id>\protections-<index>.json` : une reprise refait la comparaison avec lui. Les fichiers des services protégés sont contrôlés
aussi, et ce que seule l'image a fait conserver est nommé (`RequestedRemovals`).

### Dépendances

`DependencyGraph.From(facts)` relie les éléments d'une image ; `DependencyGraph.Catalog` ne contient que les catalogues, quand aucune image
n'est montée. `Broken` ne compte un élément que si toutes ses possibilités disparaissent : perdre un membre d'un groupe de services ne suffit
pas. Sur les ruches de la même image : 656 services, dont 393 pilotes ; 255 citent un autre service (356 liens) ; 2003 liens en tout avec le
catalogue ; lecture en 0,2 s, graphe en 0,2 s. Les plus demandés : `DcomLaunch` et `RpcEptMapper` (179 services), `RpcSs` (178), `FltMgr` (26).
Un preset qui retire `HTTP`, `LanmanWorkstation`, `WinHttpAutoProxySvc` et `wlansvc.dll` casse 33 éléments.

### Ce que les ajouts ramènent

| Retrait | Après une mise à jour intégrée | Ce que fait NTLike |
|---|---|---|
| Applications provisionnées, capacités, paquets | Reviennent si la mise à jour ou une langue les apporte. | Retirés avant, puis de nouveau après le dernier ajout (`returned-remove`) ; les paquets revenus masqués sont d'abord rendus supprimables (`returned-unhide`). |
| Fonctionnalités | Restent désactivées, sauf si un ajout les active ; leurs fichiers retirés (`/Remove`) peuvent revenir. | Second passage entre les mises à jour et les fonctionnalités demandées (`features-returned`) : plus tard, il désactiverait celles qu'`/Enable-Feature /All` vient d'activer. |
| Fichiers, applications système, tâches, services, pilotes de Windows | Reviennent quand la mise à jour remplace leur composant : le magasin les a encore. | Retirés une seule fois, après les ajouts. |
| Magasin de composants | — | Réduit en dernier. |

Le second passage lit l'image et ne touche que ce qui correspond : sans retour, il coûte une liste DISM par type et l'écrit dans le journal.
Ce que le preset ajoute lui-même est conservé.

Sur le poste installé, une mise à jour cumulative ramène de la même façon ce que DISM n'a pas retiré ; Windows 11 24H2 et suivants peuvent aussi
réinstaller des paquets manquants par Windows Update (constaté par des utilisateurs de NTLite). NTLite propose de refaire les retraits après la
mise à jour ; W10UI n'en fait aucun et remet seulement la mise à jour cumulative après .NET 3.5, comme NTLike. L'option DISM `/CleanCU` n'est
dans aucune documentation trouvée : NTLike ne l'emploie pas.

### Anciennes versions des applications

`appx-old-remove` (`OldApps.ps1`) supprime de `WindowsApps` les versions ni inscrites dans `AppxAllUserStore`, ni membres d'un ensemble inscrit, ni
nécessaires à une application inscrite. La version d'un ensemble (`.msixbundle`) n'est pas celle de son paquet principal pour 19 des 47
applications de l'image examinée : seul `AppxBundleManifest.xml` les relie. En cas de doute, le dossier reste. DISM
`/Optimize-ProvisionedAppxPackages` remplace ensuite les fichiers identiques par des liens.

### Ensembles

Un ensemble de `bundles.json` réunit les motifs, services, tâches et valeurs de registre qui retirent une partie de Windows et
l'empêchent de revenir à la première ouverture de session. `BundleExpansion.Apply` renvoie une copie du preset complétée, sans
modifier l'original :

- les motifs s'ajoutent sans doublon à ceux des listes ; un motif `!` de l'utilisateur protège aussi de l'ensemble ;
- `requires` est suivi récursivement ; un identifiant inconnu est signalé et ignoré ;
- un service dont `services.changes` règle le démarrage (autre que désactivé) n'est ni supprimé, ni désactivé, sauf si
  `services.remove` le désigne ;
- les valeurs de registre (`BundleExpansion.RegistryOperations`) sont écrites par `RegistryPlanner` avant les réglages, les
  fichiers .reg et les opérations du preset, qui ont donc le dernier mot.

Pour ajouter un ensemble : noms relevés dans une image, motifs précis (aucun autre composant touché), description d'une phrase
(conséquence), risque, puis `RemovalBundleTests`.

## Ajouts : fonctionnalités, capacités, applications

- **Fonctionnalités** : un `/Enable-Feature /All` par nom exact (jokers refusés, `NTL-COMP-007`), avec `/Source` et
  `/LimitAccess` du preset. NetFx3 exige une source (erreur `NTL-COMP-008` sans support) ; au-delà de la build 27964,
  NetFx3 n'est plus une fonctionnalité facultative (avertissement `NTL-COMP-009`, étape non bloquante).
- **Capacités** : un `/Add-Capability` par identité exacte ; un nom sans `~` est complété d'après le catalogue
  (`NTL-COMP-011`) ou refusé (`NTL-COMP-010`). Sans source, l'ajout hors ligne échoue généralement (`NTL-COMP-013`).
  Quand une mise à jour cumulative est intégrée dans l'édition, les capacités sont ajoutées avant elle (comme les
  fonctionnalités à la demande), par `IntegrateUpdates`.
- **Sysmon** (`startSysmon`, `Components/Sysmon.cs`) : la fonctionnalité `Sysmon` n'enregistre rien avant `sysmon -i [fichier]`, lancé au premier
  démarrage, ou par la correction d'un Windows installé, si aucun service `sysmon*` n'existe. Un service arrêté est démarré ; un service présent
  reçoit la configuration du preset par `sysmon -c fichier`. Sources : learn.microsoft.com, `sysmon/overview` et `sysmon/how-to-enable-sysmon`. Elles
  ne disent ni le dossier de `sysmon.exe` (cherché dans `System32`, puis dans le `PATH`), ni le numéro de la première mise à jour qui l'apporte, ni
  sous quel nom le registre garde l'empreinte du fichier chargé : une valeur de `SysmonDrv\Parameters` égale à `SHA256=` suivi de l'empreinte du
  fichier du preset dit « rien à faire », tout le reste « configuration non comparée ».
- **Retour des applications** (`blockAppsReturn`, `Components/AppsReturnPolicy.cs`) : la stratégie refuserait aussi une application que le preset
  installe. En sortent les applications trouvées dans `features.addAppx` et `postSetup.software` : nom du paquet lu dans son manifeste
  (`IPlanInputs.ReadAppName`), début du nom de fichier, identifiant winget, Chocolatey ou du Microsoft Store.
- **Applications** : `/Add-ProvisionedAppxPackage` avec dépendances, licence (sinon `/SkipLicense`) et régions ; fichiers
  vérifiés quand c'est possible (`NTL-COMP-014`), extension inattendue signalée (`NTL-COMP-015`), absence de dépendances
  signalée pour information (`NTL-COMP-020`).

Les chemins d'entrée relatifs sont résolus par rapport au dossier du preset (`{preset}`) ; `{media}` sans support est
signalé. Un dossier source introuvable sur l'ordinateur de construction donne `NTL-COMP-017`.

## Mises à jour

### Classification

`UpdateClassifier.Classify` détermine le type de chaque fichier .msu/.cab (`UpdateKind`) :

1. le type déclaré dans le preset (`kind`), s'il n'est pas `Auto` ;
2. le nom du fichier : `ssu` ou `servicingstack` (pile de maintenance), `safeos` (Safe OS), `setupdu` ou
   `setupdynamic` dans un .cab (Setup DU), `winpe-*` ou `lp.cab` (composants Windows PE), identité de paquet
   (`~31bf3856ad364e35~`, `-package~`, `Microsoft-Windows-LanguageFeatures-*`) ou `fod` (fonctionnalité à la demande),
   `language-pack` (module linguistique), `ndp481`, `ndp48`, `dotnet`, `netfx` (.NET), `checkpoint` ;
3. le nom des dossiers, du dossier du fichier jusqu'au dossier déclaré dans le preset : `SSU`, `LCU`/`CU`/`Cumulative`,
   `Checkpoint(s)`, `NET`/`DotNet`, `SafeOS`, `SetupDU`, `LP`/`Languages`, `FOD`/`Features`, `WinPE`/`WinPE_OCs`/`OCs`
   (les indications réservées aux .cab ne s'appliquent pas aux .msu) ;
4. à défaut : un .msu avec un numéro KB est une mise à jour cumulative, le reste est « autre » (avertissement
   `NTL-UPD-007`).

Paquet d'activation (`Enablement`, ex. KB5054156, 24H2 vers 25H2) : il dépend de la mise à jour cumulative et DISM
l'ignorerait à côté d'elle. Il est reconnu à son numéro KB s'il est connu, sinon à sa taille : un .msu de moins de 5 Mo que
rien d'autre que son dossier ne désigne ne peut pas être une mise à jour cumulative ni un point de contrôle (plus de 100 Mo).
Entre les deux, à partir de la build 26100, un .msu supposé cumulatif à côté d'une vraie mise à jour cumulative est traité
comme « autre » (`NTL-UPD-007`).

Le numéro KB, l'architecture (`x64`/`amd64`, `x86`, `arm64` dans le nom ou nom de dossier exact) et la langue
(`fr-fr`…) sont extraits du nom. `WSUSSCAN.cab` est ignoré.

### Applicabilité

| Image | Types intégrés |
|---|---|
| install.wim | pile de maintenance, cumulative, point de contrôle, paquet d'activation, .NET, module linguistique, fonctionnalité à la demande, autre |
| WinRE | pile de maintenance, cumulative (pour sa pile de maintenance), composant Windows PE, Safe OS, autre |
| boot.wim, WinPE du kit | pile de maintenance, cumulative, point de contrôle, composant Windows PE, autre |

Un paquet n'est considéré que pour les images de ses `targets`. Les paquets non applicables sont résumés par une
information (`NTL-UPD-005`) ; un paquet qui ne s'applique à aucune de ses cibles donne un avertissement avec la cible à
choisir. Un paquet d'une autre architecture que l'image, quand les deux sont connues, est ignoré (`NTL-UPD-006`).

### Ordre d'intégration

**install.wim** (ordre automatique) :

1. pile de maintenance (`updates-ssu`) ;
2. si des modules linguistiques, fonctionnalités à la demande ou capacités suivent : première passe de la mise à jour
   cumulative (`updates-cu-ssu`), pour sa pile de maintenance ;
3. modules linguistiques (`updates-lp`), fonctionnalités à la demande (`updates-fod`), capacités (`capabilities-add`) ;
4. mise à jour cumulative (`updates-cu`, seconde passe le cas échéant) ;
5. paquet d'activation (`updates-enablement`), puis autres paquets (`updates-other`) ;
6. .NET (`updates-dotnet`) ; si NetFx3 est activé, la mise à jour cumulative est appliquée de nouveau après
   l'activation (`updates-cu-netfx3`, `NTL-UPD-018`) et les mises à jour .NET la suivent (`NTL-UPD-013`) : la charge
   utile de NetFx3 provient du support d'origine ;
7. nettoyage (`/StartComponentCleanup`, `/ResetBase` selon le preset, `NTL-UPD-011`) en fin d'édition, ou juste après
   les mises à jour si des fonctionnalités ou capacités sont activées ensuite (`NTL-UPD-012`). Un échec du nettoyage
   (0x800F0806, opérations en attente) est consigné sans interrompre le plan.

Une mise à jour .NET groupée a un fichier par version de .NET, et une pile de maintenance ou un Safe OS peut être déjà remplacé dans
l'image : pour ces trois types, un script ajoute les fichiers d'un même dossier un à un, note un refus 0x800F081E (non applicable) et
n'avertit que si aucun ne s'applique. Tout autre échec arrête l'étape avec le code de DISM.

**WinRE** : seule la mise à jour cumulative la plus récente est ajoutée, pour sa pile de maintenance (`updates-cu-ssu`) ;
l'échec 0x8007007E de sa partie cumulative est toléré (`UpdatePlanner.CombinedPackageModuleNotFound`, ainsi que sa forme
décimale 126) et l'étape ne bloque pas le plan. Suivent les composants Windows PE, la mise à jour dynamique Safe OS
(`updates-safeos`), les autres paquets et le nettoyage. Les autres mises à jour cumulatives sont ignorées (`NTL-UPD-014`).
Les points de contrôle ne s'appliquent pas à WinRE, or DISM les cherche dans le dossier du paquet : à partir de la build
26100 (ou si elle est inconnue), le paquet n'est ajouté sur place que si son dossier, vérifié, ne contient que lui. Sinon
il est d'abord copié seul dans `C:\NTLike\Temp\Updates\CU-KB<numéro>[-<architecture>]-WinRE`, ou dans le dossier déjà
préparé pour install.wim quand le preset ne connaît aucune autre mise à jour cumulative. L'ordre manuel suit la même règle.

**boot.wim** : procédure de l'exemple Microsoft : paquet combiné une première fois pour sa pile de maintenance
(0x8007007E toléré), composants Windows PE ordonnés (`updates-winpe` : WMI, NetFx, Scripting, PowerShell… d'après les
dépendances de l'ADK, puis `lp.cab`, puis les langues des composants), paquet combiné une seconde fois (strict), autres
paquets, nettoyage.

Après une mise à jour cumulative de l'image d'installation (index 2), ou quand une mise à jour dynamique du programme
d'installation a été développée dans le support, `sources\setup.exe` et `sources\setuphost.exe` (Windows 11 24H2 et
ultérieurs) sont copiés de boot.wim vers le support (`setup-files`, phase `Media`), dont les versions doivent rester celles
de boot.wim : procédure Microsoft « Media Refresh » de Windows IoT Enterprise et exemple Microsoft de mise à jour dynamique.
Un fichier absent de boot.wim est laissé tel quel dans le support.

### Procédure des points de contrôle (Windows 11 24H2 et ultérieur)

À partir de la build 26100, la mise à jour cumulative cible (numéro KB le plus élevé, `NTL-UPD-016` si ambigu) est la
seule passée à DISM, qui ajoute d'abord les points de contrôle présents dans le même dossier ; le dossier ne doit
contenir que ces fichiers. NTLike :

- utilise le dossier d'origine s'il ne contient (sous-dossiers compris) que la cible et ses points de contrôle ;
- sinon copie ces fichiers dans `C:\NTLike\Temp\Updates\CU-KB<numéro>[-x64|-x86|-arm64]` (`NTL-UPD-017`) par un script
  idempotent (copie si la taille ou la date diffère, retrait de tout autre élément), puis ajoute la cible depuis ce
  dossier. `C:\NTLike\Temp\Updates` est supprimé une fois toutes les images traitées (`updates.release`, `CopiesUpdates`) ;
  une construction interrompue le garde pour la reprise ;
- avant 24H2, ajoute les mises à jour cumulatives une à une par ordre croissant de KB (`NTL-UPD-008` s'il y en a
  plusieurs).

### Ordre manuel

Dès qu'un paquet applicable a un `order`, ou si `autoOrder` est désactivé, chaque fichier est ajouté individuellement
dans l'ordre demandé (`updates-manual`), sans procédure des points de contrôle : c'est aussi le repli documenté (le point
de contrôle d'abord) pour un DISM d'hôte qui ne connaît pas la procédure. Les capacités restent placées avant la première
mise à jour cumulative ; .NET et la nouvelle application de la mise à jour cumulative après NetFx3 sont conservés.

### Mise à jour dynamique du programme d'installation

Un paquet de type `SetupDynamicUpdate` (.cab uniquement) est développé une seule fois, avec la première édition traitée
(`PlanContext.IsFirstEdition`) : `expand.exe "<cab>" -F:* "<support>\sources"` (`setup-du`, phase `Media`), avec
l'expand.exe du système (`IToolLocator.ExpandPath`). Sans support, il est ignoré (`NTL-UPD-010`) ; d'une autre architecture
que l'édition, il l'est aussi (`NTL-UPD-006`), sauf si l'image réunit plusieurs architectures. Il peut remplacer `setup.exe`
et `setuphost.exe`, repris ensuite de boot.wim (voir ci-dessus) : quand boot.wim (index 2) n'est pas traité, un
avertissement le signale (`NTL-UPD-019`).

### Entrées non lisibles

Sans `IPlanInputs` disponible (planification sur un autre ordinateur), les fichiers sont classés d'après leur nom, et un
dossier est passé tel quel à DISM (`updates-folder`, `NTL-UPD-009`) : DISM intègre les paquets de sa racine et, seulement
s'il en contient, ceux de ses sous-dossiers, dans son propre ordre ; un tel dossier n'est pas appliqué de nouveau après
NetFx3. Une mise à jour cumulative 24H2 non vérifiable est copiée dans le dossier dédié par précaution.

### Déjà présent

`UpdatePackageGuard` s'exécute juste avant `/Add-Package` : l'identité annoncée par le fichier (`update.mum`, ou `*-pkgProperties*.txt` et le
.cab d'un .msu) est comparée aux paquets de l'image montée, installés (112) ou que le premier démarrage finira d'installer (96, l'état où DISM
laisse souvent un paquet ajouté à une image). Même nom, même architecture, même langue et version au moins égale : l'ajout est sauté et le rapport
dit « Déjà présent ». Une construction reprise n'ajoute donc rien deux fois. Les paquets masqués (`Visibility` = 2, comme
`Package_for_KB5066613_GM`), que DISM ne montre pas, sont laissés de côté.

- `.msu` différentiel (image WIM de Windows 11 24H2 et ultérieurs, ou cabinet avec un `.psf` ou un `.wim`) : pour WinRE, qui n'en reçoit que la pile
  de maintenance, ses `SSU-*.cab` sont lus sans DISM (`PackageCache.ServicingStacksAsync`) ; une pile déjà présente n'est ni copiée, ni ajoutée de nouveau.
- Sans identité lisible (paquet différentiel, `cabextract` absent), le numéro KB du manifeste installé décide, puis la révision du titre.
  Sans preuve, le paquet est ajouté : DISM refuse lui-même un doublon.
- La seconde passe d'une mise à jour cumulative n'est jamais sautée : elle sert ce que la première ne connaissait pas (langue, capacité, .NET 3.5).
- Un script exporté ne lit pas l'image : il ajoute tout, et DISM décide.
- Fichiers du programme d'installation : ceux du .cab sont extraits à part, puis seuls ceux dont la version est supérieure sont copiés. Un
  fichier sans version est comparé par sa date.

`updates-verify` relit l'image en fin d'édition, donne au rapport tout ce qu'elle contient et signale ce qui manque. Une mise à jour cumulative
dont le fichier ne dit ni l'identité ni la révision (donnée à la main, différentielle) manque si son numéro n'est pas dans l'image et si la
révision est restée celle que le plan avait lue (`RevisionBefore`). Rien n'est dit quand on ne peut pas savoir : révision d'avant inconnue (image
montée par un autre, WinRE, boot.wim), paquet installé sans numéro, révision montée par une autre mise à jour, ou image qui en a déjà une dont le
numéro est plus grand.

### Après une langue ou une fonctionnalité

Une étape qui ajoute à l'image des fichiers venus d'un autre support appelle `UpdatePlanner.RequestCumulative(context, "ce qui est ajouté")`.
`PlanBuilder` appelle ensuite `UpdatePlanner.ReapplyCumulative(context)`, une fois par image, après la dernière de ces étapes : rien si l'ordre
le fait déjà, la mise à jour cumulative du preset et ses points de contrôle sinon, `NTL-UPD-034` si l'image est à jour et que le preset n'en a pas.

### Éditions, WinRE et support

`UpdatePackage.Editions` filtre par index ou par identifiant (`*` et `?`). WinRE suit l'édition dont il vient ; deux éditions dont les paquets de
WinRE diffèrent ne partagent plus le même fichier (`WinREGroup`). boot.wim et le programme d'installation n'ont qu'une version : la plus récente
des éditions traitées, de l'architecture de la première. Ce que `Editions` réserve à une autre version n'y va pas (`UpdateScheduler.ForMedia`).

### Fichiers gardés

| Quoi | Où | Clé | Durée |
|---|---|---|---|
| Paquets extraits | `%LOCALAPPDATA%\NTLike\Paquets` | SHA-256 du paquet | À chaque extraction, 60 jours et 20 Go au plus, les moins utilisés d'abord, sauf ceux des dernières 24 heures ; quatre extractions à la fois |
| Éditions (`keepServicedImage`) | `{workspace}\Images\Gardees` | Empreinte de l'édition source, des commandes lancées avant le montage, de la clé de produit, des étapes jusqu'aux pilotes et de leurs fichiers | Jusqu'à `ntlike updates cache --clear` ou « Vider » |

L'édition est gardée au point de reprise de `build.resumePoint` (`ResumePointPlanner`), avec son inventaire et l'état de ses fonctions protégées :
les étapes suivantes (applications, registre, services…) sont faites comme d'habitude, comme la mise à jour du programme d'installation, qui
change le support. Une construction reprise garde le plan qu'elle avait, même si elle a déjà gardé son image (`BuildRequest.ServicedIndexes`).

### Microsoft Defender

Le kit KB4568292 contient `defender-dism-<arch>.cab`, prévu pour une image arrêtée. NTLike lit les versions de l'image, puis copie plateforme,
moteur et définitions s'ils sont plus récents. Les fichiers de l'image se parcourent avec `FileTree` : non ouverts, ils portent tous l'attribut
`ReparsePoint`. Une image sans Defender est laissée telle quelle. Au premier démarrage, `mpam-fe.exe` est lancé
comme un logiciel. Les adresses sont celles de la documentation de Microsoft (`DefenderPackages`).

### `/ResetBase` laissé au poste

`FirstStartUpdates` enregistre la tâche `\NTLike\ResetBase` (compte SYSTEM, dix minutes après l'ouverture de session, quinze après un
démarrage). Elle attend la fin de l'OOBE et un redémarrage en attente, abandonne après cinq essais et se supprime une fois le nettoyage fait.
Avant une capture, `prepare-capture.ps1` la termine ou la laisse aux clones ([kit de capture](f-deployment.md#33-kit-de-capture-outputfogcapturekit)).

## Pilotes

### Inspection

`DriverScanner.Scan` lit, par `IPlanInputs`, un fichier .inf ou tous les .inf d'un dossier (sous-dossiers selon
`recurse`). `InfParser` décode le fichier (BOM UTF‑8, UTF‑16 LE/BE avec ou sans BOM, UTF‑32 LE, UTF‑8 strict, sinon
Latin‑1) et l'analyse de façon tolérante : sections fusionnées, commentaires hors guillemets, guillemets doublés,
continuation par `\`, jetons `%clé%` remplacés d'après `[Strings]`, `[Strings.0409]` puis les autres langues.
`InfDriverInfo` en extrait la classe, l'éditeur, `DriverVer`, les catalogues de signature et les architectures déclarées
par les décorations de `[Manufacturer]` (`NTamd64`, `NTx86`, `NTarm64` ; modèles sans décoration : x86 seulement), ou à
défaut par les sections `[DefaultInstall.NTxxx]`.

### Filtrage par architecture et commandes

Si `skipArchitectureMismatch` est actif et que l'architecture de l'image est connue (édition lue par `Get-ImageInfo`),
les .inf qui ne la déclarent pas sont écartés (`NTL-DRV-004`, liste des 10 premiers) ; un .inf illisible est conservé
(`NTL-DRV-007`). Sans rien à écarter, un seul `/Add-Driver /Driver:<dossier> /Recurse` couvre la source ; sinon les
commandes couvrent exactement les pilotes retenus : un sous-dossier sans pilote écarté d'un bloc (`/Recurse`), les .inf
d'un dossier dont aucun pilote de ce niveau n'est écarté par le dossier seul, les autres un par un. Si tout est écarté, la
source est ignorée pour l'image (`NTL-DRV-008`).

### Suppression et options

- `removeDrivers` : motifs sur le nom publié (`oem*.inf`) ou le nom d'origine, appliqués aux images de
  `removeDriverTargets` (install.wim par défaut) par `RemoveDriversAction` avant les ajouts ; un motif sans lettre ni
  chiffre est signalé (`NTL-DRV-010`).
- `removeInboxDrivers` : pilotes fournis avec Windows (voir « Contenu système »), mêmes images.
- `/ForceUnsigned` n'est passé que pour les images x64 (`NTL-DRV-006` sinon), comme le décrit la documentation de DISM.
- Une source non vérifiable (entrées indisponibles, chemin du support ou de l'espace de travail) est passée telle quelle
  (`NTL-DRV-005`).

### Matériel

- **Relevé** : `Export-NtlikeHardware.ps1` (Windows PowerShell 4.0 et suivants, lecture seule, sans droit d'administrateur) lit `Win32_PnPEntity` et
  `SYSTEM\CurrentControlSet\Enum`, donc aussi ce qui n'est plus branché. Dans WinPE, sans PowerShell, `Materiel.vbs` écrit la même liste (`deployment.network.collectHardware`).
- **Importation** (`HardwareImporter`) : liste de NTLike, `pnputil` (texte, CSV, XML), `Get-PnpDevice` (CSV), msinfo32 (`.nfo`), NTLite (XML). Le
  format est reconnu au contenu. `pnputil` est lu dans toute langue : par la forme des valeurs, pas par le nom des champs. Sans liste
  d'identifiants, ils sont déduits de l'instance (`DeviceIds.FromInstance`) et la liste le signale. Une sortie redirigée par l'invite de commandes
  est lue en page de codes 850 ou 1252, selon ses octets.
- **Modèle** : fabricant et nom, `ComputerIdentity` du module N. Une liste relue deux fois ne compte qu'un ordinateur ; un numéro de série factice
  (« Default string », `0123456789`) ne rapproche rien.
- **Liste illisible** : un fichier nommé `.materiel.json` ou `.nfo` qui ne se lit pas est un problème, même trouvé dans un dossier.
- **Disques** : `HardwareDiskTarget` applique `TargetDiskRule` aux disques relevés et dit lequel serait effacé.

### Couverture

`DriverCoverage` classe les pilotes comme Windows, par `0xSSGGTHHH` : signature, fonction, identifiant. À rang égal, la date puis la version.

| Partie | Valeur retenue |
|---|---|
| `SS` | `00` signé, `80` sans signature valide (refusé par DISM sur x64 et ARM64). |
| `GG` | `FeatureScore` du modèle, sinon `FF`. |
| `THHH` | `0000` : identifiants matériels des deux côtés ; `1000` : compatible du pilote ; `2000` : compatible du périphérique ; `3000` : les deux. Plus la place dans la liste. |

- **Section des modèles** : la décoration la plus proche du système (architecture, version, build, produit), comme l'écrit la page
  « INF Manufacturer Section » ; les autres sont ignorées. Un INF d'extension complète le pilote, il ne le remplace pas.
- **Pilotes de Windows** : `DriverDatabase` de l'image. Windows 11 le partage entre deux ruches, `SYSTEM` (démarrage : NVMe, AHCI, USB) et
  `DRIVERS` ; les deux sont lues. Un pilote ajouté sans entrée dans la base est lu dans son `.inf` du magasin. Dans `DeviceIds`, chaque valeur
  porte le nom d'un `.inf` et quatre octets : comment il nomme l'identifiant (`01` matériel, `02` compatible, `03` les deux), son `FeatureScore`,
  puis la place parmi ses compatibles. Vérifié sur la ruche d'une 26200.6584 et les rangs que publie Microsoft : `cdrom.inf`, `GenCdRom`,
  `01 FF 00 00`, rang `00FF0005` ; `input.inf`, `USB\Class_03&SubClass_01`, `02 FF 01 00`, rang `00FF3101`.
- **Générique** : le périphérique n'est servi que par un identifiant de classe (`PCI\CC_0300`…). Le modèle n'est alors pas « Complet ».
- **Images de démarrage** : seuls le stockage et le réseau comptent (`DriverCoverage.Relevant`). Un périphérique que le relevé ne sait pas nommer
  compte si son pilote est de l'une de ces classes.
- Sans image lue, l'état est « À vérifier », jamais « Sans pilote ». De même avec des identifiants déduits de l'instance : ceux de classe, par
  lesquels Windows sert un contrôleur NVMe ou AHCI, y manquent. Le pilote que l'ordinateur emploie répond à leur place s'il est dans l'image.
- **Images traitées** (`PresetCoverage.SourcesOf`) : une source ne compte que dans une image que la construction ouvre (`bootImage`), ou dans le
  `boot.wim` que le kit réseau prépare.
- **Pilotes par modèle de FOG** (`FogModelFolder`) : ils comptent pour Windows installé, sur les seuls postes que l'entrée désigne. `pnputil` refuse
  un pilote sans signature valide, quoi que dise `forceUnsigned`.
- **Architecture** : un ordinateur ARM64 ne compte pas pour une image x64 ou x86, ni l'inverse ; dans le doute, il reste.

Sources : learn.microsoft.com, `how-windows-ranks-driver-packages`, `overview-of-the-driver-selection-process`,
`identifier-score--windows-vista-and-later-`, `driver-rank-information-in-the-setupapi-log`, `inf-manufacturer-section`,
`using-an-extension-inf-file`, `code-signing-validate`.

### Tri, signature, export

- `onlyForHardware` (source ou pack) : pilotes inutiles au matériel de `drivers.hardware` écartés, image par image. Gardés aussi : extensions d'un pilote gardé,
  cibles de `CopyINF` et `AddComponent` d'un pilote gardé, `.inf` illisibles, bus que le relevé ne pouvait pas voir : son, HID et composants
  logiciels d'une liste faite dans WinPE, ou d'un ordinateur dont un périphérique attend encore son pilote (codes 1 et 28).
  Avec des identifiants déduits de l'instance, un `.inf` reste si rien ne le contredit : même `VEN` et `DEV`, ou classe seule.
  Une liste illisible lève le filtre (`NTL-DRV-034`) : ses ordinateurs perdraient leurs pilotes.
- `skipDuplicates` : même nom, même éditeur, même classe ; la date la plus récente reste, puis la version. Un ancien pilote qui reconnaît
  un identifiant de plus est gardé, et un pilote mal signé n'en remplace jamais un bien signé. DISM copie chaque pilote dans le magasin : aucun
  lien physique n'y survivrait, seul un pilote en moins allège l'image.
- La taille annoncée est celle des fichiers qu'aucun pilote gardé n'emploie.
- Signature : PKCS #7 du catalogue, empreinte du `.inf`, nature d'après l'usage étendu (`1.3.6.1.4.1.311.10.3.5` WHQL, `…10.3.5.1` attestation,
  `…10.3.6` Windows). La chaîne n'est contrôlée que sous Windows.
- `DriverExport` : `/Export-Driver` puis classement par classe ; « seulement ceux employés » compare avec une liste de matériel, comme pour un poste
  puis comme pour un serveur : la liste ne dit pas ce qu'est l'ordinateur, et des pilotes n'ont que des sections de serveur (`NTamd64.10.0.3`).
- `VerifyDriversAction` : après la construction, couverture relue dans chaque image montée, une ligne de rapport par modèle ; seul un périphérique
  sans pilote donne un avertissement. L'étape suit l'image gardée (`updates.keepServicedImage`) : changer la liste ne refait pas l'image.
- Rapport : `/Add-Driver` donne une ligne par pilote ajouté ou refusé. Un refus n'arrête jamais l'étape ; une réponse de DISM interrompue, si.

## Codes de problèmes

La plage `0xx` est réservée à la planification ; la validation du preset (module I) utilise `1xx`.

| Code | Gravité | Sens |
|---|---|---|
| `NTL-COMP-001` | Avertissement | Motif qui retire un composant dont Windows dépend. |
| `NTL-COMP-002` | Avertissement | Motif qui supprime un composant risqué ou dangereux. |
| `NTL-COMP-003` | Avertissement | Motif presque sans partie fixe. |
| `NTL-COMP-004` / `005` | Erreur / Avertissement | Chemin à supprimer invalide / indispensable. |
| `NTL-COMP-006` | — | N'est plus signalé (`NTL-COMP-108` du module I). |
| `NTL-COMP-007` / `012` | Erreur | Joker dans une fonctionnalité / une capacité à ajouter. |
| `NTL-COMP-008` | Avertissement (erreur pour NetFx3) | `{media}` sans support : `/Source` omis. |
| `NTL-COMP-009` | Avertissement | NetFx3 n'est plus une fonctionnalité sur cette build. |
| `NTL-COMP-010` / `011` | Erreur / Information | Identité de capacité incomplète / complétée d'après le catalogue. |
| `NTL-COMP-013` | Avertissement | Capacités ajoutées sans source. |
| `NTL-COMP-014` / `015` / `016` | Erreur / Avertissement / Erreur | Application : fichier introuvable / extension inattendue / chemin vide. |
| `NTL-COMP-017` | Avertissement | Dossier source introuvable. |
| `NTL-COMP-018` | Avertissement | Composant requis par winget supprimé alors que la post-installation utilise winget. |
| `NTL-COMP-019` | Avertissement | Winre.wim supprimé après avoir été traité. |
| `NTL-COMP-020` | Information | Application provisionnée sans dépendance déclarée. |
| `NTL-COMP-021` | Erreur | Configuration de Sysmon introuvable. |
| `NTL-COMP-022` | Avertissement | Version ou édition de Windows qui ignore la stratégie de `blockAppsReturn` (`AppsReturnPolicy`) : rien n'est écrit, sauf sur une 24H2 d'avant avril 2026, qui la lira une fois à jour. |
| `NTL-UPD-001` / `002` | Erreur | Paquet sans chemin / introuvable (ou `{media}` sans support). |
| `NTL-UPD-003` | Erreur (avertissement si non vérifiable) | Extension autre que .msu/.cab ; Setup DU qui n'est pas un .cab. |
| `NTL-UPD-004` | Avertissement | Dossier sans .msu ni .cab. |
| `NTL-UPD-005` | Information / Avertissement | Paquets non applicables à l'image / à aucune cible. |
| `NTL-UPD-006` | Avertissement | Architecture différente de l'image (ou du support pour le Setup DU). |
| `NTL-UPD-007` | Avertissement | Type non reconnu (traité comme « autre »). |
| `NTL-UPD-008` | Avertissement | Plusieurs mises à jour cumulatives avant 24H2. |
| `NTL-UPD-009` | Information | Dossier non parcouru, passé tel quel à DISM. |
| `NTL-UPD-010` | Avertissement | Setup DU sans support. |
| `NTL-UPD-011` | Avertissement | `/ResetBase` : mises à jour non désinstallables. |
| `NTL-UPD-012` / `013` | Information | Nettoyage avancé / .NET reporté après NetFx3. |
| `NTL-UPD-014` | Information | WinRE : cumulative ajoutée pour sa pile de maintenance seulement. |
| `NTL-UPD-015` | Information | Capacités ajoutées avant la mise à jour cumulative. |
| `NTL-UPD-016` | Avertissement | Mise à jour cumulative cible ambiguë. |
| `NTL-UPD-017` | Information | Cible et points de contrôle copiés dans un dossier dédié. |
| `NTL-UPD-018` | Information | Mise à jour cumulative appliquée de nouveau après NetFx3. |
| `NTL-UPD-019` | Avertissement | Setup DU développé sans que boot.wim (index 2), dont setup.exe et setuphost.exe doivent être les mêmes, soit traité. |
| `NTL-DRV-001` / `002` | Erreur | Source sans chemin / introuvable (ou `{media}` sans support). |
| `NTL-DRV-003` | Avertissement | Dossier sans .inf. |
| `NTL-DRV-004` / `008` | Avertissement | Pilotes écartés pour l'architecture / tous écartés. |
| `NTL-DRV-005` | Information | Source non inspectée. |
| `NTL-DRV-006` | Avertissement | `/ForceUnsigned` ignoré (image non x64). |
| `NTL-DRV-007` | Avertissement | .inf illisible, conservé. |
| `NTL-DRV-009` | Erreur | Fichier qui n'est pas un .inf. |
| `NTL-DRV-010` | Avertissement | Motif qui retire tous les pilotes tiers. |
| `NTL-DRV-032` | Avertissement | Pilotes sans signature valide : DISM les refusera (images x64 et ARM64). Aussi pour un dossier de pilotes par modèle de FOG. |
| `NTL-DRV-033` | Information | Pilotes écartés, sans usage pour le matériel importé (nombre, taille, noms). |
| `NTL-DRV-034` | Avertissement | Liste de matériel introuvable ou non reconnue, alors qu'un filtre en dépend : tous les pilotes sont ajoutés. |
| `NTL-DRV-035` | Avertissement | Aucun pilote de la source ne sert au matériel importé dans cette image. |
| `NTL-DRV-036` | Information | Exemplaires en trop d'un même pilote écartés. |
| `NTL-DRV-037` | Avertissement | Liste de matériel ignorée : seule la vérification de l'image en dépend. |
| `NTL-DRV-038` | Information | Le kit réseau relève le matériel : le compte du partage doit pouvoir écrire dans `Materiel`. |

Un message tient en une phrase de 120 caractères au plus ; l'explication est dans `ValidationIssue.Detail`.
Les problèmes sont dédoublonnés (gravité, code, message et chemin) : une même source signalée pour plusieurs éditions
n'apparaît qu'une fois.

## API publique pour la CLI et l'interface graphique

| Membre | Usage |
|---|---|
| `ComponentCatalogs.Appx`, `.Capabilities`, `.Features`, `.Packages`, `.All`, `.Find(id)`, `.EntriesFor(kind)` | Catalogues intégrés (listes à cocher, info-bulles, recherche). |
| `XxxCatalog.Find(id)`, `FindByName(name)`, `ForBuild(build)`, `Entries`, `FromJson(json)` | Accès à un catalogue ; filtrage par build ; catalogue personnalisé. |
| `ComponentCatalogEntry.PresetPatterns` | Motifs à écrire dans le preset pour une entrée cochée. |
| `ComponentCatalogEntry.Protected`, `Risk`, `WarnsOnRemoval`, `Notes` | Afficher un avertissement. |
| `CatalogMatcher.FindEntries(kind, pattern)`, `Matches(entry, pattern)` | Entrées touchées par un motif saisi (aperçu). |
| `CatalogMatcher.FindProtectedConflicts(kind, patterns)` | Avertissement sur un motif dangereux dans l'éditeur. |
| `CatalogMatcher.IsTooBroad(pattern)`, `NormalizePatterns(patterns)` | Validation de saisie. |
| `CatalogMatcher.FindEntry(AppxPackageInfo / CapabilityInfo / FeatureInfo / PackageInfo)`, `FindAppx`, `FindCapability`, `FindFeature`, `FindPackage` | Enrichir l'inventaire DISM d'une image montée (nom français, risque). |
| `BundleCatalog.Default` (`Entries`, `Find(id)`), `BundleExpansion.Contents(bundle)`, `Apply(preset)` | Ensembles, leur contenu avec ceux qu'ils demandent, preset complété. |
| `RemovalCoverage.Of(bundle, preset)`, `Bundles(preset)`, `CatalogEntries(preset)` | État d'une case à cocher (rien, en partie, en entier) ; entrées de catalogue retirées. |
| `RemovalCoverage.Services`, `Tasks`, `SystemApps`, `Packages`, `InboxDrivers`, `Drivers`, `Removed(items, patterns, names)` | Éléments d'un inventaire que retirent des motifs. |
| `RemovalPatterns.Parse(patterns)` (`Match`, `IsKept`), `ToKeep`, `Bare`, `IsKeep` | Lire et composer les motifs `!`. |
| `RemovalLists.All`, `Of(preset, list)`, `PathOf(list)`, `NameProblem(list, pattern)` | Parcourir les listes de retrait, vérifier une saisie. |
| `EffectiveRemovals.Of(preset)` (`Preset`, `Kept`, `Excluded`, `Functions`), `Allows(level, list)`, `LabelOf(level)` | Retraits réellement faits, ce qui est conservé et pour quelle fonction, ce que le niveau écarte. |
| `ProtectionCatalog.Default` (`Entries`, `Find(id)`, `Resolve(ids)`) | Fonctions protégeables, avec celles qu'elles demandent. |
| `ProtectionReport.Read(files, layout, index)` | Résultat du contrôle d'une édition ; null s'il n'a pas eu lieu. |
| `DependencyGraph.From(facts)`, `Catalog` (`Find`, `DependsOn`, `RequiredBy`, `AllNeeds`, `AllDependents`, `Broken`) | Liens entre éléments. |
| `ComponentCatalogValidator.Validate(entries, kind)` | Problèmes d'un catalogue personnalisé. |
| `ImagePathGuard.Check(path)` | Valider un chemin à supprimer pendant la saisie (`ImagePathCheck.IsAllowed`, `Problem`). |
| `ComponentPlanner.RemoveComponents(context)`, `EnableFeatures(context)`, `ProvisionApps(context)`, `EnablesNetFx3(preset)` | Planification (appelée par `PlanBuilder`). |
| `UpdatePlanner.IntegrateUpdates(context)`, `Cleanup(context)`, `CombinedPackageModuleNotFound` | Planification des mises à jour. |
| `UpdateClassifier.Classify(path, kind, root)`, `ClassifyFolder`, `AppliesTo`, `ApplicableTargets`, `KindLabel`, `OrderWinPEComponents` | Afficher le type détecté d'un fichier et les images concernées avant la construction. |
| `UpdateFileInfo` | `Kind`, `KindSource`, `KbNumber`, `Architecture`, `Language`, `Display`. |
| `DriverPlanner.AddDrivers(context)`, `RemoveInboxDrivers(context)` | Planification des pilotes. |
| `DriverScanner.Scan(inputs, path, recurse)`, `ReadInf(inputs, path)` | Liste des pilotes d'une source (classe, éditeur, version, architectures, anomalies). |
| `InfParser.Parse(text)`, `InfParser.Decode(bytes)`, `InfDocument`, `InfDriverInfo.FromDocument`, `InfDriverInfo.ParseDecoration` | Lecture d'INF. |
| `HardwareScripts.Export()`, `WinPE()` ; `IHardwareCollector.ReadAsync` | Scripts de relevé, relevé de cet ordinateur. |
| `HardwareImporter.Read(octets, nom)`, `HardwareLibrary.Read(inputs, chemins)`, `HardwareList.Merge` | Listes de matériel. |
| `PresetCoverage.Of(request, inputs)`, `DriverCoverage.Of(modèle, images)` | Couverture d'un preset, ou de pilotes quelconques. |
| `ImageDrivers.ReadAsync(inventory, racine)` | Pilotes et système d'une image montée. |
| `DriverSelection.NotNeeded`, `Duplicates`, `SizeOf` | Pilotes à écarter et place gagnée. |
| `DriverSignatureReader`, `DriverSignature.TextOf` | Signature d'un pilote. |
| `DriverExport.RunAsync` | Export d'un ordinateur ou d'une image. |
| `ComponentIssueCodes`, `UpdateIssueCodes`, `DriverIssueCodes` | Constantes des codes (filtrage, aide contextuelle). |

Les catalogues intégrés sont chargés une fois, de façon sûre entre fils ; les autres membres sont sans état.

### Exemples

```csharp
// Aperçu d'un motif saisi dans l'éditeur de suppression d'applications.
var conflicts = CatalogMatcher.FindProtectedConflicts(ComponentKind.Appx, [pattern]);
var touched = CatalogMatcher.FindEntries(ComponentKind.Appx, pattern);

// Type détecté d'une mise à jour déposée par l'utilisateur.
var info = UpdateClassifier.Classify(@"D:\Updates\LCU\windows11.0-kb5048667-x64.msu", UpdateKind.Auto, @"D:\Updates");
var label = UpdateClassifier.KindLabel(info.Kind);           // « mise à jour cumulative »
var images = UpdateClassifier.ApplicableTargets(info.Kind);  // ImageTargets.All (install.wim, WinRE, boot.wim)

// Pilotes d'un dossier, avant la construction.
var scan = DriverScanner.Scan(PhysicalPlanInputs.Instance, @"D:\Drivers", recurse: true);
var x64Only = scan.Drivers.Where(d => d.SupportsArchitecture(ImageArchitecture.Amd64) != false);
```

## Ajouts au preset

Additifs, avec des valeurs par défaut qui conservent le comportement précédent (`Presets/ComponentOptions.cs`) :

| Membre | Défaut | Rôle |
|---|---|---|
| `UpdatePackage.Kind` (`UpdateKind`) | `Auto` | Type du paquet quand le nom ne suffit pas (Safe OS, Setup DU, pile de maintenance autonome…). |
| `UpdatePackage.Recurse` | `true` | Parcours des sous-dossiers d'un dossier inspecté. |
| `UpdateKind` (énumération) | — | `Auto`, `ServicingStack`, `Cumulative`, `Checkpoint`, `Enablement`, `DotNet`, `SafeOS`, `SetupDynamicUpdate`, `LanguagePack`, `FeatureOnDemand`, `WinPEComponent`, `Other`. |
| `DriverOptions.RemoveDriverTargets` (`ImageTargets`) | `Install` | Images où `removeDrivers` s'applique. |

## Sécurité

- Aucun accès direct au disque à la planification : toutes les lectures passent par `IPlanInputs` ; les fichiers INF
  sont des données non fiables, analysées sans évaluation ni exécution (un fichier est lu en entier en mémoire).
- `removePaths` refuse les chemins hors de l'image (absolus, `..`, UNC, liens de compatibilité de Windows, noms 8.3) ; la
  suppression par joker ne suit aucun lien. Les scripts n'écrivent que dans les ruches montées (`NTLIKE_*`) et sous le dossier de
  montage.
- Les scripts PowerShell générés (copie des points de contrôle, suppression par joker) ciblent Windows PowerShell 5.1,
  utilisent `-LiteralPath`, des littéraux entre apostrophes échappés et des fins de ligne CRLF ; ils sont validés par
  les tests. Les sorties d'erreur d'`icacls` n'interrompent pas le script (comportement de PowerShell 5.1 avec sortie
  redirigée), la suppression elle-même reste stricte. Les apostrophes typographiques (`‘ ’ ‚ ‛`), que PowerShell traite
  comme des apostrophes et que l'on trouve dans des noms de fichiers français, sont doublées elles aussi.
- `expand.exe` et `icacls.exe` sont ceux du système (`IToolLocator.ExpandPath` et `IcaclsPath`, chemins complets sous
  Windows) : un programme homonyme du `PATH` (Cygwin, Git…) ne peut pas les remplacer.
- `/ForceUnsigned` et `/ResetBase` ne sont jamais ajoutés implicitement ; `/ResetBase` est signalé.
- Les arguments de ligne de commande passent par `DismArgs` et `CommandLine.QuoteAlways` (expand.exe).

## Limites

- **Ordre et procédures** : fondés sur la documentation Microsoft de la mise à jour dynamique et sur l'exemple de script
  associé, consultés indirectement (résumés de recherche) ; la nouvelle application de la mise à jour cumulative après
  NetFx3 suit la pratique de W10UI et une remarque de cet exemple (confiance moyenne).
- **WinRE et points de contrôle** : l'effet de points de contrôle placés à côté du paquet n'a pas été observé ; le paquet
  est isolé par précaution, au prix d'une copie possible de plusieurs gigaoctets.
- **Gestionnaires de démarrage du support** : NTLike copie ceux de boot.wim vers le support, comme l'exemple Microsoft de mise à
  jour dynamique (module H, `iso.bootfiles`).
- **Classification par le nom** : une pile de maintenance autonome, un Safe OS ou un Setup DU nommés seulement
  `windowsXX.0-kbNNNNNNN-…` ne sont reconnus que par un dossier explicite ou `kind`. Les mises à jour Hotpatch ne doivent
  pas être intégrées hors ligne : NTLike ne peut pas les reconnaître à leur nom.
- **Paquets .msu non inspectés par le plan** : le contenu des .msu (conteneur CAB ou WIM, métadonnées des points de contrôle) n'est
  pas lu avant la construction, et `/Get-PackageInfo` refuse les .msu ; la cible est déduite des numéros KB. Les .msu sont toujours passés entiers
  à `/Add-Package` : la pile de maintenance n'en est jamais extraite par expand.exe, inutilisable sur un conteneur WIM.
- **Architecture** : sans édition connue (`KnownImages`), aucun filtrage n'a lieu. Les modèles INF sans décoration sont
  considérés x86 seulement ; les plateformes ia64 et arm 32 bits ne sont pas reconnues.
- **Couverture** : `tests/EndToEnd/Test-Drivers.ps1` la compare à un Windows en marche (même pilote et même rang pour chaque périphérique de deux
  Windows Server 2025 virtuels) et aux pilotes d'une vraie image 25H2. Jamais essayée sur un vrai PC.
- **Pilotes de boot.wim et de WinRE** : connus seulement une fois l'image montée.
- **XML de `pnputil` et de NTLite** : formats non documentés, lus de façon tolérante.
- **NetFx3** : la limite de build 27964 est de confiance moyenne ; sur les builds suivantes l'activation est tentée sans
  bloquer le plan.
- **Nettoyage** : W10UI ajuste des valeurs de `SideBySide\Configuration` (ex. `DisableResetbase`) autour du nettoyage ;
  NTLike ne le fait pas (domaine du registre), l'effet de `/ResetBase` peut donc différer selon les versions (non vérifié).
- **Mises à jour** : la lecture des identités, le cache, Defender et l'image gardée n'ont été essayés que sur des fichiers fabriqués et sur la liste
  CBS d'une vraie image. `tests/EndToEnd/Test-Updates.ps1` les essaie sur une vraie image.
- **Suppressions** : les motifs sont résolus à l'exécution ; la planification ne peut signaler que les composants connus du
  catalogue et de `CriticalContent`.
- **Ensembles** : noms relevés dans Windows 11 Entreprise 25H2 (x64) ; ceux de Windows 10 et de Windows Server viennent des
  catalogues et de listes publiques, sans contrôle sur une image.
- **Tâches désactivées** : une tâche créée après la post-installation ne l'est pas ; quelques tâches protégées refusent d'être
  désactivées (avertissement dans le journal).
- **Dépendances et protections** : les liens des services ont été lus dans les ruches d'une vraie image ; ceux des paquets (`.mum`, format non
  documenté), des applications et le second passage n'ont été essayés que sur de faux manifestes. `tests/EndToEnd/Test-Protection.ps1` les
  compare avec une vraie image.
- **Fonctions protégées** : le catalogue ne connaît que ce qu'il cite et les dépendances déclarées ; un programme peut en avoir d'autres.
- **Magasin réduit** : la liste de ce que garde `trimComponentStore` n'a pas été essayée sur une installation réelle.

## Demandes d'évolution du socle

| Demande | Suite donnée |
|---|---|
| Plusieurs noms par commande DISM (`/Enable-Feature`, `/Add-Capability`) | **Non retenu** : un seul nom inconnu ou en échec ferait échouer toute la commande et empêcherait de savoir lequel. Un élément par commande reste la règle, au prix de quelques démarrages de DISM. |
| Emplacement d'`expand.exe` dans `IToolLocator` | Fait (`ExpandPath`). |
| Information « première édition » partagée | Fait (`PlanContext.EditionOrdinal`, `IsFirstEdition`, `IsLastEdition`). |
| `TestContexts.Create` avec un `WimImageInfo` | Fait (paramètre facultatif `info`). |
| `docs/presets.schema.json` régénéré avec les ajouts au preset | Fait. |

## Données tierces

Les noms techniques des composants (noms de paquets, de capacités et de fonctionnalités) sont des identifiants de Windows,
recoupés entre plusieurs sources (documentation Microsoft, outils libres). Données reprises :

- noms français d'applications (44 sur 78) : Win11Debloat, `Config/Languages/fr-FR/Apps.json` — licence MIT,
  Copyright (c) 2020 Raphire ;
- motif `*Windows-MediaPlayer*` du paquet Lecteur Windows Media : Windows Desktop Optimization Tool — licence MIT,
  Copyright (c) 2025 The Virtual Desktop Team ;
- listes d'applications et de capacités recoupées avec unattend-generator (MIT, Copyright (c) 2024-2026 Christoph
  Schneegans) et winutil (MIT, Copyright (c) 2022 CT Tech Group LLC).

Winhance (PolyForm Shield), tiny11builder et W10UI (sans licence) ont seulement servi à recouper des faits ; aucune donnée
ni aucun code n'en est repris.

## Tests

`Components/Offline` exécute les scripts du contenu système sous `pwsh`, sur un dossier et un registre en mémoire ; les fonctions
natives de `Common.ps1` ne sont essayées que sous Windows, avec des droits d'administrateur. Le reste de
`tests/Ntlike.Core.Tests/Components`, `Updates` et `Drivers` : intégrité et validation des catalogues, correspondance des
motifs et conflits protégés, contrôle des chemins, lignes de commande DISM de référence (fonctionnalités, capacités,
applications, paquets, pilotes, nettoyage, expand.exe), classification des mises à jour, ordres install/WinRE/boot,
procédure des points de contrôle, isolement du paquet pour WinRE et scripts de copie (syntaxe PowerShell 5.1 vérifiée ;
celui de `setup-files` est aussi exécuté sous `pwsh`), ordre manuel, Setup DU,
lecture d'INF (encodages, commentaires, continuation, chaînes), couverture des pilotes retenus, filtrage des cibles,
chemins d'erreur et intégration dans `PlanBuilder`. Ces tests n'utilisent ni Windows, ni DISM.
