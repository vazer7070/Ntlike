# Module E — Exécution (`Ntlike.Core.Execution`)

Le module E fait passer un `BuildPlan` (voir `docs/dev/architecture.md`) du papier à la réalité, de trois façons :

| Consommateur | Rôle |
|---|---|
| `PlanExecutor` | Exécution **native** (ou simulation) sur l'ordinateur de construction : processus, fichiers, registre hors ligne, actions DISM dynamiques, portées et retours arrière, journal. |
| `PowerShellScriptExporter` | Traduction du plan en **script Windows PowerShell 5.1 autonome** qui reproduit l'exécuteur (étapes, « finally », portées, reprise, journal, codes de sortie). |
| `PlanTextRenderer` | **Aperçu texte** en français (« what-if ») : en-tête, problèmes, étapes numérotées, portées, détails des actions, secrets masqués. |

Le module fournit aussi les implémentations réelles des abstractions d'exécution (`ProcessRunner`, `PhysicalFileSystem`) et
des utilitaires publics partagés avec l'interface en ligne de commande et l'interface graphique (`PlanScopes`,
`DismPatternMatcher`, `SecretMasker`, `TextFileEncodings`, `RecordingSecretResolver`).

## Fichiers

| Fichier | Contenu |
|---|---|
| `Execution/ExecutionContracts.cs` | Contrats (colonne vertébrale, ajouts seulement) : `ProcessRequest`, `ProcessResult`, `IProcessRunner`, `IFileSystem`, `ExecutionOptions`, `StepOutcome`, `StepResult`, `ExecutionResult`, `ExecutionErrorCodes`, `IExecutionObserver`, `NullExecutionObserver`. |
| `Execution/PlanExecutor.cs`, `PlanExecutor.Actions.cs` | Exécuteur : déroulement, portées, retours arrière, puis une méthode par type d'action. |
| `Execution/ProcessRunner.cs` | Lancement de processus, découpage des sorties en lignes (`OutputLineSplitter`, interne). |
| `Execution/PhysicalFileSystem.cs` | Système de fichiers réel. |
| `Execution/TextFileEncodings.cs` | Octets exacts d'un `TextFileEncoding` (BOM compris). |
| `Execution/PowerShellScriptExporter.cs`, `PowerShellCode.cs` | Export PowerShell ; écriture de littéraux, ici-chaînes et Base64 sûrs pour PowerShell 5.1. |
| `Templates/Execution/ScriptPrelude.ps1` | Fonctions communes incorporées dans chaque script exporté (`Invoke-NtlStep`, `Invoke-NtlProcess`…). |
| `Execution/PlanTextRenderer.cs`, `ActionText.cs` | Aperçu texte ; titres et détails des actions (partagés par le journal, la simulation et l'export). |
| `Execution/PlanScopes.cs` | Analyse des portées (reprise, point de reprise sûr). |
| `Execution/DismPatternMatcher.cs`, `DismOutput.cs` | Résolution des motifs des actions DISM dynamiques ; progression et codes d'erreur de dism.exe. |
| `Execution/RegistryOperationCheck.cs` | Validation des opérations de registre avant toute écriture (exécuteur, export, aperçu). |
| `Execution/SecretMasker.cs`, `RecordingSecretResolver.cs` | Masquage des secrets ; mémorisation des secrets résolus pendant la planification. |
| `Execution/ExecutionLog.cs`, `SafeFileName.cs` | Journal texte horodaté ; nom de fichier sûr dérivé d'un identifiant ou d'un nom de valeur, noms réservés par Windows compris. |

Tests : `tests/Ntlike.Core.Tests/Execution/**` (voir « Tests » plus bas).

## 1. Exécuteur natif : `PlanExecutor`

### 1.1 Construction

```csharp
var executor = new PlanExecutor(
    runner: new ProcessRunner(),          // IProcessRunner
    fileSystem: new PhysicalFileSystem(), // IFileSystem
    dism: dismService,                    // IDismService (listes des actions dynamiques)
    tools: toolLocator,                   // IToolLocator : dism.exe, reg.exe, powershell.exe, icacls.exe… (défaut : PATH)
    registry: registryEditor);            // IRegistryEditor (obligatoire hors simulation si le plan écrit le registre ;
                                          // sert aussi à trouver les ruches résiduelles, voir 1.10)

ExecutionResult result = await executor.ExecuteAsync(plan, options, observer, cancellationToken);
```

`ExecuteAsync` ne lève pas d'exception pour un échec du plan : tout est rapporté dans `ExecutionResult` (seul un argument
`null` lève `ArgumentNullException`).

### 1.2 Déroulement

1. **Journal** : ouvert si `ExecutionOptions.LogFile` est renseigné (voir 1.8).
2. **Erreurs de planification** : un plan dont `HasErrors` est vrai est **refusé** (`NTL-EXEC-001`), sauf
   `AllowPlanWithErrors` (l'exécution est alors forcée, avec un avertissement). **Verrou** : `LockFile` est tenu pendant toute
   l'exécution ; s'il l'est déjà, refus `NTL-EXEC-007`. L'application, la commande et les scripts exportés utilisent le même
   (`ExecutionOptions.MachineLockFile`), car deux constructions simultanées chargeraient les mêmes ruches.
3. **Point de départ** (`StartAtStepId`) : identifiant exact, sinon comparaison insensible à la casse si elle désigne une
   seule étape ; introuvable → refus `NTL-EXEC-002`. Les étapes précédentes sont `Skipped`. Reprendre **à l'intérieur
   d'une portée** dont l'étape d'ouverture serait ignorée est refusé (`NTL-EXEC-003`), sauf `ResumeInOpenScopes` :
   l'appelant certifie que l'image est toujours montée et les portées englobantes sont considérées comme ouvertes (leur
   retour arrière s'exécutera en cas d'échec).
4. **Vérifications** : la méthode `CheckAsync` de chaque action réalisée par NTLike (`HostedAction`) des étapes restantes, et
   l'espace libre des volumes contre l'estimation des étapes (`PlanStep.DiskSpace`). Tous les problèmes sont réunis, puis
   refus `NTL-EXEC-008` avant que quoi que ce soit ne change ; avec `AllowPlanWithErrors` ou `ContinueOnError`, ce sont des
   avertissements. L'espace libre n'est jamais qu'un avertissement. Rien à vérifier, ou simulation : pas d'étape. Le script
   exporté n'en fait pas : `ntlike.exe` contrôle lui-même ce qu'il fait.
5. **Ruches résiduelles** : celles qu'une exécution interrompue a laissées chargées depuis le dossier de montage de cet
   espace de travail sont déchargées (voir 1.10) ; à la reprise dans une portée ouverte sans journal, celles de DISM seulement.
6. **Étapes**, dans l'ordre du plan :
   - une portée (`OpensScope`) est ouverte **au début** de son étape : un montage interrompu est lui aussi annulé ;
   - si le fichier `ScopeOpen.RequiredFile` est absent (Winre.wim retiré de l'image), toutes les étapes de la portée sont
     `NotRun`, avec un avertissement, et le plan continue (non vérifié en simulation) ;
   - les actions s'exécutent en séquence et s'arrêtent à la première erreur ;
   - le bloc `Finally` s'exécute **toujours**, même après une erreur ou une annulation, chaque action indépendamment et
     sans jeton d'annulation ; une erreur du bloc fait échouer l'étape ;
   - la portée désignée par `ClosesScope` n'est fermée que si l'étape **réussit** (la dernière portée ouverte de même
     identifiant est retirée).
7. **Échec d'une étape** :
   - politique `Abort` (défaut) sans `ContinueOnError` : retour arrière des portées ouvertes, de la **plus interne à la
     plus externe**, chaque action indépendamment ; les erreurs vont dans `RollbackErrors` (et en avertissements), elles
     ne sont jamais levées. Les étapes restantes sont `NotRun`. Code `NTL-EXEC-004` ;
   - politique `Continue` (étape facultative) ou `ContinueOnError` : avertissement, puis étape suivante. Le plan va à son
     terme avec `Success = false`, `Completed = true` et le code `NTL-EXEC-006` ;
   - si le plan continue alors que l'étape en échec devait **ouvrir ou fermer une portée**, celle-ci est abandonnée : son
     retour arrière s'exécute aussitôt (l'image suivante réutilise le même dossier de montage) et, pour une ouverture
     manquée, les étapes jusqu'à la fermeture de la portée sont `NotRun` — elles écriraient dans un dossier où aucune image
     n'est montée.
8. **Annulation** (jeton) : l'action en cours est interrompue (arborescence de processus terminée), le bloc `Finally` de
   l'étape puis les retours arrière s'exécutent, `Cancelled = true`, code `NTL-EXEC-005`.
9. **Fin du plan** : une portée encore ouverte (plan mal formé) est refermée par son retour arrière, avec un
   avertissement.
10. **Résumé** dans le journal, avec le point de reprise conseillé en cas d'échec.

Une portée est annulée même si son étape d'ouverture échoue (ou est annulée) au milieu : les actions de retour arrière
doivent donc supporter un état partiel (`AllowFailure`, démontage sans enregistrer, `/Cleanup-Mountpoints`). Le retour arrière
d'une portée ne s'exécute **jamais deux fois** ; l'échec d'une de ses actions n'empêche ni les suivantes ni les portées
englobantes.

### 1.3 Résultat

| Membre | Sens |
|---|---|
| `Success` | Toutes les étapes exécutées ont réussi (avertissements tolérés) et le plan est allé à son terme. |
| `Completed` | Le plan est allé à son terme (pas d'arrêt sur échec, pas d'annulation, pas de refus). |
| `Cancelled`, `WhatIf` | Annulation ; simulation. |
| `Steps` | Une `StepResult` par étape, **dans l'ordre du plan** (`StepId`, `Title`, `Outcome`, `Error`, `Warnings`, `Duration`). |
| `Error`, `ErrorCode` | Raison de l'échec global (français, secrets masqués) et son code `NTL-EXEC-*`. |
| `FailedStepId` | Première étape en échec (ou étape annulée). |
| `ResumeStepId` | Reprise sûre : l'étape d'ouverture de la portée englobante la plus externe (son retour arrière a annulé les modifications), sinon l'étape en échec. À passer tel quel à `StartAtStepId`. |
| `RebootRequired` | Une commande a renvoyé 3010 ou 1641, accepté comme code de succès. Pour une image hors ligne, l'opération est finalisée au premier démarrage de l'image ; l'ordinateur de construction n'a pas à redémarrer. |
| `RollbackErrors` | Erreurs des retours arrière. |
| `Checks` | Résultat des vérifications, `null` s'il n'y en a pas eu. |
| `Warnings` | Tous les avertissements, vérifications comprises. |

`StepOutcome` : `Succeeded`, `SucceededWithWarnings` (échec toléré, élément introuvable…), `Failed`, `Skipped` (avant le
point de reprise), `Cancelled`, `NotRun` (le plan s'est arrêté avant, l'exécution a été refusée, ou la portée de l'étape n'a
pas pu être ouverte alors que le plan continue).

### 1.4 Codes d'erreur globaux (`ExecutionErrorCodes`)

| Code | Constante | Situation | Code de sortie du script exporté |
|---|---|---|---|
| `NTL-EXEC-001` | `PlanHasErrors` | Plan avec erreurs de validation, exécution refusée. | 3 |
| `NTL-EXEC-002` | `ResumeStepNotFound` | Étape de reprise introuvable. | 3 |
| `NTL-EXEC-003` | `ResumeInsideScope` | Reprise dans une portée dont l'ouverture serait ignorée. | 3 |
| `NTL-EXEC-004` | `StepFailed` | Arrêt sur échec, après retour arrière. | 1 |
| `NTL-EXEC-005` | `Cancelled` | Annulation, après retour arrière. | 1 |
| `NTL-EXEC-006` | `CompletedWithErrors` | Plan terminé, étapes facultatives (ou poursuivies) en échec. | 2 |
| `NTL-EXEC-007` | `AlreadyRunning` | Autre exécution en cours sur cet ordinateur (`ExecutionOptions.LockFile`). | 3 |
| `NTL-EXEC-008` | `ChecksFailed` | Problème trouvé avant la première étape : rien n'a été modifié. | — |
| `NTL-EXEC-009` | `InterruptedBuild` | L'espace de travail contient une construction interrompue : reprendre ou abandonner (code de sortie 2 de `ntlike build`). | — |

Pour l'interface en ligne de commande, reprendre les mêmes codes de sortie que le script (0 succès, 1 arrêt ou annulation,
2 terminé avec échecs, 3 refus) donne un comportement identique quel que soit le mode d'exécution.

### 1.5 Observateur (`IExecutionObserver`)

- Appels **séquentiels** (jamais en parallèle) mais depuis des threads du pool : une interface graphique doit repasser par
  son répartiteur (`Dispatcher`).
- Séquence d'une étape exécutée : `StepStarted` → (`ActionStarted` → `Output`/`Progress`/`Warning`…)* → `StepCompleted`.
- Étapes ignorées (`Skipped`) ou non exécutées (`NotRun`) : **seulement** `StepCompleted`, sans `StepStarted`. Chaque étape
  reçoit exactement un `StepCompleted`, dans l'ordre du plan.
- Refus avant la première étape (`NTL-EXEC-001` à `003` et `007`) : **aucun** appel d'étape ; `ExecutionResult.Error` décrit le refus
  et `Steps` contient une entrée `NotRun` par étape.
- Vérifications : une étape de plus, avant les autres, d'identifiant `PlanExecutor.ChecksStepId` et de numéro 0. Son résultat est
  dans `ExecutionResult.Checks`, pas dans `Steps`.
- `Output` et `Warning` reçoivent des textes **déjà masqués**. `ActionStarted` reçoit l'action brute : pour l'afficher,
  utiliser `PlanTextRenderer.DescribeAction(action, masker)` (jamais `RunProcessAction.Arguments` directement).
- `Progress` : pourcentage (0–100) des actions dont la sortie est de type DISM (`RunProcessAction` et `PowerShellAction`
  avec `OutputKind = Dism`, actions dynamiques), au rythme où dism.exe redessine sa barre.
- `Output` et `Warning` arrivent aussi **hors de toute étape** : avant le premier `StepStarted` (journal impossible à ouvrir,
  reprise, ruches résiduelles déchargées, voir 1.10), puis après l'étape en échec, pendant les retours arrière.
- Une exception levée par l'observateur est consignée dans le journal (cinq premières) puis ignorée.

### 1.6 Simulation (`WhatIf`)

Aucun processus, aucun accès au système de fichiers, à DISM ni au registre. Chaque action est décrite par des lignes
`[Simulation] …` (titre puis détails, secrets masqués, motifs des actions dynamiques) envoyées à `Output` ; une
`MessageAction` de niveau avertissement reste un avertissement de l'étape. Seul le journal demandé est écrit. Les refus (erreurs du plan,
reprise impossible) s'appliquent aussi en simulation.

### 1.7 Comportement par action

| Action | Exécution native |
|---|---|
| `RunProcessAction` | Codes de succès : `SuccessExitCodes` (défaut `0`) ; 3010 positionne `RebootRequired`. `Retries` nouvelles tentatives espacées de `RetryDelaySeconds`. `TimeoutSeconds` : arborescence terminée, échec « délai maximal dépassé ». `AllowFailure` : l'échec devient un avertissement (« échec toléré ») et l'étape continue. `OutputKind = Dism` : lignes de progression envoyées à `Progress` (pas à `Output`), code `Error: 0x…` retenu. Message d'échec : code de sortie en hexadécimal et décimal, erreur DISM éventuelle, trois dernières lignes de sortie. Un `reg load` sous `HKLM\NTLIKE_*` est précédé du déchargement d'une ruche résiduelle de même nom (voir 1.10). |
| `PlanStep.RestartOnCrash` | Un programme arrêté brutalement (`0xC0…`, sauf Ctrl+C) ou qui manque de mémoire (8, 14, 1450, 1455, 1726) fait refaire l'étape une fois, depuis sa première action, avec la moitié des processeurs ; un avertissement le dit. L'étape doit effacer d'abord ce qu'elle a laissé. Posé sur la compression ESD d'une construction (toutes les éditions vont dans le même fichier : elles sont refaites ensemble) et sur la première édition d'une conversion en ESD. Le script exporté fait de même (`Invoke-NtlStep -RestartOnCrash`). |
| `PowerShellAction` | Script écrit dans `<Temp>\Scripts\<id d'étape assaini>[-n].ps1` (UTF‑8 avec BOM) puis `powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "<script>"`. Supprimé après succès (sauf `KeepTemporaryFiles`), conservé après échec (chemin journalisé). Nom assaini : ASCII `[A-Za-z0-9._-]`, 80 caractères au plus, noms réservés (`CON`, `NUL`, `COM1`…) préfixés par `_`, unicité sans tenir compte de la casse. `OutputKind = Dism` (script qui lance dism.exe) : sa sortie est analysée comme celle d'un `RunProcessAction` de même nature (progression, `Error: 0x…`). Une ligne `AVERTISSEMENT : …` devient un avertissement de l'étape ; `ScriptWarnings` enveloppe le script pour que chaque `Write-Warning` et chaque avertissement d'une cmdlet sorte ainsi, sur une seule ligne, quelles que soient la langue de Windows et la largeur de la console. `WARNING: …` est aussi reconnu dans la sortie de powershell.exe (script de l'utilisateur lancé par la construction). |
| `WriteTextFileAction` | Représentabilité vérifiée **avant** toute écriture (ASCII strict). `Overwrite = false` : fichier existant conservé. Dossier parent créé. `Sensitive` : contenu jamais journalisé ; une erreur d'encodage ne cite pas le caractère fautif. |
| `CopyAction` | Fichier (destination = chemin complet ; avec `IntoExistingFolder`, un dossier existant reçoit le fichier sous son nom, sinon c'est une erreur) ou dossier (contenu copié, sous-dossiers si `Recurse`). `Overwrite = false` : fichiers existants conservés. Source absente : échec. `Sensitive` : copie identique, mais le journal et l'aperçu signalent un contenu sensible, jamais journalisé. |
| `CreateDirectoryAction` | Création récursive. |
| `DeletePathAction` | `IgnoreMissing` ; `TakeOwnership` : `takeown /F … /A [/R /D <oui localisé>]` puis `icacls … /grant *S-1-5-32-544:F [/T] /C /Q` (groupe Administrateurs par SID), échecs tolérés. La réponse « oui » de `takeown /D` dépend de la langue : elle est lue une fois dans l'invite de `choice` (`[O,N]?` → `O`), `Y` à défaut. `icacls /T` change les droits du contenu de la cible d'une jonction (vérifié sur Windows Server 2025), or les jonctions d'une image ont une cible absolue (`C:\Users\Public\Music`…), donc un dossier de l'ordinateur de construction : les liens du dossier sont supprimés **avant** (`IFileSystem.DeleteLinks`, avec prise de possession non récursive des seuls dossiers qui refusent) ; s'il en reste un, avertissement et aucune commande récursive. Chemin qui est lui-même un lien : seul le lien est supprimé, sans `takeown` ni `icacls`. |
| `MessageAction` | `Info` → `Output` ; `Warning` → avertissement de l'étape. |
| `ApplyRegistryAction` | Toutes les opérations sont **validées d'abord** (clé vide, racine inconnue, données DWORD/QWORD/binaires invalides) : une seule invalide fait échouer l'action sans rien écrire (message : numéro de l'opération, description masquée, cause). Puis `IRegistryEditor` (absent ou indisponible → échec explicite), jeton `{ControlSet}` résolu par la valeur `Select\Current` de chaque ruche SYSTEM (`ControlSetResolver`, journalisé), `Apply(operations, Verify)` ; ses avertissements deviennent ceux de l'étape. |
| `UnhidePackagesAction` | `IRegistryEditor.UnhidePackages(SoftwareMountKey, token)` (absent ou indisponible → échec explicite) : chaque paquet CBS de la ruche SOFTWARE montée reçoit `Visibility = 1` et perd sa sous-clé `Owners`. Une ligne de bilan (nombre de paquets, valeurs modifiées, sous-clés supprimées). Les paquets non modifiés sont détaillés dans le journal et résumés en un avertissement ; l'action n'échoue que si aucun paquet n'est trouvé ou modifiable. Voir `b-registry-files.md`. |
| `DismPatternAction` (5 types) | Motifs normalisés (vides ignorés, doublons retirés) ; `!` conserve ce qu'il désigne (`RemovalPatterns`) ; aucun motif → avertissement. Liste via `IDismService` (image hors ligne), correspondance via `DismPatternMatcher` ; aucun élément → avertissement ; motifs qui ne désignent aucun élément, même conservé → information « Motifs sans correspondance ». Une commande dism.exe par élément (`DismPatternMatcher.RemoveArguments` : `/English`, `/LogPath`, `/ScratchDir`, codes 0 et 3010, sortie DISM). `ContinueOnItemError` : l'échec d'un élément devient un avertissement. Paquet refusé avec `0x800F0805` après le retrait d'un autre (deux versions du même) : la liste est relue ; absent ou en cours de retrait, il compte comme retiré, avec une ligne d'information. |

### 1.8 Journal

- Une ligne par message : `2026-12-21 10:00:00.000 [INFO  ] message` ; niveaux `INFO  `, `AVERT `, `ERREUR`, `SORTIE`
  (sortie des processus). Un message multiligne donne une ligne horodatée par ligne.
- UTF‑8 avec BOM, fins de ligne CRLF, **ajout** en fin de fichier existant (dossier parent créé).
- Secrets masqués (voir 1.9).
- Ouverture impossible : avertissement à l'observateur, l'exécution continue sans journal. Écriture impossible en cours de
  route (disque plein…) : le journal est désactivé et un avertissement unique est envoyé à l'observateur.

### 1.9 Secrets pendant l'exécution

`SecretMasker` remplace par `********` les valeurs connues (`ExecutionOptions.SensitiveValues`) et les formes usuelles
(`/password:…`, `-Token …`, `--api-key=…`, `password=…`, `"token": "…"`, `ConvertTo-SecureString '…'`). Il s'applique au
journal, à `Output`, à `Warning`, à `StepResult.Error`, à `ExecutionResult.Error` et aux erreurs de retour arrière. Le
contenu d'un fichier `Sensitive` n'est jamais journalisé. La donnée d'une valeur de registre est masquée si l'opération est
marquée `Sensitive`, ou si le nom de la valeur évoque un secret (`SecretMasker.IsSensitiveName` : password, pwd, token, secret,
credential…).

Pour masquer aussi les secrets résolus pendant la planification (indispensable si un programme les réaffiche), envelopper le
résolveur dans `RecordingSecretResolver` :

```csharp
var recorder = new RecordingSecretResolver(secretResolver);
var plan = new PlanBuilder(tools, inputs).Build(preset, request, recorder);
var masker = new SecretMasker(recorder.Values);
var preview = PlanTextRenderer.Render(plan, includeCommands: true, masker);
var result = await executor.ExecuteAsync(plan, new ExecutionOptions { SensitiveValues = recorder.Values }, observer, token);
var script = new PowerShellScriptExporter().Export(plan, new ScriptExportOptions { SensitiveValues = recorder.Values, Tools = tools });
```

### 1.10 Ruches résiduelles

Un processus tué laisse des ruches chargées jusqu'au redémarrage : celles de NTLike sous `HKLM\NTLIKE_*`, celles que DISM charge
lui-même sous `HKLM\{GUID}D:/…/SOFTWARE`. Le `reg load` suivant échouerait, et le fichier de la ruche resterait verrouillé, ce
qui empêche même de démonter l'image. L'exécuteur (et le script exporté) les décharge, uniquement sous ces noms :

1. **au début du plan**, les ruches de `OfflineHives.InterruptedRoot` dont le fichier se trouve sous
   `WorkspaceLayout.MountDirectory`. Le fichier est lu dans `HKLM\SYSTEM\CurrentControlSet\Control\hivelist` (chemin NT, sans
   lettre de lecteur : le volume n'est pas comparé). La reprise dans une image montée fait de même : chaque étape charge et décharge ses
   propres ruches, aucune n'en laisse à la suivante (`PlanAssert.HivesAreBalanced`) ;
2. **avant un retour arrière**, celles de DISM seulement (`OfflineHives.IsDismRoot`) : l'annulation ou le délai l'a tué ;
3. **juste avant chaque `reg load HKLM\NTLIKE_…`** (`RegCommands.LoadedMountKey`), toute ruche qui occupe déjà ce nom, d'où
   qu'elle vienne. Si elle vient d'un autre dossier de montage, l'étape reçoit un avertissement.

Le déchargement (`reg unload`, 1 + 5 tentatives) est annoncé dans le journal ; son échec est toléré, le chargement qui suit
donne la vraie erreur. Rien n'est fait en simulation, sans éditeur de registre, ni si le registre est illisible.

Les noms de montage sont communs à tout l'ordinateur : **deux exécutions simultanées ne sont pas prises en charge**, même
dans deux espaces de travail (la seconde déchargerait les ruches de la première).

## 2. Processus : `ProcessRunner`

- **Aucun interpréteur de commandes** : `ProcessStartInfo.Arguments` reçoit la ligne d'arguments telle quelle ; elle doit être
  quotée selon les règles MSVCRT (`CommandLine.Quote`, `QuoteAlways`, `Option`).
- Entrée standard fermée immédiatement (un programme qui attend une saisie reçoit une fin de fichier).
- Sorties standard et d'erreur lues en continu et découpées en lignes sur CR, LF et CRLF ; chaque ligne est transmise dès sa
  fin. La séquence CR CR LF de certains outils ne produit pas de ligne vide parasite ; les vraies lignes vides sont conservées.
- `ProcessRequest.OutputKind = Dism` : dism.exe écrit un retour chariot **avant** chaque état de sa barre de progression, et
  son message final sur la ligne de la dernière barre (`[====100.0%====] The operation completed successfully.`). La barre est
  donc transmise dès son `]`, sans attendre le CR ou le LF suivant, et le message forme une ligne à part. L'exécuteur
  renseigne cette propriété d'après l'action.
- Rappel `outputLine` : jamais appelé en parallèle, **jamais après le retour** de `RunAsync`. S'il lève une exception, elle
  est relevée par `RunAsync` une fois le processus terminé (le rappel n'est plus appelé ensuite).
- Décodage : page de code **OEM** sous Windows (`GetOEMCP` + `CodePagesEncodingProvider`, celle de dism.exe et reg.exe),
  UTF‑8 ailleurs ; un BOM en tête de flux est ignoré ; constructeur `ProcessRunner(Encoding)` pour imposer un encodage.
- `PSModulePath` : les dossiers de modules de PowerShell 7, hérités quand NTLike est lancé depuis `pwsh`, sont retirés
  (`Execution/ModulePath.cs`) ; Windows PowerShell 5.1 y perdrait `Get-Acl`, `Get-FileHash`…
- Délai (`ProcessRequest.Timeout`) dépassé : **toute l'arborescence** est terminée, résultat `TimedOut = true`, code -1.
- Annulation : arborescence terminée puis `OperationCanceledException` ; un jeton déjà annulé lève l'exception sans lancer
  le processus.
- Programme introuvable : `InvalidOperationException` « Impossible de démarrer « … » : … ».
- Un petit-enfant détaché qui garde les tubes ouverts est attendu environ 10 s après la fin du processus, puis la lecture s'arrête dès que
  les tubes sont vides : en retard (ordinateur chargé, appelant lent), elle va à son terme ; les lignes déjà
  lues sont conservées.
- `Environment` : variables ajoutées ou remplacées ; `WorkingDirectory` facultatif.
- **Processeurs** : `ProcessRequest.Processors` (réglage « Processeurs utilisés » de la page « Espace de travail », `build --processors`) règle l'affinité du
  programme lancé, dont ses descendants héritent. Les premiers processeurs qui lui sont permis sont gardés ; sans réglage, ou s'il en demande autant que
  l'ordinateur en a, rien n'est limité. Sous Windows, l'objet « job » la fixe aussi, pour qu'aucun descendant ne reprenne les autres. `IDismService.WithProcessors`
  donne la même limite aux lectures de DISM faites pendant la construction (inventaires, motifs de retrait) : elles utilisent le service de la construction, avec
  son journal, et non celui de l'ordinateur. Mesuré sur un vrai DISM (Windows Server 2025, une capture) : 0,97 processeur au lieu de 2,36.

## 3. Système de fichiers : `PhysicalFileSystem`

- `WriteAllText` : octets exacts de `TextFileEncodings.GetBytes` (BOM selon l'encodage ; ASCII strict : `InvalidDataException`
  citant le caractère et sa position, fichier non créé), dossiers parents créés, attribut lecture seule retiré avant
  remplacement.
- `ReadAllText` : décodage selon le BOM (UTF‑8 par défaut).
- `Copy` : fichier → chemin complet de destination (destination qui est un dossier : `IOException`) ; dossier → contenu
  fusionné dans la destination, sous-dossiers si `recurse`, dossiers vides conservés. `overwrite = false` : fichiers
  existants conservés ; `true` : remplacés même en lecture seule. Copie d'un dossier dans lui-même refusée. Source
  absente : `FileNotFoundException` « Source introuvable : … ». Un disque entier se copie sans `System Volume Information` ni
  `$RECYCLE.BIN`, que Windows refuse même à un administrateur (`FileTree.IsVolumeFolder`, `Copy-NtlDirectory`).
- `Delete` : chemin absent sans effet ; attribut lecture seule retiré dans toute l'arborescence ; dossier non vide sans
  `recurse` : `IOException`.
- **Liens symboliques et jonctions jamais suivis** (copie, suppression, énumération, retrait de la lecture seule) : un lien
  est supprimé lui-même, sa cible reste intacte. Une jonction d'une image Windows ne peut donc pas entraîner la copie ou la
  suppression de fichiers extérieurs. Un lien se reconnaît à sa cible, jamais à l'attribut `ReparsePoint` seul : dans une image
  montée par DISM, les éléments que personne n'a encore ouverts le portent aussi (`FileTree`, et `Test-NtlLink` dans les
  scripts exportés).
- `IsLink` : le chemin est lui-même une jonction ou un lien symbolique (les autres points d'analyse, fichiers à la demande ou
  d'une image montée par exemple, n'en sont pas). `DeleteLinks` : supprime les liens d'un dossier à tous les niveaux sans les
  suivre ; retourne le premier dossier qui refuse, `null` s'il n'en reste aucun. Ces deux membres d'`IFileSystem` ont une
  implémentation par défaut sans effet : une doublure ou une autre implémentation reste compatible.
- `EnumerateFiles` : motif `*`/`?` insensible à la casse (`*.*` ou vide = tous), chemins complets triés, dossier absent →
  liste vide.
- `WriteHeldText` : fichier neuf, relu puis tenu ouvert en lecture seule jusqu'à sa libération. Le script d'une étape ne peut donc
  pas être remplacé entre son écriture et sa lecture par `powershell.exe` ; le script exporté fait de même (`Open-NtlHeldFile`).
- `RestrictDirectory` : voir les droits de l'espace de travail, §9.

## 4. Export PowerShell : `PowerShellScriptExporter`

### 4.1 Structure du script

1. Aide (`<# .SYNOPSIS … #>`) : titre, preset, date **du plan** (le script est déterministe : deux exports du même plan sont
   identiques), espace de travail, nombre d'étapes, problèmes de planification, liste des données sensibles non chiffrées
   (voir 4.6), codes de sortie, paramètres.
2. `#Requires -Version 5.1`, `#Requires -RunAsAdministrator` (option `RequireAdministrator`).
3. `param(...)`, `Set-StrictMode -Version Latest`, `$ErrorActionPreference = 'Stop'`.
4. Données du plan : outils, dossier de montage, noms de montage des ruches, erreurs de validation, table des étapes (numéro,
   identifiant, titre, portées), contenus sensibles attendus.
5. Fonctions communes (`ScriptPrelude.ps1`, incorporé tel quel).
6. `Clear-NtlInterruptedHives` (si le plan monte une image ou charge une ruche), puis une instruction `Invoke-NtlStep` par
   étape (`-Body`, `-Finally @({…}, …)`, `-OpensScope`/`-Rollback @({…})`, `-ClosesScope`, `-OnFailure Continue`), précédée
   d'un bandeau de commentaires (option `IncludeComments`). Chaque chargement de ruche est précédé de `Clear-NtlStaleHive`.
7. `exit $script:NtlExitCode`.

Enregistrement : **UTF‑8 avec BOM** (`FileEncoding`, `ExportToFile`), fins de ligne CRLF. Sans BOM, Windows PowerShell 5.1
lit le fichier en ANSI et altère les accents.

### 4.2 Paramètres du script

| Paramètre | Rôle |
|---|---|
| `-StartAtStep <id>` | Reprise (mêmes règles que `StartAtStepId`). |
| `-ResumeInOpenScopes` | Certifie que les images des portées englobantes sont toujours montées. |
| `-ContinueOnError` | Poursuit après une étape en échec même si sa politique est l'arrêt. |
| `-LogPath` | Journal horodaté (défaut `<Logs>\ntlike-script.log`, même format que l'exécuteur natif) ; chaîne vide : pas de journal. |
| `-TempDirectory` | Scripts PowerShell et fichiers .reg temporaires (défaut `<Temp>\Scripts`). |
| `-Transcript` | Transcription PowerShell à côté du journal. |
| `-SensitiveContentDirectory` | Dossier contenant les contenus sensibles (un fichier par paramètre `-SensitiveN`). |
| `-Sensitive1`, `-Sensitive2`… | `SecureString` : contenu d'un fichier ou donnée d'une valeur de registre sensible (seulement s'il n'est pas inclus dans le script). |
| `-AllowPlanErrors` | Présent seulement si le plan contient des erreurs : force l'exécution. |

Codes de sortie : **0** succès (avertissements compris) ; **1** arrêt sur échec ou annulation, après retour arrière ; **2**
plan terminé avec des étapes en échec ; **3** exécution refusée (plan en erreur, reprise impossible, contenu sensible
manquant). En cas d'échec, le journal indique `Point de reprise conseillé : -StartAtStep '<id>'`.

### 4.3 Fidélité à l'exécuteur natif

Le script reproduit : arrêt à la première erreur d'une étape, blocs « finally » indépendants, pile de portées et retours
arrière du plus interne au plus externe, politiques d'échec, `-ContinueOnError`, reprise avec contrôle des portées,
nouvelles tentatives, délais (arborescence terminée par `taskkill /T /F`), codes de succès, 3010 (« redémarrage requis »),
échecs tolérés, sortie DISM (progression, `Error: 0x…`), décodage OEM des sorties, abandon d'une portée dont l'ouverture ou la
fermeture échoue, déchargement des ruches résiduelles, résumé final. Les sorties sont lues par blocs et découpées par
`Split-NtlOutput`, portage d'`OutputLineSplitter` (mêmes cas de test). Si le script est interrompu au milieu d'un retour
arrière, son bloc `finally` exécute les actions restantes, sans répéter les précédentes.

Les programmes sont lancés par `System.Diagnostics.Process` avec la ligne d'arguments **du plan** (`ProcessStartInfo.Arguments`),
et non par l'opérateur `&` : mêmes règles de guillemets que l'exécuteur natif, pas de guillemets imbriqués altérés par
PowerShell 5.1, pas de sortie d'erreur transformée en exception. Les lignes de commande affichées (`-Display`) sont masquées
à l'export.

Annulation : dans une console, Ctrl+C est lu comme une touche (`TreatControlCAsInput`) ; l'action en cours est arrêtée, puis
le « finally » de l'étape et les retours arrière s'exécutent (code 1).

### 4.4 Contenu des fichiers et des scripts

- `WriteTextFileAction` : ici-chaîne entre apostrophes (`@'…'@`) quand elle restitue exactement le contenu (fins de ligne
  homogènes, aucune ligne commençant par `'@` — espaces de tête et apostrophes typographiques compris —, aucun caractère
  de contrôle autre que la tabulation), réécrite avec l'encodage et les fins de ligne d'origine (`-NewLine CRLF|LF`) ;
  sinon **Base64** des octets exacts. Un contenu non représentable (ASCII) produit un `throw` explicite.
- `PowerShellAction` : texte incorporé en ici-chaîne avec ses fins de ligne d'origine (CRLF, ou LF rétabli par
  `-NewLine LF`), en Base64 UTF‑8 si elles sont mixtes ou si une ici-chaîne ne peut pas le restituer. Il est écrit au
  moment voulu dans un fichier temporaire UTF‑8 avec BOM, identique à celui de l'exécuteur natif, et exécuté par un
  processus `powershell.exe` distinct (variables, `exit` et préférences isolés).
- `CopyAction { Sensitive = true }` : la copie est inchangée (`Copy-NtlItem -Sensitive`) ; le contenu n'est ni dans le script ni
  dans le journal, et l'aide du script liste la source et la destination (« Contenus sensibles copiés par ce script »).
- Littéraux : `PowerShellCode.Literal` double les apostrophes, y compris les apostrophes typographiques (`‘ ’ ‚ ‛`) que
  PowerShell traite comme des délimiteurs.

### 4.5 Registre

- Chaque `ApplyRegistryAction` est validée à l'export ; une opération invalide remplace l'import par un `throw` (rien n'est
  appliqué).
- Les opérations deviennent un fichier .reg (`RegFileWriter`, UTF‑16 LE avec BOM) importé par `reg.exe import`. L'ordre est
  conservé. `reg.exe import` crée toute clé citée entre crochets, même pour n'y supprimer qu'une valeur, ce que l'écriture native
  ne fait pas : les opérations `OnlyIfKeyExists` et les suppressions de valeur dont la clé n'a pas été créée plus haut par la même
  action vont dans des imports séparés, gardés par `Test-NtlRegistryKey`. La suppression de la clé termine l'import gardé.
- `{ControlSet}` est résolu à l'exécution par `Get-NtlControlSet` (valeur `Current` de `Select`, 1 à défaut), dans les noms de
  clés seulement : une donnée qui contient ce texte est écrite telle quelle, comme par l'exécuteur natif. Si une action touche
  plusieurs ruches SYSTEM (image et WinPE), chacune reçoit son jeton (`{ControlSet#1}`, `{ControlSet#2}`).
- Les clés sont lues par l'API .NET (`Open-NtlRegistryKey`), pas par le fournisseur `Registry::` : celui-ci remplace les `/`
  d'un nom de clé (`…\Content Type\text/xml`) par des `\`.
- `UnhidePackagesAction` : script autonome (`RegistryPlanner.BuildUnhidePackagesScript`, API native par `Add-Type`), car ni
  `reg.exe` ni .NET n'ouvrent ces clés avec les privilèges de sauvegarde et de restauration.
- Limite : `reg.exe` est **refusé** par les clés réservées à TrustedInstaller, que l'exécuteur natif ouvre avec les privilèges
  de sauvegarde et de restauration. UCPD (Windows 11 24H2 et suivants) n'accepte certaines valeurs que d'un programme signé par
  Microsoft, hors de sa liste d'outils : `reg.exe` et NTLike sont refusés là où il filtre. L'option `Verify` n'est pas
  reproduite par le script.

### 4.6 Contenus sensibles

- Par défaut (`IncludeSensitiveContent = false`), le contenu d'un `WriteTextFileAction { Sensitive = true }` **n'est pas dans
  le script**. Il est fourni au lancement, par ordre de priorité : paramètre `-SensitiveN` (`SecureString`), fichier
  `FileName` du dossier `-SensitiveContentDirectory`, saisie masquée (`Read-Host -AsSecureString`, **une seule ligne**).
  Les contenus des étapes antérieures au point de reprise ne sont pas demandés, sauf ceux des retours arrière. Contenu
  manquant ou introuvable : exécution refusée (code 3) avant toute étape.
- La donnée d'une opération de registre `RegistryOperation { Sensitive = true }` suit le même chemin, sous la forme du texte
  `Data`. Le fichier .reg du script contient un repère (`"Nom"={Sensitive1}`) que `Import-NtlRegistry` remplace, avec les
  mêmes conversions que `RegFileWriter` : l'ordre des opérations et l'import unique sont conservés. La dernière fin de ligne
  du fichier fourni est ignorée ; une donnée invalide arrête l'étape sans être citée. Une même valeur écrite par plusieurs
  éditions n'est demandée qu'une fois.
- `GetSensitiveParameters(plan)` liste ces paramètres (nom, étape, chemin cible, nom de fichier attendu, retour arrière) ;
  `WriteSensitiveContentFiles(plan, dossier)` écrit chaque contenu exact (UTF‑8 avec BOM, réencodé par le script dans
  l'encodage du fichier cible) : c'est la seule façon de fournir un contenu multiligne (fichier de réponses) sans l'inclure
  dans le script. Ces fichiers sont **en clair** : dossier protégé, supprimé après usage.
- `IncludeSensitiveContent = true` : contenu incorporé en Base64 (ce n'est **pas** un chiffrement).
- `SensitiveValues` : valeurs connues masquées dans les commentaires, l'aide, les titres, les messages et les lignes de
  commande affichées ; les arguments réellement transmis restent intacts.
- L'aide du script liste les données sensibles qu'il contient **sans chiffrement** : contenus inclus à la demande, valeurs
  de registre non marquées sensibles dont le nom évoque un secret (ex. `DefaultPassword`) ou dont la donnée en contient un,
  lignes de commande où un secret est détecté, scripts PowerShell et fichiers non marqués sensibles (`HoldsSecret`). De ces deux derniers, sont
  nommés ceux qui contiennent une valeur de `SensitiveValues`, ou un passage du preset qui a la forme d'un secret (`password=abc` dans un script, des
  arguments, une commande) : `BuildPlan.GivenSecrets`. La forme seule ne dit rien d'un script de NTLike, qui a ses propres variables `$password`. Un plan
  sans preset n'a pas cette liste : la forme y suffit. Un commentaire signale aussi l'import de registre concerné. Les scripts bash et WSL n'ont pas
  cette liste : ils demandent tous leurs secrets.
- Les commentaires ne contiennent jamais de secret détecté ; la sortie des programmes, elle, n'est pas masquée à
  l'exécution du script.

### 4.7 Actions DISM dynamiques

`Invoke-NtlDismPatternRemoval` lance la liste DISM correspondante (`/English`, `/Format:List` sauf pour les applications
provisionnées, `/LogPath`), analyse les blocs « Clé : Valeur », applique les mêmes filtres d'état que `DismPatternMatcher`
(capacités et paquets absents ignorés, fonctionnalités activées — ou désactivées avec charge utile si `RemovePayload`,
pilotes intégrés ignorés), compare les motifs avec `-like` (crochets échappés : `Nom[1]` est littéral ; `!` : à conserver) puis lance une
commande par élément à partir du modèle `DismPatternMatcher.RemoveArguments` (`0x800F0805` : même relecture que l'exécuteur,
`Test-NtlPackageGone`).

## 5. Aperçu texte : `PlanTextRenderer`

- `Render(plan, includeCommands = true)` : en-tête (plan, preset, date, espace de travail, nombre d'étapes et d'étapes
  longues), problèmes triés par gravité (« le plan ne peut pas être exécuté en l'état » s'il y a une erreur), puis chaque
  étape : `N. Titre [id]`, phase, cible, `>> Ouvre la portée` et son retour arrière, actions et détails (lignes de commande,
  options non standard, scripts, opérations de registre — une donnée invalide est marquée `INVALIDE` —, motifs), bloc
  « finally », `<< Ferme la portée`, mention des étapes facultatives. Fins de ligne : `Environment.NewLine`.
- `Render(plan, includeCommands, masker)` : idem avec un `SecretMasker` (valeurs connues).
- `DescribeAction(action[, masker])` : titre d'une action sur une ligne, masqué (affichage de l'action en cours).
- `DescribeActionDetails(action[, masker])` : lignes de détail masquées ; le contenu d'un fichier sensible n'est jamais
  restitué (seulement sa longueur).
- `PhaseLabel(phase)`, `SeverityLabel(severity)` : libellés français.

## 6. API publique pour la vague CLI / interface graphique

| Type / membre | Rôle |
|---|---|
| `PlanExecutor(runner, fileSystem, dism, tools?, registry?)` | Exécuteur ; `ExecuteAsync(plan, options?, observer?, token)` exécute ou simule un plan et renvoie un `ExecutionResult` (jamais d'exception pour un échec du plan). |
| `ExecutionOptions` | `WhatIf`, `ContinueOnError`, `LogFile`, `StartAtStepId`, `AllowPlanWithErrors`, `ResumeInOpenScopes`, `SensitiveValues`, `KeepTemporaryFiles`, `Journal`, `Resume`. |
| `ExecutionResult`, `StepResult`, `StepOutcome` | Résultat global et par étape (voir 1.3). |
| `ExecutionErrorCodes` | Codes `NTL-EXEC-001` à `009`. |
| `IExecutionObserver`, `NullExecutionObserver` | Événements d'exécution (voir 1.5). |
| `ProcessRunner` (`IProcessRunner`) | Processus réels ; `DefaultOutputEncoding`, `OutputEncoding`, constructeur avec `Encoding`. |
| `ProcessRequest`, `ProcessResult` | Demande (programme, arguments quotés, dossier, délai, environnement, nature de la sortie) et résultat (code, sorties, durée, `TimedOut`). |
| `PhysicalFileSystem` (`IFileSystem`) | Système de fichiers réel (voir 3). |
| `TextFileEncodings` | `Get`, `GetBytes`, `EnsureEncodable`, `DisplayName` d'un `TextFileEncoding`. |
| `PowerShellScriptExporter` | `Export(plan, options?)` (texte CRLF), `ExportToFile(plan, path, options?)` (UTF‑8 BOM), `FileEncoding`, `FileExtension`, `PreludeTemplate`, `GetSensitiveParameters(plan)`, `WriteSensitiveContentFiles(plan, directory)`. |
| `ScriptExportOptions` | `IncludeComments`, `RequireAdministrator`, `IncludeSensitiveContent`, `Tools`, `SensitiveValues`. |
| `SensitiveContentParameter` | Paramètre `-SensitiveN` attendu par le script (nom, étape, chemin, nom de fichier, retour arrière). |
| `PlanTextRenderer` | `Render`, `DescribeAction`, `DescribeActionDetails` (avec ou sans masqueur), `PhaseLabel`, `SeverityLabel`. |
| `PlanScopes` | `OpenScopesBefore` (portées ouvertes avant une étape), `LastStepOf` (étape qui ferme une portée), `IndexOf` (recherche d'étape comme la reprise), `SafeResumeStepId` (point de reprise sûr, pour proposer une reprise dans l'interface). |
| `DismPatternMatcher`, `DismPatternMatches`, `DismPatternMatch` | `Match` (aperçu de ce qu'une action dynamique supprimera sur une image réelle, et ses `UnmatchedPatterns`), `NormalizePatterns`, `KindLabel`, `ListArguments`, `RemoveArguments`. |
| `SecretMasker` | `Apply`, `Default`, `Mask`, `IsSensitiveName`, constructeur avec valeurs connues. |
| `RecordingSecretResolver` | Enveloppe d'`ISecretResolver` : `Values` = secrets résolus pendant la planification. |

Recommandations d'intégration :

- Afficher l'action en cours avec `PlanTextRenderer.DescribeAction(action, masker)` ; ne jamais afficher
  `RunProcessAction.Arguments` brut.
- Traiter `StepOutcome.NotRun` (« non exécutée ») et `Skipped` (« ignorée ») comme des issues distinctes de `Failed`.
- Proposer la reprise avec `ExecutionResult.ResumeStepId` (et `ResumeInOpenScopes` seulement sur confirmation explicite que
  l'image est toujours montée).
- Passer `IToolLocator` à `ScriptExportOptions.Tools` pour que le script utilise le même dism.exe (ADK) que l'exécuteur.
- Avant un export sans `IncludeSensitiveContent`, montrer `GetSensitiveParameters` à l'utilisateur (paramètres ou fichiers
  à fournir) ; proposer `WriteSensitiveContentFiles` vers un dossier choisi, avec un avertissement (secrets en clair).
- Simulation : `WhatIf = true` et le même observateur ; les lignes `[Simulation]` arrivent par `Output`.

## 7. Tests

- `PlanExecutorTests`, `PlanExecutorActionTests`, `PlanExecutorEdgeTests` : exécuteur avec doublures (`FakeProcessRunner`,
  `InMemoryFileSystem`, `FakeDismService`, éditeur de registre factice, `RecordingObserver`) : portées, retours arrière,
  « finally », reprise, annulation, simulation, journal, masquage, chaque type d'action, refus sans événement d'étape,
  noms de scripts temporaires, validation du registre, échec d'écriture du journal.
- `PlanExecutorScopeTests` : portées dont l'ouverture ou la fermeture échoue (échec au milieu, annulation, retour arrière en
  échec, poursuite du plan) ; `StaleHiveTests` : ruches résiduelles, avec un reg.exe factice qui refuse un nom déjà pris.
- `SensitiveRegistryValueTests` : valeurs de registre sensibles (journal, aperçu, export, import réel comparé octet par octet à
  l'écriture native pour chaque type).
- `RegistryImportEquivalenceTests` : 1500 suites d'opérations tirées au sort (graine fixe) ; le registre obtenu par les imports du
  script, avec la création des clés propre à reg.exe, est celui de l'écriture native.
- `PlanActionCoverageTests` : réflexion sur `PlanAction` — tout type d'action doit être pris en charge par l'exécuteur, la
  simulation, l'aperçu et l'export ; un nouveau type sans exemple fait échouer le test.
- `ProcessRunnerTests` : processus réels via `/bin/sh` (ignorés sous Windows) : flux, progression reçue au fil de l'eau (le
  programme attend un accusé de réception), arguments MSVCRT, délai et arborescence, annulation, encodages, descendant
  détaché ; `OutputLineSplitterTests` : découpage sur tous les cas de fin de ligne, quelles que soient les limites des blocs.
- `PhysicalFileSystemTests` : octets exacts, lecture seule, fusion de dossiers, liens non suivis, énumération.
- `DeleteOwnershipTests` : prise de possession d'un dossier qui contient de vrais liens (exécuteur et script) : aucun lien ne
  reste au lancement des commandes récursives, cible intacte, dossiers qui refusent. Un test propre à Windows lance les vrais
  `takeown` et `icacls` et compare les droits de la cible d'une jonction avant et après.
- `MountedImageTests` (contenu lu, copié et supprimé ; démontage refusé, puis réussi, quand un fichier est ouvert) : petite image capturée puis montée par le vrai DISM (Windows, administrateur, `NTLIKE_RUN_DISM_TESTS=1`,
  défini par la CI) : lecture, copie et suppression par l'exécuteur, le script exporté et un motif, puis contrôle de l'image
  enregistrée.
- `ExecutionLockTests` : verrou exclusif, partagé entre l'exécuteur et un script exporté.
- `PowerShellScriptExporterTests` : validité **PowerShell 5.1** (`ScriptChecks.AssertPowerShell51`, analyse par l'AST de
  `pwsh`), déterminisme, en-tête, paramètres, secrets absents par défaut (y compris en Base64), littéraux piégés, registre,
  actions dynamiques, données sensibles signalées.
- `ExportedScriptRuntimeTests` : scripts exportés **exécutés** par `pwsh` avec des commandes `/bin/sh` et un faux dism.exe :
  ordre, retours arrière, codes de sortie, reprise, fichiers exacts, arguments, nouvelles tentatives, délais, contenus
  sensibles, actions dynamiques, découpage des sorties (mêmes cas que `OutputLineSplitterTests`). `ExportedScriptScopeTests` :
  portées en échec, retour arrière interrompu, ruches résiduelles (reg.exe et liste des ruches factices). Ignorés si `pwsh` est
  absent ; `NTLIKE_REQUIRE_PWSH=1` les rend obligatoires (hors Windows).
- `PlanTextRendererTests` : instantané complet de l'aperçu, secrets jamais affichés.
- `ExecutionHelpersTests` : `DismOutput`, `PlanScopes`, `SecretMasker`, `TextFileEncodings`, `ActionText`,
  `RegistryOperationCheck`, `DismPatternMatcher`, `PowerShellCode`, `RecordingSecretResolver`.

Les tests qui exigent Windows, DISM ou les droits d'administrateur sont ignorés ailleurs.

## 8. Limites connues

- Les suites passent sous Linux et sous Windows (CI) ; ce qui exige une vraie image est couvert par `MountedImageTests` et par
  l'essai complet (`tests/EndToEnd`). La réponse localisée de `takeown` n'est essayée que sur un Windows en anglais.
- Le code de sortie 3010 n'est pas vérifiable à l'exécution réelle sous Linux (codes tronqués à 8 bits) ; il est couvert
  par les doublures.
- Script exporté : import du registre par `reg.exe` (refus UCPD et TrustedInstaller possibles, `Verify` non reproduit) ;
  sortie des programmes non masquée ; saisie interactive d'un contenu sensible limitée à une ligne ; noms des fichiers
  temporaires différents de l'exécuteur natif (`<préfixe>-<n>.ps1`, compteur global) ; Ctrl+C seulement dans une console
  (pas d'annulation si l'entrée est redirigée).
- Une valeur de registre au nom évocateur mais **non marquée** `Sensitive` est masquée dans les journaux et l'aperçu, mais
  figure en clair dans le script exporté (signalée dans son aide) : le nom seul ne suffit pas à la demander au lancement
  (`DisablePasswordReveal`, `PasswordExpiryWarning`… ne sont pas des secrets). Un nom de clé ou de valeur contenant un saut
  de ligne ne peut pas être exporté (l'étape du script échoue avec un message explicite).
- La détection automatique des secrets ne reconnaît pas un mot de passe positionnel (`net use \\srv motdepasse`) : seules
  les valeurs connues (`SensitiveValues`) le masquent. Une valeur secrète très courte masque aussi ses autres occurrences.
- `ResumeInOpenScopes` repose sur la parole de l'appelant : l'exécuteur ne vérifie pas que l'image est montée.
- Deux exécutions simultanées sur le même ordinateur ne sont ni prises en charge ni empêchées : les noms de montage des ruches
  sont communs (voir 1.10). Un verrou global reviendrait aux points d'entrée (interface graphique, ligne de commande).
- L'origine d'une ruche résiduelle (`hivelist`) est lue d'après le comportement connu de Windows, non vérifié ici ; un dossier
  de montage atteint par `subst` ou par un point de montage a un autre chemin NT : la ruche n'est alors déchargée qu'avant le
  chargement suivant.

## 9. Notes de sécurité

- Les secrets ne sont jamais journalisés ni placés dans les commentaires ; le contenu des fichiers sensibles n'apparaît ni
  dans le journal, ni dans l'aperçu, ni (par défaut) dans le script exporté ; de même pour la donnée des valeurs de registre
  marquées `Sensitive`. Pendant l'import, le script l'écrit dans un fichier .reg temporaire, supprimé aussitôt (avertissement
  si la suppression échoue).
- Aucun interpréteur de commandes n'est utilisé : pas d'injection par métacaractères `cmd.exe` ; les arguments viennent
  du plan, déjà quotés par `CommandLine`.
- Les scripts PowerShell temporaires sont supprimés après succès ; après échec ils sont conservés pour le diagnostic
  (ils peuvent contenir ce que le planificateur y a mis : ne pas y placer de secret).
- Les liens symboliques et jonctions ne sont jamais suivis par la copie ni par la suppression.
- **Droits de l'espace de travail** (Windows, disque local) : SYSTEM et Administrateurs en accès complet, compte en cours en lecture
  (complet s'il n'est pas élevé), rien d'hérité de la racine du disque, où tout compte peut écrire.
  - `WorkspaceFolders.Names` liste les dossiers de NTLike. L'espace entier est réservé quand NTLike le crée ; s'il existait, ses seuls
    dossiers le sont, avec leur contenu, avant la première étape. Le dossier des montages l'est sans son contenu : les droits des
    fichiers d'une image montée font partie de l'image.
  - Un dossier créé par un téléchargement (`WorkspaceFolders.Prepare`) ou pour le contenu sensible d'un script exporté l'est aussi. Un
    dossier choisi ailleurs par l'utilisateur garde ses droits.
  - `Templates/Execution/FolderRights.cs` est compilé avec NTLike et, par `Add-Type`, dans le script exporté : C# 5 seulement.
  - Un disque sans droits, un lien ou un élément qui appartient à un autre compte donne une seule ligne dans le journal.
- Le script exporté exige les droits d'administrateur par défaut et refuse un plan en erreur ; un script exporté avec
  `IncludeSensitiveContent`, ou signalant des données sensibles dans son aide, doit être protégé (droits d'accès) et
  supprimé après usage. Le Base64 n'est pas un chiffrement.
- `WriteSensitiveContentFiles` et `RecordingSecretResolver` manipulent des secrets en clair (fichiers, mémoire) : limiter
  leur durée de vie.

## 10. Journal, reprise et rapport

`<espace de travail>\Constructions\<identifiant>\` contient `journal.json` (et `journal.precedent.json`, la version d'avant), les
inventaires, le point de reprise et le rapport.

- **Journal** (`BuildJournal`, `BuildJournals`) : écrit avant et après chaque étape, par remplacement atomique, disque synchronisé.
  Avant de noter la fin d'une étape, le volume est synchronisé : une étape « finie » l'est sur le disque.
- **Empreinte d'une étape** (`StepFingerprint`) : commandes, scripts, fichiers et opérations de registre, sans le commit du programme (`NtlikeVersion`),
  que l'image porte : un autre programme reprend la construction. Un contenu sensible n'y entre
  pas, même haché : la reprise ne voit donc pas qu'un mot de passe a changé. Une nouvelle `HostedAction` donne dans `Definition` ce qui
  change son effet (`StepFingerprint.Describe` écrit des réglages sans leurs secrets), dans `Reads` les fichiers de l'ordinateur qu'elle
  lit, et `CanRepeat` dit si elle peut être recommencée dans une image déjà modifiée. `OnlyReads` : elle ne change rien à l'image ; les listes
  de DISM (applications, capacités, fonctionnalités) lues par une telle opération servent à la suivante, jusqu'à la première autre action (`DismListCache`). `PowerShellAction.Reads` fait de même pour un script.
- **Reprise** (`BuildResume.AnalyzeAsync`) : le plan est refait avec la date, l'identifiant et l'espace de travail de la construction
  (`BuildJournal.Continue`, quelle que soit la façon dont ce dossier est écrit), comparé étape par étape, puis
  confronté aux fichiers sources et à `dism /Get-MountedWimInfo`. L'image montée est gardée si elle est intacte (ou remontable) et si
  l'étape coupée peut être recommencée sur place : fichiers, registre, `reg`, enregistrement. Sinon, l'image est démontée sans
  enregistrer et refaite depuis le montage, ou depuis le point de reprise. Une image perdue pendant son enregistrement n'est pas crue :
  copie du point de reprise, ou tout depuis la source. L'étape qui a échoué est toujours refaite, et la vérification du dossier de
  montage précède toujours un montage, même avec `StartAtStepId`.
- **Source modifiée sur place** (`SourceUse`) : l'état de la source est relu après chaque étape finie, réussie ou non. À la reprise, un autre état
  veut dire qu'un autre fichier a pris sa place, et tout est refait, sauf si l'étape coupée écrivait dans la source : d'après le plan, elle y
  enregistre une image (`Commits`, `ClosesScope`), y copie, ou la nomme dans une commande. Un script qui ne fait que lire la source le dit dans
  `PowerShellAction.Reads`. Un montage coupé ne compte que si la taille ou le nombre de fichiers diffère : il peut changer la date du fichier.
- **Démontage impossible** : après un échec, `OpenScopes` garde les portées dont DISM montre encore l'image montée ; la construction compte
  alors comme interrompue (`BuildJournals.IsInterrupted`). Une image montée au même endroit depuis un autre fichier n'est jamais touchée.
- **Linux** : la session (boucles, montages) meurt avec le programme ; ses étapes sont refaites depuis la source.
- **Processus** : une commande en cours et ce qu'elle a lancé meurent avec NTLike (`ChildProcesses`, un objet « job » de Windows par
  commande), sinon DISM écrirait encore dans l'image pendant la reprise. Ce qu'une commande finie laisse en marche n'est plus rattaché :
  `wimserv.exe`, lancé par `dism /Mount-Image`, sert les fichiers de l'image montée. Sans lui, DISM la dit « Needs Remount ».
- **Rapport** (`BuildReport.From`) : fait des lignes des étapes. Trois façons d'en donner : `IHostedActionContext.Contribute`, une ligne
  `##ntlike report {json}` sur la sortie d'un script, ou `PlanStep.Report` pour ce que le planificateur sait déjà. Les scripts de
  `Templates/Components` passent par `Write-NtlReport`, muet dans un script exporté. Sans rien de tout cela, `StepReport` donne le titre
  de l'étape.
- **Comptes** : un chemin sous `Users` ou `home` perd le nom du compte dans le rapport (`BuildReport.Anonymous`) ; le journal le garde.

- **Étape choisie** (`BuildJournal.StartingAt`, pour `StartAtStepId`) : la même construction continue dans son journal. Les étapes d'avant
  gardent leur état, leurs lignes et leur empreinte ; une étape en échec qui n'est pas refaite laisse la construction « terminée avec des
  erreurs ». Seules celles d'une image jamais enregistrée comptent comme non faites. `BuildJournal.ReplacedBefore` nomme la source et les
  fichiers que ces étapes ont lus et qui ont été remplacés depuis : la commande refuse, la fenêtre demande. Continuée quand même, la
  construction garde au journal l'état du fichier qui a servi.

Limites : une construction dont le preset n'était pas enregistré ne se reprend que si le même
preset est ouvert.
