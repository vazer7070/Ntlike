# Disques installés, clés USB et outils de support (images Linux)

Recherche du 2026-12-22. **[E]** = essayé ici et vérifié. **[S]** = lu dans une source (indiquée), non essayé. **[N]** = non essayé.
Machine d'essai : Ubuntu 24.04, noyau 6.18 avec loop, ext4, xfs, btrfs, squashfs, erofs, overlay, fuse ; **sans** vfat, exfat, iso9660, udf, nbd,
device-mapper (`CONFIG_MD` absent) **ni lecture des tables de partitions** (`CONFIG_EFI_PARTITION` et `CONFIG_MSDOS_PARTITION` absents : `losetup -P` ne
crée rien). Les scripts nommés sont ceux des essais et ne sont pas publiés ; ce qui en reste est dans `src/Ntlike.Core/Templates/Linux/`.

## 0. À retenir

- **Un disque prêt à démarrer (BIOS, UEFI, Secure Boot) se fait sans installeur, sans réseau et sans pilote particulier** à partir des couches d'un ISO : ni partitions vues par le
  noyau, ni vfat, ni nbd, ni device-mapper. `disque.sh` : 66 s pour 806 Mio, 212 s pour le serveur 26.04.1 entier. Démarré et contrôlé dans les trois modes. **[E]**
- LVM, LUKS2, btrfs, xfs, MBR : mêmes étapes. Chiffrer supprime les creux du fichier : construire petit, laisser s'agrandir au premier démarrage. **[E]**
- Famille RPM : même script (Azure Linux 3, 24 s). Fedora et RHEL ajoutent les fichiers BLS, `/etc/kernel/cmdline` et SELinux : lu, non essayé (paquets inaccessibles ici).
- Un disque existant (qcow2, VHDX, VHD, VMDK, VDI) se modifie dans un chroot et se réduit sans conversion préalable : `image-disque.sh`, 30 s. **[E]**
- Les couches du **serveur** contiennent le noyau et `grub-pc` ; celles du **bureau** 24.04 ni noyau, ni GRUB, ni shim : à installer depuis `/pool` de l'ISO. **[E]**
- **Quatre pièges silencieux** : `mkfs.fat --offset` sans `-s` (ESP illisible pour l'UEFI) ; `grub-install` sans `--modules="part_gpt part_msdos"` (annonce un succès, disque
  muet) ; ESP non mise à jour si `/boot/grub/x86_64-efi/core.efi` manque ; **partition LUKS2 agrandie à une taille qui n'est pas un multiple de 4 096 octets : le disque
  démarre une fois, plus jamais ensuite.** **[E]** Donc : essayer **deux** démarrages de tout disque produit, pas un seul.
- Clé USB : écriture brute en **C#**, relecture obligatoire. WSL ne voit pas les clés. Écriture sur un vrai disque Windows non essayée. Plusieurs images : une partition par ISO, et un
  `grub.cfg` ajouté à côté de chaque chargeur, sinon deux images Ubuntu ou Debian se confondent. **[E]**
- **Secure Boot** : les images Ubuntu actuelles demandent la CA Microsoft 2011 ; une mise à jour de shim peut demander la CA 2023. À lire et à afficher.
- Le lecteur ISO 9660 en C# (`iso9660/Iso9660.cs`, sans dépendance) lit les trois images réelles comme xorriso, sans droits ni WSL. **[E]**

## 1. Disque installé à partir d'un système de fichiers racine

`disque.sh RACINE DISQUE.raw [--taille 40G|auto] [--table gpt|mbr] [--fs ext4|xfs|btrfs] [--esp Mio] [--boot Mio] [--echange Mio] [--home Mio] [--lvm GROUPE]
[--luks FICHIER] [--noyau "…"] [--agrandir 0|1]`. `RACINE` est un dossier quelconque : couches de l'ISO sous un overlay (`avec-couches.sh`), archive WSL extraite,
`debootstrap`, racine modifiée par NTLike. Elle n'est pas changée.

### Étapes et durées **[E]** (serveur 26.04.1, 2 578 Mio, disque de 12 Gio, machine très chargée)

| Étape | Commandes | Durée |
|---|---|---|
| Partitions | `sfdisk --no-reread --no-tell-kernel` sur un fichier creux ; **racine toujours en dernier** | < 1 s |
| Volumes et systèmes de fichiers | `losetup --offset --sizelimit` par partition ; UUID **choisis avant** et donnés à `mke2fs -U`, `mkfs.xfs -m uuid=`, `mkfs.btrfs -U`, `mkswap -U` | < 1 s |
| Copie | `rsync -aHAXS --numeric-ids` depuis l'overlay | 108 s |
| Configuration | `fstab` par UUID, `machine-id` **vide** (pas absent), clés d'hôte SSH et `random-seed` retirés, `/etc/default/grub.d/60-ntlike.cfg` | < 1 s |
| initramfs | dans le chroot : `update-initramfs -c -k VERSION` pour chaque `/lib/modules/*` | 90 s, 108 Mo |
| Menu | dans le chroot : `update-grub` (périphérique de la racine et lien `/dev/disk/by-uuid` fournis à la main, sinon `root=/dev/loopN`) | 2 s |
| GRUB | BIOS : `grub-mkimage` et écriture directe ; UEFI : `mkfs.fat --offset`, `mcopy` | 1 s |

- La couche du serveur n'a **ni initrd (`/boot/initrd.img` est un lien mort), ni `grub.cfg`, ni `fstab`, ni fichiers UEFI** : c'est `curtin` qui les fait à
  l'installation. Un disque tout prêt doit donc les faire aussi. **[E]**
- **Bureau 24.04.5.1 : les couches n'ont ni noyau, ni GRUB, ni shim** (seulement `initramfs-tools` et `grub-common` ; pile `minimal` + `minimal.standard` + langue : 5 143 Mio, 135 652
  fichiers). Tout est dans `/pool` de l'ISO : `linux-generic-hwe-24.04` (7.0.0-31), `linux-image-oem-24.04`, `grub-pc`, `grub-efi-amd64-signed`, `shim-signed`, `efibootmgr`, pilotes NVIDIA.
  Un disque de bureau se fait donc aussi sans réseau, mais **il faut d'abord installer ces paquets** dans le chroot, `/pool` servant de dépôt. **[E : liste ; installation non essayée ici]**
- 26.04 fait l'initrd avec **dracut** (`update-initramfs` est une enveloppe du paquet `dracut`), 24.04 avec `initramfs-tools`. En dracut, `hostonly="no"`
  (`/etc/dracut.conf.d/60-ntlike.conf`) : sinon l'initrd ne contient que les pilotes de la machine de construction. **[E]**
- Dans un overlay, `du -x` ignore les couches basses : mesurer sans `-x`. **[E]**
- `shimx64.efi.signed` est un lien **absolu** (alternatives) : copier depuis l'intérieur du chroot. **[E]**

### Variantes construites **[E]** (petit serveur 26.04.1 : 806 Mio, sans pilotes de cartes, `snapd` ni `kdump-tools`)

| Disque | Construction | Occupé |
|---|---|---|
| GPT, ext4, 3 Gio | 66 s | 1 564 Mio |
| GPT, **LUKS2 + LVM** (racine, échange, `/home`), `/boot` de 1 Gio, 3 500 Mio | 85 s, dont 20 s de chiffrement | 2 093 Mio |
| le même sur 7 Gio | 161 s, dont 57 s de chiffrement | **5 761 Mio** |
| GPT, **btrfs** (`@`, `@home`, zstd:1), échange, 4 Gio | 69 s | 805 Mio |
| **MBR, xfs**, `/home` de 512 Mio, 4 Gio | 81 s | 1 332 Mio |

- **Chiffrer remplit le disque** (le vide devient du bruit : ni creux, ni compression). Construire le disque chiffré au plus petit et le laisser s'agrandir au premier démarrage.

### GRUB pour BIOS sans `grub-install`

`amorce-bios.sh` : `boot.img` dans le secteur 0 (octets 440 à 509 du disque gardés : signature et table), `core.img` (219 secteurs) dans la partition « BIOS
boot » de 1 Mio (type `21686148-6449-6E6F-744E-656564454649`), ou à partir du secteur 1 en MBR (2 047 secteurs libres). Champs à remplir : `boot.img` `0x5C` = premier
secteur de `core.img` (8 o), `0x66` = `90 90` ; premier secteur de `core.img` `0x1F4` = secteur suivant (8 o), `0x1FC` = nombre de secteurs restants (2 o). `core.img` :
`grub-mkimage -O i386-pc -c debut.cfg -p PREFIXE biosdisk part_gpt part_msdos search_fs_uuid normal configfile ext2|xfs|btrfs`, où `debut.cfg` contient
`search.fs_uuid UUID root` et `set prefix=($root)/boot/grub`. **[E : démarré]**

### UEFI et Secure Boot sans monter l'ESP

- `mkfs.fat -F 32 -s 8 -i ID -h DEBUT --offset DEBUT DISQUE TAILLE_KIO` (secteurs de 512), puis `mcopy -s -i DISQUE@@OCTETS EFI ::/`.
- **`-s` est obligatoire avec `--offset`** : sans lui, mkfs.fat calcule la grappe sur la taille du fichier entier (12 Gio → 8 Kio) ; l'ESP de 512 Mio n'a alors que
  65 469 grappes, moins que les 65 525 d'un FAT32, et le micrologiciel la lit comme du FAT16 : « failed to load Boot0001 … Not Found », alors que mtools la lit
  très bien. 4 Kio (`-s 8`) à partir de 260 Mio, 512 o (`-s 1`) en dessous. **[E : échec, puis démarrage après ce seul changement]**
- Fichiers : `/EFI/BOOT/{BOOTX64.EFI (shim), grubx64.efi, mmx64.efi}` et `/EFI/ubuntu/{shimx64.efi, grubx64.efi, mmx64.efi, BOOTX64.CSV, grub.cfg}`. Le GRUB signé lit
  **toujours `/EFI/ubuntu/grub.cfg`** (préfixe intégré), même lancé depuis `/EFI/BOOT` ; ce fichier de trois lignes cherche la racine par UUID et charge
  `/boot/grub/grub.cfg`. Aucune entrée NVRAM n'est nécessaire : le disque se déplace d'une machine à l'autre.
- `fbx64.efi` n'est pas copié par `disque.sh` (voir plus bas ce qu'il fait).

- **Signatures de shim [E : `signatures-efi.py`]** : le shim 15.8 d'Ubuntu (supports et paquets 24.04.5 et 26.04.1) n'est signé que par *Microsoft Corporation UEFI
  CA 2011* ; le shim 16.1 d'Azure Linux 3 l'est par la CA 2011 **et** la CA 2023. `resolute-updates` et `resolute-proposed` n'avaient pas de shim plus récent le 22 décembre 2026.
- **Conséquences [S]** : la CA 2011 a expiré en juin 2026 ; les micrologiciels ne regardent pas la date, donc les shims déjà signés démarrent toujours. Mais une machine livrée
  avec la seule CA 2023 refuse les supports actuels d'Ubuntu, et Canonical annonce que les mises à jour de shim à partir du quatrième trimestre 2026 demanderont la CA 2023 :
  **mettre à jour une image peut donc la rendre indémarrable, sous Secure Boot, sur un PC qui n'a que la CA 2011.** NTLike peut lire les signatures du shim de l'image et
  afficher « Secure Boot : certificat 2011 », « 2023 » ou « 2011 et 2023 ». Sur un PC : `mokutil --db | grep 'UEFI CA 2023'`.
  Sources : `discourse.ubuntu.com/t/microsoft-uefi-ca-rotation-what-it-means-for-ubuntu-users-and-vendors/82652`, `wiki.debian.org/SecureBoot/CAChanges`,
  `redhat.com/en/blog/expiration-secure-boot-signing-certificates-2026`, `wiki.almalinux.org/documentation/secure-boot-2023-certificates`.

### Systèmes de fichiers et noyau de destination

- Les options par défaut sont celles de la **machine de construction**, pas de l'image. Outils 24.04 : ext4 sans `orphan_file` ni `metadata_csum_seed` ; xfs avec `bigtime`,
  `inobtcount`, `rmapbt`. **[E]** Un noyau ou un GRUB plus ancien peut les refuser.
- xfs : `mkfs.xfs -c options=/usr/share/xfsprogs/mkfs/lts_{4.19,5.4,5.10,5.15,6.1,6.6}.conf` selon le noyau de l'image. ext4 : `-O ^orphan_file,^metadata_csum_seed` si
  l'outil est plus récent que l'image. Le plus sûr est d'utiliser **les outils de l'image elle-même** (`mke2fs`, `mkfs.xfs` lancés dans le chroot). **[N pour ce dernier point]**
- Couches du serveur 26.04.1 : contiennent déjà cryptsetup 2.8.4, lvm2, dracut 110, btrfs-progs 6.17.1, xfsprogs 6.18 : aucun paquet à ajouter pour LUKS, LVM, btrfs ou xfs.
  `kdump-tools` y est aussi : il réserve de la mémoire (`crashkernel=`) et refait un initrd au premier démarrage. À retirer d'un disque destiné à une petite machine. **[E]**

### `grub-install` à travers des boucles à décalage : marche, avec deux options (2.14, celui de l'image, dans son chroot)

`/dev` du chroot ne contient que la boucle du disque entier (A) et celle de la racine (B). Petits disques démarrés jusqu'au menu de GRUB. **[E]**

| Commande | Résultat |
|---|---|
| `grub-install --target=i386-pc --boot-directory=/boot A` | « Installation finished. No error reported. », mais **le disque ne démarre pas** (GRUB voit B comme un disque sans table et n'ajoute pas les modules de partition) |
| la même avec **`--modules="part_gpt part_msdos"`** | démarre en BIOS |
| `grub-install --target=x86_64-efi --efi-directory=/boot/efi --no-nvram` | refus : « doesn't look like an EFI partition » (`/boot/efi` est ici un simple dossier) |
| la même avec **`--force A`** | pose tous les fichiers dans le dossier ; copiés dans l'ESP par `mcopy -s`, ils démarrent **sous Secure Boot** |

- Fichiers posés : `/EFI/ubuntu/{shimx64,grubx64,mmx64}.efi, grub.cfg, BOOTX64.CSV` et `/EFI/BOOT/{BOOTX64,fbx64,mmx64}.efi`. Avec `--removable` : tout dans `/EFI/BOOT`, avec le
  GRUB des supports (`gcdx64`) et son `grub.cfg`, sans `fbx64`.
- `/EFI/BOOT/fbx64.efi` : sur une machine neuve, shim le lance ; il crée l'entrée NVRAM « ubuntu » d'après `BOOTX64.CSV`, puis
  démarre directement s'il n'y a pas de TPM ; **avec un TPM (tout PC récent), il redémarre la machine une fois**, sauf variable `FB_NO_REBOOT`. **[S : textes du binaire]**
- **Conseil : prendre `grub-install` de l'image** (Debian, Ubuntu : les deux cibles ; famille RPM : BIOS seulement) et garder `amorce-bios.sh` pour une image sans ces outils.
  `grub-install-essai.sh` le montre en entier : menu atteint en BIOS (2 s) et sous Secure Boot (11 s).
  Même disposition que l'installeur officiel, donc mêmes mises à jour ensuite. `disque.sh` écrit encore lui-même (les deux voies sont prouvées).

### Mises à jour de GRUB sur un tel disque

- `grub-efi-amd64-signed` et `shim-signed` ne réécrivent l'ESP que si **`/boot/grub/x86_64-efi/core.efi` existe** ; `grub-pc` ne réécrit le secteur d'amorçage que si
  `/boot/grub/i386-pc/core.img` existe. Sans ces fichiers, les correctifs de sécurité de GRUB n'atteignent jamais le disque. **[S : scripts des paquets 26.04 lus]**
- Avec ces fichiers, les réponses debconf `grub-efi/cloud_style_installation=true` et `grub-pc/cloud_style_installation=true` font viser le disque qui porte
  `/boot`, sans question ni nom de périphérique : à poser sur tout disque destiné à être cloné (VHDX, FOG).

### Famille RPM (`disque.sh` la reconnaît seul : pas de base dpkg)

Essai réel : Azure Linux 3 (seule distribution RPM accessible ici), racine de 282 Mio faite par `dnf --installroot` depuis `packages.microsoft.com`, disque GPT de 3 Gio
avec échange : **24 s, 332 Mio occupés** (initramfs dracut 21 s, 24 Mo). **[E]** Différences avec Debian/Ubuntu :

| Sujet | Debian, Ubuntu | Azure Linux 3 **[E]** | Fedora, RHEL, Alma, Rocky **[S]** |
|---|---|---|---|
| outils et dossier | `grub-*`, `/boot/grub` | `grub2-*`, `/boot/grub2` | idem |
| initramfs | `update-initramfs -c -k V` | `dracut --force --kver V /boot/initramfs-V.img` ; **le paquet du noyau n'en fait pas** dans un chroot | idem ; `kernel-install add V /lib/modules/V/vmlinuz` le fait aussi |
| fichiers UEFI signés | paquets `shim-signed`, `grub-efi-amd64-signed`, à copier | **déjà posés dans `/boot/efi/EFI/BOOT`** par `shim` et `grub2-efi-binary` : à déplacer dans l'ESP | `/boot/efi/EFI/BOOT` et `/boot/efi/EFI/<marque>` : `redhat`, `centos`, `fedora` (documents de Red Hat) ; `almalinux`, `rocky` : déduits de la table de Foreman, **à vérifier** |
| préfixe du GRUB signé | `/EFI/ubuntu` | **`/boot/grub2`** : c'est là, dans l'ESP, qu'il cherche `grub.cfg` | `/EFI/<marque>` |
| réglages | `/etc/default/grub.d/*.cfg` | `/etc/default/grub` (absent, à créer ; `grub.d` y est ignoré) | `/etc/default/grub` |
| entrées du menu | dans `grub.cfg` | dans `grub.cfg` (pas de module `blscfg`) | **fichiers BLS** `/boot/loader/entries/*.conf` |

- Le préfixe se lit dans le fichier signé (`modules-grub.py`) : `disque.sh` écrit donc la suite au bon endroit sans table de distributions. **[E]**
- Ne **jamais** lancer `grub2-install` en UEFI sur cette famille : il remplacerait le GRUB signé par un GRUB sans signature. Anaconda et curtin (MAAS) ne le lancent qu'en BIOS. **[S : anaconda
  `bootloader/efi.py`, `grub2.py` ; curtin `commands/install_grub.py`]**
- BLS (Fedora, RHEL 8+) **[S : anaconda `bootloader/utils.py`]** : `/etc/default/grub` avec `GRUB_ENABLE_BLSCFG=true` ; effacer les anciennes entrées (leur nom contient
  l'ancien `machine-id`) ; `kernel-install add VERSION /lib/modules/VERSION/vmlinuz` pour chaque noyau ; puis `grub2-mkconfig -o /etc/grub2.cfg`.
- **`/etc/kernel/cmdline` doit exister avant tout `kernel-install`** : sans lui, l'entrée reçoit la ligne `/proc/cmdline` de la machine de construction (constaté : les options
  du noyau d'ici se sont retrouvées dans l'entrée). `kernel-install` demande aussi un `machine-id` non vide. **[E : systemd 255, disposition `bls`]**
- **Piège des clones** : quand l'entrée porte le nom du `machine-id`, systemd ajoute `systemd.machine_id=…` à la ligne du noyau : toutes les machines clonées gardent le même
  identifiant, même avec `/etc/machine-id` vide. **[E]** Écrire un nom fixe dans `/etc/kernel/entry-token` avant de créer les entrées. **[S : kernel-install(8)]**
- **Changer la ligne du noyau** : `grubby --update-kernel=ALL --args="…" --remove-args="…"` marche dans un chroot, sans GRUB installé, mais ne change que les fichiers BLS
  (et `kernelopts` de `grubenv` s'il existe) ; ni `/etc/kernel/cmdline`, ni `/etc/default/grub` : le prochain noyau reprendrait l'ancienne ligne. Écrire les **trois** endroits.
  `grubby --set-default` écrit `saved_entry` dans `/boot/grub2/grubenv`, à créer avant (`grub2-editenv … create`). **[E : grubby 8.40, version BLS de Red Hat]**
- SELinux (Fedora, RHEL) : fichiers créés hors du système = sans étiquette ; créer `/.autorelabel`, sans quoi SSH refuse les connexions **[S : curtin]**. Un premier démarrage de plus.
- Racine sur LVM ou RAID : `add_dracutmodules+=" lvm "` et `lvmconf="yes"` avant dracut, ou `rd.auto=1` sur la ligne du noyau **[S : curtin]**.

### Démarrages vérifiés (QEMU sans accélération, machine très chargée ; l'état est écrit par le système lui-même sur la console)

| Disque | Mode | Durée jusqu'à l'état | Constat **[E]** |
|---|---|---|---|
| serveur 26.04.1, GPT, ext4 | BIOS | 544 s, arrêt compris | aucune unité en échec |
| le même | UEFI | environ 1 500 s (invite à 1 340 s ; `kdump-tools` refait un initrd) | aucune unité en échec, adresse IP, `/boot/efi` monté |
| le même | **UEFI + Secure Boot** (clés Microsoft) | 465 s (`kdump-tools`, `snapd`, `apparmor` masqués pour l'essai) | `SecureBoot enabled`, noyau verrouillé (`integrity`) ; une unité en échec : `networkd-dispatcher` |
| petit serveur, **LUKS2 + LVM**, 3,4 Gio présenté sur 12 | UEFI | 827 s, arrêt compris | phrase demandée à l'écran et sur la console série, volume ouvert, racine, `/home` et échange actifs ; partition agrandie, **puis volume refusé au démarrage suivant** (voir plus bas) |
| le même, `agrandir.sh` corrigé, deux démarrages courts | noyau lancé sans chargeur | 1 : coupé à 722 s ; 2 : état à 313 s | 1 : partition de 4 016 128 à 22 013 952 secteurs (multiple de 8), mais mode de secours, l'ESP ayant paru après 90 s ; 2 : **volume ouvert et agrandi à 10,5 Gio**, `racine` de 1,40 à 9,98 Gio, `/` de 9,8 Gio, `/boot` et `/boot/efi` montés, service retiré |
| **Azure Linux 3** (famille RPM), 3 Gio présenté sur 6 | **UEFI + Secure Boot** | coupé à 300 s, avant l'état | shim, GRUB signé, menu, noyau (« UEFI Secure Boot is enabled », verrouillé), initramfs dracut, racine définitive, systemd ; partition agrandie à 11 266 048 secteurs ; aucune unité en échec jusque-là |
| petit serveur, **MBR + xfs** | BIOS | coupé à 100 s | GRUB, noyau, systemd de l'initrd lancé |
| petit serveur, **btrfs** | UEFI + Secure Boot | coupé à 100 s | menu lu dans `/@/boot/grub`, compte à rebours de 30 s (voir ci-dessous) ; noyau non atteint |

Sur le disque du serveur, dans les trois cas : racine agrandie de 11,5 à 19,5 Gio, capacités de `ping` et `mtr-packet` gardées, `machine-id` neuf, adresse par DHCP, aucune entrée NVRAM nécessaire.

- **Ubuntu, `/boot` sur btrfs, LVM ou RAID, en UEFI : menu de 30 s à chaque démarrage**, car GRUB ne peut pas y écrire `grubenv` (`recordfail_broken` dans `/etc/grub.d/00_header`).
  `GRUB_RECORDFAIL_TIMEOUT=5` dans `/etc/default/grub.d` le ramène à 5 s. **[E : script de l'image exécuté avec et sans]** Vaut aussi après un arrêt brutal sur ext4.
- `disque.sh` a reçu `nofail` (ESP) et `GRUB_RECORDFAIL_TIMEOUT=5` **après** ces essais : blocs exécutés seuls, disque complet non refait. **[N]**

### Premier démarrage : place libre

`agrandir.sh`, lancé par `ntlike-agrandir.service` (avant `sysinit.target`, se retire) : `sfdisk -N`, `partx --update`, `cryptsetup resize`, `pvresize`, `lvextend`, puis
`resize2fs`, `xfs_growfs` ou `btrfs filesystem resize`. Disque de 12 Gio présenté sur 20 Gio : `/` passe à 19,5 Gio au premier démarrage. **[E]**

**Défauts trouvés en éprouvant ce premier démarrage** (le premier n'apparaît qu'au second démarrage) :

- **Partition agrandie jusqu'au dernier secteur = volume LUKS2 perdu.** Avec des secteurs de 4 096 octets, dm-crypt refuse une partition dont la taille n'en est pas un multiple :
  « crypt: Device size is not multiple of sector_size feature », phrase juste mais volume fermé, au **deuxième** démarrage seulement (22 015 967 secteurs). L'en-tête est
  intact **[E]** ; réparer = ramener la partition à un multiple de 8 secteurs **[N]**. Donner une taille en Mio entiers, jamais `, +` ; même danger avec tout autre outil d'agrandissement.
- **L'initrd n'attend que 90 s un volume chiffré** (délai par défaut de systemd), puis abandonne : « Timed out waiting for device », constaté ici sur une machine
  très chargée. `rd.luks.options=UUID=discard,x-systemd.device-timeout=0` sur la ligne du noyau lève la limite (systemd affiche « no limit » ; volume vu après 73 s) **[E]**. L'initrd de dracut ne contient pas `crypttab` : sans cette option, `discard` n'y est pas appliqué non plus.
- **Le même délai de 90 s vaut pour chaque ligne de `fstab`** : `/boot/efi` vu trop tard a mis le système en mode de secours (« You are in emergency mode ») **[E]**. `disque.sh`
  écrit donc `nofail` pour l'ESP, dont le système n'a pas besoin pour fonctionner **[S : systemd.mount(5) ; ajouté après les essais]**.
- **Table MBR et disque de plus de 2 Tio** : avec une taille explicite, `sfdisk` compte modulo 2^32 et peut rétrécir la partition. Taille plafonnée à 2 Tio. **[E : calcul sur des fichiers creux, GPT et MBR, de 5 Gio à 3,6 Tio]**
- Un volume LUKS ouvert ne grandit pas sans la phrase : la partition grandit au premier démarrage, le volume, LVM et le système de fichiers au deuxième.

## 2. Méthodes sans pilote particulier

| Besoin | Méthode qui marche partout **[E]** | Demande un module (absent ici) |
|---|---|---|
| partitions d'une image | `sfdisk --json FICHIER`, puis `losetup --offset O --sizelimit L` | `losetup -P` : lecture des tables par le noyau |
| ESP et toute FAT | `mkfs.fat --offset` + mtools (`mcopy -i FICHIER@@OCTETS`) | `mount -t vfat` |
| volumes LVM : créer | `pvcreate`, `vgcreate`, `lvcreate -an -Zn -Wn`, tous avec `--driverloaded n` et `devices { filter=[…] use_devicesfile=0 }` | activer un volume (`dm-mod`) |
| volumes LVM : lire et écrire | volume linéaire = `début de partition + pe_start + premier bloc × taille de bloc` (`lvs --segments -o devices`), puis `losetup --offset` | instantanés, RAID, thin |
| LUKS : créer | système de fichiers en clair, puis `cryptsetup reencrypt --encrypt --reduce-device-size 32M --resilience none --sector-size 4096` **sur place** | ouvrir un volume existant (`dm-crypt`) |
| lire un qcow2, VHDX, VMDK, VDI, VHD | `qemu-storage-daemon --export type=fuse` : l'image devient un fichier brut, donc `losetup` | `qemu-nbd` (nbd) |
| ext4 sans montage | `mke2fs -d DOSSIER -E offset=…` | — |
| btrfs sans montage | `mkfs.btrfs --rootdir DOSSIER [--shrink]` (sous-volumes : `--subvol rw:@ --subvol default:…`, présent en 6.17.1 (26.04), absent en 6.6.3 (24.04)) | — |

- Paquets de la distribution hôte (24.04) : `fdisk`, `e2fsprogs`, `xfsprogs`, `btrfs-progs`, `dosfstools`, `mtools`, `rsync`, `python3`, `qemu-utils` (contient `qemu-storage-daemon`),
  `fuse3`, `lvm2`, `cryptsetup-bin` ; en plus pour une clé à plusieurs images : `xorriso`, `grub-common`, `grub-pc-bin` ; pour Fedora et RHEL : `isomd5sum`. Aucun service ni module.
- **WSL 2** : boucle, ext4, squashfs, btrfs (depuis 5.10.81.1) et LUKS (depuis 5.10.16.3) y sont **[S : release-notes de WSL]** ; la configuration exacte n'a pas pu être lue. Les
  méthodes de la colonne du milieu ne demandent que les boucles et le système de fichiers de la racine : **NTLike n'a pas à savoir quels modules sont là.** `losetup -P` et le
  montage vfat ne sont que des raccourcis.
- Vérification du LUKS fait hors ligne : volume déchiffré par un programme Python indépendant (clé tirée de l'en-tête, AES-XTS), `e2fsck` et sommes justes. Vitesse
  mesurée : 50 Mio/s sur une machine chargée. Garder 32 Mio libres à la fin de la partition avant de chiffrer. **[E]**
- `qemu-img create -f luks` ne fait que du LUKS1. **[E]**
- LVM écrit une copie des métadonnées dans `/etc/lvm/archive` de la machine de construction : `backup { backup=0 archive=0 }`. **[E]**

### Fidélité de la copie **[E]** (droits, setuid, propriétaires, liens, creux, périphériques, tubes, capacités, ACL, attributs, dates)

| Outil | Résultat |
|---|---|
| `rsync -aHAXS --numeric-ids` vers ext4, xfs | identique (xfs ajoute son propre attribut `trusted.SGI_ACL_FILE` pour les ACL) |
| `mke2fs -d` (e2fsprogs 1.47.0) | identique |
| `mkfs.btrfs --rootdir` | identique (nombre de liens d'un dossier toujours 1 sur btrfs) |
| `mkfs.erofs` | identique |
| `mksquashfs` / `unsquashfs` 4.6 | **perd les ACL POSIX** (« Unrecognised xattr prefix system.posix_acl_access ») ; le reste identique |

- Conséquence : une racine refermée en squashfs perd ses ACL (`/var/log/journal` surtout) ; `systemd-tmpfiles` les remet au démarrage. Un disque fait par rsync les garde.

## 3. Formats de disque

### Écriture : `qemu-img convert` **[E]** (en-têtes relus par `entete-disque.py`, contenu comparé par `qemu-img compare` : identique dans les dix cas)

| Cible | Options | Constat |
|---|---|---|
| Hyper-V | `-O vhdx -o subformat=dynamic,block_size=1M` | bloc de 1 Mio, secteurs logique et physique de 512. **Sans `block_size`, bloc de 8 Mio** : fichier de 126 Mo au lieu de 68 pour 50 Mo de données. Microsoft conseille aussi 1 Mio (32 par défaut dans `New-VHD`) et `mkfs.ext4 -G 4096` **[S]** |
| Azure, VHD fixe | `-O vpc -o subformat=fixed,force_size=on` | taille exacte + 512 o de pied. **Sans `force_size`, la taille est arrondie à la géométrie CHS** (1 073 995 776 o) : refusée par Azure, qui veut un VHD fixe d'une taille multiple de 1 Mio, 1 023 Go au plus **[S]**. QEMU 2.2.1 à 2.5 : défaut connu, ne pas s'en servir **[S]** |
| VirtualBox | `-O vdi` | bloc de 1 Mio |
| VMware (transport, OVA) | `-O vmdk -o subformat=streamOptimized,adapter_type=lsilogic` | grain de 64 Kio compressé |
| VMware Workstation | `-O vmdk -o adapter_type=lsilogic,hwversion=19` | `monolithicSparse` |
| Proxmox, KVM | `-O qcow2 -c -o compression_type=zstd` | le plus petit ; `zlib` si QEMU < 5.1 **[S : phoronix.com/news/QEMU-5.1-Released]** |
| brut | `-O raw`, puis `zstd -T0` ou `gzip` | FOG et `dd` |

- Sources Microsoft : `learn.microsoft.com/windows-server/virtualization/hyper-v/best-practices-for-running-linux-on-hyper-v`,
  `learn.microsoft.com/azure/virtual-machines/linux/create-upload-generic`.
- Hyper-V : une machine de génération 2 démarre un Linux sous Secure Boot seulement avec le modèle `MicrosoftUEFICertificateAuthority` :
  `Set-VMFirmware -VMName X -SecureBootTemplate MicrosoftUEFICertificateAuthority`.
  **[S : learn.microsoft.com/windows-server/virtualization/hyper-v/generation-2-virtual-machine-security-features]**
- qemu-img 8.2 écrit toujours un VHDX à secteurs physiques de 512 o ; Windows crée les siens en 4 096. Sans effet sur le démarrage ; `Set-VHD -PhysicalSectorSizeBytes 4096`
  change ce champ sous Windows. **[N]**

### Modifier un disque existant : `image-disque.sh IMAGE SORTIE SCRIPT [compact]` **[E]** (image de cloud Ubuntu 24.04 minimale, qcow2 de 233 Mio, disque de 3,5 Gio)

1. couche `qcow2` au-dessus de l'image : l'original n'est jamais écrit ;
2. `qemu-storage-daemon --export type=fuse,…,writable=on` la montre comme un fichier brut ;
3. partitions par `sfdisk --json`, une boucle par partition, type lu par `blkid -p` ; volumes LVM linéaires par leur décalage ;
4. racine = premier système de fichiers qui contient `etc/fstab` (ou `@`, `root` : sous-volumes btrfs) ; `/boot` et `/home` montés d'après `fstab` ; ESP laissée à mtools ;
5. script exécuté dans le chroot ; `fstrim` (1,9 Gio rendus) ;
6. `compact` : `e2fsck -fy`, `resize2fs -M`, puis `qemu-img resize --shrink` et **table GPT réécrite en entier** avec les mêmes identifiants ;
7. `qemu-img convert` vers le format de sortie.

| Opération | Durée | Résultat |
|---|---|---|
| modifier, écrire en VHDX | 19 s | 547 Mio, disque virtuel de 3 584 Mio |
| modifier, réduire, écrire en qcow2 zstd | 30 à 46 s | 228 Mio, disque virtuel de 1 980 Mio |
| modifier, réduire, écrire en VHDX | 30 s | 546 Mio, disque virtuel de 1 980 Mio |

- Le VHDX réduit puis présenté sur un disque de 10 Gio **démarre en UEFI (286 s) et en BIOS (250 s)** dans QEMU sans accélération ; `cloud-init` lit
  `/var/lib/cloud/seed/nocloud/{meta-data,user-data}` posés par le script, agrandit la racine à 9 Gio, refait `machine-id` et clés SSH ; aucune unité en échec. **[E]**
- Réduire : `sfdisk` refuse une table GPT dont la copie de secours est hors du disque. Il faut lire la table **avant** de couper, puis la réécrire
  (`label-id`, `first-lba`, `uuid`, `type`, `name`, `attrs`) avec `--wipe never`. Le code d'amorçage du secteur 0 est gardé. **[E]**
- Une racine suivie d'une autre partition, ou en xfs, ne se réduit pas : refaire le disque par `disque.sh` à partir de la racine montée.
- Volume chiffré : signalé et laissé (il faut la phrase et `dm-crypt`).

## 4. Clés USB

### 4.1 ISO hybride écrit tel quel (cas normal : une image, une clé)

- **`RawDiskWriter.cs`** (C#, .NET seul, sans outil ni WSL) écrit l'image et la relit : `essai.sh`, sur un périphérique boucle de 1 Gio. **[E]**

| Essai **[E]** | Résultat |
|---|---|
| ISO réel de 816 Mio, écriture puis relecture sans cache | identique (vérifié aussi par `cmp`) ; relecture en 1,4 s |
| image de 5 000 192 o vers des secteurs de 4 096 | dernier secteur complété par des zéros, identique |
| un octet changé à 300 Mio | relecture : « différence à partir de 314572800 » (le bon Mio), code 1 |
| annulation en cours d'écriture | premier Mio nul, aucune table de partitions : la clé ne semble pas bonne |
| disque trop petit | refusé avant toute écriture |
| disque monté (Linux) | refusé par le noyau : ouverture avec `O_EXCL` (« Le disque est utilisé »), vaut aussi pour LVM, LUKS et RAID |

- Méthode : premier Mio (table et amorçage) mis à zéro d'abord et **écrit en dernier** ; blocs de 4 Mio, tampons alignés sur 4 096, tailles arrondies au secteur ;
  somme SHA-256 calculée pendant la lecture ; relecture complète comparée octet par octet. Certaines clés annoncent une capacité fausse : la relecture est la seule preuve.
- **Windows (écrit et compilé, non essayé faute de Windows ici) [N]**, d'après learn.microsoft.com **[S]** :
  - une écriture sur un disque n'est acceptée que hors de tout volume, ou dans un volume **verrouillé ou démonté explicitement** (`windows/win32/api/fileapi/nf-fileapi-writefile`,
    remarques). Donc soit vider la clé avant (comme le fait déjà le module des clés Windows), soit, pour chaque volume du disque : ouvrir `\\?\Volume{…}` en partage lecture et
    écriture, `FSCTL_LOCK_VOLUME` 0x90018 (échoue si un fichier est ouvert), `FSCTL_DISMOUNT_VOLUME` 0x90020 (`…/api/winioctl/ni-winioctl-fsctl_lock_volume`). Le verrou tombe quand
    le descripteur se ferme : le garder jusqu'à la fin. Volumes d'un disque : `IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS` 0x560000 ;
  - ouvrir `\\.\PhysicalDriveN` par `CreateFileW` (`FILE_FLAG_NO_BUFFERING | FILE_FLAG_WRITE_THROUGH`), puis `RandomAccess.Write` sur ce descripteur : aucune page ne dit que
    `File.OpenHandle` accepte un disque. Sans cache, adresse du tampon, position et taille multiples du secteur (`…/fileio/file-buffering`) ;
  - taille et secteur : `Get-Disk` (`Size`, `LogicalSectorSize`) ou `IOCTL_DISK_GET_LENGTH_INFO` 0x7405C, pas `FileStream.Length` ; à la fin, `IOCTL_DISK_UPDATE_PROPERTIES` 0x70140 ;
  - droits d'administrateur.
- **Essai à faire sur la CI Windows, sans clé réelle** : `diskpart` (`create vdisk`, `attach vdisk`) donne un vrai `\\.\PhysicalDriveN` jetable ; y créer un volume avec une lettre
  (pour éprouver le verrou), écrire, relire, détacher. Toujours prendre le numéro du disque qui vient d'être attaché, jamais un numéro fixe : `PhysicalDrive0` est le disque du système.
- À reprendre du module clé USB existant (`wave4/usb-key`) : `ListDisks.ps1` et `IUsbDiskReader`, `UsbDisk.IsRemovable`, `FindBlocker` (disque du système, disque de la source…),
  identité du disque (chemin, taille, numéro de série, signature) relue juste avant l'effacement, codes NTL-USB. Seule l'étape d'écriture change.
- **Ce que Windows montre ensuite** (tables lues dans les images **[E]**, affichage **[N]**) :

| Image | Table | Partitions |
|---|---|---|
| Ubuntu 24.04, 26.04 | GPT (et MBR de protection avec une entrée active de type 0, pour certains BIOS) | 1 : l'ISO entier à partir du secteur 64, type **« données de base Microsoft »**, attribut lecture seule ; 2 : ESP de 5 Mio ; 3 : 300 Kio, données de base |
| Ubuntu 20.04.1 « legacy » | MBR | 1 : type 0, image entière, active ; 2 : type EF, 3,9 Mio |

  Windows ne lit pas ISO 9660 sur une partition de clé : il propose de **formater** les partitions de données de base des images récentes. À dire en une ligne à la fin
  de l'écriture (« Ne formatez pas la clé si Windows le propose »).
- La clé garde la place restante libre. **Ne pas y ajouter de partition depuis Windows** : la copie de secours de la GPT est à la fin de l'image, pas de la clé.

- **WSL ne peut pas écrire une clé** : `wsl --mount` ne prend ni les clés USB ni les lecteurs de cartes **[S : microsoftdocs, `wsl2-mount-disk.md`]**. L'écriture se fait donc côté
  Windows, en C#. Une clé composée (plusieurs images, persistance) se prépare comme un fichier disque dans WSL (`cle-multi.sh` accepte un fichier creux), puis s'écrit de la
  même façon.

### 4.2 Persistance

- **Ubuntu crée lui-même la partition de persistance.** Sur une clé écrite en brut, casper ajoute au démarrage une partition ext4 `writable` dans la place libre
  (100 Mio au moins, début aligné sur 4 096 secteurs), sauf `nopersistent` ; sans `persistent`, elle ne reçoit que les journaux. **Il suffit donc d'ajouter
  `persistent` à la ligne du noyau** (menu de l'ISO). Étiquette `writable` (20.04 et suivants) ou `casper-rw` ; en 18.04, `casper-rw` seul et aucune création.
  Fichier `writable`/`casper-rw` : seulement sur FAT (4 Gio au plus) ; `persistent-path=` permet un dossier par image. `home-rw`, `toram`, `todisk=`. **[S : casper 1.394 à 26.10]**
- Une partition `writable` est **partagée par toutes les images Ubuntu de la clé** : deux versions différentes s'y mélangeraient. Clé à plusieurs images : persistance pour
  une seule, ou aucune. **[S]**
- Debian live : volume étiqueté (ou nommé en GPT, ou fichier) `persistence` avec un fichier `persistence.conf` contenant `/ union`, et `persistence` sur la ligne. **[S]**
- Famille Fedora (dracut `dmsquash-live`) : `rd.live.overlay=LABEL=…:/chemin`. `/chemin` est un dossier (overlayfs, avec un dossier voisin `ovlwork`) ou un fichier ; sans
  chemin : `/LiveOS/overlay-<étiquette>-<uuid>`. **Emplacement introuvable : le démarrage s'arrête et attend Entrée**, sauf `rd.live.overlay.nouserconfirmprompt=1`. Le module
  facultatif `dmsquash-live-autooverlay` crée la partition au premier démarrage si l'initrd le contient. **[S : code de dracut 102 (Azure Linux 3) ; aucune image Fedora essayée]**

### 4.3 Plusieurs images sur une clé

- **GRUB signé d'Ubuntu, modules intégrés (aucun autre n'est chargé sous Secure Boot)** **[E : `modules-grub.py`]** :
  - GRUB des supports (`gcdx64`, `/EFI/boot/grubx64.efi` des ISO) : `loopback iso9660 ext2 fat xfs btrfs squash4 hfsplus zfs search* regexp probe chain linux tpm` ; `ntfs` en 24.04
    (2.12) mais **plus en 26.04** (2.14) ; **ni exfat, ni udf, ni lvm, ni luks**. Il cherche son menu ainsi : `$prefix` (`/boot/grub`) s'il existe, sinon le volume qui
    contient `/.disk/info` ou `/.disk/mini-info`, puis `$prefix/x86_64-efi/grub.cfg`, `$prefix/grub.cfg`, enfin le dossier du fichier EFI. Une clé n'a donc besoin que de
    `/boot/grub/grub.cfg` dans sa partition FAT32.
  - GRUB des disques (`grubx64.efi.signed` 2.14) : les mêmes, plus `lvm luks mdraid09 mdraid1x raid5rec raid6rec` ; **pas de `luks2`**. Préfixe `/EFI/ubuntu`.
- `iso-scan/filename=/chemin.iso` (Ubuntu) cherche sur ext2/3/4, xfs, btrfs, vfat, ntfs, iso9660, udf (24.04 et suivants) : **jamais exFAT**. **[S]** Fedora et dérivées
  (dracut) : même option, `mount -t auto`. Debian live : `findiso=/chemin.iso`. **[S]**

- **`cle-multi.sh CLE GRUB IMAGE.iso…`** : GPT, « BIOS boot » de 1 Mio, `NTLIKE` (FAT32, 256 Mio : shim, `gcdx64`, menu), puis par image une partition avec les octets de l'ISO et une
  petite partition avec son image EFI (El Torito), enfin `writable` au besoin. Deux entrées par image : son propre menu (`search --fs-uuid` + `configfile`) et son propre chargeur
  (`chainloader`, toute distribution sous Secure Boot). Serveur 26.04.1 + serveur 20.04.1, 3,6 Go : 30 s. 128 partitions au plus, donc une soixantaine d'images. **[E]**

| Démarrage de cette clé **[E]** | Résultat |
|---|---|
| UEFI + Secure Boot, noyau de l'image 26.04 lancé par le menu de la clé | noyau et initrd de la bonne image, 59 s |
| BIOS, menu de l'image 20.04 | menu de l'image affiché, puis entrée par défaut lancée (écran noir, essai coupé à 60 s) |
| UEFI + Secure Boot, chargeur de l'image 26.04 | **menu de l'autre image** (20.04), puis « bad shim lock signature » |
| la même, après correction de `cle-multi.sh` | son propre menu (« Try or Install Ubuntu Server ») |

- **Deux images Ubuntu ou Debian sur une clé se confondent** : le GRUB signé de leurs supports prend le premier volume qui contient `/.disk/info`, donc peut-être celui d'une autre image.
  `cle-multi.sh` écrit dans la partition EFI de chaque image un `grub.cfg` de trois lignes (`search --fs-uuid`), au préfixe lu dans le GRUB lui-même : il est lu d'abord.
- Les petites partitions EFI des images sont de type « Linux », pas ESP : le micrologiciel ne propose alors que le menu de la clé et Windows ne leur donne pas de lettre.

| Disposition | Secure Boot | Taille d'un ISO | Fichiers visibles sous Windows | Limites |
|---|---|---|---|---|
| **une partition par ISO** (`cle-multi.sh`), octets tels quels | oui | sans limite | non | changer une image = refaire la clé |
| ISO en fichiers sur ext4, boucle GRUB + `iso-scan` | oui (GRUB d'Ubuntu ou de même éditeur que le noyau) | sans limite | non | seulement les images prévues pour (`loopback.cfg`) ; pas l'installeur Debian |
| ISO en fichiers sur FAT32 | oui | **moins de 4 Gio** | oui | idem ; exclut le bureau Ubuntu (6,2 Go) |
| ISO en fichiers sur exFAT ou NTFS | **non** avec le GRUB signé 26.04 | sans limite | oui | il faut un GRUB sans signature |

## 5. Lire un ISO sans outil (C#)

`Iso9660.cs` : une classe, .NET seul, utilisable sous Windows et Linux sans droits. API : `Open`, `VolumeId`, `Modified`, `Naming`,
`BootImages`, `IsTruncated`, `Walk()`, `List(chemin)`, `Find(chemin)` (liens suivis dans l'image), `OpenRead` (flux), `ReadText`. Chaque `IsoEntry` donne
`Extents` (position et longueur en octets) : c'est directement le `-o` d'`unsquashfs` ou le `--offset`/`--sizelimit` de `losetup`.

### Résultats **[E]**

| Image | Éléments | Écarts avec `xorriso -find / -exec lsdl` (type, droits, taille, cible des liens) | Contenu des fichiers ≤ 1 Mio, comparé par SHA-256 |
|---|---|---|---|
| ubuntu-20.04.1-legacy-server | 3 227 | 0 | 2 126 sur 2 126 identiques |
| ubuntu-26.04.1-live-server | 991 | 0 | 792 sur 792 |
| ubuntu-24.04.5.1-desktop (6,2 Go) | 1 324 | 0 | 933 sur 933 |

- Liste complète : 95 à 182 ms, démarrage de .NET compris. Images de synthèse (`iso-synthetiques.sh`) : dossiers profonds déplacés (`rr_moved`), noms de
  255 octets, liens de plus de 600 caractères (suites CE et SL), 700 fichiers dans un dossier, Joliet seul, ISO 9660 seul, pont UDF, fichier de
  5 000 000 001 octets en deux morceaux : mêmes résultats que xorriso.
- 15 000 images abîmées au hasard : aucune boucle, aucune exception imprévue, 113 ms au pire.
- Pièges vus : genisoimage coupe les liens symboliques longs et annonce une longueur trop grande (prendre `min(longueur, reste)`) ; `4 Gio - 2 Kio` au
  plus par morceau, donc un gros fichier a **plusieurs enregistrements de même nom** (indicateur 0x80 sauf sur le dernier).

### Structures exactes

- Secteurs de 2 048 octets. Descripteurs à partir du secteur 16 : octet 0 = type (0 amorçage, 1 principal, 2 supplémentaire, 255 fin), octets 1 à 5 `CD001`.
- Descripteur principal (petit-boutiste d'abord, puis gros-boutiste) : système 8 (32 o), **nom du volume 40 (32 o)**, taille du volume en blocs 80,
  taille de bloc 128, **enregistrement de la racine 156 (34 o)**, éditeur 318, préparateur 446, application 574 (128 o chacun), création 813, **modification 830**
  (17 o ; c'est l'UUID vu par Linux, `AAAA-MM-JJ-HH-MM-SS-CC`), **zone libre 883 à 1394** (512 o : `implantisomd5`).
- Enregistrement de dossier : longueur 0 (0 = aller au secteur suivant), attributs étendus 1, bloc 2, taille 10, date 18 (7 o : années depuis 1900, fuseau
  en quarts d'heure), **indicateurs 25** (0x02 dossier, 0x04 associé, 0x80 suite dans l'enregistrement suivant), entrelacement 26-27, longueur du nom 32,
  nom 33. La zone système suit le nom (complété à un nombre pair). Nom `\0` = « . », `\1` = « .. ».
- Rock Ridge (zone système, entrées `signature(2) longueur(1) version(1) données`) : `SP` dans le « . » de la racine (`BE EF`, puis nombre d'octets à
  sauter partout ailleurs) ; `CE` suite (bloc, décalage, longueur, chacun sur 8 o) ; `ST` fin ; `PX` droits ; `NM` nom (1er octet : indicateurs), à
  concaténer ; `SL` lien, composants `indicateurs(1) longueur(1) texte` avec 1 = continue, 2 = « . », 4 = « .. », 8 = racine ; `TF` dates dans l'ordre des
  bits ; `CL` dossier déplacé (bloc réel, taille lue dans son « . ») ; `RE` à cacher ; `ZF` fichier zisofs (refusé).
- Joliet : descripteur de type 2 avec `%/@`, `%/C` ou `%/E` en 88 ; noms UCS-2 gros-boutistes. Priorité : Rock Ridge, Joliet, ISO 9660.
- El Torito : secteur du catalogue en 0x47 du descripteur `EL TORITO SPECIFICATION` ; entrée de validation (plateforme en 1, `55 AA` en 30), entrée par défaut
  en 32, sections `0x90`/`0x91` (plateforme en 1, nombre en 2) ; image : `0x88`, secteurs en 6, bloc en 8. Plateforme 0 = BIOS, 0xEF = UEFI.

- UDF : aucune image Linux lue ou décrite ici n'en a besoin (Ubuntu, `lorax` pour Fedora/RHEL : `xorrisofs -R -J`, `-iso-level 3` si l'image système dépasse
  4 Gio, donc un fichier en plusieurs morceaux **[S : lorax/share/templates.d/99-generic/x86.tmpl]**). UDF ne sert qu'aux ISO de Windows.

## 6. Sommes et contrôles du support

| Famille | Contrôle au démarrage | Effet d'une différence | À faire après modification |
|---|---|---|---|
| Ubuntu 21.04 et suivants (casper ≥ 1.457) | service `casper-md5check` (priorité basse) : lit `/cdrom/md5sum.txt` | seulement un message ajouté si l'installation échoue (subiquity lit `/run/casper-md5check.json`) **[S]** | refaire les lignes changées de `md5sum.txt` |
| Ubuntu 20.04 (casper 1.445) | dans l'initrd, **à chaque démarrage, bloquant** : relit tout le support ; Ctrl+C ou `fsck.mode=skip` | message, 5 s d'attente (10 s par fichier absent), puis démarrage **[S]** | idem, ou `fsck.mode=skip` |
| Ubuntu 18.04 (1.394) | seulement avec `integrity-check` | — **[S]** | idem |
| Debian live (live-boot) | seulement avec `verify-checksums` **[S : live-boot.7]** | — | `md5sum.txt` |
| Debian installeur | jamais ; menu « vérifier l'intégrité » | — | `md5sum.txt` |
| Fedora, RHEL et dérivées (dracut) | entrée « Test this media » : `rd.live.check` → `checkisomd5` | **arrêt : message, attente de 12 heures puis échec** ; **une somme absente compte comme un échec** (code 1) **[E pour le code, S pour l'arrêt]** | `implantisomd5 --force IMAGE`, ou retirer `rd.live.check` des menus |

- `fsck.mode=skip` sur la ligne du noyau supprime le contrôle d'Ubuntu (résultat « skip »). **[S : casper-md5check.c]**
- `md5sum.txt` d'Ubuntu ne contient jamais `/boot.catalog`, `/boot/grub/i386-pc/eltorito.img` (modifié par `-boot-info-table`) ni `/md5sum.txt` ; celui de 24.04 ignore
  aussi tout `/boot/grub/i386-pc` et `/EFI` ; celui de 20.04 ignore `/isolinux`. Règle : **garder la liste d'origine, recalculer les seuls fichiers changés,
  retirer les fichiers supprimés, ajouter les nouveaux** ; rien d'autre n'est relu (6 Go évités). **[E : listes comparées]**
- `implantisomd5` (paquet `isomd5sum`, universe) écrit dans la zone libre du descripteur principal (secteur 16, octet 883, 512 o) :
  `ISO MD5SUM = …;SKIPSECTORS = 15;RHLISOSTATUS=0;FRAGMENT SUMS = …;FRAGMENT COUNT = 20;…`. La somme est le MD5 des `taille du volume - 15 × 2 048` premiers octets, cette
  zone remplie d'espaces. **[E : recalculée en Python]** xorriso **efface** cette zone quand il réécrit l'image : `implantisomd5 --force` vient donc en dernier. **[E]**
- Codes de `checkisomd5` : 0 bon, 1 mauvais **ou somme absente**, 2 interrompu (Échap). **[E pour 0 et 1]**
- `boot.catalog` : refait par xorriso, à ne jamais contrôler.

## 7. Options à offrir

| Option | Type, valeurs | Défaut | Familles |
|---|---|---|---|
| `disque.format` | `vhdx`, `vhd-azure`, `qcow2`, `vmdk`, `vmdk-ova`, `vdi`, `raw`, `raw.zst` | `vhdx` sous Windows, `qcow2` ailleurs | toutes |
| `disque.taille` | Gio ou `auto` (contenu × 1,15 + 2 Gio) | `auto` ; le disque s'agrandit au premier démarrage | toutes |
| `disque.table` | `gpt` (BIOS et UEFI), `mbr` (BIOS seul) | `gpt` | toutes |
| `disque.fs` | `ext4`, `xfs`, `btrfs` (`@`, `@home`, zstd) | celui de la distribution : ext4 (Debian, Ubuntu), xfs (RHEL), btrfs (Fedora) | toutes ; refuser si l'image n'a pas l'outil |
| `disque.esp`, `.boot`, `.echange`, `.home` | Mio, 0 = absent | 512, 0 (1 024 imposé avec LUKS), 0, 0 | toutes |
| `disque.lvm` | nom du groupe, vide = non | vide | toutes, si `lvm2` est dans l'image |
| `disque.luks` | référence à un secret (jamais la phrase dans le preset) | vide | toutes, si `cryptsetup` est dans l'image |
| `disque.noyau` | texte ajouté à la ligne du noyau | vide | toutes |
| `disque.agrandir` | oui, non | oui | toutes (systemd) |
| `disque.menu-attente` | secondes : `GRUB_TIMEOUT`, `GRUB_RECORDFAIL_TIMEOUT` | 0 et 5 | la seconde : Ubuntu |
| `disque.compact` | oui, non : réduire un disque existant au minimum | oui | racine ext4 en dernière partition |
| `cle.images` | liste d'ISO ; une seule = écriture telle quelle | — | toutes |
| `cle.verifier` | oui, non : relecture complète | oui | toutes |
| `cle.persistance` | Mio, 0 = non | 0 | Ubuntu 20.04 et suivants, Debian live |
| `iso.somme-rhel` | `implanter`, `retirer rd.live.check` | `implanter` | Fedora, RHEL et dérivées |

## 8. Non essayé

- **Écriture d'une clé depuis Windows** (`RawDiskWriter.cs`, `WindowsVolumeLock`) : compilée seulement. À éprouver sur la CI Windows avec un disque `diskpart` attaché pour l'essai.
- **Persistance** : aucune clé démarrée deux fois ; tout ce qui en est dit vient du code de casper, de dracut et des documents de Debian.
- **Fedora, RHEL, Alma, Rocky** : aucun disque (BLS, `/etc/kernel/cmdline`, SELinux) ; seulement les commandes `grubby` et `kernel-install` dans un chroot, et Azure Linux 3 sans BLS.
- **Disque de bureau Ubuntu** : paquets du noyau et de GRUB à installer d'abord depuis `/pool` ; pas fait ici.
- **LUKS avec `initramfs-tools`** (24.04, Debian) : seulement avec dracut (26.04). `crypttab` porte l'option `initramfs` pour ce cas.
- **Réécriture de l'ESP par une vraie mise à jour de GRUB** : scripts des paquets lus, `dpkg-reconfigure` non lancé dans un disque démarré.
- btrfs : arrêté au menu. xfs/MBR : arrêté dans l'initrd. Azure Linux 3 : arrêté avant la fin du démarrage. Image 20.04 de la clé en BIOS : arrêtée au lancement du noyau.
- Installeur Debian (ou serveur Ubuntu « legacy ») à côté d'une autre image sur la même clé : il cherche lui aussi son support et pourrait prendre le mauvais.
- Durées : toutes prises sur une machine partagée très chargée, QEMU sans accélération ; elles ne valent que comme ordres de grandeur.
