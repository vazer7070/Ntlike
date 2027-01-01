# Module H : support d'installation (ISO) et services Windows

Ce module couvre :

- la **préparation de la source** : extraction d'un ISO, copie ou vérification d'un dossier de support ;
- la **création de l'ISO** final : oscdimg de l'ADK, ou IMAPI2 quand l'ADK est absent ;
- la mise à jour des fichiers de démarrage **« Windows UEFI CA 2023 »** ;
- les **services propres à Windows** du projet `Ntlike.Platform.Windows` : DPAPI, localisation des outils et de l'ADK,
  élévation.

Fichiers :

| Chemin | Contenu |
|---|---|
| `src/Ntlike.Core/Media/` | Planificateur (`MediaPlanner`), règles d'étiquette, de chemin de sortie et d'amorçage, codes de diagnostic. |
| `src/Ntlike.Core/Templates/Media/` | Scripts Windows PowerShell 5.1 (ressources incorporées) : `Common.ps1`, `ExtractIso.ps1`, `CopyMediaFolder.ps1`, `VerifyMedia.ps1`, `VerifyBootMount.ps1`, `UpdateBootFiles2023.ps1`, `CreateIso.ps1`. |
| `src/Ntlike.Platform.Windows/` | `DpapiSecretProtector`, `WindowsToolLocator`, `WindowsToolSet`, `ToolProbe`, `AdkLocator`/`AdkInfo`, `Elevation`. |
| `tests/Ntlike.Core.Tests/Media/`, `tests/Ntlike.Core.Tests/Platform/` | Tests unitaires, lignes oscdimg de référence et exécution réelle des scripts avec `pwsh`. |

## 1. Préparation de la source : `MediaPlanner.PrepareSource(context)`

Appelée en premier par `PlanBuilder`, sans cible (`context.Target == null`). Avec une cible, elle ne produit rien.

**Étape `workspace`** (toujours produite) : création des dossiers `Media`, `Mount\Install`, `Mount\WinRE`, `Mount\Boot`,
`Mount\Kit`, `Scratch`, `Temp`, `Logs` et `Output` de l'espace de travail.

Étapes suivantes, selon `BuildRequest.SourceKind` :

| Source | Étapes | Contrôles à la planification |
|---|---|---|
| `Iso` | `media.extract` (`ExtractIso.ps1`) | Chemin absolu (NTL-MEDIA-012). ISO hors du dossier `Media` (NTL-MEDIA-007). ISO présent si `IPlanInputs` est disponible (NTL-MEDIA-001 ; l'étape reste dans le plan). |
| `MediaFolder` + copie | `media.copy` (`CopyMediaFolder.ps1`) | Chemin absolu. Dossier présent (NTL-MEDIA-002). `sources\install.wim`, `.esd` ou `.swm` présent (NTL-MEDIA-003). Plusieurs images d'installation (NTL-MEDIA-010). `boot.wim` absent (NTL-MEDIA-011). Dossier distinct de l'espace de travail (NTL-MEDIA-005). |
| `MediaFolder` sans copie | `media.verify` (`VerifyMedia.ps1`) | Mêmes contrôles. NTL-MEDIA-004 (Info) : le dossier est modifié sur place. |
| `MediaFolder` = `<espace>\Media` | `media.verify` | NTL-MEDIA-006 (Info). |
| `Wim`, `Esd`, `Swm` | aucune | Pas de support : pas d'ISO possible (voir NTL-ISO-001). |
| `ExistingMountDirectory` | aucune | NTL-MEDIA-008 (Info) : le support existant est réutilisé tel quel. |

Une source vide produit NTL-MEDIA-009 (Erreur).

**Comportement des scripts :**

- **`ExtractIso.ps1`** :
  - refuse un dossier `Media` contenant une image encore montée par DISM (`Get-WindowsImage -Mounted`) ;
  - réutilise un ISO déjà attaché, sans le détacher ensuite ;
  - sinon l'attache avec `Mount-DiskImage`. Si l'attachement échoue (ISO marqué « fichier partiel », par exemple), il
    copie l'ISO dans `Temp\global\source.iso`, retire l'attribut partiel (`fsutil sparse setflag … 0`) et l'attache de
    nouveau ;
  - attend la lettre de lecteur (15 s), puis se rabat sur `mountvol` avec une lettre libre ;
  - copie le contenu avec `robocopy /MIR`, puis détache l'ISO dans un bloc `finally`.
- **`CopyMediaFolder.ps1`** : `robocopy <source> <Media> /MIR /COPY:DT /DCOPY:T /R:2 /W:2 /XJ`, en excluant
  `System Volume Information` et `$RECYCLE.BIN`. Un code de retour de 8 ou plus est un échec, 0 à 7 un succès. La copie
  est refusée vers la racine d'un lecteur et quand la source et la destination se chevauchent.
- **Tous** retirent ensuite l'attribut lecture seule des fichiers du support et vérifient la présence de l'image
  d'installation (`Test-NtlikeMedia`).

### Contenu du support (`MediaContentPlanner`)

`media.*` : fichiers copiés, puis retraits, `sources\ei.cfg` et `sources\PID.txt`, avant l'ISO, la copie en dossier et les kits
(`ActionsFor(context, dossier)` pour le kit réseau). Codes `NTL-MEDIA-020` à `025` ; `NTL-MEDIA-120` à `125` pour le preset.

## 2. Création de l'ISO : `MediaPlanner.CreateIso(context)`

Appelée après la mise à jour de `boot.wim` et l'écriture du fichier de réponses.

- **Déclenchement** : `Output.CreateIso` ou `BuildRequest.IsoOutputPath`.
- **Refus** :
  - avec une image montée réutilisée (NTL-ISO-012) ;
  - sans support (NTL-ISO-001).
  
  Ces deux diagnostics sont des erreurs si l'ISO est demandé explicitement par `IsoOutputPath`, sinon des
  avertissements.

### Chemin de sortie (`IsoOutputPath.Resolve`)

1. Priorité : `BuildRequest.IsoOutputPath`, puis `Output.IsoPath`, puis `{output}\<nom du preset>.iso`.
2. Les guillemets sont retirés et les jetons développés (`{mount}` est refusé).
3. Un chemin relatif est placé sous `Output`. Un chemin terminé par `\` reçoit le nom par défaut. Sans extension,
   `.iso` est ajouté.
4. Sont refusés (NTL-ISO-007) : les caractères interdits, les noms réservés (`CON`, `COM1`…) et un point ou une espace
   finale. Sont aussi refusés un ISO situé dans le support (NTL-ISO-005) et un ISO identique à l'ISO source
   (NTL-ISO-006). `WinPath.ComparisonPath` compare les deux chemins comme Windows : `.` et `..`, préfixes `\\?\` et `\\.\`,
   points et espaces finaux.
5. Nom par défaut : `SanitizeFileName` remplace les caractères interdits par `_`, limite le nom à 100 caractères et
   ajoute `_` après un nom réservé. Exemple : `com1.preset` devient `com1_.preset`.

### Étiquette de volume (`IsoVolumeLabel`)

- **oscdimg** : 1 à 32 caractères `[A-Za-z0-9_-]`, passés par `-l` sans espace. Une étiquette non conforme est corrigée
  par `Sanitize` (accents retirés, autres caractères remplacés par `_`) avec NTL-ISO-002. Les règles de présentation
  plus strictes (`^[A-Z0-9_]+$`, conseillé) relèvent du validateur de presets (module I).
- **IMAPI2** (`ForImapi`) : 15 caractères au plus, `-` remplacé par `_`. Le SDK n'accepte que `[A-Za-z0-9._]` (UDF),
  et l'erreur documentée est IMAPI_E_INVALID_VOLUME_NAME. Une étiquette modifiée produit NTL-ISO-004.

### Amorçage (`IsoBootFiles`, `IsoBootSettings`)

**Mode** (`Output.IsoBootMode`) :
- `BiosAndUefi` : El Torito `p0` = `boot\etfsboot.com` et `pEF` = image UEFI.
- `UefiOnly` : `pEF` seul.
- Une image ARM64 connue (`context.Images`) force `UefiOnly`, avec NTL-ISO-008.

**Invite « Press any key »** (`Output.IsoNoPrompt`) : choisit `efisys_noprompt*.bin` plutôt que `efisys*.bin`.

**Certificat** (`Output.IsoBootCertificate`, propriété ajoutée par ce module) :

| Valeur | Effet |
|---|---|
| `Auto` (défaut) | Étape `iso.bootfiles` facultative : si `boot.wim` (index 1) contient `Windows\Boot\EFI_EX`, les fichiers 2023 sont copiés dans le support et l'ISO amorce avec `efisys*_EX.bin`. Sinon l'ISO reste « PCA 2011 ». NTL-ISO-009 (Info). |
| `UefiCa2023` | L'étape échoue si les fichiers `_EX` manquent. NTL-ISO-010 : le support ne démarre que sur des machines dont la base Secure Boot (DB) contient « Windows UEFI CA 2023 ». |
| `Pca2011` | `bootmgfw.efi`, `bootmgr.efi`, polices et images El Torito de 2011, pris dans `boot.wim` : un support qui avait ceux de 2023 revient à 2011, et perd ses `efisys*_EX.bin`. `iso create` ne les change (`iso.loader`, sans montage) que si le chargeur du support est celui de 2023. |
| `Both` | Comme `UefiCa2023`, et le chargeur de 2011 dans `efi\boot2011`. NTL-SB-001 (Info) : une ISO n'en démarre qu'un. |

La dernière étape, `iso.secureboot`, relit l'ISO produite et inscrit au rapport qui a signé chaque chargeur (module R).

**Étape `iso.bootfiles.verify`** (`VerifyBootMount.ps1`) : le plan s'arrête si `Mount\Boot` n'est pas vide. Sans cette
étape à part, le démontage `/Discard` de l'étape suivante perdrait les modifications d'une autre image restée montée dans
ce dossier, et les fichiers de démarrage de cette image seraient copiés dans le support. Après le démontage de l'image,
le plan peut être repris à cette étape.

**Étape `iso.bootfiles`** :
1. monte `boot.wim` (index 1) en lecture seule sous `Mount\Boot` (`DismArgs.MountImage`) ;
2. exécute `UpdateBootFiles2023.ps1` ;
3. démonte avec `/Discard` dans `Finally`.

`UpdateBootFiles2023.ps1` suit la procédure du script Microsoft `Make2023BootableMedia.ps1` :
- `bootmgfw_EX.efi` est copié en `efi\boot\bootx64.efi` (ou `bootaa64.efi`, nom déduit de l'en-tête PE) ;
- `bootmgr_EX.efi` est copié en `bootmgr.efi` ;
- les polices `*_EX.ttf` sont copiées dans `efi\microsoft\boot\fonts` ;
- `boot.stl` est copié ;
- les images El Torito `efisys*_EX.bin` (`DVD_EX`) sont copiées **en dernier**. Une mise à jour interrompue laisse donc
  les images 2011 choisies.

**Candidats** (`IsoBootFiles.Candidates`) :
- En mode `Auto`, deux groupes dans l'ordre : 2023, puis 2011.
- Dans chaque groupe : BIOS+UEFI, puis UEFI seul.
- Avec `NoPrompt` : sans invite, puis avec invite.

`CreateIso.ps1` retient **à l'exécution** le premier candidat dont tous les fichiers existent. Chaque repli affiche
ses notes en avertissement.

### Lignes oscdimg exactes (`OscdimgCommandLine.Build`)

```text
-m -o -u2 -udfver102 -l<ETIQUETTE> -bootdata:2#p0,e,b"<racine>\boot\etfsboot.com"#pEF,e,b"<racine>\efi\microsoft\boot\efisys.bin" "<racine>" "<sortie.iso>"
-m -o -u2 -udfver102 -l<ETIQUETTE> -bootdata:1#pEF,e,b"<racine>\efi\microsoft\boot\efisys.bin" "<racine>" "<sortie.iso>"
```

- `-m` : pas de limite de taille.
- `-o` : déduplication des fichiers identiques.
- `-u2 -udfver102` : UDF 1.02 seul.
- `-t` (date des fichiers) n'est pas utilisé. S'il l'était, sa valeur devrait être mise en forme avec
  `CultureInfo.InvariantCulture` : `/` et `:` sont remplacés par les séparateurs de la culture de l'hôte.
- La racine est toujours entre guillemets, sans `\` final.
- Les lignes de référence de toutes les combinaisons sont dans `OscdimgCommandLineTests`.
- Le script lance oscdimg sans réinterpréter la ligne. Il affiche la progression par paliers de 10 % et vérifie que
  l'ISO produit n'est pas vide.

### Remplacement d'un ISO existant

- L'ISO est écrit sous `<sortie>.partial.iso`, à côté de la sortie. Ce fichier est effacé au début de `CreateIso.ps1` et par le
  `Finally` de l'étape : le `finally` du script ne s'exécute pas quand l'annulation arrête PowerShell.
- Avant la création, l'ancien ISO perd son attribut « lecture seule » et est ouvert en écriture sans partage : s'il est monté ou
  ouvert, le script s'arrête tout de suite.
- À la fin : `File.Replace` sans tenir compte des métadonnées (partage où le compte ne peut pas modifier les droits), sinon
  suppression puis renommage. Si les deux échouent, le nouvel ISO est gardé sous `<nom> (2).iso` et le message donne son chemin.

### Repli IMAPI2 (sans ADK)

oscdimg absent à la planification produit NTL-ISO-003 (avertissement). Le même script crée alors l'ISO avec IMAPI2FS :

- **Système de fichiers** : `FileSystemsToCreate = 4` (UDF seul), `UDFRevision = 0x102`, `FreeMediaBlocks = 0`.
- **Amorçage** : images chargées par `ADODB.Stream`. `BootOptions` avec `PlatformId` 0 (BIOS) ou 0xEF (UEFI), sans
  émulation.
- **Contenu** : `Root.AddTree(<racine>, $false)`.
- **Écriture** : le flux résultat est écrit par un petit assistant C# 5 compilé par `Add-Type`
  (`SHCreateStreamOnFileEx` puis `IStream.CopyTo` par blocs), qui reçoit `[ref]$result.ImageStream` comme W10UI.
- **Contrôle** : la taille écrite doit valoir `BlockSize × TotalBlocks`.
- **Taille** : IMAPI2 ne déduplique pas les fichiers (pas d'équivalent de `-o`). L'ISO peut donc être plus gros
  qu'avec oscdimg.

### Limite FAT32 (NTL-ISO-011)

Avertissement à la planification si :
- la source est un dossier ;
- `sources\install.wim` dépasse 4 Gio − 1 octet ;
- l'image n'est pas fractionnée (`SplitImage`) ni exportée en ESD (`Compression = Recovery`).

L'ISO fonctionne, mais une clé USB FAT32 ne pourra pas contenir le fichier. Le script avertit aussi à l'exécution
pour tout fichier de plus de 4 Gio et quand l'espace libre du lecteur de destination est insuffisant.

### Plan autonome « Créer l'ISO » : `MediaPlanner.BuildIsoPlan`

```csharp
BuildPlan BuildIsoPlan(Preset preset, string mediaFolder, string? isoOutputPath = null,
    string workspaceRoot = @"C:\NTLike", IToolLocator? tools = null, IPlanInputs? inputs = null,
    IReadOnlyList<WimImageInfo>? knownImages = null)
```

Ce plan contient l'espace de travail, la vérification du dossier (modifié sur place), puis les étapes ISO selon
`preset.Output`. Il sert à la commande CLI et au bouton GUI qui recréent un ISO à partir d'un dossier déjà préparé.

### Disque virtuel : `VirtualDiskPlanner.Create`

`output.virtualDisk` crée un .vhdx (ou .vhd) démarrable en UEFI à partir de l'image produite, après l'ISO. `CreateVirtualDisk.ps1` :
diskpart crée et partitionne (GPT : EFI, MSR, Windows, récupération), `dism /Apply-Image`, fichier de réponses dans `Panther` s'il
n'est pas déjà dans l'image, `bcdboot`, `reagentc`. Le disque est écrit sous un nom provisoire et renommé une fois complet ;
`RemoveVirtualDisk.ps1` retire un disque incomplet. La capture FOG utilise le même code (`CreateDisk`).

## 3. Scripts générés

- **Assemblage** : `MediaScripts.Create` produit, dans l'ordre :
  - un en-tête `# NTLike : …` ;
  - `#requires -Version 5.1` ;
  - `$ErrorActionPreference = 'Stop'` et `$ProgressPreference = 'SilentlyContinue'` ;
  - les variables `$Ntl…`, en littéraux à apostrophes. Les guillemets typographiques simples sont doublés ;
  - `Common.ps1` ;
  - le corps du script.

  Les fins de ligne sont CRLF.
- **Exécution** : chaque `PowerShellAction` est autonome. Elle est exécutée dans un processus séparé par l'exécuteur
  et par l'export, d'où l'absence de `param()` et l'usage de `throw` (jamais `exit`).
- **Validation** : tous les scripts passent `ScriptChecks.AssertPowerShell51`.
- **Chemins** : ils sont normalisés au début de chaque script par `Get-NtlikeFullPath` (fournisseur PowerShell).
  C'est ce qui permet d'exécuter les scripts sous Linux avec `pwsh` dans les tests.
- **Processus externes** (robocopy, oscdimg) : lancés par `System.Diagnostics.Process` avec la ligne d'arguments
  exacte (`Invoke-NtlikeProcess`).

## 4. Services Windows (`Ntlike.Platform.Windows`)

### `DpapiSecretProtector` (`ISecretProtector`, identifiant `dpapi-user`)

- **Chiffrement** : le texte est encodé en UTF-8, puis chiffré par
  `ProtectedData.Protect(…, DataProtectionScope.CurrentUser)` avec une entropie propre à NTLike
  (`NTLike.SecretValue/dpapi-user/v1`). La charge utile stockée est le résultat en base64.
- **Lien avec le preset** : `CreateSecret(texte)` produit directement un `SecretValue` protégé.
- **Déchiffrement** : `Unprotect` lève `CryptographicException` pour une charge utile vide, invalide, altérée ou
  créée par un autre utilisateur ou sur un autre ordinateur. `SecretResolver` convertit cette exception en
  `SecretResolutionException`.
- **Hors Windows** : `IsAvailable` est faux, et `Protect` comme `Unprotect` lèvent `PlatformNotSupportedException`.
- **Évolution** : changer l'entropie rendrait les presets existants illisibles. Il faudrait un nouvel identifiant
  de protecteur.

### `WindowsToolLocator` (`IToolLocator`)

La résolution est paresseuse, puis mise en cache. `Refresh()` la refait. Les règles sont dans `WindowsToolSet.Resolve`
et la localisation de l'ADK dans `AdkLocator.Locate`. Toutes deux lisent l'hôte uniquement via `ToolProbe`.

**Racine des kits** (`KitsRoot10`) : la première candidate qui contient `Assessment and Deployment Kit` est retenue,
dans cet ordre :
1. `HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows Kits\Installed Roots` ;
2. `HKLM\SOFTWARE\Microsoft\Windows Kits\Installed Roots` ;
3. `%ProgramFiles(x86)%\Windows Kits\10\`.

Le Windows SDK écrit aussi `KitsRoot10`, d'où ce contrôle du dossier.

**Architecture de l'hôte** : `amd64`, `arm64` ou `x86`, d'après `RuntimeInformation.OSArchitecture`.

**dism.exe** :
- celui de l'ADK (`Deployment Tools\<arch>\DISM\dism.exe`) n'est retenu que si sa version de fichier est
  **strictement** plus récente que celle de `%SystemRoot%\System32\dism.exe` ;
- il est aussi retenu si le système n'en a pas ;
- à versions inconnues, le DISM du système l'emporte (`WindowsToolSet.PreferAdkDism`).

**oscdimg.exe** : cherché dans `Deployment Tools\<arch>\Oscdimg\oscdimg.exe`, dans cet ordre selon l'hôte :
- x64 : `amd64`, puis `x86` ;
- ARM64 : `arm64`, puis `x86`, puis `amd64`.

**reg.exe, powershell.exe, djoin.exe, expand.exe et icacls.exe** : toujours ceux du système (`System32`, ou
`WindowsPowerShell\v1.0` pour PowerShell), par leur chemin complet. Un processus 32 bits sur un Windows 64 bits passe par
`Sysnative`. Si l'un d'eux est absent du dossier système, son nom seul est retenu.

**Hors Windows**, ou quand le dossier système est inconnu : noms seuls (`dism.exe`, `reg.exe`, `powershell.exe`,
`djoin.exe`, `expand.exe`, `icacls.exe`), et ni oscdimg ni module WinPE.

**Version de DISM** (`DismVersion`) : version de fichier du dism.exe retenu. Elle permet au plan d'avertir qu'une image est
plus récente que l'outil (NTL-DISM-035, module A).

**Module WinPE** (`WinPEAddonPath`) : dossier `Windows Preinstallation Environment`, retenu seulement si au moins un
`<arch>\en-us\winpe.wim` existe.

### `AdkInfo`

`AdkInfo` est accessible par `WindowsToolLocator.Adk`. Il donne :
- les racines de l'ADK ;
- les versions de l'ADK et du module WinPE, lues dans les entrées de désinstallation dont le `DisplayName` commence
  par « Windows Assessment and Deployment Kit » ;
- la version de fichier du DISM de l'ADK ;
- les chemins des outils ;
- les architectures WinPE disponibles ;
- les composants manquants (`AdkComponents` : `Dism`, `Oscdimg`, `WinPEAddon`).

`Describe()` et `WindowsToolSet.Describe()` produisent des résumés en français pour un écran de diagnostic.

### `Elevation`

- **`IsElevated()`** : vrai si le jeton contient le groupe Administrateurs actif
  (`WindowsPrincipal.IsInRole(Administrator)`). Toujours faux hors Windows. Ne lève jamais d'exception.
- **`GetStatus()`** : renvoie un `ElevationStatus` :
  - `IsWindows` et `IsElevated` ;
  - `CanElevate` : jeton filtré par l'UAC, dans lequel le SID `S-1-5-32-544` est en « refus uniquement » ;
  - `Describe()` : message pour l'interface.
- **`CreateElevatedStartInfo(exe, args, dossier)`** : prépare une relance avec le verbe `runas`. Les arguments sont
  entre guillemets selon les règles Windows. Le processus n'est pas démarré.

## 5. API publique pour la vague CLI/GUI

| Type / membre | Usage |
|---|---|
| `MediaPlanner.PrepareSource`, `MediaPlanner.CreateIso` | Appelés par `PlanBuilder` ; ne pas les appeler directement dans un plan complet. |
| `MediaPlanner.BuildIsoPlan(...)` | Plan autonome « Créer l'ISO » à partir d'un dossier de support. |
| `MediaPlanner.Fat32MaxFileSize` | Seuil FAT32, pour l'affichage. |
| `IsoVolumeLabel.IsValid` / `Validate` / `Sanitize` / `ForImapi`, `MaxLength`, `ImapiMaxLength` | Validation en direct du champ « Étiquette ». |
| `IsoOutputPath.DefaultFileName` / `SanitizeFileName` / `Resolve` | Nom proposé et chemin effectif de l'ISO. |
| `IsoBootFiles.Candidates`, `IsoBootSettings`, `IsoBootCandidate`, `OscdimgCommandLine.Build` | Aperçu des fichiers d'amorçage et de la ligne oscdimg. |
| `MediaIssues` | Constantes NTL-MEDIA-0xx et NTL-ISO-0xx. |
| `OutputOptions.IsoBootCertificate` (`IsoBootCertificate.Auto`/`Pca2011`/`UefiCa2023`) | Nouveau réglage du preset. |
| `WindowsToolLocator` (`Tools`, `Adk`, `DismVersion`, `UsesAdkDism`, `Refresh()`) | Enregistré en singleton (`IToolLocator`). Le constructeur sans paramètre est utilisé par l'injection. |
| `WindowsToolSet` (`Resolve`, `PreferAdkDism`, `SystemToolsDirectory`, `Describe`), `DismSource` | Diagnostic des outils. |
| `ToolProbe` (`None`, `ForCurrentHost()`) | Accès à l'hôte remplaçable (tests). |
| `AdkLocator` (`Locate`, `ArchitectureFolder`, `OscdimgArchitectureFolders`, constantes), `AdkInfo`, `AdkComponents` | État de l'ADK. |
| `DpapiSecretProtector` (`UserScopeId`, `CreateSecret`) | Saisie d'un mot de passe « chiffré pour cet utilisateur ». |
| `Elevation.IsElevated()` / `GetStatus()` / `CreateElevatedStartInfo()`, `ElevationStatus` | Bandeau « droits administrateur » et bouton « Relancer en administrateur ». |

## 6. Codes de diagnostic

| Code | Gravité | Sens |
|---|---|---|
| NTL-MEDIA-001 | Erreur | ISO source introuvable. |
| NTL-MEDIA-002 | Erreur | Dossier de support introuvable. |
| NTL-MEDIA-003 | Erreur | Pas de `sources\install.wim`, `.esd` ni `.swm`. |
| NTL-MEDIA-004 | Info | Dossier de support modifié sur place (pas de copie). |
| NTL-MEDIA-005 | Erreur | La source et l'espace de travail se chevauchent. |
| NTL-MEDIA-006 | Info | La source est déjà `<espace>\Media`. |
| NTL-MEDIA-007 | Erreur | ISO source situé dans `<espace>\Media` (effacé par la copie miroir). |
| NTL-MEDIA-008 | Info | Montage existant réutilisé : pas d'extraction ni de copie. |
| NTL-MEDIA-009 | Erreur | Aucune source indiquée. |
| NTL-MEDIA-010 | Avertissement | Plusieurs images d'installation dans `sources`. |
| NTL-MEDIA-011 | Avertissement | `sources\boot.wim` absent. |
| NTL-MEDIA-012 | Erreur | Chemin de source relatif. |
| NTL-ISO-001 | Erreur ou avertissement | ISO demandé sans support (source WIM/ESD/SWM). Erreur si `IsoOutputPath` est fourni. |
| NTL-ISO-002 | Avertissement | Étiquette invalide, corrigée. |
| NTL-ISO-003 | Avertissement | oscdimg introuvable : repli IMAPI2. |
| NTL-ISO-004 | Avertissement | Étiquette raccourcie ou modifiée pour IMAPI2. |
| NTL-ISO-005 | Erreur | ISO de sortie situé dans le support. |
| NTL-ISO-006 | Erreur | ISO de sortie identique à l'ISO source. |
| NTL-ISO-007 | Erreur | Chemin de l'ISO invalide. |
| NTL-ISO-008 | Info | Image ARM64 : ISO UEFI seul. |
| NTL-ISO-009 | Info | Fichiers de démarrage 2023 utilisés s'ils sont présents dans `boot.wim`. |
| NTL-ISO-010 | Avertissement | Certificat 2023 imposé : démarrage limité aux machines à jour. |
| NTL-ISO-011 | Avertissement | `install.wim` de plus de 4 Gio : incompatible avec une clé FAT32. |
| NTL-ISO-012 | Erreur ou avertissement | ISO impossible avec une image montée réutilisée. Erreur si `IsoOutputPath` est fourni. |

Les chemins de diagnostic reprennent ceux du preset : `output.isoLabel`, `output.isoBootMode`,
`output.isoBootCertificate`, `output.splitImage`. Le module I utilise NTL-ISO-101+ et NTL-MEDIA-101+ : pas de collision.

## 7. Sécurité

- **Secrets DPAPI** :
  - ni le texte clair ni la charge utile ne sont journalisés ;
  - les messages d'erreur ne contiennent jamais le secret ;
  - les tampons d'octets sont effacés (`CryptographicOperations.ZeroMemory`) ;
  - les chaînes .NET ne peuvent pas l'être.
- **Portée** : DPAPI « utilisateur courant » lie le secret au compte et à l'ordinateur. Un administrateur du poste
  connecté sous ce compte, ou un logiciel qui s'y exécute, peut le déchiffrer. Pour un preset partagé, préférer
  `SecretStorage.Environment` ou `Prompt`.
- **Scripts** : les scripts du module ne manipulent aucun secret.
- **Copie du support** :
  - pas de copie vers la racine d'un lecteur ni entre dossiers qui se chevauchent ;
  - jonctions ignorées (`/XJ`) ;
  - refus si une image DISM est montée sous le dossier `Media`, ce qui évite qu'une copie miroir la détruise.
- **oscdimg** : seul celui de l'ADK (Microsoft, signé) est utilisé. Aucune copie téléchargée (winget, serveur de
  symboles) n'est cherchée.
- **Fichiers de démarrage 2023** : ils viennent de `boot.wim` du support lui-même, jamais d'une source externe.

## 8. Limites connues

- **Tests sans Windows** : aucun test ne s'exécute sous Windows dans cet environnement. Les chemins suivants sont
  écrits d'après la documentation et des implémentations de référence, sans exécution réelle :
  - le chemin IMAPI2, avec son assistant C# compilé par `Add-Type` ;
  - `Mount-DiskImage`, `mountvol` et `fsutil` ;
  - le vrai `robocopy`, oscdimg de l'ADK et DISM.

  Le test `ImapiIsoTests` crée un vrai ISO avec IMAPI2 sous Windows. Il ne s'exécute que si
  `NTLIKE_RUN_IMAPI_TESTS=1`. Les tests DPAPI s'exécutent sous Windows (CI Windows) ; sous Linux ils sont ignorés.
- **Étiquette oscdimg** : la limite de 32 caractères avec « - » vient d'implémentations tierces. Les étiquettes
  Microsoft (`CCCOMA_X64FRE_FR-FR_DV9`) montrent que le tiret est accepté. Aucune source Microsoft lue ne donne la
  limite exacte.
- **Version de l'ADK** : elle est lue dans les entrées de désinstallation. Le libellé « Windows Assessment and
  Deployment Kit » est une hypothèse. Si elle est fausse, la version est « inconnue » sans autre effet : le choix de
  DISM repose sur la version de fichier.
- **Choix de DISM** : il est fait une fois pour toute la construction. Un DISM de l'ADK plus récent sert donc aussi
  pour `boot.wim` et WinRE.
- **Certificat 2023 en mode `Auto`** : il dépend du contenu de `boot.wim`, qui doit être à jour (mises à jour
  2024-4B ou ultérieures, d'après le script Microsoft). Un ISO « 2023 » ne démarre en Secure Boot que sur des machines dont la base DB
  contient « Windows UEFI CA 2023 ». Choisir `Pca2011` pour un parc ancien non mis à jour.
- **Mises à jour 2023 non couvertes** : `boot.pnd.stl`, `memtest.efi` et les fichiers de l'image d'installation ne
  sont pas mis à jour.
- **Contrôle FAT32 à la planification** : il n'existe que pour une source dossier (taille connue). Pour une source
  ISO, seul le script avertit à l'exécution.
- **Dossier modifié sur place** (`CopySourceToWorkspace = false`) : les modifications (images, fichiers de
  démarrage) ne sont pas annulées en cas d'échec.
- **Dossier modifié sur place, un seul diagnostic** : NTL-MEDIA-004 couvre tout le dossier. NTL-DISM-006 (module A) ne
  concerne plus que le fichier .wim servi sur place, sans support.

## 9. Tests

- **Commande** : `dotnet test tests/Ntlike.Core.Tests --filter "FullyQualifiedName~Ntlike.Core.Tests.Media|FullyQualifiedName~Ntlike.Core.Tests.Platform"`.
- **`pwsh`** : les tests de comportement des scripts (`MediaScriptBehaviorTests`) exigent `pwsh`. Ils sont ignorés
  s'il est absent, sauf si `NTLIKE_REQUIRE_PWSH=1`. Sous Windows, ils jouent ces scripts avec Windows PowerShell 5.1.
- **Outils simulés** : sous Linux, robocopy et oscdimg sont remplacés par des scripts shell. Les tests vérifient les
  arguments reçus, la progression, les codes de retour et le nettoyage.
- **Localisation des outils** : testée avec un hôte simulé (`FakeHost` → `ToolProbe`), qui couvre le registre WOW64
  et natif, l'emplacement par défaut, le Windows SDK seul, x64, ARM64, x86, WOW64, les versions de DISM, les outils du
  système (reg, djoin, expand, icacls), le module WinPE et `Refresh()`.

## 10. Références consultées

Sources consultées comme données, sans copie de code :
- l'article Microsoft KB947024, pour la ligne oscdimg ;
- le script Microsoft `Make2023BootableMedia.ps1` (secureboot_objects), pour la procédure de mise à jour 2023 ;
- les pages IMAPI2FS du SDK Windows ;
- la routine DIR2ISO de W10UI, pour la forme d'appel IMAPI2 et le passage du flux ;
- les recherches internes `dism.md` et `dism-review.md`.

Corrections de la relecture appliquées :
- les caractères de l'étiquette IMAPI2 sont restreints, au-delà de la seule longueur ;
- le flux est passé par `[ref]` ;
- l'attribut lecture seule est retiré explicitement après la copie ;
- les codes robocopy de 8 ou plus sont des échecs.
