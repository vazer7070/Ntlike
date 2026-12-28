# Fedora, Red Hat et dérivées, openSUSE et SUSE, Arch Linux

Recherche et essais des 22 et 23 décembre 2026. **[E]** = essayé ici. **[S]** = lu dans une source (indiquée), non essayé. **[N]** = non essayé.
Aucune image officielle de ces distributions n'a pu être téléchargée (sites refusés). Les supports d'essai sont des miniatures faites d'après les
modèles de lorax, d'Agama et d'archiso ; les noyaux et racines réels sont ceux d'Azure Linux 3 (`packages.microsoft.com`), et les racines de
Fedora 45, AlmaLinux 10.3, Rocky 9.9, Leap 16.1, Tumbleweed et Arch sont des images de conteneur.

## 1. Reconnaître une image

| Famille | Ce qui la désigne | Version, architecture |
|---|---|---|
| Anaconda | `images/install.img` (squashfs ou erofs, avec ou sans `LiveOS/rootfs.img` ext4 à l'intérieur) ; `.discinfo`, `.treeinfo` | `[general]` de `.treeinfo` : `family`, `version`, `arch`, `variant` ; `[media] discnum` n'existe que sur un DVD |
| Live Fedora, Red Hat | `LiveOS/squashfs.img` sans `images/install.img` ; squashfs, ou erofs | `etc/os-release` de la racine |
| YaST | `boot/x86_64/root`, `boot/x86_64/loader/linux`, `media.1/products` | `media.1/media`, `.treeinfo`, nom du volume |
| Agama | `LiveOS/squashfs.img` avec `usr/bin/agama` ; depuis novembre 2026 `boot/<arch>/LiveOS/` | nom du volume `Install-…`, `os-release` de la session |
| Arch | `arch/version`, `arch/x86_64/airootfs.sfs` ou `.erofs`, `boot/<date>.uuid` | `arch/version` (date) |

- « netinst » de Fedora et « boot » de Red Hat : mêmes fichiers, sans section `[variant-…] repository` utilisable ni dossier `Packages`. **[S : lorax `templates.d`]**
- `.treeinfo` donne la somme de `images/boot.iso`, `efiboot.img`, `install.img`, `pxeboot/*` : à refaire pour chaque fichier changé. **[E]**

## 2. Kickstart

- Lecture : `inst.ks=hd:LABEL=NOM:/chemin`, `cdrom:/chemin`, `http(s)://`, `file:/` ; un disque nommé `OEMDRV` portant `ks.cfg` est lu sans paramètre. NTLike emploie `hd:LABEL=`. **[S : anaconda `docs/boot-options`, dracut]**
- L'étiquette du volume est écrite dans `inst.stage2=hd:LABEL=` de **chaque** menu : `EFI/BOOT/grub.cfg`, sa copie dans l'image FAT `images/efiboot.img` (celle que lit l'UEFI d'une clé), `boot/grub2/grub.cfg`, `isolinux/isolinux.cfg` de RHEL 8 et 9. Une espace y est écrite `\x20`. **[E]**
- `rd.live.check` contrôle la somme d'`implantisomd5` : à refaire après toute modification (`--supported-iso` si l'original l'avait). **[E : `checkisomd5` sur l'ISO refaite]**
- `inst.nosave=all_ks` : sans lui, `/root/original-ks.cfg` garde la phrase de passe du disque. **[S]**
- Fin d'installation, **même manuelle** : `images/product.img` (cpio ou squashfs) est ouvert par-dessus l'installeur ; `usr/share/anaconda/post-scripts/*.ks` y est lu à chaque installation. `updates.img` est ouvert avant. **[S : anaconda 46.13 ; E pour le contenu et l'exécution de la section]**

- Image extraite dans un dossier : le nom du volume est perdu (lu dans les menus), comme la partition EFI des images récentes, qui n'est pas un fichier de l'ISO (refaite d'après `EFI/`, `loader/` et les noyaux nommés par les entrées). **[E]**

Différences entre versions, contrôlées par `ksvalidator` 3.78 (F41, F43, F45, F46, RHEL8, 9, 10) **[E]** :

| | RHEL 8 | RHEL 9 | RHEL 10 | Fedora 43 à 46 |
|---|---|---|---|---|
| serveurs de temps | `timezone --ntpservers=` | `timesource --ntp-server=` | id. | id. |
| paquets recommandés refusés | `%packages --excludeWeakdeps` | `--exclude-weakdeps` | id. | id. |
| btrfs | commande sans effet | sans effet | refusée (« removed ») | oui |
| `autopart --type=btrfs` | refusé | refusé | refusé | oui |

- Les disques sont choisis par `%pre`, qui écrit `/tmp/ntlike-storage.ks` ; le texte principal l'inclut. Essayé avec de faux disques pour 9 presets (entier, LVM, chiffré, btrfs, RAID, RAID et LVM, partitions gardées, réseau) en UEFI et en BIOS. **[E]**
- `clearpart --drives=` + `ignoredisk --only-use=` : les autres disques ne sont jamais touchés. **[S]**

## 3. Charge du support

- `/run/install/repo` (support), `/mnt/sysimage` (système installé, aussi `/mnt/sysroot`) ; `%post --nochroot` avant tout démontage. **[S]**
- Script de fin extrait d'une ISO refaite (`%post` d'Anaconda pour Fedora 45 et RHEL 8, script `post` d'Agama, `chroot-scripts` de YaST), exécuté devant une racine Azure Linux 3 complète, sans réseau : 25 étapes dans l'ordre, paquets et dépendances pris dans le dépôt du support, dépôt retiré ensuite, tous les fichiers étiquetés pour SELinux. **[E]**
- Un paquet de l'ordinateur (`packages.files`) a ses dépendances dans le dépôt du support ; lui-même est dans la charge. **[E]**
- Dépôt joint : `ntlike/repo`, fait par le module Python de dnf 4 dans une racine vide de la même version, avec `platform:elN` et les index de l'image en priorité 1 ; `createrepo_c --general-compress-type=gz` (dnf 4 ancien ne lit pas zstd). **[E]**
- Clés : les paquets téléchargés sont vérifiés par la somme inscrite dans l'index du dépôt, pas par leur signature ; le dépôt du support est déclaré `gpgcheck=0`.
- Démarrage par le réseau : `images/pxeboot/{vmlinuz,initrd.img}` avec `inst.stage2=` et `inst.ks=` en http ; `ntlike/.list` nomme les fichiers à prendre. **[E pour la lecture, N avec un vrai Anaconda]**

## 4. Images live

- Racine : `LiveOS/squashfs.img` contient, selon le choix de lorax (`--rootfs-type`), directement la racine (`squashfs`, `erofs`) ou `LiveOS/rootfs.img`, un disque ext4 (`squashfs-ext4`, `erofs-ext4`) **[S : lorax `creator.py`]**. NTLike lit la forme et refait la même ; pour erofs, l'algorithme est lu dans le superbloc et `mkfs.erofs -C 65536 -Eall-fragments,fragdedupe=inode` est essayé d'abord. **[E pour les trois formes sur une racine Azure Linux]**
- `machine-id` : laissé vide ou `uninitialized`, comme l'original.
- SELinux sans SELinux dans le noyau de la machine : `setfiles -F -m -e /proc … file_contexts /` **dans** la racine écrit `security.selinux` ; `mksquashfs` et `mkfs.erofs` gardent l'attribut. `/.autorelabel` ne sert que sans `setfiles`, et jamais en session live. **[E]**
- `setfiles -m` est nécessaire : sans SELinux dans le noyau, il prendrait tous les montages pour des systèmes de fichiers sans étiquettes et ne ferait rien. **[E]**
- **Piège** : `setfiles … /` sur un overlay (`overlayfs` dont les couches sont sur d'autres systèmes de fichiers) rend 0 sans étiqueter **aucun fichier**, seulement les dossiers : il ne quitte jamais le numéro de périphérique de la racine, et celui des fichiers d'un overlay est différent. Il faut lui donner les fichiers un à un (`find … ! -type d -print0 | setfiles -0 -f -`). 25 700 entrées : 18 s. **[E]**
- Image Azure Linux 3 refaite, démarrée dans QEMU en BIOS et en UEFI, SELinux en `Enforcing`, à côté de l'original : 11 services en échec dans les deux (journald, udevd, resolved…), parce que `/` y est un overlay sur tmpfs (`tmpfs_t`) que sa politique refuse. En permissif, refus dus à des fichiers sans étiquette : 19 dans l'original, 0 dans l'image refaite. Le comportement d'une vraie Fedora live reste à essayer. **[E, N pour Fedora]**
- `dmesg` ne suffit pas pour compter les refus (file de `kauditd` pleine) : démarrer avec `enforcing=0` et lire le journal. **[E]**
- Un module dracut dont il manque un programme (`dmsquash-live-ntfs` sans `ntfs-3g`) arrête `dracut --add` : NTLike le laisse de côté. **[E]**
- Noyau : `dracut --no-hostonly --add 'dmsquash-live …'` avec les modules de l'initrd d'origine, dans la racine ; sur Azure Linux il faut aussi `device-mapper` et `curl`. **[E]**
- Installation depuis la session : `liveinst` lit aussi `post-scripts/*.ks` ; Calamares : `shellprocess` avant le dernier « umount » (racine `/tmp/calamares-root-…`). **[S]**

## 5. openSUSE et SUSE

- **AutoYaST** (Leap 15, SLES 15) : `autoyast=relurl://ntlike/auto.xml` (relatif au support), `http://`, `usb://`. `pre-scripts` lit `/tmp/profile/autoinst.xml` et peut écrire `/tmp/profile/modified.xml`, relu avant le partitionnement. `chroot-scripts` avec `chrooted=false` : système sous `/mnt`. Une installation manuelle ne lance aucune étape. **[S : documentation SUSE ; E : profils valides d'après le RELAX NG joint à Agama, `jing`]**
- **Agama** (Leap 16, SLES 16) : `inst.auto=` (profil), `inst.script=` lancé **avant** lui, `inst.finish=reboot|poweroff|stop|halt`, `inst.install=0` pour attendre. Le profil refuse toute clé inconnue. Le script de NTLike choisit les disques, complète `/ntlike/auto.json` et écrit `/run/ntlike/profile.json`, que `inst.auto` lit ensuite. **[S : source d'Agama 26 ; E : script avec de faux disques, profil contrôlé d'après les structures Rust et `storage.schema.json`]**
- Une installation manuelle avec Agama reçoit les étapes : `agama config load` ajoute le script de fin à la configuration en cours. **[S, N]**
- Partition existante : AutoYaST la désigne par `partition_nr` **dans** le `<drive>` qui la porte, Agama par `search` dans les partitions du disque. Une partition nommée par chemin, étiquette ou UUID est rangée sous son propre disque par le script, une fois le poste connu. **[E avec de faux disques ; profils valides]**
- L'étiquette du volume est dans l'initrd de l'image : ne pas la changer pour Agama sans `root=live:LABEL=`. **[E sur la miniature]**
- Somme de `tagmedia` (« mediacheck ») d'un support SUSE : pas refaite.

## 6. Arch

- `arch/x86_64/airootfs.sfs` + `airootfs.sha512` ; signature `airootfs.sfs.cms.sig` (ou `.sig`) contrôlée si le menu porte `cms_verify=y` (`verify=y`) ; `checksum=y` contrôle la somme. Un système changé perd sa signature : NTLike la retire et demande la somme à la place. **[S : archiso, mkinitcpio-archiso ; E : fichiers et menus]**
- UEFI : systemd-boot (`loader/entries/*.conf`), lu dans la partition EFI de l'ISO ; BIOS : syslinux (`boot/syslinux/archiso_*.cfg`). Le support est trouvé par `archisosearchuuid=` ou `archisodevice=`. **[S]**
- archinstall : NTLike partitionne, formate et monte dans `/mnt`, puis donne `disk_config.config_type = pre_mounted_config`. La configuration est lue sans erreur par les analyseurs de la 3.0.9 et de la 4.5 pour 9 presets. **[E]** L'installation elle-même : **[N]**.
- Préparation des disques, essayée dans une machine virtuelle (noyau 6.6 d'Azure Linux 3, trois disques SCSI, archinstall et `arch-chroot` remplacés par des témoins), en BIOS et en UEFI : disque entier, LVM, LUKS et LVM, RAID 1, RAID 5 avec LUKS et LVM, partitions gardées, btrfs dans un sous-volume, espace libre à côté d'un autre système. Un disque qui portait un groupe LVM ou un RAID est vidé et réemployé. **[E]**
- `mdadm --detail --scan` ajoute `spares=1` tant qu'un RAID 5 se construit : à retirer de `mdadm.conf`. **[E]**
- `script=` sur la ligne du noyau : exécuté par `.automated_script.sh` de l'image officielle, fichier ou adresse http. **[S]**

## 7. Opération → commande

| Opération | Fedora, Red Hat | openSUSE, SUSE | Arch |
|---|---|---|---|
| lister, tailles | `rpm -qa --qf '%{NAME}\t%{LONGSIZE}\t%{SUMMARY}\n'` | id. | `/var/lib/pacman/local/*/desc` (`%SIZE%`), `pacman -Qi` |
| retirer | `rpm -e --nodeps --allmatches`, la liste étant calculée avant (dépendants, inutiles) | id. | `pacman -Rdd` (hors `HoldPkg`) |
| purger | rpm garde les fichiers modifiés en `.rpmsave` | id. | `pacman -Rddn` |
| ajouter | `dnf -y install` | `zypper --non-interactive install --auto-agree-with-licenses` | `pacman -S --needed --noconfirm` |
| fichier local | `dnf install ./x.rpm`, `rpm -Uvh` hors réseau si rien ne manque | `zypper install --allow-unsigned-rpm ./x.rpm` | `pacman -U` |
| groupe | `@groupe`, `@^environnement-environment` | `pattern:nom` | nom du groupe |
| dépôt | `/etc/yum.repos.d/NOM.repo` (dnf 5 : `/etc/dnf/repos.override.d/` pour ceux de `/usr`) | `/etc/zypp/repos.d/NOM.repo` | section de `/etc/pacman.conf` |
| clé | `rpm --import`, `gpgkey=` | id. | `pacman-key --add`, `--lsign-key` |
| retenir | `/etc/dnf/versionlock.toml` (dnf 5), `excludepkgs` de `dnf.conf` ou greffon `versionlock` (dnf 4) | `zypper addlock` | `IgnorePkg` |
| tout mettre à jour | `dnf -y upgrade` | `zypper update` (Leap), `dist-upgrade` (Tumbleweed) | `pacman -Syu` |
| sécurité seule | `dnf upgrade --security` | `zypper patch --category security` | n'existe pas |
| initramfs | `dracut -f --kver V` | id. | `mkinitcpio -P` |
| nettoyer | `dnf clean all` | `zypper clean --all` | `pacman -Scc` |

Paquets de base protégés (`/etc/dnf/protected.d`, `HoldPkg`) : NTLike passe par `rpm -e` et par une configuration de pacman sans `HoldPkg` ; un retrait demandé n'est jamais refusé. **[E sur les racines de conteneur]**
