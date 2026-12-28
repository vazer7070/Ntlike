# Images « live » de la famille Ubuntu (casper) : bureau, serveur, variantes, dérivées

Recherche du 2026-12-22. **[E]** = essayé ici et vérifié. **[S]** = lu dans une source (indiquée), non essayé. **[N]** = non essayé.
Images réelles : `ubuntu-26.04.1-live-server-amd64.iso` (2 927 861 760 o) et `ubuntu-24.04.5.1-desktop-amd64.iso` (6 250 332 160 o).
Les scripts nommés sont ceux des essais et ne sont pas publiés ; ce qui en reste est dans `src/Ntlike.Core/Templates/Linux/`. Durées mesurées sur une machine de 4 cœurs partagée avec d'autres travaux : des ordres de grandeur.

## 1. L'essentiel

- Une couche se lit **dans l'ISO, sans l'extraire** : `LBA × 2048` donne le décalage du squashfs ; `unsquashfs -o N image.iso` (sans root) ou `mount -t squashfs -o loop,ro,offset=N,sizelimit=T` (root). Sans `sizelimit`, la deuxième couche échoue : « overlapping loop device exists ». **Même refus quand l'ISO est déjà montée en entier** par un autre programme ou par le bureau : passer alors par `losetup --offset --sizelimit`, `mount`, puis `losetup -d` (rendu tout seul au démontage) ; `monter_couche` le fait. 4 couches montées en 44 ms. **[E]**
- La pile des couches vient du **nom à points** : `a.b.c.squashfs` = `a` + `a.b` + `a.b.c`. casper (session live) et curtin (installation) appliquent la même règle. **[E]**
- Pile de la session live : `LAYERFS_PATH=` dans `conf/conf.d/default-layer.conf` de l'initrd, remplaçable par `layerfs-path=` sur la ligne du noyau. **[E lu, S pour le remplacement]**
- Pile de chaque variante installée : `path`, `type`, `preinstalled_langs` de `casper/install-sources.yaml`. **[E]**
- Donc **changer le système installé = ajouter une couche** `X.ntlike.squashfs` au-dessus de la pile de chaque variante gardée et écrire ce nom dans `install-sources.yaml` ; la session live et l'installateur ne bougent pas. **[E]**

## 2. Structure de l'ISO

| | Serveur 26.04.1 | Bureau 24.04.5.1 |
|---|---|---|
| nom de volume | `Ubuntu-Server 26.04.1 LTS amd64` | `Ubuntu 24.04.5 LTS amd64` |
| `.disk/info` | `Ubuntu-Server 26.04.1 LTS "Resolute Raccoon" - Release amd64 (20260826)` | `Ubuntu 24.04.5 LTS "Noble Numbat" - Release amd64 (20260914)` |
| noyau et initrd | `casper/vmlinuz` 17 295 752 o, `casper/initrd` 99 677 109 o (7.0.0-30) | 16 992 648 o, 90 956 673 o (7.0.0-31, HWE) |
| dépôt (`dists`, `pool`) | 186 paquets, 1212 Mio dont **930 Mio NVIDIA** | 363 paquets, 1835 Mio |
| autres | | `.disk/release_notes_url`, `preseed/ubuntu.seed`, `boot/memtest86+x64.bin`, `casper/SHA256SUMS` + `.gpg` |

- Rock Ridge + Joliet. Démarrage : El Torito BIOS `/boot/grub/i386-pc/eltorito.img` (boot-info-table, grub2-boot-info), El Torito UEFI = partition EFI **hors du système de fichiers** (partition GPT 2 ajoutée, FAT, 5 Mio, lisible avec mtools), MBR hybride GRUB 2, catalogue `/boot.catalog`. `xorriso -indev ISO -report_el_torito as_mkisofs` donne toutes les options. **[E]**
- `EFI/boot/{bootx64,grubx64,mmx64}.efi` : mêmes fichiers dans l'ISO et dans la partition EFI (MD5 égaux). `bootx64.efi` = shim signé Microsoft, `grubx64.efi` et `vmlinuz` signés Canonical. **[E pour l'égalité et le démarrage Secure Boot]**
- **GRUB UEFI cherche le support avec `search --file --set=root /.disk/info`** (secours `/.disk/mini-info`), puis lit `/boot/grub/x86_64-efi/grub.cfg` ou `/boot/grub/grub.cfg` : script lu dans le squashfs contenu dans `grubx64.efi` des deux images. Ne jamais retirer `.disk/info`. **[E]**
- Premier mot de `.disk/info` en minuscules = nom de l'utilisateur et de la machine de la session live (casper) : le garder. **[S : casper `scripts/casper`]**
- `.disk/casper-uuid-generic` doit être égal à `conf/uuid.conf` de l'initrd, sinon casper ne reconnaît pas le support (`ignore_uuid` sur la ligne du noyau pour passer outre). Il change dès qu'on refait l'initrd. **[E lu, S pour le refus]**
- `md5sum.txt` : serveur, tous les fichiers sauf `eltorito.img` et lui-même ; bureau 24.04, sans `/boot/grub/*` ni `/EFI/*`. Contrôlé après le démarrage par `casper-md5check.service` (résultat `/run/casper-md5check.json`), sauté par `fsck.mode=skip`. À refaire pour chaque fichier changé. **[E]**
- `loopback.cfg` : même menu pour un démarrage depuis un fichier ISO (`iso-scan/filename=${iso_path}`). À changer comme `grub.cfg`.
- Paramètres du noyau : **avant `---`**, support seulement ; **après `---`**, recopiés dans le système installé (`quiet splash` du bureau). **[S : curtin/subiquity, E pour la session]**
- La ligne `grub_platform` du `grub.cfg` officiel affiche « can't find command » : défaut d'origine, sans effet. **[E]**

## 3. Couches

### Serveur 26.04.1 (xz, blocs de 128 Kio)

| Couche | Taille | Contenu |
|---|---|---|
| `ubuntu-server-minimal` | 1 335 115 776 | 79 985 entrées, 2167 Mo dépliés : base, **linux-generic 7.0.0-30.30 déjà installé**, en-têtes et outils, firmware 721 Mo, modules 154 Mo, `/usr/src` 107 Mo, listes d'apt 147 Mo, snaps core24, snapd, hwctl (graine déjà amorcée), dracut (pas d'initramfs-tools), grub-pc |
| `ubuntu-server-minimal.ubuntu-server` | 156 299 264 | 27 913 entrées, 518 Mo, 180 retraits : le serveur complet |
| `….installer` | 27 041 792 | casper, initramfs-tools, openssh-server, multipath-tools-boot, user-setup…, snap subiquity 7403 (22 769 664 o) |
| `….installer.generic` | 98 304 | `etc/initramfs-tools/conf.d/{casperize,default-layer}.conf` |

- Session live : les quatre. Variante `ubuntu-server-minimal` : la première. Variante `ubuntu-server` (défaut) : les deux premières.

### Bureau 24.04.5.1

| Couche | Taille | Contenu |
|---|---|---|
| `minimal` | 2 238 521 344 | bureau de base avec **toutes** les langues, snaps core24, snapd, firefox, firmware-updater, gnome-46-2404, bare, gtk-common-themes, mesa-2404, snap-store, snapd-desktop-integration |
| `minimal.standard` | 561 098 752 | LibreOffice et le reste, snap thunderbird |
| `minimal.standard.live` | 1 220 841 472 | casper, snaps core22 et ubuntu-desktop-bootstrap 680 (l'installateur) |
| `minimal.<langue>` × 9 | ~16,8 Mo chacune | **retire** les paquets des autres langues |
| `minimal.standard.<langue>` × 9 | ~2,8 Mo chacune | idem pour `standard` |

- Langues : `de en es fr it pt ru zh` et `no-languages` (chaîne vide dans `preinstalled_langs`).
- Variante `ubuntu-desktop-minimal` (défaut) : `minimal` puis `minimal.<langue>` ; `ubuntu-desktop` : `minimal`, `minimal.standard`, `minimal.standard.<langue>`.
- Chaque couche de langue porte **son propre** `var/lib/dpkg/status` entier : un paquet ajouté dans `minimal` serait donc oublié par la base dpkg d'une machine installée en français. Une couche ajoutée doit venir **après** la couche de langue, ou bien `preinstalled_langs` doit être retiré de la variante (toutes les langues sont alors installées).

### Fichiers à côté des couches

- `X.manifest` : différence avec la couche du dessous (`+paquet<TAB>version`, `-paquet…`, `+snap:nom<TAB>canal<TAB>révision`). Serveur 26.04 : aussi `X.manifest.full` (liste simple). Bureau 24.04 : `filesystem.manifest` = pile live entière (1836 lignes). **La liste des paquets de chaque variante se lit donc sans ouvrir un squashfs. [E]**
- `X.size` : octets dépliés (affichage et contrôle d'espace). Bureau : `X.manifest-remove`/`-minimal-remove` n'existent que sur les images à ubiquity (§ 9).
- `install-sources.yaml` : serveur 26.04 = dictionnaire `version: 2`, `kernel: {default: linux-generic}`, `sources: […]` ; bureau 24.04 = simple liste, que l'installateur 24.04 lit seule.
- Les couches officielles sont le dossier « upper » brut d'un overlay : retraits = périphériques 0:0, dossiers opaques = `trusted.overlay.opaque=y` ; elles gardent `trusted.overlay.{impure,origin,uuid}`, sans utilité. Des capacités (`snap-confine`, `ping`, `mtr-packet`) exigent `-xattrs`.

## 4. Reconnaître une image

`reconnaitre.py IMAGE_DOSSIER_OU_ADRESSE` : lecteur ISO 9660 (noms Rock Ridge, fichiers en plusieurs morceaux) en Python standard, sans root ni montage. 0,06 à 0,1 s sur un fichier local (66 à 80 Kio lus). Sur une **adresse http(s)**, requêtes « Range » par blocs de 64 Kio : ~0,6 Mio et ~10 requêtes par image, 2 à 6 s : le programme peut dire ce que contient une image **avant de la télécharger**. Essayé sur les 3 images locales et 43 images officielles (18.04 à 26.10) de releases.ubuntu.com et cdimage.ubuntu.com : distribution, version, édition, architecture et disposition justes partout. Un **dossier** où l'image a déjà été extraite donne la même réponse. Les 47 réponses sont gardées dans `images-reconnues/*.json` : données de test pour le programme. **[E]**

Une image déjà modifiée par ces scripts est relue comme une originale (variante au nouveau nom, sa pile, noyau du catalogue) ; le nom de volume peut changer sans conséquence sur le démarrage. **[E sur deux images refaites]**

Fichiers lus, dans l'ordre :

1. descripteur de volume (secteur 16) : nom de volume ;
2. `/.disk/info` : `Nom Version [LTS] "Nom de code" - Release architecture (date)` ; présent dans toutes les images Ubuntu et variantes, y compris l'installateur Debian ;
3. `/dists/*/Release` : `Codename`, `Architectures`, `Components` ;
4. `/casper/install-sources.yaml` : variantes installables ; sinon noms des `*.squashfs` ;
5. `*.manifest` de la session live (`*.live.manifest`, `*installer*.manifest`, `filesystem.manifest`) : l'installateur est un paquet ou un snap de cette liste ;
6. `boot/grub/grub.cfg`, `isolinux/txt.cfg` : paramètres du noyau.

Dispositions observées **[E]** :

| Disposition | Images | Système installé = | Installateur |
|---|---|---|---|
| **catalogue** (`install-sources.yaml`) | serveur ≥ 22.04 ; bureau ≥ 24.04 (depuis 23.04 **[S]**) ; ≥ 24.04 : Xubuntu, Ubuntu MATE, Budgie, Cinnamon, Kylin, Studio, Edubuntu | pile de `path` | subiquity (serveur), snap `ubuntu-desktop-bootstrap` (bureaux) |
| **unique** (`filesystem.squashfs`) | bureau 18.04 à 22.04 et toutes les variantes ≤ 22.04 | ce fichier | ubiquity (Calamares : Lubuntu ≥ 20.04, Studio 22.04) |
| **unique** | Kubuntu et Ubuntu Unity 24.04 à 26.10, Lubuntu 24.04 | ce fichier | Calamares |
| **couches sans catalogue** | Lubuntu 26.04, 26.10 (`minimal`, `minimal.standard`, `minimal.standard.live`) | `minimal` puis `minimal.standard` | Calamares |
| **deux fichiers** (`filesystem` + `installer`) | serveur « live » 18.04 et 20.04 | `filesystem.squashfs` seul | subiquity |
| **debian-installer** (`/install`, pas de casper) | serveur « legacy » ≤ 20.04 | paquets du `pool` | d-i (équipe debian) |

- Démarrage BIOS : **isolinux jusqu'à 20.04** (`isolinux/txt.cfg`, `isolinux.cfg`), GRUB depuis 22.04. UEFI : GRUB partout. `EFI/BOOT/BOOTx64.EFI` (majuscules) avant 22.04.
- `hwe-vmlinuz` et `hwe-initrd` : serveur 18.04 à 24.04 (deux noyaux au choix, deux couches `generic` et `generic-hwe`) ; un seul noyau depuis 26.04.
- **Kubuntu et Ubuntu Unity 26.04/26.10 n'ont ni manifeste ni `.size`** : lire la liste dans le squashfs, sur place : `unsquashfs -q -o DÉCALAGE -cat image.iso var/lib/dpkg/status` (0,2 s). **[E sur les images locales]**
- Catalogue du bureau 26.04 et 26.10 : `version: 2`, 41 couches, et des **`variations`** (`minimal-enhanced-secureboot`…, clé `snapd_system_label`) pour le chiffrement par TPM ; langues sur chaque pile. Le noyau du catalogue 26.04.1 y est `linux-generic-hwe-24.04`.
- Compression et taille de bloc : en-tête du squashfs (32 octets). xz 128 Kio partout, sauf les bureaux à ubiquity (18.04 à 22.04) : gzip. **[E sur 14 images]**
- Variante par défaut : `ubuntu-desktop-minimal` pour Ubuntu, la version complète pour les autres.
- Langues par couche (`preinstalled_langs`) : Ubuntu (9) et Budgie (2) seulement.
- Premier mot de `.disk/info` avec tiret (`Ubuntu-Server`, `Ubuntu-MATE`, `Xubuntu Minimal`) : ne pas découper sur les espaces, chercher le premier nombre.

Dérivées, non vues ici (sites refusés) **[S]** :

| | Dossier et fichiers | Installateur | Source |
|---|---|---|---|
| Linux Mint ≤ 22 | `casper/filesystem.squashfs` | ubiquity | itsfoss.com/create-custom-linux-mint-iso.md ; bugs.launchpad.net/cubic/+bug/1825035 (`filesystem.size` à 0) |
| Linux Mint 23 (annoncé pour fin 2026) | à vérifier | `live-installer`, repris de LMDE | blog.linuxmint.com/?p=5019 (mars 2026) |
| LMDE | `live/filesystem.squashfs` (live-boot) | `live-installer` | à vérifier |
| Pop!_OS | `casper_pop-os_VERSION_amd64_…/filesystem.squashfs` : **le nom du dossier change** | `distinst` | bugs.launchpad.net/cubic/+bug/1900917 ; osinfo-db (`casper/vmlinuz.efi`, `casper/initrd.gz`) |
| elementary OS | `casper/filesystem.squashfs` | installateur propre (distinst) | osinfo-db (`casper/vmlinuz`), à vérifier |
| Zorin OS 18 | base Ubuntu 24.04 ; disposition à vérifier | à vérifier | omgubuntu.co.uk/2026/12/zorin-os-18-2-released |

`reconnaitre.py` accepte tout dossier commençant par `casper` ainsi que `live`. osinfo-db ne distingue pas les éditions par autre chose que le nom de volume et ne connaît ni les variantes ni la disposition : utile pour l'icône et le nom, pas pour décider.

### La règle des couches selon la version de casper **[S : sources casper 1.394.3 à 26.10.2]**

- 18.04 : pas de `layerfs-path`. Tous les `casper/*.{ext2,squashfs,dir}` sont empilés dans l'ordre alphabétique (sauf `ltsp.squashfs`, `server.squashfs`).
- 20.04 et suivants : `layerfs-path=FICHIER` (chemin relatif au dossier `casper`) ou `LAYERFS_PATH` de l'initrd ; sans l'un ni l'autre, comme en 18.04.
- `/rofs` de la session live = **la première couche montée seulement** (la plus basse). ubiquity copie `/rofs` : sur une image à `filesystem.squashfs` unique, une couche ajoutée changerait la session live mais **pas** le système installé. Il faut refaire `filesystem.squashfs`.
- Autres paramètres utiles de la ligne du noyau : `toram`, `persistent` / `nopersistent` / `persistent-path=`, `live-media=`, `live-media-path=`, `ignore_uuid`, `uuid=`, `url=`/`iso-url=` (ISO par http, équipe pxe), `netboot=nfs|cifs` et `nfsroot=`, `ip=`, `hostname=`, `username=`, `userfullname=`, `noprompt`, `fsck.mode=skip`.

## 5. Changer le système installé : la couche ajoutée

`couche-ajout.sh ISO COUCHE SCRIPT SORTIE.squashfs` monte la pile de la variante en place dans l'ISO, exécute SCRIPT dans la racine, puis emballe le seul dossier « upper ».

- Montages dans des espaces de noms privés (`unshare --mount --pid --ipc --uts --fork --kill-child`) : tout disparaît avec le script, même tué ; aucun périphérique loop ne reste. **Pour annuler : SIGKILL au processus `unshare`** (`--fork` lui fait ignorer SIGTERM ; envoyé seul, il ne fait rien) ; processus, montages et périphériques loop ont disparu en moins de 3 s. **[E]**
- L'image peut aussi être donnée sous forme de **dossier déjà extrait** : mêmes scripts, couches montées une à une.
- Overlay : `redirect_dir=off,metacopy=off,index=off` **obligatoire**. Avec `redirect_dir` ou `metacopy` (défaut de certains noyaux), la couche contiendrait des dossiers renommés par référence ou des fichiers sans contenu, illisibles une fois la couche posée ailleurs. **[E pour l'option, S pour le défaut]**
- Attributs `trusted.overlay.{impure,origin,uuid,nlink,upper}` à exclure du squashfs, `trusted.overlay.opaque` à garder : `-xattrs-exclude '^trusted\.overlay\.(impure|origin|uuid|nlink|upper)$'`. **[E]**
- Nettoyage **après** démontage de l'overlay, dans le dossier `upper` : y supprimer un fichier rend visible la version du dessous ; le supprimer dans la racine fabriquerait un « retrait ». Liste : `oublier.txt`. **[E]**
- `alleger-couche.py` retire les fichiers réécrits à l'identique (contenu, droits, propriétaire, attributs). Les `.py` dont la date change sont gardés : le `.pyc` voisin contient cette date (même précaution dans livecd-rootfs, `sync-mtime`, LP #2107332). **[E]**

Résultat sur le serveur 26.04.1 (retrait de byobu, sosreport, landscape-common ; ajout de tree et d'un `.deb` local ; fichier ajouté ; service désactivé) : **888 832 octets, 20 s**, 709 → 698 paquets, `dpkg --audit` propre après remontage de la pile complète. La première version, sans cache d'apt hors de l'image ni liste d'oubli, faisait 12,3 Mo. **[E]**

### Trois méthodes comparées sur la même image

Mêmes changements (celui de l'essai ci-dessus), serveur 26.04.1, xz, blocs de 128 Kio, machine chargée :

| Méthode | Fichier produit | Durée | Effet sur l'ISO |
|---|---|---|---|
| **1. couche ajoutée** (`couche-ajout.sh`) | 888 832 octets | 20 s | + 0,9 Mo ; session live intacte |
| 2. couche refaite sans ce qui a été retiré (`compacter-couche.sh`) | bureau : 307 728 384 au lieu de 561 098 752 | 207 s | seule méthode qui **rend** la place des retraits : − 253 Mo |
| 3. racine entière à plat (`ENTIERE=1`) | 1 480 290 304 octets | 1165 s (695 s de processeur) | **+ 1,48 Go** : les deux couches d'origine (1 491 415 040 octets) doivent rester, la session live en dépend |

- La session live est bâtie **au-dessus** des couches de la variante complète (serveur : `minimal` + `ubuntu-server` ; bureau : `minimal` + `minimal.standard`). Mettre une variante à plat ne libère donc rien, et changer ces couches change aussi l'installateur : la méthode 3 n'a d'intérêt que pour les images à `filesystem.squashfs` unique (§ 13) et pour sortir une racine (FOG, disque, WSL).
- **Recommandation : méthode 1 toujours, méthode 2 en option** (« alléger l'image ») quand les retraits dépassent quelques centaines de Mo. Les deux se combinent : la couche ajoutée reste la même, seule la couche du dessous est refaite sans les fichiers masqués.

### Alléger l'image : refaire une couche sans ce que les variantes ont retiré **[E pour la fabrication et le contrôle des racines ; démarrage : N]**

`compacter-couche.sh ISO COUCHE COUCHE_LIVE SORTIE VARIANTE[:AJOUT]…` : rien n'est extrait, `mksquashfs -ef` relit la couche montée en sautant les fichiers à enlever.

- Ne part que ce qui est masqué dans **toutes** les variantes gardées (couches de langue officielles comprises) et dont la session live peut se passer : retrait simulé par apt dans la pile live, liste `PROTEGES` (installateur, casper, session graphique, réseau, noyau).
- **Les snaps ne partent pas** : la graine de la session live, déjà amorcée, cite aussi ceux des couches partagées (13 snaps sur le bureau, 44 crochets à exécuter au démarrage) ; un fichier absent bloquerait snapd, donc l'installateur, qui est un snap. Pour enlever aussi Firefox ou Thunderbird (273 et 232 Mo), il faut changer en même temps la graine live (`snaps.sh` dans la pile live, `layerfs-path=`) : **[N]**.
- `essai-compacter.sh` compare les racines avant et après : variante installée strictement identique (122 124 entrées : noms, droits, dates, tailles, liens), session live sans paquet gardé abîmé ni snap manquant. Il a refusé la première version du script, qui enlevait Thunderbird de la graine live.
- Mesure sur le bureau (variante complète en français, LibreOffice et Thunderbird retirés) : `minimal.standard` passe de **561 098 752 à 307 728 384 octets** ; 186 paquets, 40 285 fichiers, 998 Mo dépliés en moins ; 7 s d'analyse, 200 s d'emballage (133 s de processeur). Le snap Thunderbird, gardé pour la session live, pèse 232 Mo à lui seul : sans lui la couche tomberait à 101 806 080 octets.
- La session live garde sa base dpkg d'origine : elle croit encore installés 144 paquets vidés (LibreOffice…). Sans effet sur l'installateur ; ne pas y lancer d'apt.

### Tailles et durées d'autres couches ajoutées (xz) **[E]**

| Changement | Couche | Durée du script | Emballage |
|---|---|---|---|
| toutes les mises à jour (`dist-upgrade`, 239 paquets, noyau compris, 4 mois après la sortie) | 370 720 768 octets (857 Mo dépliés, 53 370 entrées) | 386 s | 238 s |
| noyau `linux-virtual` à la place de `linux-generic`, graine de snaps changée | 210 894 848 | 119 s | 109 s |
| idem, et tous les microprogrammes retirés | 212 287 488 | 77 s | 173 s |
| snapd et tous les snaps retirés | 176 128 | 18 s | < 1 s |
| un paquet remplacé par un paquet vide (`retirer-seul.sh`) | 229 376 | 38 s | 1 s |
| **bureau 24.04.5.1**, `minimal.fr` : Firefox retiré (snap et paquet), tree et un `.deb` local ajoutés, réglage gsettings, service désactivé ; 1447 paquets | 1 052 672 (222 entrées, 132 retraits) | 158 s | 2 s |
| **bureau 24.04.5.1**, `minimal.standard.fr` : LibreOffice et Thunderbird (snap) retirés, 72 paquets ; 1524 restent | 1 089 536 (1225 entrées, 1030 retraits) ; système installé 4,88 Go | 147 s | 1 s |

Sauf mention, serveur 26.04.1, pile `ubuntu-server-minimal.ubuntu-server`.

Après `dist-upgrade`, l'ancien noyau reste à côté du nouveau : le retirer (`apt-get purge linux-image-ANCIEN linux-modules-ANCIEN…`) avant d'emballer. 17 556 fichiers (148 Mo) étaient réécrits à l'identique par la mise à jour : `alleger-couche.py` les enlève.

`var/lib/dpkg/status` est repris en entier par chaque couche qui touche un paquet : 0,70 Mo sur le serveur (140 Ko en xz), 1,5 à 1,9 Mo sur le bureau (270 à 313 Ko en xz) ; négligeable. **[E]** Il n'est exact **que pour la pile sur laquelle la couche a été construite** : une couche par variante (et par langue, voir ci-dessous), jamais la même pour deux piles.

## 6. Conditions du chroot pour apt et dpkg

Fonction `preparer_chroot` de `commun.sh`, essayée sur les deux images **[E]** :

| Quoi | Comment | Pourquoi |
|---|---|---|
| `/dev` | `tmpfs` avec 6 nœuds (`null zero full random urandom tty`), `pts` neuf (`newinstance`), `shm`, liens `fd stdin stdout stderr ptmx` | jamais le `/dev` de la machine : grub-pc, os-prober, lvm ne voient aucun disque |
| `/proc`, `/sys` | `proc` d'un espace de processus neuf ; `sysfs` en lecture seule | |
| `/run`, `/tmp` | `tmpfs` | rien n'en reste dans l'image |
| `resolv.conf` | lien vers `/run/systemd/resolve/stub-resolv.conf` : fichier écrit **dans `/run`** ; fichier ordinaire : recouvert par un montage « bind » | l'image garde son lien |
| services | `/usr/sbin/policy-rc.d` qui rend 101, en montage « bind » ; `SYSTEMD_OFFLINE=1` | aucun service ne démarre ; `systemctl enable/disable/mask` marchent hors ligne |
| debconf | `DEBIAN_FRONTEND=noninteractive`, `DEBCONF_NONINTERACTIVE_SEEN=true` ; réponses par `debconf-set-selections` avant l'installation | |
| fichiers de configuration | `DPKG_FORCE=unsafe-io,confdef,confold` | pas de question ; `unsafe-io` : pas de `fsync` |
| initrd | `INITRD=No` | sinon chaque paquet qui déclenche update-initramfs ou dracut refait un initrd, inutile : curtin le refait à l'installation |
| needrestart | `NEEDRESTART_SUSPEND=1` | |
| man-db | `var/lib/man-db/auto-update` retiré pendant le travail | plusieurs minutes gagnées |
| listes et paquets d'apt | `var/lib/apt/lists` et `var/cache/apt/archives` = montages « bind » d'un cache hors image, partagé entre variantes | 147 Mo de listes en moins dans la couche, téléchargement unique |
| réglages d'apt | `apt.conf.d/zzzz-ntlike` : `#clear APT::Update::Post-Invoke-Success` (appstream, command-not-found, update-notifier), `APT::Sandbox::User "root"`, `Dpkg::Use-Pty "0"` | |
| dépôt du support | 26.04 : `cdrom.sources` masqué par `/dev/null` tant que `/cdrom` n'est pas monté | sinon `apt-get update` échoue |
| verrous | aucun : personne d'autre n'utilise la racine | |

- **Ne jamais laisser de dossier `/cdrom` dans une couche** : l'installateur 26.04 le crée sans `exist_ok` et s'arrêterait. **[S : `subiquity/server/apt.py`]**
- `machine-id` vide (et non absent) dans l'image : à remettre tel quel ; les clés d'hôte SSH, `random-seed`, journaux et caches s'oublient (liste `oublier.txt`).
- Dépôt du support comme source : monter le dossier qui contient `dists` et `pool` sous `/cdrom` (variable `CDROM`). 26.04 et suivants : `cdrom.sources` est déjà là, signé par une clé propre à l'image. ≤ 25.10 : ligne `deb [check-date=no] file:///cdrom noble main restricted`, signée par la clé de l'archive Ubuntu.
- Le noyau de la machine qui construit doit savoir monter squashfs et overlay ; ni AppArmor ni systemd ne sont nécessaires.

### Paquets essentiels et retraits partiels **[E]**

- Essentiels ou protégés sur le serveur 26.04 : base-files base-passwd bash coreutils coreutils-from-uutils dash debianutils diffutils dpkg findutils grep gzip hostname init init-system-helpers libc-bin libgcc-s1 ncurses-base ncurses-bin perl-base sed systemd-sysv sysvinit-utils tar util-linux.
- `apt-get purge -y PAQUET_ESSENTIEL` : code 100, « Essential packages were removed and -y was used without --allow-remove-essential ». Avec `--allow-remove-essential` : retiré sans question. Rien ne l'empêche donc techniquement ; `apt-get -s --allow-remove-essential purge …` donne d'avance la liste exacte des paquets entraînés (à afficher).
- « Retirer seulement ce paquet, garder ceux qui en dépendent » : `dpkg --purge --force-depends` réussit, mais ensuite `apt-get check` et tout `apt-get install` échouent (code 100, « Unmet dependencies »). Or **l'installateur installe lui-même des paquets** (openssh-server, langues, noyau, mises à jour) : l'installation échouerait. Solution : `retirer-seul.sh`, qui remplace le paquet par un paquet vide de même nom, même version, mêmes `Provides`, puis le gèle (`apt-mark hold`). Essayé sur python3-distupgrade (dépendance stricte `=` d'un autre paquet ; un retrait normal en aurait entraîné six autres), sudo-rs et hostname : `apt-get check` et `apt-get install` réussissent, `dist-upgrade` les laisse de côté (« kept back »), `dpkg --audit` propre ; 41 s, couche de 229 376 octets.
- **`apt-get` rend 100 dès qu'un nom ou un motif ne correspond à rien** (« Unable to locate package »), et rien n'est retiré : comparer d'abord la demande à la liste des paquets installés (`dpkg-query -W -f '${db:Status-Abbrev} ${Package}\n'`), signaler les absents, puis donner les noms exacts. **[E]**
- Trois niveaux à offrir : retrait normal (avec la liste des paquets entraînés), retrait seul (paquet vide), et rien d'autre : `--force-depends` nu n'a que des inconvénients.

## 7. Noyaux et microprogrammes

### Dans le système installé **[E]**

`noyau-installe.sh PAQUET…` (dans la racine de la variante) : installe le noyau voulu (nom de paquet ou `.deb`), retire les autres avec leurs modules, en-têtes et outils, puis fait le ménage (`autoremove`).

- Essai sur le serveur 26.04.1 : `linux-virtual` 7.0.0-56 à la place de `linux-generic` 7.0.0-30. 221 Mo téléchargés, 119 s, un seul noyau dans `/boot` et `/usr/lib/modules`, `dpkg --audit` et `apt-get check` propres ; couche de **210 894 848 octets**, 41 217 entrées, 85 retraits, 109 s d'emballage (modules et microprogrammes déjà en zstd : ils ne se compressent plus).
- Avec `linux-firmware*` retiré en plus (machines virtuelles) : 720 Mo dépliés en moins dans le système installé, 4041 retraits, couche de 212 287 488 octets. `autoremove` emporte alors aussi upower, thermald, usbmuxd, bpftrace, libllvm21 : montrer la liste avant.
- **Où est le noyau du système installé ? Pas au même endroit selon l'image [E, manifestes et `pool` lus ; S pour le code]** :

| | Serveur 26.04.1 | Bureau 24.04.5.1 |
|---|---|---|
| noyau dans les couches de la variante | oui (`linux-generic` dans `ubuntu-server-minimal`) | **non** : aucun `linux-image` dans `minimal` ni `minimal.standard` |
| d'où il vient | déjà posé ; l'installateur demande le paquet du catalogue, déjà là | paquet pris au `pool` du support (ou en ligne) pendant l'installation |
| nom du paquet | `kernel: default:` de `install-sources.yaml` | fichier `/etc/subiquity/kernel-meta-package` de la **couche live** (`linux-generic-hwe-24.04`), sinon `linux-generic` |
| remplacé par la clé autoinstall `kernel: {package: …}` | oui | oui |

- **26.04 : un noyau ajouté dans la couche est effacé par l'installateur si le catalogue nomme un autre paquet.** Subiquity donne `kernel: {package: X, remove: existing}` à curtin ; `ensure_one_kernel` installe X et, si cela ajoute un noyau, **purge tous ceux qui étaient là avant**. Si X est déjà installé dans la variante, rien ne bouge et tous les noyaux présents restent (deux noyaux sont donc possibles). Règle : nommer dans le catalogue (`catalogue-variantes.py --noyau`) un paquet présent dans la couche. **[S : `subiquity/models/kernel.py`, `curtin/distro.py`]**
- **24.04 : tout noyau présent dans la variante est gardé tel quel** et l'installateur n'en ajoute aucun (`list_installed_kernels` puis `curthooks_no_install`). Pour changer le noyau du bureau : le mettre dans la couche ajoutée, rien d'autre à changer. Retirer du `pool` les paquets `linux-*-hwe-24.04` sans noyau dans la couche casse l'installation hors ligne. **[S : `subiquity/server/controllers/install.py`]**
- Le support ne contient dans son `pool` que les paquets du noyau d'origine : le noyau voulu doit être dans la couche, ou ajouté au dépôt du support (`depot-support.sh`).
- Aucun initrd dans l'image : curtin le fait à l'installation (dracut en 26.04, initramfs-tools avant).
- `linux-libc-dev`, `linux-base`, `linux-perf`, `linux-tools-common`, `linux-sysctl-defaults` ne sont pas des noyaux : à garder.

### Sur le support (session live) **[E pour la fabrication, voir § 12 pour le démarrage]**

`noyau-live.sh [PAQUET…]` dans la pile live (`….installer.generic` ou `minimal.standard.live`) : installe le noyau, retire les autres, refait l'initrd de casper et sort `vmlinuz`, `initrd`, `casper-uuid`.

- Le support a besoin de quatre choses de la même version : `casper/vmlinuz`, `casper/initrd`, l'identifiant `.disk/casper-uuid*` et `/usr/lib/modules/VERSION` **dans la pile live** (la couche ajoutée, à désigner par `layerfs-path=`).
- **L'identifiant peut s'ajouter au lieu de se remplacer** : casper accepte tout fichier `.disk/casper-uuid*` (`matches_uuid`, casper 1.498 à 26.10.2). Poser `.disk/casper-uuid-ntlike`, `casper/ntlike-vmlinuz`, `casper/ntlike-initrd` et une entrée de menu : le noyau d'origine reste disponible sur le même support.
- Les modules du noyau d'origine sont dans la **couche de base** (`ubuntu-server-minimal`, `minimal`), partagée avec le système installé : les retirer de cette couche casse la session live si son noyau n'est pas changé aussi.
- `mkinitramfs` obéit à `INITRD=No` posé pour le chroot : l'enlever pour cette commande (`env -u INITRD`).

## 8. Snaps de l'image (graine `/var/lib/snapd/seed`)

- `seed/seed.yaml` (nom, canal, fichier, `classic: true` au besoin), `seed/snaps/NOM_REV.snap` (mode 600), `seed/assertions/*` : un fichier `.assert` par snap (tel que `snap download` l'écrit), plus `model`, `account`, `account-key` communs. Modèle : `generic/generic-classic`. **[E]**
- Livrés : serveur 26.04.1, core24_1643 (70 Mo), snapd_27710 (52 Mo), hwctl_123 (1,6 Mo). Bureau 24.04.5, 1,55 Go : gnome-46-2404_164 (644 Mo), mesa-2404_1839 (421 Mo), firefox_8863 (273 Mo), gtk-common-themes_1535 (96 Mo), core24_2124, snapd_27738, snap-store_1390, firmware-updater_226, snapd-desktop-integration_391, bare_5 ; couche `standard` : thunderbird. Couche live : core22, ubuntu-desktop-bootstrap 680. **[E]**
- **La graine est déjà amorcée** dans l'image (`state.json`, unités `snap-*.mount`, `/snap/*`, profils AppArmor, `seed-restart…`) : changer `seed.yaml` seul ne fait rien. Il faut l'oublier d'abord : `/usr/lib/snapd/snap-preseed --reset RACINE`. **[E]**
  - `--reset /` est refusé depuis l'intérieur : présenter la racine sous un second chemin (`mount --rbind / /run/ntlike/racine`).
  - `--reset` monte le snap snapd : il lui faut `/dev/loop*`, créés le temps de la commande.
  - 2,8 s ; couche résultante : 8 192 octets, 39 retraits. snapd installera la graine au premier démarrage (plus long d'une à deux minutes).
- Refaire l'amorçage (`snap-preseed RACINE`) exige AppArmor dans le noyau qui construit : absent ici (et sans doute sous WSL 2). Non essayé. livecd-rootfs y monte les fonctions AppArmor du noyau visé. **[S]**
- Retirer un snap : fichier, assertion, bloc de `seed.yaml`. Ajouter : l'inverse. **`snap debug validate-seed seed.yaml`** contrôle hors ligne, avec le binaire de l'image (2,9 s) : bases absentes, fournisseurs de contenu absents (« snap … needs default-provider … »). Essayé : hwctl retiré et `bare` ajouté, graine valide ; snapd-desktop-integration seul, refusé avec la liste des snaps à ajouter. **[E]**
- Firefox est un paquet de transition (`firefox 1:1snap1-…`) et un snap : retirer les deux. Sans snapd, `apt install firefox` réinstallerait snapd : l'épinglage (`Pin-Priority: -10` sur snapd) l'empêche ; proposer le dépôt `packages.mozilla.org` avec une priorité de 1000 est l'usage courant **[N]**.
- **Tout retirer** (`snaps.sh tout-retirer`) : amorçage oublié, `apt-get purge snapd`, dossiers effacés, `/etc/apt/preferences.d/ntlike-sans-snapd`. Serveur : 11 s, couche de 176 128 octets, 106 retraits ; `apt-get check` et `dpkg --audit` propres, `Candidate: (none)`. Seul le métapaquet `ubuntu-server-minimal` part avec. **[E]**
- **L'installateur n'en souffre pas** : ses snaps (subiquity, ubuntu-desktop-bootstrap) sont dans les couches live, au-dessus de la pile installée, sans la couche ajoutée. Mais la clé autoinstall `snaps:` (= `snap install` par cloud-init au premier démarrage, avec réseau) échouerait alors sans bruit : à refuser ou signaler ensemble. **[S]**
- `snap download NOM --channel=CANAL` télécharge le snap et son assertion depuis `api.snapcraft.io` ; hôte non autorisé ici : **[N]**. Le script l'accepte tel quel (`snaps.sh ajouter DOSSIER CANAL`). Télécharger aussi la base (`base:` de `meta/snap.yaml`) et les `default-provider`.

## 9. Emballage, manifestes, sommes

Commande (`emballer` de `commun.sh`) **[E]** :

```
mksquashfs HAUT SORTIE -noappend -no-progress -quiet -comp xz -b 131072 \
  -xattrs -xattrs-exclude '^trusted\.overlay\.(impure|origin|uuid|nlink|upper)$'
```

Même contenu dans chaque ligne : couche `ubuntu-server-minimal.ubuntu-server` (542 Mo dépliés, 27 913 entrées), 2 processeurs. **[E]**

| Réglage | Taille | Écart | Écriture (processeur) | Relecture par le noyau (331 Mo, processeur) |
|---|---|---|---|---|
| xz, 128 Kio (format d'origine) | 156 299 264 |  | 113,8 s | 6,56 s |
| xz `-Xbcj x86`, 128 Kio | 154 324 992 | − 1 % | 231,0 s |  |
| xz, 1 Mio | 142 929 920 | − 9 % | 178,2 s | 7,18 s |
| zstd 3, 128 Kio | 182 636 544 | + 17 % | 3,7 s | 1,14 s |
| zstd 9, 128 Kio | 172 441 600 | + 10 % | 9,2 s |  |
| zstd 15, 128 Kio | 163 098 624 | + 4 % | 63,0 s |  |
| zstd 19, 128 Kio | 161 947 648 | + 4 % | 224,3 s | 1,11 s |
| zstd 19, 1 Mio | 148 385 792 | − 5 % | 202,0 s | 1,10 s |
| gzip, 128 Kio | 176 918 528 | + 13 % | 43,5 s | 1,83 s |
| lz4, 128 Kio | 247 623 680 | + 58 % | 2,1 s | 0,94 s |

- xz 128 Kio redonne **exactement** la taille de la couche officielle (156 299 264 octets) : ce sont les réglages d'Ubuntu.
- **Conseil : xz 128 Kio par défaut** (les couches ajoutées sont petites, l'image finale la plus courte à blocs égaux) ; **zstd 15 en option « rapide »** : 4 % de plus, deux fois moins de calcul, et une relecture environ six fois plus rapide (même vitesse aux niveaux 3 et 19), donc en principe une copie plus courte à l'installation (non mesurée). zstd 19 en blocs de 128 Kio coûte plus que xz pour une image plus grande : à ne pas proposer. **zstd 19 en blocs de 1 Mio** est plus petit que xz 128 Kio (− 5 %) et se relit six fois plus vite, pour 1,8 fois le calcul : le bon réglage d'une racine à plat ou d'une image servie à beaucoup de postes. `-Xbcj x86` double le temps pour 1 %.
- Blocs de 1 Mio : 9 % de moins, mais chaque petit fichier lu fait déplier 1 Mio : à réserver aux images copiées d'un bloc (racine à plat), pas à une session live.
- `unsquashfs -p 1 … -pf` s'arrête sur « buffer overflow detected » (squashfs-tools 4.6.1 d'Ubuntu 24.04) : ne pas borner à un processeur.

- Rien n'impose le format d'origine : chaque couche porte sa compression dans son en-tête. Les noyaux des deux supports lisent gzip, lz4, lzo, xz et zstd (`CONFIG_SQUASHFS_*` lus dans `/boot/config-*`). Cinq couches, une par format, posées sur la base xz d'origine et lues par une commande lancée dans la racine. **[E]**
- `-processors N` borne les cœurs, `-mem 1G` la mémoire des caches (par défaut un quart de la mémoire de la machine) : à régler sous WSL 2.
- Ne pas passer `-no-xattrs`, `-all-root` ni `-no-exports` : capacités (`security.capability`), propriétaires et dossiers opaques seraient perdus.
- `-ef LISTE` exclut des chemins sans rien extraire (`compacter-couche.sh`).
- **Taille du système installé** (`taille_racine` de `commun.sh`, écrite dans `TRAVAIL/sortie/taille`) : chaque fichier arrondi à 4 Kio, liens durs comptés une fois, sur la pile complète montée. Écart avec les valeurs officielles du catalogue : 0,1 à 0,3 % (serveur minimal 2 445 045 760 contre 2 447 507 456 ; bureau minimal 4 812 656 640 contre 4 826 120 192 ; bureau complet 6 505 926 656 contre 6 521 954 304). **`du -x` sur un overlay est faux** : chaque couche a son numéro de périphérique, seule la plus haute est comptée (477 184 octets pour le serveur complet) ; `du` sans `-x` sur un squashfs donne 5 à 7 % de moins. **[E]**
- L'installateur calcule la taille minimale du disque avec `size` du catalogue : `size` + `/boot` + partition EFI + le plus grand de 2 Gio et de la moitié de `size` (`common/filesystem/sizes.py`). À mettre à jour quand la couche ajoute beaucoup (`catalogue-variantes.py --taille ID=OCTETS`). **[S]**
- Fichiers à côté de la couche : `X.size`, `X.manifest`. Sur un support à catalogue, ils sont facultatifs. Sur un support à `filesystem.squashfs` unique, `filesystem.size` sert à ubiquity pour la taille minimale de la partition (`partman/check.d/partition_too_small`) et la barre d'avancement (`scripts/install.py`) : à refaire. **[S : ubiquity 18.04.14.17, 20.04.15.19, 22.04.21]**
- `casper/SHA256SUMS` et `.gpg` (bureau ≥ 24.04), `casper/filesystem.squashfs.gpg` (≤ 22.04) : signatures de Canonical, fausses dès qu'une couche change. Rien ne les lit : aucune mention dans les sources de casper, subiquity, curtin et ubiquity **[S]**. Les retirer du support plutôt que de les laisser fausses.

## 10. Reconstruire l'ISO sans l'extraire

`reconstruire-iso.sh ISO DOSSIER SORTIE.iso` : DOSSIER ne contient que les fichiers changés ou ajoutés ; `.retirer` liste les chemins à enlever.

```
xorriso -abort_on FAILURE -return_with SORRY 32 -indev ORIGINALE -outdev SORTIE -joliet on -compliance joliet_long_names \
  [-volid NOM] [-rm CHEMIN --]… [-map LOCAL /CHEMIN -chown 0 … -- -chgrp 0 … -- -chmod 0444 … --]… -boot_image any replay -commit
```

- `-boot_image any replay` reprend l'équipement de démarrage complet (El Torito BIOS et UEFI, partition EFI ajoutée, MBR hybride, GPT) : comparé à l'original, seul le bourrage de fin (« Gap1 ») diffère ; démarrage BIOS, UEFI, Secure Boot et clé USB conservés. **[E pour Secure Boot, voir § 12]**
- Serveur : 14 s, 1 953 628 160 octets contre 2 927 861 760 (couche ajoutée, menu, réponses, 37 paquets NVIDIA du dépôt retirés). **[E]**
- Bureau : 93 s pour une image de 4,5 Go, contrôle 15,7 s. Une seule variante et une seule langue gardées, pilotes NVIDIA, noyaux OEM et 6.8 retirés du dépôt (875 Mo) : environ **5,2 Go contre 6 250 332 160 octets** (calculé ; une première image de 4 512 546 816 octets, dépôt allégé aussi des microprogrammes et de llvm, n'aurait pas pu s'installer hors ligne, voir « Dépôt du support »). **[E]**
- **Une grande part du gain vient du support, pas du système** : couches de langue et variantes que plus rien n'emploie (`couches-inutiles.py`, qui part du catalogue modifié et de la pile live) et dépôt allégé (`depot-support.sh`).
- `exemple-complet.sh ISO TRAVAIL SORTIE VARIANTE[/LANGUE] SCRIPT [REPONSES]` enchaîne tout : pile, couche, catalogue, couches inutiles, réponses, menus, image, contrôle. Serveur : **59 s** en tout, téléchargement des listes d'apt compris. Bureau en français (Firefox retiré) : **172 s**, 53 fichiers devenus inutiles trouvés et retirés, 6 091 767 808 octets sans toucher au dépôt. Les deux images passent `verifier-iso.sh`. **[E]**
- À partir d'un **dossier déjà extrait** (l'original n'est plus là) : l'extraction perd le MBR, le catalogue El Torito et la partition EFI ; `iso-depuis-dossier.sh DOSSIER SORTIE` les refait (`boot_hybrid.img` de grub-pc-bin, `isohdpfx.bin` d'isolinux, partition FAT remplie depuis `EFI/boot`). Serveur 26.04.1 entier : extraction 7 s, image refaite en 6 s, 794 sommes justes, couches et entrées de menu complètes (`verifier-iso.sh`) ; seule différence de structure, la taille de la partition EFI (10 272 secteurs contre 10 296). Même MBR (432 octets) et mêmes fichiers EFI, pour Xubuntu 20.04.6 aussi. **[E, sans démarrage]** Une extraction par Windows perd les liens (`/dists/stable`, `/ubuntu`) et les droits : sans effet sur casper, qui passe par le nom de code.
- `md5sum.txt` : seules les lignes des fichiers changés sont refaites (les autres sommes viennent de l'original).
- `verifier-iso.sh SORTIE ORIGINALE` (4 à 17 s) : équipement de démarrage, sommes MD5, chaque couche de chaque variante, le dépôt, et pour **chaque entrée des menus** le noyau, tous les initrd, la pile live, l'identifiant casper et la présence des modules de ce noyau. À lancer avant de livrer. Accepte les images refaites et l'original de Xubuntu 20.04.6 ; `essai-verifier.sh` (5 s, support miniature) : 13 défauts sur 13 refusés (couche absente ou illisible, taille annoncée plus petite que les couches, somme périmée, `.disk/info` retiré, paquet du dépôt absent, index du dépôt sans `Release` à jour, noyau, initrd ou couche live du menu absents, noyau sans ses modules, initrd d'un autre support, démarrage UEFI perdu). **[E]**
- Couche de plus de 4 Gio : écrite en plusieurs morceaux qui se suivent (niveau ISO 3), donc toujours montable sur place. Essayé avec une couche de 4 500 004 864 octets : montée par son décalage, fin du fichier juste, et relue identique (`essai-grosse-couche.sh`, 645 Mo de disque). `report_lba` de xorriso donne alors une ligne par morceau **avec la taille du fichier entier** : ne garder que la première. **[E ; lecture par la session live : N]**
- `X.size`, `X.manifest` : à écrire à côté de chaque couche ajoutée (§ 9 ; différence de paquets). Ni casper ni l'installateur ne les exigent : la taille affichée et le contrôle d'espace viennent de `size` du catalogue. **[E : installation sans ces fichiers, voir § 12]**

### Dépôt du support (`dists`, `pool`) **[E]**

L'installateur y prend des paquets même hors ligne : openssh-server, shim-signed, grub-efi-amd64-signed, efibootmgr et leurs dépendances ; sur le **bureau 24.04, le noyau et tous ses microprogrammes** (50 paquets en tout pour rendre `minimal.fr` amorçable) ; et ce que demande `packages:`.

- `depot-support.sh` refait les index, retire par motifs, ajoute des `.deb` et signe avec une clé à usage unique, acceptée par la variante : 26.04, `cdrom.sources` (clé incluse) remplacé dans une couche de 4 Ko ; ≤ 25.10, clé dans `/etc/apt/trusted.gpg.d/`. Sans cette couche, apt refuse le dépôt (« NO_PUBKEY »).
- **Ajouter un `.deb` sans ses dépendances fait échouer l'installation à la toute fin.** `paquets-pour-depot.sh` (dans la racine de la variante, `apt-get --download-only`) rassemble le paquet et ce qui manque à cette variante ; 13 s.
- **Retirer un paquet du dépôt peut faire de même** : `linux-image-generic-hwe-24.04` dépend de `linux-firmware` (655 Mo) ; sans lui, le bureau n'a plus de noyau. Retraits essayés sans dommage : `/pool/restricted/*` (NVIDIA, 599 Mo sur le bureau, 930 Mio sur le serveur), noyaux OEM 6.17 et 6.8 (276 Mo).
- **`essai-depot.sh ISO PILE PAQUET…` à lancer avant de graver** (`DISTS=`, `COUCHES_EN_PLUS=`) : signature acceptée ou non, puis installation simulée avec ce seul dépôt ; 2,4 s. Il a trouvé les deux erreurs ci-dessus dans les images d'essai, que `verifier-iso.sh` ne pouvait pas voir.
- Règle pour alléger sans risque : garder la fermeture des dépendances de { noyau du catalogue ou de `kernel-meta-package`, shim-signed, grub-efi-amd64-signed, efibootmgr, openssh-server, `packages:`, langues } calculée par cette simulation, retirer le reste.

### Menu de démarrage

- GRUB (≥ 22.04, et UEFI partout) : `boot/grub/grub.cfg` **et** `boot/grub/loopback.cfg`. `menu-grub.py` : délai (`set timeout=`), entrée par défaut (`set default=`), titres, paramètres du support (avant `---`) et du système installé (après `---`), entrées retirées ou ajoutées. `timeout=0` : démarrage immédiat, Échap ou Maj pour revoir le menu ; `timeout=-1` : attente.
- isolinux (≤ 20.04, démarrage BIOS seulement) : `isolinux/isolinux.cfg` (`timeout` en dixièmes de seconde, `prompt`), `isolinux/txt.cfg` (`default ÉTIQUETTE`, `label`, `menu label`, `kernel`, `append … initrd=… ---`), `gfxboot.cfg` ; le bureau 20.04 se sert de gfxboot, qui n'affiche le menu qu'après une touche. **Il faut écrire les deux menus** : le même support démarre en UEFI par GRUB.
- Fond, thème, mot de passe : `png`, `jpeg`, `gfxterm_background`, `gfxmenu`, `password_pbkdf2`, `loopback`, `http`, `tftp`, `chain`, `regexp`, `smbios` sont **intégrés à `grubx64.efi`** (lu dans le binaire) : utilisables avec Secure Boot, qui interdit de charger un autre module. `set menu_color_*` suffit pour les couleurs.

### Changer l'environnement du support (session live, installateur)

1. **Sans toucher à l'initrd** : une couche de plus au-dessus de la pile live et `layerfs-path=NOM.squashfs` sur la ligne du noyau (casper ≥ 20.04).
2. Fichiers dans l'initrd : GRUB accepte plusieurs archives, `initrd /casper/initrd /ntlike/plus.img` (cpio) ; l'identifiant casper ne change pas.
3. Commande au démarrage : `preseed/early_command` (toutes versions).
4. Noyau du support : `noyau-live.sh` dans la pile live, puis remplacer ensemble `casper/vmlinuz`, `casper/initrd`, `.disk/casper-uuid-generic`, et ajouter la couche qui contient `/usr/lib/modules/VERSION`.
- Secure Boot : shim ne lance que `grubx64.efi` signé par Canonical, qui ne lance qu'un noyau signé (`signature-efi.py vmlinuz` : « Canonical Ltd. Secure Boot Signing (2022 v1) »). `linux-image-generic` est signé ; `linux-image-unsigned-*` et les noyaux d'autres sources ne démarreront pas avec Secure Boot. L'initrd n'est pas contrôlé.

## 11. Installation sans question (autoinstall)

### Où mettre le fichier, et comment éviter la confirmation

Ordre de recherche de subiquity (serveur ≥ 20.04, bureau ≥ 23.04), le premier trouvé gagne **[S : `subiquity/server/server.py` des deux images ; E pour le paramètre du noyau]** :

1. `subiquity.autoinstallpath=/cdrom/ntlike/auto.yaml` sur la ligne du noyau ;
2. `/autoinstall.yaml` dans la session live ;
3. `autoinstall:` des données de cloud-init (`ds=nocloud;s=http://…/` ou volume `CIDATA` avec `user-data` et `meta-data`) ;
4. `/autoinstall.yaml` à la racine du support (`/cdrom/autoinstall.yaml`).

- **La confirmation (« Continue with autoinstall? ») n'est sautée que si le mot `autoinstall` est sur la ligne du noyau**, avant `---`. Même règle pour le serveur et le bureau. Le fichier seul, sans ce mot, s'arrête avant d'effacer le disque : le bon réglage par défaut pour un support donné à un humain ; l'entrée « sans question » du menu porte le mot.
- Le fichier accepte la clé `autoinstall:` en tête ou les clés directement. `version: 1` obligatoire. Une clé inconnue est tolérée en version 1 (avertissement).
- Plusieurs réponses sur un même support : une entrée de menu par fichier, avec son `subiquity.autoinstallpath=`.
- Le bureau 24.04 affiche sa fenêtre même sans question ; `interactive-sections: [identity, …]` y laisse les pages voulues.
- Contrôle hors ligne : schéma JSON. Bureau : `bin/subiquity/autoinstall-schema.json` dans le snap `ubuntu-desktop-bootstrap` ; serveur : pas de fichier, il se fabrique avec `subiquity/cmd/schema.py` du snap. Valider avec le schéma **de l'image** (une clé trop récente n'est qu'un avertissement en version 1, puis elle est ignorée).
- Les commandes (`early-`, `late-`) : chaîne = `sh -c`, liste = exécution directe ; un code non nul arrête l'installation. Le fichier est relu après `early-commands` : elles peuvent le compléter (nom de machine d'après le numéro de série…).

### Clés à proposer (schéma du 2026-12-16, vérifié dans les deux images)

| Clé | Valeurs | Défaut | Remarque |
|---|---|---|---|
| `locale` | `fr_FR.UTF-8`… | `en_US.UTF-8` | |
| `keyboard` | `layout`, `variant`, `toggle` | `us` | |
| `timezone` | zone, `geoip` | | |
| `identity` | `realname`, `username`, `hostname`, `password` (SHA-512 crypt), `groups` | | obligatoire sauf si `user-data` la remplace ; absente sur le bureau : GNOME Initial Setup au premier démarrage (« OEM ») |
| `source` | `id` = `id` du catalogue, `search_drivers` | la variante par défaut, `true` | mettre `search_drivers: false` hors ligne |
| `network` | netplan | DHCP | |
| `proxy` | adresse | | |
| `apt` | `mirror-selection.primary[{uri, arches}, country-mirror]`, `geoip`, `sources{…}`, `preferences[…]`, `disable_components`, `fallback: abort\|continue-anyway\|offline-install`, `preserve_sources_list` | `offline-install` | |
| `storage` | `layout`: `lvm`, `direct`, `zfs`, `hybrid`, `dd` ; `match`: `size: largest\|smallest`, `ssd`, `serial`, `model`, `vendor`, `path`, `id_path`, `install-media` ; `password`, `recovery-key`, `sizing-policy: scaled\|all`, `ptable`, `reset-partition` ; ou `config: […]` (curtin), `swap`, `grub` | `lvm` | `sizing-policy: scaled` ne donne qu'une partie du disque à `/` : mettre `all` ; mot de passe LUKS en clair dans le fichier |
| `kernel` | `package` ou `flavor` (`generic`, `hwe`) | celui du catalogue | |
| `kernel-crash-dumps` | `enabled` | | ≥ 24.10 |
| `packages` | liste | | dépôt en ligne ou `pool` du support |
| `snaps` | `name`, `channel`, `classic` | | au premier démarrage, avec réseau |
| `ssh` | `install-server`, `authorized-keys`, `allow-pw` | | openssh-server absent du dépôt du bureau |
| `drivers`, `codecs`, `oem` | `install` | | `ubuntu-restricted-addons` : réseau |
| `ubuntu-pro` | `token` | | secret |
| `active-directory` | `admin-name`, `domain-name` | | bureau ; mot de passe demandé à l'écran |
| `updates` | `security`, `all` | `security` | seulement avec réseau |
| `refresh-installer` | `update`, `channel` | | seulement avec réseau |
| `user-data` | cloud-config du système installé | | utilisateurs multiples, fichiers, commandes au premier démarrage |
| `debconf-selections` | texte | | |
| `early-commands`, `late-commands`, `error-commands` | listes | | cible dans `/target` ; `curtin in-target -- CMD` |
| `reporting` | `type: webhook\|rsyslog\|print`, `endpoint` | `print` | suivi de parc ; ignoré s'il y a des `interactive-sections` |
| `interactive-sections` | noms de clés ou `*` | | |
| `shutdown` | `reboot`, `poweroff` | `reboot` | |
| `zdevs` | | | s390x |

- 24.04 : pas de `kernel-crash-dumps`. `layout: btrfs` et `accepted-errors` : versions plus récentes que les deux images.
- L'installateur ajoute **lui-même** des paquets dans la cible : openssh-server, wpasupplicant, paquets de langue (`check-language-support`), noyau du catalogue, unattended-upgrades. D'où la règle : `apt-get check` doit réussir dans la variante modifiée, sinon l'installation échoue.
- Sources d'apt pendant l'installation (26.04, lu dans `apt.py`) : hors ligne, tout est écarté sauf `cdrom.sources`, puis remis ; en ligne, **toutes** les sources de la cible servent, celles ajoutées par NTLike comprises : un dépôt injoignable ou une clé absente fait échouer l'installation.

### Ce qui est fait à l'installation, et ce qui attend cloud-init au premier démarrage

| À l'installation, directement dans la cible | Au premier démarrage, par cloud-init |
|---|---|
| compte (`useradd`, puis `chpasswd --encrypted`), groupes, nom de machine et `hosts`, clavier, réseau (netplan), `packages`, openssh-server, `late-commands` | `locale`, `timezone`, clés SSH et `allow-pw`, `snaps`, `ubuntu-pro`, tout `user-data` |

- Fichier : `/etc/cloud/cloud.cfg.d/99-installer.cfg` ; cloud-init s'arrête ensuite de lui-même (`write_files` pose `/etc/cloud/cloud-init.disabled`, sauf en 20.04 et 22.04). **[S : `subiquity/models/subiquity.py`, `server/controllers/install.py` des deux images ; E pour `timezone` et `locale`, § 12]**
- **Retirer cloud-init de l'image fait donc perdre, sans message, la langue, le fuseau, les clés SSH et les snaps demandés.** Deux issues : avertir et refuser l'ensemble, ou faire écrire ces réglages par la couche ajoutée (`/etc/default/locale`, `/etc/localtime`, `authorized_keys` par une `late-command`).

### Personnaliser l'installateur du bureau **[S : ubuntu-desktop-provision, commit 0c6ed2ae ; N]**

Fichier `/usr/share/desktop-provision/whitelabel.yaml` dans la **session live** (une couche live en plus suffit) :

- `mode: standard|oem|core-desktop` : `oem` = pas de création de compte ni de fuseau, laissés à GNOME Initial Setup au premier démarrage du poste ;
- `app-name` (titre), `flavor`, `theme: {light: {accent-color, elevated-button-color, elevated-button-text-color}, dark: …}` ;
- `pages: {PAGE: {visible, image, image-dark}}` ; `visible: false` accepté pour `accessibility`, `refresh`, `try-or-install`, `autoinstall`, `source-selection` seulement ;
- contrat à faire accepter (`mode: oem`) : `EULA_LANGUE.pdf` ou `EULA.pdf`, dossier `/usr/share/desktop-provision`.

## 12. Essais complets dans QEMU

QEMU sans KVM (TCG), 2 processeurs, 3 Gio, machine partagée et chargée : les durées ne valent que comme ordre de grandeur (diviser par 10 à 20 avec KVM).

### Essai 1 : serveur 26.04.1 modifié, UEFI + Secure Boot (OVMF, clés Microsoft), sans réseau **[E]**

Image : couche ajoutée du § 5 sur la pile `ubuntu-server`, `install-sources.yaml` pointant dessus, menu avec `autoinstall subiquity.autoinstallpath=/cdrom/ntlike/auto.yaml`, 37 paquets NVIDIA retirés du dépôt.

- Démarrage : GRUB du support, puis `secureboot: Secure boot enabled` et `Kernel is locked down from EFI Secure Boot mode` dans le journal du noyau du support ; aucune confirmation demandée ; machine éteinte d'elle-même (`shutdown: poweroff`).
- Durée : 69 min en tout, dont 32 min d'installation proprement dite (copie des couches 10 min 20 s, crochets de curtin 13 min).
- Disque installé, lu sans le démarrer (`qemu-storage-daemon --export type=fuse`, puis montage ext4 en lecture seule) : byobu, sosreport et landscape-common absents, `tree` et le `.deb` local présents (`ii`), fichier ajouté présent, `multipathd.service` `disabled`, compte créé et membre de `sudo`, clavier français, `dpkg --audit` propre, 707 paquets (698 dans l'image + 9 posés par l'installateur : openssh-server, efibootmgr, shim-signed, grub-efi-amd64-signed…, tous pris sur le `pool` du support).
- `timezone` et `locale` ne sont **pas** écrits dans le système installé (`/etc/localtime` = `Etc/UTC`) : ils sont dans `/etc/cloud/cloud.cfg.d/99-installer.cfg` et appliqués par cloud-init au premier démarrage.
- `cdrom.sources` disparaît du système installé ; `ubuntu.sources` est refait par curtin (l'ancien est gardé sous `ubuntu.sources.curtin.orig`).
- Journaux de l'installation dans la cible : `/var/log/installer/{subiquity-server-debug.log,curtin-install.log,installer-journal.txt,autoinstall-user-data}`.
- Incident : au premier passage, `netplan apply` a dépassé les 25 s d'attente de D-Bus (« Call failed: Connection timed out ») sur la machine surchargée ; l'installateur s'arrête alors sur « An error occurred. Press enter to start a shell ». Quitter ce shell relance l'installateur, qui relit les réponses et termine seul. Dû à l'émulation, à ne pas attendre avec KVM ou sur une vraie machine.

### Essai 1, suite : premier démarrage du disque installé, Secure Boot actif **[E]**

- 1017 s au total sous TCG : invite de connexion à 555 s, `graphical.target` puis cloud-init terminé à 851 s, arrêt demandé par ACPI et propre.
- Appliqués à ce moment-là, et pas avant : `/etc/localtime` → `Europe/Paris`, `LANG=fr_FR.UTF-8` (langue fabriquée sur place, `locale-gen`), clés d'hôte SSH, snaps de la graine (`snapd.seeded` réussi). cloud-init s'est ensuite désactivé seul (`/etc/cloud/cloud-init.disabled`).
- Une seule unité en échec, `systemd-networkd-wait-online` : la machine virtuelle n'avait pas de carte réseau. **Sans réseau, le premier démarrage d'un serveur attend 2 minutes.** `optional: true` sur une carte dans netplan dispense de l'attendre **[S : documentation de netplan ; N]**.
- Relecture du disque éteint (`lire-disque.sh disque.qcow2 essai-disque.sh`, 1,5 s) : 707 paquets, `dpkg --audit` propre, 5,1 Go occupés.

### Essai 2 : serveur 26.04.1, support changé en profondeur, démarrage BIOS

Image refaite (2 491 613 184 octets, 52 s) et acceptée par `verifier-iso.sh` **[E]** ; elle réunit tout ce que l'essai 1 ne contenait pas :

- noyau `linux-virtual` 7.0.0-56 dans le système installé **et** sur le support : `casper/ntlike-vmlinuz`, `casper/ntlike-initrd`, `.disk/casper-uuid-ntlike`, couche live `….installer.generic.noyau.ntlike.squashfs` désignée par `layerfs-path=` ; noyau d'origine toujours présent dans la première entrée du menu ;
- seconde archive d'initrd (`/ntlike/plus.img`) et `preseed/early_command` (`file=/cdrom/ntlike/live.seed`) ;
- fond et couleurs de GRUB ; dépôt du support resigné, avec un `.deb` local et sa dépendance, demandé par `packages:` ;
- LVM sur tout le disque (`layout: {name: lvm, sizing-policy: all}`), snap hwctl retiré, unité de premier démarrage qui se retire d'elle-même.

Résultats, capture d'écran et journal série regardés **[E]** :

- **démarrage BIOS (SeaBIOS)** : menu GRUB affiché avec son fond, ses titres et ses couleurs, entrée par défaut lancée après le délai ; le noyau 7.0.0-56 du support démarre avec les paramètres écrits dans le menu ;
<!-- SUITE ESSAI 2 -->

### Essai 3 : bureau 24.04.5.1 modifié

Image refaite (93 s) et acceptée par `verifier-iso.sh` **[E]** : une seule variante (`minimal` + `minimal.fr` + couche ajoutée), Firefox retiré, entrée de menu sans question et sans fenêtre (`systemd.unit=multi-user.target` : l'installateur du bureau tourne aussi en mode texte, par `snap.ubuntu-desktop-bootstrap.subiquity-server.service`).

### Essai court d'un support refait, sans l'installer **[E]**

`essai-demarrage/{essai.seed,essai.sh}` dans `/ntlike` du support, et une entrée de menu avec `file=/cdrom/ntlike/essai.seed systemd.unit=ntlike-essai.service fsck.mode=skip noprompt console=tty0 console=ttyS0` :

- casper exécute `preseed/early_command`, qui pose une unité dans la session live ; l'unité écrit sur le port série le système, le noyau et ses modules, BIOS ou UEFI, le verrouillage, les couches montées et les unités en échec, puis éteint la machine : `qemu-essai.py` rend 0 ;
- 4 à 5 minutes sous TCG, quelques secondes à une minute à prévoir avec KVM : à lancer par le programme ou par la CI sur chaque image produite, pour toutes les versions de casper.

## 13. Images à `filesystem.squashfs` unique : ubiquity et Calamares **[S : ubiquity 22.04.21, calamares-settings-ubuntu 24.04.40 et 26.04.12 ; Xubuntu 20.04.6 : voir l'essai à la fin de cette section]**

| | ubiquity (≤ 22.04 ; Mint ≤ 22) | Calamares (Kubuntu, Unity, Lubuntu 24.04) | Calamares, Lubuntu ≥ 26.04 |
|---|---|---|---|
| ce qui est copié | `/rofs` = `filesystem.squashfs`, fichier par fichier | `/cdrom/casper/filesystem.squashfs` (`/etc/calamares/modules/unpackfs.conf`) | `minimal.squashfs`, puis `minimal.standard.squashfs` si installation normale |
| méthode | **refaire `filesystem.squashfs`** (`ENTIERE=1`) | idem | refaire **chaque** fichier : les couches sont copiées l'une après l'autre par rsync, un « retrait » d'overlay n'y a aucun effet (il deviendrait un fichier spécial 0:0) |
| session live | la même racine : ce qu'on retire disparaît aussi du support | idem | pile `minimal.standard.live` |
| noyau installé | `/casper/vmlinuz` copié en `/boot/vmlinuz-$(uname -r)` | idem (`shellprocess_before_bootloader_kerncopy.conf`) | idem |
| paquets retirés à la fin | `filesystem.manifest-remove` ; installation minimale : `filesystem.manifest-minimal-remove` | `^live-*`, calamares…, `cifs-utils` (`packages.conf`) | aucun |
| fichiers à refaire | `filesystem.manifest`, `filesystem.size` (`taille_racine`, § 9) ; `manifest-remove` à garder | `md5sum.txt` ; ni manifeste ni taille en 26.04 | `.manifest`, `.size` |
| réponses automatiques | preseed | **aucune** : pas de mode sans question dans Calamares | aucune |

- Le noyau du support et celui du système installé sont **le même fichier** : changer l'un oblige à changer l'autre (`noyau-live.sh` dans la même racine : `vmlinuz`, `initrd`, `.disk/casper-uuid-generic`, `/usr/lib/modules` de la même version).
- Ne pas retirer de l'image un paquet cité dans `packages.conf` (`remove`) sans l'ôter aussi de ce fichier : hors ligne et sans liste d'apt, « Unable to locate package » arrêterait l'installation. Risque déduit, non essayé.
- Les paquets de l'installateur (`ubiquity*`, `casper`, `user-setup`, `calamares*`) sont dans la même racine que le système installé : ne jamais les compter dans les « paquets inutiles ».
- Compression d'origine : **gzip** sur les bureaux à ubiquity (18.04 à 22.04), xz partout ailleurs, blocs de 128 Kio toujours (en-têtes de 12 images lus à distance **[E]**). Les noyaux de ces images (4.15 à 6.8) lisent aussi xz et zstd (zstd : noyau ≥ 4.14).

### Réponses de ubiquity (preseed)

- Fichier : `/preseed/ntlike.seed`, ligne du noyau : `file=/cdrom/preseed/ntlike.seed automatic-ubiquity noprompt` (au lieu de `maybe-ubiquity`), **avant `---`**. `only-ubiquity` : installateur seul, sans bureau ; `noninteractive` : sans interface. casper lit `file=`, `preseed/file=`, `url=`/`preseed/url=` (réseau), et `clé/sous-clé=valeur` directement sur la ligne du noyau.
- Clés lues : `debian-installer/locale`, `localechooser/languagelist`, `debian-installer/country`, `keyboard-configuration/{layoutcode,variantcode,modelcode,optionscode}`, `console-setup/ask_detect`, `time/zone`, `clock-setup/ntp`, `mirror/http/proxy`, `apt-setup/{restricted,universe,multiverse}`, `partman-auto/{method,disk,choose_recipe,expert_recipe,init_automatically_partition}`, `partman/{default_filesystem,confirm,confirm_nooverwrite,choose_partition}`, `partman-partitioning/confirm_write_new_label`, `ubiquity/partman-confirm`, `ubiquity/crypto_key`, `ubiquity/recovery_key`, `ubiquity/use_zfs`, `ubiquity/minimal_install`, `ubiquity/use_nonfree`, `ubiquity/download_updates`, `ubiquity/install_oem`, `ubiquity/keep-installed`, `ubiquity/hide_slideshow`, `ubiquity/custom_title_text`, `ubiquity/install_bootloader`, `grub-installer/bootdev`, `netcfg/get_hostname`, `passwd/{user-fullname,username,user-password-crypted,auto-login,user-uid,user-default-groups}`, `user-setup/{allow-password-weak,encrypt-home}`, `ubiquity/{login_use_directory,directory_domain,directory_user,directory_passwd}` (domaine Active Directory, 20.04 et suivants), `pkgsel/{language-packs,install-language-support}`, `oem-config/enable`, `ubiquity/success_command` (commande à la fin, cible dans `/target`), `ubiquity/failure_command`, `ubiquity/{reboot,poweroff}`.
- **`preseed/early_command` marche avec toutes les versions de casper, 26.10 comprise** : commande exécutée dans l'initrd, racine live sous `/root`, support sous `/root/cdrom`. Un crochet pour changer la session live sans refaire ni couche ni initrd.

- Questions passées sur la ligne du noyau **[S : casper `24preseed`]** : `clé/sous-clé=valeur` (marquée « vue », donc non posée), `clé/sous-clé?=valeur` (valeur proposée, question posée) ; `locale=`, `keyboard-configuration/layoutcode=` ; fichier `/preseed.cfg` à la racine de l'initrd lu en premier ; `preseed/allow-network` pour un fichier pris sur le réseau.
- Mots qui choisissent l'interface **[S : `start-ubiquity-dm`]** : `maybe-ubiquity` (accueil « Essayer / Installer »), `only-ubiquity`, `automatic-ubiquity` (fenêtre, sans question), `noninteractive` (sans fenêtre ; aussi l'issue de secours quand l'affichage échoue en mode automatique), `debug-ubiquity`.

### Équipement de démarrage jusqu'à 20.04 **[E : Xubuntu 20.04.6]**

- BIOS : isolinux (`/isolinux/isolinux.bin`, catalogue `/isolinux/boot.cat`), MBR isohybrid. UEFI : image FAT `/boot/grub/efi.img` (4 161 536 o) **dans** le système de fichiers, et non partition ajoutée comme depuis 22.04. Table GPT et APM. `-boot_image any replay` reprend l'ensemble sans autre option.
- `efi.img` contient la même copie de `bootx64.efi`, `grubx64.efi` et `mmx64.efi` que `/EFI/BOOT` (MD5 égaux) et aucun menu : inutile d'y toucher, GRUB lit `/boot/grub/grub.cfg` du support.
- Les paramètres y sont **tous avant `---`** (`file=/cdrom/preseed/xubuntu.seed only-ubiquity quiet splash ---`) ; les images à `quiet splash` après `---` sont plus récentes.

### Essai : Xubuntu 20.04.6 refaite **[E, sauf l'installation par ubiquity]**

`couche-ajout.sh` avec `ENTIERE=1 COMP=gzip`, puis menus, réponses, manifeste, taille et `reconstruire-iso.sh`, sans autre outil que pour les images à couches :

- thunderbird, gimp, sgt-puzzles et jeux retirés, un `.deb` local ajouté, `cups-browsed` désactivé : 1646 paquets, `dpkg --audit` et `apt-get check` propres, paquets de l'installateur contrôlés présents ; 27 s ;
- racine entière en gzip : 1 648 701 440 octets, 481 s (561 s de processeur) ; ISO : **1 854 406 656 octets contre 1 970 044 928**, 6 s ; `verifier-iso.sh` : équipement de démarrage identique, 348 sommes justes ;
- `filesystem.size` = 4 786 925 568 (`taille_racine`), `filesystem.squashfs.gpg` retiré.

- **démarrage BIOS par isolinux** (entrée ajoutée dans `txt.cfg`, prise par défaut) : noyau 5.15.0-67, racine refaite montée depuis `/cdrom/casper/filesystem.squashfs`, modules présents, signature du dépôt du support acceptée, aucune unité en échec, arrêt de lui-même en 255 s sous TCG ;
<!-- XUBUNTU UEFI -->

### Dérivées

- Mint ≤ 22, elementary, Zorin : même méthode que ubiquity ou couches selon la disposition reconnue. Le dossier peut s'appeler autrement (`casper_pop-os_…`) : le lire dans `boot/grub/grub.cfg` (`live-media-path=/dossier`) et le passer à `couche-ajout.sh` par `CASPER=`.
- LMDE et Mint 23 (annoncé avec `live-installer`) : `live/filesystem.squashfs`, live-boot (équipe debian pour ce qui concerne `live/`).

## 14. Enchaînement conseillé pour le programme

| Étape | Outil | Root | Durée relevée (serveur / bureau) |
|---|---|---|---|
| 1. reconnaître, lister variantes, paquets, snaps, langues | `reconnaitre.py`, manifestes | non | < 1 s |
| 2. une couche ajoutée par pile gardée (variante, et langue sur le bureau) | `couche-ajout.sh` | oui | 20 à 40 s / 150 à 160 s, plus les téléchargements |
| 3. catalogue : pile, taille, noyau, nom, variante par défaut | `catalogue-variantes.py` | non | < 1 s |
| 4. facultatif : noyau ou contenu du support | `noyau-live.sh`, `initrd-plus.sh` | oui | 2 à 4 min |
| 5. facultatif : alléger (couches partagées, dépôt) | `compacter-couche.sh`, `depot-support.sh` | oui | 2 à 3 min |
| 6. couches devenues inutiles | `couches-inutiles.py` | non | < 1 s |
| 7. dépôt du support suffisant pour l'installation hors ligne | `essai-depot.sh` | oui | 2 à 4 s |
| 8. réponses, menus GRUB et isolinux | `menu-grub.py`, `menu-isolinux.py` | non | < 1 s |
| 9. image | `reconstruire-iso.sh` | non | 14 à 52 s / 93 s |
| 10. contrôle | `verifier-iso.sh` | non | 4 à 15 s / 16 s |

- **Place nécessaire** : aucune copie de l'image d'origine ; couche ajoutée et paquets téléchargés (1 à 2 fois la taille des paquets ajoutés, dépliés), plus la taille de l'image finale. Pour une image à `filesystem.squashfs` unique : plus la taille du squashfs refait.
- **Ordre à respecter** : l'étape 4 avant 6 (la pile live change), l'étape 5 après 2 (elle part de ce que les variantes ont retiré), les étapes 7 et 10 toujours.
- Fichier de configuration du programme : une liste de variantes gardées, chacune avec ses changements ; les changements communs sont rejoués dans chaque pile, le cache d'apt est partagé (`CACHE_APT`).
- Annulation à tout moment : tuer `unshare` (SIGKILL), effacer le dossier de travail ; l'image d'origine n'est jamais ouverte en écriture.

## 15. Ce qui n'a pas été essayé

- Installation complète d'un bureau (24.04 par `ubuntu-desktop-bootstrap`, 20.04 par ubiquity) : trop longue sans KVM ; commandes prêtes au § 12.
- Bureau 26.04 et 26.10 : disposition lue à distance (41 couches, `variations` pour le chiffrement par TPM), aucune image refaite.
- Snaps : `snap download` (hôte `api.snapcraft.io` non autorisé ici), nouvel amorçage par `snap-preseed` (AppArmor exigé), changement de la graine de la session live.
- Dérivées : Mint, LMDE, Zorin, Pop!_OS, elementary (sites non autorisés ici) ; Calamares sur une image refaite.
- `whitelabel.yaml` du bureau, `active-directory`, `ubuntu-pro`, chiffrement (`password`, `recovery-key`) de l'autoinstall.
- Lecture d'une image par un périphérique loop quand elle est sur un disque Windows (`/mnt/c`, 9p) : voir l'équipe WSL ; sinon la copier d'abord dans le disque de la distribution.
- arm64 : mêmes fichiers `casper/`, démarrage UEFI seul ; aucun essai.
