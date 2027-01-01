# Module B — Registre hors ligne, réglages, services, fichiers et informations OEM

Ce module transforme les sections `Registry`, `Services` et `Settings` (fichiers, dossier `$OEM$`, menu Démarrer,
informations et logo OEM) du preset en étapes de plan, ainsi que deux options rattachées au registre :
`Components.UnhidePackages` (démasquage des paquets CBS) et `BootImage.BypassHardwareRequirements` (LabConfig dans
boot.wim). Il fournit aussi l'écriture native du registre utilisée par l'exécuteur sous Windows.

Tous les planificateurs sont **purs** : aucune lecture du disque hors de `PlanContext.Inputs`, aucune écriture.

## Fichiers du module

| Emplacement | Contenu |
|---|---|
| `src/Ntlike.Core/Registry/OfflineRegistryTranslator.cs` | Traduction des clés « en ligne » vers les ruches chargées `HKLM\NTLIKE_*`. |
| `src/Ntlike.Core/Registry/RegFileParser.cs` | Analyseur complet des fichiers .reg (REGEDIT4 et version 5.00). |
| `src/Ntlike.Core/Registry/RegistryValueEncoder.cs` | Validation et encodage binaire des valeurs (types `REG_*`). |
| `src/Ntlike.Core/Registry/TweakCatalog.cs`, `WindowsEditions.cs` | Catalogue des réglages, résolution par build, édition et variante. |
| `src/Ntlike.Core/Registry/ServiceCatalog.cs` | Catalogue des services. |
| `src/Ntlike.Core/Registry/RegistryPlanner.cs` | Étapes de registre (édition installée, paquets CBS, boot.wim). |
| `src/Ntlike.Core/Registry/IRegistryEditor.cs` | Contrat d'écriture native, `ControlSetResolver`, `InMemoryRegistryEditor` (tests, simulation). |
| `src/Ntlike.Core/Registry/CbsPackages.cs` | Démasquage des paquets CBS par `IRegistryEditor` (`CbsUnhideResult`). |
| `src/Ntlike.Core/Registry/RegFileWriter.cs`, `RegCommands.cs` | Écriture des fichiers .reg ; commandes reg.exe et reconnaissance des chargements `HKLM\NTLIKE_*`. |
| `src/Ntlike.Core/Registry/UserClassesHookBuilder.cs` | Extrait PowerShell de première ouverture de session (`HKCU\Software\Classes`). |
| `src/Ntlike.Core/Registry/RegistryIssueCodes.cs` | Codes `NTL-REG-*`, `NTL-SVC-*`, `NTL-FILE-*`. |
| `src/Ntlike.Core/Registry/PowerShellSyntax.cs` (interne) | Guillemets, tableaux et fins de ligne PowerShell 5.1. |
| `src/Ntlike.Core/Files/FilesPlanner.cs`, `ImageDestinations.cs` | Copies de fichiers, `$OEM$`, menu Démarrer, logo OEM ; règles de destination. |
| `src/Ntlike.Core/Catalog/Data/tweaks.json`, `services.json` | Données des catalogues (ressources incorporées). |
| `src/Ntlike.Core/Templates/Registry/UnhidePackages.ps1`, `MergeOemFolder.ps1` | Modèles de scripts (CRLF, PowerShell 5.1). |
| `src/Ntlike.Platform.Windows/Registry/**` | `NativeRegistryEditor` (implémentation Windows de `IRegistryEditor`). |
| `tests/Ntlike.Core.Tests/Registry/**`, `Files/**`, `Platform/Registry/**` | Tests (Linux, hors ligne, sans Windows ni DISM). |

Les modèles partagés sont dans `RegistryModels.cs` (`RegistryOperation`, `OfflineHives`) et `Planning/PlanActions.cs`.

## Place dans le plan

| Appel de `PlanBuilder` | Cible | Phase | Étape(s) |
|---|---|---|---|
| `RegistryPlanner.UnhidePackages` (après le montage, avant le retrait des composants) | install.wim | `RemoveComponents` | `install#N:unhide-packages:NNN` |
| `RegistryPlanner.ApplyRegistry` (après pilotes et WinRE) | install.wim | `Registry` | `install#N:registry:NNN` |
| `FilesPlanner.CopyFiles` (après les paramètres DISM) | install.wim | `Files` | `files`, `oem-folder`, `start-layout`, `oem-logo` |
| `RegistryPlanner.ApplyBootImageRegistry` (boot.wim, si `BootImage.Enabled` et support complet) | boot.wim #2 | `BootImage` | `boot#2:labconfig:NNN` |

Les autres cibles (WinRE, Windows PE de boot.wim #1, kit) ne reçoivent aucune étape de ce module.

## Conception

### Traduction des clés (`OfflineRegistryTranslator`)

Les presets, catalogues et fichiers .reg décrivent les clés comme sur un système démarré ; le traducteur les ramène aux
ruches de l'image montée (`OfflineHives.MountedRoot`) :

| Clé « en ligne » | Destination hors ligne |
|---|---|
| `HKLM\SOFTWARE\…` | `HKLM\NTLIKE_SOFTWARE\…` |
| `HKCR\…` (classes machine) | `HKLM\NTLIKE_SOFTWARE\Classes\…` |
| `HKLM\SYSTEM\CurrentControlSet\…` | `HKLM\NTLIKE_SYSTEM\{ControlSet}\…` (jeton résolu à l'exécution d'après `Select\Current`) |
| `HKLM\SYSTEM\ControlSet00N\…` | conservé tel quel, information `NTL-REG-003` |
| `HKLM\SYSTEM\Setup`, `Select`… | `HKLM\NTLIKE_SYSTEM\…` |
| `HKCU\…` | profil par défaut `Users\Default\NTUSER.DAT` → `HKLM\NTLIKE_DEFAULTUSER\…` |
| `HKCU\Software\Classes\…` | **pas de ruche hors ligne** (UsrClass.dat) : extrait de première ouverture de session |
| `HKU\.DEFAULT\…`, `HKU\S-1-5-18\…` | ruche DEFAULT → `HKLM\NTLIKE_DEFAULT\…` |
| SAM, SECURITY, HARDWARE, COMPONENTS, DRIVERS, BCD, HKCC, autres profils de `HKU` | erreur `NTL-REG-002` |

- Racines courtes ou longues, insensibles à la casse ; préfixes `Computer\`, `Ordinateur\`, `Registry::` et suffixe `:`
  (lecteur PowerShell) acceptés ; séparateurs superflus ignorés ; clé vide ou mal formée : `NTL-REG-001`.
- `/` est un **caractère du nom** (`…\Ciphers\RC4 128/128`, `…\Content Type\text/xml`). Il ne sépare que dans une clé saisie
  sans aucun `\` (`HKLM/SOFTWARE/…`), jamais dans un fichier .reg (`forwardSlashIsSeparator: false`). Au-delà du traducteur, `/` est toujours un
  caractère ordinaire : `RegFileWriter`, `InMemoryRegistryEditor`, l'écriture native et le script exporté le conservent.
- Le paramètre `scope` sépare les ruches d'une autre image : boot.wim utilise `PE` (`HKLM\NTLIKE_PE_SYSTEM`).
- La suppression d'une racine de ruche ou d'une clé structurante (`Microsoft\Windows`, jeu de contrôle, `Services`,
  `Control`, `Select`, `Setup`, `Software\Classes`…) est signalée (`NTL-REG-007`) puis appliquée ; seule la racine d'une ruche est refusée (`NTL-REG-005`).

### Étape de registre de l'édition installée (`RegistryPlanner.ApplyRegistry`)

Une seule étape par édition : chargement des ruches nécessaires (`RegCommands.Load`, ordre de `OfflineHiveKind`), une
`ApplyRegistryAction` (vérification après écriture activée), puis déchargement dans `Finally` dans l'ordre inverse
(`RegCommands.Unload`, 5 tentatives espacées de 2 s), même en cas d'échec. Les opérations sont appliquées dans cet ordre,
la dernière écriture l'emportant :

1. **Réglages du catalogue** (`Registry.Tweaks`) — commentaire `Réglage <id>`.
2. **Fichiers .reg** (`Registry.RegFiles`) — commentaire `Fichier <nom>` ; chemin relatif résolu depuis le dossier du preset.
3. **Opérations personnalisées** (`Registry.Operations`) — validées par `RegistryValueEncoder.Validate`.
4. **Services** (`Services.Changes`) — commentaire `Service <nom> : <mode>`.
5. **Informations OEM** (`Settings.Oem`).

Le titre de l'étape énumère les sources présentes (« Registre hors ligne : réglages, services »). Les opérations
`HKCU\Software\Classes` sont confiées à `Contributions.UserFirstLogonHooks` (`UserClassesHookBuilder`, étape `Final`,
écriture par `[Microsoft.Win32.Registry]::CurrentUser`, sans élévation) avec l'information `NTL-REG-004`. Si aucune
opération hors ligne ne reste, aucune étape n'est produite (aucune ruche chargée inutilement).

### Réglages (`tweaks.json`, `TweakCatalog`)

Chaque entrée hérite de `CatalogEntry` (`id` stable, `name`/`description` en français, `category`, `risk`,
`minBuild`/`maxBuild`, `notes`) et ajoute :

| Propriété | Rôle |
|---|---|
| `operations` | Opérations « en ligne » par défaut. |
| `variants` | Opérations propres à des familles d'éditions (`Home`, `Professional`, `Enterprise`, `Education`, `Server`, `Client`), première variante correspondante retenue. |
| `editions` | Familles concernées ; ailleurs, réglage ignoré (`NTL-REG-013`). |
| `ucpdProtected` | Valeur protégée par UCPD (avertissement `NTL-REG-014`). |
| `setupCompleteScript` | Partie en ligne (PowerShell 5.1), ajoutée à `Contributions.SetupCompleteHooks` (étape `Early`, ordre `100 + position`). |
| `conflicts` | Réglages incompatibles (`NTL-REG-015`, le dernier appliqué l'emporte). |
| `revert` | Valeurs de Windows, quand supprimer celles du réglage ne suffit pas. |
| `irreversible` | Le réglage ne peut pas être annulé dans l'image. |
| `source` | Origine de l'information, non affichée. |
| `recommended` | Sélection proposée par défaut dans l'interface. |
| `applyWarning` | Mise en garde affichée à la sélection (`NTL-REG-016`). |

- Identifiants : `<catégorie>.<nom>` en kebab-case (ex. `privacy.disable-telemetry`). Les **35 identifiants canoniques**
  (`TweakCatalog.CanonicalIds`) sont garantis ; le catalogue compte 385 entrées réparties en 20 catégories.
- `GetRevertOperations()` rend les valeurs de Windows : opérations de `revert`, puis suppression des autres valeurs écrites et
  des clés créées. Liste vide si `irreversible`.
- Chaque entrée cite sa source dans `source`, ou dans `notes` sous la forme « Réf. Rnn » (tableau 4 de
  `docs/dev/research/catalogs.md`).
  Seuls des faits sourcés y figurent ; les données viennent de notes de recherche, aucun code tiers n'est copié.
- Résolution (`TweakEntry.Resolve(build, info)`) : plage de builds (`NTL-REG-011`), éditions et variantes. Édition
  inconnue : la variante par défaut (la plus sûre) est appliquée et les restrictions ne sont pas vérifiées (`NTL-REG-012`).
  Exemple : `privacy.disable-telemetry` écrit `AllowTelemetry=0` sur Enterprise/Education/Server et `1` sur les autres
  éditions (seule valeur honorée).
- Les réglages risqués ou dangereux produisent `NTL-REG-017` ; un identifiant inconnu est une erreur (`NTL-REG-010`), un
  doublon une information (`NTL-REG-018`).
- `TweakCatalog.Validate` (appelé au chargement) vérifie la forme et l'unicité des identifiants, le nom, la catégorie et
  le risque, la cohérence des builds, des variantes et des conflits, et la validité et la traduction de chaque opération
  (`ControlSet00N` explicite refusé). Les tests d'intégrité complètent ces contrôles (descriptions, références « Réf. »,
  identifiants canoniques).

### Fichiers .reg (`RegFileParser`)

- Analyse du texte déjà décodé par `PlanInputText` (BOM UTF-16/UTF-8, sinon UTF-8 ; un fichier `REGEDIT4` non UTF-8 est
  relu en Windows-1252, information `NTL-REG-025`).
- Pris en charge : en-têtes `Windows Registry Editor Version 5.00` et `REGEDIT4`, `[CLÉ]`, `[-CLÉ]`, `"nom"=-`, `@=`,
  chaînes avec `\\` et `\"`, sur plusieurs lignes si elles contiennent des sauts de ligne (écrits tels quels par regedit), `dword:`, `hex:`, `hex(0)` à `hex(b)` (`hex(2)`/`hex(7)` décodés en UTF-16 LE ou ANSI selon
  le format, `hex(b)` QWORD), lignes de continuation, commentaires `;`, fins de ligne CR/LF/CRLF.
- Une section sans valeur produit `CreateKey` (comme regedit) ; `hex(5)`, `hex(6)`, `hex(8)` à `hex(a)` et les types
  inconnus ne sont pas représentables : valeur ignorée avec un avertissement.
- Chaque diagnostic porte sa ligne ; l'analyse continue pour tout signaler (au plus 200). Le planificateur les convertit en
  `NTL-REG-022` (erreur, « fichier, ligne N : … ») et `NTL-REG-023` (avertissement). Fichier vide : `NTL-REG-024`.
- Les fichiers doivent être lisibles **à la planification** : leurs clés doivent être traduites vers l'image (`NTL-REG-020`
  si les entrées sont indisponibles, `NTL-REG-021` si le fichier est introuvable).
- Aller-retour vérifié par les tests : `RegFileWriter.Write` puis `RegFileParser.Parse` restituent les mêmes opérations.

### Opérations personnalisées (`registry.operations`)

- `RegistryOperation` : clé « en ligne », nom, type, donnée texte (`Data`), commentaire et deux indicateurs.
- `OnlyIfKeyExists` : opération ignorée si la clé est absente de la ruche.
- `Sensitive` : la donnée est un secret (mot de passe, clé de produit, jeton). Elle est masquée dans `ToString()`, les
  problèmes de planification (`NTL-REG-005`), les journaux et l'aperçu ; le script exporté la demande au lancement
  (`e-execution.md`, 4.6). L'indicateur suit l'opération à travers la traduction (`OfflineRegistryTranslator.WithKey`) et la
  résolution du jeu de contrôle. Sous `HKCU\Software\Classes`, l'extrait de première ouverture de session est marqué
  `ContainsSecret` ; le module Post-installation avertit qu'il reste lisible sur le poste.
- Le preset contient la donnée **en clair**, et un utilisateur du poste installé peut en général la lire dans le registre :
  `Sensitive` évite les fuites par les journaux et les scripts, ce n'est pas un chiffrement.

### Services (`services.json`, `ServiceCatalog`)

- `Services.Changes` : nom de la clé du service et mode (`Boot`, `System`, `Automatic`, `Manual`, `Disabled`,
  `AutomaticDelayed`). `RegistryPlanner.BuildServiceOperations` écrit `Start` (2 pour le différé) et `DelayedAutostart`
  (1 pour le différé, supprimée sinon) sous `HKLM\SYSTEM\CurrentControlSet\Services\<nom>`, avec `OnlyIfKeyExists` : un
  service absent de l'édition ne crée pas de clé orpheline.
- Catalogue de 293 services (nom de clé, nom affiché, modes par défaut client et serveur, mode suggéré, pilote, modèle de
  service par utilisateur, risque, notes) ; il sert à l'interface et aux contrôles, mais n'est pas limitatif : un service
  inconnu est appliqué tel quel (`NTL-SVC-002`).
- Contrôles : nom invalide (`NTL-SVC-001`), service sensible désactivé ou passé en manuel (`NTL-SVC-003`, avec les notes du
  catalogue), mode `Boot`/`System` hors pilote (`NTL-SVC-004`), doublon (`NTL-SVC-005`, la dernière modification
  l'emporte), mode inconnu (`NTL-SVC-006`).

### Informations et logo OEM

`BuildOemOperations` écrit les valeurs non vides de `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\OEMInformation`
(`Manufacturer`, `Model`, `SupportURL`, `SupportPhone`, `SupportHours`) et, si un logo est fourni,
`Logo=C:\Windows\System32\oemlogo.bmp`. Le fichier est copié par `FilesPlanner` (`oem-logo`) ; son en-tête est examiné
(`DescribeBitmapProblem` : signature `BM`, en-tête DIB, dimensions 120×120 recommandées) et tout écart produit
`NTL-FILE-030`.

### Démasquage des paquets CBS (`RegistryPlanner.UnhidePackages`)

Sur demande explicite (`Components.UnhidePackages`), avant le retrait des composants : chargement de la ruche SOFTWARE,
puis `UnhidePackagesAction(HKLM\NTLIKE_SOFTWARE)`. La liste des paquets n'est connue qu'à l'exécution :

- **Exécuteur** : `IRegistryEditor.UnhidePackages`, dont l'algorithme commun est `CbsPackages.Unhide`. Pour chaque sous-clé
  de `…\Component Based Servicing\Packages` : `Visibility` = 1 (REG_DWORD) si elle ne l'est pas déjà, puis suppression de la
  sous-clé `Owners` ; chaque écriture est relue. `NativeRegistryEditor` traite tous les paquets dans une seule session
  (SeBackupPrivilege et SeRestorePrivilege, `REG_OPTION_BACKUP_RESTORE` : les clés appartiennent à TrustedInstaller).
  L'échec d'un paquet n'arrête pas les suivants ; l'action échoue si aucun paquet n'est trouvé ou modifiable. Le journal
  contient une ligne de bilan (`CbsUnhideResult.Summary`).
- **Export PowerShell** : script autonome `UnhidePackages.ps1` (`BuildUnhidePackagesScript`, délai de 1800 s), qui compile
  par `Add-Type` un assistant C# de même effet, car ni reg.exe ni le fournisseur de registre de PowerShell n'ouvrent ces
  clés avec les privilèges de restauration.

`GetSubKeyNames` et `UnhidePackages` sont des membres par défaut de `IRegistryEditor` : un éditeur qui n'implémente que
les membres obligatoires reste valide (l'énumération lève alors `NotSupportedException`). Avertissement `NTL-REG-030` : un
paquet supprimé peut casser la maintenance de l'image.

### boot.wim : contournement des vérifications matérielles (`ApplyBootImageRegistry`)

Si `BootImage.BypassHardwareRequirements` : écriture de `HKLM\SYSTEM\Setup\LabConfig` (`BypassTPMCheck`,
`BypassSecureBootCheck`, `BypassRAMCheck`, `BypassStorageCheck`, `BypassCPUCheck` = 1) dans la ruche SYSTEM de l'index 2
(programme d'installation), chargée sous `HKLM\NTLIKE_PE_SYSTEM` (portée `PE`), avec l'avertissement `NTL-REG-040`
(configuration non prise en charge ; un processeur sans POPCNT/SSE4.2 reste bloqué depuis la 24H2). Si l'index 2 ne sera
pas traité (boot.wim désactivé, source WIM sans support, `ProcessSetup` à faux), `NTL-REG-041` le signale une seule fois.

**Décision MoSetup.** `HKLM\SYSTEM\Setup\MoSetup\AllowUpgradesWithUnsupportedTPMOrCPU` ne concerne que les mises à niveau
sur place et se lit dans le registre du système mis à niveau (R103 ; `unattend.md` §4.8) : l'écrire dans boot.wim serait
sans effet. Il fait l'objet du réglage `system.allow-upgrade-unsupported-hardware` (risqué) pour l'image installée.

### Fichiers (`FilesPlanner`, `ImageDestinations`)

- **Copies** (`Settings.Files`) : source avec jetons (`{media}`, `{preset}`…), chemin relatif résolu depuis le dossier du
  preset ; destination relative à la racine de l'image (ou absolue sous le dossier de montage). Une destination terminée
  par `\` désigne un dossier dans lequel la source est copiée sous son nom. Sans `\`, un fichier va aussi dans la destination
  si c'est un dossier de l'image (`CopyAction.IntoExistingFolder`, exécuteur et script exporté) ; sinon il en prend le nom, ce
  que `NTL-FILE-007` signale quand la source a une extension et la destination aucune. Même règle pour `media.files`.
- **Destinations refusées** (`NTL-FILE-002`) : vide, racine de l'image, sortie par `..`, absolue hors de l'image, chemin
  réseau, caractères interdits, segment terminé par un point ou une espace.
- **Emplacements critiques** (`NTL-FILE-003`, avertissement) : `Windows\System32\config`, `WinSxS`, `servicing`, `CatRoot`,
  `CatRoot2`, `DriverStore`, `Windows\Boot`, `NTUSER.DAT` du profil par défaut, noyau et chargeurs. Un dossier source est
  examiné fichier par fichier lorsque les entrées sont lisibles ; sinon `NTL-FILE-006` signale une copie non vérifiable
  vers un dossier qui contient des fichiers critiques.
- **Emplacements gérés par NTLike** (`NTL-FILE-005`, avertissement) : `Windows\Setup\Scripts\SetupComplete.cmd`,
  `Windows\Setup\NTLike`, `Windows\Panther\unattend.xml` (produits par d'autres modules, susceptibles d'être remplacés).
- **Sources** : vérifiées par `Inputs` (`NTL-FILE-001` vide, `NTL-FILE-004` introuvable), sauf si elles se trouvent dans
  l'espace de travail, sur le support (`{media}`) ou dans l'image, qui n'existent qu'à l'exécution.
- **`$OEM$`** (`Settings.OemFolder`, dossier `$OEM$` ou son parent) : `$$` → `Windows`, `$1` → racine de l'image ; les
  autres éléments sont ignorés (`NTL-FILE-011`). Contenu lisible : mêmes règles critiques et gérées par fichier,
  `NTL-FILE-010` (introuvable), `NTL-FILE-013` (rien à copier). Contenu non lisible à la planification (support, entrées
  indisponibles) : `MergeOemFolder.ps1` applique les mêmes règles à l'exécution (`NTL-FILE-012`).
- **Menu Démarrer** (`Settings.StartLayout`) : copié dans `Users\Default\AppData\Local\Microsoft\Windows\Shell` sous le nom
  `LayoutModification.json` (Windows 11, build ≥ 22000) ou `LayoutModification.xml` (Windows 10) selon l'extension ;
  `NTL-FILE-020` (extension inconnue), `NTL-FILE-021` (format inadapté à la build), `NTL-FILE-022` (build inconnue).

### Commandes libres (`Commands/BuildCommandPlanner`)

- `At(context, stage)` : une étape par moment. `Actions(context, stage)` : actions seules ; `RegistryPlanner` les ajoute à son
  étape de ruches pour `RegistryLoaded`, même sans autre opération de registre.
- Contenu en ligne : fichier de `Temp\Commands` (.ps1 UTF-8 avec BOM, .cmd ASCII ou `chcp 65001`), supprimé ensuite.
- `Templates/Commands/RunCommand.ps1` pose les variables `NTLIKE_*`, lance le programme et contrôle le code de sortie ;
  `NTLIKE_CONTROLSET` est lue dans la ruche chargée.
- Codes `NTL-CMD-001` à `004` (planification), `NTL-CMD-101` à `106` (preset).

### Ajouts à Windows (`Additions/AdditionsPlanner`)

Deux étapes au plus, « fichiers » puis « registre », et des extraits `SetupCompleteHooks`.

| Ajout | Hors ligne | Après l'installation |
|---|---|---|
| Certificats (.cer, .pem, .p7b) | `SystemCertificates\<magasin>\Certificates\<empreinte>\Blob` : propriétés 3 (SHA-1) et 32 (certificat) | .pfx, ou fichier non lu pendant la planification |
| Wi-Fi | fichier XML de la charge utile (sensible s'il contient une clé) | `netsh wlan add profile`, puis suppression |
| Cartes réseau | `Network\Adapters.ps1` dans la charge utile | le même script : passe specialize (`-Setup`, sans jamais échouer), puis extrait précoce -90 |
| Proxy | `Internet Settings` (deux vues) et `ProxySettingsPerUser`, ou ruche du profil par défaut | `netsh winhttp` (extrait précoce -80), seulement pour la machine |
| Lecteurs réseau | `Network\Drives.ps1` et le fichier XML de la tâche | mots de passe chiffrés (44), tâche `\NTLike\NetworkDrives` (45) |
| `hosts` | fichier complété | — |
| Pare-feu | valeurs `FirewallRules` ([MS-GPFAS] 2.2.2) | — |
| Variables | `Session Manager\Environment` ; ajout à une liste par script, ruche chargée | — |
| Services | clé du service (`Type` 1 pour un .sys, sinon 0x10) | — |
| Tâches | fichier XML de la charge utile | `Register-ScheduledTask` |
| Raccourcis | .lnk ([MS-SHLLINK], bloc 0xBEEF0004 de version 3) et .url | — |
| Polices | copie et valeur `Fonts`, nom lu dans la table `name` | — |
| Imprimantes | dossier du pilote dans la charge utile | `pnputil`, `Add-Printer*`, `printui /ga` |
| Stratégies | `Registry.pol` traduit en opérations, puis gardé avec `gpt.ini` ; `**delvals.` reste au traitement de Windows ; `Scripts` copié, `scripts.ini` et `psscripts.ini` ajoutés à ceux de l'image | `secedit`, `auditpol` |
| Alimentation | — | `powercfg` |
| Apparence | images de Windows remplacées par l'image entière ; `Web\4K` et images de compte : recadrées à la taille de chacune (`Appearance.ps1`) ; profil par défaut, stratégies si `enforce` | — |

Cartes : `Adapters.state` retient l'adresse MAC choisie au premier passage, car un nouveau nom ou un câble débranché changerait le
choix du second. Une adresse refusée (« L'objet existe déjà ») est reprise après un retour à l'adresse automatique. IPv6 absent de l'ordinateur ou
de la carte n'est pas une erreur. Les réglages qu'un fragment du fichier de réponses fait déjà pour une carte lui sont laissés (`NetworkAdapters.Answered`).
Les attentes comptent leurs tours : l'horloge est souvent remise à l'heure au moment où la carte se connecte.

Lecteurs réseau : les extraits du mot de passe et de la tâche sont séparés, pour que le journal du premier reste sans secret. La tâche tourne
avec le compte de chaque session, à l'ouverture et à chaque nouvelle connexion réseau ; elle essaie le port du serveur, ou celui du proxy pour une adresse WebDAV, avant `MapNetworkDrive`. Un lecteur retenu par le profil
(`HKCU\Network`) est d'abord retiré de sa lettre.
`Drives.secrets` est chiffré par DPAPI pour l'ordinateur : tout utilisateur du poste peut le lire (`NTL-ADD-248`).

`AdditionChecks` contrôle chaque élément pour `PresetValidator` et le planificateur (`NTL-ADD-1xx`, `NTL-ADD-2xx`) ; un élément
en erreur n'est pas planifié. Codes propres à la planification : `NTL-ADD-001` (fichier introuvable), `002` (format), `003`
(clé ou mot de passe refusé), `004` (fichier non lu), `005` (dossier sans élément), `006` (clé d'un
profil Wi-Fi chiffrée par le poste qui l'a exporté, faute de `key=clear` : illisible ailleurs), `007` (éléments
d'une GPO non repris : Préférences, installation de logiciels, script de même nom dans deux stratégies).

### Écriture native (`Ntlike.Platform.Windows.Registry.NativeRegistryEditor`)

Implémentation Windows de `IRegistryEditor`, destinée à l'exécuteur (module E) pour `ApplyRegistryAction` et
`UnhidePackagesAction` :

- Le lot entier est validé avant toute écriture (`NativeRegistryOperation.PrepareAll`) : écritures limitées à
  `HKLM\NTLIKE_*`, jeton `{ControlSet}` résolu (`ControlSetResolver`, lecture de `Select\Current` de la ruche), données
  conformes au type, nom de valeur sans caractère nul, suppression des racines refusée. Une seule
  opération invalide : aucune écriture, toutes les erreurs listées.
- SeBackupPrivilege et SeRestorePrivilege sont activés pendant l'appel puis remis dans leur état précédent ; les clés dont
  les ACL refusent l'accès (TrustedInstaller) sont ouvertes avec `REG_OPTION_BACKUP_RESTORE`, sans modifier les ACL.
- Suppression récursive par `NtDeleteKey` ; un lien symbolique de registre est supprimé sans parcourir sa cible.
- `OnlyIfKeyExists` respecté ; vérification après écriture (valeurs relues, avertissements retournés).
- Appels sérialisés (verrou). Hors Windows : `IsAvailable` faux et `PlatformNotSupportedException` (les arguments des
  lectures sont validés avant). Le registre de l'ordinateur de construction n'est jamais modifié ; les lectures acceptent
  toute clé de HKLM.

## API publique (vague CLI/GUI)

| Type | Membres utiles | Usage prévu |
|---|---|---|
| `RegistryPlanner` | `UnhidePackages`, `ApplyRegistry(ctx)` / `(ctx, tweaks, services)`, `ApplyBootImageRegistry`, `BuildServiceOperations`, `BuildOemOperations`, `BuildHardwareBypassOperations`, `BuildUnhidePackagesScript`, constantes (`OemInformationKey`, `LabConfigKey`, `ServicesKey`, `CbsPackagesKey`, `BootImageHiveScope`…) | Appelé par `PlanBuilder` ; les `Build*` permettent un aperçu des valeurs écrites. |
| `TweakCatalog`, `TweakEntry`, `TweakVariant`, `TweakResolution`, `TweakApplicability` | `Default`, `Entries`, `Categories`, `Recommended`, `Find`, `Contains`, `CanonicalIds`, `FromJson`, `Validate` ; `TweakEntry.Resolve(build, info)`, `UserClasses`, `HasOnlinePart`, `AllOperations()`, `GetRevertOperations()`, `Irreversible` | Liste à cocher par catégorie (risque, recommandation, notes, builds et éditions) ; aperçu de l'effet pour l'image choisie. |
| `ServiceCatalog`, `ServiceEntry` | `Default`, `Entries`, `Find`, `FindByServiceName`, `IsValidServiceName`, `DefaultStartMode(isServer)` | Grille des services avec mode par défaut et mode suggéré. |
| `WindowsEditions` | `FamilyOf`, `Matches`, `MatchesAny`, `IsValidToken`, `Describe`, `Families` | Libellé et famille d'une édition (`WimImageInfo`). |
| `OfflineRegistryTranslator` | `TranslateKey`, `Translate`, `NormalizeKey`, `IsUserClassesKey`, `IsEssentialKey`, `IsEssentialMountedKey`, `WithKey` | Validation et aperçu de la destination d'une clé saisie dans l'éditeur d'opérations. |
| `RegFileParser` | `Parse(text)` → `RegFileParseResult` (`Format`, `Operations`, `Diagnostics`, `Errors`, `Warnings`, `HasErrors`) | Import ou aperçu d'un .reg dans l'interface (diagnostics par ligne). |
| `RegistryValueEncoder` | `Validate`, `Encode*`, `Decode*`, `SplitMultiString`, `NativeType`, `TypeLabel` | Contrôle de saisie d'une valeur (message français prêt à afficher). |
| `UserClassesHookBuilder` | `CreateHook`, `BuildScript`, `HookLabel` | Utilisé par le planificateur ; aperçu de l'extrait de première ouverture de session. |
| `FilesPlanner` | `CopyFiles`, `ResolveInputPath`, `DescribeBitmapProblem`, `BuildMergeOemFolderScript`, constantes (`StartLayoutJsonName`, `StartLayoutXmlName`, `Windows11Build`, `OemFolderName`, `OemFolderTargets`, `OemLogoSize`) | Appelé par `PlanBuilder` ; contrôle immédiat d'un logo ou d'un chemin dans l'interface. |
| `ImageDestinations` | `TryNormalize`, `IsCritical`, `ContainsCritical`, `IsManaged`, `CriticalDirectories`, `CriticalFiles`, `ManagedLocations` | Validation d'une destination saisie (message d'erreur en français). |
| `RegistryIssueCodes` | constantes des codes | Filtrage et aide contextuelle des problèmes. |
| `CbsPackages`, `CbsUnhideResult` | `PackagesKey`, `PackagesSubKey`, `MountKeyProblem`, `Unhide` ; `Summary`, `Error`, `Failures` | Utilisés par l'exécuteur, l'aperçu et l'export. |
| `RegCommands` | `Load`, `Unload`, `Import`, `LoadedMountKey`, `UnloadedMountKey` | Actions reg.exe ; clé `HKLM\NTLIKE_*` chargée ou déchargée par une action. |
| `NativeRegistryEditor` (Platform.Windows) | `IsAvailable`, `KeyExists`, `ReadDword`, `ReadString`, `Apply`, `GetSubKeyNames`, `UnhidePackages` | À enregistrer comme `IRegistryEditor` de l'exécuteur sous Windows (processus élevé). |

## Codes de problème

| Code | Gravité | Signification |
|---|---|---|
| `NTL-REG-001` | Erreur | Clé invalide ou racine inconnue. |
| `NTL-REG-002` | Erreur | Ruche absente de l'image (HARDWARE, HKCC, autres profils…). |
| `NTL-REG-003` | Information | `ControlSet00N` explicite conservé. |
| `NTL-REG-004` | Information | Opérations `HKCU\Software\Classes` reportées à la première ouverture de session. |
| `NTL-REG-005` | Erreur | Opération ou donnée invalide ; suppression de la racine d'une ruche. |
| `NTL-REG-006` | Avertissement | Ruche protégée (SAM, SECURITY, COMPONENTS, DRIVERS, ELAM), écrite quand même. |
| `NTL-REG-007` | Avertissement | Suppression d'une clé essentielle, appliquée quand même. |
| `NTL-REG-010` | Erreur | Réglage inconnu. |
| `NTL-REG-011` | Avertissement | Réglage hors de la plage de builds (ignoré). |
| `NTL-REG-012` | Avertissement | Édition inconnue : variante sûre ou restriction non vérifiée. |
| `NTL-REG-013` | Avertissement | Réglage sans effet sur l'édition (ignoré). |
| `NTL-REG-014` | Avertissement | Valeur protégée par UCPD. |
| `NTL-REG-015` | Avertissement | Réglages incompatibles. |
| `NTL-REG-016` | Avertissement | Mise en garde propre au réglage. |
| `NTL-REG-017` | Avertissement | Réglage risqué ou dangereux. |
| `NTL-REG-018` | Information | Réglage sélectionné plusieurs fois. |
| `NTL-REG-019` | Avertissement | Identifiant de réglage vide. |
| `NTL-REG-020` | Erreur | Fichiers .reg illisibles à la planification. |
| `NTL-REG-021` | Erreur | Fichier .reg introuvable. |
| `NTL-REG-022` | Erreur | Erreur de syntaxe .reg (fichier, ligne). |
| `NTL-REG-023` | Avertissement | Remarque d'analyse .reg (échappement inconnu, type ignoré…). |
| `NTL-REG-024` | Avertissement | Fichier .reg sans opération ou entrée vide. |
| `NTL-REG-025` | Information | Fichier REGEDIT4 relu en Windows-1252. |
| `NTL-REG-026` | Avertissement | Dossiers du menu Démarrer sans effet avant Windows 11. |
| `NTL-REG-030` | Avertissement | Démasquage des paquets CBS. |
| `NTL-REG-040` | Avertissement | LabConfig écrit dans boot.wim. |
| `NTL-REG-041` | Avertissement | Contournement demandé mais index 2 de boot.wim non traité. |
| `NTL-SVC-001` | Erreur | Nom de service invalide, `removeDependencies` compris. |
| `NTL-SVC-002` | Information | Service absent du catalogue (appliqué tel quel). |
| `NTL-SVC-003` | Avertissement | Service sensible désactivé ou passé en manuel. |
| `NTL-SVC-004` | Avertissement | Mode Boot/System pour un service. |
| `NTL-SVC-005` | Avertissement | Service modifié plusieurs fois. |
| `NTL-SVC-006` | Erreur | Mode de démarrage invalide. |
| `NTL-FILE-001` | Erreur | Source de copie vide. |
| `NTL-FILE-002` | Erreur | Destination invalide. |
| `NTL-FILE-003` | Avertissement | Destination critique, copiée quand même. |
| `NTL-FILE-004` | Erreur | Source introuvable (copie, menu Démarrer, logo). |
| `NTL-FILE-005` | Avertissement | Destination produite par NTLike. |
| `NTL-FILE-006` | Avertissement | Copie non vérifiable vers un dossier contenant des fichiers critiques. |
| `NTL-FILE-007` | Avertissement | Fichier renommé si le dossier de destination n'existe pas (pas de `\` final). |
| `NTL-FILE-010` | Erreur | Dossier `$OEM$` introuvable. |
| `NTL-FILE-011` | Avertissement | Élément de `$OEM$` non pris en charge. |
| `NTL-FILE-012` | Information | `$OEM$` examiné à l'exécution. |
| `NTL-FILE-013` | Avertissement | `$OEM$` sans `$$` ni `$1`. |
| `NTL-FILE-020` | Erreur | Disposition du menu Démarrer : extension inconnue. |
| `NTL-FILE-021` | Avertissement | Disposition du menu Démarrer inadaptée à la build. |
| `NTL-FILE-022` | Information | Build inconnue : format déduit de l'extension. |
| `NTL-FILE-030` | Avertissement | Logo OEM : format ou dimensions inattendus. |

Chemins des problèmes : `registry.tweaks[i]`, `registry.regFiles[i]`, `registry.operations[i]`, `services.changes[i]`,
`settings.files[i]`, `settings.oemFolder`, `settings.startLayout`, `settings.oem.logoPath`, `components.unhidePackages`,
`bootImage.bypassHardwareRequirements`. Un même problème n'est consigné qu'une fois par plan, quelle que soit l'édition.

## Limites connues

- Raccourcis, règles de pare-feu et certificats suivent la documentation et des données réelles ; leur lecture par l'Explorateur et le
  service de pare-feu n'a pas été essayée sur un poste.
- Apparence imposée sur les éditions Famille et Professionnel : l'écriture directe de `PersonalizationCSP` n'est pas documentée.
- Cartes, proxy et lecteurs réseau n'ont été essayés qu'avec des commandes simulées ; l'essai complet les contrôle sur un vrai poste. Sans essai :
  les cartes dans la passe specialize, un identifiant de carte absent du poste dans `Microsoft-Windows-TCPIP`, et la tâche de groupe dans
  plusieurs sessions ouvertes à la fois. La fenêtre de PowerShell peut apparaître un instant quand la tâche démarre.
- `DefaultConnectionSettings` n'est pas écrit : son format n'est pas documenté. WinINET lit les valeurs `Proxy*` à défaut.
- Un profil Wi-Fi n'est ajouté que si une carte est présente pendant la post-installation.

- **UCPD** (24H2 et suivants) : les valeurs protégées (ex. `TaskbarDa` de `shell.hide-widgets-button`) ne sont acceptées que
  d'un programme signé par Microsoft, hors de la liste d'outils du pilote (`reg.exe`, `powershell.exe`…). Là où il filtre, NTLike
  et le script exporté sont refusés ; la relecture après écriture le signale. Qu'il filtre aussi une ruche chargée n'est pas
  prouvé : préférer les réglages par stratégie (`shell.disable-widgets`).
- **`HKCU\Software\Classes`** n'existe pas hors ligne : ces valeurs ne s'appliquent qu'à la première ouverture de session
  de chaque utilisateur (pas aux comptes déjà ouverts avant le déploiement).
- **Fichiers .reg** : lus à la planification uniquement (pas de repli à l'exécution) ; `hex(5)`, `hex(6)`, `hex(8)` à
  `hex(a)` ignorés ; une ligne vide à l'intérieur d'une continuation termine la valeur (erreur signalée plutôt que de
  deviner le comportement de regedit).
- **Logo OEM** : la valeur `Logo` suppose que Windows est installé sur `C:`.
- **Démasquage CBS** : l'écriture native n'est pas testée sur une vraie ruche (tests sur un registre en mémoire). Le script
  exporté compile un assistant par `Add-Type` : il peut être bloqué par AppLocker, WDAC ou le mode de langage restreint de
  PowerShell.
- **Services** : `OnlyIfKeyExists` évite toute clé orpheline, mais un service absent de l'image (ajouté plus tard par une
  application ou une mise à jour) garde son mode d'origine. Les services par utilisateur (`CDPUserSvc`, `WpnUserService`…)
  se règlent par leur modèle, seule méthode documentée (postes VDI).
- **Copies** : une source sur le support ou dans l'espace de travail n'est vérifiée qu'à l'exécution ; un dossier non
  lisible à la planification copié vers un dossier qui contient des fichiers critiques n'est qu'averti (`NTL-FILE-006`).
- **`$OEM$`** : seuls `$$` et `$1` sont pris en charge (`$Docs`, `$Progs`, `Textmode`… ignorés).
- **`oobe.bypass-nro`** : signalé comme peu fiable à partir de la 25H2 (mise en garde intégrée) ; préférer le fichier de
  réponses.
- **LabConfig** : sans effet sur les exigences POPCNT/SSE4.2 de la 24H2 ; configuration non prise en charge par Microsoft.
- Les suppressions récursives de l'écriture native utilisent `NtDeleteKey` clé par clé (pas `RegDeleteTree`) pour ne
  jamais suivre un lien symbolique.

## Notes de sécurité

- **Registre de l'hôte protégé** : le traducteur ne produit que des clés `HKLM\NTLIKE_*` ; l'écriture native refuse toute
  écriture ailleurs et valide le lot complet avant la première écriture. Un fichier .reg n'est jamais importé tel quel :
  ses opérations sont analysées, traduites et validées comme les autres.
- **Intégrité de l'image** : suppression des racines refusée à deux niveaux (traducteur et écriture native) ; clés structurantes, copies
  vers les ruches, le magasin de composants et les fichiers d'amorçage signalées ; `..`, liens de compatibilité et chemins hors
  de l'image refusés.
- **Ruches toujours déchargées** : chaque chargement est suivi d'un déchargement dans `Finally`, avec nouvelles tentatives.
  Après un arrêt brutal du processus, une ruche peut rester chargée : l'exécution suivante (native ou par script exporté) la
  décharge au début du plan et avant tout chargement sous le même nom (voir `e-execution.md`, 1.10). Seuls les noms de
  `OfflineHives.AllMountedRoots` sont concernés ; ils sont communs à tout l'ordinateur, deux exécutions simultanées ne sont
  donc pas prises en charge.
- **Privilèges** : SeBackupPrivilege et SeRestorePrivilege contournent les ACL ; ils ne sont activés que pendant l'appel,
  pour les seules ruches montées, puis restaurés. NTLike doit être exécuté élevé pour écrire.
- **Réglages affaiblissant la sécurité** (UAC, SmartScreen, Smart App Control, LabConfig, mises à niveau sur matériel non
  pris en charge…) : classés `risky`/`dangerous` et signalés à chaque plan.
- **Scripts générés** : PowerShell 5.1 validé par les tests (AST de `pwsh`) ; toutes les valeurs sont insérées entre
  guillemets simples échappés (`PowerShellSyntax.Quote`) ; l'extrait `HKCU\Software\Classes` s'exécute sans élévation dans
  le contexte de l'utilisateur. Les seuls secrets manipulés sont les données des opérations `Sensitive` (voir « Opérations
  personnalisées »).

## Demandes d'évolution de la colonne vertébrale

1. **Action dynamique de démasquage CBS** : réalisée (`UnhidePackagesAction`, `IRegistryEditor.UnhidePackages`) ; le script
   `Add-Type` ne sert plus qu'à l'export PowerShell.
2. **`RegFileWriter.FullKey` convertissait `/` en `\`** : corrigé (test d'aller-retour d'un fichier .reg).
3. **Nettoyage préalable des ruches** : réalisé par l'exécuteur et le script exporté (`RegCommands.LoadedMountKey`,
   `OfflineHives.AllMountedRoots`, `LoadedHivesKey`, `IsLoadedFrom`).

## Tests

| Fichier | Couverture |
|---|---|
| `Registry/OfflineRegistryTranslatorTests.cs` | Matrice de traduction, variantes d'écriture, portée `PE`, refus et clés essentielles. |
| `Registry/RegFileParserTests.cs` | Tous les types, sections, continuations, encodages, diagnostics, aller-retour avec `RegFileWriter`. |
| `Registry/RegistryValueEncoderTests.cs`, `WindowsEditionsTests.cs`, `UserClassesHookBuilderTests.cs` | Encodage, familles d'éditions, extrait de première ouverture de session (PowerShell 5.1). |
| `Registry/TweakCatalogTests.cs`, `ServiceCatalogTests.cs` | Intégrité des catalogues (identifiants canoniques, textes, références, opérations traduisibles). |
| `Registry/PolicyDefinitionsTests.cs` | Stratégies des catalogues comparées à celles de Windows 11 25H2 (`TestData/Policies` : relevé « politiques » de `Get-ImageInventory.ps1`, par classe et par clé) et, sous Windows, à ses propres fichiers ADMX, données comprises. |
| `Registry/CbsPackagesTests.cs`, `RegCommandsTests.cs`, `RegFileWriterTests.cs` | Démasquage CBS (registre en mémoire), commandes de ruches, écriture des .reg (noms de clés contenant `/`). |
| `Registry/SensitiveRegistryOperationTests.cs` | Donnée sensible : masquée dans tous les messages, indicateur conservé par toutes les copies, preset. |
| `Additions/AdditionFormatTests.cs`, `AdditionsPlannerTests.cs` | Formats binaires (certificat, .lnk, `Registry.pol`, police), pare-feu, XML ; planification, scripts et extraits exécutés. |
| `Additions/NetworkPlannerTests.cs`, `NetworkScriptTests.cs` | Cartes, proxy et lecteurs réseau : planification et fichier de réponses ; scripts exécutés avec des commandes simulées. |
| `Commands/BuildCommandPlannerTests.cs` | Moments, variables, codes de sortie, contenu en ligne. |
| `Registry/RegistryPlannerTests.cs` | Sorties de référence des étapes, ordre, codes, services, OEM, LabConfig, démasquage CBS. |
| `Files/FilesPlannerTests.cs`, `ImageDestinationsTests.cs` | Règles de copie, `$OEM$` (planification et script), menu Démarrer, logo. |
| `Platform/Registry/NativeRegistryEditorTests.cs` | Préparation native, refus, décodage ; comportement hors Windows, sans écriture dans le registre. |

Les scripts générés sont validés par `ScriptChecks.AssertPowerShell51` lorsque `pwsh` est présent ;
`NTLIKE_REQUIRE_PWSH=1` rend sa présence obligatoire.
