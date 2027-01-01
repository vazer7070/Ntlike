# Architecture de NTLike (guide développeur)

NTLike personnalise des images Windows (WIM/ESD/ISO) : retrait de composants, intégration de mises à jour,
pilotes, fonctionnalités et logiciels, registre, services, fichier de réponses (unattend), jonction au domaine,
et intégration au déploiement (FOG, WDS, kit réseau WinPE). Interface en français, code en anglais.

## Projets

| Projet | Cible | Rôle |
|---|---|---|
| `Ntlike.Core` | `net10.0` | Modèles, preset, **planification**, commandes DISM/reg, parseurs, catalogues JSON, unattend, FOG/WDS, post-installation, exécution et export PowerShell. Multiplateforme et testé sous Linux. |
| `Ntlike.Platform.Windows` | `net10.0` | API Windows protégées par `OperatingSystem.IsWindows()` : DPAPI, localisation de l'ADK, élévation. |
| `Ntlike.Cli` | `net10.0` (exe `ntlike`) | Ligne de commande Spectre.Console.Cli. |
| `Ntlike.App` | `net10.0` | ViewModels (CommunityToolkit.Mvvm) et services d'interface abstraits ; testé sous Linux. |
| `Ntlike.Gui` | `net10.0-windows` (exe `NTLikeGui`) | Vues WPF, thème, implémentations WPF des services. Compile sous Linux (`EnableWindowsTargeting`), s'exécute sous Windows. |
| `tests/Ntlike.{Core,App,Cli}.Tests` | `net10.0` | xUnit, exécutés sous Linux et sous Windows. Un test qui exige Windows, PowerShell ou un serveur FOG s'ignore de lui-même là où ils manquent ; aucun n'exige DISM ni les droits d'administrateur. |
| `tests/Ntlike.Gui.Tests` | `net10.0-windows` | Tests des vues WPF : compilés sous Linux, exécutés sous Windows. |
| `tests/EndToEnd` | — | Essai manuel sur une vraie machine Windows (image construite, vérifiée hors ligne puis installée) et serveur FOG jetable : voir son `README.md`. |

Dépendances : `Gui → App → Core`, `Gui → Platform.Windows → Core`, `Cli → Core + Platform.Windows`.
`Core` ne référence que la BCL et SSH.NET (dépôt de fichiers sur le serveur FOG).

## Principe : preset → plan → exécution

1. **Preset** (`Ntlike.Core.Presets.Preset`) : description déclarative et sérialisable (JSON, `*.ntlike.json`) de tout
   ce qu'on veut faire. Chaque section appartient à un module (voir la propriété correspondante).
2. **Plan** (`BuildPlan`) : liste ordonnée de `PlanStep`, chacune composée de `PlanAction`. Les types
   d'actions sont fixés par le moteur, sauf un : un module réalise ce que ces types ne couvrent pas (API de FOG, SSH…)
   avec sa propre `HostedAction`. Le plan est produit par `PlanBuilder.Build(preset, request)`, qui appelle les
   *planners* des modules dans un ordre fixe (« Ordre du plan »). Un plan est **pur** : le construire ne touche ni au disque ni au système.
3. **Exécution** : `PlanExecutor` exécute le plan (simulation possible, `WhatIf`), ou `PowerShellScriptExporter` le
   traduit en script **Windows PowerShell 5.1** autonome, ou `PlanTextRenderer` l'affiche.

### Actions disponibles (`Planning/PlanActions.cs`, `Planning/HostedAction.cs`)

| Action | Usage |
|---|---|
| `RunProcessAction(FileName, Arguments)` | Processus externe (dism.exe, reg.exe, oscdimg.exe…). `SuccessExitCodes`, `OutputKind=Dism` (progression, lignes `Error: 0x…`), `Retries`, `TimeoutSeconds`, `AllowFailure`. |
| `PowerShellAction(Script)` | Script Windows PowerShell 5.1 exécuté sur l'hôte (le moteur l'écrit dans un .ps1 UTF‑8 BOM et lance `powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File` : aucune question possible). `OutputKind=Dism` **si le script lance dism.exe** : même analyse que pour `RunProcessAction`. `TimeoutSeconds`, `AllowFailure`. |
| `WriteTextFileAction(Path, Content)` | Écrit un fichier. `Encoding` : `Utf8`, `Utf8Bom`, `Utf16LeBom`, `Ascii`. `Sensitive=true` masque le contenu dans les journaux, le rendu texte et l'export (sauf option explicite). |
| `CopyAction`, `CreateDirectoryAction`, `DeletePathAction` | Fichiers et dossiers (chemins absolus de l'hôte au moment de l'exécution). `CopyAction` : fichier vers un chemin complet, ou **contenu** d'un dossier vers `Destination` (sous-dossiers si `Recurse`) ; dossiers parents créés. `CopyAction.Sensitive=true` si la source contient un secret : la copie est inchangée, l'aperçu, le journal et l'aide du script exporté la signalent. |
| `MessageAction` | Information ou avertissement affiché pendant l'exécution. |
| `ApplyRegistryAction(Operations)` | Écriture **native** dans des ruches hors ligne déjà chargées (clés traduites `HKLM\NTLIKE_*\…`), depuis le processus NTLike avec SeBackup/SeRestore : clés TrustedInstaller modifiables. Jeton `{ControlSet}` résolu à l'exécution. Exécuteur : `IRegistryEditor` ; export PowerShell : fichier .reg + `reg import`. **Moyen préféré** pour modifier une image hors ligne. UCPD (Windows 11 récents) refuse certaines valeurs à une liste de programmes, dont reg.exe et powershell.exe ; qu'il laisse écrire un programme absent de cette liste n'est **pas vérifié** : préférer une variante par stratégie, et se fier à la relecture (`Verify`). |
| `UnhidePackagesAction(SoftwareMountKey)` | Rend supprimables les paquets CBS masqués (`Visibility = 1`, sous-clés `Owners` supprimées) dans la ruche SOFTWARE montée. Les paquets ne sont connus qu'à l'exécution : exécuteur par `IRegistryEditor.UnhidePackages`, export par un script autonome. |
| `RemoveProvisionedAppxAction`, `RemoveCapabilitiesAction`, `DisableFeaturesAction`, `RemovePackagesAction`, `RemoveDriversAction` | **Actions dynamiques** : motifs à jokers (`*`, `?`, insensibles à la casse) résolus à l'exécution contre l'image montée (liste DISM), puis une commande DISM par élément trouvé. Les presets ne dépendent donc pas des numéros de version. |
| `HostedAction` (abstraite) | Opération réalisée par NTLike lui-même : `FogPublishAction`, `PublishFogDriversAction`, `FogCaptureAction`. L'action porte son résumé, ses détails, son exécution (`RunAsync`), le contrôle fait avant la première étape (`CheckAsync` : serveur, compte, droits, place ; un problème arrête tout avant le début, `NTL-EXEC-008`) et la commande `ntlike.exe` de même effet, que le script exporté appelle. |

Un nouveau besoin d'un module passe par une `HostedAction` : rien d'autre n'est à modifier. Tout autre type d'action est à traiter dans l'exécuteur, la simulation, l'aperçu,
l'export et `PlanAssert` : `PlanActionCoverageTests` parcourt les types par réflexion et échoue sinon.

### Étapes, portées et nettoyage (`Planning/PlanModel.cs`)

- `PlanStep.Id` : **unique**, obtenu par `context.StepId("nom-court")` → `install#1:mount:004`.
- `OpensScope` / `ClosesScope` : une étape de montage ouvre une portée (`ScopeId` de la cible, ex. `install#1`) avec ses
  actions de **retour arrière** (ex. démontage `/Discard`), exécutées une seule fois si le plan est interrompu avant l'étape
  qui la ferme, **y compris au milieu de l'étape d'ouverture** : elles doivent supporter un état partiel (`AllowFailure`).
  Si le plan continue malgré une ouverture manquée (`ContinueOnError`), les étapes de la portée ne sont pas exécutées ; de
  même, avec un avertissement, si le fichier `ScopeOpen.RequiredFile` est absent (Winre.wim).
  L'exécuteur enregistre la portée avant d'exécuter les actions de l'étape : une vérification qui peut échouer (dossier
  de montage occupé, par exemple) forme donc une étape séparée, placée avant et sans portée, sinon son échec
  annulerait le montage de quelqu'un d'autre.
- `Finally` : actions toujours exécutées à la fin de l'étape, même en cas d'échec (ex. déchargement des ruches).
- `OnFailure` : `Abort` (défaut) ou `Continue` pour les étapes facultatives.
- `IsLongRunning` : indication pour l'interface (progression).

### Contexte de planification (`Planning/PlanContext.cs`)

- `Preset`, `Request` (`BuildRequest`), `Layout` (`WorkspaceLayout`), `Tools` (`IToolLocator`), `Secrets`.
- `Tools` : chemins des programmes de l'ordinateur de construction, à utiliser à la place d'un nom écrit en dur : `DismPath`,
  `RegPath`, `PowerShellPath`, `OscdimgPath` et `WinPEAddonPath` (ADK, null s'il est absent), et, avec une implémentation par
  défaut qui s'en remet au PATH, `DjoinPath`, `ExpandPath`, `IcaclsPath`, `TakeownPath`, `CommandProcessorPath` (cmd.exe). `DismVersion` (null si inconnue) permet d'avertir
  qu'une image est plus récente que l'outil. Tout nouveau membre reçoit une implémentation par défaut.
- `Target` : image en cours (`ImageTarget` : `Kind` Install/WinRE/BootWinPE/BootSetup/Kit, `ImageFile`, `Index`,
  `MountDirectory`, `Architecture`, `Build`, `ScopeId`, `AsTargetFlag`, `SharedImageFile` pour Winre.wim).
  `RequireTarget()` si l'étape en exige une.
- `EditionOrdinal`, `EditionCount`, `IsFirstEdition`, `IsLastEdition` : pour un travail à faire une seule fois pour toutes les
  éditions traitées.
- `InImage(@"Windows\Panther")` : chemin dans l'image montée. `TempPath("x")` : dossier temporaire propre à la cible.
- `ExpandTokens(value)` : `{media}`, `{workspace}`, `{mount}`, `{temp}`, `{output}`, `{preset}` (dossier du fichier preset,
  `BuildRequest.PresetDirectory`).
- `Inputs` (`IPlanInputs`) : lecture **seule** des fichiers d'entrée fournis par l'utilisateur (fichiers .reg, blob djoin,
  unattend personnalisé, contenu des dossiers de pilotes et de mises à jour). C'est la seule façon pour un planner de lire le
  disque. `Inputs.IsAvailable == false` (`NoPlanInputs`, valeur par défaut) : se rabattre sur un traitement à l'exécution ou
  signaler un problème. Tests : `InMemoryPlanInputs`.
- `Contributions` (par édition) : un module peut ajouter des **crochets de post-installation** (`SetupCompleteHooks`,
  script PowerShell exécuté par SetupComplete en tant que SYSTEM) et des commandes unattend (`WinPECommands`,
  `SpecializeCommands`, `FirstLogonCommands`) et des scripts par utilisateur (`UserFirstLogonHooks`, première
  ouverture de session de chaque utilisateur, sans élévation). L'ordre du `PlanBuilder` garantit que Domain et Deployment contribuent
  **avant** PostSetup et Unattend. `LastEditionContributions` sert au fichier de réponses du support. `RunsFirstLogonCommands`, posé par
  PostSetup, dit que FirstLogon.ps1 lance les commandes de première session du preset : les fichiers de réponses de la construction ne les
  contiennent alors pas.
- **Charge utile et extraits** (`Planning/PayloadConventions.cs`) : tout fichier copié dans l'image pour la
  post-installation va sous `Windows\Setup\NTLike\<Scripts|Software|Deploy|Domain>` ; les extraits PowerShell disposent
  de `$NtlikeRoot`, `$NtlikeLogDir`, `Write-NtlikeLog`, `Wait-NtlikeNetwork`, `Invoke-NtlikeProcess`, `Request-NtlikeReboot`
  (définis par le module Post-installation). Un extrait contenant un secret porte `ContainsSecret = true`.
- `AddIssue` / `Warn` : problèmes de planification (codes `NTL-<DOMAINE>-NNN`, voir plus bas).
- `ResolveSecret(secret, "objet")` : obtient la valeur d'un `SecretValue` (erreur de plan `NTL-SECRET-001` si elle est
  indisponible, signalée une fois par propriété du preset).
- **Image finale** : après `ImagePlanner.FinalizeInstallImage`, l'image d'installation peut avoir changé de nom, de format
  (`install.wim`, `.esd`, `.swm`) et d'index (éditions supprimées). Les planners suivants (support, ISO, fichier de réponses,
  FOG, WDS, kit réseau) lisent le chemin, le format, les index et les noms dans
  `ImagePlanner.DescribeFinalInstallImage(context)` (`FinalIndexOf(indexSource)`), sans effet de bord et de même réponse avant
  et après la finalisation ; ils ne les déduisent jamais des options `Output`, de `Request.Indexes` ni d'`InstallImagePath`.

## Règles impératives

### Chemins
- Les chemins **de l'image cible et de l'hôte Windows** passent par `Ntlike.Core.Utilities.WinPath` (antislash, insensible
  à la casse). **Jamais** `System.IO.Path` pour ces chemins dans Core (les tests tournent sous Linux).
- `System.IO` n'est utilisé que pour lire/écrire réellement des fichiers (exécuteur, sérialisation, catalogues).

### Lignes de commande
- Arguments : `CommandLine.Quote` / `QuoteAlways` / `Option("Name", value)` → `/Name:"value"` (règles MSVCRT).
- DISM : **toujours** via `DismArgs.*` puis `DismCommand.Create(ctx, args, description, servicing)` qui ajoute
  `/English /LogPath:"…"` et `/ScratchDir:"…"` (commandes de maintenance). Codes de succès 0 et 3010.
- reg.exe : `RegCommands.Load/Unload/Import`. Les ruches hors ligne sont montées sous `HKLM\NTLIKE_*`
  (`OfflineHives`) : `SOFTWARE`, `SYSTEM`, `DEFAULT`, `NTUSER.DAT` du profil par défaut.
  Tout chargement de ruche est suivi d'un déchargement dans `Finally` (avec tentatives). L'exécuteur et le script exporté
  déchargent d'abord les ruches qu'une exécution interrompue a laissées sous ces noms. Ceux-ci sont communs à tout
  l'ordinateur : une seule construction à la fois.
- Hors ligne, `CurrentControlSet` n'existe pas : écrire `HKLM\NTLIKE_SYSTEM\{ControlSet}\…`
  (`OfflineHives.ControlSetToken`), résolu à l'exécution en `ControlSet00N` d'après `Select\Current`
  (`ControlSetResolver`). Ne jamais coder `ControlSet001` en dur.
- `RegistryOperation.OnlyIfKeyExists` : n'écrit que si la clé existe (ex. service absent de l'édition). Respecté par
  `IRegistryEditor` ; un .reg ne sait pas l'exprimer (le script exporté teste la clé avant l'import).
- `/` est un caractère ordinaire d'un nom de clé (`…\Content Type\text/xml`) : le traducteur ne l'accepte comme
  séparateur que dans une clé saisie sans aucun `\` (`HKLM/SOFTWARE/…`).
- Écritures : `ApplyRegistryAction` (natif). `RegFileWriter.Write(operations)` produit un .reg (UTF‑16 LE BOM) pour
  l'export PowerShell, les fichiers de la charge utile et `reg import` lorsque c'est indispensable.
- `HKCU\Software\Classes` n'est pas dans NTUSER.DAT (UsrClass.dat, créé à la première connexion) : passer par
  `Contributions.UserFirstLogonHooks`. Les clés `HKCR` machine correspondent à `SOFTWARE\Classes`.

### Scripts générés
- **Windows PowerShell 5.1** uniquement (pas de `??`, `?.`, opérateur ternaire, `&&`/`||` de pipeline, `-Parallel`,
  `ForEach-Object -Parallel`, `Clean`, classes PS 7…). Les tests en valident la syntaxe, et les jouent avec Windows PowerShell 5.1
  sous Windows, avec `pwsh` ailleurs (`tests/Shared/PowerShellEngine.cs`).
- Essai avec un faux `%SystemRoot%` : le lanceur y prépare Windows PowerShell 5.1 (`PowerShellEngine.Prepare`), mais CIM, tâches planifiées, réseau et
  `Start-Job` demandent des doublures. Tout programme lancé par un essai a une limite de temps (`tests/Shared/TestProgram.cs`).
- `.ps1` avec caractères non ASCII : **UTF‑8 avec BOM** (sinon PS 5.1 lit en ANSI).
- Avertissement d'un script : `Write-Warning`. Les scripts lancés par la construction sont enveloppés par `ScriptWarnings`
  (exécuteur, script exporté, machine de capture) : une ligne `AVERTISSEMENT : …` par avertissement, reprise par l'étape.
- `.cmd`/`.bat` : **CRLF** et ASCII (ou `chcp 65001 >nul` en tête si nécessaire).
- `.reg` : **UTF‑16 LE avec BOM**, en-tête `Windows Registry Editor Version 5.00`.
- `unattend.xml` : UTF‑8, espace de noms `urn:schemas-microsoft-com:unattend`.
- Les fichiers texte du dépôt `*.cmd *.bat *.ps1 *.reg` sont en CRLF (`.gitattributes`).

### Secrets
- Mots de passe et jetons : `SecretValue` (`Plain`, `Protected` DPAPI `dpapi-user`, `Environment`, `Prompt`).
- Ne jamais journaliser un secret résolu. Fichier contenant un secret → `WriteTextFileAction { Sensitive = true }` ; copie d'un
  tel fichier → `CopyAction { Sensitive = true }` ; donnée secrète d'une valeur de registre → `RegistryOperation.Sensitive`
  (le script exporté la demande au lancement, comme le contenu d'un fichier sensible) ; extrait de post-installation →
  `ContainsSecret`.
- Unattend : mots de passe encodés (`PlainText=false`, base64 UTF‑16LE de valeur+suffixe) si `HidePasswords`.
  Ce n'est **pas** un chiffrement : le documenter et nettoyer les fichiers de réponses après installation.

### Catalogues
- Données de référence en JSON dans `src/Ntlike.Core/Catalog/Data/<nom>.json` (ressources incorporées automatiquement,
  nom logique `Ntlike.Core.Catalog.Data.<nom>.json`), lues par `EmbeddedCatalog.Load<T>("<nom>.json")`.
- Les entrées héritent de `CatalogEntry` (`Id` stable en kebab-case, `Name`/`Description` en français, `Category`,
  `Risk` : `Safe`/`Caution`/`Risky`/`Dangerous`, `MinBuild`/`MaxBuild`, `Tags`, `Notes`).
- Modèles de fichiers (scripts, XML) : `src/Ntlike.Core/Templates/<Module>/…` (un sous-dossier par module, ex.
  `Templates/PostSetup/`), lus par `EmbeddedTemplates.ReadText("PostSetup/PostSetup.ps1")` (séparateurs `/`, `\`, `.`
  équivalents). `Templates/Common/` est partagé.
- Données inspirées de projets tiers : attribution dans `THIRD-PARTY-NOTICES.md` (licence compatible uniquement).

### Validation et codes
- Codes `NTL-<DOMAINE>-NNN` : `PRESET`, `PLAN`, `SECRET`, `DISM`, `COMP` (composants), `UPD`, `DRV`, `REG`, `SVC`,
  `FILE`, `ADD` (éléments ajoutés à l'image), `CMD` (commandes de la construction), `UNATT`, `DOM`, `POST`, `FOG`, `WDS`,
  `PXE`, `NET` (kit réseau), `MEDIA`, `ISO`, `VHD` (disque virtuel), `IMG` (conversions d'images), `USB`, `EXEC`, `HOST` (Windows installé).
- Un message tient en une phrase de 120 caractères au plus, avec les noms que montrent les pages, sans nom de propriété JSON ;
  l'explication va dans `ValidationIssue.Detail`. `PlanAssert.WellFormed` et les cas de règles le vérifient.
- `PresetValidator` signale les incohérences du preset ; les planners signalent ce qu'ils découvrent en planifiant.
  `ValidationIssues.Merge` réunit les deux listes : un problème, une ligne. Une règle vérifiée des deux côtés s'ajoute à sa table.
  Un plan avec une erreur ne doit pas être exécuté (le moteur refuse sauf option explicite).

### Divers
- Messages destinés à l'utilisateur, commentaires XML et documentation : **français**. Identifiants : anglais.
- Pas d'avertissement de compilation (nullable traité en erreur).
- Aucun identifiant de modèle d'IA, ni donnée personnelle, dans le code, les commits ou la documentation.

## Fichiers d'un module

- Code : `src/Ntlike.Core/<Module>/`, modèles `Templates/<Module>/`, données `Catalog/Data/*.json`, tests
  `tests/Ntlike.Core.Tests/<Module>/`. Conception, API publique et limites : `docs/dev/modules/<lettre>-<nom>.md`.
- Une option de preset s'ajoute avec une valeur par défaut qui ne change rien aux presets existants, puis demande de
  régénérer `docs/presets.schema.json` (`NTLIKE_UPDATE_SCHEMA=1`, tests `PresetSchemaTests`) et de compléter
  `docs/presets.md`.
- Les presets de `samples/` sont des copies identiques de `src/Ntlike.Core/Templates/Presets/`.

## Ordre du plan (`PlanBuilder.cs`)

1. **Source** : commandes `BeforeBuild` → préparation du support (extraction, copie) → image d'installation (export
   ESD/SWM vers WIM) → commandes `SourceReady`.
2. **Chaque édition** : montage → changement d'édition → lecture des fonctions protégées → commandes `ImageMounted` → paquets masqués → retrait des composants par
   DISM → mises à jour → fonctionnalités et capacités → second retrait de ce que ces ajouts ont ramené → pilotes → retrait des fichiers et du contenu système, que la maintenance
   remettrait → applications provisionnées → anciennes versions des applications → WinRE → registre et services (commandes `RegistryLoaded`, ruches chargées) → paramètres DISM → fichiers → ajouts (applications, tâches…) → domaine
   (hors ligne) → déploiement (client FOG) → post-installation → fichier de réponses intégré → commandes `BeforeUnmount` →
   nettoyage du magasin de composants → fin du retrait du contenu système → vérification des fonctions protégées → démontage avec enregistrement.
   - WinRE : montage → pilotes → mises à jour → retrait des pilotes de Windows → fichiers → commandes `WinREMounted` → démontage.
3. **Image d'installation finale** : renommage, éditions gardées, reconstruction, découpage.
4. **boot.wim** (support complet et images de démarrage activées), index 1 puis 2 : montage → pilotes → mises à jour → retrait des
   pilotes de Windows → registre
   (contournement matériel) → déploiement → fichiers → commandes `WinPEMounted` ou `SetupMounted` → démontage ; puis
   reconstruction du fichier.
5. **Sortie** : fichier de réponses du support → contenu du support → commandes `MediaReady` → ISO → disque virtuel → artefacts de
   déploiement (kit réseau, FOG, WDS, publication) → commandes `AfterBuild`.

- **WinRE** : Winre.wim est traité avec la première édition de chaque groupe (même architecture, même version, mêmes
  langues), puis copié dans les autres avant leur démontage (étape `winre.copy`), seulement si leur fichier d'origine est
  identique (SHA-256). `BuildRequest.ServiceWinREPerEdition` impose un traitement séparé par édition.
- **boot.wim** : après une mise à jour cumulative de l'index 2 ou une mise à jour dynamique de l'installation (Setup DU),
  l'étape `setup-files` recopie `setup.exe` et `setuphost.exe` de l'index 2 dans le dossier `sources` du support : les deux
  versions doivent rester identiques.
