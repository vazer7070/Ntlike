# Images Debian : installeur Debian (d-i) et images Debian live

Recherche du 2026-12-22. Marques : **[E]** essayé ici et vérifié ; **[S]** lu dans une source indiquée, non essayé ; **[W]** extrait de
recherche web (adresse donnée) ; **[N]** non essayé.

Image réelle : `ubuntu-20.04.1-legacy-server-amd64.iso` (855 638 016 o, SHA-256 `f11bda2f…ced2` vérifié), installeur Debian
`20101020ubuntu614.1`. C'est le même programme que Debian (udebs, cdebconf, preseed, partman, grub-installer) ; les écarts entre Ubuntu et
Debian sont signalés. Aucune image de Debian n'était accessible : tout ce qui est propre à Debian 9 à 13 est **[S]** ou **[W]**.
Machine d'essai : QEMU 8.2.2 en TCG (sans KVM), hôte très chargé : les durées sont des majorants, pas des références.
Les scripts nommés sont ceux des essais et ne sont pas publiés ; ce qui en reste est dans `src/Ntlike.Core/Templates/Linux/`.

> État : trois installations complètes (essais 1, 2 et 4), disques et premiers démarrages contrôlés ; image live contrôlée sans machine virtuelle ; pilotes ajoutés, partitionnements et installeur réseau : § 9 ; ce qui n'a pas été essayé : § 12.

## 0. L'essentiel pour la conception

1. Une image d'installeur Debian n'a pas de système à modifier hors ligne : on ajoute **un fichier de réponses** et **un dossier `ntlike/`**
   sur le support ; le nouveau système est modifié à la fin de l'installation, avant son premier démarrage. (Exception : la base d'Ubuntu « legacy server » est un squashfs, § 1.4.)
2. Le preseed se donne **dans un petit initrd supplémentaire** (`preseed.cfg` seul, 2 à 3 Ko) chargé après celui d'origine :
   `initrd /install/initrd.gz /ntlike/initrd.gz`. L'initrd d'origine n'est pas touché, et c'est la seule voie lue avant la langue et le clavier.
3. L'entrée de menu ajoutée ne doit **pas** porter le `file=/cdrom/preseed/…` des entrées d'origine : ce fichier serait lu après et l'emporterait.
4. Le pool du support et ses index peuvent être refaits sans clé : l'installeur ne vérifie aucune signature quand il lit un support.
5. Une même charge utile convient à toutes les voies (support, réseau, FOG) : l'installeur la monte dans `/target` et lance `executer.sh`
   dans le nouveau système.
6. Debian live avec Calamares : le système installé est une copie du squashfs ; il se modifie donc hors ligne, comme les images casper.
7. « Aucune question » ne dépend pas que du preseed : un message d'erreur s'affiche toujours. NTLike contrôle donc avant de construire : gabarits de l'image, tailles, nom ou critère de disque (§ 2.3, § 3.5).
8. Installeur réseau (`mini.iso`, PXE) : ses pilotes de disque viennent du miroir, qui ne les garde pas tous ; le vérifier, ou les ajouter à l'initrd (§ 8.1).
9. L'installeur peut garder Windows et prendre la place libre sans question ; il sait aussi tout effacer sur une machine déjà installée (§ 3.5 : plan calculé par le vrai `partman`, pas encore installé dans une machine).

## 1. Reconnaître une image

### 1.1 Règle de décision

| Famille | Fichiers qui la prouvent | Remarque |
|---|---|---|
| Installeur Debian (netinst, CD, DVD) | `/.disk/info` commençant par `Debian GNU/Linux`, `/install.<arch>/initrd.gz`, `/dists/<nom>/Release`, `/pool/` | [S] |
| Ubuntu « legacy server », mini-CD anciens | `/.disk/info` commençant par `Ubuntu`, `/install/initrd.gz`, `/pool/`, pas de `/casper/` | [E] |
| Debian live | `/live/filesystem.squashfs`, `/live/vmlinuz*`, `/live/initrd.img*` ; `/install/` si l'installeur est joint | [S] |
| mini.iso (« netboot ») | `/linux`, `/initrd.gz`, `/.disk/mini-info`, ni `dists/` ni `pool/` | [E] sur celle d'Ubuntu 20.04 |
| Arbre « netboot » | `netboot.tar.gz`, `debian-installer/<arch>/{linux,initrd.gz}` | [E] sur celui d'Ubuntu 20.04 |

`reconnaitre.py IMAGE.iso` applique ces règles et rend un JSON (genre, distribution, version, noyaux et initrds, origine du système de base, suites signées ou non, démarrage) : juste sur
l'image d'essai, sur `mini.iso`, sur l'image réduite de l'essai 4 et sur l'image live de l'essai 5 ; une image casper est refusée [E]. **La version du noyau de l'installeur se lit dans l'en-tête du
noyau** (x86 : adresse à l'octet 0x20E, + 0x200), pas dans le pool : celui de l'image d'essai porte des udebs pour neuf versions, une seule sert (`5.4.0-42-generic`) [E].

`.disk/cd_type` précise le support : `not_complete` (netinst), `full_cd`, `dvd`, `bluray`, suivis de `/single` s'il n'y a qu'un disque [S, debian-cd
3.2.3 ; E : `full_cd/single` sur l'image d'essai]. Contenu réel de `.disk/info` :
`Ubuntu-Server 20.04.1 LTS "Focal Fossa" - Release amd64 (20200731)`. Forme de Debian : `Debian GNU/Linux 12.5.0 "Bookworm" - Official amd64
NETINST with firmware 20240210-11:27` [S, debian-cd]. Présence de `.disk/base_installable` : le système de base peut être installé sans réseau ;
absence : un miroir est obligatoire.

### 1.2 Noms de volume (osinfo-db 0.20251212+git20260710, archive d'Ubuntu 27.04) [S]

| Version | netinst | CD et DVD | live | Architectures |
|---|---|---|---|---|
| 9, 10 | `Debian 9.\d+.\d+ <arch> n` | `Debian 9.\d+.\d+ <arch> \d+` (numéro du disque) | — | amd64 i386 arm64 armhf ppc64el s390x |
| 11 | idem, `p64el` au lieu de `ppc64el` | idem | — | idem |
| 12 | idem | idem | `d-live 12\.\d+\.\d+ .. amd64` (deux lettres : bureau) | idem |
| 13 (en cours : 13.7.0 [W : debian.org/download]) | `Debian 13.\d+.\d+ <arch> n` | `Debian 13.\d+.\d+ <arch> \d+` | `d-live 13\.\d+\.\d+ .. amd64` | amd64 arm64 armhf ppc64el riscv64 s390x, **plus d'i386** |
| testing | `Debian testing <arch> n` ; préversions de 13 : `Debian trixie-DI-rc\d+ <arch> n` (osinfo-db 0.20250606) | `Debian testing <arch> 1` | `d-live testing .. amd64` | comme 13 |

Fin de support (LTS comprise) : 11 le 2026-08-31, 12 le 2028-06-30, 13 le 2030-06-30. Les images « businesscard » n'existent plus depuis longtemps : `mini.iso` en tient lieu.
Noyau et initrd du réseau, amd64 : `http://deb.debian.org/debian/dists/<nom>/main/installer-amd64/current/images/netboot/debian-installer/amd64/{linux,initrd.gz}` ; armhf : `…/netboot/{vmlinuz,initrd.gz}` ; s390x : `…/images/generic/{kernel,initrd}.debian`.
Image d'essai : `Ubuntu-Server 20.04.1 LTS amd64` [E] ; mini.iso d'Ubuntu : `CDROM` [E] — un nom de volume ne suffit donc pas.

### 1.3 Noyau et initrd de l'installeur par architecture (9 à 13) [S, osinfo-db et debian-cd]

| Architecture | Noyau | Initrd |
|---|---|---|
| amd64 | `install.amd/vmlinuz` | `install.amd/initrd.gz`, `install.amd/gtk/initrd.gz` (installeur graphique) |
| i386 (jusqu'à 12) | `install.386/vmlinuz` | `install.386/initrd.gz`, `install.386/gtk/initrd.gz` |
| arm64 | `install.a64/vmlinuz` | `install.a64/initrd.gz` |
| armhf | `install.ahf/vmlinuz` (9 : `install/netboot/`) | `install.ahf/initrd.gz` |
| ppc64el, riscv64 (13) | `install/vmlinux` | `install/initrd.gz` |
| s390x | `boot/linux_vm` | `boot/root.bin` |
| Ubuntu legacy amd64 | `install/vmlinuz` [E] | `install/initrd.gz` [E] |
| live avec installeur | `install/gtk/vmlinuz` | `install/gtk/initrd.gz` |

**Lecteur d'ISO** : `reconnaitre.py` passe par `xorriso` ; `reconnaitre.py` de la recherche sur casper lit la table ISO 9660 en Python pur (moins de 0,1 s, y compris à distance). Dans NTLike : un seul lecteur d'ISO, les deux jeux de règles.

Une image « multi-arch » (amd64 + i386) porte plusieurs dossiers `install.*` : le preseed est ajouté à **chaque** entrée de menu voulue.
Version, nom de code et architectures : `dists/<nom>/Release` (`Version`, `Codename`, `Suite`, `Architectures`, `Components`).

### 1.4 L'image d'essai [E]

2 236 fichiers, 1 253 `.deb` (586 Mo) et 278 `.udeb`. Le système de base vient de `install/filesystem.squashfs` (95 023 104 o, 202 paquets, dont 109
absents du pool) copié par `live-installer`, et non de `debootstrap` : c'est aussi la mécanique des images Debian live installées par d-i. Avec
`d-i live-installer/enable boolean false`, l'installeur repasse par `bootstrap-base` (debootstrap), la voie des netinst, CD et DVD de Debian ;
les deux ont donc été étudiées. Liens : `ubuntu -> .`, `dists/stable` et `dists/unstable -> focal` ; chez Debian `debian -> .`.
`dists/focal/Release` ne porte que des SHA-256, avec `Release.gpg` et sans `InRelease`.

## 2. Donner le preseed

### 2.1 Les trois voies

| Voie | Comment | Lu quand | Questions qui restent |
|---|---|---|---|
| **Initrd** | `/preseed.cfg` à la racine de l'initrd | premier script de démarrage (`S30initrd-preseed`), avant toute question | aucune |
| Support | `file=/cdrom/ntlike/preseed.cfg` | étape 1400, après langue, clavier et détection du support | langue, clavier, sauf `auto=true` ou paramètres du noyau |
| Réseau | `url=http://…/preseed.cfg` | étape 2100, après la configuration du réseau | langue, clavier, réseau, nom, sauf `auto=true` et paramètres du noyau |

[E] pour l'initrd ; [S, preseed 1.106ubuntu1 et rootskel] pour les autres. Les trois se cumulent : initrd, puis fichier, puis réseau, la dernière
valeur l'emporte. Les paramètres du noyau sont appliqués juste après l'initrd (`S35env-preseed`), donc avant le fichier et le réseau.

**Choix : l'initrd**, pour toutes les images d'installeur. Il marche sans paramètre supplémentaire, ne dépend pas du nom du support, et se sert tel quel
en PXE (`initrd=initrd.gz` + second initrd). Trace relevée dans l'essai 1 :
`preseed: successfully loaded preseed file from file:///preseed.cfg`, puis exécution de `preseed/early_command` ; langue, clavier et détection du
support passés sans question, sans `auto` ni `priority` sur la ligne du noyau.

### 2.2 Ajouter une archive à l'initrd [E]

Le noyau lit plusieurs archives cpio à la suite, compressées ou non, à condition que chacune commence sur un multiple de 4 octets. Deux façons :

- **second initrd** (retenue) : GRUB `initrd /install/initrd.gz /ntlike/initrd.gz`, isolinux `append initrd=/install/initrd.gz,/ntlike/initrd.gz` ;
  l'original reste intact et la même archive sert à toutes les entrées ;
- **collage** : `cat initrd.gz bourrage ajout.gz` (`supplement.sh --coller`), utile quand le chargeur n'accepte qu'un fichier (s390x, certains PXE).

Fabrication : `(cd dossier && find . -mindepth 1 -printf '%P\n' | LC_ALL=C sort | cpio -o -H newc -R 0:0 --quiet) | gzip -9n`. Pièges : un dossier de
l'archive remplace les droits du dossier existant (0755 partout) ; propriétaire 0:0 obligatoire ; ne pas mettre d'entrée `.`. Taille :
2 668 o pour le preseed et un script. Décompresser puis recompresser l'initrd (17,6 Mo) est inutile. Debian fait la même chose pour ses microprogrammes
(`cpio -oA -H newc -F` sur l'archive décompressée) [S, debian-cd].

### 2.3 Aucune question du tout

- `d-i debconf/priority select critical` **dans le preseed de l'initrd** suffit [E] ; `priority=critical` sur la ligne du noyau fait la même chose.
- **Un message d'erreur s'affiche toujours et arrête tout**, même en priorité `critical` et même si le preseed y a déjà répondu : l'installeur a 151 gabarits de type `error` [E, essai direct de cdebconf]. Le preseed ne peut donc pas garantir « aucune question » à lui seul : il faut éviter les causes, donc contrôler avant de construire
  (tailles, disque visible, dépôt joignable, nom de compte admis). Seules les questions des autres types se taisent avec `critical`.
- `auto=true` (alias `auto-install/enable`) ne sert qu'aux voies `file=` et `url=` : il repousse langue et clavier après la lecture [S].
- Avec `url=` : ligne `auto=true priority=critical url=http://… interface=auto` ; `hostname=` et `domain=` évitent que le nom fourni par DHCP l'emporte. Adresse
  fixe : `netcfg/disable_autoconfig=true netcfg/get_ipaddress=…` sur la ligne du noyau (le fichier arrive trop tard).
- `DEBIAN_FRONTEND=noninteractive` n'est pas à employer : une question sans réponse prend sa valeur par défaut en silence, y compris le disque à effacer ;
  `DEBIAN_FRONTEND=text` sert à une console série.
- Écran : `console=ttyS0` limite les langues à l'ASCII et déplace l'installeur sur la série ; pour garder l'écran, mettre `console=tty0` en dernier.
- Une valeur ne compte que si la question est marquée « vue » : le preseed le fait, `debconf-set` non (voir § 3.5).
- Questions qui apparaissent malgré tout et leur parade : plusieurs cartes réseau (`netcfg/choose_interface select auto`), plusieurs disques
  (`partman-auto/disk` obligatoire), swap ou `/boot` absents, table à réécrire, LVM/RAID/chiffrement déjà présents, microprogrammes manquants
  (`hw-detect/load_firmware boolean false`), commande du preseed en échec (toujours terminer par `; true`).

**Amorçage par le réseau** : noyau et initrd « netboot » + l'initrd ajouté (réponses, et charge si on ne veut pas de serveur web, § 4.1). `deballer-initrd.py INITRD DOSSIER` relit un initrd à plusieurs archives. Depuis Debian 13, les images d'installeur et live complètes démarrent aussi par « HTTP Boot » du firmware UEFI : l'ISO est chargée en
mémoire puis vue comme un disque [W : debian.org/releases/stable/release-notes/whats-new.html ; modules `pmem` ajoutés en RC 1, debian.org/devel/debian-installer/News/2025/20250517.en.html]. L'ISO refaite devrait donc se servir telle quelle [N].

### 2.4 Pièges de syntaxe [S, preseed ; E pour les deux premiers]

- **Un seul espace** entre le type et la valeur ; le reste fait partie de la valeur. `\` en fin de ligne continue la ligne.
- Le propriétaire `d-i` vise l'installeur ; tout autre nom (`tasksel`, `popularity-contest`, `keyboard-configuration`, `grub-pc`…) est rangé dans le
  debconf du système installé.
- `question?=valeur` sur la ligne du noyau : valeur par défaut, sans empêcher la question. Alias : `priority fb language country locale theme auto classes file url
  domain hostname interface protocol suite modules recommends tasks desktop dmraid keymap preseed-md5`.
- Un nom de question inconnu est accepté (créé à partir de `debian-installer/dummy`) : NTLike peut avoir ses propres paramètres (`ntlike/charge=http://…`).
- `preseed/include`, `preseed/include_command`, `preseed/run` et leurs `_checksum` (MD5) enchaînent d'autres fichiers ; DHCP `filename` peut donner l'adresse ;
  `auto url=serveur` se développe en `http://serveur.domaine/d-i/<nom de code>/./preseed.cfg`.
- Paramètres placés après `---` : recopiés sur la ligne du noyau du système installé, sauf ceux qui contiennent `/`, les alias ci-dessus et
  `BOOT_IMAGE init vga ks break BOOT_DEBUG DEBIAN_FRONTEND lowmem noshell brltty`.
- Mémoire minimale : 163 Mo (texte), 310 Mo (graphique) ; BusyBox de l'installeur : `tar wget sha256sum xzcat losetup tftp nc`, mais ni `curl`, ni `setsid`, ni `nohup`.

## 3. Des options simples au preseed

`reponses.py OPTIONS.json --catalogue GABARITS.json` écrit le preseed ; `reponses.py --controler` relit n'importe quel preseed et vérifie l'existence de chaque
question, son type et ses valeurs. Le catalogue vient de l'image elle-même : `gabarits.py` lit les `templates` des udebs du pool et de l'initrd [E : 1 178
questions, 0 écart pour les 12 preseeds produits]. **À reprendre dans NTLike : contrôler contre l'image choisie, pas contre une liste figée** (`Default`, `Choices`
et noms changent d'une version à l'autre).

### 3.1 Langue, clavier, heure

| Option | Question (type) | Valeur |
|---|---|---|
| langue | `debian-installer/language`, `/country` (string), `debian-installer/locale` (select chez Ubuntu, string chez Debian) | `fr`, `FR`, `fr_FR.UTF-8` |
| autres langues | `localechooser/supported-locales` (multiselect) | `en_US.UTF-8, de_DE.UTF-8` |
| clavier | `keyboard-configuration/xkb-keymap` (select) | disposition seule ou avec variante : `fr`, `fr(latin9)`, `ch(fr)` |
| clavier du système installé | `keyboard-configuration/{modelcode,layoutcode,variantcode}` (string), pour `d-i` **et** `keyboard-configuration` | `pc105`, `fr`, `latin9` |
| détection du clavier | `console-setup/ask_detect` (boolean) | `false` |
| fuseau | `time/zone` (select chez Ubuntu, string chez Debian) | `Europe/Paris` |
| horloge | `clock-setup/utc`, `clock-setup/ntp` (boolean), `clock-setup/ntp-server` (string) | |

Donner langue + pays + locale évite les trois questions ; `locale` seule suffit en général mais ne permet pas une langue et un pays sans locale commune.

### 3.2 Réseau et nom

| Option | Question (type) | Valeur |
|---|---|---|
| carte | `netcfg/choose_interface` (select) | `auto` (première carte avec lien) ou nom, ex. `enp1s0` |
| DHCP, délai | `netcfg/dhcp_timeout` (string) | 30 par défaut |
| adresse fixe | `netcfg/disable_autoconfig` (boolean) `true`, `netcfg/{get_ipaddress,get_netmask,get_gateway,get_nameservers}` (string), `netcfg/confirm_static` (boolean) `true` | DNS séparés par des espaces |
| VLAN | `netcfg/use_vlan` (boolean), `netcfg/vlan_id` (string) | selon version |
| nom imposé | `netcfg/hostname` (string) : l'emporte sur DHCP ; `netcfg/get_hostname`, `netcfg/get_domain` (string) | |
| Wi-Fi | `netcfg/wireless_show_essids select manual`, `netcfg/wireless_essid`, `/wireless_essid_again` (string), `/wireless_security_type` (select `wep/open` ou `wpa`), `/wireless_wpa` ou `/wireless_wep` (string) | clé en clair [N : pas de carte Wi-Fi ici] |
| sans réseau | `netcfg/enable boolean false` | |

### 3.3 Miroir, dépôts, paquets

| Option | Question (type) | Valeur |
|---|---|---|
| support seul | `apt-setup/use_mirror boolean false`, `apt-setup/no_mirror boolean true` | |
| miroir | `mirror/country string manual`, `mirror/protocol` (select), `mirror/http/{hostname,directory,proxy}` (string) | `deb.debian.org`, `/debian` |
| proxy | `mirror/http/proxy` ; gardé dans `/etc/apt/apt.conf` | `http://proxy:3128/` |
| composants | `apt-setup/{contrib,non-free,non-free-firmware}` (boolean ; le dernier depuis 12) [W], Ubuntu : `apt-setup/{restricted,universe,multiverse,backports}` | |
| sécurité, mises à jour | Debian `apt-setup/services-select` (multiselect `security, updates, backports`), Ubuntu `apt-setup/services-select-ubuntu` (`security, partner`) ; ligne vide : aucune | les choix diffèrent : relevé par le contrôle contre les gabarits [E] |
| dépôts ajoutés | `apt-setup/local0/{repository,comment,source,key}`, puis `local1`… (questions créées à la volée) | clé par URL, sinon dépôt non signé |
| disque du support dans `sources.list` | `apt-setup/disable-cdrom-entries boolean true` | |
| architectures | `apt-setup/multiarch` (string) | `i386`, vide : aucune |
| tâches | `tasksel tasksel/first multiselect standard, ssh-server` | Debian 13 : `standard, ssh-server, web-server, gnome-desktop, kde-desktop, xfce-desktop…` |
| paquets | `pkgsel/include` (string, séparés par des espaces) | seulement ce que le support ou le miroir fournit |
| mises à jour | `pkgsel/upgrade` (select `none, safe-upgrade, full-upgrade`), `pkgsel/update-policy` (select, Ubuntu) | |
| recommandés | `base-installer/install-recommends` (boolean) | |
| système de base (debootstrap) | `base-installer/includes`, `base-installer/excludes` (string), `base-installer/debootstrap_variant` (string, `minbase`), `base-installer/debootstrap_script` ; ajoutés à `.disk/base_include` et `.disk/base_exclude` | [S, bootstrap-base 1.158ubuntu7 ; la variante est lue par le script mais n'a pas de gabarit] [N] ; sans effet sur une image à squashfs |
| noyau | Debian `base-installer/kernel/image` (string, ex. `linux-image-amd64`), Ubuntu `base-installer/kernel/override-image` ; `none` : aucun | |
| initramfs | `base-installer/initramfs-tools/driver-policy` (select `most, dep`) | `dep` : plus petit, propre à la machine |

### 3.4 Comptes

`passwd/root-login` (boolean), `passwd/root-password-crypted` (password), `passwd/make-user` (boolean), `passwd/user-fullname`, `passwd/username`, `passwd/user-uid`
(string), `passwd/user-password-crypted` (password), `passwd/user-default-groups` (string, espaces). Empreintes `$6$…` (SHA-512) partout, `$y$…` (yescrypt) à partir de
Debian 11 ; `openssl passwd -6 -stdin`. `!` verrouille le mot de passe. Sans `root-login`, le premier utilisateur reçoit `sudo`. Un seul compte possible :
les autres, les **clés SSH** (aucune question n'existe) et l'expiration passent par la charge utile. `user-setup/allow-password-weak` et `encrypt-home` : à `false`.
**Empreintes** : après une installation normale, elles ne sont que dans `/etc/shadow` ; rien dans `/var/log/installer` (dont `cdebconf/`), dont les journaux ne sont lisibles que par root [E, essais 2 et 4 : ces deux endroits seulement ont été fouillés]. Exception : `DEBCONF_DEBUG` ou
`BOOT_DEBUG` sur la ligne du noyau les écrit dans `/var/log/installer/syslog` [E, essai 1]. Elles sont en revanche lisibles par quiconque lit le support ou le dossier PXE (preseed dans l'initrd) : le dire dans l'interface.

### 3.5 Disques

| Question (type) | Valeur |
|---|---|
| `partman-auto/method` (string) | `regular`, `lvm`, `crypto` (LUKS + LVM), `raid`, `loop` |
| `partman-auto/disk` (string) | un disque ; `lvm` et `raid` en acceptent plusieurs, `regular` et `crypto` prennent le premier qui existe |
| `partman-auto/choose_recipe` (select) | `atomic`, `home`, `multi` ; Debian 13 ajoute `server` (défaut `atomic`, swap limité à 1 Go) et `small_disk` (moins de 10 Go) [W] |
| `partman-auto/expert_recipe` (string) | recette, sur une ligne |
| `partman-auto-lvm/{guided_size,new_vg_name}` (string), `no_boot` (boolean) | `max`, `80%`, `20 GB` |
| `partman-crypto/{passphrase,passphrase-again}` (password), `partman-auto-crypto/erase_disks` (boolean) | `false` : pas de remplissage aléatoire (des heures sur un grand disque) |
| `partman-auto-raid/recipe` (string) | `niveau périphériques secours fs montage dev1#dev2 secours1#secours2 .` ; `lvm` possible à la place du fs |
| `partman-partitioning/default_label` (string) | `gpt` ou `msdos` |
| `partman/default_filesystem` (string) | `ext4`, `xfs`, `btrfs` |
| `partman/mount_style` (select) | `uuid`, `label`, `traditional` |

Confirmations à `true` : `partman/{confirm,confirm_nooverwrite}`, `partman-partitioning/confirm_write_new_label`,
`partman-lvm/{confirm,confirm_nooverwrite,device_remove_lvm}`, `partman-md/{confirm,confirm_nooverwrite,device_remove_md}`, `partman-crypto/{confirm,weak_passphrase}`,
`partman/unmount_active` ; `partman/choose_partition select finish`. À `false` (la question propose de revenir en arrière) :
`partman-basicfilesystems/{no_swap,no_mount_point}`, `partman-efi/no_efi`.

**Recette** : `nom :: min priorité max type options . min priorité max type options .` Tailles en Mo (10⁶) ou en `%` de la mémoire, `-1` : illimité ; la place est
partagée selon `priorité − min`. Options : `$primary{ }`, `$bootable{ }`, `$iflabel{ gpt }`, `$reusemethod{ }`, `$defaultignore{ }`, `$lvmok{ }` (volume logique),
`$lvmignore{ }`, `method{ format|swap|efi|biosgrub|raid|lvm|keep }`, `format{ }`, `use_filesystem{ }`, `filesystem{ ext4 }`, `mountpoint{ / }`, `label{ X }`,
`lv_name{ }`, `in_vg{ }`, `vg_name{ }`, `device{ }`, `options/noatime{ noatime }`. Recette valable en BIOS **et** en UEFI :
`1 1 1 free $iflabel{ gpt } $reusemethod{ } method{ biosgrub } .` puis `538 538 1075 fat32 $iflabel{ gpt } $reusemethod{ } method{ efi } format{ } .`.
**Un disque trop petit pour la recette la fait ignorer** : `partman` prend alors `atomic` et ne l'écrit que dans le journal (`Available disk space (6442) too small for expert recipe (50300); skipping`) [E]. La somme des tailles minimales est donc à afficher dans l'interface.
**LVM : `partman-auto-lvm/guided_size` plus petit que la somme des minimums de la recette** (80 % de 8 Go avec `multi`) : message « 6.4 GB est trop petit », l'installation attend une touche, puis prend **tout** le groupe de volumes au lieu de la taille demandée [E, essai 7] ; donner `max`, ou contrôler la taille avant.
**Plusieurs disques et aucun choix** : la question « Partitioning method » apparaît [E]. **Disque nommé mais absent de la machine** (`/dev/sda` donné, la machine a `/dev/nvme0n1`) ou **aucun disque visible** : `partman` ne le dit pas et affiche « No root file system » [E, dont essai 3] ; ce message veut presque toujours dire « mauvais nom de disque » ou « pilote du disque absent » (§ 8.1).
Parade avec la méthode `regular` : donner une liste, `partman-auto/disk string /dev/nvme0n1 /dev/vda /dev/sda`, le premier qui existe est pris [E].

**Essayer une recette en quelques secondes** : `essai-partman.sh` exécute le vrai `partman` de l'image dans un espace de noms où `/dev` ne contient que des disques d'essai (des fichiers), et s'arrête avant l'écriture [E : une vingtaine de cas ; pour `atomic`, `home` en XFS et btrfs, mêmes partitions et mêmes montages que dans une vraie installation ; 15 à 18 s]. Méthode `regular` seulement : LVM, chiffrement et RAID
écrivent avant la fin. NTLike peut s'en servir pour montrer le partitionnement prévu avant de construire l'image.

**Machine déjà installée** [E, avec cet outil, UEFI et BIOS] :
- tout effacer : disques portant Windows en UEFI (EFI, MSR, NTFS, récupération), Windows en BIOS ou Linux en BIOS → aucun message, aucune question ;
- **garder l'existant et prendre la place libre** : `partman-auto/init_automatically_partition select biggest_free`, **sans** `partman-auto/method` (sinon la ligne est ignorée) ; `partman-auto/disk` limite la recherche à un disque, sinon la plus grande place libre de tous les disques l'emporte. Avec les recettes d'origine ou une recette
  personnelle ; en UEFI, la partition EFI de Windows est reprise sans être formatée ; en BIOS sur GPT, l'installeur en crée une à lui. Option `disque.espace: "libre"` de `reponses.py`. Réduire une partition ne se fait pas sans question : `resize_use_free` remet la réponse de confirmation à `false` juste avant de la lire [S, partman-auto 134ubuntu13] ;
  faire la place avant, depuis Windows. Autre système au menu : GRUB ne le cherche plus par défaut depuis Debian 12, mais l'installeur réactive `os-prober` quand il en trouve un (question de faible priorité) [W : lists.debian.org/debian-boot/2023/10/msg00096.html].

Les recettes et questions changent aussi **dans** une version : `partman-auto` 134ubuntu13.1 (`focal-updates`) porte `/boot` à 768-1536 Mo, `partman-crypto` 101ubuntu4.1 ajoute `partman-crypto/luksformat_options` [E, comparaison des udebs] ; raison de plus pour lire les gabarits de l'image choisie.

**Disque inconnu d'avance** : `partman/early_command`, exécutée juste avant le partitionnement, choisit parmi `list-devices disk`, d'où il faut retirer le disque monté sur `/cdrom` ou `/hd-media` [E, partman de l'image 20.04.1 : une clé
d'installation y figure ; partman l'écarte ensuite, et l'installation s'arrête sur « No root file system »] :
premier, plus petit, plus grand, numéro de série (`udevadm info -q property -n $d`), puis `debconf-set partman-auto/disk "$d"`.
`grub-installer/bootdev string default` doit **aussi** être dans le preseed : `debconf-set` ne marque pas la question comme vue, et grub-installer n'emploie la valeur
que dans ce cas (`grub-installer`, lignes 930-931) ; sinon il peut demander où s'installer.

### 3.6 Chargeur et fin

`grub-installer/bootdev` (string : `default` depuis Debian 8, ou un disque ; Debian sans cette ligne pose la question en BIOS), `only_debian`, `with_other_os`,
`force-efi-extra-removable` (écrit aussi `EFI/BOOT/BOOTX64.EFI`, utile aux cartes mères qui oublient l'entrée et aux clones), `skip`, `timeout` (text),
`password-crypted` (`grub.pbkdf2.sha512…`) ; `debian-installer/add-kernel-opts` (string) : options gardées sur le système installé. En UEFI, installe
`shim-signed` et `grub-efi-amd64-signed`. Fin : `finish-install/reboot_in_progress note` (pas de message), `debian-installer/exit/poweroff boolean true` (éteindre),
`cdrom-detect/eject boolean false`.

## 4. Charge utile

### 4.1 Contenu et lancement

`/ntlike/` à la racine du support : `initrd.gz` (preseed), `installeur.sh` (lanceur BusyBox) et `charge/` (`executer.sh`, `lib/`, `etapes/NN-*.sh`, `fichiers/`, `paquets/`,
`donnees/`, `demarrage/`). Le preseed porte `d-i preseed/late_command string sh /cdrom/ntlike/installeur.sh; true`. Origine de la charge, dans l'ordre : question
`ntlike/charge` (dossier, archive tar ou adresse, absolue ou relative à celle du fichier de réponses), `/ntlike/charge` (initrd), `/cdrom/ntlike/charge`, `/hd-media/ntlike/charge` (clé), sinon `charge.tar` à côté du fichier de réponses.
Le lanceur la lie à `/target/var/lib/ntlike/charge` (montage lié, sinon copie ou tar), lance `in-target env DEBIAN_FRONTEND=noninteractive bash /var/lib/ntlike/charge/executer.sh`, rend toujours 0, note l'échec dans
`/target/var/log/ntlike/echec` et n'efface jamais à travers un montage resté actif (la charge d'une clé serait perdue).

**Essayé hors machine virtuelle dans le vrai environnement de l'installeur** (`essai-lanceur.sh` : son initrd déballé sert de `chroot`, BusyBox, debconf et `in-target` d'origine) : charge dans l'initrd, sur le support en lecture seule, archive locale, adresse absolue, adresse relative au fichier de réponses,
charge absente, charge en échec (code 3), montage encore occupé à la fin : 8 cas sur 8 en quelques secondes, code 0 à chaque fois, origine intacte [E]. Piège de ce type d'essai : charger d'abord les gabarits (`debconf-loadtemplate d-i /var/lib/dpkg/info/*.templates`, fait par `S20templates` au démarrage), sinon
`debconf-set-selections` n'enregistre rien, sans message.

**Charge dans l'initrd** (`/ntlike/charge` dans l'archive ajoutée) : seule voie pour `mini.iso`, dont l'installeur ne monte pas le support, et pour un PXE sans serveur web ; 3,2 Mo pour neuf paquets [E pour la fabrication et le lanceur].

### 4.2 État du système à ce moment [E pour l'ordre, relevé dans trois installations ; S pour le reste : finish-install, debian-installer-utils]

Scripts de fin, dans l'ordre : `05localechooser`, `06user-setup`, **`07preseed` (late_command)**, `10apt-cdrom-setup`, `10clock-setup`, `10update-initramfs`, **`15cdrom-detect`
(démonte et éjecte le support)**, `50config-target-network`, `55netcfg-copy-config`, `60cleanup`, `60remove-live-packages`, `65partman-md`, `90base-installer` (retire la configuration APT de
l'installeur), `94save-logs`, `95umount`, `99reboot`. Donc : comptes créés, réseau du nouveau système écrit, chargeur installé, support encore monté sur `/cdrom`.
**La charge peut donc changer le réseau** : `netcfg` copie `/etc/netplan/*.yaml` (ou `interfaces`), le nom et `hosts` dans la cible avant même le système de base (`base-installer.d/40netcfg`), et les scripts de fin n'ajoutent que ce qui manque (`50config-target-network`). Exception : si NetworkManager est installé,
`55netcfg-copy-config` réécrit `01-network-manager-all.yaml` et les connexions après la charge [S, netcfg 1.142ubuntu8, finish-install 2.59ubuntu2]. `in-target` monte `/proc`, `/sys`,
`/dev/pts`, `/run`, remplace `start-stop-daemon` et `policy-rc.d` (101) : **aucun service ne démarre** pendant la charge. Ce qui a besoin du système en marche va dans `demarrage/`, lancé par une
unité systemd qui se retire. `/media/cdrom` était monté dans la cible pendant la charge [E, essai 2], mais `apt-setup` peut le démonter [S] : le lanceur lie `/cdrom` lui-même.
`in-target` passe aussi `DEBIAN_PRIORITY=critical`, `SUDO_FORCE_REMOVE=yes`, `HOME=/` et les descripteurs de debconf [S] : la charge fixe elle-même `HOME`, `PATH` et `LC_ALL`.
Variante sans late_command [E, essai 4] : un script `usr/lib/finish-install.d/14ntlike` dans l'initrd ajouté ; il laisse la late_command libre pour l'utilisateur et un échec n'ouvre aucune question.

### 4.3 Paquets ajoutés : dépôt local [E]

`depot.sh SORTIE --support dists --source "http://… focal main" --trousseau CLE paquet|fichier.deb…` : APT isolé (état dpkg vide, index du support prioritaire à 1001) qui calcule les dépendances, ne
télécharge que ce que le support n'a pas, vérifie les SHA-256, puis écrit `Packages.gz` et `Release` (`apt-ftparchive`). Dans la cible : `deb [trusted=yes] file:/var/lib/ntlike/charge/paquets ./`, avec le support
pour les dépendances. Mesuré : `ntlike-essai` + `jq` + `tree` → 5 paquets, 4 téléchargés (356 080 o), 4 dépendances déjà sur le support, 7 à 9 s. Pièges : **avec le dépôt des mises à jour, un paquet peut exiger la version exacte d'une bibliothèque plus ancienne sur le support**
(`libncursesw6` 6.2-0ubuntu2.1 et `libtinfo6` 6.2-0ubuntu2) : `depot.sh` préfère d'abord les versions du support, et sinon prend les plus récentes, bibliothèque comprise [E : `jq htop` + paquet maison, 10 paquets, 3,4 Mo] ; `apt-get --print-uris` donne des MD5 sans
`Acquire::ForceHash "SHA256"` ; `apt-get` depuis un `file:` ne copie pas les paquets mais garde l'index dans `/var/lib/apt/lists` : à retirer à la fin.

Résultats dans une vraie installation : voir § 9.

## 5. Support allégé ou complété, confiance

### 5.1 Ce que vérifie l'installeur [S, sources ; E pour l'index refait]

| Étape | Vérification |
|---|---|
| Lecture des udebs sur le support (`cdrom-retriever`) | aucune (ni `Release`, ni signature) |
| Système de base depuis le support (`bootstrap-base`) | `debootstrap --no-check-gpg` |
| Système de base par http/ftp | trousseau de l'installeur, sauf `debian-installer/allow_unauthenticated=true` |
| Système de base par https | `--no-check-gpg` aussi |
| `live-installer` | rien depuis le support ; par URL, `<fichier>.gpg` vérifié, sauf `allow_unauthenticated` |
| APT dans la cible | `APT::Authentication::TrustCDROM "true"` pour l'entrée `cdrom:` |
| Paquets | SHA-256 de `Packages` toujours vérifiés |

Conclusion : pool et index peuvent être refaits **sans clé Debian**, et `Release.gpg` retiré : prouvé sur les essais 2 et 4 (installation complète depuis un `Release` refait et non signé ; APT affiche
`does not have a Release file` et `apt update failed: 100` dans le journal, puis installe). **Une signature d'origine laissée à côté d'un index changé est pire que pas de signature** : APT rejette alors tout le dépôt (`BADSIG`) [E]. D'ailleurs le `Release` des images officielles de Debian n'est pas signé : debian-cd retire les empreintes et refait sa liste [S].

**Miroir signé par sa propre clé** [S, N] : `net-retriever` essaie tous les trousseaux de `/usr/share/keyrings/*` et exige `Release.gpg` ; `bootstrap-base` n'emploie que `/usr/share/keyrings/{debian,ubuntu}-archive-keyring.gpg` :
ajouter la clé à ces fichiers par l'initrd supplémentaire, et la poser dans `/target/etc/apt/trusted.gpg.d/` par un script de `/usr/lib/base-installer.d/` (lancé avant debootstrap). `apt-setup/localN/key` va aussi dans `trusted.gpg.d`.

### 5.2 Modifier le pool [E]

`pool.py SUPPORT SORTIE --retirer MOTIF | --garder NOM|@FICHIER | --ajouter FICHIER.deb` écrit les seuls fichiers changés (`Packages.gz`, `Release` non signé, `.retirer`) pour `support.sh`.

- Retirer `postgresql*` et `samba*` : 1 238 paquets (562 Mo) ; 9 dépendances manquantes signalées, code 1 (il faut `--forcer`).
- Garder la fermeture de 24 racines (base, noyau, grub, openssh…) : 80 paquets (189 Mo, dont 98,8 Mo pour `linux-firmware`) sur 1 253 (586 Mo), 0 dépendance manquante.
- Image façon netinst (essai 4) : 273 paquets (110 Mo) ajoutés, 1 147 fichiers retirés.
- Le système de base d'une image à squashfs n'est pas dans le pool : `--installes install/filesystem.manifest` évite les fausses dépendances manquantes.
- **Ajouter un paquet : reprendre sa fiche dans l'index de l'archive** (`pool.py --fiches Packages.gz`, retrouvée par SHA-256), pas celle du `.deb` : `Priority`, `Section` et `Task:` y diffèrent, et un système de base sans réseau en résulte (§ 10). Paquet maison : fiche du `.deb`, sans conséquence.
- Contrôle d'un pool sans machine virtuelle, quelques secondes : `debootstrap --print-debs --no-check-gpg --arch=amd64 SUITE DOSSIER file:///SUPPORT`, comparé au support d'origine (156 paquets avec des fiches refaites, 201 avec celles de l'archive) [E].

**À garder dans un pool réduit**, installés par l'installeur sans être demandés : `udev pciutils usbutils eject laptop-detect busybox initramfs-tools locales`, le noyau, `grub-pc grub-efi-amd64-signed shim-signed`, les outils des
systèmes de fichiers choisis (`e2fsprogs dosfstools btrfs-progs xfsprogs`), `lvm2 mdadm cryptsetup-initramfs` selon les disques. Un paquet absent est en général toléré ; noyau et chargeur sont bloquants.

### 5.3 `debian-cd` [S]

`.disk/base_components`, `base_installable`, `base_include`, `base_exclude` (paquets ajoutés ou retirés par debootstrap), `udeb_include`, `udeb_exclude`, `.disk/id/<UUID>` (cherché par GRUB : à garder), menus GRUB produits à partir
de ceux d'isolinux (`parse_isolinux`, sous-menus et raccourcis compris). Debian 13 démarre comme Debian 12 : isolinux en BIOS, GRUB et shim en UEFI ; seule différence, les polices (`boot/grub/fonts/` au lieu de `*.pf2`) [S, comparaison des
scripts `boot-x86` de bookworm et trixie, debian-cd 3.2.3 du 2025-07-26]. La même recette de menus sert donc aux deux. GRUB 32 bits sur amd64 : prévu par défaut par ces scripts, débrayable, et coupé par `simple-cdd` 0.6.10 à partir de 13 : regarder si
`EFI/boot/bootia32.efi` est dans l'image. Plus d'installeur i386 à partir de 13 [S, simple-cdd 0.6.10].

`simple-cdd` (paquet Debian, GPL-2+) suit la même idée que NTLike : réponses dans l'initrd, dossier `/simple-cdd/` sur le support, script `finish-install.d/14simple-cdd` qui lance un script par profil avec `in-target` [S] ; il refait tout le support à partir d'un miroir, là où
`support.sh` ne change que quelques fichiers de l'image officielle.

## 6. Debian live [S, sauf § 6.4]

### 6.1 Structure

`/live/filesystem.squashfs` (système complet, un bureau par image), `/live/vmlinuz-*`, `/live/initrd.img-*`, `/live/filesystem.packages`, `filesystem.packages-remove`, `filesystem.size` ; `/install/` : installeur Debian joint ; `/pool` et `/dists` :
quelques paquets (grub, cryptsetup…). Au démarrage (`boot=live components`), `live-boot` empile dans l'ordre alphabétique tous les `*.squashfs` (et `ext2 ext3 ext4 xfs jffs2`, dossiers `*.dir`) de `/live/`, ou la liste de `filesystem.module`.
Une boucle par squashfs, prise parmi celles qui existent déjà : **8 au plus** (`CONFIG_BLK_DEV_LOOP_MIN_COUNT=8` dans le noyau d'Ubuntu 24.04 [E], à vérifier pour Debian) ; au-delà, `live-boot` ne sait pas en créer et le démarrage échoue [E, sans machine virtuelle].
**Conséquence : un second squashfs `zz-ntlike.squashfs` suffit pour modifier la session live** sans refaire le principal (essai 5) ; mais Calamares ne copie que `filesystem.squashfs` (§ 6.2).

### 6.2 Comment le système installé est fabriqué

- **Calamares** (`calamares-settings-debian` 14.0.2) : `unpackfs` copie `/run/live/medium/live/filesystem.squashfs`, puis partitions, fstab, langue, clavier, comptes, `bootloader-config` (installe `grub-pc` ou `grub-efi` depuis le support, `cryptsetup` si LUKS), retrait de `live-boot*`,
  `live-config*`, `live-tools`, `live-task-*` et `calamares-settings-debian`, `sources-final` (réécrit `sources.list`, version écrite en dur). Toute modification du squashfs arrive donc dans la session live **et** dans le système installé, sauf ce que ces modules réécrivent. Mot de passe : 6 caractères au moins, compte dans `sudo`,
  ext4 par défaut, LUKS 2, LVM désactivé en 14.
- **Couche ajoutée et Calamares** : `unpackfs.conf` accepte une liste de sources copiées dans l'ordre, avec `optional: true` [S, Calamares 3.3.14] ; une couche `zz-ntlike.squashfs` peut donc être installée en ajoutant sa ligne à `/etc/calamares/modules/unpackfs.conf` (fichier placé dans la couche). Mais la copie se fait par `rsync` : les
  marques d'effacement d'overlay (fichiers spéciaux 0:0) arriveraient telles quelles dans le système installé, il faudrait un script de retrait en plus [N]. **Pour une image live à installer : refaire `filesystem.squashfs`** ; la couche ajoutée est faite pour une clé live (dépannage, inventaire, clonage), où elle évite de recompresser plusieurs gigaoctets.
- **d-i depuis le menu** : `live-installer` copie le premier trouvé de `/live/filesystem.squashfs`, `/casper/…`, `/install/…`, puis installe `/live/filesystem.packages-install` et retire `/live/filesystem.packages-remove` (ou la liste fixe `live-boot live-config debian-installer-launcher casper`). C'est la mécanique de l'image d'essai.
  `live-installer/net-image` (chemin sur le support ou URL) fait copier **un autre** squashfs ; `live-installer/enable=false` revient à debootstrap. Le preseed s'applique comme au § 2.
- **« Installer » du bureau** : `debian-installer-launcher` déballe l'initrd de l'installeur et le lance dans la session ; il ajoute à `preseed.cfg` `anna/choose_modules` et `di-utils-reboot/really_reboot`.

### 6.3 Paramètres

- `live-boot` : `boot=live`, `components`, `toram`, `persistence`, `persistence-label=`, `findiso=`, `fetch=http://IP/…squashfs` et `httpfs=` (**adresse IP obligatoire**, pas de nom), `netboot=nfs nfsroot=`, `live-media-path=`, `module=`, `ignore_uuid`, `overlay-size=`, `verify-checksums`, `noeject`.
- `live-config` : `hostname=`, `username=`, `user-fullname=`, `user-default-groups=`, `locales=fr_FR.UTF-8`, `timezone=`, `keyboard-layouts=fr`, `keyboard-variants=`, `keyboard-model=`, `noautologin`, `noroot`, `debconf-preseed=medium`, `hooks=medium|filesystem|URL`. Mêmes réglages en fichiers : `/live/config.conf.d/*.conf` sur le support
  (`LIVE_LOCALES=`, `LIVE_KEYBOARD_LAYOUTS=`…), qui l'emportent sur `/etc/live/config.conf.d/`. `hooks=medium` lance `/live/config-hooks/*` en root à chaque démarrage : c'est le point d'entrée d'une charge pour la session live. Le compte live est créé au démarrage (`user`, mot de passe `live`), pas dans le squashfs.

### 6.4 Couche ajoutée et réglages, essayés [E]

Image d'essai fabriquée par `essai-live.sh` (Ubuntu 24.04 minimal, `live-boot` 20230131, `live-config` 11.0.4, isolinux, 127 926 272 o). `essai-live-local.sh IMAGE DOSSIER "paramètres du noyau" COMMANDE` exécute le code de l'image elle-même dans un espace de noms : `live-boot` de son initrd empile les squashfs, puis `live-config` applique
les réglages. Il ne montre ni le noyau, ni systemd, ni l'écran.

- **Pile** : `zz-ntlike.squashfs` au-dessus de `filesystem.squashfs` ; fichier modifié vu, fichier retiré absent (marque d'effacement 0:0 respectée).
- **Couche faite avec APT** : `CASPER=/live couche-ajout.sh IMAGE filesystem SCRIPT SORTIE` (deux paquets, deux retraits, un fichier modifié) → 1 003 520 o, 6 s ; image refaite en 1 s (129 302 528 o). L'outil de l'équipe casper sert donc aussi aux images live de Debian, **après correction d'un défaut** :
  `alleger-couche.py` s'arrête (`OSError 95`) sur un squashfs sans attributs étendus ; il faut traiter cette erreur comme « aucun attribut » (`attributs()`, autour de `os.listxattr`). Avec `ENTIERE=1`, il refait `filesystem.squashfs` entier.
- **Réglages** par `/live/config.conf.d/ntlike.conf` : nom, compte, langue, clavier, fuseau appliqués ; les mêmes paramètres sur la ligne du noyau l'emportent. Script `/live/config-hooks/0100-ntlike` lancé en root, avec `$LIVE_USERNAME` et les autres variables, seulement si la ligne porte `hooks=medium`.
- **Nom** : `LIVE_HOSTNAME` et `hostname=` sont ignorés si l'image a déjà un `/etc/hostname` (autre que `localhost.localdomain`) : le retirer dans la couche, ou y écrire le nom voulu.
- **Fuseau** : ignoré sans le paquet `tzdata` ; un fuseau à trois niveaux (`America/Argentina/Buenos_Aires`) donne `Etc/UTC`, car `live-config` coupe au deuxième niveau : écrire `/etc/localtime` et `/etc/timezone` dans le script du support.

## 7. Reconstruire l'ISO, menus

### 7.1 `support.sh` [E]

`support.sh ISO DOSSIER SORTIE.iso` : xorriso relit l'original, retire les chemins de `DOSSIER/.retirer`, ajoute `DOSSIER`, met à jour `md5sum.txt` et garde l'équipement de démarrage (`-boot_image any replay`). Options indispensables : `-options_from_file` (des milliers d'ordres ne tiennent pas sur une ligne de
commande), `-joliet on -compliance joliet_long_names`, droits 0444/0555 et propriétaire 0. Mesuré : `mini.iso` (82,8 Mo) 1 s, équipement identique ; petite image de 306 fichiers dont des noms accentués, 11 retraits et 4 ajouts, 0 somme fausse. `support.sh --controler` compare l'équipement, les MD5 (1 957 entrées de l'original,
0 fausse, 3,9 s) et les empreintes de `Release`.

- `md5sum.txt` liste aussi les fichiers vus à travers les liens (`find -follow`) et ignore `isolinux/` : le contrôle doit les ignorer. Il ne sert qu'au contrôle d'intégrité du menu (`cdrom-checker`), pas à l'installation.
- `isolinux.bin` est réécrit par xorriso (`boot-info-table`) : sa somme change, et elle n'est pas dans la liste.
- `comm` et `sort` : toujours sous `LC_ALL=C`, sinon la liste des retraits est refusée.
- Nom de volume : le garder, sauf pour distinguer l'image ; l'installeur ne s'en sert pas. Garder `.disk/id/*`.

### 7.2 Menus [E sur l'image d'essai]

`menus.py SUPPORT SORTIE --noyau /install/vmlinuz --initrd /install/initrd.gz,/ntlike/initrd.gz --ligne=… [--seule]` ajoute une entrée en tête, par défaut après le délai choisi.

- GRUB (UEFI) : nouveau `grub.cfg` = entrée `--id ntlike`, puis `source /boot/grub/ntlike-origine.cfg` (menu d'origine renommé), puis `set default=ntlike` et `set timeout=` en dernier.
- isolinux (BIOS) : `ntlike.cfg` inclus en premier ; `ui gfxboot`, `timeout`, `ontimeout`, `menu default` et `menu autoboot` des autres fichiers retirés ; `ontimeout ntlike` en dernier. **`timeout 0` de syslinux veut dire « attendre pour toujours »** : minimum 1 (dixième de seconde).
- **`mini.iso` : menus et modules à la racine** (`/isolinux.cfg`, `/txt.cfg`, `/vesamenu.c32`), noyau `/linux`. Il n'a pas `menu.c32` : nommer un module absent empêche tout démarrage en BIOS ; `menus.py` prend un module présent, sinon démarre l'entrée directement [E].
- Debian : mêmes fichiers (`isolinux/{isolinux,menu,txt,gtk,adtxt}.cfg`, `boot/grub/grub.cfg`), noyau `/install.amd/vmlinuz`, entrée graphique `/install.amd/gtk/initrd.gz`, ligne `vga=788 --- quiet` [S].

### 7.3 Toute la chaîne [E]

`construire.sh IMAGE.iso SORTIE.iso OPTIONS.json [--charge DOSSIER] [--paquets "…"] [--source "…"]… [--trousseau CLE] [--retirer MOTIF]… [--fichiers DOSSIER] [--pilotes ELEMENT]… [--titre …] [--delai S] [--seule]` enchaîne reconnaissance, lecture des seuls menus, index et udebs, contrôle des réponses contre les gabarits de l'image,
retraits, dépôt local, initrd ajouté, menus, ISO et contrôles. Image d'essai (retrait de `samba*` et `postgresql*`, 10 paquets ajoutés) : 26 s, 836 042 752 o au lieu de 855 638 016, 39 fichiers changés, 16 retirés, 0 somme fausse, équipement de démarrage identique ; même durée avec quatre modules et un microprogramme ajoutés. `mini.iso` : 15 s, 86 310 912 o.
**Secure Boot** : shim, GRUB, MokManager, `efi.img` et noyau sont identiques octet pour octet à l'original [E] ; `grub.cfg` n'est pas signé : rien à resigner. Une image ancienne peut porter un shim révoqué depuis par les mises à jour du firmware [N] : le dire pour les images d'avant 2022.
`essais.sh` : 15 à 18 contrôles rapides sans machine virtuelle (arbres fictifs aux noms officiels de Debian 13, réponses des trois installations essayées, initrd collé, menus).

## 8. Microprogrammes, noyaux, modules tiers

### 8.1 Installeur réseau : ses pilotes viennent du miroir

`mini.iso` et les noyaux « netboot » n'ont que les pilotes de réseau ; ceux des disques sont téléchargés, pour **la version exacte** du noyau de l'installeur. **Le miroir d'Ubuntu ne garde l'ensemble complet que pour le dernier noyau de chaque série** [E, relevé le 2026-12-22 dans `focal-updates`] : `block-modules-<version>-di`, qui contient `nvme`, `virtio_blk`,
`hpsa` et `mmc_block`, n'y existe plus que pour 5.4.0-216, 5.8.0-63, 5.11.0-46 et 5.13.0-52. Or l'installeur réseau officiel actuel de 20.04 (`focal-updates`) est resté en 5.4.0-42 : **il ne voit plus aucun disque NVMe, virtio, HP Smart Array ou eMMC** et s'arrête sur « No root file system » [E avec un disque virtio, essai 3 ; les autres d'après le contenu du composant]. SATA et SCSI virtio ne sont pas concernés. Celui de la version d'origine (`focal`, 5.4.0-26) a encore ses
34 composants, `block-modules` compris.

Règles pour NTLike :
- avant de préparer une installation réseau, lire la version du noyau dans son en-tête (§ 1.1) et vérifier que `dists/<suite>/main/debian-installer/binary-<arch>/Packages` porte bien `block-modules-<version>-di` ; sinon le dire et proposer l'autre installeur ou l'image complète ;
- même piège chez Debian quand le noyau du miroir change : message « No kernel modules were found » de l'installeur réseau [W : lists.debian.org/debian-user/2018/06/msg00383.html, lists.debian.org/debian-boot/2025/02/msg00142.html] ; prendre noyau, initrd et miroir dans le même `dists/<nom>/…/current/`, au même moment, et refaire le PXE à chaque version mineure ;
- les pilotes manquants peuvent venir de l'image complète, par l'initrd ajouté : `construire.sh mini.iso … --pilotes block-modules-5.4.0-42-generic-di_….udeb` [E : 87 359 488 o, 38 modules, 20 s ; l'index refait associe NVMe, virtio, Smart Array et SDHCI à leurs pilotes].

Confiance dans ces fichiers : chez Ubuntu, `SHA256SUMS` est à côté d'eux avec `SHA256SUMS.gpg` valide (clés d'archive 2012 et 2018), et `InRelease` ne le mentionne pas [E]. Chez Debian, l'outil `di-netboot-assistant` 0.82 cherche `main/installer-<arch>/current/images/SHA256SUMS` dans `dists/<nom>/Release` signé [S], mais cette ligne manquait pour amd64 dans
la version stable de janvier 2025 [W : lists.debian.org/debian-boot/2025/01/msg00142.html] : vérifier quand elle y est, le dire quand elle n'y est pas, ne pas refuser. Adresses (12, 13 et suivantes) : `https://deb.debian.org/debian/dists/<nom>/main/installer-<arch>/current/images/netboot/[gtk/]netboot.tar.gz` ; quotidiennes : `https://d-i.debian.org/daily-images/<arch>/daily/` [S, même outil].

### 8.2 Matériel inconnu de l'installeur

**Essayé** [E, essai 6] avec un contrôleur SCSI `am53c974` et une carte `e100`, absents de l'initrd : modules pris dans le paquet `linux-modules-extra` du même noyau et microprogramme, ajoutés par l'initrd supplémentaire (50 Ko, 194 Ko avec l'index des modules refait). Avant : aucun disque ; après `depmod -a; modprobe am53c974` : `/dev/sda`. Carte réseau : code 2 sans le microprogramme, code 0 avec.
**`pilotes.sh INITRD DOSSIER ELEMENT…`** (option `--pilotes` de `construire.sh`) prend des `.ko`, des paquets de modules ou un dossier de microprogrammes, refuse un module fait pour un autre noyau que celui de l'installeur, signale une dépendance absente et refait l'index des modules, pour que `udev` charge le pilote sans commande [E : l'index associe bien le matériel au module ; chargement automatique dans une machine : N].

- **Debian 12 et 13** : les microprogrammes (`non-free-firmware`) sont dans l'image ; ceux qu'il faut au démarrage sont dans l'initrd, les autres dans `/firmware/` et `pool/non-free-firmware/`. Réglage : 12 et 13 `hw-detect/firmware-lookup string never|…` [W], avant `hw-detect/load_firmware boolean`. Avant 12 : fichiers `.deb` ou
  `firmware/` à la racine d'une clé ou du support, ou ajout à l'initrd (`lib/firmware/…`) [S].
- **Voir un disque ou une carte inconnue** : l'installeur n'a que les modules de son initrd et des udebs `*-modules-<version du noyau>-di`. Un module tiers se met dans l'initrd ajouté (`lib/modules/<version>/updates/x.ko`, `lib/firmware/…`), puis `depmod -a; modprobe x` dans `preseed/early_command` ; il doit être compilé pour **le
  noyau de l'installeur**, et signé par une clé connue si Secure Boot est actif. Le nouveau système a besoin du même module dans sa propre version : paquet (dkms ou `.ko`) installé par la charge, puis `update-initramfs`.
- **Autre noyau pour l'installeur** : remplacer noyau + initrd par ceux d'un autre « netboot » de la même série (HWE, backports) ; les udebs de modules doivent correspondre à la version, sinon les composants manquent. Le noyau du système installé se choisit à part (`base-installer/kernel/…`, § 3.3) ou par la charge (`linux-image-amd64` des
  retroportages) — nettement plus simple et suffisant dès que l'installeur voit le disque et la carte réseau.

## 9. Essais

| Essai | But | État |
|---|---|---|
| E1 | preseed dans l'initrd, démarrage direct du noyau (comme un PXE) | **réussi** : aucune question, arrêt automatique, 66 min (hôte saturé) |
| E2 | ISO refaite, charge complète, BIOS et UEFI | **réussi** dans les deux modes : 48 min (BIOS), 54 min (UEFI) ; disques contrôlés, premiers démarrages réussis (Secure Boot compris) |
| E3 | installeur réseau, preseed et charge par URL, debootstrap avec signature | **échec utile** : réponses reçues par `url=`, aucune question jusqu'aux disques, 73 composants vérifiés par signature et téléchargés, puis « No root file system » : pilote du disque absent du miroir (§ 8.1) ; les mêmes réponses passent dans `essai-partman.sh` |
| E4 | pool réduit façon netinst, LVM, adresse fixe, plus petit de deux disques | **réussi** en BIOS : 41 min ; disque contrôlé ; premier démarrage réussi, sans réseau (§ 10) |
| E5 | image live : second squashfs, paramètres | contrôlé sans machine virtuelle (§ 6.4) ; démarrage dans une machine : non essayé, faute de place |
| E6 | module et microprogramme ajoutés à l'initrd | **réussi** avec une commande (`depmod`, `modprobe`), 70 s ; index refait : association vérifiée, chargement automatique non essayé |
| E7 | partitionnements à la suite dans une seule machine, disques réemployés d'un essai à l'autre | **réussis sans question** : `atomic`, `home` en XFS, btrfs (`@`, `@home`, `/boot` séparé, échange), MBR ; sept minutes chacun (hôte saturé). LVM à cinq volumes XFS (`multi`) : réussi, après une touche pour la taille trop petite (§ 3.5). LUKS + LVM (`crypto`) : réussi (`crypto_LUKS`, groupe `vgchiffre` dedans, racine ext4 montée sur `/target`, échange actif), après une touche due à l'enchaînement des essais (partitions de l'essai précédent encore tenues par le noyau) |

### 9.1 Ce que les disques et les premiers démarrages ont montré [E]

Premier démarrage du système installé, dans une copie du disque : E2 BIOS 328 s, E2 UEFI avec firmware Secure Boot 329 s (`SecureBoot enabled`, noyau signé, entrée `ubuntu` recréée par le programme de secours de shim), E4 171 s. Contrôlés : nom et domaine, langue `fr_FR.UTF-8`, clavier `fr latin9`, fuseau, services ajoutés actifs,
partitions et volumes voulus, unité de premier démarrage lancée une fois puis retirée. E4 : carte réseau éteinte, faute de `netplan.io` (§ 10).

Durées par étape (2 processeurs virtuels émulés, hôte saturé) : seules les proportions comptent.

| Étape | E2 (squashfs, 359 paquets, 1,8 Go) | E4 (debootstrap, 219 paquets, 546 Mo) |
|---|---|---|
| lecture des udebs du support (`load-cdrom`) | 3 min | 3 min |
| disques (`disk-detect`, `partman`) | 2,5 min | 4 min |
| système de base | 14,6 min (`live-installer`) | 20,4 min (`bootstrap-base`) |
| `apt-setup` | 1,3 min | 1 min |
| `pkgsel` (tâches, paquets) | 17,6 min | 4,7 min |
| `grub-installer` | 3,3 min | 2,9 min |
| charge utile | 72 s | 36 s |

La charge utile compte peu ; ce qui coûte est le choix des paquets. Moins de paquets dans `pkgsel/include` et `tasksel/first` vaut mieux qu'en retirer ensuite.

**Messages sans conséquence d'une installation réussie**, à ne pas présenter comme des erreurs : `50config-target-network returned error code 1`, `50mirror.ubuntu returned error code 1` et `apt update failed: 100` (support sans signature, pas de réseau), `20console-setup returned error code 127`,
`Failed to get debconf answer 'base-installer/kernel/linux/initrd'`.

**Contrôler un disque sans le démarrer** : `lecture/lire-disque.sh DISQUE [NUMERO|VOLUME COMMANDE…]` : qcow2 vu comme un fichier brut par FUSE (`qemu-storage-daemon`), partition montée en lecture seule par une boucle à décalage, volumes LVM linéaires retrouvés en lisant les métadonnées ; ni `nbd`, ni `device-mapper`. Contrôle : le disque n'a pas changé d'un octet.

## 10. Pièges relevés

- **Les index d'Ubuntu 27.04 (`tenacious`, archive du 2026-12-22) ne donnent plus que SHA-512** [E] : 6 676 fiches sur 6 676 dans `main` et 70 657 sur 70 657 dans `universe`, `Release` sans `SHA256:`, `Sources` avec `Checksums-Sha512` seulement (`Files:` reste). En 26.04, SHA-256 est partout, SHA-512 manque
  à 96 paquets de `main` et 123 d'`universe` ; `Release` n'a pas de SHA-512. Tout code de NTLike qui lit un dépôt Debian ou Ubuntu doit donc accepter **l'un ou l'autre** et refuser MD5 et SHA-1 seuls. `depot.sh` et `pool.py` le font, essayés sur 20.04, 26.04 et 27.04.
- Nom d'un paquet téléchargé par APT : `foo_1%3a2.3_amd64.deb` ; `:` est interdit sous Windows et `%3a` se réinterprète dans une adresse : enlever l'époque, comme les dépôts officiels (`foo_2.3_amd64.deb`) [E].
- Une commande lancée en arrière-plan par `preseed/early_command` garde ouvert le tube de `log-output` : l'installeur reste bloqué pour toujours [E, essai 1]. Forme sûre :
  `(trap '' HUP; exec tail -f /var/log/syslog) < /dev/null > /dev/ttyS1 2>&1 3>&- & sleep 0; true`.
- `argparse` refuse `--ligne "---"` : écrire `--ligne=---`.
- Plusieurs disques et aucun choix dans les options : `partman-auto/disk` reste sans réponse et la question apparaît. C'est voulu : `reponses.py` n'invente aucun disque (`disque.choix` vide : le seul disque), rien n'est effacé par surprise ; l'interface doit le signaler. Critères de choix : § 3.5.
- `live-boot` attache ses squashfs sans libération automatique : dans un essai par espace de noms, les boucles restent après la fin et finissent par manquer à toute la machine ; `essai-live-local.sh` détache les siennes, reconnues par périphérique et numéro de fichier [E].
- **Index refait à partir des `.deb` : système sans réseau** [E, essai 4]. La priorité que l'archive donne dans son `Packages` n'est pas celle du `.deb` (`netplan.io` :
  `important` dans l'index, `optional` dans le paquet). debootstrap choisit d'après l'index : 156 paquets de base au lieu de 201, sans `netplan.io`, `sudo`, `ubuntu-minimal` ;
  l'installation réussit, la carte réseau reste éteinte. Parade : `pool.py --fiches Packages` reprend la fiche de l'archive ; contrôle sans machine virtuelle :
  `debootstrap --print-debs --no-check-gpg --arch=amd64 SUITE DOSSIER file:///SUPPORT` (quelques secondes), à comparer avec le support d'origine.
- **`apt-cdrom` enregistre tout seul les dépôts du support** : `ntlike/charge/paquets` apparaît dans le `sources.list` installé (`deb cdrom:[…]/ntlike/charge/paquets/ /`) et ses paquets
  sont visibles pendant l'installation [E, essais 2 et 4]. Un fichier vide `/ntlike/.aptignr` l'en empêche [E : 1 index trouvé au lieu de 2].
- `umount: can't unmount /target: Device or resource busy` à la fin : fichier d'échange `/target/swapfile` encore actif (recette d'Ubuntu), sans conséquence [E].
- Boucle sans fin de `partman-auto` avec une recette personnelle signalée sur 12.10 et trixie RC1 [W : lists.debian.org/debian-boot/2025/07/msg00006.html].
- `mkswap: Text file busy` sur trixie quand le disque porte déjà une partition d'échange [W : bugs Debian, phabricator.wikimedia.org/T408777] : effacer les signatures dans `partman/early_command` (`wipefs`/`dd`).

## 12. Non essayé, et ce qui manque

- **Toute image de Debian** (9 à 13) : règles tirées des sources de `debian-cd`, `osinfo-db`, `live-boot`, `live-config`, `calamares-settings-debian` et de la recherche web, avec des arbres fictifs aux noms officiels ; à revérifier sur une vraie image dès que possible, en premier `gabarits.py` et `reponses.py --controler` sur une netinst 13.
- Installation réseau complète : preseed par `url=`, signature et téléchargement des composants sont essayés ; debootstrap par http et charge prise par adresse relative ne le sont pas dans une machine (la charge l'est dans l'environnement de l'installeur, § 4.1).
- Image live démarrée dans une machine, Calamares, « Installer » du bureau.
- Wi-Fi, VLAN, clé USB « hd-media », arm64, ISO refaite démarrée sur une vraie machine, HTTP Boot.
- RAID logiciel (`partman-auto-raid`), LVM réparti sur deux disques, déverrouillage d'un disque chiffré au premier démarrage : réponses écrites et contrôlées contre les gabarits, pas exécutées.

Hôtes refusés par cette session et ce qu'ils auraient donné : `deb.debian.org`, `cdimage.debian.org`, `www.debian.org`, `d-i.debian.org`, `salsa.debian.org` : images netinst, DVD et live 12 et 13, udebs correspondants (questions exactes de 12 et 13), `example-preseed.txt`, recettes de `partman-auto` 13, `live-build` actuel (Ubuntu n'a que l'ancienne branche `3.0~a57`).
