# Module C — Fichiers de réponses et jonction au domaine

Ce module produit les fichiers de réponses de Windows Setup (`autounattend.xml`, `unattend.xml`), les place dans les
images et sur le support, et planifie la jonction au domaine ou au groupe de travail. Il est consommé par le
`PlanBuilder` (planificateurs), par le module Déploiement (générateur, scénarios sysprep et client WDS) et par la vague
CLI/GUI (validation, catalogues, aperçu du fichier).

Sources techniques : `docs/dev/research/unattend.md` (passes, composants, ordre des éléments, encodage des mots de
passe, disque, édition, jonction) et `docs/dev/research/wds.md` (client WDS, CVE-2026-0386).

## 1. Fichiers du module

| Dossier ou fichier | Contenu |
|---|---|
| `src/Ntlike.Core/Unattend/UnattendGenerator*.cs` | Générateur (une classe partielle par groupe de passes : `Setup` = windowsPE, offlineServicing, generalize ; `Specialize` ; `Oobe` = oobeSystem ; `State` = état de génération et sérialisation). |
| `src/Ntlike.Core/Unattend/UnattendDocument.cs` | Résultat d'une génération (octets exacts, texte, passes, problèmes, présence de secrets). |
| `src/Ntlike.Core/Unattend/UnattendXml.cs` | Construction XML, nettoyage des textes, suppression des éléments vides, sérialisation. |
| `src/Ntlike.Core/Unattend/UnattendDiskLayout.cs` | Dispositions de disque (`DiskConfiguration`, `InstallTo`). |
| `src/Ntlike.Core/Unattend/UnattendCommandList.cs` | Fusion, validation et numérotation des commandes. |
| `src/Ntlike.Core/Unattend/UnattendPassword.cs` | Masquage `PlainText=false` des mots de passe. |
| `src/Ntlike.Core/Unattend/AnswerFileSecrets.cs` | Recherche des secrets dans le texte d'un fichier de réponses généré ou personnalisé (mots de passe, identifiants, blob, clé de produit non publiée). |
| `src/Ntlike.Core/Unattend/UnattendValidation.cs` | Règles de validation réutilisables par la CLI et la GUI. |
| `src/Ntlike.Core/Unattend/UnattendCatalogs.cs` | Catalogues des langues, fuseaux horaires et clés génériques. |
| `src/Ntlike.Core/Unattend/UnattendPlanner.cs` | Placement des fichiers (image, support), sélection de l'édition, fichier personnalisé. |
| `src/Ntlike.Core/Unattend/ComputerNamePatternScript.cs` | Fonction PowerShell de calcul des noms par modèle. |
| `src/Ntlike.Core/Unattend/ComputerNameExpectation.cs` | Règle de nom du preset et nom attendu d'un poste dont l'adresse et le numéro de série sont connus (même calcul que le script). |
| `src/Ntlike.Core/Unattend/NetworkAddress.cs` | Adresses MAC et préfixes de constructeur. |
| `src/Ntlike.Core/Unattend/UnattendIssues.cs` | Codes `NTL-UNATT-*` et collecte des problèmes sans doublon. |
| `src/Ntlike.Core/Domain/DomainPlanner.cs` | Planification de la jonction et du renommage par modèle. |
| `src/Ntlike.Core/Domain/DomainJoinValidator.cs` | Validation de la jonction, codes `NTL-DOM-*`, analyse des noms de comptes. |
| `src/Ntlike.Core/Domain/DomainJoinScripts.cs` | Extraits PowerShell 5.1 de post-installation (jonction, administrateurs locaux, groupe de travail, renommage). |
| `src/Ntlike.Core/Domain/DomainJoinWait.cs` | Étape qui attend le démarrage suivant (§ 4.7). |
| `src/Ntlike.Core/Domain/DomainAccountGuard.cs` | Recherche du compte ordinateur avant la jonction (§ 4.7). |
| `src/Ntlike.Core/Domain/OfflineDomainBlob.cs`, `DomainBlobInput.cs` | Décodage du fichier `djoin /provision /savefile` et lecture par `PlanContext.Inputs`. |
| `src/Ntlike.Core/Catalog/Data/locales.json`, `timezones.json`, `product-keys.json` | Données de référence (voir § 6). |
| `tests/Ntlike.Core.Tests/Unattend/**`, `tests/Ntlike.Core.Tests/Domain/**` | Tests (voir § 12). |

Ajouts aux options de preset (additifs, valeurs par défaut sûres) : `DiskLayoutKind.BiosMbrWithRecovery`,
`UnattendOptions.AutoProductKey`, `SystemPartitionSizeMb`, `RemoteDesktopRequireNla`, `PersistAllDeviceInstalls`,
`DoNotCleanUpNonPresentDevices`, `SkipRearm` ; `DomainJoinOptions.UnsecureJoin`, `MachinePassword`.

## 2. Intégration au plan

Pour chaque édition d'`install.wim` traitée, le `PlanBuilder` appelle, dans cet ordre :

1. `DomainPlanner.ApplyOffline` : validation de la jonction, `djoin /requestodj` sur l'image montée, extraits de
   post-installation (jonction, administrateurs locaux, groupe de travail, renommage par modèle). Il passe **avant** le
   module Post-installation, qui consomme `Contributions.SetupCompleteHooks`.
2. (modules Déploiement et Post-installation)
3. `UnattendPlanner.EmbedInImage` : `Windows\Panther\unattend.xml` de l'édition, avec les commandes contribuées par les
   autres modules (`Contributions.SpecializeCommands`, `FirstLogonCommands`).

Après toutes les éditions (et le `boot.wim`), `UnattendPlanner.WriteMediaAnswerFile` écrit `autounattend.xml` à la
racine du support (`Layout.MediaDirectory`) ou, pour une source WIM seule, dans `Layout.OutputDirectory` (NTL-UNATT-071).
Il utilise `PlanContext.LastEditionContributions` : les contributions de la **dernière édition d'install.wim** traitée
(voir § 11 pour la modification du tronc commun qui le garantit).

Les planificateurs sont purs : aucun accès au disque ni au système ; le fichier personnalisé et le blob djoin sont lus
par `context.Inputs`, les chemins de l'utilisateur passent par `context.ExpandTokens`, les chemins Windows par `WinPath`
et les lignes de commande par `CommandLine.Quote`. Comme ils sont appelés pour chaque édition, les problèmes sont
ajoutés sans doublon (`PlanIssues.AddOnce`, égalité des `ValidationIssue`).

| Étape | Identifiant | Phase | Actions |
|---|---|---|---|
| Fichier intégré | `unattend.embed` | `Unattend` | `WriteTextFileAction(<montage>\Windows\Panther\unattend.xml)`, UTF-8 sans BOM, `Sensitive` si secret |
| Fichier du support | `unattend.media` | `Media` | `WriteTextFileAction(<support>\autounattend.xml)`, idem |
| Fichier personnalisé | `unattend.embed-custom`, `unattend.media-custom` | `Unattend`, `Media` | `CreateDirectoryAction` + `CopyAction`, `Sensitive` si le fichier contient un secret ou n'a pas pu être lu |
| Jonction hors ligne | `domain.requestodj` | `Domain` | `RunProcessAction(Tools.DjoinPath, "/requestodj /loadfile <blob> /windowspath <montage>\Windows")` |

## 3. Générateur

`new UnattendGenerator().GenerateDocument(UnattendRequest)` renvoie un `UnattendDocument` ; `Generate` renvoie son
texte. La génération ne lève d'exception que pour une demande invalide (options nulles, scénario inconnu) : tout le
reste est signalé dans `UnattendDocument.Issues` et l'élément fautif est omis ou remplacé par une valeur sûre.

### 3.1 Scénarios et passes

| Scénario | Usage | Passes produites |
|---|---|---|
| `MediaInstall` | `autounattend.xml` à la racine d'un ISO ou d'une clé USB | windowsPE, offlineServicing (seulement si `DisableUac`), specialize, oobeSystem |
| `ImageEmbedded` | `Windows\Panther\unattend.xml` dans l'image | specialize, oobeSystem |
| `Sysprep` | fichier de `sysprep /generalize /oobe /unattend:` (image de référence capturée par FOG) | generalize, specialize, oobeSystem |
| `WdsClient` | fichier de réponses du client WDS | windowsPE uniquement |

Seuls les composants non vides sont écrits ; une passe sans composant n'apparaît pas. `UnattendDocument.Passes` donne
les passes effectivement écrites.

### 3.2 Format

- Déclaration `<?xml version="1.0" encoding="utf-8"?>`, puis octets **ASCII** : les caractères non ASCII sont écrits en
  références de caractères (`&#233;`). Le texte est donc identique en ASCII et en UTF-8 ; les planificateurs l'écrivent
  en UTF-8 sans BOM (`UnattendDocument.FileEncoding`) et `GetBytes()` donne les octets exacts.
- Fins de ligne CRLF, indentation par tabulations, saut de ligne final. Les sauts de ligne dans les valeurs sont
  remplacés par des espaces et les caractères interdits en XML 1.0 retirés (NTL-UNATT-087).
- Racine `<unattend xmlns="urn:schemas-microsoft-com:unattend">` ; le préfixe `wcm`
  (`http://schemas.microsoft.com/WMIConfig/2002/State`) n'est déclaré que s'il est utilisé (`wcm:action="add"`,
  `wcm:keyValue`).
- Chaque composant porte `name`, `processorArchitecture` (amd64, arm64 ou x86 ; amd64 si l'architecture est inconnue,
  NTL-UNATT-072), `publicKeyToken="31bf3856ad364e35"`, `language="neutral"`, `versionScope="nonSxS"`.
- **Ordre des éléments** : celui des exemples de la documentation Microsoft (ordre de construction), passes dans l'ordre
  windowsPE, offlineServicing, generalize, specialize, auditSystem, auditUser, oobeSystem. Pas de tri alphabétique.
- **Éléments vides** : retirés récursivement (un parent vidé disparaît à son tour), sauf deux exceptions délibérées :
  `<Key />` (clé de produit vide qui évite la page de saisie d'une édition cliente) et `<Value />` (mot de passe vide
  écrit en clair).
- Génération déterministe : mêmes options, mêmes octets (tests « golden » du scénario support et du client WDS).

### 3.3 Mots de passe

- Comptes locaux, administrateur intégré et connexion automatique d'un compte local : masqués par défaut
  (`HidePasswords = true`) : `Value = Base64(UTF-16LE(motDePasse + suffixe))`, suffixe `Password` ou
  `AdministratorPassword`, `PlainText = false` (`UnattendPassword.Encode` / `TryDecode`). Ce masquage n'est **pas** un
  chiffrement ; `HidePasswords = false` écrit les mots de passe en clair (NTL-UNATT-027).
- Toujours en clair, car le programme d'installation ne lit pas de valeur masquée à ces endroits : identifiants de
  jonction (`UnattendedJoin/Identification/Credentials`), `MachinePassword`, connexion automatique d'un compte du
  domaine, identifiants WDS.
- Les secrets sont obtenus par `UnattendRequest.Secrets` (`ISecretResolver`) ; un secret indisponible est signalé et
  l'élément omis (NTL-SECRET-001). `UnattendDocument.ContainsSecrets` indique qu'au moins un mot de passe non vide (même
  masqué), un blob de jonction ou une clé de produit non publiée (MAK, commerciale) a été écrit.

### 3.4 Contenu par passe

**windowsPE** (`MediaInstall`, `WdsClient`)
- `International-Core-WinPE` : langue de l'installation et du clavier (catalogue des langues, NTL-UNATT-050 à 055).
- `PnpCustomizationsWinPE` : dossiers de pilotes `WinPEDriverPaths` (NTL-UNATT-065).
- `Setup` : commandes (`RunSynchronous`), disque (`DiskConfiguration`, § 3.5), édition (`ImageInstall/OSImage/InstallFrom`
  avec `/IMAGE/INDEX` ou `/IMAGE/NAME`, `InstallTo`), `UserData` (`AcceptEula`, propriétaire, organisation, clé),
  `DynamicUpdate` si désactivé, et pour le client WDS `WindowsDeploymentServices` (identifiants, `ImageSelection`).
- Contournement des vérifications matérielles de Windows 11 (`BypassHardwareRequirements`) : cinq commandes
  `reg.exe add HKLM\SYSTEM\Setup\LabConfig` en tête de liste (`RegistryPlanner.LabConfigValues`, les mêmes valeurs que dans
  boot.wim : TPM, démarrage sécurisé, mémoire vive, stockage, processeur).

**offlineServicing** (`MediaInstall`) : `LUA-Settings/EnableLUA = false` si `DisableUac` (NTL-UNATT-082).

**generalize** (`Sysprep`) : `PnpSysprep/PersistAllDeviceInstalls`, `DoNotCleanUpNonPresentDevices` (avec
`PersistAllDeviceInstalls` seulement, sinon NTL-UNATT-088), `Security-SPP/SkipRearm` (NTL-UNATT-083).

**specialize**
- `Shell-Setup` : `ComputerName` (§ 5), `CopyProfile` (scénario `Sysprep` uniquement, sinon NTL-UNATT-080), clé de
  produit (hors support), organisation, propriétaire, fuseau horaire (catalogue, NTL-UNATT-053).
- `International-Core` hors support (sur le support, les paramètres régionaux sont fixés dans les passes windowsPE et
  oobeSystem).
- `Deployment/RunSynchronous` : commandes générées, puis celles du preset, puis les contributions (§ 3.6). Commandes
  générées : activation de l'administrateur intégré (RID 500, nom localisé), `BypassNRO` (NTL-UNATT-081), attributs GPT
  de la partition de récupération (§ 3.5), `EnableLUA = 0` hors support (la passe offlineServicing n'y est pas traitée).
- Cartes réseau (`UnattendRequest.NetworkAdapters`) : la commande de `Network\Adapters.ps1` (contribution d'ordre -90) ; avec une jonction du
  mode `Unattend`, traitée avant `RunSynchronous`, aussi `Microsoft-Windows-TCPIP` et `Microsoft-Windows-DNS-Client`, fusionnés par
  `Identifier` avec ceux d'un fragment, qui l'emporte.
- `Security-SPP-UX/SkipAutoActivation`, `SQMApi/CEIPEnabled = 0`, Bureau à distance (`fDenyTSConnections`,
  `UserAuthentication` = NLA, groupe de pare-feu `RemoteDesktop` ; sans NLA : NTL-UNATT-085).
- `UnattendedJoin` : groupe de travail, domaine (identifiants, unité d'organisation, `UnsecureJoin` et
  `MachinePassword`) ou blob hors ligne (`Provisioning/AccountData`), selon `DomainJoinOptions.Mode` (§ 4.4).

**oobeSystem**
- `International-Core` ; `Shell-Setup/OOBE` (pages masquées, `ProtectYourPC`, NTL-UNATT-084) ; `UserAccounts`
  (comptes locaux, mot de passe de l'administrateur intégré, comptes du domaine ajoutés aux administrateurs locaux pour
  une jonction par le fichier) ; `AutoLogon` ; `FirstLogonCommands`, sans les commandes du preset quand FirstLogon.ps1 les lance
  (`UnattendRequest.FirstLogonCommandsInImage`, docs/dev/modules/g-postsetup.md, § 2). Windows ajoute une ouverture à `LogonCount`
  ([documentation](https://learn.microsoft.com/en-us/windows-hardware/customize/desktop/unattend/microsoft-windows-shell-setup-autologon-logoncount)) :
  le fichier contient donc `logonCount - 1` ; pour une seule ouverture, il contient 1 et la première commande de session remet
  le compteur à zéro, sauf si la post-installation le garde (docs/dev/modules/g-postsetup.md, § 3).

### 3.5 Disque

| `DiskLayoutKind` | Partitions (ordre de création) |
|---|---|
| `None` | aucune `DiskConfiguration` : le disque est choisi pendant l'installation |
| `UefiGpt` | EFI (`EfiPartitionSizeMb`, FAT32), MSR 16 Mo, Windows (reste du disque, `C:`) |
| `UefiGptWithRecovery` | Récupération (`RecoveryPartitionSizeMb`, TypeID `DE94BBA4-06D1-4D40-A16A-BFD50179D6AC`), EFI, MSR, Windows |
| `BiosMbr` | Système active (`SystemPartitionSizeMb`, NTFS), Windows |
| `BiosMbrWithRecovery` | Récupération (TypeID `0x27`), système active, Windows |

- La partition de récupération est placée en tête, comme dans l'exemple Microsoft de `DiskConfiguration` : la partition
  Windows prend le reste du disque (`Extend`), ce qui interdit de la placer après sans connaître la taille du disque.
- `DiskConfiguration` ne sait pas poser les attributs GPT `0x8000000000000001` de la partition de récupération : le
  scénario support ajoute une commande specialize (PowerShell + diskpart, 247 caractères) qui les pose (NTL-UNATT-044) ;
  le fichier du client WDS ne peut pas le faire (NTL-UNATT-044, à poser depuis le fichier de l'image).
- Signalés : effacement désactivé (NTL-UNATT-040), numérotation des disques instable (NTL-UNATT-041), tailles invalides
  ou trop petites (NTL-UNATT-042, 043), builds 26100 et suivantes où la communauté signale des échecs de
  `DiskConfiguration`/`InstallTo` avec le nouveau programme d'installation (NTL-UNATT-045).
- **Règle de disque** (`TargetDisk`, sauf un simple numéro) : l'installation lit `DiskConfiguration` avant d'exécuter une commande, elle ne peut
  donc pas recevoir un numéro calculé. Le fichier n'a alors ni `DiskConfiguration` ni `InstallTo` ; il porte trois fichiers dans un bloc
  `urn:ntlike:setup` (`install.cmd`, `disks.vbs`, `layout.txt`), que les dernières commandes windowsPE extraient et lancent. `install.cmd`
  contrôle support, édition et micrologiciel avant tout effacement, puis fait le travail de l'installation : partitions, image, pilotes,
  `$OEM$`, `Panther\unattend.xml`, Windows RE, démarrage. Le moindre doute rend la main à l'installation, dont la page des disques s'ouvre
  (NTL-UNATT-097). L'édition est celle de l'index ou du nom choisi, sinon la seule de l'image que désigne la clé, puis `ei.cfg` ; sinon le
  poste la demande. La clé (preset, `PID.txt`, GVLK d'un serveur) est aussi écrite en specialize, puisque l'installation ne la pose pas. Les
  commandes du script passent après celles des fragments windowsPE, dont les autres réglages d'installation restent sans effet
  (NTL-UNATT-099). Sans WinPE-StorageWMI, absent du boot.wim, `disks.vbs` lit les types de partitions par `diskpart` ; un SSD SATA et le
  numéro de série d'un NVMe lui échappent (NTL-UNATT-098). Un fragment qui décrit déjà le disque l'emporte (NTL-UNATT-096). Le client WDS n'exécute pas ces commandes : le disque s'y choisit sur le poste (NTL-UNATT-095).

### 3.6 Commandes

Ordre : commandes générées par NTLike, puis commandes du preset triées par `Order` (ordre de déclaration en cas
d'égalité), puis contributions des autres modules (même tri) ; renumérotation de 1 à N. Sont refusées : commande vide
(NTL-UNATT-060), caractère de contrôle (061), plus de 259 caractères pour `RunSynchronousCommand/Path` (062), plus de
500 commandes par liste (064) ; une valeur `WillReboot` hors `Always`/`Never`/`OnRequest` est ignorée (063).

### 3.7 Édition et clé de produit

- Hors planificateur : `EditionIndex` (≥ 1) puis `EditionName`, ou `UnattendRequest.InstallImageIndex` /
  `InstallImageName`. Avec `UseResolvedEdition = true` (planificateur du support), seule la sélection résolue par
  `UnattendPlanner.SelectMediaEdition` est utilisée.
- Clé du preset : format vérifié (NTL-UNATT-030) et comparée au catalogue des clés génériques (NTL-UNATT-031 si la GVLK
  ne correspond pas à l'édition visée). Sans clé : avec `AutoProductKey`, une édition Windows Server sélectionnée reçoit
  la GVLK publiée par Microsoft (NTL-UNATT-035 : activation par un serveur KMS) ; sinon `<Key />` vide.
- Édition cliente sans clé : aucune GVLK n'est écrite, même avec `AutoProductKey`. Elle éviterait que Windows ignore
  SetupComplete.cmd à cause d'une clé du canal OEM (`NTL-POST-033`), mais remplacerait l'activation OEM ou numérique du poste
  par une activation KMS. Un parc activé en volume indique sa clé dans `ProductKey`.

### 3.7 bis Fragments (`unattend.fragments`)

`UnattendFragments.Parse` accepte un `component`, un `settings` ou un document `unattend` entier ; l'espace de noms absent est
ajouté. `Merge` fusionne dans la passe choisie : même composant (nom et architecture), réglages réunis, le fragment l'emporte ; les
éléments de liste (`wcm:action="add"`) de même clé sont remplacés, les autres ajoutés. Codes : `NTL-UNATT-089` (planification),
`NTL-UNATT-152` et `153` (preset). `SMode` reconnaît `SkuPolicyRequired` (composant `Microsoft-Windows-CodeIntegrity`) dans un fragment
ou un fichier personnalisé (`NTL-UNATT-182`), et le mode S déjà écrit dans le registre d'une image.

### 3.8 Client WDS

`UnattendRequest.Wds` (`WdsClientSettings`) : identifiants en clair (NTL-UNATT-074 ; sans mot de passe, l'élément
`Password` est omis et le client demande les identifiants), image (`ImageName`, `ImageGroup`, `Filename` ; sans image,
NTL-UNATT-075). Toujours signalés : les paramètres `WindowsDeploymentServices` ne s'appliquent pas à Windows 11
(NTL-UNATT-073, build ≥ 22000) et, depuis les mises à jour du 14 avril 2026 (CVE-2026-0386), WDS ne transmet plus ce
fichier par défaut (déploiement « mains libres » désactivé ; NTL-UNATT-074). Le fichier étant lisible sans
authentification quand il est transmis, une clé de produit absente du catalogue des clés publiées (MAK, clé commerciale)
n'y est jamais écrite (NTL-UNATT-076).

## 4. Planificateurs

### 4.1 `UnattendPlanner.EmbedInImage`

Actif si `Unattend.Enabled && EmbedInImage` sur une édition d'install.wim. Scénario `ImageEmbedded` avec l'architecture,
la build et les informations de l'édition montée, le blob de jonction (méthode Unattend) et les commandes contribuées.
Avec `WriteToMedia` aussi : NTL-UNATT-070 (installée depuis le support, l'édition reçoit `autounattend.xml`, qui remplace
la copie intégrée).

`RemoveExisting` (étape `unattend.remove`) supprime d'abord les fichiers de réponses déjà dans l'image (`ImageAnswerFiles.Locations`, dans l'ordre de
« Windows Setup Automation Overview »), et l'étape du registre la valeur `HKLM\SYSTEM\Setup\UnattendFile`, lue avant eux.
Le fichier intégré étant écrit dans `Windows\Panther`, ceux de `Windows\Panther\Unattend`, que Windows lit avant lui, sont
supprimés dans tous les cas.

### 4.2 `UnattendPlanner.WriteMediaAnswerFile` et sélection de l'édition

Actif si `Unattend.Enabled && WriteToMedia`. Scénario `MediaInstall`, architecture et build de l'édition sélectionnée
(ou build commune des éditions traitées), commandes de `LastEditionContributions`.

`SelectMediaEdition(context)` (public, pour l'aperçu de la GUI) renvoie `MediaEditionSelection(FinalIndex, SourceIndex,
Info)` :

1. `EditionIndex` (prioritaire sur `EditionName`, NTL-UNATT-036 ; < 1 : NTL-UNATT-037 et aucune sélection).
2. `EditionName` : comparé au nom dans l'image finale (`Output.Renames`), puis au nom d'origine des éditions connues
   (`BuildRequest.KnownImages`) ; introuvable ou non vérifiable : NTL-UNATT-033 et aucune sélection.
3. Édition absente des éditions connues : NTL-UNATT-033 et aucune sélection.
4. Édition traitée : son index final.
5. Édition non traitée : supprimée par `RemoveOtherEditions` → NTL-UNATT-032 (erreur) et aucune sélection ; conservée →
   NTL-UNATT-032 (avertissement), installée sans personnalisation.
6. Sans sélection : l'unique édition traitée est retenue si elle est connue avec certitude (index demandés, éditions
   connues ou `RemoveOtherEditions`), NTL-UNATT-034 ; sinon l'édition est demandée pendant l'installation (NTL-UNATT-034).

Index finaux et noms viennent de `ImagePlanner.DescribeFinalInstallImage` (module Image), seule source de la
renumérotation : les options `EditionIndex` et `EditionName` désignent les éditions de l'image **source**, et l'index
écrit dans `autounattend.xml` est celui de l'image **produite**.

### 4.3 Fichier personnalisé

`Unattend.CustomAnswerFile` remplace le fichier généré (image et support). Si les entrées sont lisibles, il doit exister
(NTL-UNATT-001), être un XML bien formé sans DTD et avoir pour racine `unattend` de l'espace de noms
`urn:schemas-microsoft-com:unattend` (NTL-UNATT-002, `CheckCustomAnswerFile`). Sur le support, un fichier sans passe
windowsPE n'est pas reporté dans `Windows\Panther` par le programme d'installation (NTL-UNATT-005). Entrées non
lisibles : copié sans vérification (NTL-UNATT-003). Les autres réglages Unattend et les commandes contribuées ne sont
pas appliqués (NTL-UNATT-004) ; la jonction doit figurer dans le fichier (NTL-DOM-029).

### 4.4 `DomainPlanner.ApplyOffline`

Édition d'install.wim uniquement. La configuration est validée par `DomainJoinValidator.Validate` (problèmes ajoutés une
fois au plan).

| Mode | Réalisation | Vérifications du planificateur |
|---|---|---|
| `None` | rien (sauf renommage par modèle, § 4.6) | — |
| `Workgroup` | `JoinWorkgroup` dans le fichier généré ; sans fichier généré et hors `WORKGROUP` : extrait final `Add-Computer -WorkgroupName` + redémarrage (NTL-DOM-032) | fichier personnalisé : NTL-DOM-029 |
| `Unattend` | `UnattendedJoin` dans la passe specialize du fichier généré (identifiants en clair, NTL-DOM-014 ; ou `UnsecureJoin`, NTL-DOM-023) | sans fichier généré : NTL-DOM-013 ; fichier personnalisé : NTL-DOM-029 |
| `OfflineBlob` + `Unattend` | blob inséré dans `Identification/Provisioning/AccountData` (specialize) | blob lu par `Inputs` (NTL-DOM-008 à 010) ; entrées non lisibles : NTL-DOM-033 |
| `OfflineBlob` + `RequestOdj` | étape `djoin /requestodj /loadfile … /windowspath <montage>\Windows` ; le blob n'est jamais copié dans l'image (NTL-DOM-031) | blob non UTF-16 : NTL-DOM-034 ; extrait des administrateurs locaux si demandé |
| `PostSetup` | extrait final secret : attente du réseau, découverte d'un contrôleur (SRV DNS, puis TCP 389 et 445), renommage, `Add-Computer` avec unité d'organisation et nouvelles tentatives, administrateurs locaux, redémarrage (§ 4.5) | secret indisponible : NTL-SECRET-001 ; sans redémarrage : NTL-DOM-035 |
| `FogClient` | rien : le client FOG (module Déploiement) joint le poste avec les paramètres AD de l'hôte | NTL-DOM-017, 022, 027 |

Comptes de jonction : un UPN (`nom@domaine`) est utilisé tel quel ; sinon `CredentialDomain\nom` (domaine du compte,
NetBIOS ou DNS, par défaut le domaine joint). Administrateurs locaux (`LocalAdministrators`) : `DOMAINE\Nom`,
`nom@domaine` ou `Nom` (complété par le domaine joint) ; ajoutés au groupe `S-1-5-32-544` (nom localisé) par
ADSI (`Add-NtlikeAdministrator`, sans le module LocalAccounts de PowerShell 5.1), un membre déjà présent n'étant pas une erreur. Juste après la jonction, avant le redémarrage, Windows
peut ne pas encore résoudre ces noms : ceux qui manquent sont confiés à la tâche SYSTEM `\NTLike\LocalAdministrators`
(`Scripts\LocalAdministrators.ps1`, sans secret, au démarrage pendant sept jours au plus), qui réessaie pendant dix minutes, note le
résultat dans `LocalAdministrators.log` et se supprime une fois tous les membres ajoutés.

### 4.5 Extraits de post-installation

Tous en Windows PowerShell 4.0 ou suivant, exécutés en SYSTEM dans le script principal du module Post-installation ; des
fonctions fournies par ce module, ils n'utilisent que `Write-NtlikeLog`, `Wait-NtlikeNetwork`, `Request-NtlikeReboot` et
`Register-NtlikeAdministratorRetry`. Ils signalent un échec en levant une exception, n'appellent jamais `exit` ni `return` (ils sont
insérés dans le script principal) et préfixent leurs variables par `$ntl`.

| Libellé (constante de `DomainPlanner`) | Étape | Ordre | Secret | Redémarrage |
|---|---|---|---|---|
| `ComputerNameLabel` « Nom de l'ordinateur » | `Early` | `ComputerNameHookOrder` (-100) | non | si renommé |
| `PostSetupJoinLabel` « Jonction au domaine » | `Final` | `JoinHookOrder` (-100) | oui (`ContainsSecret`) | si `RebootAfterJoin` |
| `LocalAdministratorsLabel` « Administrateurs locaux du domaine » (jonction `RequestOdj`) | `Final` | `LocalAdministratorsHookOrder` (-90) | non | non |
| `WorkgroupLabel` « Groupe de travail » | `Final` | `JoinHookOrder` (-100) | non | si le groupe change |

L'extrait de jonction met les variables du mot de passe à `$null` après usage ; le script qui l'inclut est écrit
`Sensitive` et supprimé du poste par le module Post-installation (`ContainsSecret`). Il ne contient aucun des mots qui font
journaliser d'office un bloc de script par Windows PowerShell (événement 4104, lisible par tout utilisateur connecté) :
`ScriptChecks.AssertNoAutomaticScriptLogging` le vérifie. Si une stratégie active la journalisation des blocs de script, le
mot de passe de jonction figure en revanche dans le journal d'événements du poste.

**Déroulement de la jonction** (`DomainJoinScripts.PostSetupJoin`), sans dépendance à la langue de Windows (aucune sortie
d'outil n'est lue : ni `nltest`, ni `netdom`, dont les textes sont traduits) :

1. Contrôleurs de domaine : `Resolve-DnsName` sur `_ldap._tcp.dc._msdcs.<domaine>` (SRV), avec les tentatives et le délai du
   preset, puis connexion TCP aux ports 389 et 445. Sans réponse, un avertissement est journalisé et la jonction est tentée :
   Windows choisit lui-même son contrôleur.
2. Nom : `Rename-Computer`, puis `Add-Computer` avec `Options = JoinWithNewName, AccountCreate` (exemple 10 de la
   documentation d'`Add-Computer`) : le poste est joint directement sous son nom définitif, avec un seul redémarrage.
   `Add-Computer -NewName` joindrait le poste sous son nom provisoire, puis renommerait le compte dans l'annuaire : après une
   réinstallation, ce renommage échoue parce que l'ancien compte du poste existe encore (2224), et les tentatives suivantes
   échouent parce que le poste est déjà membre du domaine. Un membre d'un autre domaine n'est pas renommé avant la jonction ;
   un renommage impossible arrête la jonction.
3. Erreurs : `Add-Computer` ne donne que le texte traduit du code. L'extrait le compare aux textes que le même processus
   obtient pour les codes connus (`Win32Exception`) ; à défaut, il lit le code dans les lignes ajoutées à
   `%SystemRoot%\debug\netsetup.log`, qui n'est jamais traduit.
4. Ouverture de session automatique : ses valeurs sont lues avant la jonction et remises si Windows les a changées
   (`Restore-NtlikeAutoLogon`).

| Code | Traitement |
|---|---|
| 2732 (0xaac, `NERR_AccountReuseBlockedByPolicy`) | définitif : aucune nouvelle tentative, les conditions de réutilisation sont expliquées dans le journal |
| 1326, 1330, 1331, 1907, 1909 (identifiants refusés, compte expiré, désactivé ou verrouillé) | définitif : insister verrouillerait le compte de jonction |
| 8557 (quota de comptes ordinateurs ou droit manquant) | définitif |
| 2224 (`NERR_UserExists`) | une tentative supplémentaire, non décomptée, sans `AccountCreate` ni unité d'organisation (le compte reste où il est) |
| 5 (accès refusé) | nouvelles tentatives, puis échec |
| autres (1355, 53, 1231, 121, 1722, code inconnu…) | nouvelles tentatives après `RetryDelaySeconds`, `RetryCount` fois au plus, puis attente (§ 4.7) |

**Réutilisation d'un compte ordinateur** (durcissement du 11 octobre 2022, KB5020276, « Failure when you use an existing
computer account to join a domain ») : Windows ne l'accepte que si l'utilisateur qui joint le poste a **créé** le compte, si le
compte a été créé par un membre des groupes Admins du domaine, Administrateurs de l'entreprise ou Administrateurs, ou si le
propriétaire du compte figure dans la stratégie de groupe « Domain controller: Allow computer account re-use during domain
join » (mises à jour du 14 mars 2023 ou ultérieures sur les postes et les contrôleurs). Être propriétaire du compte ne suffit
donc pas.

### 4.6 Modèle de nom (`ComputerNameMode.Pattern`)

Le fichier de réponses impose `*` (nom aléatoire) pendant l'installation (NTL-UNATT-012) ; le nom est calculé après
l'installation par `Get-NtlikeComputerNameFromPattern` (`ComputerNamePatternScript.Definition`) :

- jetons `{SERIAL[:n]}` (numéro de série du BIOS, `Win32_BIOS`), `{MAC[:n]}` (adresse de la carte de référence, ci-dessous), `{RANDOM[:n]}` (n caractères parmi `ABCDEFGHJKLMNPQRSTUVWXYZ23456789`, 6 par
  défaut) ; `:n` garde les n derniers caractères (1 à 15) ; sans `:n`, un identifiant garde ceux qui tiennent dans le nom ;
  jetons insensibles à la casse ;
- numéro de série absent ou générique (`PlaceholderSerials`, caractère répété) : l'adresse MAC le remplace, et inversement ;
  sans aucun des deux, des caractères aléatoires. Chaque remplacement est un avertissement du journal ;
- résultat en majuscules, réduit à `[A-Z0-9-]`, tronqué à 15 caractères, tirets de début et de fin retirés ; un nom
  vide ou uniquement numérique est préfixé par `PC` ; un nom d'un seul caractère ou réservé est préfixé par `PC-` (`BA`
  donne `PC-BA`) : le nom calculé respecte toujours les règles du § 5.

Carte de référence (`Get-NtlikeReferenceAddress`, option `computerNameAddress`) : ni carte virtuelle, ni Bluetooth, ni adresse de
`computerNameIgnoredAddresses`. Le Wi-Fi se reconnaît par `MSFT_NetAdapter.NdisPhysicalMedium`.

| Valeur | Carte |
|---|---|
| `builtInWiredFirst` | intégrée avant USB, filaire avant sans fil, connectée d'abord |
| `builtInWiredOnly` | la même, filaires intégrées seulement |
| `anyConnected` | la même, cartes connectées seulement |
| `fogHost` | adresse principale de l'hôte FOG, lue dans `Windows\Setup\ntlike-fog-host.txt` que FOS dépose après l'image (`Fog-WindowsHost.sh`) ; une adresse `02:…`, fabriquée par FOG derrière un dock partagé, est refusée. Sans elle : `builtInWiredFirst`, ou rien sans nom de repli |

Avec `computerNameFallback: none`, un identifiant manquant ne donne aucun nom : le poste n'est ni renommé ni joint (§ 4.7).

Qui renomme :

| Jonction | Renommage |
|---|---|
| `None`, `Workgroup` | extrait `Early` « Nom de l'ordinateur » : `Rename-Computer -NewName … -Force` puis redémarrage ; un renommage déjà en attente est conservé ; un membre d'un domaine n'est pas renommé |
| `PostSetup` | le même extrait `Early`, sans redémarrage : les conditions `computerNames` des logiciels et scripts portent ainsi sur le nom définitif ; l'extrait de jonction reprend ce nom, et renomme lui-même le poste si ce premier essai a échoué (§ 4.5) |
| `Unattend`, `OfflineBlob`, `FogClient` | aucun (NTL-DOM-020 : renommer un membre du domaine exige des identifiants ; NTL-DOM-011 : nom du blob ; NTL-DOM-027 : FOG impose le nom) ; nom demandé avec `Unattend` et `unsecureJoin` : comparé seulement, § 5.1 |

Un modèle invalide est une erreur (NTL-UNATT-010) et aucun extrait n'est ajouté ; un fichier personnalisé ou
`Unattend.Enabled = false` désactive le renommage. Les mêmes règles valent pour l'extrait de jonction : un nom fixe ou un
modèle invalide (NTL-UNATT-010, NTL-UNATT-011), ou ceux d'une section `unattend` désactivée ou remplacée par un fichier
personnalisé, ne sont jamais utilisés ; le poste est joint sous son nom actuel (ou en attente).

### 4.7 Jonction qui attend

- **Quand.** Aucune tentative n'a réussi et Windows n'a refusé ni le compte, ni le droit (sans réseau ni contrôleur, surtout) ; aucun nom calculable sans
  nom de repli ; nom différent de celui choisi pour l'hôte FOG (modèle sans repli) ; compte d'un autre ordinateur
  (`domain.checkExistingAccount`). L'étape finit `Deferred`, la raison est une erreur du journal, aucun compte n'est créé.
- **Nom de FOG.** Une adresse de douze chiffres n'est pas un nom choisi : la différence est journalisée, la jonction se fait. Un modèle avec
  `{RANDOM}` prend le nom de l'hôte FOG (`Get-NtlikeComputerNameFromPattern -Strict`), sinon rien n'est comparé. La fiche date du
  déploiement et le poste ne demande rien à FOG : le journal dit de corriger FOG et de redéployer, ou de supprimer la fiche, relue à chaque essai.
- **Comment.** `Register-NtlikeWait` écrit le texte de l'étape (`$ntlSelf`) dans `State\Waiting`, fermé à tous sauf SYSTEM et administrateurs avant
  l'écriture, puis enregistre la tâche `\NTLike\DomainJoin` (ou `ComputerName`) : au démarrage, et à chaque connexion à un réseau (événement 10000 de
  `NetworkProfile` ; sans ce journal, au démarrage seulement). Une attente impossible à enregistrer est un échec de l'étape.
- **Secrets.** Fichier `.secrets` à côté du script, écrit par `Copy-NtlikeHookSecrets` : rien dans le script ni dans une commande.
- **Essai.** Il attend la fin de `PostSetup.ps1` (verrou `NTLike-PostSetup`, ou reprise attendue, un quart d'heure au plus), et garde le nom choisi au
  premier essai. Poste déjà joint, même à un autre domaine : rien n'est refait. Le redémarrage attend la fin des logiciels reportés (verrou
  `NTLike-Deferred`, une heure au plus). Une session ouverte n'est pas coupée : la jonction prend effet au redémarrage suivant.
- **Fin.** Réussite, refus définitif, ou trente jours, après un dernier essai (sans réseau, l'horloge était peut-être fausse) : tâche, script et mot de
  passe supprimés. Le kit de capture FOG les retire aussi, avec ou sans sysprep.
- **Fichier de réponses.** `DomainPlanner.EffectiveJoin` déplace la jonction `unattend` après l'installation quand le modèle est sans repli
  (NTL-DOM-037) : Windows joindrait sous un nom aléatoire. Pas pour `unsecureJoin` ni pour `djoin`, dont le compte est créé d'avance.
- **Compte existant** (`Get-NtlikeDomainAccount`, LDAP avec le compte de jonction) : identifiant SMBIOS noté dans `netbootGUID` ou, à
  défaut, dans la description (`NTLike <identifiant>`). Le même : compte repris. Un autre : attente. Absent, ou annuaire illisible : jonction, avec un
  avertissement. L'identifiant est noté après la jonction, si le compte de jonction en a le droit. L'adresse du nom n'est pas
  comparée : elle le donne déjà. Vingt zéros puis une adresse dans `netbootGUID` viennent de WDS (compte préparé d'après l'adresse) : celle d'une
  carte du poste, compte repris, sinon attente ; WDS s'en sert, la note ne la remplace pas. Une valeur nulle ne vaut pas une note.

## 5. Nom de l'ordinateur

| `ComputerNameMode` | `ComputerName` écrit |
|---|---|
| `Random` | `*` |
| `Fixed` | le nom (règles ci-dessous ; invalide ou absent : `*`, NTL-UNATT-010/011) |
| `Prompt` | `*`, puis question (§ 5.1) |
| `Pattern` | `*`, puis renommage (§ 4.6) |

Règles communes : `Ntlike.Core.Utilities.ComputerNameRules`, utilisées par `UnattendValidation.CheckComputerName`,
`PresetValidator`, `DomainPlanner` et le script du § 4.6 (qui reprend la même liste de noms réservés). Elles suivent « Naming
conventions in Active Directory for computers, domains, sites, and OUs » (Microsoft Learn), le nom NetBIOS d'un poste étant
aussi son nom d'hôte DNS :

- 2 à 15 caractères parmi `[A-Za-z0-9-]`, ni tiret en tête ou en fin, ni uniquement des chiffres ;
- pas une des 66 chaînes SID de deux lettres du langage SDDL (« SID Strings », `BA`, `SY`, `DC`…), ni `GATEWAY`, `GW` ou
  `TAC` (RFC 952), ni un mot réservé de Windows (19 mots sans espace : `SERVER`, `DOMAIN`, `USERS`…).

`Problems` renvoie tous les problèmes (un code du validateur par règle), `Check` la raison en français. Un modèle
(`CheckComputerNamePattern`) doit contenir au moins un jeton et prévoir 15 caractères au plus (texte fixe et longueurs des
jetons ; un jeton sans longueur compte pour un caractère).

### 5.1 Nom demandé (`ComputerNameMode.Prompt`)

Windows ne pose plus la question depuis Windows 10. `ComputerNamePrompt` s'en charge ; choix faits :

- **Question.** `Windows\Setup\NTLike\Naming\ComputerName.ps1`, écrit par `DomainPlanner.ApplyOffline` dès que le fichier de réponses est généré,
  même s'il voyage à part ; première commande de la passe specialize, sans effet dans une autre image (`if exist`). Une fenêtre, sinon la
  console ; fermée, elle revient. Règles de `ComputerNameRules`, et noms des comptes locaux refusés comme par NTL-UNATT-122.
- **Où le nom va.** Dans le fichier que Windows lit (`HKLM\SYSTEM\Setup!UnattendFile`), puis `Panther\unattend.xml`, `Panther\Unattend\` et
  `System32\Sysprep\` ; jamais hors de `C:\Windows`. Encodage gardé. La réponse reste dans `State\ComputerName.txt`, avec `CloneTag` (date
  du sysprep) : un redémarrage dans la passe ne repose pas la question, une copie de l'ordinateur si.
- **Filet.** L'étape « Nom de l'ordinateur » compare le nom en service à la réponse et ne demande un redémarrage que s'ils diffèrent. Question
  impossible : nom aléatoire gardé, étape en échec, raison au journal `ComputerName.log` et au rapport.
- **Jonction.** Règles d'un modèle sans nom de repli : la jonction `unattend` est faite après l'installation (NTL-DOM-037), sauf `unsecureJoin` :
  le nom saisi doit alors être celui du compte créé d'avance (NTL-DOM-020), et l'étape « Nom de l'ordinateur » échoue, sans renommer, si un
  membre du domaine en porte un autre. Sans réponse, la jonction se fait sous le nom du poste : personne ne répondra plus tard, attendre
  n'apporterait rien.
- **Nom proposé** (`computerName`). Nom, début de nom ou modèle, calculé au moment de la question avec la carte de référence, les adresses
  ignorées et le nom de repli du preset ; sans jeton, ces trois réglages ne se montrent pas. Un texte refusé n'est qu'un avertissement
  (NTL-UNATT-119, NTL-UNATT-010) : la case est vide, rien n'est bloqué.
- **Ailleurs.** Rapport : nom attendu = réponse, sauf jonction par FOG ou `djoin`. Capture FOG : réponse retirée avant sysprep. FOG-042 si
  l'inscription donne aussi un nom. Essais : le premier démarrage attend quelqu'un, Windows Server compris.
- **Imports.** La commande de la question redonne le mode `prompt` (le nom proposé, qui vit dans le script, est perdu) ; sans `ComputerName`, le nom
  est aléatoire, comme pour Windows. NTLite : `[Prompt]` et `%SERIAL%`. Jonction du même fichier : `postSetup` dans les deux cas, sans fragment (ni
  `UnattendedJoin` ni `DomainAccounts`) ; ce que le preset n'a pas pu en prendre est signalé (NTL-IMP-001).
  MDT : `SkipComputerName=NO`, `OSDComputerName` devient le nom proposé.
- **NTL-UNATT-013** ne reste que pour un fichier généré sans construire l'image : hors d'une image de ce preset, rien ne pose la question.

## 6. Catalogues

Ressources incorporées lues par `EmbeddedCatalog` ; les identifiants (`id`) sont stables et en minuscules.

| Fichier | Classe | Entrées | Contenu |
|---|---|---|---|
| `locales.json` | `LocaleCatalog` | 85 (`id` = étiquette en minuscules, ex. `fr-fr`) | étiquette, LCID, disposition de clavier par défaut (`InputLocale = LCID:KLID`), GeoID, langue d'affichage des supports |
| `timezones.json` | `TimeZoneCatalog` | 144 (`id` dérivé de l'identifiant Windows, ex. `romance-standard-time`) | identifiant Windows (`TimeZone`), nom français, décalage standard |
| `product-keys.json` | `ProductKeyCatalog` | 31 (`gvlk-*`) | clés client KMS (GVLK) publiées par Microsoft, éditions (`EditionID`), build minimale ; aucune clé commerciale |

Provenance (avis de tiers) : LCID, dispositions de clavier, GeoID, langues d'affichage et identifiants/décalages des
fuseaux horaires proviennent de *unattend-generator* de Christoph Schneegans (fichiers `resource/UserLocale.json`,
`resource/ImageLanguage.json`, `resource/TimeOffset.json`, commit `cd033fc`, licence MIT, Copyright (c) 2024-2026
Christoph Schneegans) ; LCID de zh-CN et zh-TW : spécification Microsoft [MS-LCID] ; GVLK : Microsoft Learn, « KMS client
activation and product keys » ; noms français : NTLike. Les sources figurent aussi dans chaque fichier (`sources`).

## 7. API publique (vague CLI/GUI)

| Type ou membre | Rôle |
|---|---|
| `UnattendGenerator.Generate(UnattendRequest)` / `GenerateDocument(UnattendRequest)` | Génère le texte / le document (octets, passes, problèmes, `ContainsSecrets`). |
| `UnattendRequest` (`Scenario`, `Options`, `Domain`, `Architecture`, `Build`, `Secrets`, `OfflineDomainBlob`, `Wds`, `Extra*Commands`, `TargetImage`, `InstallImageIndex`, `InstallImageName`, `UseResolvedEdition`) | Demande de génération. |
| `UnattendScenario`, `WdsClientSettings` | Scénarios et paramètres du client WDS (utilisés par le module Déploiement). |
| `UnattendDocument` (`Text`, `GetBytes`, `ToXDocument`, `Passes`, `Issues`, `HasErrors`, `ContainsSecrets`, `FileEncoding`) | Résultat d'une génération. |
| `UnattendPassword.Encode` / `TryDecode` / `Suffix`, `UnattendPasswordKind` | Masquage des mots de passe. |
| `UnattendValidation.Check*` (`ComputerName`, `ComputerNamePattern`, `AccountName`, `WorkgroupName`, `DomainName`, `ProductKey`, `LanguageTag`, `InputLocale`, `OrganizationalUnit`, `JoinUsername`), `NormalizeProductKey`, `DomainFromDistinguishedName`, `ComputerNamePatternMaxLength`, constantes `Max*` | Validation des saisies (message français ou null). |
| `LocaleCatalog`, `TimeZoneCatalog`, `ProductKeyCatalog` (`All`, `Find*`, `DisplayLanguages`, `DefaultInputLocale`, `FindGvlk`) | Listes de choix de la GUI et validation. |
| `UnattendPlanner.EmbedInImage`, `WriteMediaAnswerFile` | Étapes du plan. |
| `UnattendPlanner.SelectMediaEdition`, `MediaEditionSelection` | Édition installée par `autounattend.xml` (aperçu). |
| `UnattendPlanner.CheckCustomAnswerFile`, `MediaAnswerFileName` | Vérification d'un fichier personnalisé, nom du fichier du support. |
| `ComputerNamePatternScript` (`Definition`, `Invocation`, `FunctionName`, `DefaultRandomLength`) | Calcul PowerShell des noms par modèle (réutilisable). |
| `DomainPlanner.ApplyOffline` et constantes (`*Label`, `*HookOrder`, `DefaultWorkgroup`) | Étapes et extraits de jonction. |
| `DomainJoinValidator.Validate`, `EffectiveRetryCount`, `EffectiveRetryDelaySeconds`, `CredentialDomain` | Validation de la jonction. |
| `DomainAccountName.TryParse` | Analyse `DOMAINE\Nom`, `nom@domaine`, `Nom`. |
| `OfflineDomainBlob.Read` / `Normalize`, `OfflineBlobContent`, `OfflineBlobEncoding` | Décodage d'un fichier `djoin /savefile` ou `/printblob` (UTF-16 LE avec ou sans BOM, UTF-16 BE ou UTF-8 avec BOM, ASCII ; base64 vérifiée). |

## 8. Codes des problèmes

### 8.1 `NTL-UNATT-*`

| Code | Gravité | Signification |
|---|---|---|
| 001 | Erreur | Fichier personnalisé introuvable. |
| 002 | Erreur | Fichier personnalisé illisible ou invalide (XML, racine). |
| 003 | Avertissement | Fichier personnalisé non vérifiable pendant la planification. |
| 004 | Info / Avert. | Fichier personnalisé : réglages Unattend ignorés ; commandes contribuées non insérées. |
| 005 | Avertissement | Fichier personnalisé du support sans passe windowsPE. |
| 010 | Erreur | Nom, modèle, nom proposé ou mode de nommage invalide (`*` utilisé). |
| 011 | Erreur | Nom fixe absent (`*` utilisé). |
| 012 | Info | Nom calculé après l'installation selon le modèle. |
| 013 | Avertissement | Nom demandé, mais fichier généré sans construire l'image : aléatoire hors d'une image de ce preset. |
| 020 | Erreur | Nom de compte local invalide, ou identique au nom de l'ordinateur. |
| 021 | Erreur | Compte local défini plusieurs fois. |
| 022 | Avertissement | Aucun compte administrateur créé. |
| 023 | Avertissement | Compte local sans mot de passe. |
| 024 | Erreur | Connexion automatique sans nom d'utilisateur. |
| 025 | Avertissement | Connexion automatique d'un compte non créé par le fichier. |
| 026 | Avertissement | Nombre de connexions automatiques invalide (1 utilisé). |
| 027 | Info | Mots de passe en clair (`HidePasswords = false`). |
| 028 | Avertissement | Administrateur intégré activé sans mot de passe. |
| 029 | Avertissement | Texte trop long, tronqué. |
| 030 | Erreur | Clé de produit invalide. |
| 031 | Avertissement | GVLK d'une autre édition que l'édition visée. |
| 032 | Erreur / Avert. | Édition sélectionnée non traitée (supprimée / installée sans personnalisation). |
| 033 | Avertissement | Édition nommée introuvable ou non vérifiable. |
| 034 | Info | Édition retenue automatiquement, ou aucune sélection. |
| 035 | Info | GVLK insérée pour une édition Windows Server. |
| 036 | Avertissement | Édition sélectionnée par index et par nom (index utilisé). |
| 037 | Erreur | Index d'édition < 1. |
| 040 | Avertissement | Disposition de disque sans effacement. |
| 041 | Info | Disque effacé : numérotation des disques à vérifier. |
| 042 | Erreur | Disposition inconnue, taille ou numéro de disque invalide. |
| 043 | Avertissement | Partition EFI < 200 Mo ou de récupération < 300 Mo. |
| 044 | Info | Attributs GPT de la partition de récupération posés par commande (ou impossibles depuis WDS). |
| 045 | Info | Build ≥ 26100 : échecs de `DiskConfiguration` signalés par la communauté. |
| 050 | Erreur | Étiquette de langue invalide. |
| 051 | Avertissement | Langue absente du catalogue. |
| 052 | Erreur | Disposition de clavier invalide. |
| 053 | Avertissement | Fuseau horaire inconnu. |
| 054 | Avertissement | `UILanguage` n'est pas une langue d'affichage. |
| 055 | Avertissement | Langue d'affichage absente de l'édition. |
| 060 | Avertissement | Commande vide ignorée. |
| 061 | Erreur | Commande avec saut de ligne ou caractère de contrôle. |
| 062 | Erreur | Commande de plus de 259 caractères. |
| 063 | Avertissement | Valeur `WillReboot` invalide. |
| 064 | Erreur | Plus de 500 commandes dans une liste. |
| 065 | Avertissement | Dossier de pilotes vide ou invalide. |
| 070 | Avertissement | Fichier intégré à l'image et écrit sur le support. |
| 071 | Info | Source WIM : `autounattend.xml` écrit dans le dossier de sortie. |
| 072 | Avertissement | Architecture inconnue (amd64 utilisé). |
| 073 | Avertissement | Paramètres WDS sans effet sur Windows 11. |
| 074 | Info / Avert. | Identifiants WDS : absents, sans mot de passe, en clair ; CVE-2026-0386. |
| 075 | Avertissement | Aucune image WDS indiquée. |
| 076 | Avertissement | Clé de produit non publiée : omise du fichier du client WDS. |
| 080 | Info | `CopyProfile` hors scénario sysprep (ignoré). |
| 081 | Avertissement | `BypassNRO` peu fiable (un compte local suffit à éviter le compte Microsoft). |
| 082 | Avertissement | Contrôle de compte d'utilisateur désactivé. |
| 083 | Avertissement | `SkipRearm`. |
| 084 | Avertissement | Valeur `ProtectYourPC` invalide (3 utilisé). |
| 085 | Avertissement | Bureau à distance sans NLA. |
| 086 | Info | Écran de création de compte de l'OOBE laissé affiché. |
| 087 | Avertissement | Caractères interdits retirés des valeurs. |
| 088 | Avertissement | `DoNotCleanUpNonPresentDevices` sans `PersistAllDeviceInstalls`. |
| 095 | Avertissement | Règle de disque et fichier du client WDS : le disque est choisi sur le poste. |
| 096 | Avertissement | Règle de disque sans effet : un fragment décrit déjà le disque. |
| 097 | Info | Règle de disque : un script choisit le disque et installe Windows. |
| 098 | Avertissement | Règle de disque qui demande WinPE-StorageWMI (SSD, numéro de série), absent du boot.wim. |
| 099 | Avertissement | Fragment windowsPE dont des réglages sont sans effet avec la règle de disque. |

### 8.2 `NTL-DOM-*`

| Code | Gravité | Signification |
|---|---|---|
| 001 | Erreur | Domaine absent. |
| 002 | Erreur | Nom DNS du domaine invalide. |
| 003 | Erreur | Compte de jonction absent. |
| 004 | Erreur | Compte de jonction invalide. |
| 005 | Erreur | Mot de passe de jonction absent. |
| 006 | Erreur | Unité d'organisation invalide. |
| 007 | Erreur | Jonction hors ligne sans fichier de blob. |
| 008 | Erreur | Fichier de blob introuvable. |
| 009 | Erreur | Fichier de blob illisible. |
| 010 | Erreur | Fichier de blob invalide ou trop volumineux. |
| 011 | Avertissement | Jonction hors ligne sans nom fixe (le nom est celui du blob). |
| 012 | Avertissement | Un blob = un seul poste. |
| 013 | Avertissement | Jonction par le fichier de réponses sans fichier généré. |
| 014 | Avertissement | Mot de passe de jonction en clair dans le fichier de réponses. |
| 015 | Erreur | Groupe de travail invalide. |
| 016 | Avertissement | Unité d'organisation d'un autre domaine. |
| 017 | Info | Jonction déléguée au client FOG. |
| 018 | Avertissement | Tentatives ou délai hors limites (ramenés dans l'intervalle). |
| 019 | Info | Jonction après l'installation : mot de passe dans le script, marqué sensible. |
| 020 | Avertissement | Modèle de nom avec une jonction par le fichier : poste non renommé. |
| 021 | Avertissement | Unité d'organisation ignorée par la jonction hors ligne. |
| 022 | Avertissement | Identifiants ignorés par le client FOG. |
| 023 | Info | `UnsecureJoin` : compte ordinateur à pré-créer. |
| 024 | Info | Groupe de travail : paramètres de domaine ignorés. |
| 025 | Avertissement | Administrateurs locaux ignorés pour ce mode. |
| 026 | Erreur | Blob non fourni au générateur (méthode Unattend). |
| 027 | Info | Client FOG : FOG impose le nom. |
| 028 | Avertissement | Administrateur local de forme invalide, ignoré. |
| 029 | Avertissement | Fichier personnalisé : la jonction n'y est pas ajoutée. |
| 030 | Erreur | Domaine du compte de jonction invalide. |
| 031 | Info | Jonction par `djoin /requestodj` sur l'image montée. |
| 032 | Info | Groupe de travail appliqué par la post-installation. |
| 033 | Erreur | Blob non lisible pendant la planification (méthode Unattend). |
| 034 | Avertissement | Blob non UTF-16 pour `djoin /requestodj`. |
| 035 | Info | Jonction après l'installation sans redémarrage. |
| 036 | Erreur | Mode ou méthode de jonction inconnus. |
| 037 | Info | Modèle sans nom de repli : jonction du fichier de réponses faite après l'installation. |
| 038 | Avertissement | Compte existant non vérifié : seule une jonction après l'installation le fait. |

## 9. Sécurité

- **Masquer n'est pas chiffrer** : la valeur `PlainText=false` se décode trivialement (`UnattendPassword.TryDecode`).
  Les identifiants de jonction, `MachinePassword`, la connexion automatique d'un compte du domaine et les identifiants
  WDS sont toujours en clair. Utiliser des comptes dédiés aux droits minimaux (jonction seule, lecture des images WDS).
- Tout fichier contenant un secret ou un blob est écrit avec `WriteTextFileAction.Sensitive = true` (non journalisé) ;
  l'extrait de jonction après l'installation porte `ContainsSecret = true`. Aucun secret n'apparaît dans les messages,
  les commentaires des scripts ou `ToString()` (`PostSetupJoinSettings`, `DomainBlobRead`, `OfflineBlobContent`).
- Le programme d'installation efface les mots de passe de domaine et les clés de produit de sa copie mise en cache après
  chaque passe, mais `Windows\Panther\unattend.xml`, `unattend-original.xml` et les copies de sysprep restent sur le
  poste : leur suppression relève du nettoyage du module Post-installation (`CleanupAnswerFiles`). Le contenu exact
  d'`unattend-original.xml` et les droits du dossier Panther n'ont pas été vérifiés : ces copies sont traitées comme lisibles
  par tout utilisateur du poste. Un `autounattend.xml` reste sur le support : protéger l'ISO ou la clé.
- Le blob djoin est un secret machine (mot de passe du compte ordinateur) : la méthode `RequestOdj` l'applique depuis le
  poste de construction sans le copier dans l'image ; la méthode `Unattend` l'insère dans le fichier de réponses (fichier
  sensible). Un blob ne vaut que pour un poste.
- Fichier personnalisé : lu sans DTD ni résolution externe (`DtdProcessing.Prohibit`, `XmlResolver = null`). La copie
  (`CopyAction`) est marquée `Sensitive` si `AnswerFileSecretScan` y trouve un élément `…Password`, `AccountData` ou
  `Credentials` (commentaires compris) ou une clé de produit non publiée, ou si le fichier n'a pas pu être lu pendant la
  planification. Un mot de passe écrit dans une commande (`net user`, script) n'est pas reconnu.
- WDS : depuis le 14 avril 2026 (CVE-2026-0386), le déploiement « mains libres » est désactivé par défaut ; le réactiver
  expose le fichier du client et ses identifiants à tout client du réseau.

## 10. Limites connues

- Essayé pour de vrai (23 décembre 2026, Windows 11 Entreprise 25H2, sans réseau puis raccordé) : partitions automatiques avec
  récupération en tête, comptes locaux, page Réseau masquée, ouverture de session automatique, nom par modèle, jonction après
  l'installation à un contrôleur Samba (unité d'organisation, administrateurs locaux). Le reste n'est validé que par des tests de
  structure et de contenu, et par des commandes simulées ; rien n'a été essayé avec un domaine de Microsoft.
- Administrateurs locaux non résolus juste après la jonction : la tâche `LocalAdministrators` (§ 4.4) ne réessaie qu'aux
  démarrages des sept jours suivants ; un nom inexistant n'est signalé que dans son journal.
- Windows 11 24H2 et suivants : des échecs de `DiskConfiguration`/`InstallTo` sont signalés par la communauté
  (NTL-UNATT-045) ; non reproduits avec 25H2 dans une machine virtuelle.
- Partition de récupération en tête (exemple Microsoft) : les mises à jour de WinRE ne peuvent pas l'agrandir.
- `BypassNRO` est peu fiable sur Windows 11 25H2 ; un compte local défini dans le fichier reste la méthode sûre.
- Le fichier du support reçoit les contributions de la dernière édition d'install.wim traitée : avec plusieurs éditions
  aux contributions différentes, seules celles de la dernière sont dans `autounattend.xml` (les fichiers intégrés à
  chaque édition restent exacts).
- Encodage du blob attendu par `djoin /requestodj /loadfile` : UTF-16 (écrit par `/savefile`) supposé, autre encodage
  signalé (NTL-DOM-034) mais non bloquant.
- Administrateurs locaux donnés sans domaine (`Nom`) : complétés par le nom **DNS** du domaine
  (`corp.contoso.local\Nom`), forme non vérifiée avec `Add-NtlikeAdministrator` et `DomainAccounts` ; préférer
  `DOMAINE\Nom` ou `nom@domaine`.
- Une carte filaire intégrée sans câble est vue par Windows, pas par FOS : avec un dock seul, l'extension d'inscription de FOG et le poste ne
  peuvent pas partir de la même adresse. `fogHost` fait suivre celle de FOG.
- Vérification du compte existant et étape en attente : essayées avec un annuaire, un `Add-Computer` et un planificateur de tâches simulés seulement.
- Modèle de nom : pas de renommage pour une jonction pendant l'installation (identifiants requis) ; un numéro de série
  générique absent de `ComputerNamePatternScript.PlaceholderSerials` est pris pour un vrai (même nom sur plusieurs postes).
- Paramètres du client WDS sans effet sur Windows 11 (limite de Microsoft).
- Noms de fichiers : aucune règle de nom par passe n'est supposée. Le fichier s'appelle `autounattend.xml` à la racine du
  support, `unattend.xml` dans `Windows\Panther` ; celui de sysprep est désigné par son chemin complet (`/unattend:`).
- Jonction hors ligne : `djoin /requestodj` sur une image montée (sans `/localos`) et `Provisioning/AccountData` dans la passe
  specialize suivent la documentation, sans essai réel. Le fichier contient `Provisioning` ou `Credentials`, jamais les deux :
  leur priorité, non établie, n'intervient donc pas. `TimeoutPeriodInMinutes` n'est pas écrit (délai par défaut de Windows).
- `FirstLogonCommands` : Windows ne garantit ni leur ordre par rapport aux valeurs RunOnce, ni leur exécution si l'ordinateur
  redémarre avant elles ou pendant l'une d'elles : celles du preset passent donc par FirstLogon.ps1 dès que le fichier de réponses
  accompagne l'image (docs/dev/modules/g-postsetup.md, § 2).

## 11. Tronc commun

Modification (commit `spine:`) : `PlanContext.EndEdition` ne met à jour `LastEditionContributions` que pour une édition
d'install.wim. Auparavant, le traitement du `boot.wim` (après les éditions d'install.wim) écrasait les contributions et
`autounattend.xml` perdait les commandes des modules Déploiement et Post-installation. Seul ce module lit
`LastEditionContributions`.

Réglée depuis : index final d'une édition après `RemoveOtherEditions`, donné par
`ImagePlanner.DescribeFinalInstallImage` (§ 4.2).

Demandes d'évolution :

- Une validation commune de la longueur des commandes générées par les autres modules avant leur contribution (la limite
  de 259 caractères est appliquée ici, mais l'erreur arrive tard).
- Module Post-installation : ne pas renommer le poste de son côté quand `Unattend.ComputerNameMode = Pattern` ;
  les extraits « Nom de l'ordinateur » (étape `Early`) et « Jonction au domaine » (étape `Final`) s'en chargent et
  peuvent réutiliser `ComputerNamePatternScript`.

## 12. Tests

`tests/Ntlike.Core.Tests/Unattend` et `tests/Ntlike.Core.Tests/Domain` (xUnit, hors ligne, sous Linux) :

- fichiers « golden » complets (scénario support avec disque GPT et récupération, comptes, connexion automatique,
  commandes ; client WDS) comparés octet par octet, et déterminisme ;
- format : déclaration, ASCII et références de caractères, CRLF, absence d'éléments vides, attributs des composants,
  ordre des passes, nettoyage des caractères interdits ;
- validations, masquage des mots de passe (aller-retour), catalogues (identifiants uniques, formats, sources) ;
- chaque réglage du générateur par passe, commandes (fusion, renumérotation, limites, longueur des commandes générées) ;
- secrets d'un fichier de réponses (`AnswerFileSecretScanTests`) : même règle dans le module et dans les scripts WDS ;
- planificateurs : placement, sensibilité, fichier personnalisé, sélection de l'édition, contributions, jonction par
  mode, extraits (syntaxe PowerShell 5.1 via `ScriptChecks.AssertPowerShell51`, absence d'`exit`), renommage par
  modèle, décodage des blobs djoin ;
- fonction de nom par modèle exécutée (valeurs matérielles vides hors Windows) ;
- jonction exécutée avec des commandes simulées (`DomainJoinScriptTests`) : ordre renommage puis jonction, codes
  2732 et 2224, erreurs définitives et passagères, code lu dans `netsetup.log`, test des ports sans outil.
