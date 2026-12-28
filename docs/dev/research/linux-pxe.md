# FOG, PXE et Linux

Recherche et essais du 2026-12-23, FOG 1.8.1. **[E]** = essayé ici. **[S]** = lu dans une source, non essayé. **[N]** = non essayé, à vérifier.
Code : `src/Ntlike.Core/Deployment/Fog/Capture`, `src/Ntlike.Core/Linux/Deployment`, `Templates/Linux/{common/disk,common/fog-client,common/network-name,host/disk,host/fog}.sh`.

## 1. Installeurs par le réseau

| Famille | Noyau et initrd | Le système vient de | Réponses | Mémoire |
|---|---|---|---|---|
| Casper (Ubuntu, variantes, Mint) | `casper/vmlinuz`, `casper/initrd` | `ip=dhcp url=…/image.iso` (ISO entière en mémoire) ou `netboot=nfs nfsroot=SRV:/chemin` | dans l'image, ou `ds=nocloud;s=http://…/` | ISO + 10 % + 2 Go ; NFS : 2 Go |
| Debian live | `live/vmlinuz`, `live/initrd` | `fetch=…/filesystem.squashfs` ou `netboot=nfs nfsroot=` | dans l'image | squashfs + 2 Go **[N]** |
| Installeur Debian | **ceux du réseau** (`netboot/…/linux`, `initrd.gz`) : l'initrd du CD n'a pas les cartes réseau ni `choose-mirror` | miroir http | jointes à l'initrd (archive cpio en plus) | 1 Go **[N]** |
| Anaconda (Fedora, RHEL et dérivés) | `images/pxeboot/{vmlinuz,initrd.img}` | `inst.repo=` (l'image a des paquets) ou `inst.stage2=` | `inst.ks=http://…` | stage2 en mémoire **[S]** |
| Fedora live | `images/pxeboot/…` | `root=live:http://…/LiveOS/squashfs.img` | — | **[S]** |
| SUSE, AutoYaST | `boot/x86_64/loader/{linux,initrd}` | `install=http://…` `netsetup=dhcp` | `autoyast=http://…` | **[S]** |
| SUSE, Agama | idem | `root=live:http://…` + `inst.install_url=` | `inst.auto=http://…` | **[S]** |
| Archiso | `arch/boot/x86_64/…` | `archiso_http_srv=http://…/` ou `archiso_nfs_srv=` | `script=`, archinstall | squashfs **[S]** |

- Casper et cloud-init lisent tous deux `url=` : sans `cloud-config-url=/dev/null`, cloud-init télécharge l'ISO une deuxième fois. **[S]**
- `BOOTIF=01-${netX/mac:hexhyp}` désigne la carte qui a démarré quand il y en a plusieurs.
- Dans un `grub.cfg`, un `;` non cité termine la commande : `ds=nocloud\;s=…`. iPXE n'a pas ce problème.
- **Secure Boot** : la commande `shim` d'iPXE (présente dans celui de FOG 1.8.1) charge le chargeur signé de l'image (`EFI/boot/bootx64.efi`), qui fait reconnaître
  le noyau de la distribution. Rien à enrôler si l'iPXE de FOG est lui-même démarré par son shim. **[N : jamais essayé jusqu'au noyau]**

- Subiquity lance `netplan apply` même sans section `network` : une panne de D-Bus (25 s dépassées sous QEMU sans KVM) arrête l'installation. **[E]** Sur une vraie
  machine, rien de tel n'est connu.

## 2. Menu de FOG

- Une entrée = nom, description, paramètres **ou** script, commande, « qui la voit » (inscrit ou non). NTLike écrit `chain …/boot.ipxe`, tout le reste est dans ce
  fichier : le changer ne demande pas de toucher à FOG.
- **FOG ne donne pas le nom de l'hôte** à une entrée : `${hostname}` est celui du DHCP. Le nom vient donc soit de `boot.ipxe` (`iseq ${netX/mac} …`), soit d'une
  question au serveur au premier démarrage : `service/man.hostexists.php?host=X&mac=MAC` répond « already registered as NOM ». **[E]**
- `${boot-url}` est posé par FOG : l'entrée le passe au script, qui le met sur la ligne du noyau (`ntlike.fog=`).
- « Rien à toucher » : l'entrée par défaut du menu avec un délai court. Une *tâche* FOG ne sait lancer que FOS : pour une tâche, faire une image FOG. **[S]**
- Fichiers : la racine web du port 80 (`/var/www/html` ou `/var/www`) les sert, sauf si la redirection https est active. L'export NFS `/images` est en lecture
  seule, `all_squash` : fichiers lisibles par tous ; chemin NFSv3 `/images/…`. **[E]**

## 3. Image FOG d'un système Linux

- OS **50**, type **1** (disque unique redimensionnable), format **5** (zstd). FOS agrandit ext4, xfs, btrfs et NTFS, déplace les partitions fixes et refait
  l'échange avec le même UUID (`d1.original.swapuuids`). LVM et LUKS sont copiés bloc à bloc : **pas de LVM**.
- Disposition retenue : BIOS boot 1 Mio, EFI 300 Mio (FAT32), échange, racine **en dernier**. Tout par UUID. GRUB écrit pour le BIOS et l'UEFI, chemin amovible
  `EFI/BOOT` : FOS ne recrée pas d'entrée UEFI. Les noms de disques (NVMe, SATA, virtio) n'ont donc pas d'importance.
- Fichiers `d1.*` : tables au format `sfdisk -d` avec `/dev/sda`, tailles minimales en secteurs, `d1.fixed_size_partitions` (`1:2:4`), `d1.original.fstypes`
  (`/dev/sda3 ntfs`), `d1.mbr` (35 secteurs en GPT), `d1.grub.mbr`.
- Le champ `generation` d'une image n'appartient qu'au serveur : l'API refuse qu'on l'écrive (422). **[E]** Une image remplacée par ses fichiers garde donc les
  empreintes de la capture d'avant ; la vérification de FOG échoue. Sans effet sauf si `IMAGEVERIFYDEPLOYPOLICY` vaut `require`. **[S]**
- FOS n'écrit le nom du poste que dans Windows : un script de `fog.postdownload` le fait pour Linux. **[E]**

### Essais avec le vrai FOS (QEMU, sans KVM)

- Ubuntu Server 26.04.1, image faite par `ntlike build` : disque de 12 Go, UEFI (675 s) et BIOS (593 s). Racine agrandie (12 076 449 792 octets), échange de même
  UUID, `machine-id` neuf, nom `PC-LINUX-01` / `PC-LINUX-02` posé par le script de FOS, agent inscrit, snapin « réussi, code 0 » dans FOG. **[E]**
- Installation par le réseau d'Ubuntu Server 26.04.1, UEFI, 2 000 Mo : menu de FOG → iPXE → NFS → Subiquity, arrêt seul. Disque relu, puis premier démarrage
  jusqu'à l'invite : `srv-net-05` (nom donné par l'adresse MAC), compte `marie`, étapes et secrets effacés. **[E]** Aides de l'essai, dues à l'émulation :
  `netplan apply` relancé, délai des périphériques de systemd allongé (partition EFI vue après 90 s). `cloud-config.service` a rendu 1, cause non cherchée. **[N]**
- Retirer `pool/restricted` ou `linux-firmware` du support empêche une installation sans Internet : `linux-generic` en dépend. **[E]**
- Un dossier exporté effacé puis refait n'est plus servi par `nfs-ganesha` avant son redémarrage. **[E]**
- Disque Windows de remplacement (EFI, MSR, NTFS, récupération ; 3 182 fichiers), image faite depuis un VHDX : disque de 24 Go (454 s). NTFS étendu à 24,3 Go,
  sans erreur, « secteurs cachés » à jour, tous les fichiers identiques, récupération remise en fin de disque. **[E]** Un vrai Windows n'a pas été démarré ainsi. **[N]**
- Les snapins sont lus par FOG sur le nœud de stockage **par FTP** : sans FTP, le client reçoit 503. **[E]**

## 4. Préparer un modèle Linux

À vider : `/etc/machine-id` (fichier vide, pas absent), `/var/lib/dbus/machine-id`, `/etc/ssh/ssh_host_*`, baux DHCP, `/var/lib/NetworkManager/*.lease` et
`secret_key`, journaux, graine d'aléa, historiques, `/var/lib/cloud`, connexions liées à une adresse MAC. `ntl_disk_*` le fait sur la copie. **[E]**
Les clés SSH manquantes sont refaites au premier démarrage par une unité : toutes les distributions n'en ont pas.

## 5. Client FOG

- **fog-agent** (un programme) : celui de 1.8.1. État dans `/var/lib/fog-agent`, liaison mutuelle TLS, approuvé seul avec un jeton d'inscription. Se pose dans l'image,
  sans réseau. **[E dans les racines de plusieurs systèmes]**
- **fog-client** (Mono) : encore accepté par le serveur ; demande Mono et son certificat au serveur, donc au premier démarrage seulement. **[N]**
- Snapins : zip avec `/bin/bash ntlike-install.sh`, os `linux`, codes `0=success`, `1618=retry`, `3010=reboot`.

## 6. Sans FOG

- `boot.ipxe` et les fichiers se posent dans n'importe quel dossier web ou NFS ; `dnsmasq-proxy.conf`, ISC et Kea donnent son adresse à iPXE (option 77).
- **WDS** : son serveur TFTP donne un programme de démarrage au choix (`wdsutil /Set-Server /BootProgram:…`). Il peut donner iPXE, qui lit `boot.ipxe` par http
  (IIS convient). WDS ne sait pas démarrer lui-même un noyau Linux. Essayé dans QEMU (BIOS et UEFI) avec un serveur WDS simulé, jusqu'au noyau d'Ubuntu 20.04 ;
  jamais avec un vrai WDS : `docs/dev/modules/k-pxe.md`, § 1.1.
