# Module K : démarrage réseau, pilotes par modèle et capture automatique

## 1. Configurations DHCP (`Deployment/Pxe`)

`PxePlanner` écrit dans `{output}\PXE`, d'après `deployment.pxe` :

| Fichier | Serveur |
|---|---|
| `Set-NtlikePxeDhcp.ps1` | DHCP de Windows Server : classes de fournisseur et stratégies par type de poste, relançable, `-Remove` retire tout. |
| `dhcpd.conf` ou `dhcpd-pxe.conf` | ISC dhcpd : configuration complète si `subnet`, `rangeStart` et `rangeEnd` sont donnés, sinon extrait à inclure. |
| `kea-dhcp4.conf` ou `kea-client-classes.json` | Kea DHCPv4, même règle. |
| `dnsmasq-proxy.conf` | dnsmasq en proxyDHCP : le serveur DHCP du réseau n'est pas modifié. |
| `Set-NtlikeWdsBoot.ps1`, `autoexec.ipxe`, `ipxe\` | WDS : voir 1.1. |

Types de postes (option 93, RFC 4578 et registre IANA) : `PxeClientType.All`. iPXE est reconnu à sa classe d'utilisateur (option 77)
et reçoit `ipxeBootFile` au lieu du premier fichier, ce qui évite la boucle. `httpBootUrl` ajoute les postes UEFI en démarrage HTTP
(option 60 `HTTPClient`). Un serveur donné par son nom est résolu pendant la construction.

### 1.1 iPXE servi par WDS (`dhcpServers: wds`, `deployment.pxe.wds`)

`PxeWds` écrit le script du serveur et `autoexec.ipxe` ; `CollectIpxeProgramsAction` (`ntlike pxe files`, étape « PXE : programmes iPXE », bouton
**Générer…**) réunit les programmes de `IpxePrograms.Files`, avec ce qu'un chargeur signé lit ensuite et wimboot.

Mesuré sur un vrai Windows Server 2025 avec des machines Hyper-V :

- WDS annonce toujours en premier `boot\x86\wdsnbp.com` (BIOS), `boot\x64\wdsmgfw.efi` (UEFI x64), `boot\x86\wdsmgfw.efi` ou `boot\arm64\wdsmgfw.efi`, à toutes les
  demandes, iPXE compris. Les programmes du registre (`BootPrograms`, `wdsutil /BootProgram`) ne sont demandés qu'ensuite, et pas sans touche avec ses réglages
  d'origine. Le script met donc iPXE à la place de ces premiers fichiers, sans toucher au registre ni à la politique d'invite ;
- WDS ne remet pas les siens après un redémarrage, une image ajoutée, `/Update-ServerFiles` ou un réglage. Il n'apporte `Boot\x64\wdsmgfw.efi` qu'avec sa première image x64 ;
- `%SystemRoot%\System32\RemInst\Boot` garde les originaux ; `%SystemRoot%\Boot\PXE` est vide ;
- 100 Mo lus par iPXE en UEFI : 13 à 15 s par TFTP, moins d'une seconde par HTTP.

Le script (`Pxe-WdsBoot.ps1`) :

- La boucle est évitée par le script qu'iPXE lit avant d'obéir au DHCP, à la racine de RemoteInstall : `autoexec.ipxe` en UEFI, `default.ipxe` pour les
  programmes BIOS de FOG, qui ont un script intégré. `undionly` d'origine, sans script intégré, boucle.
- Sous le nom `wdsmgfw.efi`, le shim d'iPXE lit `ipxe.efi` à côté de lui (`automatic_next_path`). Celui d'une distribution garde les noms de sa suite (`grubx64.efi`,
  `mmx64.efi`), et la cherche à la racine s'il ne sépare les dossiers que sur « / ».
- `autoexec.ipxe` écrit `ifconf -c dhcp`, pas `dhcp` : depuis iPXE 2, ce dernier attend aussi IPv6 et s'en contente. `next-server` ne prend
  qu'une adresse : un serveur donné par son nom est résolu à l'écriture (`SERVEUR_PXE` s'il est introuvable).
- WDS seul n'a pas besoin de `serverAddress` si le script est à une adresse web : `PxeSettings.ServerOf(Preset)` en prend l'hôte.
- Entrée Windows en BIOS : le `wdsnbp.com` d'origine, copié dans `Boot\NTLike\wds\x86`, reprend le poste avec les réponses DHCP qu'iPXE lui rend.
- Entrée Windows en UEFI : iPXE 2 décrit la carte réseau par son adresse (`Uri()`), que `wdsmgfw.efi` et `bootmgfw.efi` ne reconnaissent pas (écran noir, 0xc00000bb). Le script écrit donc
  `Boot\NTLike\windows.ipxe`, le menu des images de WDS : wimboot en démarre une, lue par IIS, sinon par TFTP. wimboot prend `bootmgfw.efi`, `BCD` et `boot.sdi` dans l'image ; ce qui
  y manque vient du serveur. `Setup.exe` ne trouve plus WDS dans la réponse PXE : `winpeshl.ini` le lui donne (`/wds /wdsdiscover /wdsserver:`), un fichier par adresse du serveur.
  Pas de wimboot en BIOS : une image de 784 Mo n'y était pas arrivée en 230 s.
- La première image est celle par défaut de WDS (`BINLSVC\BootImages\x64uefi` puis `x64`, valeur `BootImagePath`) ; les autres suivent `DisplayOrder`, puis le nom. Une image sans accent dans son nom de fichier passe par TFTP ; les autres demandent IIS.
- La tâche `NTLike-WDS` relance la copie du script (`-Refresh`, compte SYSTEM) 15 s après l'événement BINLSVC 1305, que WDS écrit quand il refait ses données de démarrage (service
  démarré, image ajoutée, désactivée, renommée ou retirée), et toutes les heures. Elle ne redémarre jamais WDS, et s'arrête sans bruit quand son rôle est parti.
- État, copies et script de la tâche sont dans `%ProgramFiles%\NTLike\WDS`, où seuls les administrateurs écrivent. `state.json` est échangé d'un coup, avant chaque changement. Un
  fichier que personne d'autre n'a touché est reconnu à son empreinte ; un programme de Windows remis par WDS est remplacé et devient la copie à rendre ; ce qu'un administrateur a
  changé est gardé par la tâche, et copié en `.old` par un nouveau lancement.
- L'état de la première version (`%ProgramData%\NTLike\wds-boot.json`, valeurs de `BootPrograms`) est repris et défait, si son propriétaire est un administrateur.
- `ReadFilter` est complété, jamais réduit.
- Aucune valeur par défaut de `param()` n'emploie `$PSScriptRoot` : lancé par `powershell.exe -File`, Windows PowerShell 5.1 ne la connaît pas encore
  (`ScriptChecks`).
- IIS : `Microsoft.Web.Administration`, une seule validation. Répertoire virtuel dans le site qui écoute déjà à l'adresse, sinon site « NTLike » ; types MIME des
  extensions présentes, `allowDoubleEscaping`, segments et extensions cachés d'IIS (`bin`, `.config`…) vidés pour ce seul dossier, lecture pour IUSR
  et IIS_IUSRS. Un fichier est ensuite relu à l'adresse publiée ; un échec ou un dossier vide est un avertissement. Un rôle qu'il a installé est désinstallé par `-Remove`, sauf si
  d'autres sites ou fichiers y ont été ajoutés.

## 2. Diagnostic : `PxeProbe`

`PxeProbe` envoie les demandes d'un vrai poste (DHCPDISCOVER avec les options 60, 93, 94 et 97, puis PXE sur le port 4011) pour
chaque type, lit les réponses de tous les serveurs, puis lit les fichiers annoncés en TFTP ou en HTTP. Il n'accepte aucune adresse
(aucun DHCPREQUEST). `PxeProbeOptions.FromPreset` reprend le preset ; `PxeReport` et `PxeCheck` portent le résultat. Avec WDS, iPXE reçoit le même
fichier que le micrologiciel : `FollowAutoexecAsync` lit le script qui arrête la boucle, puis l'adresse qu'il enchaîne.

## 3. Pilotes par modèle (`Deployment/Fog/ModelDrivers`)

- FOS exécute `ntlike.drivers` après l'image (`fog.postdownload`) : il lit le modèle du poste (DMI), le compare aux modèles du
  preset et copie le dossier des pilotes dans `C:\Windows\Setup\NTLikeDrivers`.
- Dans l'image, `DevicePath` contient ce dossier, et une commande de la passe specialize installe les pilotes avant une jonction au
  domaine, si NTLike écrit le fichier de réponses.
- `install.cmd`, déposé par FOS avec les pilotes, est le seul point d'entrée ; il lance `install.ps1` (`Fog-ModelDrivers.ps1`) : pnputil, puis
  `DevicePath` remis à `%SystemRoot%\inf` et dossier supprimé. Trois chemins l'appellent, car Windows ignore `SetupComplete.cmd` avec une
  clé OEM : la commande specialize (qui garde le dossier), la ligne ajoutée à `SetupComplete.cmd`, et la phase système
  (`PostSetupHook`, ordre -200) d'une image jamais démarrée ou la tâche `\NTLike\CloneSetup` d'une image capturée, créée même quand le kit
  n'a rien d'autre à faire. Un mutex nommé n'en laisse passer qu'un ; un arrêt au milieu laisse le dossier au chemin suivant. Un
  redémarrage demandé (3010) est noté dans `NTLikeDrivers.restart` et laissé à la phase. Sur un clone, la tâche le fait une seule fois,
  l'installation finie et sans session ouverte ; sinon à son passage suivant. La clé volatile `HKLM\SOFTWARE\NTLikeDriversRestart` dit s'il reste à faire.
- `install.sh` met les fichiers en place sur le serveur, `--remove` les retire. Avec `deployment.fog.ssh`, `PublishFogDriversAction`
  envoie les pilotes par SFTP (fichiers modifiés seulement) et lance ce script ; sinon le kit et les pilotes sont dans `{output}\FOG\Drivers`.
- La clé du serveur est comparée à `hostKeyFingerprint` avant tout identifiant. Sans empreinte, l'envoi s'arrête en montrant celle
  du serveur (`FogServerShell.ReadHostKeyAsync`).

## 4. Contenu de l'image FOG (`Deployment/Fog/Capture`)

`capture.method` : `machine` (Windows par défaut) ou `direct` (Linux par défaut).

### 4.1 Machine

1. l'image produite est appliquée sur un disque virtuel (`VirtualDiskPlanner.CreateDisk`) ;
2. une machine Hyper-V de deuxième génération est créée, sans Secure Boot, carte réseau en premier ;
3. l'hôte (adresse MAC de la machine) et l'image sont créés dans FOG, puis la tâche de capture ;
4. la machine démarre, FOS capture, NTLike suit la tâche jusqu'à la fin ou `timeoutMinutes` ;
5. la machine, son disque et l'hôte sont supprimés (`removeWhenDone`).

Windows n'a jamais démarré : sysprep est inutile. `FogCapturePlanner.CaptureOnly` garde du plan les seules étapes de la capture.

### 4.2 Directe

`FogDirectImagePlanner` fait les fichiers que FOS écrirait, sur le système Linux qui construit, puis `PublishFogImageAction` les envoie.

- **Linux** : `ntl_disk_open` partage un disque creux (BIOS de 1 Mio, EFI, échange, racine en dernier), y copie le système ouvert, joue les
  étapes de fin d'installation, et `ntl_disk_close` écrit `fstab` par UUID et GRUB pour le BIOS et l'UEFI (chemin amovible).
- **Windows** : `SaveFogWindowsImageAction` lit le disque virtuel (celui de `output.virtualDisk` s'il porte la même édition, sinon un disque
  provisoire). L'action ouvre et ferme sa propre session Linux : le reste du plan est celui de Windows.
- `ntl_fog_image` (`Templates/Linux/host/fog.sh`) réduit chaque système de fichiers, le lit avec partclone, le compresse avec zstd et écrit
  `d1.mbr`, `d1.partitions`, `d1.minimum.partitions`, `d1.shrunken.partitions`, `d1.fixed_size_partitions`, `d1.original.fstypes`,
  `d1.original.swapuuids` et `d1pN.img`. Un volume BitLocker ou à moitié éteint est refusé.
- `FogImagePublisher` envoie dans `/images/dev`, compare les tailles, puis remplace le dossier : un envoi interrompu ne touche pas l'image en
  place, et reprend.
- `FogImageDestination` choisit le nœud maître du groupe de stockage : celui du preset, sinon le groupe principal de l'image connue, sinon le
  premier. La machine jointe en SSH dit si l'adresse de ce nœud est la sienne ; sinon il faut `capture.ssh`. Le groupe demandé devient le
  groupe principal de l'image : c'est là que les postes la lisent, et de là que FOG la recopie.
- FOG garde pour lui le champ `generation` (`Route::$serverOwnedFields`). Une image qui en remplace une capturée par FOS échoue donc à son
  contrôle d'intégrité, sans effet sur le déploiement tant que `IMAGEVERIFYDEPLOYPOLICY` n'est pas `require`.

### 4.3 Nom du poste

FOS n'écrit le nom que dans Windows. `FogHostName` ajoute au serveur `ntlike.hostname`, lu par `fog.postdownload` après chaque déploiement :
il monte la racine d'un Linux et y écrit `/etc/hostname` et `/etc/hosts`, avec le nom que FOS a reçu.

### 4.4 Installation par le réseau (`Linux/Deployment/Network`)

`deployment.pxe.linux`. L'ISO produite est servie telle quelle, ou ses fichiers ; rien n'y est refait.

| Classe | Rôle |
|---|---|
| `LinuxNetworkBoot` | Traduit les menus de l'image : noyau, initrd et paramètres de chaque famille. |
| `LinuxNetworkScript` | `boot.ipxe` : menu, entrée, nom et paramètres par adresse MAC, `shim` pour Secure Boot. |
| `LinuxNetworkMedia` | Fichiers à envoyer, lus dans l'ISO sans l'extraire. |
| `LinuxNetworkPublisher` | Envoi par SSH vers le serveur de FOG ou un autre, ou copie dans un dossier. |
| `network-name.sh` | Nom propre au poste : `ntlike.name=`, sinon la liste `machines` du preset, sinon l'hôte que FOG connaît à cette adresse MAC. |

| Famille | Par le web | Par NFS |
|---|---|---|
| Casper (Ubuntu, Mint) | `url=…/image.iso`, l'ISO entière en mémoire | `netboot=nfs nfsroot=` |
| Debian live | `fetch=…/filesystem.squashfs`, commandes au démarrage par `hooks=ADRESSE` | `netboot=nfs nfsroot=` |
| Installeur Debian | noyau et initrd du réseau ; réponses, étapes et crochet `finish-install` joints à l'initrd ; paquets d'un miroir | — |
| Anaconda | `inst.repo=` ou `inst.stage2=` | — |
| Fedora live | `root=live:…` | — |
| AutoYaST | `install=` | — |
| Agama | `root=live:…`, `inst.install_url=` | — |
| Archiso | `archiso_http_srv=` | `archiso_nfs_srv=` |

- Le nom propre au poste est la première étape de la fin de l'installation : `run.sh` le donne aux suivantes dans `NTL_HOST`, jonction au domaine
  comprise, et le premier démarrage le garde. Il l'emporte sur celui d'une installation du menu. Sans réponses de NTLike, l'étape est faite au
  premier démarrage, avec la liste et l'adresse de FOG du preset.
- Installeur Debian : les paramètres du noyau l'emportent sur le preseed. `LinuxInstallSources.Mirror` donne donc le miroir des deux ; un proxy avec
  mot de passe n'est que dans le preseed.
- Dossier de l'ordinateur : `.ntlike-files` garde les noms écrits ; la préparation suivante retire ceux qui n'en font plus partie, et eux seuls.
- `CheckAsync` ne demande que la place de ce que `PublishAsync` enverrait ; quand le plan refait l'image (`IsRebuilt`), tout repart.

## 5. Tests

- Configurations : contenu, encodage et syntaxe PowerShell 5.1.
- Pilotes : scripts exécutés sous bash avec des commandes simulées ; accès SSH contre un vrai sshd local s'il est présent.
- Capture : client FOG simulé, et `[LiveFogFact]` contre un serveur réel.
- `tests/EndToEnd/fog/pxe/essai.sh` : tout ce qui suit, dans un réseau isolé, avec un serveur FOG 1.8.1 et des postes QEMU (hors CI).

- WDS : `PxeWdsTests` lance le script, sa tâche et `-Remove` sur `tests/EndToEnd/linux/wds/Serveur-Simule.ps1`, qui part des fichiers et du registre d'un Windows Server 2025
  neuf ; `tests/EndToEnd/linux/wds/essai.sh` fait démarrer des postes QEMU jusqu'au noyau de Linux, puis Windows par le menu ; `tests/EndToEnd/linux/Test-Wds.ps1` lance le script sur un vrai Windows
  Server, et `Test-WdsMachines.ps1` y démarre une machine Hyper-V BIOS et une UEFI.

| Point | Prouvé par |
|---|---|
| iPXE par WDS | BIOS, UEFI et UEFI par le shim d'Ubuntu (Secure Boot coupé) : programme, script, `boot.ipxe`, noyau, initrd. Entrée Windows, images par TFTP puis par le web : en BIOS, le programme de WDS relit le serveur, le fichier et l'option 252 (`temoin.sh`, iPXE 2.0.0) ; en UEFI, wimboot lance le `bootmgfw.efi` de l'image |
| `Set-NtlikeWdsBoot.ps1`, sur un vrai Windows Server 2025 et avec deux machines Hyper-V | menu de NTLike sans touche, en BIOS (10 s), en UEFI (14 s) et avec Secure Boot (9 s) ; Windows PE par le menu, en BIOS (143 s, par TFTP) et en UEFI (24 s, par IIS) ; `Setup.exe` lancé avec l'adresse de WDS ; image ajoutée, désactivée, renommée ou retirée suivie en moins de 20 s ; `-Remove` rend les fichiers, le registre et les réglages d'origine, et WDS seul démarre de nouveau Windows (`Test-WdsMachines.ps1`, `Test-Wds.ps1`) |
| iPXE par WDS vers un serveur FOG | BIOS et UEFI, sans menu : `default.ipxe` lu en TFTP sur une autre machine, `next-server` à son adresse (serveur simulé) |
| Publication du WinPE | `FogPublisher` : fichiers identiques une fois relus par HTTP, seconde publication sans écriture, un seul fichier modifié renvoyé |
| `dhcpd.conf`, `kea-dhcp4.conf`, `dnsmasq-proxy.conf` (à côté d'un autre DHCP) | BIOS (iPXE de QEMU), UEFI x64 (OVMF, PXE puis « UEFI HTTPv4 ») : fichier de démarrage, `default.ipxe`, `boot.php`, menu de FOG avec l'entrée de NTLike |
| Secure Boot | OVMF avec les clés de Microsoft charge `secureboot/snponly-shimx64.efi`, puis le menu |
| `PxeProbe` | mêmes fichiers que les postes pour les trois serveurs ; fichier absent : erreur du diagnostic et échec du poste |
| Entrée WinPE | `wimboot`, `bcd`, `boot.sdi`, `boot.wim` lus par HTTP, dans cet ordre ; `wimboot` lance `bootmgfw.efi` de l'image |
| FOS | hôte enregistré par NTLike, capture puis déploiement par NFS, en BIOS ; démarrage de FOS en UEFI |
| `install.sh` et `ntlike.drivers` | script lu par FOS, modèle SMBIOS reconnu, dossier copié, `SetupComplete.cmd` existant conservé |
| `FogCaptureAction` | attente, en cours, pourcentages, fin ; annulation : tâche annulée, hôte retiré |
| Mot de passe de jonction | réponse que FOG prépare pour son client (`HostnameChanger`), hôte et réglage par défaut |

Mesures avec un `boot.wim` de 97 Mo, processeur émulé : 9 s par HTTP en UEFI, 40 s en BIOS (`undionly`). TFTP ne sert que les
petits fichiers, par blocs de 1468 octets.

FOG relit un mot de passe enregistré (`decodeStoredText`) : un texte qui contient « | » est perdu, un texte lisible en base64 est
décodé. NTLike envoie donc toujours du base64. FOG chiffre ensuite la réponse avec la clé de session de son client, et n'y met le
mot de passe que si cette clé est approuvée : première connexion dans les 24 h après un déploiement, ou accord sur la page de l'hôte.

## 6. Limites

- Les pilotes de `/images/drivers` ne sont pas recopiés par FOG sur les autres nœuds de stockage.
- La capture par une machine exige Hyper-V sur l'ordinateur de construction et un commutateur externe relié au réseau de FOG.
- Sous Windows, le pare-feu doit laisser entrer les réponses DHCP (UDP 68) pendant le diagnostic.
- `httpBootUrl` exige que le serveur web publie le dossier TFTP : l'installeur de FOG ne le fait pas.

Reste à essayer :

- Windows par le menu d'un poste UEFI dont Secure Boot est activé : aucun modèle d'Hyper-V n'accepte à la fois les programmes de Windows et le shim d'iPXE ;
- la création du disque et la machine Hyper-V de la capture, sur un vrai Windows ;
- le WinPE du kit par le menu de FOG (l'essai emploie un chargeur factice, non signé) et un vrai ordinateur, dont l'UEFI ARM64 et 32 bits ;
- un disque GPT avec ses partitions EFI et de récupération : l'essai emploie un disque MBR d'une partition NTFS ;
- l'installation des pilotes déposés, par Windows, et la jonction par le client FOG.
