# Module F — Intégrations de déploiement (FOG, WDS, kit de déploiement réseau)

Ce module relie l'image produite par NTLike aux outils de déploiement :

- **FOG Project** : client de l'API REST v1 (`FogApiClient`), installation du client FOG dans l'image, kit de capture
  (sysprep et tâche de capture), entrée de menu iPXE qui démarre le WinPE du kit par wimboot, snapins ;
- **Windows Deployment Services (WDS)** : scripts d'import de l'image d'installation et de l'image de démarrage,
  fichier de réponses du client WDS, protections liées à la CVE-2026-0386 ;
- **kit de déploiement réseau** : WinPE personnalisé et partage SMB (`startnet.cmd`, `deploy.cmd`, scripts diskpart,
  pilotes par modèle, fichier de réponses), démarrable par WDS ou FOG en PXE, par ISO ou par clé USB.

| Fichier | Contenu |
|---|---|
| `src/Ntlike.Core/Deployment/DeploymentPlanner.cs` | Points d'entrée appelés par `PlanBuilder` (`ApplyToImage`, `ApplyToBootImage`, `CreateArtifacts`). |
| `src/Ntlike.Core/Deployment/DeploymentLayout.cs` | Dossiers et noms de fichiers des artefacts (public : CLI et interface). |
| `src/Ntlike.Core/Deployment/DeploymentSupport.cs`, `ScriptText.cs` | Outils internes : problèmes émis une seule fois, résolution des secrets, développement des chemins, fichiers de réponses, échappement PowerShell et .cmd, modèles `@@JETON@@`. |
| `src/Ntlike.Core/Deployment/Fog/*` | Client de l'API FOG v1 et ses modèles ; planificateurs `FogClientPlanner` (client FOG dans l'image), `FogArtifactsPlanner` (kit de capture, iPXE) et `FogSnapinPlanner` (snapins). |
| `src/Ntlike.Core/Deployment/Fog/Publishing/*` | Publication du preset sur le serveur FOG (section 3.6). |
| `src/Ntlike.Core/Deployment/Fog/Registration/*` | Extension d'inscription, docks, mise en accord des hôtes, fiche de l'hôte pour Windows (section 3.8). |
| `src/Ntlike.Core/Deployment/Wds/WdsPlanner.cs` | Scripts WDS, mode d'emploi et étapes d'exécution. |
| `src/Ntlike.Core/Deployment/Network/*` | Kit de déploiement réseau : `NetworkKitInfo` (kit tel qu'il sera produit), `NetworkKitScripts` (.cmd et diskpart), `NetworkKitPlanner`. |
| `src/Ntlike.Core/Templates/Deployment/*.ps1` | Modèles Windows PowerShell 5.1 : `Fog-PrepareCapture.ps1`, `Fog-ServerCertificate.ps1` (contrôle du serveur FOG par son autorité), `Wds-*.ps1` (lus par `EmbeddedTemplates.ReadText("Deployment/<fichier>")`). |
| `src/Ntlike.Core/Presets/DeploymentOptions.cs` | Options du preset : `Deployment.Fog`, `Deployment.Wds`, `Deployment.Network`. |
| `tests/Ntlike.Core.Tests/Deployment/**` | Tests : serveur FOG simulé, planificateurs, scripts générés, encodages, secrets. |
| `tests/EndToEnd/fog/*`, `FogLiveServerTests`, `FogPublisherLiveTests` | Mêmes opérations contre un vrai serveur FOG 1.8.1 jetable (tests ignorés sans les variables `NTLIKE_FOG_*`). |

## 1. Place dans le plan de construction

Les planificateurs sont **purs** : ils ne lisent ni le disque ni le registre. Les vérifications de fichiers passent par
`context.Inputs` (MSI du client FOG, certificat, logiciels des snapins, image de démarrage WDS, composants de l'ADK) ;
quand `Inputs.IsAvailable` est faux, la présence est supposée et vérifiée à l'exécution. Les chemins du preset sont
développés par `context.ExpandTokens` ; un jeton invalide (par exemple `{mount}` hors d'une image montée) donne un
problème de gravité Erreur au lieu d'une exception.

`PlanBuilder` appelle trois méthodes de `DeploymentPlanner` :

| Méthode | Moment | Étapes produites |
|---|---|---|
| `ApplyToImage(context)` | chaque édition d'installation montée (cible `Install`) | `install#n:fog-client` : copie du MSI du client FOG (et du certificat de l'autorité) dans `Windows\Setup\NTLike\Deploy\FOG` ; ajout d'un `PostSetupHook` dans `context.Contributions`. Rien pour WinRE ni boot.wim. |
| `ApplyToBootImage(context)` | chaque cible boot.wim | Rien pour les index du boot.wim du support (`BootWinPE`, `BootSetup`) : le kit a sa propre image (section 5.4), ce qui évite aussi de copier un mot de passe intégré à `startnet.cmd` dans l'ISO produite. Étapes uniquement pour une cible `Kit`. |
| `CreateArtifacts(context)` | une fois, en fin de plan (après l'ISO) | Artefacts sous `{output}` (section 2). |

Ordre des étapes de `CreateArtifacts` :

1. kit réseau : `net-share`, `net-stage-image`, `net-winpe-files`, construction du WinPE (`net-kit-media`,
   `net-kit-mount`, `net-kit-components`, pilotes, `net-kit-startnet`, `net-kit-commit`, `net-kit-unmount`, `net-kit-iso`), `net-readme` ;
2. FOG : `fog-capture-kit`, `fog-ipxe`, une étape `fog-snapin` par logiciel, `fog-snapins-manifest` ;
3. WDS : `wds-scripts` ;
4. `net-publish` (copie du partage préparé vers `Deployment.Network.SharePath`) ;
5. `wds-run` : une étape par script WDS si `RunImport` ;
6. `fog-publish` (phase `Publish`) si `Fog.Publish.Enabled` : section 3.6.

Cet ordre garantit que le WinPE du kit existe avant l'import WDS de l'image de démarrage et que le partage est publié
avant les imports. Les étapes `fog-snapin`, `net-kit-iso`, `net-publish`, `wds-run` et `fog-publish` sont en `OnFailure = Continue`
(elles n'invalident pas l'image produite) ; les autres arrêtent le plan.

Le kit n'est pas une cible fournie par `PlanBuilder` : `NetworkKitPlanner` crée sa propre `ImageTarget`
(`Kind = Kit`, portée `kit#1`, image `{output}\NetworkKit\Media\sources\boot.wim`, montage `{workspace}\Mount\Kit`) et
l'affecte à `context.Target` le temps de planifier le kit (restaurée dans un `finally`). Une étape sans portée vérifie
d'abord ce dossier de montage (local, NTFS, vide) : le retour arrière ne démonte donc jamais l'image d'un autre, restée
dans `Mount\Kit`. `net-kit-mount` ouvre ensuite la portée (retour arrière : `/Unmount-Image /Discard`), `net-kit-commit` enregistre l'image et `net-kit-unmount` ferme la portée. Les pilotes destinés aux
images de démarrage sont ajoutés par `DriverPlanner.AddDrivers` (module des pilotes) quand le kit vient de l'ADK, ou
quand l'index 1 du boot.wim du support n'a pas été traité par le plan.

## 2. Artefacts produits

`{output}` = `Workspace\Output` (`WorkspaceLayout.OutputDirectory`). Encodages imposés : `.ps1` UTF-8 avec BOM et
CRLF, `.cmd` et scripts diskpart ASCII et CRLF, `.ipxe` ASCII et LF, `.json` et `.xml` UTF-8 sans BOM, `README.md`
UTF-8 avec BOM.

```
{output}\
  FOG\
    CaptureKit\  prepare-capture.ps1, clone-cleanup.ps1, unattend-sysprep.xml, fog-image.json, fog-ca.crt, README.md
    Ipxe\        ntlike-winpe.ipxe, pxemenuoptions.json, README.md
    Snapins\     <logiciel>\ (fichier, ntlike-install.cmd), <logiciel>.zip, snapins.json, README.md
  WDS\           Import-NtlikeInstallImage.ps1, Import-NtlikeBootImage.ps1, Set-NtlikeWdsClientUnattend.ps1,
                 NTLike-ImageUnattend.xml, NTLike-WdsClient.xml, README.md
  NetworkKit\
    Share\       Scripts\deploy.cmd, Scripts\diskpart-uefi.txt (et diskpart-bios.txt), Images\install.wim,
                 Drivers\Common\, Drivers\README.txt, Unattend\unattend.xml
    WinPE\       startnet.cmd (copie de celui intégré au WinPE)
    Media\       support WinPE (Boot, EFI, bootmgr, sources\boot.wim)
    NTLike-WinPE.iso
    README.md
```

Les fichiers présents dépendent des options (par exemple pas de `Unattend\unattend.xml` si le fichier de réponses
est intégré à l'image, pas d'ISO sans oscdimg). `DeploymentLayout` expose ces chemins pour la CLI et l'interface
(`FogDirectory`, `FogCaptureKitDirectory`, `FogIpxeDirectory`, `FogSnapinsDirectory`, `WdsDirectory`,
`NetworkKitDirectory`, `NetworkKitShareDirectory`, `NetworkKitMediaDirectory`, `NetworkKitBootImage`,
`NetworkKitWinPEFilesDirectory`, `NetworkKitIso`, `ShareImageRelativePath`, `ProducedInstallImage`) ainsi que les
noms de fichiers (constantes `*FileName`).

## 3. FOG

### 3.1 Client de l'API REST v1 (`FogApiClient`)

Client asynchrone de l'API v1 de FOG 1.8 (`{racine web}/api/v1/`), utilisable par la CLI et l'interface (il n'est pas
appelé pendant la planification).

- **Adresse** : `FogServerAddress.Parse("https://fog.exemple.local/fog")` normalise la racine web et la base de l'API ;
  `ServerUrl`, `ApiBaseUri`, `CaCertificateDerUri`.
- **Authentification** (`FogCredentials`, choisie par `FogCredentials.FromPreset` selon `FogOptions.AuthMode`) : jeton
  porteur `fog_…` (`Authorization: Bearer`, recommandé), OAuth 2 `client_credentials` (`POST oauth/token`, jeton mis
  en cache et renouvelé `TokenRefreshMargin` avant expiration, une seule nouvelle demande après un 401) ou paire
  historique `fog-api-token` + `fog-user-token`. Les secrets restent des `SecretValue` jusqu'à l'envoi ; `ToString()`
  ne montre jamais leur valeur.
- **HTTPS** : le constructeur refuse d'envoyer des identifiants en HTTP sauf `AllowInsecureHttp` (avertissement
  consigné ; FOG 1.8 répond d'ailleurs `auth.tls_required`). `IgnoreCertificateErrors` est déconseillé et ignoré si une
  empreinte est épinglée.
- **Épinglage de l'autorité de FOG** : `CaFingerprint` (SHA-256 de la ligne Root de FOG Configuration > Certificates)
  et/ou `CaCertificatePath`. `FogApiClient.CreateAsync` télécharge `management/other/ca.cert.der` si seule l'empreinte
  est connue et refuse un certificat d'empreinte différente (`FogCertificateException`) ; le gestionnaire HTTP valide
  ensuite la chaîne du serveur contre cette racine (`FogCertificatePinning`). `ReadPublishedAuthorityAsync` lit
  l'autorité publiée (`FogPublishedAuthority` : `Fingerprint`, `Name`, `ExpiresAt`) sans prouver son origine : une
  interface peut la proposer, mais l'utilisateur doit la comparer avec celle qu'affiche FOG avant de l'épingler.
- **Robustesse** : pas de redirection automatique, nouvelles tentatives sur 429 et 503 en respectant `Retry-After`
  (`MaxRetries` = 3, `MaxRetryDelay` = 30 s), en-tête `Idempotency-Key` sur les POST, pagination suivie par
  `links.next` uniquement s'il reste sur l'API du serveur configuré (les identifiants ne partent jamais vers une autre
  origine ; 200 pages au plus, boucle détectée), recherche par nom avec repli en filtrage local. Le routeur de FOG ne
  décode pas le chemin : `Search*Async` ne passe par `{classe}/search/{terme}` que si le terme n'a rien à encoder, sinon
  la liste complète est filtrée ici.
- **Erreurs** : `FogApiException` (réponse RFC 9457 ou erreur OAuth : `StatusCode`, `Code` stable — voir
  `FogProblemCodes` —, `Detail`, `Instance`, `RequestId`, `Errors`, `RetryAfter`, `RequiredScope`), message français
  sans secret. Avant de créer une tâche, le client vérifie l'hôte, son image (présente, activée) et l'absence de tâche
  active, et lève `FogPreconditionException` (`FogPreconditionReason`) : le serveur renverrait sinon une erreur 500 au
  détail masqué. Un échec de connexion lève `FogConnectionException` (dérivée de `HttpRequestException`) : message
  français qui dit quoi vérifier (nom, port, délai, protocole), `IsCertificateError` si le certificat du serveur a été
  refusé, avec la cause (autorité inconnue, autre autorité que celle épinglée, nom différent).
- **Opérations** : `TestConnectionAsync` (`Version`, `ServerName`), `GetSystemInfoAsync`, `WhoAmIAsync` (identité du
  **serveur**, pas du compte : la route sert surtout à vérifier les identifiants) ; images (`List`, `Search`, `Get`,
  `FindImageByName`, `CreateImageAsync(FogImageDefinition)`, `Update`, `Delete`) ; hôtes (`List`, `Search`, `Get`,
  `FindHostByName`, `FindHostByMacAsync`, `RegisterHostAsync(FogHostRegistration)`, `UpdateHostAsync(FogHostUpdate)`,
  `Delete`) ; groupes, snapins (`UploadSnapinAsync`, multipart `snapin/createwithfile`), stockage, référentiels ;
  tâches (`CreateCaptureTaskAsync`, `CreateDeployTaskAsync`, `CreateHostTaskAsync`, `DeployToGroupAsync`,
  `Cancel*Async`, `ListActiveTasksAsync`, `WaitForTaskAsync` avec `IProgress<FogTaskProgress>`) ; menu iPXE
  (`ListPxeMenuEntriesAsync`, `FindPxeMenuEntryAsync`, `Create`, `Update`, `UpsertPxeMenuEntryAsync`). Suite en section 3.7.
- **Délai** : `RequestTimeout` vaut pour chaque requête, allongé selon la taille d'un fichier envoyé (128 Kio/s au moins).

Exemple (commande `fog` de la CLI ou page FOG de l'interface) :

```csharp
var options = FogApiClientOptions.FromPreset(preset.Deployment.Fog, secrets, warning: message => log.Warning(message));
using var fog = await FogApiClient.CreateAsync(options, cancellationToken);
var connection = await fog.TestConnectionAsync(cancellationToken);           // version, nom du serveur
var host = await fog.FindHostByMacAsync("AA-BB-CC-DD-EE-FF", cancellationToken)
    ?? throw new InvalidOperationException("Hôte FOG inconnu.");
var taskId = await fog.CreateCaptureTaskAsync(host.Id!.Value, cancellationToken: cancellationToken);
var result = await fog.WaitForTaskAsync(taskId, progress, timeout: TimeSpan.FromHours(2), cancellationToken: cancellationToken);
```

Les fichiers JSON du kit sont directement des corps de requête : `fog-image.json` (`POST image`),
`pxemenuoptions.json` (`POST pxemenuoptions`) et les entrées de `snapins.json` (champs de `snapin/createwithfile`).
Pour les recréer côté CLI : `FogImageDefinition.FromOptions(...)`, `FogPxeMenuEntryDefinition` avec
`FogIpxe.WimbootScript(...)`, `FogSnapinUpload`.

### 3.2 Client FOG dans l'image (`FogClientPlanner`)

Activé par `Deployment.Fog.Enabled` et `InstallClient`.

- **Source du MSI** : `ClientMsiPath` (copié dans `Windows\Setup\NTLike\Deploy\FOG`) ou `ClientDownloadUrl`
  (téléchargé pendant la post-installation ; empreinte `ClientMsiSha256` vérifiée, obligatoire en HTTP). Pris en HTTPS sur le serveur FOG lui-même, il est
  téléchargé en contrôlant l'autorité de FOG (`CaFingerprint` ou `CaCertificatePath`), comme dans le kit de capture.
- **Agent FOG** (`ClientKind = Agent`, MSI x64, service `fog-agent`) : propriétés MSI `SERVER`, `CA` (certificat copié
  dans l'image) et/ou `CAFINGERPRINT`, `TOKEN` (jeton d'inscription `AgentEnrollmentToken`, facultatif).
  **Client historique** (`Legacy`, service `FOGService`) : `WEBADDRESS`, `WEBROOT`, `HTTPS`, `USETRAY`.
  `ClientServerAddress` remplace le nom d'hôte du serveur vu par le client.
- **Extrait de post-installation** (`PostSetupHook`, `ContinueOnError = true`) : étape `Final`, ordre 900 avec
  `DelayClientUntilSetupComplete` (après les logiciels et la jonction au domaine), sinon `BeforeSoftware`, ordre 100.
  Il attend le réseau, lance `msiexec` par `Invoke-NtlikeProcess` (codes 0, 3010, 1641 ; redémarrage demandé si
  nécessaire), vérifie la présence du service, supprime le MSI téléchargé. Le MSI du client historique installe
  `FOGService` sans le démarrer : l'extrait remet son démarrage automatique différé
  (`sc.exe config FOGService start= delayed-auto` ; `Set-Service` de Windows PowerShell 5.1 ne connaît pas ce type) puis le
  démarre. L'agent `fog-agent` garde le démarrage automatique (`auto`) de son propre MSI.
- **Jeton** : `ContainsSecret = true` quand un jeton est intégré, et `Invoke-NtlikeProcess -SensitiveArguments` : ni la
  ligne de commande de `msiexec` ni sa sortie ne sont journalisées. Le journal MSI détaillé, qui reprend cette ligne de
  commande, est d'abord écrit dans `Scripts\Secrets` (réservé à SYSTEM et aux Administrateurs) ; seule sa copie sans le
  jeton arrive dans le dossier des journaux (`fog-client-install.log`), même après un échec. Une étape sensible masque aussi
  le message de l'exception : l'extrait en écrit lui-même la cause, sans le jeton.
- **Linux** (`LinuxFogClientModule`, `Templates/Linux/common/fog-client.sh`) : l'agent est un seul programme, posé dans l'image avec son
  autorité et son jeton dans `/var/lib/fog-agent` (0700) et une unité qui attend la fin du premier démarrage. Le client historique demande
  Mono et le serveur : il s'installe au premier démarrage.
- **Jonction au domaine déléguée** (`Domain.Mode = FogClient`) : `NTL-FOG-027` (informations à renseigner dans FOG) ou
  `NTL-FOG-026` si le client n'est pas installé.

### 3.3 Kit de capture (`{output}\FOG\CaptureKit`)

`GenerateCaptureKit` (par défaut). `prepare-capture.ps1` (Windows PowerShell 5.1) :

1. vérifications : droits d'administrateur, compte (voir ci-dessous), BitLocker, fichier de réponses ;
2. avec `-CreateCaptureTask` : hôte retrouvé par ses adresses MAC (entre plusieurs, celui dont la MAC principale est là, comme
   `getHostByMacAddresses` de FOG ; MAC principale absente : confirmation, ou `-Force`), image associée ou créée d'après
   `fog-image.json`, aucune tâche active, puis création de la tâche de capture (type 2). Le jeton d'API est demandé (ou lu dans la
   variable d'environnement `NTLIKE_FOG_TOKEN`) et n'est jamais écrit sur disque. Un certificat que Windows ne reconnaît
   pas est contrôlé d'après l'autorité de FOG : `fog-ca.crt` (copie de `CaCertificatePath`) ou celle que le serveur publie,
   comparée à `-CaFingerprint` (`CaFingerprint` par défaut). La racine et le nom du serveur doivent correspondre ; rien
   n'entre dans le magasin de certificats de Windows. `-IgnoreCertificateErrors` ne sert que sans autorité ;
3. client FOG : arrêt du service, suppression de l'identité de l'agent (chaque clone se réinscrit) et, avec
   `DelayClientUntilSetupComplete`, désactivation du service et réactivation depuis `SetupComplete.cmd`, avec le type de
   démarrage d'origine (`start= auto` pour `fog-agent`, `start= delayed-auto` pour `FOGService`). L'agent attend lui-même la
   fin de l'installation, mais cela ne suffit pas : il cherche `ImageState` dans `SYSTEM\Setup\State` et la considère comme
   terminée si la valeur est absente, alors que Windows l'écrit, semble-t-il, dans
   `SOFTWARE\Microsoft\Windows\CurrentVersion\Setup\State` (non vérifié) ;
4. tâche `\NTLike\ResetBase` encore enregistrée (`updates.resetBaseAtFirstStart`) : lancée, et sa fin attendue. Si elle reste
   (redémarrage dû, échec), elle est désactivée, son compteur d'essais est effacé et `SetupComplete.cmd` la réactive sur le clone ;
5. fichiers de réponses (ci-dessous) ;
6. `sysprep /generalize /oobe /shutdown /unattend:<unattend-sysprep.xml>` (`-Reboot`, `-SkipSysprep`, `-AnswerFile`).

**Compte** : le script se lance depuis la session d'un administrateur, dans une console élevée, jamais depuis un snapin
FOG, une tâche planifiée SYSTEM ou SetupComplete. Microsoft ne prend pas en charge sysprep sous le compte système local
(Windows 11 24H2 et 25H2, Windows Server 2025 : l'inscription de certains paquets AppX est ignorée, `explorer.exe`, le menu
Démarrer et Paramètres peuvent ensuite échouer). Sous SYSTEM (`S-1-5-18`), le script s'arrête avant toute modification, sauf
avec `-SkipSysprep`. Le README du kit le rappelle ; un script ou un logiciel de la phase SetupComplete, ou un snapin, qui le lance
est signalé (`NTL-POST-042`).

**SetupComplete.cmd** : rien n'est exécuté après `exit`. Les lignes de réactivation sont donc insérées avant la ligne
`exit` ou `goto :eof` qui termine le fichier (celui de NTLike finit par `exit /b 0`), sinon ajoutées à la fin ; un `exit`
ou un `shutdown` situé plus haut donne un avertissement. Le reste du fichier est réécrit octet pour octet et une seconde
exécution n'ajoute rien. Windows n'exécute pas SetupComplete.cmd avec une clé du canal OEM (`NTL-POST-033`) : la tâche
SYSTEM `\NTLike\CloneSetup`, créée avant sysprep à partir d'un fichier XML (elle démarre donc aussi sur batterie), exécute les mêmes
lignes au premier démarrage du poste, une fois l'installation finie.

Les lignes ajoutées supposent que Windows exécute SetupComplete.cmd à chaque déploiement d'une image passée par
`sysprep /generalize /oobe` (non vérifié sur un poste réel).

**Fichiers de réponses** : la post-installation s'exécute sur la machine de référence, puis PostSetup.ps1 est supprimé ; elle ne
peut donc pas nettoyer les postes déployés.

- Avant sysprep, les anciennes copies de la machine de référence sont supprimées (mêmes emplacements que la post-installation,
  sous-dossiers de `Panther` et de `Sysprep` compris, sauf le fichier passé à sysprep) : elles seraient capturées avec l'image, et une copie de `Panther\Unattend` passerait avant celle de
  sysprep dans l'ordre de recherche de Windows.
- Le fichier de réponses de sysprep contient les commandes de première session du preset : FirstLogon.ps1, qui les lance sur la machine de
  référence, n'existe pas sur un clone.
- `clone-cleanup.ps1` (`PostSetupScriptGenerator.CloneScript`, mêmes fonctions que la post-installation) est copié dans l'image
  (`Setup\Scripts\NTLikeClone.ps1`). SetupComplete.cmd le lance avant de réactiver le client FOG (qui peut redémarrer le poste), puis
  `\NTLike\CloneSetup` à chaque démarrage, 30 minutes après une ouverture de session et toutes les heures ensuite. Il masque les mots de
  passe dès la fin de l'installation, supprime les copies après la première ouverture de session (aussitôt sans `FirstLogonCommands`,
  `LogonCommands` ni `AutoLogon`), supprime le secret LSA de l'ouverture automatique après la dernière, écrit ce qui reste dans
  `CloneSetup.log`, puis la tâche et ses fichiers disparaissent. Sans `PostSetup.CleanupAnswerFiles`, il n'est là que pour une ouverture
  automatique. Rien n'est ajouté avec `-SkipSysprep`.

**Jonction et noms** : pour la même raison, une jonction `PostSetup` et un modèle de nom (`Pattern`) ne concernent que la machine
de référence (`NTL-FOG-123`, `NTL-FOG-124`) ; le README du kit le rappelle. `NTL-FOG-124` dit aussi qu'un nom demandé est remplacé par le client FOG,
avec ou sans capture.

**Nom des postes** : si `FOG_CHANGE_HOSTNAME_EARLY` est actif sur le serveur (valeur par défaut), FOS écrit le nom de l'hôte
dans la ruche SYSTEM du disque déployé, avant le premier démarrage. Seules les valeurs de `ControlSet001` sont écrites
(`CurrentControlSet` n'existe pas dans une ruche hors ligne) et seulement pour les systèmes Windows de FOG. Pour une image
enregistrée avec le système « Other » (`osID` 99), FOS n'écrit rien et refuse la capture et le déploiement d'une image
redimensionnable (type 1, celui de NTLike par défaut) : le validateur le signale (`NTL-FOG-122`) et le README aussi.
Il n'est pas vérifié que ce nom survive à la phase specialize d'une image généralisée.

`unattend-sysprep.xml` vient du générateur de fichiers de réponses (scénario `Sysprep`) ou d'un fichier personnalisé
copié tel quel ; il est marqué `Sensitive` et signalé (`NTL-FOG-021`) s'il contient, ou peut contenir, des mots de passe, des
identifiants ou une clé de produit non publiée (section 7).

### 3.4 Entrée de menu iPXE (`{output}\FOG\Ipxe`)

`GenerateIpxeMenu`. `ntlike-winpe.ipxe` démarre le WinPE du kit par le wimboot fourni par FOG 1.8 :

```
kernel ${boot-url}/service/ipxe/wimboot
initrd ${boot-url}/ntlike/BCD BCD
initrd ${boot-url}/ntlike/boot.sdi boot.sdi
initrd ${boot-url}/ntlike/boot.wim boot.wim
boot || goto MENU
```

La base des fichiers est `IpxeFilesBaseUrl` (sinon `${boot-url}/ntlike`) ; le script se termine obligatoirement par
`boot || goto MENU` (FOG ajoute ses lignes après). `pxemenuoptions.json` est le corps de `POST pxemenuoptions`
(nom `IpxeMenuEntryName`, libellé `IpxeMenuDescription`, visible pour tous les hôtes). Le README indique les fichiers
à héberger (`FogIpxe.HostedFiles`, tirés de `NetworkKit\Media`) et les deux méthodes : média WinPE téléversé dans FOG
(Imaging > Boot > WinPE Boot Media, FOG écrit alors lui-même le script) ou fichiers sur un serveur web.

### 3.5 Snapins (`{output}\FOG\Snapins`)

`GenerateSnapins`. Chaque logiciel de la post-installation, quel que soit son type, devient un paquet zip (`packtype` = 1), sauf avec
`Snapin = Never` ; avec `Only`, il n'est installé que par le snapin. `FogSnapinPackage` décrit le paquet, `FogSnapinContent` le
compose, pour les fichiers comme pour la publication :

| Entrée | Contenu |
|---|---|
| `ntlike-install.cmd` | Lance le script avec le PowerShell 64 bits (le client historique de FOG est un programme 32 bits). |
| `ntlike-install.ps1` | Moteur de la post-installation pour ce seul logiciel : conditions, détection, arguments secrets, dossier de travail, délai, codes de retour (`PostSetupScriptGenerator.StandaloneScript`). Il ne contient aucune date : il ne change qu'avec le preset. |
| `Scripts/Secrets/…` | Arguments secrets, réservés à SYSTEM et aux administrateurs dès l'extraction, supprimés après l'installation. Ils sont lisibles sur le serveur FOG (`NTL-FOG-036`). |
| `Files/…` | Installateur : fichier, dossier entier (`CopyWholeFolder`) ou ce que `Embed` a récupéré. Une étape `fog-snapin-download` le récupère avant le paquet ; en cas d'échec, le poste le télécharge lui-même. |

Un snapin s'installe une fois par ordinateur, sous le compte SYSTEM, sans session ouverte, quelle que soit la phase du logiciel
(`NTL-FOG-035`). Codes rendus à FOG : 0 (installé, déjà présent ou non concerné), 3010 (redémarrage attendu), 1618 (FOG relance
plus tard), sinon le code de l'installateur.

Pour une image Linux, chaque logiciel du preset devient aussi un paquet : `ntlike-install.sh` (`rw` = `/bin/bash`, `os` = `linux`), avec les
mêmes fonctions, conditions et codes de retour que dans l'image.

Contraintes de FOG 1.8.1 et de ses deux clients :

- le client historique extrait le paquet dans un dossier du nom du snapin et développe les variables `%…%` de la commande :
  `SnapinName` écarte les caractères interdits et borne la longueur ;
- il ignore les codes de retour pour le redémarrage : `RestartAfter = Always` passe aussi par l'action `reboot` du snapin ;
- l'agent actuel ne reconnaît un dossier du zip qu'à son `/` final ;
- le serveur refuse un nom de fichier qui contient « ssl » : `FileBaseName` le coupe.

L'action `FogSnapinPackAction` écrit le paquet. Un script exporté la remplace par
`ntlike fog artifacts <preset> --only snapins --item N`.

`snapins.json` donne les champs de `POST snapin/createwithfile` (`multipart/form-data`, le nom allant dans `snapin` et le fichier
dans `snapinfile`) :

| Champ | Valeur |
|---|---|
| `rw`, `rwa` | `cmd.exe`, `/d /s /c ""[FOG_SNAPIN_PATH]\ntlike-install.cmd""` |
| `timeout` | Délai du logiciel plus une heure, en secondes (le moteur arrête lui-même l'installateur) ; 0 sans délai |
| `action` | `reboot` avec `RestartAfter = Always` |
| `isEnabled`, `toReplicate` | `1` : sans eux, FOG crée un snapin désactivé et non répliqué |
| `os` | `windows` |
| `returnCodes` | Une ligne par code : `0=success`, `1618=retry`, `3010=reboot` ; tout autre code est un échec |

### 3.5 bis Rapports des ordinateurs (`Deployment/Reports`)

`PostSetup.Report`. `ComputerReport` est le format commun (JSON, `format` = 1, `kind` = `ntlike-computer`), écrit sur l'ordinateur et relu ici.

| Élément | Rôle |
|---|---|
| `ComputerReportScript` | `Setup\NTLike\Report\Report.ps1` : écrit `Report.json`, le dépose dans le dossier, gère la tâche `\NTLike\Report`. |
| `FogReportSnapin` | Paquet « NTLike - Rapport - *preset* ». Windows : lance le script de l'image, sinon celui du paquet. Linux : `report.sh` (`LinuxReportScript`). Publié même sans `UploadSnapins`. |
| `FogReportSource` | Lit les rapports dans FOG et demande de nouveaux (`RequestAsync`). |
| `FolderReports` | Lit un dossier. |
| `ComputerReportReview` | Écarts avec le preset et l'hôte de FOG ; un ordinateur conforme passe « à vérifier », jamais l'inverse. |
| `ComputerReportText`, `ComputerReportExport` | Textes, CSV et HTML. |
| `ImageReports` | Rapport de la construction, par l'identifiant de `BuildIdentity`. |

Déclenchements de `Report.ps1` : `Register` (début de la phase système : la tâche existe même si la phase est coupée), `PostSetup` (sa fin), `Task`
(démarrage, session, puis tous les quarts d'heure ; la tâche se retire quand plus rien n'attend, ou après 31 jours), `Snapin`, `Request` (par défaut)
et `Prepare` (avant sysprep, même avec `-SkipSysprep` : les clones ne prennent pas les étapes, les journaux ni les secrets de la machine de référence
pour les leurs). Après `Prepare`, la tâche attend un autre démarrage de Windows ; au premier rapport du clone, elle est refaite pour que le mois
commence au déploiement.

Le rapport n'est pas définitif : une semaine tant qu'une raison peut disparaître sans laisser de trace (client FOG arrêté, canal sécurisé,
périphérique, secret), un jour quand FOG peut encore donner un nom, et tant qu'aucun utilisateur n'a rendu le résultat de sa phase
(`UserFirstLogon.result.json` de son profil, dont seuls les noms du preset et leur état sont lus).

`Deferred.ps1` garde dans `Deferred.result.json` le résultat des logiciels repris lors de ses passages précédents. Deux logiciels du même nom : le
pire résultat de la phase compte.

Le rapport dans FOG 1.8.1 :

- l'agent garde les 4096 derniers octets de la sortie du snapin, que FOG range dans `snapinTasks.stReturnDetails` (`details` dans l'API). Le script
  écrit une ligne lisible, puis `NTLIKE-RAPPORT:1:<JSON compressé, Base64>:FIN`, 3600 caractères au plus : ce qui dépasse part dans l'ordre journal,
  messages, logiciels installés, phases (`cut` dit jusqu'où) ;
- le client historique n'envoie que le code de sortie : le script poste lui-même `exitdesc` à `service/snapins.checkin.php` avec les variables
  `FOG_URL`, `FOG_SNAPIN_TASK_ID` et `FOG_MAC_ADDRESSES` que ce client lui donne ;
- code 1618 (75 sous Linux) = `retry` : la phase système n'est pas finie, FOG garde la sortie et relance. Pas pour une attente plus longue (session,
  domaine, nom) : l'agent arrête la file des snapins de l'ordinateur jusqu'à son prochain passage ;
- `RequestAsync` lance le snapin du preset du rapport, sinon celui associé à l'hôte, sinon celui qui porte le nom de l'image, sinon le seul du serveur ;
- un snapin ne part pas tant que la tâche de déploiement est active ;
- la liste des hôtes ne donne ni `useAD`, ni `ADDomain`, ni `ADOU` : ils sont lus hôte par hôte, seulement si l'image n'attendait pas de domaine.

Les faits que l'agent envoie seul (`inventory`, `hostdirectory`) complètent un ordinateur sans rapport : modèle, série, domaine. Ils ne disent ni les
logiciels du preset, ni les pilotes manquants, ni les erreurs : un snapin ou un dossier est nécessaire.

« Sans rapport » : `host.deployed` est après la dernière sortie lue (dates du serveur, l'horloge de l'ordinateur n'y entre pas), et l'hôte a l'image
du preset, le snapin du rapport, ou l'a déjà exécuté.

### 3.6 Publication (`Fog.Publish`)

`FogPublishPlanner.Publish` ajoute l'étape `fog-publish` : une `FogPublishAction` (`HostedAction`, commande `fog publish`) dont les
détails nomment chaque élément. `FogPublisher` fait le travail, et sert aussi seul à la CLI et à l'interface :

```csharp
var options = FogApiClientOptions.FromPreset(preset.Deployment.Fog, secrets);
using var fog = await FogApiClient.CreateAsync(options, cancellationToken);
var inputs = FogPublishInputs.FromOutput(outputDirectory, presetDirectory, workspaceDirectory);   // fichiers de la construction, s'il y en a
using var publisher = new FogPublisher(fog, preset, inputs, secrets,
    token => FogWebSession.FromPresetAsync(preset.Deployment.Fog.Publish, options, null, token));
var preview = await publisher.PreviewAsync(progress, cancellationToken);      // n'écrit rien
var report = await publisher.PublishAsync(progress, cancellationToken);       // report.Items : une ligne par élément
```

Chaque objet est retrouvé par son nom. Seules les différences sont écrites, rien n'est supprimé, et une seconde publication ne
change rien, sauf le mot de passe de jonction : relancer suffit après une coupure. L'échec d'un élément n'arrête pas les suivants ; une connexion perdue ou une
annulation arrête tout.

| Élément | Comportement |
|---|---|
| Image | Créée complète. Une image existante ne reçoit que les valeurs données par le preset (et le système, s'il est connu). Sans `CreateImage`, elle est seulement cherchée ; si elle manque alors que la capture d'un Windows suit et qu'une inscription ou un groupe la demande, sa définition est créée. L'image d'un Linux est faite par l'étape d'avant : le contrôle préalable ne l'attend pas. |
| Snapins | Le nom du fichier sur le serveur porte l'empreinte du contenu : il n'est renvoyé que s'il change, sous un nouveau nom, puis désigné. Un installateur absent de l'ordinateur est repris du paquet de la construction. |
| Groupes | Créés s'ils manquent. Leurs hôtes reçoivent l'image, les snapins, les arguments du noyau et, avec `GroupActiveDirectory`, la jonction au domaine. Le mot de passe est renvoyé à tous les hôtes à chaque fois. |
| Active Directory | Réglages `FOG_AD_DEFAULT_*`. Le mot de passe est renvoyé à chaque fois : FOG ne le restitue pas. Il compte comme une différence (« mot de passe envoyé »). |
| WinPE | Envoyé par l'interface web, fichier par fichier selon son SHA-256, puis désigné par l'entrée de menu. |
| Inscription | Nom avec `*` : profil d'inscription, actif seulement une fois ses groupes donnés. Sinon (`{SYSSERIAL}`, `MAC`) : réglages `FOG_QUICKREG_*` et entrée `ntlike.reg.<identifiant>`. L'entrée du même identifiant dans l'autre mode est masquée et n'est plus par défaut ; le profil est désactivé, ou `FOG_QUICKREG_IMG_WHEN_REG` arrêté si aucune autre entrée `ntlike.reg.*` ne l'emploie. |
| Entrée par défaut | FOG retient celle du plus grand numéro parmi les entrées marquées : les suivantes sont démarquées, et l'entrée passe au menu principal. Celle qui est en vigueur est ensuite jugée (`WarnDefaultRegistrationAsync`) : `mode=autoreg` efface un poste inconnu si l'entrée lui est visible, le menu montré avec une durée, `FOG_REGISTRATION_ENABLED` actif, et si les réglages `FOG_QUICKREG_*` ou le profil de `regprofile=` déploient une image. Un profil lié à un réseau de FOG n'est pas considéré. |
| Menu | Réglages `FOG_PXE_MENU_*`, `FOG_NO_MENU` et méthodes de démarrage sur le disque. |

`FogWebSession` ouvre l'interface web avec `Publish.UserName` et `Publish.Password`, pour ce que l'API de FOG 1.8.1 ne permet pas :
envoyer un WinPE, lire les snapins d'un groupe, donner des groupes à un profil d'inscription, lire la place des nœuds.

Avant la construction, `CheckAsync` signale tout ce qui empêcherait la suite :

| Opération | Contrôles |
|---|---|
| Publication | Connexion, certificat, compte ; ce que l'aperçu refuse déjà ; droits d'écriture nécessaires aux différences trouvées ; session web si elle sert ; groupe de stockage ; place des nœuds (avertissement). |
| Pilotes par modèle | Clé SSH du serveur, compte, dossier inscriptible (sinon `sudo`), place contre la taille des dossiers locaux. |
| Image sans machine | Image protégée ; nœud de stockage du groupe, et accès SSH qui y mène ; compte, dossier inscriptible, place pour ce qui reste à envoyer. |
| Capture | Hyper-V, son service et son commutateur, nom de la machine ; connexion, compte, image protégée ou désactivée, groupe de stockage, nom d'hôte et droits FOG. |

`FogApiClient.HasRightAsync` lit un droit sans rien écrire : FOG contrôle la permission avant de lire le corps, et refuse ensuite
celui qui n'est pas un objet.

### 3.7 Autres opérations

| Besoin | Membres |
|---|---|
| Tâches, maintenant ou planifiées | `LaunchTaskAsync(FogTaskTarget, FogTaskOptions, FogTaskSchedule?)`, `CancelTasksAsync`, `ListScheduledTasksAsync`, `CancelScheduledTaskAsync` ; cron à l'heure du serveur FOG ; l'image choisie pour un hôte est d'abord écrite sur sa fiche, puis relue sur la tâche |
| Suivi | `ListActiveTasksAsync`, `ListMulticastSessionsAsync`, `ListTaskHistoryAsync`, `ListHistoryAsync` |
| Groupes | `CreateGroupAsync`, `UpdateGroupAsync`, `DeleteGroupAsync`, `ListGroupHostIdsAsync`, `AddHostsToGroupAsync`, `RemoveHostsFromGroupAsync`, `AddSnapinsToGroupAsync` |
| Snapins et réglages | `UpdateSnapinAsync`, `UploadSnapinFileAsync`, `DeleteSnapinAsync`, `ListSettingsAsync`, `UpdateSettingAsync` |
| Import d'hôtes | `FogHostCsv.Parse`, `SuggestMapping`, `FogHostImporter.CheckAsync` puis `ApplyAsync` ; `DescribeIgnored` : ce qui n'est pas repris |
| État du serveur | `FogServerState.ReadAsync` : version, services, nœuds et leur place, autorité |
| Toute autre classe | `GetAsync`, `ListAllAsync`, `SearchAsync`, `CreateAsync`, `UpdateAsync`, `DeleteAsync`, `SendAsync(méthode, classe, id, json)` avec `FogClasses` (`software`, `bundle`, `hardwaremodel`…) |

**Export d'hôtes de FOG** : toutes les colonnes que l'API accepte sont envoyées, imprimantes et modules compris (modèle, architecture,
imprimantes et modules par leur nom). Un objet que le serveur n'a pas est laissé de côté avec un avertissement, comme le site et la
portée réseau, que l'API ne permet pas de donner par leur nom. Les états que le serveur relève lui-même (dernier contact, version de
l'agent, Secure Boot observé) sont ignorés sans avertissement. Un hôte mis à jour garde sa date et son auteur d'inscription. FOG
n'exporte ni mot de passe de jonction ni clé de produit.

### 3.8 Inscription, docks et mise en accord (`Fog/Registration`)

| Type | Rôle |
|---|---|
| `FogRegistrationPlugin` | Extension « ntlike » : code PHP commun (`Fog-PluginHook.php`, `Fog-Plugin.config.php`) et une règle par preset (`config/rules/<identifiant>.php`). |
| `FogPluginServer` | Installation par SSH (`Fog-InstallPlugin.sh`), activation par l'API, retrait. |
| `FogDocks` | `imageIgnore` et `clientIgnore` des adresses d'un hôte ; une autre adresse devient principale ; un dock seul n'est pas écarté. |
| `FogHostSync` | `CheckAsync` puis `ApplyAsync` : hôtes des groupes du preset, différences seules, relecture. Un hôte pas encore joint n'a le domaine que sous le nom voulu (`IsProvisional`, repris par la publication des groupes) ; `MissingGroups` : groupes absents du serveur. |
| `FogWindowsHost` | Script de FOS qui dépose nom et adresse de l'hôte dans Windows, pour `computerNameAddress: fogHost`. |

Décisions :

- **Règles en `.php`** : FOG publie le dossier d'une extension externe dans son arborescence web ; un `.json` serait lisible par tous.
- **`HOST_REGISTER`** est émis après l'enregistrement de l'hôte et avant sa tâche : le nom et l'image donnés par l'extension servent au premier
  déploiement. L'inscription complète, saisie à l'écran, n'est pas touchée.
- **Une règle par poste** : celle du preset qui publie son image (`image`), sinon une qui la cite (`images`), sinon une de ses groupes. Une image
  publiée n'a qu'une règle : `install.sh` retire les autres de même `image` (`FogPluginServer.ReplacedAsync` les annonce). FOG calcule le nom `MAC` ; l'extension met le bon ensuite.
- **Nom pris ou impossible** : nom de FOG gardé, domaine non donné, description marquée `[NTLike] a renommer : …`.
- **Extension absente** : `FogRegistrationPlugin.IsNeeded` dit si le nom, le domaine ou, avec un déploiement immédiat, le disque dépendent d'elle.
  `FogPublisher` la met alors en place en premier, et son échec arrête la publication. Sinon, l'extension absente est ignorée avec un avertissement.
  Sans accès SSH, chaque publication redemande son activation : FOG garde, active, la ligne d'une extension dont les fichiers ont été effacés, et ne
  le voit qu'à ce moment.
- **Installateur manuel** : `FogRegistrationPlugin.Installer`, pour la fenêtre ; le plan et `ntlike fog artifacts` écrivent les mêmes fichiers.
- **Aucun secret** : domaine, unité et compte viennent de `FOG_AD_DEFAULT_*`, que la publication règle par l'API.
- **Désactivée dans le preset** : la publication suivante retire sa règle. `fog plugin --remove` retire l'extension avec sa dernière règle.
- **Mise en accord** : ajoute et corrige, ne retire jamais une jonction. Un hôte dont l'adresse principale commence par `02:` n'est pas renommé.
- **Licence** : code écrit pour NTLike, mais la classe hérite de `\FOG\Base\Hook` et appelle des classes de FOG (`Group`, `Route`,
  `MACAddressAssociationManager`), sous GPL. À trancher par le propriétaire avant de distribuer l'extension seule.

## 4. Windows Deployment Services (`{output}\WDS`)

Activé par `Deployment.Wds.Enabled`. WDS est obsolète à partir de Windows Server 2028 (KB5129631) et, depuis les mises
à jour du 14 avril 2026 (KB5074952, CVE-2026-0386), ne remet plus de fichier de réponses aux clients non authentifiés :
NTLike recommande de n'utiliser WDS que pour démarrer le kit de déploiement réseau en PXE (`NTL-WDS-001`).

Scripts (Windows PowerShell 5.1, module `WDS` du serveur) :

| Script | Rôle |
|---|---|
| `Import-NtlikeInstallImage.ps1` | `ImportInstallImage` (par défaut) : copie du WIM dans `StagingPath` sur le serveur, création du groupe `ImageGroup`, lecture du `NAME` de l'index dans les métadonnées du WIM (exigé par `Import-WdsInstallImage -ImageName`), import, vérification. `NTLike-ImageUnattend.xml` est associé (`-UnattendFile`) ; s'il contient des mots de passe, seulement avec `AttachUnattendSecrets` (`NTL-WDS-005`). |
| `Import-NtlikeBootImage.ps1` | `ImportBootImage` : WinPE du kit (par défaut) ou `BootImagePath`, `Import-WdsBootImage`, `-SetAsDefault` (`wdsutil /Set-Server /BootImage`, x64). `NTL-WDS-006` à la planification si l'image est le boot.wim d'un support Windows (bloqué par WDS pour Windows 11). |
| `Set-NtlikeWdsClientUnattend.ps1` | `ConfigureClientUnattend` : copie de `NTLike-WdsClient.xml` dans `RemoteInstall\WdsClientUnattend` et `wdsutil /Set-Server /WdsUnattend /Policy:Enabled` (UEFI x64, BIOS x64 avec `IncludeBiosClients`). |

Paramètres communs : `-Server` et `-UseRemoting` (le travail est fait dans un bloc `Invoke-Command`, chemins résolus
sur le serveur) et `-Credential` ; les scripts d'import ont aussi `-Replace` et `-KeepStaging`.

L'image importée est celle que décrit `ImagePlanner.DescribeFinalInstallImage` (chemin, format, éditions et leurs index
après la finalisation). WDS n'importe que des .wim : l'édition d'un ESD ou de SWM est d'abord exportée dans `{output}\WDS`
(`NTL-WDS-009`). `InstallImageIndex` est un index **de
l'image produite**, renumérotée si `Output.RemoveOtherEditions` supprime des éditions ; sans valeur, c'est la première
édition traitée (`NTL-WDS-018` indique laquelle s'il y en a plusieurs). Un index qui ne désigne aucune édition, ou une
édition non traitée par le preset, est signalé (`NTL-WDS-018`).

**Mode « mains libres » (`AllowHandsFreeFunctionality`)** — clé
`HKLM\SYSTEM\CurrentControlSet\Services\WdsServer\Providers\WdsImgSrv\Unattend` (0 = sûr, 1 = non sûr, absente =
bloqué sur un serveur à jour) :

- tous les scripts lisent et affichent la valeur, sans la modifier ;
- `Set-NtlikeWdsClientUnattend.ps1` ne peut écrire 1 que si le preset contient `AllowHandsFreeOverride` **et** si
  l'administrateur lance le script à la main avec `-Force` ; le script affiche alors un avertissement encadré, journalise
  l'opération dans `%ProgramData%\NTLike\Logs\wds-handsfree.log` et redémarre `WDSServer` ;
- sans `AllowHandsFreeOverride`, le paramètre `-Force` n'existe pas ; `RunImport` ne passe jamais `-Force`.

`NTLike-WdsClient.xml` ne contient le compte (`ClientDomain`, `ClientUsername`, `ClientPassword`) qu'avec
`AllowHandsFreeOverride` (`NTL-WDS-004`) ; sinon le client WDS le demande. Il n'est lu que par le client WDS du programme d'installation
(boot.wim d'un support), que WDS bloque pour Windows 11 (`NTL-WDS-013`).

`RunImport` ajoute en fin de plan une étape `wds-run` par script (`& '<script>' -Replace`), en `OnFailure = Continue`.
Avec `-Replace`, la nouvelle image entre d'abord sous `<nom>-nouveau.wim` ; l'ancienne n'est retirée qu'ensuite, et reste si l'import échoue. WDS ne
renomme pas un fichier et en refuse deux du même nom : l'image est donc importée deux fois.
`-SetAsDefault` change l'image de démarrage par défaut de tout le serveur : il reste un choix de l'administrateur, dit par le README.
Un `Server` sans `UseRemoting` est alors atteint par PowerShell à distance (`NTL-WDS-007`). Sans `RunImport`, le README décrit
la commande à lancer sur le serveur.

## 5. Kit de déploiement réseau (`{output}\NetworkKit`)

Activé par `Deployment.Network.Enabled`.

### 5.1 Partage

`Share\` est préparé localement puis, avec `PublishToShare`, copié vers `SharePath` (`net-publish`). L'image est copiée
dans `Images\` (`StageImage`, nom `ImageFileName` avec l'extension du format produit, `NTL-NET-020` ; fichiers .swm compris ;
source : le chemin donné par `ImagePlanner.DescribeFinalInstallImage`), le fichier
de réponses dans `Unattend\unattend.xml` (sauf s'il est intégré à l'image), les pilotes par modèle sont à déposer dans
`Drivers\<SystemProductName>\` (pilotes communs : `Drivers\Common\`).

### 5.2 `startnet.cmd` (intégré au WinPE)

`wpeinit`, disposition du clavier (`KeyboardLayout`, sinon première disposition de `Unattend.InputLocale` au format
wpeutil), attente d'une adresse IPv4 (`NetworkTimeoutSeconds`, 10 à 3600 s), `net use` du partage (trois tentatives) :
compte `ShareUser` avec mot de passe demandé, ou intégré avec `EmbedSharePassword` (fichier marqué `Sensitive`,
avertissement `NTL-NET-004`), ou compte et mot de passe demandés si `ShareUser` est vide ; puis appel de
`Scripts\deploy.cmd`.

### 5.3 `deploy.cmd` (sur le partage)

Avec `CollectHardware`, `Scripts\materiel.vbs` écrit d'abord `Materiel\<modèle>_<adresse MAC>.materiel.json` (voir
`d-components-drivers-updates.md`) ; un échec est journalisé et n'arrête rien.

Choix de l'image d'abord : `Scripts\menu.txt` (écrit par NTLike, les éditions traitées ; une seule sans `ConfirmBeforeWipe`) puis
`Scripts\menu-local.txt` (à l'administrateur, jamais écrit), une image par ligne :
`titre|fichier du partage|index|fichier de réponses`. Le numéro n'est demandé que s'il y a plusieurs lignes ; Entrée choisit la
première, l'édition d'`ImageIndex`. Une image .swm est reconnue à son extension. Ensuite :

1. micrologiciel : `wpeutil UpdateBootInfo` puis `PEFirmwareType` (1 = BIOS, 2 = UEFI) ; arrêt si la disposition ne
   correspond pas, ou adaptation avec `AutoDetectFirmware` ;
2. disque : `Scripts\disks.vbs` (§ 5.5) applique `network.targetDisk`, écrit `disk.txt` et `partition.txt` dans WinPE, et montre chaque
   disque avec le motif de son rejet. Tout va aussi dans `deploy.log`. Code 10, disque certain : effacé sans question, sauf avec
   `ConfirmBeforeWipe` ; 11, à confirmer ; 12, à choisir au clavier ; 13, arrêt. Un numéro tapé repasse par le script, qui refuse le
   support d'installation et un lecteur vide. Sans VBScript ni WMI, diskpart montre les disques et l'opérateur choisit. Le kit ADK
   ajoute `WinPE-WMI`, `WinPE-Scripting` et `WinPE-StorageWMI` ; sans image construite, le README donne les commandes
   `Add-Package`. Prévoir un contrôle distinct de l'identité du poste sur le serveur PXE ;
3. `diskpart /s` : UEFI/GPT (EFI `S:`, MSR, Windows `W:`) ou BIOS/MBR (système actif `S:`, Windows `W:`), avec une partition
   de récupération `R:` à la suite pour `UefiGptWithRecovery` et `BiosMbrWithRecovery` (type GPT de Windows RE, ou `27` en
   MBR ; elle est aussi créée quand `AutoDetectFirmware` change de disposition) ; tailles reprises de
   `Unattend.EfiPartitionSizeMb`, `SystemPartitionSizeMb` et `RecoveryPartitionSizeMb` ;
4. `dism /Apply-Image` (index `ImageIndex` de l'image produite, `/SWMFile` pour une image découpée) ; un index absent de
   l'image, ou une édition que le preset ne traite pas, est signalé à la planification (`NTL-NET-021`) ;
5. pilotes du modèle (`SystemProductName` lu dans le registre du WinPE) puis pilotes communs (`dism /Add-Driver /Recurse`,
   échec non bloquant) ;
6. fichier de réponses copié dans `W:\Windows\Panther\unattend.xml` ;
7. Windows RE sur la partition de récupération (`Reagentc /Setreimage`) ;
8. `bcdboot W:\Windows /s S: /f UEFI|BIOS` ; avec `UseBootEx`, `/bootex` seulement si `W:\Windows\Boot\EFI_EX` existe
   et si la base db du micrologiciel contient « Windows UEFI CA 2023 » (`Get-SecureBootUEFI`, composants WinPE-PowerShell
   et WinPE-SecureBootCmdlets ajoutés au kit) ; `ForceBootEx` se passe de cette lecture ;
9. journal `X:\NTLike\deploy.log` (et journaux DISM), redémarrage (`AutoReboot`).

Les fichiers .cmd sont en ASCII (messages français sans accents) avec des fins de ligne CRLF ; les valeurs du preset
qui y sont écrites sont validées (caractères sûrs pour cmd.exe).

### 5.4 Construction du WinPE

Source (`KitImageSource`) : `Adk` (module WinPE de l'ADK : copie de `<arch>\Media` et de `winpe.wim`, équivalent de
copype), `MediaBootImage` (export de l'index 1 du boot.wim du support avec `/Bootable`, fichiers de démarrage du
support), `Auto` (ADK si disponible, sinon support), `None` (scripts et mode d'emploi seulement). Étapes : montage,
composants facultatifs `WinPEOptionalComponents` (ADK uniquement, paquets de langue en-us), pilotes, `startnet.cmd`,
démontage avec enregistrement, ISO `NTLike-WinPE.iso` par oscdimg (`-bootdata` BIOS + UEFI, UEFI seul pour ARM64 ;
`NTL-NET-027` sans oscdimg). Sans ADK ni support complet, le README détaille la construction manuelle.

### 5.5 Disque cible (`Deployment/Disks`)

Une seule règle, `TargetDiskOptions`, pour `network.targetDisk`, `unattend.targetDisk` et `fog.publish.targetDisk`.

| Fichier | Rôle |
|---|---|
| `TargetDiskRule` | La règle, pure : inventaire en entrée, décision et motif en sortie. Référence des essais. |
| `TargetDiskScript`, `Templates/Deployment/TargetDisk.vbs` | La même règle en VBScript et WMI. Les mêmes inventaires passent par les deux (`TargetDiskScriptTests`). |
| `SetupDiskScript` | Installation depuis un fichier de réponses (docs/dev/modules/c-unattend-domain.md, § 3.5). |
| `FogTargetDisk` | Champs d'un hôte FOG : `From(règle)`, `Parse(texte d'un CSV)`, `Text`, `Losses` (ce que FOG n'applique pas). |
| `FogDiskPreview` | Ce que montre la liste des postes, d'après l'inventaire de FOG. |
| `TargetDiskText` | Mots des pages, de la CLI et des messages. |

- **Pourquoi VBScript** : il est dans le WinPE de tous les supports ; PowerShell n'y est pas. `MSFT_Disk` manque dans le boot.wim des
  supports : sans lui, le bus, les secteurs et le type viennent de `Win32_DiskDrive`, le type des partitions de `diskpart` (lignes lues
  par leur forme, quelle que soit la langue). Restent inconnus un SSD SATA et le numéro de série de certains NVMe (`NTL-NET-029`, `NTL-UNATT-098`). Deux inventaires qui ne s'accordent pas = question.
- **Toujours écartés** : support d'installation (`PEBootRamdiskSourceDrive`, lecteur des fichiers, volume amovible avec
  `sources\boot.wim`), lecteur de taille nulle, USB, 1394, SD et VHD sans `AllowUsb`, disque plus petit que l'image déployée.
- **Toujours confirmés** : disque dynamique, membre d'un espace de stockage, d'un RAID logiciel ou d'un LVM, bus inconnu, hors ligne. Un volume
  illisible (BitLocker) est noté. Disque 4Kn : arrêt si la partition EFI fait moins de 260 Mo.
- **`KeepOtherPartitions`** : jamais de `clean`. Il faut une seule partition de Windows, une seule de démarrage, le bon style, assez de place
  et des volumes lisibles ; sinon, l'effacement complet est proposé et doit être confirmé.
- **FOG** : `smallsize=1`, `largesize=1`, `diskselect=multi` (« seulement s'il n'y en a qu'un ») dans `kernelArgs`, ou `kernelDevice` pour des
  numéros de série exacts (l'emporte sur les arguments ; sans correspondance, FOS s'arrête). FOG 1.8.1 ne transmet pas aux postes le
  `kernelArgs` de leur groupe : la publication écrit donc chaque hôte des groupes du preset, garde ses autres arguments et ne remplace jamais un disque déjà choisi.
  Revenir à `number` n'efface rien : la publication compte les hôtes qui gardent une règle.
- Essayé : ligne de démarrage d'un vrai serveur FOG 1.8.1 (`FogPublisherLiveTests`), choix du disque par le vrai FOS dans une machine QEMU à
  deux disques (SATA 6 Go, NVMe 3 Go). `tests/EndToEnd/Test-Disks.ps1` a installé Windows 11 25H2 sous Hyper-V avec le fichier de réponses : le
  plus petit de deux disques, et aucun effacé avec `only`. `diskpart` n'est essayé qu'avec des sorties simulées.

## 6. Options du preset

Les options sont décrites dans `DeploymentOptions.cs` (documentation XML). Ajouts de ce module, tous rétrocompatibles :

- `FogOptions` : `AllowInsecureHttp`, `AuthMode` (`FogAuthMode`), `OAuthClientId`, `OAuthClientSecret`, `OAuthScope`,
  `CaFingerprint`, `CaCertificatePath`, `ClientKind` (`FogClientKind`), `ClientDownloadUrl`, `ClientMsiSha256`,
  `AgentEnrollmentToken`, `IpxeFilesBaseUrl`, `IpxeMenuEntryName`, `IpxeMenuDescription`, `ImageCompression`, `Publish`,
  `Registration`, `Menu` (`FogAutomationOptions.cs`) ;
- `WdsOptions` : `ImportInstallImage` (vrai par défaut), `InstallImageIndex`, `StagingPath`, `BootImagePath`,
  `IncludeBiosClients` ;
- `NetworkDeployOptions` : `EmbedSharePassword`, `ConfirmBeforeWipe`, `AutoDetectFirmware`, `UseBootEx`, `ForceBootEx`, `BootCertificate`,
  `KeyboardLayout`, `WinPEOptionalComponents`, `KitImageSource` (`NetworkKitImageSource`), `StageImage`,
  `PublishToShare`, `NetworkTimeoutSeconds`.

Secrets du module (`SecretValue`) : `ApiToken`, `UserToken`, `OAuthClientSecret`, `AgentEnrollmentToken`, `Publish.Password`,
`Ssh.Password`, `ClientPassword` (WDS, écrit avec `AllowHandsFreeOverride`), `SharePassword`. Une résolution impossible donne
`NTL-SECRET-001`.

## 7. Sécurité

- **CVE-2026-0386** : aucun identifiant dans le fichier de réponses du client WDS sans `AllowHandsFreeOverride` ; écriture de
  `AllowHandsFreeFunctionality = 1` uniquement avec la double condition preset + `-Force` manuel ; NTLike ne l'écrit
  jamais lui-même.
- **REMINST** : WDS place le fichier de réponses de l'image sous `RemoteInstall`, lisible par tout utilisateur du
  domaine. Un fichier qui contient des mots de passe n'est donc associé qu'avec `AttachUnattendSecrets` (`NTL-WDS-005`) ; une
  clé de produit non publiée y est placée et signalée (`NTL-WDS-019`). Le fichier du client WDS, lisible sans
  authentification, ne la reçoit jamais (`NTL-UNATT-076`).
- **Fichiers sensibles** : les fichiers qui contiennent ou peuvent contenir un secret sont écrits
  (`WriteTextFileAction`) ou copiés (`CopyAction`) avec `Sensitive = true` et ne sont jamais journalisés : `startnet.cmd` avec
  mot de passe intégré, fichiers de réponses avec secrets, publication du partage qui en contient un. Aucun secret
  n'apparaît dans un commentaire, un titre d'étape ou un message de problème.
- **Secrets d'un fichier de réponses** : `AnswerFile.Secrets` distingue les mots de passe et identifiants, la clé de produit
  non publiée et le contenu non lu pendant la planification, traité comme s'il contenait des mots de passe. La recherche est
  celle du module Unattend (`AnswerFileSecretScan`) ; `Test-NtlikeAnswerFileSecrets`, dans les scripts WDS, applique la même
  règle aux fichiers donnés à la main.
- **Jeton de l'agent FOG** : écrit seulement dans l'extrait sensible `Scripts\Secrets\Hook-NN-….ps1`, supprimé juste après
  son exécution. Il n'apparaît dans aucun journal (PostSetup.log, transcription, journal MSI) ni dans une action non
  sensible du plan. `msiexec` le reçoit sur sa ligne de commande : le temps de l'installation, un autre processus peut la
  lire, et un poste qui audite la création des processus avec leur ligne de commande (événement 4688) la garde dans son
  journal de sécurité. Préférez un jeton à durée et nombre d'usages limités (`NTL-FOG-015`).
- **Mot de passe du partage intégré** : lisible par quiconque obtient le WinPE (PXE, HTTP, clé USB) ; à réserver à un
  compte dédié en lecture seule sur ce seul partage. Le boot.wim du support n'est jamais modifié par le kit, l'ISO
  produite ne contient donc pas ce mot de passe.
- **API FOG** : identifiants envoyés uniquement en HTTPS (sauf dérogation explicite), jamais à une autre origine que le
  serveur configuré, jamais journalisés ; épinglage de la racine de FOG recommandé. L'interface web n'est utilisée qu'en HTTPS.
- **Publication** : les secrets sont résolus pendant la planification et gardés en mémoire, hors de tout enregistrement affichable.
- Les scripts générés n'utilisent ni VBScript, ni WMIC, ni cscript.

## 8. Codes de problèmes

| Codes | Domaine |
|---|---|
| `NTL-FOG-001` à `NTL-FOG-015` | Client FOG dans l'image : URL du serveur (001, 014), adresse du client (002), source et empreinte du MSI (003 à 007), autorité de FOG (008 à 010), jeton d'inscription (011, 015), architecture (012), options ignorées par le client historique (013). |
| `NTL-FOG-016` à `NTL-FOG-018`, `NTL-FOG-022`, `NTL-FOG-029` | Entrée iPXE : URL des fichiers, nom réservé ou script invalide, libellé non ASCII, kit non activé, kit ARM64. |
| `NTL-FOG-019`, `NTL-FOG-021`, `NTL-FOG-028` | Kit de capture : définition d'image, fichier de réponses avec des secrets, fichier de réponses impossible à produire. |
| `NTL-FOG-023` à `NTL-FOG-025`, `NTL-FOG-035`, `NTL-FOG-036` | Snapins : aucun logiciel utilisable, client non installé, fichier de l'image montée, phase sans effet, arguments secrets lisibles sur le serveur. Les autres réserves portent les codes `NTL-POST-*`. |
| `NTL-FOG-026`, `NTL-FOG-027` | Jonction au domaine déléguée au client FOG. |
| `NTL-FOG-040` à `NTL-FOG-045` | Extension d'inscription : accès SSH, modèle, accord avec le fichier de réponses, compte de FOG, disque, docks. |
| `NTL-FOG-070` à `NTL-FOG-073` | Règle du disque : tailles, ce que FOG n'applique pas, aucun groupe, poste inconnu déployé sans elle. |
| `NTL-FOG-201` à `NTL-FOG-222` | Publication, inscription et menu, contrôlés par `PresetValidator` ([presets.md](../../presets.md)). |
| `NTL-WDS-001` à `NTL-WDS-019` | WDS : obsolescence et CVE (001, 012, 013), mode mains libres (002, 003), compte du client (004), fichier de réponses de l'image (005, 015, 016, 019), image de démarrage (006, 011), accès distant (007, 008), image ESD/SWM (009), noms (010), dossier de transit (014), fichier de réponses du client (017), édition importée (018). |
| `NTL-NET-001` à `NTL-NET-029` | Kit réseau : partage et compte (001, 003 à 006, 023), disposition de disque (002, 007, 017, 019), image du partage (016, 020, 021), clavier (012), délai réseau (018), source du WinPE (008, 014, 015, 024), composants facultatifs et `/bootex` (009, 010, 022), fichier de réponses du partage (011, 013, 025), publication (026), oscdimg (027), choix du disque (028, 029). |
| `NTL-FOG-030`, `NTL-FOG-031` | Pilotes par modèle : dossier introuvable, aucun pilote pour l'architecture. |
| `NTL-FOG-032` à `NTL-FOG-034` | Capture automatique : édition restée montée, index de l'édition, fichier de réponses. |
| `NTL-FOG-146` à `NTL-FOG-151` | Image FOG faite sans machine : système de fichiers, échange, type d'image, aucun compte, nom fixé par le preset, envoi non activé. |
| `NTL-PXE-121` à `NTL-PXE-131` | Installation d'un Linux par le réseau ([presets.md](../../presets.md)). |
| `NTL-PXE-132` à `NTL-PXE-139` | iPXE servi par WDS ([presets.md](../../presets.md)). |
| `NTL-VHD-001` à `NTL-VHD-004` | Disque virtuel : édition restée montée, chemin, index de l'édition, fichier de réponses. |
| `NTL-SECRET-001` | Secret impossible à résoudre (émis une seule fois). |

Les messages sont en français et indiquent l'option du preset concernée (`Path` du problème). Les planificateurs sont
appelés pour chaque édition : les problèmes sont émis une seule fois (`IssueOnce`).

Les fichiers de réponses des artefacts sont générés comme ceux de l'image et du support, avec les informations de l'édition
déployée et le blob de jonction hors ligne ; les problèmes de la génération (`NTL-UNATT-*`, `NTL-DOM-*`, `NTL-SECRET-001`)
sont consignés, sauf les remarques générales sur le client WDS (`NTL-UNATT-073` à `075`), que `NTL-WDS-012` et `013`
donnent déjà.

## 9. Tests

`tests/Ntlike.Core.Tests/Deployment/**` : client FOG contre un serveur simulé (authentifications, pagination et liens
d'une autre origine, erreurs RFC 9457, nouvelles tentatives, préconditions, épinglage) ; publication et import d'hôtes contre un
serveur FOG en mémoire (`FogServerModel`) ; planificateurs FOG, WDS et
kit réseau (étapes, ordre, portées, encodages, fichiers sensibles, validation des options) ; contenu des scripts
(`startnet.cmd`, `deploy.cmd`, diskpart) ; garde-fous WDS (16 combinaisons d'options : jamais d'écriture du registre
sans dérogation, jamais `-Force` depuis NTLike). Chaque script PowerShell généré est validé pour Windows PowerShell
5.1 par `ScriptChecks.AssertPowerShell51` (analyse syntaxique par pwsh si présent, obligatoire avec
`NTLIKE_REQUIRE_PWSH=1`). `FogCaptureScriptTests` exécute `prepare-capture.ps1` avec des commandes Windows
simulées (compte SYSTEM refusé, ordre des étapes, nettoyage des fichiers de réponses, lignes insérées dans SetupComplete.cmd). `FogClientTokenTests` exécute
PostSetup.ps1 avec un `msiexec` simulé qui recopie sa ligne de commande dans son journal et sur ses sorties, puis cherche le
jeton dans tous les fichiers du poste. `ProducedImageTests` construit des plans complets (support ISO, image seule WIM, ESD
ou SWM ; éditions supprimées ; sorties WIM, ESD et SWM) et vérifie que `autounattend.xml`, l'import WDS et le kit réseau
désignent le même fichier et le même index. `DeploymentAnswerFileTests` vérifie les secrets, les problèmes et le blob de
jonction des fichiers de réponses de tous les artefacts. Aucun test n'exige Windows, DISM, l'ADK, un serveur FOG ou WDS.

`FogRegistrationPluginTests` exécute l'extension avec `php` s'il est installé. `FogRegistrationLiveTests` rejoue sur un vrai serveur les
requêtes de FOS : inscriptions sans nouvelle publication, dock partagé, réinstallation, nom pris, mise en accord.

`FogPublisherLiveTests` publie sur un vrai serveur (variables `NTLIKE_FOG_*`) ; `NTLIKE_FOG_WEB_USER` et
`NTLIKE_FOG_WEB_PASSWORD` y ajoutent un compte de l'interface web.

## 10. Limites

- Fichiers de réponses, pilotes et image finale dépendent d'autres modules (générateur de fichiers de réponses,
  `DriverPlanner`, `ImagePlanner`) ; ce module ne fait que les placer.
- Le client de l'API et la publication ont été essayés sur un serveur FOG 1.8.1, sauf l'enregistrement final d'un WinPE et le
  démarrage de postes par le réseau. Rien n'a été exécuté contre un serveur WDS ou un WinPE ; `prepare-capture.ps1` l'a été avec
  des commandes simulées, sa tâche de capture avec un serveur FOG 1.8.1 (sous pwsh, pas sous Windows PowerShell 5.1). Le comportement de wimboot (BCD, boot.sdi) et de `bcdboot /bootex` suit la documentation.
- L'interface web de FOG n'est pas une API stable : `FogWebSession` vise FOG 1.8.1.
- FOG n'enregistre à l'inscription que la clé de produit du firmware, et l'inscription rapide n'accepte qu'un groupe.
- `startnet.cmd` reconnaît une adresse par le nom « IPv4 » dans la sortie d'`ipconfig`, le reste de la ligne étant traduit
  selon la langue du WinPE. Ce nom de protocole n'est traduit dans aucune langue de Windows connue (non vérifié pour toutes).
- L'entrée iPXE vise les postes x64 (BIOS et UEFI) ; ARM64 non vérifié (`NTL-FOG-029`). Le module WinPE x86 de l'ADK
  n'existe plus dans les ADK récents : sans vérification possible (`Inputs` indisponible), sa présence est supposée.
- Le nom du partage, le compte et le nom du fichier image du kit sont limités à l'ASCII : `cmd.exe` lit les scripts dans la
  page de codes du WinPE.
- Un seul disque cible. BitLocker, disque dynamique, espace de stockage et membre d'un RAID sont reconnus par `disks.vbs` et font poser la question ; rien n'est
  assemblé ni déchiffré. VBScript disparaîtra d'une version future de Windows : le disque sera alors demandé (kit) ou choisi dans l'installation (fichier de réponses).
- FOG 1.8.1 n'applique pas les arguments d'un groupe à ses postes : `groupKernelArguments` est écrit sur le groupe et sur chaque hôte, `FogKernelArguments` garde les autres.
- `ImageIndex` (kit réseau) vaut 1 par défaut, même si l'édition 1 n'est pas traitée : `NTL-NET-021` le signale quand les
  éditions de la source sont connues.
- `-SetAsDefault` (image de démarrage WDS par défaut) ne concerne que x64.
- `CAFINGERPRINT` est transmis tel que fourni (format attendu par l'agent FOG).

## 11. Demandes d'évolution de l'ossature

Réglées depuis :

- `Invoke-NtlikeProcess -SensitiveArguments` et le masquage des arguments dans un extrait `ContainsSecret` (module
  Post-installation) ;
- chemin, format et index réels de l'image produite : `ImagePlanner.DescribeFinalInstallImage` (module Image), utilisé
  par WDS, le kit réseau et `DeploymentLayout.ProducedInstallImage`.

Reste :

1. `TestSupport` : un `IToolLocator` simulé commun (ADK, oscdimg) pour les modules qui en dépendent.
