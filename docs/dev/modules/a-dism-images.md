# Module A — DISM et images

Ce module pilote `dism.exe` (service `DismService`), analyse ses sorties (`Dism/Parsing`), explique ses codes
d'erreur (`DismErrors`) et planifie toutes les étapes de gestion d'image du plan de construction (`ImagePlanner`) :
préparation de install.wim, montages et démontages (édition d'installation, WinRE, boot.wim), paramètres
internationaux, finalisation de install.wim (renommage, suppression d'éditions, reconstruction, compression ESD,
découpage .swm) et reconstruction de boot.wim.

| Fichier | Contenu |
|---|---|
| `src/Ntlike.Core/Dism/DismService.cs` | `DismService` (implémentation de `IDismService` au-dessus de `IProcessRunner`) et `DismServiceOptions`. |
| `src/Ntlike.Core/Dism/DismErrors.cs` | Catalogue des codes d'erreur (`DismErrorEntry`) et construction des `DismException`. |
| `src/Ntlike.Core/Dism/DismCompatibility.cs` | Compatibilité entre la version de dism.exe et la build des images (paquets d'activation compris). |
| `src/Ntlike.Core/Dism/WinREGroup.cs` (interne) | Éditions qui partagent le même Winre.wim, traité une seule fois. |
| `src/Ntlike.Core/Dism/Parsing/*.cs` | Lecture des sorties `/English` de dism.exe. |
| `src/Ntlike.Core/Dism/ImagePlanner.cs` | Planificateur pur des étapes d'image ; types `FinalInstallImage`, `FinalEdition`, `InstallImageFormat`. |
| `src/Ntlike.Core/Templates/Dism/*` | Modèles Windows PowerShell 5.1 des étapes dont le comportement dépend de l'état réel (voir plus bas). |
| `tests/Ntlike.Core.Tests/Dism/**`, `TestData/Dism/**` | Tests et sorties DISM de référence. |

## 1. Analyse des sorties DISM (`Ntlike.Core.Dism.Parsing`)

Toutes les commandes sont lancées avec `/English` : les libellés analysés sont les libellés anglais.

- **`DismOutput`** : découpage en lignes tolérant CRLF, LF et CR seul (les barres de progression sont redessinées par
  un CR sans LF dans une sortie redirigée : chaque redessin devient une ligne), détection du succès
  (`The operation completed successfully.`), version de DISM et de l'image, chemin du journal, et ligne d'erreur
  (`Error: 0x800f081f`, `Error: 87`) avec son message (lignes suivantes jusqu'à la ligne vide ou au rappel du
  journal). `Analyze` regroupe le tout (`DismOutputSummary`).
- **`DismProgress`** : `[====   45.0%   ]` → 45 (virgule décimale acceptée), texte qui suit la barre conservé.
- **`DismRecordReader`** : enregistrements `Clé : valeur` séparés par des lignes vides (valeurs sur plusieurs lignes,
  clés inconnues conservées, espaces superflus ignorés) et tableaux `Colonne | Colonne` avec ligne de tirets (DISM
  peut afficher l'un ou l'autre selon la commande et `/Format`).
- **`ImageInfoParser`** : `/Get-ImageInfo` résumé (toutes les éditions) ou détail (`/Index`) → `WimImageInfo` :
  architecture, version, build (champ `ServicePack Build`, sinon troisième composant de `Version`), `EditionId`,
  type d'installation, `ProductType`, langues (la langue marquée `(Default)` devient `DefaultLanguage`), tailles
  (séparateurs de milliers `,` `.` espace ou espace insécable), dates. Les dates sont écrites selon les paramètres
  régionaux de l'hôte même avec `/English` : elles sont interprétées avec la culture fournie (sinon culture
  invariante, mois en premier) et le texte brut est toujours conservé (`CreatedText`, `ModifiedText`) ; une date
  illisible donne `null` sans erreur. `GetFullVersion()` donne `10.0.26100.1742`.
- **Listes** : `MountedImageParser` (`/Get-MountedImageInfo`, état `Ok` / `Needs Remount` / `Invalid` →
  `MountStatus`, conseil de récupération via `GetRecoveryAdvice()`), `AppxPackageParser`, `CapabilityParser`,
  `FeatureParser`, `PackageParser`, `DriverParser` (formats liste et tableau).
- **`DismStates`** : états d'installation et de fonctionnalité (y compris les états « en attente »), oui/non,
  architectures (`x64`, `amd64`, `ARM64`, `x86`).

Les analyseurs ne lèvent jamais d'exception sur une entrée inattendue : champ manquant → valeur nulle ou par défaut,
enregistrement sans clé d'identification → ignoré.

## 2. Catalogue d'erreurs (`DismErrors`)

Environ soixante codes issus du rapport de recherche DISM : codes CBS (`0x800F081F` source introuvable,
`0x800F0922`, `0x800F0838` mise à jour « checkpoint » manquante…), PSFX, DISM API (`0xC004xxxx`), WIMGAPI et
montage (`0xC1420117` dossier encore ouvert, `0xC1510111`, `0xC1510114` remontage nécessaire…), codes Win32
courants (2, 3, 5, 87, 112, 1392, 1726…). Chaque entrée donne une explication et une solution en français.

- Recherche par HRESULT (`Find(0x800F081F)`), par code Win32 (`Find(87)` ; `0x80070057` est ramené à 87), par texte
  (`Find("0x800f081f")`, `Find("87")`) et par code de sortie du processus, y compris négatif
  (`FindByExitCode(-2146498529)`).
- `SuccessExitCodes` = 0 et 3010 (redémarrage requis) ; une commande `/Online` accepte en plus 1641 (redémarrage lancé) :
  `OnlineSuccessExitCodes`, `IsOnline(arguments)`, `IsSuccessExitCode(code, arguments)`. Les codes 42 et 127, tolérés par
  un outil tiers, ne sont pas des réussites documentées de DISM et restent des échecs.
- Une erreur est toujours reconnue par son **code**, jamais par le texte affiché (localisé ou paraphrasé) : par exemple
  740 pour l'absence d'élévation, 3017 (`0x80070BC9`) pour le redémarrage nécessaire à l'annulation. `Error: 126` et
  `Error: 0x8007007e` désignent la même entrée.
- **Prudence sur les points non confirmés** (relecture `dism-review.md`) : le nom de `0x800F0806` n'est pas donné ; les
  codes de montage `0xC1420115`, `0xC1420127`, `0xC142011C` et `0xC1510111` n'ont ni nom ni sens confirmé
  et renvoient d'abord au journal DISM ; pour la maintenance hors ligne, le journal DISM est conseillé avant `CBS.log`.
- **Erreur 5 avec `/Apply-Image`** (KB3179598) : image Windows 10 1607 capturée après l'installation du paquet Ubuntu
  (WSL) ; la seule solution documentée est d'installer ce paquet après l'application de l'image. `/EA` n'est pas un
  correctif et n'est jamais utilisé.
- **Erreur 87 avec `/Apply-Image`** (KB3082581) : un DISM de Windows 8.1 ou antérieur ne sait pas appliquer une image
  Windows 10 contenant des fichiers compressés par Compact OS, que `/Compact` soit indiqué ou non ; il faut le DISM de
  l'ADK et son pilote `Wofadk.sys`.
- `CreateException(exitCode, output, arguments, logPathHint)` construit la `DismException` : opération
  (`/Mount-Image`…), code (celui de la ligne `Error:` de la sortie, sinon le code de sortie), nom symbolique,
  message de DISM ou explication du catalogue, chemin du journal ; `Explanation` contient l'explication et la
  solution, ou l'invitation à consulter le journal pour un code inconnu.

## 3. Service DISM (`DismService`)

```csharp
var dism = new DismService(processRunner, toolLocator.DismPath, new DismServiceOptions
{
    LogPath = layout.DismLogFile,
    ScratchDirectory = layout.ScratchDirectory,
    DateCulture = CultureInfo.CurrentCulture,
});
var editions = await dism.GetImageInfoAsync(@"D:\sources\install.wim", cancellationToken);
```

- Chaque commande est construite avec `DismArgs` ; `GetEffectiveArguments` ajoute `/English` puis, s'ils sont
  configurés et absents, `/LogPath`, `/LogLevel` (borné à 1–4) et `/ScratchDir` (seulement pour les commandes
  `/Image:` ou `/Online`).
- La sortie est diffusée ligne à ligne (`IProgress<string>`, lignes vides et redessins identiques omis) et la
  progression en pourcentage (`IProgress<double>`, 0 à 100) ; les sous-lignes séparées par un CR seul sont traitées.
- Code 0 ou 3010, et 1641 pour une commande `/Online` : succès (`DismRunResult.RebootRequired` pour 3010 et 1641). Autre
  code : `DismException` enrichie par `DismErrors`. Délai dépassé : `DismException` dédiée.
- `DismArgs` n'offre volontairement pas `/Get-PackageInfo /PackagePath:` (refuse les .msu : il n'accepte qu'un .cab ou le
  dossier d'un .cab développé), ni `/Export-Image /All` (non documenté ; W10UI l'abandonne à partir de DISM 10.0.25115 :
  chaque édition est exportée séparément), ni `/EA`. `SetSysUILang` fonctionne sur une image hors ligne, pas seulement
  Windows PE, si la langue y est installée.
- **Opérations ininterruptibles** : `/Mount-Image`, `/Unmount-Image`, `/Commit-Image`, `/Remount-Image`,
  `/Cleanup-Mountpoints` (et leurs alias `*-Wim`). L'annulation n'est vérifiée qu'avant le lancement et le délai
  maximal ne s'applique pas : interrompre DISM pendant un montage laisse un point de montage invalide.
- `GetImageInfoAsync(fichier, index)` lève une `DismException` si la sortie ne contient aucune édition analysable.
- DISM écrit les noms dans la page de codes de la console (437 sur un Windows américain, 850 sur un Windows français) :
  « ’ » y devient « ' », un nom russe une suite de « ? ». `ExactNames` rend aux noms et aux descriptions les caractères
  écrits dans l'image (`WimEditions`) ; le nom choisi par DISM reste le même. Le dossier et le fichier de
  `/Get-MountedImageInfo` sont retrouvés de même sur le disque.
- **Fonctionnalités non listées** : `/Get-Features` s'arrête au paquet Foundation. Sur une image de Windows 11 25H2, `Microsoft-RemoteDesktopConnection` est
  la seule qui lui manque (133 sur 134), alors que DISM la décrit, l'active et la désactive par son nom. `GetFeaturesAsync` l'ajoute (`/Get-FeatureInfo`), et
  le script exporté aussi quand un motif la désigne (`DismArgs.UnlistedFeatures`). Jamais `/PackageName` : le vrai DISM répond alors un état faux ou
  « inconnue ».
- **Un tour par image montée** (`ImageTurn`, par dossier de montage, pour tout le processus) : DISM charge les ruches de l'image qu'il lit, et NTLike ne
  peut alors ni les ouvrir (`ImageHives`), ni démonter l'image. Deux commandes sur la même image s'attendent ; sur deux images, non.
- **Lecture annulée** : arrêté net, DISM laisse chargées les ruches de l'image (`HKLM\{guid}<fichier>`), qui ne se démonte plus. Une lecture (`/Image:` avec
  `/Get-…`) a donc `ReadingGrace` (une minute) pour finir ; l'annulation est dite ensuite. Avant un démontage ou un enregistrement, les ruches de cette image
  restées chargées, par DISM ou par NTLike, sont déchargées (`InterruptedHive`).
- **Dossier de montage occupé** (`BusyMount` : 32, `0xC0040007`, `0xC004000A`, `0xC1420116`, `0xC1420117`, seulement pour un enregistrement ou un
  démontage) : `DismService` et `PlanExecutor` ajoutent à l'erreur ce que `IMountHolders` trouve, sans rien fermer. `WindowsMountHolders` lit les ruches
  chargées, puis le programme et le dossier courant de chaque processus, puis demande les fichiers ouverts au Gestionnaire de redémarrage
  (`RmRegisterResources`, `RmGetList`), cinq cents à la fois, ruches et journaux d'abord, `WinSxS` en dernier. Cinq secondes au plus, et jamais plus que la
  pause avant la nouvelle tentative : ce qui est trouvé à temps est dit. Le Gestionnaire de redémarrage ne connaît que des fichiers : un dossier ouvert dans
  l'Explorateur n'a pas de nom, d'où le conseil quand rien n'est trouvé. `wimserv.exe`, qui sert l'image, n'est jamais nommé.

## 4. Planificateur d'images (`ImagePlanner`)

Planificateur **pur** : il ne lit ni le disque ni le système. Tout ce qui dépend de l'état réel (format de l'image
du support, dossier de montage vide et NTFS, attribut lecture seule, état d'un montage existant, liste des éditions
quand elle est inconnue) est vérifié à l'exécution par des scripts Windows PowerShell 5.1 générés à partir des
modèles `Templates/Dism`. Les commandes DISM directes passent par `DismCommand.Create` (`/English`, `/LogPath`, et
`/ScratchDir` pour la maintenance) ; les scripts appellent le même dism.exe (`$NtlDism`) avec les mêmes options.

### 4.1 Étapes produites

| Méthode (appelée par `PlanBuilder`) | Étape (`StepId`) | Phase | Particularités |
|---|---|---|---|
| `PrepareInstallImage` | `global:dism.workspace` | Prepare | Dossiers Logs, Scratch, Temp, Mount. |
| | `global:dism.cleanup` | Prepare | `/Cleanup-Mountpoints`, `OnFailure = Continue` et `AllowFailure` ; absent si l'image est déjà montée. |
| | `global:install.prepare` | Prepare | ISO ou dossier de support : script `PrepareMedia.ps1`. |
| | `global:install.convert` | Prepare | Source .esd ou .swm : conversion en `Output\<nom>.wim`, ou dans la copie de travail que la demande nomme. |
| | `global:install.copy` | Prepare | Source .wim dont la demande nomme une copie de travail (`BuildRequest.WorkingImagePath`) : copie simple, sans export. |
| `Mount` | `<portée>:mount.verify` | Mount | Vérification du fichier image et du dossier de montage, sans portée : un dossier occupé par une autre image arrête le plan sans que le retour arrière démonte cette image. Le kit réseau reprend cette étape (`ImagePlanner.VerifyMountStep`, phase `Artifacts`). |
| | `<portée>:mount` | Mount | Ouvre la portée de la cible ; retour arrière : `/Unmount-Image /Discard` (2 nouvelles tentatives en cas d'échec ; 50, réponse de DISM pour un dossier où rien n'est monté, n'en est pas un) puis `/Cleanup-Mountpoints`. |
| | `install#n:mount.check` | Mount | Image déjà montée (`Target.AlreadyMounted`) : script `CheckMounted.ps1`, aucune portée. |
| `ApplySettings` | `install#n:settings.intl` | Settings | Édition d'installation uniquement. |
| | `install#n:settings.associations` | Settings | `/Import-DefaultAppAssociations`. |
| `Unmount` | `<portée>:commit` | Unmount | `/Commit-Image` (2 nouvelles tentatives à 15 s d'intervalle). Point de reprise (`Commits`), sauf pour WinRE, dont une reprise refait la copie de travail. Image déjà montée : seule étape, l'image reste montée. |
| | `<portée>:unmount` | Unmount | `/Unmount-Image /Discard` (4 nouvelles tentatives à 15 s d'intervalle), ferme la portée. |
| `ReuseWinRE` | `install#n:winre.copy` | Unmount | Copie du Winre.wim déjà traité avec une autre édition (`WinReReuse.ps1`), à la place du montage de WinRE. |
| `FinalizeInstallImage` | `global:install.rename` | Export | Renommage wimgapi, `OnFailure = Continue`. |
| | `global:install.export` | Export | Reconstruction / suppression d'éditions / ESD. |
| | `global:install.split` | Export | `/Split-Image`. |
| `FinalizeBootImage` | `global:boot.rebuild` | BootImage | Reconstruction de boot.wim, `OnFailure = Continue`. |

**Version de DISM.** Quand la version du dism.exe retenu est connue (`IToolLocator.DismVersion`) et que l'image est plus
récente, le plan contient l'avertissement NTL-DISM-035 et le conseil d'installer un ADK plus récent. La comparaison
(`DismCompatibility`) porte sur les builds de base : une image livrée par paquet d'activation est servie par le DISM de sa
base (26200 et les canaux Insider 26xxx par 26100, 22631 par 22621, 19042 à 19045 par 19041, 18363 par 18362). Aucun
avertissement si l'une des versions est inconnue.

Les étapes longues (`IsLongRunning`) sont les conversions, montages, démontages, exports, découpages et la
reconstruction de boot.wim. Avant chaque montage, une étape à part (`mount.verify`) contrôle le fichier image (présent,
attribut lecture seule retiré : les fichiers copiés depuis un ISO sont en lecture seule) et le dossier de montage (pas un
partage réseau, créé au besoin, vide, sur un volume NTFS). Elle n'ouvre pas de portée : si une image est déjà montée dans ce
dossier (par l'utilisateur, une exécution interrompue ou une autre en cours), le plan s'arrête et cette image reste montée,
avec ses modifications. Le message d'erreur indique comment la démonter.

### 4.2 Préparation de install.wim

| Source | Image servie (`context.InstallImagePath`) | Traitement |
|---|---|---|
| ISO, dossier de support copié | `{workspace}\Media\sources\install.wim` | `PrepareMedia.ps1` : un seul fichier parmi install.wim, install.esd, install.swm (sinon erreur) ; .esd ou .swm converti en install.wim (export de chaque index dans l'ordre croissant, `/Compress:max /CheckIntegrity`, numérotation conservée), puis .esd ou `install*.swm` supprimés. |
| Dossier de support non copié | `<dossier>\sources\install.wim` | Idem, **sur place** (signalé par le module H : NTL-MEDIA-004). |
| Fichier .esd | `{workspace}\Output\<nom>.wim` | Conversion de toutes les éditions ; la source n'est pas modifiée (Info NTL-DISM-005). |
| Fichier .swm | `{workspace}\Output\<nom>.wim` | Idem avec `/SWMFile:<dossier>\<nom>*.swm` (le fichier indiqué doit être la première partie). |
| Fichier .wim | le fichier lui-même | Servi **sur place** (Info NTL-DISM-006). |
| Fichier .wim, .esd ou .swm avec `BuildRequest.WorkingImagePath` | le fichier nommé | Copie (.wim) ou conversion (.esd, .swm) ; la source n'est pas modifiée (Info NTL-DISM-005) et l'image finale, même .esd ou .swm, reste dans le dossier de cette copie. Les compositions s'en servent (`Temp\composition`) ; une construction ordinaire n'en nomme pas. |
| Image déjà montée | inchangée | Aucune préparation ni finalisation. |

La conversion passe par un fichier de travail (`Temp\global\install-convert.wim`, supprimé dans `Finally`) puis
remplace la destination ; le nombre d'éditions exportées est vérifié avant le remplacement.

### 4.3 Montages par type de cible

- **Install, BootWinPE, BootSetup** : `/Mount-Image /ImageFile /Index /MountDir` sur `Target.ImageFile`.
- **WinRE** : Winre.wim (`Windows\System32\Recovery\Winre.wim` dans l'édition montée, attributs système et caché)
  n'est pas monté dans le montage parent : `WinReCopyOut.ps1` le copie dans `Temp\winre_1\winre\winre.wim`
  (`Copy-Item -Force`, attributs normaux), la copie est montée ; au démontage, la copie est enregistrée, exportée
  (`/Compress:max /CheckIntegrity`, ce qui récupère l'espace libéré par la maintenance) vers `winre-export.wim`,
  puis `WinReCopyBack.ps1` remet le fichier dans l'édition montée en restaurant ses attributs d'origine. Le retour
  arrière de la portée WinRE supprime aussi le dossier de travail.
  Une édition sans Winre.wim (image capturée après `reagentc`, WinRE déjà retiré) saute toute la portée, avec un
  avertissement (`ScopeOpen.RequiredFile`).
- **WinRE avec plusieurs éditions** : traité une seule fois (NTL-DISM-036), avec la première édition de chaque groupe
  (`WinREGroup`), puis recopié dans les autres par `WinReReuse.ps1`, attributs conservés, comme dans l'exemple Microsoft de
  mise à jour dynamique. Un groupe réunit les éditions de mêmes architecture, build, révision (`ServicePack Build`), type
  d'installation et langues ; celles dont les informations sont inconnues forment un groupe.
  - **Décision et voie sûre** : ces informations ne prouvent pas que les fichiers sont identiques (image personnalisée).
    `WinReCopyOut.ps1` enregistre donc l'empreinte SHA-256 du Winre.wim d'origine ; une édition dont l'original est
    différent **garde le sien**, avec un avertissement dans le journal, plutôt que de recevoir l'environnement d'une autre.
    Elle n'a alors ni les pilotes ni les mises à jour demandés pour WinRE.
  - `BuildRequest.ServiceWinREPerEdition` impose un traitement séparé pour chaque édition (plus long), utile justement pour
    ces images.
  - Le fichier traité est conservé dans `Temp\global\winre-<édition>\` et supprimé par la dernière édition du groupe. Après
    un plan interrompu, `dism.workspace` le supprime et il est recréé. S'il manque (première édition sans Winre.wim), les
    autres éditions gardent le leur, avec un avertissement.
- **Image déjà montée** : `CheckMounted.ps1` lit `/Get-MountedImageInfo` ; état « Needs Remount » → `/Remount-Image` ;
  état « Invalid » ou montage en lecture seule → erreur explicite ; dossier absent de la liste → avertissement
  (l'enregistrement final échouera si l'image n'a pas été montée par DISM) ; dans tous les cas la ruche
  `Windows\System32\config\SOFTWARE` doit exister. L'enregistrement final est `/Commit-Image` (l'image reste montée).
- **Partition de récupération** : Winre.wim grossit avec ses pilotes, ses mises à jour et ses langues, et sa taille n'est connue qu'après son export.
  `RecoverySize.ps1` la lit alors, y ajoute les 250 Mo libres que Microsoft demande pour ses mises à jour, et compare avec
  `unattend.recoveryPartitionSizeMb` si le fichier de réponses ou le kit réseau crée une partition de récupération. Trop petite : un avertissement avec les
  deux nombres, au journal et dans le rapport, jamais un refus. Le plan est fait avant, et le fichier de réponses garde donc la taille demandée : c'est
  l'avertissement qui propose l'autre, pour la construction suivante. Les disques virtuels (`output.virtualDisk`, captures FOG) n'ont pas de réglage : leur
  partition de 1024 Mo prend d'elle-même la taille calculée, si elle est plus grande (`Temp\global\recovery-size.txt`, la plus grande des éditions).

### 4.4 Paramètres internationaux (`ApplySettings`)

Ordre : `/Set-AllIntl` d'abord, puis les réglages particuliers qui le précisent — `/Set-UILang`, `/Set-SysLocale`,
`/Set-UserLocale`, `/Set-InputLocale`, `/Set-TimeZone` — dans une même étape, puis `/Import-DefaultAppAssociations`
dans une étape séparée. Validation :

- noms de langue de la forme `fr-FR`, `sr-Latn-RS` ou `de-DE_phoneb` (NTL-DISM-010) ;
- méthode d'entrée : `040c:0000040c`, profil `xxxx:{GUID}{GUID}` ou nom de langue, plusieurs valeurs séparées par
  `;` (NTL-DISM-011) ;
- fuseau horaire : identifiant Windows (lettres, chiffres, espaces, `.` `(` `)` `+` `-` `_`) (NTL-DISM-012) ;
- associations : chemin développé (`{preset}`…) et relatif au dossier du preset ; si `context.Inputs` est disponible,
  fichier présent (NTL-DISM-013) et XML `<DefaultAssociations>` (NTL-DISM-014) ;
- langue d'interface absente des langues connues de l'édition (NTL-DISM-015, avertissement : un module linguistique
  peut être ajouté par les mises à jour).

### 4.4 bis Édition et clé de produit (`SetEdition`)

Juste après le montage. `Templates/Dism/SetEdition.ps1` compare à `/Get-CurrentEdition`, exige l'édition dans
`/Get-TargetEditions`, puis lance `/Set-Edition` ; `PlanContext.Target` décrit ensuite la nouvelle édition. Une clé publiée par
Microsoft passe par `/Set-ProductKey` ; une autre est écrite dans un fichier temporaire sensible lu par `Set-WindowsProductKey`.
Une évaluation de Windows Server est convertie par un extrait `Final` (`dism /online /Set-Edition … /ProductKey … /AcceptEula`),
suivi d'un redémarrage. Codes : `NTL-DISM-060` (édition invalide), `061` (clé invalide), `062` (évaluation sans clé connue).

### 4.5 Finalisation de install.wim (`FinalizeInstallImage`)

Format final : `Compression = Recovery` → **ESD** ; sinon `SplitImage` → **SWM** ; sinon **WIM**.

| Format | Fichier final | Fichier de travail supprimé |
|---|---|---|
| WIM | l'image servie | — |
| ESD (support) | `sources\install.esd` | `sources\install.wim` |
| ESD (fichier) | `{workspace}\Output\<nom>.esd` | le .wim intermédiaire si la source était .esd/.swm ; jamais un .wim fourni par l'utilisateur |
| SWM (support) | `sources\install.swm`, `install2.swm`… | `sources\install.wim` |
| SWM (fichier) | `{workspace}\Output\<nom>.swm`… | idem ESD (Info NTL-DISM-033) |

Ordre des opérations :

1. **Renommage** (`install.rename`, facultatif) : `SetImageInformation.ps1` compile par `Add-Type` l'assistant
   `WimInformation.txt` (C# 5, P/Invoke `wimgapi.dll` : `WIMCreateFile`, `WIMSetTemporaryPath`, `WIMLoadImage`,
   `WIMGetImageInformation`, `WIMSetImageInformation`) et met à jour `NAME` + `DISPLAYNAME` (nom affiché par le
   programme d'installation) et `DESCRIPTION` + `DISPLAYDESCRIPTION`. DISM seul ne sait modifier que `NAME`, lors
   d'un export (`/DestinationName`, appliqué aussi).
2. **Export** (`install.export`) si `RebuildImage`, `RemoveOtherEditions` ou ESD : export de chaque édition
   conservée, dans l'ordre croissant, vers `Temp\global\install-export.wim|.esd`, puis remplacement de la
   destination (`Move-NtlikeFile` : sauvegarde `.ntlike-old` restaurée en cas d'échec). Éditions exportées :
   éditions traitées si `RemoveOtherEditions` ; sinon toutes les éditions connues (`BuildRequest.KnownImages`),
   vérifiées à l'exécution avant l'export (`Assert-NtlikeImageIndexes`) ; sinon (éditions inconnues) toutes les
   éditions trouvées à l'exécution. Compression : `Output.Compression` (ESD : `recovery`).
3. **Découpage** (`install.split`) : parties d'un découpage précédent supprimées (`<nom>.swm`, `<nom>2.swm`… seulement :
   un autre fichier désigné par `<nom>*.swm`, par exemple une autre image du dossier Output, est conservé avec un
   avertissement), `/Split-Image /FileSize:<SplitSizeMb>`, puis suppression du .wim de travail lorsqu'il appartient à NTLike. DISM refuse
   (code 87) de découper une image qui tient dans un seul fichier : elle devient `<nom>.swm` telle quelle.

Après la finalisation, `context.InstallImagePath` désigne le fichier final (install.esd ou première partie .swm le
cas échéant).

**Renumérotation** : un export vers un nouveau fichier numérote les éditions à partir de 1. Avec
`RemoveOtherEditions`, les éditions 4 et 6 deviennent 1 et 2 (Info NTL-DISM-029 : « 4 → 1, 6 → 2 »). Les modules qui
désignent l'image finale (fichier de réponses `/IMAGE/INDEX`, ISO, WDS, FOG) appellent
`ImagePlanner.DescribeFinalInstallImage(context)`, calcul pur qui donne le chemin final, le format, le fichier de
travail et, pour chaque édition conservée, son index d'origine, son index final et son nom final (renommage compris).
La réponse est **la même avant et après** `FinalizeInstallImage`, qui la mémorise (`PlanContext.FinalInstallImage`) avant
de remplacer `InstallImagePath` ; les modules ne doivent donc pas recalculer le fichier final à partir de
`InstallImagePath`, dont le sens change en cours de plan.

Combinaisons refusées ou signalées : découpage + ESD (erreur NTL-DISM-020), taille de découpage ≤ 0 (erreur 021)
ou > 4095 Mo (avertissement 022, FAT32), fichier final qui écraserait la source (erreur 031), compression
`none`/`fast` sans reconstruction (avertissement 032, la compression n'est appliquée que par un export).

### 4.6 Reconstruction de boot.wim (`FinalizeBootImage`)

Si boot.wim a été traité (`BootImage.Enabled`, au moins une édition, support présent) et que `RebuildImage` est
actif : `RebuildBootImage.ps1` exporte chaque édition dans l'ordre (`/Compress:max /CheckIntegrity`), puis remplace
boot.wim. `/Bootable` n'est ajouté que pour l'édition amorçable de l'**original** : l'index inscrit dans l'en-tête du
fichier WIM (entier de 32 bits au décalage 120), ou à défaut l'édition marquée « WIM Bootable : Yes ». Un boot.wim sans
édition amorçable est reconstruit sans `/Bootable`. Le script vérifie ensuite le nombre d'éditions et l'index amorçable du
fichier reconstruit. Étape facultative : un échec ou un index amorçable perdu laisse boot.wim tel quel.

### 4.7 Scripts PowerShell générés

Chaque `PowerShellAction` du module contient : un en-tête `# NTLike : <objet>`, les variables `$NtlDism` et
`$NtlDismLog`, les variables propres à l'étape (`$Ntl*`, littéraux entre apostrophes), les fonctions de
`Common.ps1` (`$ErrorActionPreference = 'Stop'`, `Invoke-NtlikeDism` qui lève une erreur pour tout code autre que
0 ou 3010, `Get-NtlikeImageIndexes`, `Get-NtlikeBootIndex`, `Get-NtlikeFileHash`, `Export-NtlikeImages`,
`Move-NtlikeFile`, `Assert-NtlikeMountDirectory`…), puis le corps. Fins de ligne CRLF ; l'exécuteur écrit le fichier en
UTF-8 avec BOM (caractères accentués). Modèles : `Common.ps1`, `PrepareMedia.ps1`, `CheckMounted.ps1`,
`WinReCopyOut.ps1`, `WinReCopyBack.ps1`, `WinReReuse.ps1`, `RebuildBootImage.ps1`, `SetImageInformation.ps1`,
`WimInformation.txt` (le suffixe `.cs.txt` est évité : MSBuild le prendrait pour une ressource satellite tchèque).

Les scripts qui lancent dism.exe pour une opération longue (préparation du support, conversion, exports, reconstruction de
boot.wim) portent `PowerShellAction.OutputKind = Dism` : dism.exe hérite de la sortie du script, et l'exécuteur peut donc
en lire la progression comme pour une commande DISM directe.

## 5. Codes de problème

| Code | Gravité | Signification |
|---|---|---|
| NTL-DISM-001 | Erreur | Édition demandée absente de l'image (éditions connues). |
| NTL-DISM-002 | Info | Éditions inconnues et aucune demandée : seule l'édition 1 est traitée. |
| NTL-DISM-003 | Erreur | Index d'édition < 1. |
| NTL-DISM-004 | Avertissement | Image déjà montée et plusieurs éditions demandées : seule la première est traitée. |
| NTL-DISM-005 | Info | Source .esd/.swm convertie en WIM dans l'espace de travail, ou .wim copié dans la copie de travail nommée. |
| NTL-DISM-006 | Info | Fichier .wim modifié sur place (un dossier de support l'est par NTL-MEDIA-004, module H). |
| NTL-DISM-007 | Avertissement / Info | Image déjà montée : finalisation ignorée (avertissement si des options de finalisation sont demandées). |
| NTL-DISM-010 | Erreur | Nom de langue invalide (`settings.allIntl`, `uiLanguage`, `systemLocale`, `userLocale`). |
| NTL-DISM-011 | Erreur | Méthode d'entrée invalide (`settings.inputLocale`). |
| NTL-DISM-012 | Erreur | Fuseau horaire invalide (`settings.timeZone`). |
| NTL-DISM-013 | Erreur | Fichier d'associations introuvable. |
| NTL-DISM-014 | Avertissement | Fichier d'associations qui n'est pas un export `<DefaultAssociations>`. |
| NTL-DISM-015 | Avertissement | Langue d'interface absente de l'édition. |
| NTL-DISM-020 | Erreur | Découpage .swm demandé avec la compression `recovery`. |
| NTL-DISM-021 | Erreur | Taille de découpage ≤ 0. |
| NTL-DISM-022 | Avertissement | Taille de découpage > 4095 Mo (FAT32). |
| NTL-DISM-023 | Avertissement | Renommage d'une édition inexistante (ignoré). |
| NTL-DISM-024 | Avertissement | Renommage d'une édition supprimée par `RemoveOtherEditions` (ignoré). |
| NTL-DISM-025 | Avertissement | Plusieurs renommages pour une même édition (le dernier s'applique). |
| NTL-DISM-026 | Erreur | Nom ou description contenant des guillemets doubles ou des caractères de contrôle. |
| NTL-DISM-027 | Avertissement | Plusieurs éditions finales portent le même nom. |
| NTL-DISM-028 | Avertissement | Renommage sans nom ni description (ignoré). |
| NTL-DISM-029 | Info | Renumérotation des éditions conservées. |
| NTL-DISM-030 | Info | Image finale en ESD (non montable, compression longue). |
| NTL-DISM-031 | Erreur | L'image finale écraserait la source. |
| NTL-DISM-032 | Avertissement | Compression `none`/`fast` sans reconstruction : sans effet. |
| NTL-DISM-033 | Info | Fichiers .swm écrits hors du support (dossier Output). |
| NTL-DISM-034 | Info | Renommage par wimgapi.dll : étape facultative, conséquence d'un échec. |
| NTL-DISM-035 | Avertissement | Image plus récente que le DISM retenu (builds de base comparées) : installer un ADK plus récent. |
| NTL-DISM-036 | Info | WinRE traité une seule fois puis recopié dans les autres éditions (`bootImage.serviceWinRE`). |

Les problèmes sont dédoublonnés (même code, message et chemin) : les méthodes appelées pour chaque édition ne les
répètent pas.

## 6. API publique pour la CLI et l'interface

| Membre | Usage |
|---|---|
| `new DismService(IProcessRunner, string dismPath, DismServiceOptions)` | Service DISM de l'application (journal, dossier scratch, culture des dates, délai). |
| `IDismService.GetImageInfoAsync(fichier)` / `(fichier, index)` | Éditions d'un WIM/ESD/SWM (choix des éditions, remplissage de `BuildRequest.KnownImages`). |
| `IDismService.GetMountedImagesAsync()` + `MountedImageInfo.GetStatus()` / `GetRecoveryAdvice()` | État des montages et conseil (« remonter », « démonter /Discard puis nettoyer »). |
| `IDismService.MountAsync` / `UnmountAsync` / `CommitAsync` / `RemountAsync` / `CleanupMountpointsAsync` | Gestion manuelle des montages (progression 0–100). |
| `IDismService.Get{ProvisionedAppx,Capabilities,Features,Packages,Drivers}Async(DismImageRef)` | Inventaire d'une image montée ou du système (`DismImageRef.Online`). |
| `IDismService.RunAsync(arguments, progress, output, token)` | Commande arbitraire (arguments construits avec `DismArgs`). |
| `DismService.GetEffectiveArguments(arguments)` | Ligne réellement exécutée (aperçu, journal). |
| `DismService.IsUninterruptible(arguments)` | Désactiver le bouton « Annuler » pendant un montage ou un démontage. |
| `DismErrors.FindByExitCode(code)` / `Find(texte)` / `All` | Explication et solution d'un code (affichage d'erreur, aide). |
| `DismErrors.CreateException(...)` | Même message que le service, pour l'exécuteur du plan. |
| `DismOutput.Analyze(texte)` / `FindError(texte)` | Analyse d'une sortie DISM capturée par l'exécuteur. |
| `DismProgress.TryParse(ligne, out pourcentage, out reste)` | Progression d'une `RunProcessAction` de type `ProcessOutputKind.Dism`. |
| `ImageInfoParser.Parse(texte, culture)` et analyseurs de listes | Relecture de sorties enregistrées. |
| `ImagePlanner.DescribeFinalInstallImage(context)` → `FinalInstallImage` | Chemin, format et correspondance des index de l'image finale (`FinalIndexOf(source)`, `IsRenumbered`, `EditionsComplete`, `Skipped`), identiques avant et après la finalisation. |
| `DismCompatibility.Supports(version, build)`, `ServicingBaseBuild(build)`, `BuildOf(info)` | Avertir dès le choix de l'image que le DISM installé est trop ancien. |
| `DismErrors.IsSuccessExitCode(code, arguments)` | Réussite d'une commande, `/Online` compris (1641). |
| `BuildRequest.ServiceWinREPerEdition` | Case « Traiter WinRE dans chaque édition » de la page « Appliquer » (images personnalisées). |
| `PlanContext.EditionOrdinal`, `EditionCount`, `IsFirstEdition`, `IsLastEdition` | Pour les planificateurs : ce qui ne doit être fait qu'une fois pour toutes les éditions. |
| `ImagePlanner.PrepareInstallImage` / `Mount` / `ApplySettings` / `Unmount` / `FinalizeInstallImage` / `FinalizeBootImage` | Appelées par `PlanBuilder` ; les autres modules n'ont pas à les appeler. |

## 7. Limites et points non vérifiés

- **Essai réel** : une construction complète a été exécutée sur Windows 11 Entreprise 25H2 avec DISM 10.0.26100 : 65 étapes,
  aucune erreur, aucun avertissement. Les options qu'elle n'utilisait pas ne sont vérifiées que par les tests : lignes de
  commande de référence, scripts exécutés sous `pwsh` (Linux) avec un faux dism.exe, syntaxe Windows PowerShell 5.1
  contrôlée par l'analyseur. Le code de sortie 3010 n'est pas simulable sous Linux (codes sur 8 bits).
- **Renommage par wimgapi** non testé sur une vraie image : la mise à jour du XML est testée, pas les appels
  `WIMSetImageInformation`. L'étape est facultative et `/DestinationName` renomme `NAME` lors de l'export.
  Sous PowerShell 7, `Add-Type` compile l'assistant avec le C# courant (la contrainte C# 5 de Windows PowerShell 5.1
  est respectée par relecture, pas par un compilateur C# 5).
- **Formats de sortie reconstitués** : `/Get-MountedImageInfo` et certaines listes sont reconstitués par le rapport de
  recherche (confiance moyenne). Les analyseurs et `CheckMounted.ps1` sont tolérants (dossier non trouvé →
  avertissement, pas d'échec).
- **Éditions connues supposées complètes** : sans `RemoveOtherEditions`, l'export de toutes les éditions s'appuie sur
  `KnownImages` (vérifiées à l'exécution : un écart arrête l'étape et demande une nouvelle planification).
- **Conversion ESD/SWM** : toutes les éditions sont converties (numérotation conservée), même si une seule est
  traitée ; plus long mais sans renumérotation avant la finalisation.
- **Source .swm** : le fichier indiqué doit être la première partie (`install.swm`) ; les fichiers `.swm` sont
  recherchés par `<nom>*.swm` dans son dossier. La liste des éditions est lue par `/Get-ImageInfo` sur cette première
  partie (comportement attendu de DISM, non vérifié ici).
- **WinRE traité une seule fois** : l'identité des Winre.wim entre éditions d'un support Microsoft est attendue (l'exemple
  Microsoft réutilise celui de l'index 1) mais n'a pas été vérifiée ici sur un vrai support ; l'empreinte SHA-256 protège du
  cas contraire. Une édition dont l'original diffère n'est pas traitée : seul le journal d'exécution le signale, puisque la
  planification ne lit pas le contenu des images.
- **Index amorçable de boot.wim** : lecture de l'en-tête et `/Bootable` testés avec des fichiers fictifs ; le comportement
  de `/Export-Image` sur l'index amorçable n'est pas documenté, d'où le contrôle du fichier reconstruit.
- **Compatibilité de DISM** : les familles de builds de `DismCompatibility` sont fixées dans le code ; une future version
  livrée par paquet d'activation devra y être ajoutée (sinon : avertissement superflu, sans blocage).
- **boot.wim** : reconstruit avec `RebuildImage` et toujours en compression maximale (`Output.Compression` concerne
  install.wim).
- **Fichier .wim de l'utilisateur** : jamais supprimé ; avec ESD ou découpage, le résultat est écrit dans `Output`.
- **Progression des scripts** : elle repose sur la prise en charge de `PowerShellAction.OutputKind` par l'exécuteur
  (module E). Un script qui exporte plusieurs éditions affiche une progression par édition, pas une progression globale.

## 8. Sécurité

- Aucun secret n'est manipulé par ce module ; rien n'est écrit en `Sensitive`.
- Toutes les valeurs injectées dans les scripts sont des littéraux PowerShell entre apostrophes
  (`PowerShellLiteral` double `'` et les apostrophes typographiques `‘ ’ ‚ ‛`, que PowerShell traite comme des
  apostrophes) : aucun développement de variable ni de sous-expression. Les commentaires générés ne contiennent
  jamais de valeur fournie par l'utilisateur.
- Les noms et descriptions d'éditions avec guillemets doubles ou caractères de contrôle sont refusés
  (NTL-DISM-026) ; les arguments DISM sont toujours quotés selon les règles MSVCRT (`CommandLine.Option`).
- L'assistant wimgapi charge le XML de l'image avec `XmlResolver = null` (pas d'entité externe) et n'écrit que le
  nœud `IMAGE` concerné.
- Les montages refusent les partages réseau, les dossiers non vides et les volumes non NTFS ; les opérations de
  montage ne sont jamais interrompues par une annulation ; chaque portée de montage a un retour arrière
  (`/Discard` puis `/Cleanup-Mountpoints`).
- Les remplacements de fichiers (`Move-NtlikeFile`) gardent une sauvegarde restaurée en cas d'échec.

## 9. Tests

`tests/Ntlike.Core.Tests/Dism` : analyseurs (échantillons de `TestData/Dism`, CRLF/LF/CR, entrées vides ou
malformées), catalogue d'erreurs, service (faux `IProcessRunner`), assistant wimgapi (code identique au modèle),
planificateur (`Planning/` : lignes de commande de référence par scénario, `PlanAssert.WellFormed`, retours arrière,
combinaisons de finalisation, `DescribeFinalInstallImage` avant et après la finalisation, groupes d'éditions pour WinRE),
compatibilité des builds (`DismCompatibilityTests`), scripts (syntaxe 5.1, CRLF, échappement) et exécution
des modèles sous `pwsh` avec un faux dism.exe (`PowerShellHarness`, ignoré sous Windows ou sans `pwsh` ; obligatoire
avec `NTLIKE_REQUIRE_PWSH=1`).

`ScriptChecks.AssertPowerShell51` (`TestSupport`) analyse les scripts avec `pwsh` partout et, quand les tests tournent sous
Windows (CI), aussi avec Windows PowerShell 5.1, dont l'analyseur fait autorité ; chaque problème nomme le moteur qui l'a
signalé (`[Windows PowerShell 5.1…]`). `TestTools.System32(version)` fournit un `IToolLocator` simulé (chemins System32,
version de DISM) utilisable par tous les modules.
