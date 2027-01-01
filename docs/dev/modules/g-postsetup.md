# Module G — Post-installation

Ce module prépare tout ce qui s'exécute **sur le poste déployé**, après l'installation de Windows : installateurs copiés
dans l'image, scripts PowerShell générés, extraits contribués par les autres modules (domaine, déploiement…), lanceurs
(SetupComplete.cmd, FirstLogonCommands, RunOnce, Active Setup, tâche planifiée de report), nettoyage des secrets et
redémarrage. Il ne fait rien sur l'ordinateur de construction en dehors des étapes du plan (copie, écriture, registre
hors ligne).

Fichiers possédés : `src/Ntlike.Core/PostSetup/**`, `src/Ntlike.Core/Templates/PostSetup/**`,
`src/Ntlike.Core/Catalog/Data/software.json`, `tests/Ntlike.Core.Tests/PostSetup/**` et ce document. Ajouts compatibles
dans `src/Ntlike.Core/Presets/PostSetupOptions.cs` (voir « Preset »).

## 1. Vue d'ensemble

```
Construction (planificateur pur)                Poste déployé
--------------------------------                ------------------------------------------------------------
PostSetupPlanner.Apply(context)                 Déclencheur choisi (SYSTEM, § 2) : SetupComplete.cmd ou Launch.cmd
  ├─ copie des installateurs locaux               └─ PostSetup.ps1 (Windows PowerShell 4.0+)
  ├─ écriture des scripts générés                      ├─ SetupComplete.oem.cmd (script d'origine, cmd.exe distinct)
  ├─ fichiers sensibles (dossier Secrets)              ├─ extraits, logiciels, scripts, nettoyage, redémarrage
  ├─ SetupComplete.cmd (+ script d'origine)                 └─ tâche planifiée \NTLike\PostSetupDeferred si besoin
  ├─ ruche SYSTEM hors ligne : déclencheurs
  ├─ ruche SOFTWARE hors ligne :                Première ouverture de session
  │    Active Setup, RunOnce                      └─ FirstLogonCommands (ordre 1000) et/ou RunOnce → FirstLogon.ps1
  └─ contribution FirstLogonCommands            Chaque utilisateur (Active Setup, avant le bureau) → UserFirstLogon.ps1
     (module Unattend)                          Démarrage / ouverture de session / toutes les heures → Deferred.ps1
```

### Fichiers dans l'image

| Chemin (relatif à la racine de l'image) | Rôle | Encodage |
|---|---|---|
| `Windows\Setup\Scripts\SetupComplete.cmd` | Lanceur exécuté par Setup (SYSTEM). Marqueur `rem NTLIKE-SETUPCOMPLETE` en deuxième ligne, après `@echo off`. | ASCII, CRLF |
| `Windows\Setup\Scripts\SetupComplete.oem.cmd` | SetupComplete.cmd préexistant (OEM, MDT…) renommé à la construction. | inchangé |
| `Windows\Setup\NTLike\Scripts\Launch.cmd` | Point d'entrée des autres déclencheurs (registre, passe specialize, service, tâche) ; termine toujours par le code 0. | ASCII, CRLF |
| `Windows\Setup\NTLike\Scripts\Launch.xml` | Tâche `\NTLike\PostSetupLaunch`, créée par Launch.cmd au premier démarrage. | UTF-16 |
| `Windows\Setup\NTLike\Scripts\PostSetup.ps1` | Phase SetupComplete : extraits, logiciels, scripts, nettoyage, redémarrage. | UTF-8 avec BOM |
| `Windows\Setup\NTLike\Scripts\FirstLogon.ps1` | Phase FirstLogon (premier utilisateur). | UTF-8 avec BOM |
| `Windows\Setup\NTLike\Scripts\FirstLogonCommands.txt` | Commandes de première session du preset, une par ligne, que FirstLogon.ps1 lance ; supprimé à la fin de cette phase. | UTF-8 avec BOM |
| `Windows\Setup\NTLike\Scripts\UserFirstLogon.ps1` | Phase EveryUserFirstLogon (Active Setup, chaque utilisateur). | UTF-8 avec BOM |
| `Windows\Setup\NTLike\Scripts\Deferred.ps1` | Éléments reportés et suppression différée des fichiers de réponses. | UTF-8 avec BOM |
| `Windows\Setup\NTLike\Report\Report.ps1` | Rapport de l'ordinateur (`f-deployment.md`, § 3.5 bis) ; reste sur le poste. | UTF-8 avec BOM |
| `Windows\Setup\NTLike\Scripts\Custom\NN-nom.ps1/.cmd` | Scripts personnalisés du preset (y compris un script sensible des phases d'ouverture de session). | selon le script |
| `Windows\Setup\NTLike\Scripts\Secrets\…` | Scripts sensibles de la phase SetupComplete et extraits système sensibles (`Hook-NN-nom.ps1`, et leurs valeurs secrètes dans `Hook-NN-nom.ps1.secrets`, un texte en Base64 par ligne), accès SYSTEM et Administrateurs. | selon le fichier |
| `Windows\Setup\NTLike\Scripts\LogonSecrets\…` | Arguments secrets de la première ouverture de session, accès SYSTEM et Administrateurs, supprimés par FirstLogon.ps1. | UTF-8 |
| `Windows\Setup\NTLike\Scripts\UserHooks\…` | Extraits sensibles par utilisateur (lisibles par tous : `NTL-POST-021`). | UTF-8 avec BOM |
| `Windows\Setup\NTLike\Software\NN-nom\…` | Installateurs copiés (fichier seul ou dossier entier) ou récupérés à la construction (`embed`). | binaire |

Chaque script `.ps1` est **autonome** : configuration générée, tables des logiciels et scripts, puis la bibliothèque
(`Templates/PostSetup/Common.ps1`, `Window.ps1`, `Launch.ps1`, `Restart.ps1`, `Conditions.ps1`, `Software.ps1`, `Maintenance.ps1`, concaténés ; `Commands.ps1` en plus dans FirstLogon.ps1 quand le preset a des commandes de première session) et enfin la section
`# ----- Exécution -----`. Aucun module PowerShell n'est installé sur le poste.

### Sur le poste

| Chemin | Contenu |
|---|---|
| `LogDirectory` (défaut `C:\Windows\Logs\NTLike` ; `C:\Windows` et `C:\ProgramData` sont réécrits `%SystemRoot%` et `%ProgramData%`) | `SetupComplete.log`, `PostSetup.console.log` (SetupComplete.cmd) et `PostSetup.console-<déclencheur>.log` (Launch.cmd), `<Script>.log`, `<Script>.transcript-<horodatage>.log`, `<Script>.result.json`, `Launch.cmd.log` et `Launch.log` (attente de la tâche de lancement) |
| `LogDirectory\Report.json`, `Report.log` | Rapport de l'ordinateur et son journal |
| `%SystemRoot%\Setup\NTLike\Report\Report.state.json` | Ce que le dernier rapport a vu et où il a été déposé |
| `%LOCALAPPDATA%\NTLike` | Journaux de UserFirstLogon.ps1 (et de FirstLogon.ps1 s'il ne peut pas écrire dans `LogDirectory`), avancement et témoin de UserFirstLogon.ps1 |
| `%SystemRoot%\Setup\NTLike\State\Deferred.json` | État du report (tentatives, éléments, suppression des fichiers de réponses) |
| `%SystemRoot%\Setup\NTLike\State\PostSetup.done` | Phase système terminée, avec l'horodatage de la construction |
| `%SystemRoot%\Setup\NTLike\State\PostSetup.restart-owed` | Redémarrage demandé avant l'OOBE, à faire après elle |
| `%ProgramData%\NTLike\State\FirstLogon.done` | Témoin d'exécution de FirstLogon.ps1 |
| `%ProgramData%\NTLike\State\FirstLogon.commands` | Commandes de première session déjà lancées : horodatage de la construction et numéro |
| `%SystemRoot%\Setup\NTLike\State\PostSetup.resume.json`, `%ProgramData%\NTLike\State\FirstLogon.resume.json` | Avancement d'une phase interrompue par un redémarrage (§ 3) |

`<Script>.result.json` résume l'exécution : `script`, `preset`, `build`, `context`, `computer`, `user`, `started`,
`ended`, `exitCode`, `aborted`, `rebootRequested`, `rebootReasons` et la liste `steps` (`name`, `status` =
Succeeded/Failed/Skipped/Deferred, `message`, `seconds`). Codes de sortie des scripts : 0 = succès, 1 = au moins un échec
toléré, 2 = arrêt après un échec bloquant, 3 = erreur fatale.

## 2. Phases et lanceurs

| Phase (`PostSetupPhase`) | Script | Compte | Lanceur |
|---|---|---|---|
| `SetupComplete` | PostSetup.ps1 | SYSTEM | selon `postSetup.launch` (ci-dessous) |
| `FirstLogon` | FirstLogon.ps1 | premier utilisateur | valeur `RunOnce` HKLM `!NTLikeFirstLogon` et commande `FirstLogonCommands` (ordre 1000), puis tâche `\NTLike\FirstLogonResume` |
| `EveryUserFirstLogon` | UserFirstLogon.ps1 | chaque utilisateur, sans élévation | Active Setup |
| (report) | Deferred.ps1 | SYSTEM | tâche planifiée `\NTLike\PostSetupDeferred` |

### Déclencheurs de la phase système (`PostSetupTriggers`, `Launch.ps1`)

« SetupComplete.cmd […] is disabled when using OEM product keys, except on Enterprise editions and Windows Server operating
systems » ([Microsoft](https://learn.microsoft.com/windows-hardware/manufacture/desktop/add-a-custom-script-to-windows-setup)) ;
`setupact.log` le dit alors : « Client OS edition and OEM license detected and no enterprise edition detected, will not run
SetupComplete.cmd » ([Microsoft](https://learn.microsoft.com/troubleshoot/mem/configmgr/os-deployment-task-sequence-not-continue)).
Le même PostSetup.ps1 peut donc partir d'ailleurs ; son paramètre `-Trigger` et le journal disent d'où.

| `postSetup.launch` | Mécanismes, dans l'ordre où Windows les atteint |
|---|---|
| `automatic` (défaut) | `SetupComplete.cmd`, `FirstBoot\PostOobe`, tâche au démarrage |
| `setupComplete` | `SetupComplete.cmd` seul (`NTL-POST-033` si Windows l'ignore pour l'édition) |
| `afterOobe` | `FirstBoot\PostOobe`, tâche au démarrage |
| `beforeOobe` | passe specialize (fichier de réponses de NTLike), `FirstBoot\PreOobe`, tâche au démarrage |
| `firstLogon` | tâche au démarrage, qui attend la session d'une personne |

- **`HKLM\SYSTEM\Setup\FirstBoot\PostOobe`** : Windows exécute les valeurs de cette clé après l'OOBE, au moment de SetupComplete.cmd, quelle
  que soit la clé de produit. Rapide, mais non documenté par Microsoft : jamais seul.
- **Tâche `\NTLike\PostSetupLaunch`** : SYSTEM, au démarrage, sans limite de durée. Elle garantit le résultat. Le service `NTLikeLaunch`
  (démarrage automatique, dépend de `Schedule`), écrit dans la ruche SYSTEM hors ligne, crée la tâche au premier démarrage avec
  `schtasks /create /xml`, puis efface sa propre clé. Si la tâche ne se crée pas, le service lance lui-même l'attente et reste
  pour le démarrage suivant. Le service ne répond pas au gestionnaire de services : un événement 7000 ou 7009 peut paraître
  une fois dans le journal Système.
- **Attente** (`Wait-NtlikeSetupEnd`, toutes les 5 s) : `SystemSetupInProgress` et `OOBEInProgress` à 0, `ImageState` absent ou
  `IMAGE_STATE_COMPLETE`, plus de `windeploy.exe` (il exécute SetupComplete.cmd), deux fois de suite. Personne devant l'OOBE : elle
  dure sans limite. Une session ouverte par une personne depuis dix minutes, sur place ou à distance (`WTSEnumerateSessions`), la termine avec un avertissement. En mode audit,
  elle attend le démarrage suivant.
- **Une seule exécution** : verrou `NTLike-PostSetup`, puis retrait des autres déclencheurs dès que la reprise (§ 3) est armée, puis
  témoin `State\PostSetup.done`. Une tâche ou une valeur qui survit ne trouve rien à faire et s'efface ; si PostSetup.ps1 n'existe
  plus, Launch.cmd retire tout. Chaque déclencheur écrit la sortie de PowerShell dans son propre journal : cmd.exe saute une commande dont
  un autre cmd.exe tient le journal ouvert, sans changer `ERRORLEVEL`, et la tâche garde le sien pendant toute l'attente. Quand
  `PostOobe` ou SetupComplete.cmd s'arrête à un redémarrage intermédiaire, la tâche voit la fin de l'installation avant qu'il ait lieu :
  elle laisse la suite à la reprise, avec les secrets qui restent (`Triggers_BeforeTheRestartOfAnother_LeaveTheRestAndItsSecrets`).
- **Avant l'OOBE**, un redémarrage arrêterait l'installation de Windows : il est noté dans `PostSetup.restart-owed` et la tâche le fait
  ensuite, sauf si Windows a redémarré entre-temps : la clé volatile `HKLM\SOFTWARE\NTLikeRestartOwed` a alors disparu (l'horloge est corrigée
  pendant l'OOBE et les durées de fonctionnement de deux démarrages ne se comparent pas). Les fichiers de réponses ne sont pas touchés avant la fin de l'installation.
- Une construction efface d'abord les déclencheurs d'une construction précédente de la même image, et rend son
  SetupComplete.cmd d'origine si le choix ne s'en sert pas.

| Mécanisme étudié | Retenu | Pourquoi |
|---|---|---|
| Valeur de `Setup\FirstBoot\PostOobe` | en premier | Quelle que soit la clé ; NTLite s'en sert depuis novembre 2023 ([forum](https://www.ntlite.com/community/threads/how-does-ntlite-fake-setupcomplete-cmd-with-an-oem-key.3985)). Ni documenté, ni garanti après `sysprep /generalize`. |
| Service dans la ruche SYSTEM hors ligne, qui crée une tâche | en garantie | Services et tâches sont documentés ; un service automatique démarre dès la passe specialize (l'agent FOG le fait). Sans fichier de réponses, avec ou sans sysprep. |
| `RunSynchronous` de la passe specialize qui crée la tâche | non, sauf « Avant l'OOBE » | Demande un fichier de réponses de NTLike dans l'image ou donné par WDS ou Sysprep. |
| Tâche écrite dans l'image (fichier et `TaskCache`) | non | Aucune source ne confirme les valeurs `Hash`, `SD` et `Index` attendues par Windows. |
| `HKLM\SYSTEM\Setup!CmdLine` et `SetupType` | non | Sert à la mini-installation elle-même : la remplacer l'empêcherait ; aucune documentation. |

**SetupComplete.cmd** (`SetupCompleteCmdGenerator`) : ASCII pur et CRLF ; `powershell.exe -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File …`
(`-File` en dernier ; `Sysnative` si le lanceur tourne en 32 bits). Chaque ligne journalisée place la redirection
**en tête** (`>>"%NTL_LOG%" echo …`) : un code de sortie d'un seul chiffre collé à `>>` serait sinon lu comme un numéro de
handle. Le fichier se termine toujours par `exit /b 0` (Windows ignore ce code). Si le dossier des journaux ne peut pas être
créé, `%SystemRoot%\Temp` est utilisé.

**Lancement de FirstLogon.ps1** :
- la valeur RunOnce de la machine est toujours écrite dans l'image. Windows ne la traite qu'à l'ouverture de session d'un
  administrateur ; en mode audit, c'est celle du compte Administrateur ;
- la commande `FirstLogonCommands` s'y ajoute (`context.Contributions.FirstLogonCommands`, ordre 1000, après celles du preset s'il y en a)
  quand le fichier de réponses est *généré* (`Unattend.Enabled` sans `CustomAnswerFile`) et intégré (`EmbedInImage`) ou écrit sur
  le support (`WriteToMedia` avec une source ISO/support) : `PostSetupAnalyzer.IsLaunchedByAnswerFile`. `NTL-POST-020` signale
  les postes où RunOnce est seul : fichier absent ou personnalisé, ou écrit sur le support seulement alors que FOG, WDS ou le
  déploiement réseau applique l'image sans lui ;
- **le script lancé par Windows ne fait pas le travail** : il arme la reprise, démarre sa tâche `\NTLike\FirstLogonResume`
  (`Start-NtlikeResumeTask`), attend que celle-ci tienne le verrou (30 s, trois essais) et rend la main. Windows exécute les valeurs
  RunOnce l'une après l'autre, dans un ordre non garanti, et n'exécute plus les suivantes si l'ordinateur redémarre pendant
  l'une d'elles. Sans élévation, ou si la tâche ne démarre pas, il confie la phase à un processus sans fenêtre ; si Windows le refuse aussi,
  elle s'exécute dans ce premier script ;
- le verrou `NTLike-FirstLogon`, l'avancement et le témoin `FirstLogon.done` garantissent une seule exécution, quel que soit
  le nombre de lancements.

**Commandes de première session du preset** (`unattend.firstLogonCommands`, `Commands.ps1`) : dans trois des quatre installations réelles de
décembre 2026 et janvier 2027, la phase système a redémarré l'ordinateur pendant la première session avant que Windows ne lance ces commandes.
À la session suivante, Windows a relancé la valeur RunOnce de NTLike, mais aucune commande du fichier de réponses.
- FirstLogon.ps1 les lance donc lui-même, juste après l'attente de la phase système, avant le réseau et les logiciels. Chacune est une étape :
  une coupure la fait recommencer une fois, un redémarrage qu'elle demande la termine.
- `PostSetupAnalyzer.FirstLogonCommands` en décide : il faut un fichier de réponses de NTLike dans l'image ou sur son support, et aucune
  édition plus ancienne que Windows 8.1. Ce choix vaut pour toute la construction (`PlanContributions.RunsFirstLogonCommands`) : aucun de ses
  fichiers de réponses ne contient alors ces commandes. Une image déployée sans lui les lance aussi, par la valeur RunOnce.
- Elles restent dans le fichier de réponses qui sert sans cette image (`BuildRequest.StandaloneAnswerFiles` : fichier enregistré depuis la page,
  `unattend generate`, client WDS, sysprep du kit de capture). Seul ce cas garde l'avertissement `NTL-POST-049`, quand une construction n'a
  pas de fichier à elle. Une commande que FirstLogon.ps1 retrouve dans un fichier de réponses de l'ordinateur est laissée à Windows.
- Le lancement est celui de Windows : `CreateProcess` reçoit la ligne entière, dans une console à elle, avec les droits de la session. Son code de
  sortie est seulement noté. Au bout de 60 minutes, la suite commence sans l'arrêter. Après `shutdown`, `logoff` ou `Restart-Computer`, la
  suivante attend l'arrêt au lieu de commencer pour être coupée.
- Chaque commande est notée juste avant son lancement dans `FirstLogon.commands` : une phase refaite ne la relance pas, et son échec ne fait pas
  refaire la phase.
- Les lignes peuvent contenir un mot de passe. Elles ne sont que dans `FirstLogonCommands.txt`, jamais dans le script, un journal ou le rapport,
  et aucune cmdlet ne les reçoit (événement 4103). Le fichier est supprimé à la fin de la phase ; un premier utilisateur sans élévation ne le
  peut pas : Deferred.ps1 le fait.
- En mode audit, elles sont ignorées, comme par Windows, et perdues si l'image n'est pas capturée avec le kit, dont le fichier de sysprep les contient.

**Sans fenêtre** (`Window.ps1`) : quand Windows Terminal est le terminal par défaut (Windows 11), `-WindowStyle Hidden` réduit la fenêtre au
lieu de la masquer, et elle reste dans la barre des tâches aussi longtemps que le script (vu le 31 décembre 2026 avec les lecteurs réseau).
Un script lancé par l'Explorateur ou par une tâche dans la session se relance donc avec `CreateNoWindow` et `-NoWindow`, puis s'arrête :
`FirstLogon.ps1 -Resume`, `UserFirstLogon.ps1 -Resume` et `Network\Drives.ps1`. Si le processus est refusé, le travail se fait dans la
fenêtre. La tâche est alors finie dès le relais : ce n'est plus son réglage « une seule instance » mais le verrou du script qui écarte un
second lancement. Ne se relancent pas : les scripts de SYSTEM, qui n'ont pas de fenêtre ; Active Setup, qui attend la fin du sien avant
d'ouvrir le bureau ; FirstLogon.ps1 tant que sa reprise n'est pas armée, car une coupure entre les deux processus perdrait la phase.

**Active Setup** (`ActiveSetupRegistration`) : composant `HKLM\SOFTWARE\Microsoft\Active Setup\Installed Components\{GUID}`
avec `(Default)`, `Version`, `StubPath` (REG_EXPAND_SZ) et `IsInstalled` = 1. Le GUID est un UUID version 5 (SHA-1) du nom
de preset normalisé (NFC, majuscules) dans l'espace `da8a2fee-407b-4e4d-8fe8-935099494628` : il est stable d'une
construction à l'autre. `Version` = `yyyy,MMdd,HHmm,0` (UTC) de l'horodatage de construction : chaque construction est plus
récente, et un profil qui a déjà exécuté une version précédente (profil itinérant, par exemple) l'exécute de nouveau.
UserFirstLogon.ps1 écrit en plus son propre témoin
`%LOCALAPPDATA%\NTLike\UserFirstLogon-<horodatage>.done`, à la fin de la phase : tant qu'il manque, elle reprend (§ 3).

**Tâche planifiée de report** (`Maintenance.ps1`) : créée par PostSetup.ps1 seulement si nécessaire, en SYSTEM (nom du compte
traduit depuis le SID `S-1-5-18`, niveau d'exécution le plus élevé), déclencheurs au démarrage (+2 min), à l'ouverture
de session (+5 min) et toutes les heures pendant trois jours (à partir de 30 min après sa création), durée maximale 2 h,
une seule instance, exécution rattrapée si une échéance a été manquée. FirstLogon.ps1 la démarre aussi en terminant, une fois son
verrou rendu (`Start-NtlikeDeferredTask`). Elle reprend :
- les logiciels réseau de la phase SetupComplete (winget, Chocolatey, téléchargements) reportés parce que le réseau
  restait indisponible après l'attente, ou, pour winget, parce qu'App Installer était absent ou pas encore enregistré ou
  qu'une erreur temporaire persistait : au plus `PostSetupPlanner.DeferredMaxAttempts` (12) exécutions, puis abandon
  journalisé ;
- la suppression des copies du fichier de réponses (§ 5), sans limite de tentatives.

Elle se supprime elle-même quand il ne reste rien à faire, puis supprime Deferred.ps1 (si `DeletePayloadWhenDone`).

La tâche `\NTLike\LocalAdministrators` (`Register-NtlikeAdministratorRetry`) ajoute après le redémarrage les administrateurs locaux
que le domaine ne résolvait pas encore juste après la jonction (docs/dev/modules/c-unattend-domain.md, § 4.4).

## 3. Déroulement de PostSetup.ps1

0. SetupComplete.cmd d'origine de l'image, s'il y en avait un (`SetupComplete.oem.cmd`) : une seule fois, dans un `cmd.exe /d /c`
   distinct (un `exit` sans `/b` ne peut pas arrêter NTLike), code de sortie seulement journalisé ;
1. extraits « début » (`PostSetupHookStage.Early`) ;
2. attente du réseau (90 s au plus dès qu'une attente de la phase a été vaine, reprises comprises, et comptée sans l'horloge, souvent
   remise à l'heure à l'arrivée du réseau ; `Wait-NtlikeNetwork`, si `WaitForNetwork` et qu'un logiciel de la phase en dépend ou qu'un extrait
   d'une étape ultérieure existe ; les hôtes testés sont ceux des logiciels : `cdn.winget.microsoft.com`, l'hôte du script
   Chocolatey, les hôtes des URL) ;
3. extraits « avant les logiciels » ;
4. logiciels de la phase, par `Order` puis ordre de la liste ;
5. scripts personnalisés de la phase ;
6. extraits « après les logiciels » ;
7. extraits « fin » ;
8. nettoyage (toujours exécuté) : copies du fichier de réponses (`CleanupAnswerFiles`, § 5), puis, avec
   `DeletePayloadWhenDone`, installateurs (conservés après un arrêt bloquant, pour diagnostic, et tant qu'ils sont
   reportés), secrets et scripts personnalisés, puis l'avancement et PostSetup.ps1, seul fichier qu'une coupure peut
   laisser ; un bloc `finally` supprime le dossier `Secrets` dans tous les cas ;
9. redémarrage (toujours évalué) : `shutdown.exe /r /t 30` si `RebootWhenDone` ou si une étape l'a demandé
   (`Request-NtlikeReboot`, codes 3010/1641). Seul PostSetup.ps1 redémarre ; FirstLogon.ps1, UserFirstLogon.ps1 et
   Deferred.ps1 se contentent de journaliser qu'un redémarrage est nécessaire.

### Redémarrages intermédiaires (`Restart.ps1`)

`restartAfter` d'un logiciel ou d'un script : `atEnd` (défaut : un code 3010 ou 1641 redémarre à la fin de la phase),
`whenRequested` (redémarrage aussitôt si l'élément le demande) ou `always` (s'il réussit). Un seul mécanisme, pour les trois phases ;
celle de chaque utilisateur reprend sans jamais redémarrer l'ordinateur :

1. la reprise est armée au début de la phase, même sans `restartAfter` : une coupure de courant ou un redémarrage imprévu
   n'arrête pas la suite. L'avancement (étapes terminées et leur résultat, étape en cours, nombre de redémarrages) est écrit
   dans `<Script>.resume.json` avant et après chaque étape ;
2. après l'élément, les étapes suivantes, le nettoyage et le redémarrage final sont laissés au passage suivant ;
   `shutdown /r /t 30` laisse SetupComplete.cmd se terminer ;
3. le script est relancé avec `-Resume` par la tâche `\NTLike\PostSetupResume` (SYSTEM, au démarrage), par
   `\NTLike\FirstLogonResume` (ouverture de session du même utilisateur, élevée), ou par la valeur `Run`
   `NTLikeFirstLogonResume` de cet utilisateur s'il n'est pas administrateur (`RunOnce` n'est pas toujours lu pour un
   utilisateur standard, KB 2021405, et ne sert qu'une fois). Il continue dans le même journal et le même `result.json`.

- Une étape coupée recommence une fois si c'est une étape de NTLike (`-Replay`), si Windows a constaté un arrêt brutal
  (`Test-NtlikePowerLost` : événement 41 de `Kernel-Power` depuis le début de l'étape, ou au dernier démarrage, car Windows le date
  avant que l'horloge soit remise à l'heure : pile vide, machine virtuelle dont l'hôte est dans un autre fuseau), ou si le
  redémarrage vient d'ailleurs (`Test-NtlikeOtherRestart`) : le premier événement 1074
  depuis le début de l'étape nomme un programme de Windows (mise à jour installée pendant l'OOBE, menu Démarrer…) ou porte un
  commentaire du client FOG. Les programmes de Windows dont se servent les installateurs pour redémarrer (`shutdown`, `msiexec`,
  `powershell`…) ne comptent pas. Un installateur qui redémarre lui-même le poste n'est pas rejoué : son résultat vient de sa
  détection ; sans détection, il est supposé acquis si un redémarrage était prévu, sinon noté en échec.
- `maximumRestarts` (10) borne chaque phase, redémarrages non prévus compris ; au-delà, la suite continue et le redémarrage a lieu
  à la fin. Si la reprise ne peut pas être armée, la suite continue aussi sans redémarrer.
- Chaque script prend un verrou nommé sans attendre (`Enter-NtlikeMutex`) : une seconde exécution, reprise comprise, quitte
  aussitôt sans toucher au résultat, aux secrets ni à l'ouverture de session automatique. Pendant les 30 s d'un redémarrage
  intermédiaire, une exécution relancée quitte aussi (`Test-NtlikeRestarting`) : la clé volatile
  `SOFTWARE\NTLikeRestarting<script>` (HKLM, ou HKCU sans élévation) existe tant que l'ordinateur n'a pas redémarré, quelle que soit
  l'horloge ; après deux minutes de fonctionnement (`Uptime` de l'avancement), le redémarrage a été annulé et la suite reprend. Deferred.ps1 ne fait rien tant que la phase SetupComplete n'est pas terminée.
- FirstLogon.ps1 attend la fin d'une phase SetupComplete en cours ou interrompue, tant que son avancement existe ou que son
  verrou `NTLike-PostSetup` est tenu (240 min au plus, 15 min si elle ne tourne plus). Si la session s'ouvre pendant les 30 s du
  redémarrage final (`Test-NtlikeFinalRestartPending`), il ne commence rien et reprend à l'ouverture de session suivante du même
  utilisateur. L'horloge peut être remise à l'heure entre-temps : l'attente de la phase est comptée en tours de dix secondes, celle du
  redémarrage avec la clé volatile `HKLM\SOFTWARE\NTLikeFinalRestart`, que Windows perd en redémarrant ; elle garde la durée de fonctionnement
  du moment où il a été programmé : après deux minutes, il a été annulé. Le rapport de l'ordinateur et l'essai dans une machine virtuelle
  la lisent aussi ; le témoin `State\PostSetup.restart` ne leur sert que sans elle, dix minutes au plus. Les commandes que Windows lance depuis un
  fichier de réponses n'ont pas cette protection (`NTL-POST-049`) ; celles que FirstLogon.ps1 lance l'ont.
- L'ouverture de session automatique dure jusqu'à la fin de la phase FirstLogon (`Protect-NtlikeAutoLogon`, au début de chaque
  passage des deux scripts et avant chaque redémarrage) : le nombre à rendre (`logonCount` du preset moins la première
  ouverture ; à défaut, ce qui reste au premier passage de FirstLogon.ps1) attend dans la valeur `NTLikeAutoLogonCount` de la clé
  Winlogon, et `AutoLogonCount` garde trois unités d'avance. Avant un redémarrage, `DefaultDomainName` prend le nom que le poste
  va porter ; après la jonction, les valeurs que Windows aurait changées sont remises (`Restore-NtlikeAutoLogon`). À la fin,
  `Unprotect-NtlikeAutoLogon` rend le nombre et, s'il est nul, efface le mot de passe du registre. Une ouverture automatique sans
  nombre, ou choisie entre-temps par un script pour un autre compte, n'est pas touchée. Limites : un utilisateur standard ne peut
  rien écrire dans cette clé (`NTL-POST-131`), une jonction faite plus tard par le client FOG n'est pas suivie, et une coupure de
  courant avant le premier passage de FirstLogon.ps1 consomme une ouverture.
- La phase de chaque utilisateur ne redémarre pas : l'élément est exécuté, le redémarrage seulement journalisé. Elle reprend comme les
  autres si la session se ferme avant la fin (premier poste d'essai, 31 décembre 2026 : la phase système a redémarré l'ordinateur pendant que ce
  script l'attendait, et rien ne l'a relancé) :
  - l'avancement est à côté du témoin, dans le profil : chaque compte a le sien ;
  - la reprise est toujours la valeur `NTLikeUserFirstLogonResume` de la clé `Run` du compte, même élevé : une tâche demanderait des droits que
    les autres comptes n'ont pas. Active Setup peut relancer le script de son côté : le premier qui prend le verrou travaille, l'autre quitte ;
  - le témoin est écrit avant que l'avancement et la valeur `Run` soient effacés. Un lancement qui le trouve retire ce qui reste et quitte, sans
    toucher au résultat, que lit le rapport de l'ordinateur ; une coupure juste après l'effacement de l'avancement laisse la phase finie mais
    sans résultat ;
  - une étape coupée recommence une fois dès que la fermeture de la session ne vient pas d'elle : aucun événement 1074 (déconnexion, coupure),
    redémarrage de NTLike, ou demandé par un autre compte.

### Coupures

Moment de la coupure (courant, redémarrage forcé), et ce que fait le démarrage suivant. Chaque ligne est un test de
`PostSetupLaunchTests`, sauf mention contraire.

| Coupure | Ensuite | Test |
|---|---|---|
| Pendant l'attente de la fin de l'installation | La tâche attend de nouveau. | `PowerCut_…` (attente) |
| Avant que la reprise soit armée | La tâche de lancement relance la phase depuis le début ; rien n'avait commencé. | `PowerCut_…` (avant-reprise) |
| Reprise armée, déclencheurs pas encore retirés | Reprise et tâche partent ensemble : le verrou en garde une, l'autre s'efface. | `PowerCut_…` (reprise-armee) |
| Pendant une étape | Elle recommence une fois si la coupure est constatée ; sinon la détection décide. | `PostSetupExecutionTests.PowerCut_StartsTheStepAgainOnceAndFinishesThePhase`, `PostSetupLibraryTests.PowerCut_IsRecognizedWhateverTheClockSaysAtStartup` |
| Entre deux étapes | La suite, sans refaire ce qui est fini. | `PowerCut_…` (entre-etapes) |
| Pendant l'écriture de l'avancement, ou juste après | La reprise suit le nouveau s'il est entier sur le disque, même quand la coupure a annulé son renommage, sinon le précédent ; au tout premier, la phase part du début. | `PostSetupScriptTests.Progress_IsOnTheDiskBeforeItReplacesThePreviousOne`, `PostSetupExecutionTests.PowerCut_JustAfterARecordKeepsTheNewestWholeOne`, `PowerCut_WhileTheProgressIsReplacedLosesNothing`, `PowerCut_DuringTheFirstRecordStartsFromTheBeginning` |
| Phase finie, avancement pas encore effacé | La reprise ne trouve que la fin à faire. | `PowerCut_…` (fin-notee) |
| Tâche de reprise retirée, nettoyage à faire | Le témoin empêche une nouvelle exécution. | `PowerCut_…` (tache-retiree) |
| Pendant la suppression des fichiers | Le reste part au démarrage suivant. | `PowerCut_…` (nettoyage) |
| Pendant la suppression des fichiers, après un échec bloquant | Les étapes ignorées ne sont pas exécutées ; ni leurs scripts, ni leurs secrets ne restent. | `PowerCut_AfterABlockingFailureStillIgnoresTheNextSteps`, `PowerCut_AtTheEndLeavesNoSecretOfTheIgnoredSteps` |
| Avant l'OOBE, redémarrage dû | Un redémarrage de Windows en tient lieu, sinon la tâche le fait après l'OOBE. | `BeforeOobe_RestartWaitsForTheEndOfTheInstallation` |
| Pendant la première session | Elle reprend à l'ouverture suivante, puis l'ouverture automatique se referme et son mot de passe est effacé. | `PowerCut_DuringTheFirstSessionResumesAndClosesTheAutomaticLogon` |
| Pendant la phase d'un utilisateur, ou sa session fermée | Elle reprend à son ouverture de session suivante, que ce soit par la clé `Run`, par Active Setup ou par les deux ; rien ne reste dans `Run`. | `UserPhaseResumeTests` |
| Entre deux étapes qui ont un secret | Seuls restent les secrets des étapes à faire ; plus aucun après la reprise. | `PostSetupSecretsTests.InterruptedPhase_LeavesNoSecretOnceResumed` |

Chaque élément est une étape `Invoke-NtlikeStep` (try/catch propre, journal, état dans `result.json`). Un élément
`ContinueOnError = false` est **bloquant** : après son échec, les étapes suivantes sont ignorées (`Skipped`), même après une
reprise, sauf celles marquées `-Always` (nettoyage, redémarrage). Les extraits sont triés par étape, `Order`, puis ordre de contribution ;
leur code est inclus tel quel (here-string) ou en base64 s'il contient la fin de here-string, puis compilé à l'exécution :
une erreur de syntaxe n'échoue que cet extrait.

Une étape échoue si son code lève une exception, si une applet échoue (`$ErrorActionPreference = 'Stop'`) ou par le code de sortie que le
preset contrôle, jamais parce qu'un programme écrit sur sa sortie d'erreur. Sous Windows PowerShell 5.1, avec `Stop`, une ligne de ce flux
devient une exception dès qu'il est redirigé : `Invoke-NtlikeStepBlock` ne le redirige pas (PowerShell excepte une commande nommée
`Out-Default`), et donne plutôt au processus, le temps de l'étape, un autre fichier comme sortie d'erreur (`SetStdHandle`), dont la fin est
recopiée dans le journal après l'étape (« Sortie d'erreur (fin) », sans avertissement) ; pour une étape sensible, `NUL`. Un script qui écrit lui-même `programme 2>&1` garde la règle de PowerShell 5.1.

### Conditions et détection (`Conditions.ps1`)

`conditions` est évalué sur le poste ; un élément dont une condition n'est pas remplie est `Skipped` et la raison journalisée. Les
critères renseignés doivent tous être remplis ; dans un critère, une valeur suffit. Les motifs acceptent `*` et `?`, sans
tenir compte de la casse.

| Condition | Lue dans |
|---|---|
| `architectures` | architecture du système |
| `editions`, `minimumBuild`, `maximumBuild` | `EditionID` et `CurrentBuildNumber` |
| `manufacturers` | `Win32_ComputerSystem.Manufacturer` |
| `models` | `Model`, `SystemFamily`, `SystemSKUNumber`, `Win32_ComputerSystemProduct` `Version` (nom commercial Lenovo) et `Name` |
| `computerKinds` | fabricant et modèles connus des machines virtuelles, puis `Win32_SystemEnclosure.ChassisTypes` |
| `computerNames` | nom que l'ordinateur aura après son redémarrage (`Control\ComputerName\ComputerName`) : un renommage en attente compte déjà |

`detection` d'un logiciel est évalué avant l'installation (présent = `Skipped`) et après (absent = échec) :

| `kind` | Présent si |
|---|---|
| `msi` | le code de produit est inscrit (vues 64 et 32 bits, machine et utilisateur), avec `minimumVersion` s'il y en a une |
| `file` | le fichier ou dossier `path` existe (variables d'environnement développées) ; `minimumVersion` compare la version du fichier |
| `registry` | la clé `registryKey` existe, puis `valueName`, sa donnée `valueData` ou une version au moins égale à `minimumVersion` ; `registryView` = 64 ou 32 bits |
| `script` | le script PowerShell termine avec le code 0 et une sortie dont la dernière ligne n'est pas `False` |

Après une installation qui demande un redémarrage immédiat, la détection a lieu avant ce redémarrage :
un logiciel qui n'apparaît qu'après lui est noté en échec.

### Contrat des extraits (`PostSetupHook`)

Un extrait dispose de `$NtlikeRoot`, `$NtlikeLogDir`, `Write-NtlikeLog -Message … [-Level Info|Warning|Error]`,
`Wait-NtlikeNetwork [-TimeoutSeconds n] [-HostName …]` (renvoie `$true`/`$false`), `Invoke-NtlikeProcess -FilePath …
[-ArgumentList …] [-SuccessExitCodes …] [-TimeoutMinutes n] [-WorkingDirectory …] [-NoThrow] [-SensitiveArguments]`
(renvoie le code de sortie ; par défaut codes 0, 3010, 1641 et délai de 30 min ; `-SensitiveArguments` ne journalise ni les
arguments ni la sortie du processus, ce qui est d'office le cas dans un extrait `ContainsSecret`) et
`Request-NtlikeReboot -Reason …` (noms dans `PayloadConventions`). Il s'exécute dans la portée de script de la
bibliothèque, y compris un extrait sensible écrit dans un fichier séparé (le fichier est lu puis compilé : `& fichier.ps1`
créerait une nouvelle portée et perdrait par exemple la demande de redémarrage). Il doit rester compatible
Windows PowerShell 4.0, celui de Windows Server 2012 R2 : ni `??`, `?.`, ternaire, `&&`/`||`, `-Parallel`, ni `::new()`, `class`,
`-NoNewline`, modules LocalAccounts et PnpDevice, `Get-ItemPropertyValue`… (`ScriptChecks.AssertPowerShell40`).

### Extraits du module Ajouts

`Templates/Additions/Hooks/*.ps1` : cartes réseau (-90), proxy (-80), certificats (10), Wi-Fi (20), stratégies de sécurité (30), tâches (40), lecteurs réseau (44, 45) et alimentation (60) au
stade `Early`, donc avant l'attente du réseau ; imprimantes au stade `BeforeSoftware`. Chacun vide son dossier de
`Setup\NTLike\Additions`. Conversion d'une évaluation de Windows Server : stade `Final`, ordre 900.

## 4. Logiciels

| `SoftwareKind` | Exécution sur le poste |
|---|---|
| `Msi` | `msiexec.exe /i "<fichier>" /qn /norestart /l*v "<LogDirectory>\msi-<clé>.log" ALLUSERS=1 <Arguments>` (`/p` pour un `.msp`, sans `ALLUSERS`). Un paquet qui ne fixe pas `ALLUSERS` ne s'installerait que pour le compte qui appelle `msiexec`, donc SYSTEM ; `ALLUSERS` ou `MSIINSTALLPERUSER` dans les arguments, une session sans élévation, ou un paquet fait pour un seul utilisateur dans la session du premier administrateur : rien n'est ajouté. Ce paquet (`MsiPackage`, `Test-NtlikeOneUserPackage`) n'a pas d'`ALLUSERS` dans sa table `Property`, et le bit 3 du « Word Count » de son résumé dit qu'il n'a pas besoin d'élévation ; avec `ALLUSERS=2`, il sert aussi à tous |
| `Exe` | `<fichier> <Arguments>`, lancé depuis son dossier (arguments silencieux attendus : `NTL-POST-007` sinon) |
| `Msix` | `Add-AppxProvisionedPackage -Online` en SYSTEM ou par un administrateur élevé (enregistré pour chaque utilisateur), sinon `Add-AppxPackage` pour l'utilisateur courant ; dépendances : autres paquets du dossier et sous-dossier `Dependencies` ; licence `*license*.xml` du dossier, sinon `-SkipLicense` |
| `Winget` | winget (voir ci-dessous) |
| `Chocolatey` | `choco install <id> --yes --no-progress [--version …]`, Chocolatey installé au besoin par `ChocolateyBootstrapUrl` (https) |
| `PowerShell` | Windows PowerShell 5.1 dans un processus distinct (`-File`) |
| `Command` | fichier `.cmd/.bat/.exe` suivi des arguments, ou `Arguments` seul comme ligne de commande `cmd.exe` |
| `Registry` | `reg.exe import "<fichier>" /reg:64` ou `/reg:32` (`registryView`). `HKEY_LOCAL_MACHINE` demande la phase SetupComplete, `HKEY_CURRENT_USER` une phase d'ouverture de session (`NTL-POST-043`) |

- Source : fichier local (copié dans `Software\NN-nom`, ou le dossier entier avec `CopyWholeFolder`) ou URL
  téléchargée sur le poste (`Invoke-WebRequest -UseBasicParsing`, TLS 1.2). `Sha256` est vérifié avant l'exécution.
  Toute requête web des scripts générés passe `-UseBasicParsing` : depuis les mises à jour de décembre 2025
  (CVE-2025-54100), `Invoke-WebRequest` demande sinon une confirmation sous Windows PowerShell 5.1. `-NonInteractive` n'est
  qu'une seconde protection.
  Les jetons `{media}`, `{preset}`, `{workspace}`… sont développés par `context.ExpandTokens` ; `{mount}` désigne l'image
  montée. Un chemin relatif est résolu depuis le dossier du preset (`Request.PresetDirectory`, sinon l'espace de travail).
- `SuccessExitCodes` (défaut 0, 3010, 1641) : 3010 et 1641 demandent un redémarrage ; pour Msi et Exe, 1618 (autre
  installation Windows Installer en cours) est réessayé. `TimeoutMinutes` arrête l'arborescence du processus au-delà du
  délai. Les scripts personnalisés acceptent les codes 0 et 3010 (redémarrage demandé).
- **winget en SYSTEM** : Microsoft ne prend pas en charge `winget.exe` sous le compte SYSTEM ; la voie prise en charge est
  le module `Microsoft.WinGet.Client` (`NTL-POST-010` indique la méthode retenue). Par défaut (méthode de terrain) :
  `winget.exe` du dossier `Program Files\WindowsApps\Microsoft.DesktopAppInstaller_*_<arch>__8wekyb3d8bbwe` de version la
  plus élevée (recherché à chaque appel), lancé depuis ce dossier avec `install --id … --exact --source winget --scope
  machine --silent --accept-package-agreements --accept-source-agreements --disable-interactivity` (`--scope user` dans le
  contexte de l'utilisateur, par l'alias d'exécution). Une portée donnée dans les arguments la remplace ; sans installateur
  pour cette portée (0x8A150010, manifeste qui ne la précise pas), la commande est relancée sans `--scope`. Avec
  `WingetUseClientModule`, le module est essayé d'abord
  (installé depuis PSGallery avec le fournisseur NuGet s'il manque, puis `Install-WinGetPackage`, sans les arguments
  supplémentaires), avec repli sur `winget.exe` ; ses paramètres `-AcceptPackageAgreements`/`-AcceptSourceAgreements`,
  absents des versions publiées jusqu'à la 1.30.320, ne sont passés que s'ils existent.
- Les codes de sortie winget sont classés (`Get-NtlikeWingetResult`) : succès, déjà présent, redémarrage, version plus
  récente installée, erreur temporaire (réessayée), report (winget pas prêt), échec. Avec une **version imposée**
  (`Version`), « déjà installé », « aucune mise à jour applicable » et « version plus récente installée » ne prouvent pas
  que la version demandée est là : l'élément échoue avec un message explicite.
- `workingDirectory` : dossier courant du processus, variables d'environnement comprises ; par défaut, le dossier du fichier ;
  un chemin relatif part de ce dossier.
- `secretArguments` : remplace `{secret}` dans les arguments, ou s'ajoute à la fin (§ 9).
- Les identifiants de la source `msstore`, inutilisables en SYSTEM, sont signalés (`NTL-POST-029`) ; winget n'est pas
  pris en charge sur Windows Server antérieur à 2025, sur Server Core ni sur Windows 10 antérieur à 1809 (`NTL-POST-036`).

### Récupération à la construction (`embed`, `PostSetup/Embedding`)

`DownloadSoftwareAction` (action hébergée de l'étape `postsetup.copy`) place le logiciel dans `<espace de travail>\Software\<nom>-<empreinte>`,
copié ensuite dans l'image comme un installateur local : le poste n'a plus besoin du réseau.

- **Adresse** : `FileDownloader` du module Téléchargement ; `sha256` est vérifiée si elle est connue, sinon l'empreinte obtenue est journalisée.
- **winget** : `winget download` sur l'ordinateur de construction, avec l'architecture de l'image puis celles qu'elle exécute. Le
  manifeste écrit à côté de chaque installateur donne ses arguments silencieux et ses codes de sortie, résumés dans
  `ntlike-package.json` ; le poste lance les dépendances puis l'installateur, sans winget. `--override` et `--custom` des arguments
  sont appliqués ; les autres options sont sans effet (`NTL-POST-048`).
- **Chocolatey** : non. Un `.nupkg` ne contient le plus souvent qu'un script qui télécharge l'installateur : l'embarquer ne
  rendrait pas le poste indépendant du réseau. Utilisez l'installateur de l'éditeur, winget, ou un dépôt interne.
- Une version ou une empreinte imposée est gardée d'une construction à l'autre ; sinon le contenu est repris une fois par construction.
- Ce qui est gardé est comparé à son empreinte à chaque construction, et récupéré de nouveau s'il est abîmé (`IsIntact`) ; un aperçu ne regarde que la
  présence et la taille (`IsComplete`).
- Un échec arrête la construction, sauf avec `continueOnError` : le poste revient alors au téléchargement ou à winget.

### Un logiciel seul (snapins de FOG)

`PostSetupAnalyzer.AnalyzeStandalone` et `PostSetupScriptGenerator.StandaloneScript` donnent le même moteur pour un seul élément : conditions,
détection, arguments secrets, dossier de travail, délai, codes de retour, vue du registre. Le module Déploiement en fait un snapin
([f-deployment.md](f-deployment.md) § 3.5) ; `Templates/PostSetup/Snapin.ps1` remplace la reprise après redémarrage par un code de sortie.

### Catalogue (`software.json`, `SoftwareCatalog`)

168 entrées en 13 catégories. Chaque entrée donne les identifiants winget et Chocolatey, la page d'accueil (https) et,
seulement quand elle est vérifiée, la recette d'installateur (`InstallerKind`, `SilentArguments`, `SuccessExitCodes`).
`Requires` liste les dépendances du catalogue (ex. KeePassXC → redistribuable Visual C++), `MinBuild` la build minimale.
`PerUser` : paquet installable par utilisateur seulement (Spotify, Discord…) ; `CreateItem` choisit alors la phase
`EveryUserFirstLogon`.

Sources : identifiants winget et recettes, manifestes de `microsoft/winget-pkgs` (22/12/2026) ; identifiants Chocolatey,
dépôts des mainteneurs (`chocolatey-community` et autres), winutil ou pages du dépôt communautaire. Un identifiant
non retrouvé n'est pas écrit.

## 5. Fichiers de réponses et autres secrets

### Secrets sur le poste

| Emplacement | NTLike y met un secret | Suppression |
|---|---|---|
| `Panther\unattend.xml`, `unattend-original.xml`, `Panther\Unattend\*`, `Panther\UnattendGC\*`, `$WINDOWS.~BT\Sources\Panther` | oui (fichier intégré), et Windows en fait des copies | fin de la phase système ; reportée si la première session en dépend, mais les mots de passe sont alors masqués dès que l'installation est finie |
| `System32\Sysprep\unattend.xml`, `Sysprep\Panther\*`, racine du lecteur système, fichier de `HKLM\SYSTEM\Setup!UnattendFile` | non, mais WDS, FOG ou Sysprep le peuvent | comme ci-dessus ; la valeur `UnattendFile` part aussi |
| `Winlogon!DefaultPassword`, secret LSA `DefaultPassword` | non : Windows, avec `AutoLogon` ; `Protect-NtlikeAutoLogon` ne les lit pas | après la dernière ouverture automatique (FirstLogon.ps1 ou Deferred.ps1) ; une ouverture automatique sans fin est un choix : elle est signalée |
| `Setup\NTLike\Scripts\Secrets` (extraits, arguments, jonction, agent FOG) | oui, accès SYSTEM et Administrateurs | chaque fichier juste après son élément, le dossier à la fin |
| `Scripts\LogonSecrets`, scripts sensibles de `Scripts\Custom` (première session) | oui | par FirstLogon.ps1 ; signalés tant qu'ils restent |
| Scripts sensibles de `Scripts\Custom` (chaque utilisateur) | oui, lisibles par tous (`NTL-POST-021`) | restent ; signalés |
| `Scripts\UserHooks` (chaque utilisateur) | oui, lisible par tous (`NTL-POST-021`) | reste : chaque utilisateur en a besoin ; signalé |
| `Additions\Wifi`, `Additions\Certificates` | oui | par leur extrait, puis par le nettoyage |
| Journal PowerShell (événement 4104), si une stratégie l'active ou si Windows juge le script suspect | non pour les extraits : leurs valeurs sont lues dans un fichier (`HookSecrets`) ; un script `containsSecret` du preset, oui | non effacé : signalé si le journal contient un événement de ce script |
| Ligne de commande d'un programme : journal Sécurité (4688) si l'audit la demande, journal « Windows PowerShell » (400, toujours écrit) | non pour un script PowerShell (lanceur) ; oui pour les autres programmes, qui la reçoivent ainsi | non effacé : signalé si le secret y est (`Search-NtlikeSecretTrace`) |
| Journal PowerShell (événement 4103, paramètres des applets de commande) si une stratégie l'active | non : fichiers, processus aux arguments masqués, `SecureString` et Winlogon passent par .NET ; les applets d'un script du preset, peut-être | non effacé : signalé si le journal contient un événement de ce script |
| Transcriptions, journaux de NTLike, `setupact.log`, arguments des tâches, registre | non | — |
| Blob de `djoin` | dans le fichier de réponses (`unattend`), ou inscrit dans l'image par `djoin /requestodj`, jamais copié comme fichier | avec le fichier de réponses ; Windows consomme l'autre au premier démarrage |

Le contrôle final (`Write-NtlikeRemainingSecrets`, dans PostSetup.ps1 ou, après un report, dans Deferred.ps1 ; refait à la fin de
FirstLogon.ps1 avec élévation) écrit « Secret encore
présent : » et l'emplacement, jamais la valeur. Personne n'ouvre de session : Deferred.ps1, au démarrage, masque les mots de passe des
copies gardées (`*SENSITIVE*DATA*DELETED*`, comme Windows) et ne laisse que les commandes de première session.
`src/Ntlike.Core/Templates/Trials/Find-Secrets.ps1` cherche un secret dans tout un Windows, sous toutes ses formes.

### Suppression

Avec `CleanupAnswerFiles` (défaut), les copies connues du fichier de réponses (qui peuvent contenir des mots de passe)
sont supprimées : `Panther\unattend.xml`, `Panther\unattend-original.xml`, `Panther\Unattend\(auto)unattend.xml`,
`System32\Sysprep\unattend.xml`, `unattend.xml`/`autounattend.xml` à la racine du lecteur système et le fichier désigné par
`HKLM\SYSTEM\Setup!UnattendFile`.

Le moment dépend du contenu (`Test-NtlikeFirstLogonPending`) :
- aucune copie ne contient `FirstLogonCommands`, `LogonCommands` ni `AutoLogon`, et FirstLogon.ps1 n'a pas de commande à lancer →
  suppression immédiate, à la fin de PostSetup.ps1 ;
- sinon, PostSetup.ps1 **reporte toujours**, sauf si le témoin de FirstLogon.ps1 prouve que la première session est finie. L'état note la
  date du report, ou celle du début de la phase (attente comprise) après un redémarrage ou avec un autre déclencheur que
  SetupComplete.cmd : la session a pu s'ouvrir pendant ce temps. La tâche planifiée supprime les copies quand
  1. un utilisateur réel a ouvert une session **depuis cette date** (profil créé ou utilisé après cette date : un profil
     présent dans l'image, comme l'Administrateur du mode audit, ne compte pas),
  2. FirstLogon.ps1 ne s'exécute pas (verrou `NTLike-FirstLogon`),
  3. et, si une copie lance FirstLogon.ps1 (dernière commande, ordre 1000) ou s'il a des commandes à lancer, son témoin existe — ou
     `PostSetupPlanner.AnswerFileCleanupGraceHours` (2) heures se sont écoulées depuis l'ouverture de session constatée
     (le témoin manque quand FirstLogon.ps1 a échoué sans élévation ; l'attente reste bornée).

FirstLogon.ps1 démarre cette tâche en terminant avec élévation : les copies disparaissent aussitôt. Sinon elles partent à la prochaine
échéance de la tâche, sans dépendre de l'élévation de FirstLogon.ps1. `NTL-POST-032` l'annonce dans l'aperçu. `FirstLogonCommands.txt` part
avec elles, mais seulement si le témoin existe : sans lui, les commandes restent à lancer.

Sans `CleanupAnswerFiles`, les copies restent, mais pas le mot de passe que Windows garde pour une ouverture automatique au nombre limité :
la tâche planifiée est enregistrée quand même (`Request-NtlikeLogonPasswordRemoval`), le supprime après la dernière ouverture, puis fait le
contrôle final. Un fichier de réponses de l'administrateur ne la demande que s'il contient `AutoLogon`.

**Image de référence capturée** : la post-installation ne s'exécute qu'une fois, sur la machine de référence, puis est
supprimée (`DeletePayloadWhenDone`) ; la phase FirstLogon et cette tâche planifiée n'existent donc pas sur les postes
déployés à partir de l'image. Le kit de capture du module F y place le script de `PostSetupScriptGenerator.CloneScript`, lancé par
SetupComplete.cmd et la tâche SYSTEM `\NTLike\CloneSetup` : il fait le même nettoyage que Deferred.ps1 (mots de passe masqués, copies
supprimées après la première session, secret LSA supprimé après la dernière ouverture automatique, contrôle final). Son état est à côté
de lui : celui de la machine de référence, resté dans l'image, ne dit rien du poste.

Une telle image, exportée puis construite de nouveau, garde les états de la machine de référence (`FirstLogon.done`, `Deferred.json`…) :
la construction supprime `Windows\Setup\NTLike\State` et `ProgramData\NTLike\State` avant d'écrire les scripts, sinon la nouvelle
phase FirstLogon ne ferait rien.

## 6. Étapes du plan (`PostSetupPlanner.Apply`)

Uniquement pour une cible `ImageTargetKind.Install` et s'il y a du travail. Identifiants `context.StepId(...)`, phase
`PlanPhase.PostSetup`, étiquette de la cible :

| Étape | Actions | Échec |
|---|---|---|
| `postsetup.copy` (une par installateur local ou récupéré) | `DeletePathAction`, `DownloadSoftwareAction` avec `embed`, `CreateDirectoryAction`, `CopyAction` (fichier, ou dossier entier en `IsLongRunning`) | `Continue` si `ContinueOnError`, sinon `Abort` |
| `postsetup.scripts` | suppression des dossiers `Custom`, `Secrets`, `LogonSecrets`, `UserHooks`, de `FirstLogonCommands.txt` et des deux dossiers `State` précédents ; `WriteTextFileAction` des scripts non sensibles ; copie des scripts locaux | `Abort` |
| `postsetup.secrets` (si fichiers sensibles) | dossier `Secrets` + `icacls … /inheritance:r /grant:r *S-1-5-18:(OI)(CI)F *S-1-5-32-544:(OI)(CI)F` (`AllowFailure`), `WriteTextFileAction { Sensitive = true }`, copie des scripts locaux sensibles (`CopyAction { Sensitive = true }`) | `Abort` |
| `postsetup.setupcomplete` | `PowerShellAction` qui renomme un SetupComplete.cmd étranger en `SetupComplete.oem.cmd` (celui de NTLike, reconnu à son marqueur, est simplement remplacé ; un `SetupComplete.oem.cmd` déjà présent devient `SetupComplete.oem.old.cmd` ; avertissement si le script semble appartenir à une séquence de tâches ConfigMgr ou redémarrer le poste), puis écriture de SetupComplete.cmd | `Abort` |
| `postsetup.launch` | Le titre nomme le choix et ses mécanismes. `reg load HKLM\NTLIKE_SYSTEM …`, `ApplyRegistryAction` (anciens déclencheurs effacés, `Setup\FirstBoot`, service `NTLikeLaunch`) ; `reg unload` dans `Finally` | `Abort` |
| `postsetup.registry` (Active Setup, RunOnce) | `reg load HKLM\NTLIKE_SOFTWARE …`, `ApplyRegistryAction` ; `reg unload` dans `Finally` | `Abort` |

Chaque édition reçoit ses propres fichiers (le plan les écrit dans chaque image montée) ; les problèmes ne sont ajoutés
qu'une fois à `context.Issues`, et la commande FirstLogonCommands une seule fois aux contributions.

## 7. API publique (vague CLI / GUI)

Espace de noms `Ntlike.Core.PostSetup`.

| Membre | Usage |
|---|---|
| `PostSetupPlanner.Apply(PlanContext)` | Étapes de l'édition courante ; appelé par le `PlanBuilder` (après Domain et Deployment, avant Unattend). |
| `PostSetupPlanner.Preview(PlanContext, bool includeSensitiveContent = false)` | **Aperçu sans effet** : fichiers générés, problèmes, lanceurs. `Target` peut être null (aperçu du preset seul : règles d'édition ignorées, `{mount}` laissé tel quel). Contenu sensible remplacé par `PostSetupGeneratedFile.MaskedContent` sauf demande explicite. |
| `PostSetupPreview` | `Files` (`PostSetupGeneratedFile` : `PathInImage`, `Content`, `Encoding`, `Sensitive`, `Description`, `FileName`), `Issues`, `Launchers`, `ActiveSetupComponentId`. |
| `PostSetupLaunchers` (drapeaux) | `SetupComplete`, `FirstLogonCommand`, `RunOnce`, `ActiveSetup`, `DeferredTask`, `PostOobe`, `PreOobe`, `Specialize`, `Startup`. |
| `PostSetupTriggers` | `Label(launch)`, `For(launch)`, `Describe(launchers)` (les mêmes mots partout), `SpecializeCommandLine`, `StepId`. |
| `PostSetupHook.Secrets` | Valeurs que le code d'un extrait contient entre apostrophes : le générateur les sort du code (`HookSecrets`). |
| `PostSetupPlanner.CreateFirstLogonCommand()`, `FirstLogonCommandLine`, `FirstLogonLaunchCommand` | Commande contribuée au module Unattend (`UnattendCommand`, ordre 1000, ASCII, `cmd.exe /d /s /c "…"`) et commande `powershell.exe … -File FirstLogon.ps1` de la valeur RunOnce (REG_EXPAND_SZ, < 260 caractères). |
| `PostSetupPlanner.DeferredMaxAttempts`, `AnswerFileCleanupGraceHours` | Constantes affichables (12 exécutions, 2 heures). |
| `PostSetupPaths` | Noms et chemins (scripts, dossiers, tâche, valeur RunOnce, témoins, journaux). |
| `PostSetupIssueCodes` | Constantes `NTL-POST-001` à `NTL-POST-053`. |
| `Embedding.SoftwareDownloads.Find(context)`, `SoftwareDownload`, `SoftwareDownloader` | Logiciels à récupérer pendant la construction, et leur récupération. |
| `ActiveSetupRegistration` | `Namespace`, `ComponentId(presetName)`, `VersionFor(timestamp)`, `DisplayName(presetName)`, `StubPath()`, `Operations(softwareMountRoot, presetName, timestamp)`. |
| `SoftwareCatalog`, `SoftwareCatalogEntry`, `SoftwareInstallMethod` | Catalogue pour « Ajouter un logiciel » : `Entries`, `Find(id)`, `entry.Supports(method)`, `CreateItem(id, method, source)`. |

Exemples :

```csharp
// Onglet Post-installation : aperçu en direct (aucun effet sur le contexte).
var preview = PostSetupPlanner.Preview(context);
foreach (var file in preview.Files)
{
    Console.WriteLine($"{file.PathInImage} ({file.Description}){(file.Sensitive ? " [sensible]" : "")}");
}

// Par RunOnce, FirstLogon.ps1 ne s'exécute qu'à l'ouverture de session d'un administrateur : à signaler.
var runOnce = preview.Launchers.HasFlag(PostSetupLaunchers.RunOnce);

// Bouton « Ajouter depuis le catalogue ».
var entry = SoftwareCatalog.Find("7-zip")!;
preset.PostSetup.Software.Add(SoftwareCatalog.CreateItem(entry, SoftwareInstallMethod.Winget));
preset.PostSetup.Software.Add(SoftwareCatalog.CreateItem("keepassxc", SoftwareInstallMethod.Installer, @"D:\Installateurs\KeePassXC.msi"));
```

`CreateItem` lève `KeyNotFoundException` (identifiant inconnu) ou `ArgumentException` (méthode indisponible, installateur
manquant). Les dépendances (`Requires`) ne sont pas ajoutées automatiquement : à l'interface de les proposer.

### Preset (`PostSetupOptions.cs`, ajouts compatibles)

- `SoftwareItem.Sha256` (null) : empreinte vérifiée sur le poste.
- `ScriptItem.TimeoutMinutes` (60) et `ScriptItem.ContainsSecret` (false).
- `PostSetupOptions.WingetUseClientModule` (false) et `PostSetupOptions.ChocolateyBootstrapUrl`
  (`https://community.chocolatey.org/install.ps1`).
- `SoftwareItem` et `ScriptItem` : `SecretArguments`, `WorkingDirectory`, `Conditions`, `RestartAfter`, `RegistryView` ;
  `SoftwareItem` : `Detection`, `Embed` ; `PostSetupOptions.MaximumRestarts` (10) ; `SoftwareKind.Registry` et `ScriptKind.Registry`.
- `PostSetupOptions.Launch` (`automatic`).
- Documentation XML complétée sur des membres existants (aucun renommage, retrait ni changement de type).

## 8. Codes `NTL-POST-NNN`

| Code | Gravité | Sens |
|---|---|---|
| 001 | Erreur | Fichier ou dossier source local introuvable (entrées lisibles) |
| 002 | Erreur ou avertissement | Adresse ni https ni http (erreur) ; adresse http sans empreinte (avertissement) |
| 003 | Erreur | Source obligatoire absente (Msi, Exe, Msix, PowerShell) ou ne désignant pas un fichier |
| 004 | Erreur | Identifiant de paquet absent (Winget, Chocolatey) |
| 005 | Avertissement | Source ignorée pour un paquet |
| 006 | Avertissement | Extension inattendue pour le type |
| 007 | Avertissement | `.exe` sans arguments silencieux |
| 008 | Information | Arguments MSI redondants (déjà ajoutés) |
| 009 | Avertissement | Élément réseau sans attente du réseau |
| 010 | Information | winget en SYSTEM non pris en charge par Microsoft |
| 011 | Erreur | Type Command sans source ni ligne de commande |
| 012 | Erreur | Script sans chemin ni contenu |
| 013 | Erreur | Fichier de script introuvable |
| 014 | Avertissement | Chemin et contenu renseignés (le contenu l'emporte) |
| 015 | Avertissement | `.ps1` non ASCII sans BOM (lu en ANSI par PowerShell 5.1) |
| 016 | Information | `.cmd` en ligne non ASCII écrit en UTF-8 avec `chcp 65001` |
| 017 | Erreur | Empreinte SHA-256 mal formée |
| 018 | Avertissement | `CopyWholeFolder` ignoré pour une URL |
| 019 | Avertissement | Dossier des journaux invalide (valeur par défaut) |
| 020 | Information | FirstLogon.ps1 lancé par la seule valeur RunOnce sur certains postes (administrateur requis) |
| 021 | Avertissement | Secret exécuté pour chaque utilisateur (lisible par tous) |
| 022 | Avertissement | winget ou Chocolatey dans le contexte de l'utilisateur |
| 023 | Information | MSIX installé pour l'utilisateur courant seulement |
| 024 | Avertissement | Liste de codes de succès vide (0 utilisé) |
| 025 | Information | Élément sans nom |
| 026 | Avertissement | Arguments ignorés pour ce type |
| 027 | Avertissement | Version ignorée pour ce type |
| 028 | Erreur | Identifiant de paquet invalide |
| 029 | Avertissement | Identifiant de la source msstore |
| 030 | Erreur | Version de paquet invalide |
| 031 | Avertissement | Délai illimité |
| 032 | Information | Suppression des fichiers de réponses après la première ouverture de session |
| 033 | Avertissement | `launch` = `setupComplete` : SetupComplete.cmd ignoré avec une clé OEM (éditions clientes hors Enterprise) |
| 034 | Avertissement | Extrait contribué vide (ignoré) |
| 035 | Erreur ou avertissement | Adresse du script Chocolatey inutilisable (erreur) ; adresse http (avertissement) |
| 036 | Avertissement | winget indisponible sur cette build |
| 037 | Avertissement | Installation pour la machine dans la phase de chaque utilisateur |
| 038 | Erreur | Identifiants dans l'URL source |
| 039 | Avertissement | Extension du script incohérente avec son type |
| 040 | Information | Phase FirstLogon avec les droits du premier utilisateur |
| 041 | Erreur | `CopyWholeFolder` sur la racine d'un lecteur ou d'un partage |
| 042 | Avertissement | Script ou logiciel SetupComplete qui semble lancer sysprep.exe sous SYSTEM |
| 043 | Avertissement | Fichier .reg dont la ruche ne va pas avec la phase |
| 044 | Erreur | Dossier de travail qui n'est pas un chemin Windows |
| 045 | Erreur | Détection sans son critère |
| 046 | Avertissement | Fichier .reg sans en-tête |
| 047 | Avertissement | Arguments secrets d'un gestionnaire de paquets (son propre journal) |
| 048 | Avertissement | Options winget sans effet avec `embed` |
| 049 | Avertissement | Commandes de première session laissées à Windows, qu'un redémarrage de la phase peut couper |
| 050 | Avertissement | Lancement avant l'OOBE d'éléments qui ont besoin du réseau |
| 051 | Avertissement | Lancement à la première session : un poste sans session ouverte n'est pas configuré |
| 052 | Avertissement | Windows antérieur à 8.1 et à Server 2012 R2 : sans PowerShell 4.0, la post-installation ne s'exécute pas |

Un message tient en une phrase de 120 caractères au plus, sous la forme `« Nom » : phrase.` ; l'explication est dans `Detail`.

Un élément en erreur est exclu des scripts (les autres sont conservés). Les problèmes portent le chemin du preset
(`postSetup.software[0].source`…).

## 9. Sécurité

- **Secrets** : un script `ContainsSecret` ou un extrait `ContainsSecret` est écrit avec `WriteTextFileAction.Sensitive =
  true` (ou copié dans l'étape `postsetup.secrets`). Ceux de la phase SetupComplete (scripts et extraits système) vont dans
  `Scripts\Secrets` (ACL SYSTEM + Administrateurs, héritage coupé), dossier supprimé à la fin de PostSetup.ps1 quoi qu'il
  arrive (bloc `finally`). Un script sensible de la phase FirstLogon reste dans `Scripts\Custom`, lisible par le premier
  utilisateur qui doit l'exécuter. Pendant l'exécution d'un élément sensible, la transcription est suspendue, sa sortie et
  son message d'erreur ne sont pas journalisés (« détails masqués (étape sensible) ») et les arguments des processus qu'il
  lance sont masqués. Le fichier est supprimé juste après son exécution, sauf dans la phase de chaque utilisateur
  (`NTL-POST-021` : le fichier reste sur le poste, dossier `UserHooks` ou `Custom` lisible par tous).
- Le masquage couvre les flux PowerShell, ainsi que les arguments et la sortie des processus lancés par
  `Invoke-NtlikeProcess` ; un extrait qui écrit directement sur la console (`[Console]::WriteLine`) ou dans un fichier
  contourne ce masquage. Le journal d'un programme qui recopie sa ligne de commande (`msiexec /l*v`) doit être écrit dans
  `Scripts\Secrets`, puis recopié sans le secret (voir l'extrait de l'agent FOG, module Déploiement).
- Aucun secret ne passe par une applet de commande (`Start-Process`, `ConvertTo-SecureString`, `New-ItemProperty`, `ForEach-Object`…) : la
  stratégie ModuleLogging écrirait son paramètre dans un événement 4103. `Start-NtlikeMaskedProcess` lance les processus aux arguments
  masqués, dont la sortie n'est écrite nulle part. Un extrait suit la même règle (`Secrets_NeverGoThroughACmdlet`).
- **Arguments secrets** (`secretArguments`) : résolus à la construction et écrits seuls dans un fichier sensible (`Scripts\Secrets`
  pour SetupComplete, `Scripts\LogonSecrets` pour FirstLogon, `Scripts\UserHooks` pour chaque utilisateur), jamais dans un script. Le poste les ajoute en mémoire ; ni les
  arguments, ni la sortie, ni le journal Windows Installer ne sont écrits. Le fichier est supprimé après l'élément, sauf s'il est reporté
  (jusqu'à la fin du report) ou dans la phase de chaque utilisateur (`NTL-POST-021`). `arguments` est, lui, journalisé en clair.
  Un script PowerShell les reçoit d'un lanceur temporaire (`New-NtlikeSecretLauncher`) : Windows PowerShell écrit toujours sa ligne de
  commande dans son journal, et elle ne nomme que ce lanceur. Il suit les règles de `-File` : découpe des arguments, noms de paramètres,
  `$true` et `$false` après `:`, code de sortie. Pour les autres types, la ligne de commande est visible dans la liste des processus ;
  après chaque processus, `Search-NtlikeSecretTrace` cherche le secret dans les journaux de Windows et note ceux qui le contiennent dans
  `State\SecretTraces.txt`, que le contrôle final reprend.
- Les URL : https conseillé (http est signalé), identifiants `utilisateur:motdepasse@` refusés (`NTL-POST-038`) ; les journaux n'affichent
  l'URL que sans sa chaîne de requête, mais une URL signée (jeton dans la requête) reste en clair dans PostSetup.ps1 dans
  l'image jusqu'à sa suppression en fin d'exécution : préférez un fichier local.
- Fichiers de réponses : supprimés selon § 5 ; jusque-là, ils restent sur le disque (voir les limites).
- Aucun secret n'est résolu par ce module : les secrets des autres modules arrivent déjà dans leurs extraits
  (`ContainsSecret`). Ne jamais journaliser une valeur résolue dans un extrait.
- `-ExecutionPolicy Bypass` ne vaut que pour le processus ; une stratégie de groupe `MachinePolicy`/`UserPolicy` l'emporte.

## 10. Limites et points non vérifiés

- **winget.exe en SYSTEM** n'est pas pris en charge par Microsoft ; la méthode par `WindowsApps` (choix par défaut) peut
  cesser de fonctionner. Le module `Microsoft.WinGet.Client` (`WingetUseClientModule`) demande l'accès à PSGallery.
  App Installer n'est enregistré qu'à la première ouverture de session sur certaines images : d'où le report.
- **Déclencheurs de la phase système** : avec `afterOobe`, le service temporaire attend, puis `FirstBoot\PostOobe` lance la phase, une seule
  fois (deux installations de Windows 11 25H2, 1er janvier 2027). La tâche qui lance elle-même la phase et un poste déployé après
  `sysprep /generalize` n'ont jamais été vus : essayés avec des doublures. ConfigMgr interdit un SetupComplete.cmd personnalisé ;
  une mise à niveau sur place utilise `/PostOOBE`, que ce module ne gère pas. Que SetupComplete.cmd s'exécute
  avant l'écran de connexion n'est établi que pour Windows 10.
- **FirstLogonCommands** : Windows ne garantit ni leur ordre par rapport à la valeur RunOnce, ni leur exécution si l'ordinateur
  redémarre aussitôt (mise à jour, client FOG) ; un élément de la phase FirstLogon, lui, est repris, et les commandes du preset aussi quand
  FirstLogon.ps1 les lance (§ 2). Ce lancement n'a pas encore été vu sur un vrai Windows. **RunOnce HKLM** ne s'exécute qu'à
  l'ouverture de session d'un administrateur ; constaté avec élévation sous Windows 11 25H2.
- **Active Setup** s'exécute avant le bureau et bloque l'ouverture de session pendant UserFirstLogon.ps1 : garder ces
  scripts courts. Il attend donc la phase système cinq minutes au plus, et deux si elle ne s'exécute pas (`Wait-NtlikePostSetup`). Un
  utilisateur standard ne voit pas la tâche de lancement : l'attente se fie au verrou, au dossier `State` et au déclencheur choisi.
- **Reprise de la phase d'un utilisateur** : une stratégie qui désactive la clé `Run` du compte (`DisableCurrentUserRun`) laisse Active Setup
  seul la reprendre. Windows n'écrit pas quand il note dans `HKCU` la version d'un composant, avant ou après son exécution : la phase
  aboutit dans les deux cas.
- **Suppression des fichiers de réponses** : sans FirstLogonCommands ni AutoLogon, elle a lieu dans SetupComplete ; que
  les éléments de première ouverture de session fonctionnent encore n'a pas été vérifié sur chaque build. Avec eux, les
  copies, sans leurs mots de passe, restent sur le disque jusqu'à la fin de la phase FirstLogon (jusqu'à la première ouverture de session et une heure de plus
  sans cette phase, au plus 2 heures de plus si FirstLogon.ps1 n'a pas terminé).
- **Image de référence capturée** (Sysprep puis FOG) : les logiciels et les réglages installés sur la machine de référence
  sont dans l'image, mais aucune phase de post-installation ne se répète sur les postes déployés (jonction, nom
  d'ordinateur, FirstLogon) ; `NTL-FOG-123` et `NTL-FOG-124` le signalent. Active Setup, enregistré dans l'image, s'exécute
  en revanche pour chaque nouvel utilisateur.
- `chcp 65001` dans un `.cmd` : comportement de cmd.exe non garanti (`NTL-POST-016`).
- **Installateurs Squirrel** (applications installées dans le profil de l'utilisateur) : lancés avec élévation, ils se relancent
  sans élévation et renvoient 0 aussitôt ; sous SYSTEM, ils n'installent sans doute rien (déduit du code de Squirrel, non
  essayé). NTLike ne les reconnaît pas et noterait un succès : utilisez l'installateur machine de l'éditeur (MSI) ou la phase
  `EveryUserFirstLogon`. Aucune entrée du catalogue n'est de ce type.
- La **restriction ACL** du dossier `Secrets` est posée dans l'image montée : elle suppose que le WIM conserve les
  descripteurs de sécurité jusqu'au poste (déploiement FOG/WDS compris) ; si `icacls` échoue, l'étape continue.
- Les cmdlets **ScheduledTasks** (déclencheurs, principal, paramètres) et `Get-CimInstance Win32_UserProfile` ne sont pas
  exécutés en test ; les tâches ont été vues au travail pendant les essais réels d'installation.
- La détection de **Sysprep** (`NTL-POST-042`) est une heuristique sur le texte des scripts, sur les lignes de commande et
  sur les fichiers `.cmd`, `.bat` et `.ps1` des logiciels du preset : un lancement indirect n'est pas détecté. Les extraits
  des autres modules ne sont pas analysés.
- Installer des pilotes depuis SetupComplete est déconseillé par Microsoft (expérience dégradée, premier bureau retardé) ;
  les programmes lancés par SetupComplete n'ont pas d'interface visible.
- **Reprise après redémarrage** : tâches planifiées, valeur RunOnce et `shutdown.exe` sont remplacés par des doublures dans les tests.
  L'enchaînement complet (redémarrages des deux phases, redémarrage final, reprises, session rouverte toute seule) a été observé sur un
  vrai Windows, dans Hyper-V, le 23 décembre 2026 ; le relais de FirstLogon.ps1 vers sa tâche et la reprise d'une étape après une coupure
  de courant, le 1er janvier 2027. La reprise d'une étape coupée par un redémarrage de Windows ne l'a jamais été. L'événement 1074
  relevé le 1er janvier 2027 sur Windows 11 25H2 porte, dans cet ordre : programme (avec l'ordinateur),
  ordinateur, motif, code, type, commentaire, compte.
- **`winget download`** : la disposition des fichiers (dépendances dans un sous-dossier) et les codes d'erreur ne sont pas vérifiés avec un
  vrai winget ; tous les sous-dossiers sont donc parcourus. Les arguments par défaut des familles Burn, Inno Setup et NSIS ne servent que si
  le manifeste n'en donne pas.
- **Type d'ordinateur** : les listes de châssis et de noms de machines virtuelles peuvent être incomplètes ; `models` permet de préciser.
- Les tests d'exécution réelle jouent PostSetup.ps1 et les fonctions de la bibliothèque avec Windows PowerShell 5.1 sous Windows, avec
  `pwsh` ailleurs ; redémarrages et tâches planifiées y sont simulés. Un vrai premier démarrage n'est joué que par l'essai d'installation.

## 11. Tests (`tests/Ntlike.Core.Tests/PostSetup/`)

- `PostSetupPlannerTests` : étapes, actions, encodages, secrets, registre, lanceurs, aperçu, déterminisme.
- `PostSetupAnalyzerTests` : un scénario par code `NTL-POST-NNN` (vérifié par réflexion), cas négatifs.
- `PostSetupScriptTests` : ordre des étapes, extraits, contextes, attente du réseau, report, PowerShell 5.1 pour toutes les
  combinaisons.
- `SetupCompleteCmdTests`, `ActiveSetupRegistrationTests`, `SoftwareCatalogTests`, `PostSetupNamesTests` (noms,
  littéraux PowerShell vérifiés par aller-retour).
- `PostSetupRuntimeTests` : PostSetup.ps1 exécuté dans un bac à sable (ordre, masquage des secrets dans les
  journaux, transcription et console, échec bloquant, nettoyage ; redémarrage remplacé par une simulation).
- `PostSetupExecutionTests` : scripts générés exécutés avec de faux installateurs : succès, échec, délai, redémarrages au milieu, limite,
  redémarrage brutal, conditions, détection, .reg, secrets absents de tous les fichiers restants.
- `PostSetupLaunchTests` : ce que chaque choix écrit, attente de la fin de l'installation, exclusivité des déclencheurs, tableau des coupures.
- `WithoutWindowTests` : scripts relancés une fois sans fenêtre, relais refusé, et, sous Windows, fenêtre vraiment absente.
- `UserPhaseResumeTests` : phase de chaque utilisateur interrompue à chaque moment, puis relancée par la clé `Run`, par Active Setup ou par les deux.
- `PostSetupSecretsTests` : extraits sans secret dans leur code, copies du fichier de réponses, mot de passe de l'ouverture automatique, contrôle
  final. `EndToEnd/FindSecretsTests` : l'outil de recherche sur un faux Windows.
- `OemComputerTests` : jonction au domaine et agent FOG avec chaque déclencheur, NTL-POST-033 selon l'édition.
- `PostSetupLibraryTests` : fonctions de la bibliothèque avec doublures (classement des codes winget, version imposée,
  paramètres du module, suppression différée des fichiers de réponses).
- `PostSetupIntegrationTests` : plan complet (`PlanBuilder`) avec jonction après l'installation, agent FOG, logiciels,
  réglages à partie en ligne et commandes du preset : ordre des étapes dans chaque édition, secrets présents dans les seuls
  fichiers sensibles de `Scripts\Secrets`, commande NTLike en dernier dans les deux fichiers de réponses ; contrat des
  extraits (secret déclaré, réseau après son attente) pour tous les réglages du catalogue et tous les modes de jonction.

Les tests qui jouent un script s'arrêtent sans échec si `pwsh` est absent ; ils ne lancent aucun programme Windows et ne touchent qu'à des
dossiers temporaires.

## 12. Décisions

- **Scripts autonomes** plutôt qu'un module PowerShell : rien à installer sur le poste, chaque script se suffit.
- **SetupComplete.cmd minimal** (ASCII) qui délègue tout à PowerShell : la logique, le journal et les secrets sont gérés à un
  seul endroit.
- **Script d'origine conservé** et exécuté dans un `cmd.exe` distinct, jamais par `call`.
- **Relais sans fenêtre par PowerShell lui-même** : ni `conhost --headless` (option non documentée), ni VBScript ou mshta (retirés ou surveillés),
  ni tâche « que l'utilisateur soit connecté ou non » (sans accès au réseau ni à la session), ni programme à signer.
- **Report par tâche planifiée** plutôt qu'une boucle d'attente dans SetupComplete, qui retarderait l'écran de connexion.
- **Suppression des fichiers de réponses** confiée à la tâche SYSTEM après la dernière commande de première ouverture de
  session, plutôt qu'à FirstLogon.ps1 (dont l'élévation n'est pas garantie).
- **GUID Active Setup dérivé du preset** (UUID v5) : stable, sans état à conserver.
- **Catalogue limité aux faits vérifiés** : une recette d'installateur n'est donnée que si elle est confirmée.
- **Pas de GVLK d'office pour une édition cliente** : la clé générique ferait exécuter SetupComplete.cmd, mais remplacerait l'activation OEM ou numérique du poste par une activation KMS. NTLike prévient et laisse le choix ; seul
  Windows Server en reçoit une (module Unattend, `AutoProductKey`).
- **App Installer n'est jamais réparé** (`Repair-WinGetPackageManager -AllUsers`, non vérifié sous SYSTEM pendant
  SetupComplete) : un paquet winget qui échoue parce qu'App Installer n'est pas prêt est reporté.

## 13. Demandes au socle

- THIRD-PARTY-NOTICES : manifestes winget-pkgs (MIT) et liste d'applications de winutil (MIT) utilisés pour le catalogue.

Réglées depuis :

- le module Unattend place `Contributions.FirstLogonCommands` après les commandes du preset, quel que soit leur ordre ; la
  commande NTLike (ordre 1000) est donc la dernière (`PostSetupIntegrationTests`) ;
- l'exécuteur copie le contenu d'un dossier dans `CopyAction.Destination` et crée le dossier parent d'un fichier copié ;
- il écrit les scripts de `PowerShellAction` en UTF-8 avec BOM : le texte accentué est bien lu par Windows PowerShell 5.1 ;
- `icacls.exe` vient du localisateur d'outils (`IToolLocator.IcaclsPath`).
