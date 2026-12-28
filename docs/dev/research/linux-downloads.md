# Images officielles des distributions Linux : où les trouver, comment les lister et les vérifier

Recherche du 2026-12-22. **[E]** = essayé ici et vérifié. **[S]** = lu dans une source (indiquée), non essayé. **[N]** = non essayé.
Machine d'essai : Linux, proxy https ; seuls les sites `*.ubuntu.com` et `channels.nixos.org` étaient joignables.

> État : terminée le 2026-12-23.

## 1. Famille Ubuntu : ce qui se lit vraiment [E]

| Adresse | Contenu | Limites constatées |
|---|---|---|
| `https://releases.ubuntu.com/streams/v1/index.json` puis `com.ubuntu.releases:ubuntu.json` (26 Ko) et `com.ubuntu.releases:ubuntu-server.json` (21 Ko) | versions encore servies, avec taille et SHA-256 de chaque fichier ; signés (`.gpg` détaché) | amd64 et i386 seulement ; pas de variante ; pas de date ; WSL : le manifeste seul, jamais le fichier `.wsl` ; une version peut n'avoir plus d'ISO (24.04.3 desktop) |
| `https://cdimage.ubuntu.com/releases/streams/v1/index.json` | variantes et autres architectures | **abandonné : dernière mise à jour le 20 février 2025** (rien après 24.10 et 24.04.2) : à ne pas utiliser |
| `https://cdimage.ubuntu.com/streams/v1/index.json` | images quotidiennes de développement | tenu à jour, mais ne contient aucune version publiée |
| `SHA256SUMS` de chaque dossier | empreintes | cite des fichiers retirés (24.04.3 desktop) ; ne cite ni les `netboot-*.tar.gz` ni les tailles |
| page du dossier (Apache `mod_autoindex`) | noms, dates, tailles arrondies | seule source de la date ; taille exacte par `HEAD` |

### Dossiers de la famille Ubuntu [E]
- `releases.ubuntu.com/<nom de code>/` (= `/<version>/`, mêmes fichiers) : bureau, serveur, WSL, netboot, amd64 (i386 jusqu'à 16.04).
- `cdimage.ubuntu.com/<variante>/releases/<version>/release/` : variantes ; `cdimage.ubuntu.com/ubuntu/releases/…/release/` (`/releases/` y redirige, 301) :
  arm64, ppc64el, s390x, riscv64, Raspberry Pi. Seules restent les dernières versions intermédiaires de chaque LTS.
- `old-releases.ubuntu.com/releases/<nom de code>/` : tout Ubuntu depuis 4.10, bêtas comprises (nom `-beta-`). Variantes : quelques versions anciennes seulement
  (Kubuntu 22.10, 23.10, 24.10 n'existent plus nulle part chez l'éditeur).
- Avant 6.06 : `MD5SUMS` seul (signé ou non) ; pas de SHA-256.
- `changelogs.ubuntu.com/meta-release` et `meta-release-lts` : toutes les versions, date, `Supported: 0/1`.

### Autres sources de faits (paquets sources Ubuntu, licences libres) [E : lues]
`quickemu` 4.9.9 (MIT ; `quickget` connaît une centaine de systèmes), `distrobuilder` 3.4.0 (Apache-2.0), `distribution-gpg-keys` 1.123 (clés publiques réelles des
distributions RPM), `debian-keyring` 2026.06.27, `archlinux-keyring` 20260909, `osinfo-db` 20260710, `distro-info-data` 2026.10.12, `rpi-imager` 1.8.5 (Apache-2.0).

### Images de nuage [E]
- `https://cloud-images.ubuntu.com/releases/streams/v1/com.ubuntu.cloud:released:download.json` : 19 021 013 o (3 681 500 o avec `Accept-Encoding: gzip`), tenu à jour ; par fichier : taille,
  SHA-256, MD5 ; par produit : `support_eol`, `supported`. Types : `disk1.img` (qcow2), `ova`, `vmdk`, `vhd.tar.gz`, `root.tar.xz`, `squashfs`, `wsl.rootfs.tar.gz`. Toutes les
  versions depuis 10.04, toutes les reconstructions (347 pour noble).
- Plus léger : `https://cloud-images.ubuntu.com/releases/<nom de code>/release/` et son `SHA256SUMS`.

### Comportement HTTP [E]
- `releases`, `cdimage`, `old-releases`, `cloud-images` : `Accept-Ranges: bytes`, `ETag` fort, `Last-Modified`, `Content-Length` ; `Range` → 206 ; `If-None-Match`/`If-Modified-Since` → 304 ; http et https servent le même fichier.
- Fichier retiré mais encore cité (24.04.3 desktop) : **403**, pas 404.

## 2. Clés des éditeurs [E : empreintes calculées ici à partir des clés publiques des paquets Ubuntu `ubuntu-keyring`, `debian-keyring` 2026.06.27, `distribution-gpg-keys` 1.123, `archlinux-keyring` 20260909]

| Éditeur | Algorithme | Empreinte |
|---|---|---|
| Ubuntu, ISO depuis 12.04 et simplestreams | RSA 4096 | `843938DF228D22F7B3742BC0D94AA3F0EFE21092` |
| Ubuntu, ISO avant 12.04 | DSA 1024 | `C5986B4F1257FFA86632CBA746181433FBB75451` |
| Ubuntu, images de nuage (`SHA256SUMS`) | RSA 4096 | `D2EB44626FDDC30B513D5BB71A5D6C4C7DB87C81` |
| Ubuntu, images de nuage (simplestreams) | RSA 4096 | `4A3CE3CD565D7EB5C810E2B97FF3F408476CF100` |
| Debian CD | RSA 4096 | `DF9B9C49EAA9298432589D76DA87E80D6294BE9B`, avant 2011 `10460DAD76165AD81FBC0CE9988021A964E6EA7D` |
| Debian, images de test | RSA 4096 | `F41D30342F3546695F65C66942468F4009EA8AC3` |
| Fedora (une clé par version) | RSA 4096 | 42 `B0F4950458F69E1150C6C5EDC8AC4916105EF944`, 43 `C6E7F081CF80E13146676E88829B606631645531`, 44 `36F612DCF27F7D1A48A835E4DBFCF71C6D9F90A6` |
| AlmaLinux 8 / 9 / 10 | RSA 4096 | `5E9B8F5617B5066CE92057C3488FCF7C3ABB34F8` / `BF18AC2876178908D6E71267D36CB86CB86B3716` / `EE6DB7B98F5BF5EDD9DA0DE5DEE5C11CC2A1E572` |
| Rocky Linux 8 / 9 / 10 | RSA 4096 | `7051C470A929F454CEBE37B715AF5DAC6D745A60` / `21CB256AE16FC54C6E652949702D426D350D275D` / `FC226859C0860BF0DDB95B085B106C736FEDFC85` |
| CentOS Stream 9, 10 | RSA 4096 | `99DB70FAE1D7CE227FB6488205B555B38483C65D` |
| Oracle Linux 7 / 8 / 9 et 10 | RSA 2048 / 4096 / 4096 | `42144123FECFC55B9086313D72F97B74EC551F03` / `76FD3DB13AB67410B89DB10E82562EA9AD986DA3` / `3E6D826D3FBAB389C2F38E34BC4D06A08D8B756F` |
| openSUSE (depuis 2022) | RSA 4096 | `AD485664E901B867051AB15F35A2F86E29B700A4` ; Leap 15.x (SUSE) `7F009157B127B994D5CFBE76F74F09BC3FA1D6CE` ou `FEAB502539D846DB2C0961CA70AF9E8139DB7C82` |
| Linux Mint et LMDE | RSA 4096 | `27DEB15644C6B3CF3BD7D291300F846BA25BAE09` |

Signatures réelles vérifiées par `gpgv` [E] : `SHA256SUMS.gpg` de 15 versions d'Ubuntu (5.04 à 25.04 et 24.04 courant), `index.json.gpg`, images de nuage : toutes bonnes. 12.10 à 14.10 portent deux signatures (DSA et RSA).
| Arch Linux (Pierre Schmitz) | **Ed25519** | `3E80CA1A8B89F69CBA57D98A76A5EF9054449A5C` (avant 10/2022 : RSA 2048 `4AA4767BBC9C4B1D18AE28B77F2D434B9741E8AC`) |

## 3. Téléchargement : essais du `FileDownloader` existant [E]
- **Contre un vrai serveur** : `ubuntu-mini-iso-26.04.1-mini-iso-amd64.iso` (128 010 240 o, `cdimage.ubuntu.com`), pause à 44 892 160 o, reprise à cet octet, SHA-256 exact. Le code actuel, inchangé, convient aux
  serveurs d'Ubuntu (deux serveurs derrière `releases.ubuntu.com`, Apache 2.4.29 et 2.4.52, même `ETag`).
- **Derrière un redirecteur de miroirs, il échoue** : deux miroirs locaux du même fichier avec des `ETag` différents (Apache, nginx), coupure tous les 25 Mo : `If-Range` porte l'`ETag` de l'autre miroir, la
  réponse est 200, tout recommence de zéro ; après trois fois, « Le serveur coupe la connexion et ne permet pas la reprise ». Correction en une ligne : ne pas envoyer `If-Range` quand une empreinte est connue.

## 4. NixOS, lu pour de vrai [E]
- `https://channels.nixos.org/nixos-<version>/latest-nixos-<édition>-<arch>-linux.iso` (et `.sha256`) répond 302 vers `https://releases.nixos.org/nixos/<version>/nixos-<version>.<n>.<commit>/…`. Éditions : `minimal`, `graphical`
  (19.03 et suivantes), `gnome`, `plasma5`, `plasma6` (23.11 et suivantes) ; architectures `x86_64`, `aarch64`. De 13.10 à 18.09 : 404 (plus d'alias « latest »).
- **Attention, l'alias ne prouve pas que l'édition existe** : la redirection répond même pour une édition absente. La page du dossier (`https://channels.nixos.org/nixos-<version>`, 3 à 5 Ko, suivie jusqu'à `releases.nixos.org`) est la source à lire :
  un tableau « File name | Size | SHA-256 hash », taille exacte en octets, date `Released on AAAA-MM-JJ hh:mm:ss UTC`. Une seule requête donne donc fichier, taille, empreinte et date.
- 26.11 (21/12/2026) : minimal x86_64 1 767 964 672 o, graphical x86_64 4 014 735 360 o. `nixos-unstable` = 27.05pre.
- La page d'accueil de `channels.nixos.org` ne contient pas la liste : elle est chargée par du JavaScript depuis `nix-channels.s3.amazonaws.com` (non essayé). Les versions sont donc à calculer (`AA.05`, `AA.11`).

## 5. Autres distributions : faits lus par recherche web le 22/12/2026 (sites NON LUS, refusés par la session) [D]
- Debian : clés et empreintes confirmées par `https://www.debian.org/CD/verify` ; archives `https://cdimage.debian.org/cdimage/archive/<version>/<arch>/iso-cd/` avec `SHA256SUMS`, `SHA512SUMS` et `.sign` (exemples 12.12.0, 13.3.0) ; `archive/latest-oldstable/` existe.
- Fedora : `https://fedoraproject.org/security/` (clé `https://fedoraproject.org/fedora.gpg`, `gpgv --keyring ./fedora.gpg *-CHECKSUM`) ; `releases.json` est fait pour Fedora Media Writer (docs.fedoraproject.org « new-fedora-release ») ; ticket pagure releng 12372 : ppc64le et s390x y sont incomplets ;
  versions terminées déplacées dans `/pub/archive/fedora/linux/releases/`.
- AlmaLinux : `https://wiki.almalinux.org/documentation/installation-guide` ; anciennes versions `https://vault.almalinux.org/<8.3>/isos/x86_64/` (avec `CHECKSUM`), images live `…/live/x86_64/` avec `CHECKSUM.asc` détaché.
- Rocky : `CHECKSUM` à côté des ISO ; `CHECKSUM.sig` présent en 8.4, absent en 9.0 : la signature n'est pas garantie.
- CentOS Stream : `https://mirror.stream.centos.org/10-stream/BaseOS/x86_64/iso/`, images datées et `latest`, `.SHA256SUM` par fichier.
- Oracle Linux : page `https://yum.oracle.com/oracle-linux-isos.html`, vérification `https://linux.oracle.com/security/gpg/`, clés `https://yum.oracle.com/RPM-GPG-KEY-oracle-ol9`.
- openSUSE : pages `https://get.opensuse.org/leap/16.1/` ; Leap 16.x : dossier `offline/`, somme passée de `.sha256` à **`.sha512`** et `.sha512.asc` (retours d'utilisateurs, forum openSUSE 194640 et 194230) ; clé de signature signalée expirée.
- Linux Mint : `https://linuxmint.com/verify.php`, `sha256sum.txt` et `sha256sum.txt.gpg` à côté de l'ISO, empreinte confirmée ; dossier de LMDE non confirmé.
- Arch : `https://archlinux.org/releng/releases/` ; les anciennes versions y sont listées mais « not available » (plus de fichier chez Arch).
- Kali : `https://www.kali.org/docs/introduction/download-images-securely` ; **clé changée en 2025** : `827C8569F2518CC677FECA1AED65462EC8D5E4C5` (images 2025.1c et suivantes, hebdomadaires depuis 2025-W17), avant : `ED444FF07D8D0BF6`.
- Alpine : `https://alpinelinux.org/downloads/` (3.24.1 au 13/06/2026) ; `latest-releases.yaml` par architecture, `.sha256`, `.sha512` et `.asc` à côté de chaque fichier.
- Proxmox : `https://enterprise.proxmox.com/iso/` (9.2-1 courante, anciennes jusqu'à 3.4), `SHA256SUMS` unique et `SHA256SUMS.asc`, `.asc` par ISO ; clés `https://enterprise.proxmox.com/debian/` ; `https://archive.proxmox.com/iso/` identique. `download.proxmox.com` : nom de certificat faux signalé, à éviter.
- Raspberry Pi OS : `os_list_imagingutility_v4.json` (environ 212 Ko), décrit par `https://www.raspberrypi.com/news/how-to-add-your-own-images-to-imager/`.
- Pop!_OS : `https://system76.com/pop/download` (26.04 LTS courante) ; l'API `api.pop-os.org` n'est documentée nulle part officiellement (connue par quickget seulement).
- Manjaro : `.iso`, `.iso.sha512`, `.iso.sig` ; pages `https://wiki.manjaro.org/index.php/How-to_verify_GPG_key_of_official_.ISO_images` ; `file-info.json` n'est documenté que par quickget.
- Zorin : empreintes sur `https://help.zorin.com/docs/getting-started/check-the-integrity-of-your-copy-of-zorin-os/` ; un même nom de fichier a désigné plusieurs révisions (18 r2, r3).
- elementary : empreintes sur `https://elementary.io/docs/installation`, aucune liste lisible par un programme, adresse de téléchargement datée.
- SLES : `https://www.suse.com/download/sles` (compte requis pour l'image), vérification `https://www.suse.com/support/security/download-verification`.
- osinfo-db 20260710 (paquet Ubuntu, format XML, lu ici) donne, à jour, adresses officielles, dates de sortie et de fin : Fedora 41 → 44 (fin 2025-11-19, 2026-05-13, 2026-12-09, 2027-06-02), Alpine 3.16 → 3.24, NixOS, Rocky 9 (2032-05-31) et 10 (2035-05-31), Debian ; et les images disque (`qcow2`) de chaque distribution :
  AlmaLinux `https://repo.almalinux.org/almalinux/10/cloud/<arch>/images/`, Rocky `https://dl.rockylinux.org/pub/rocky/10/images/<arch>/`, CentOS `https://cloud.centos.org/centos/10-stream/<arch>/images/`, Debian `https://cloud.debian.org/images/cloud/trixie/latest/`,
  Fedora `…/releases/44/Cloud/<arch>/images/`, openSUSE `…/leap/16.0/appliances/`, Arch `https://geo.mirror.pkgbuild.com/images/latest/`. Fedora archivée : `https://archives.fedoraproject.org/pub/archive/fedora/linux/releases/41/…`. CentOS 7 et 8 : `https://vault.centos.org/7.9.2009/isos/x86_64/`.
  Debian d'essai : `https://cdimage.debian.org/cdimage/weekly-builds/<arch>/iso-cd/` et `https://cdimage.debian.org/images/weekly-live-builds/`.

## 6. Images quotidiennes et autres dossiers d'Ubuntu, relus le 23/12/2026 [E]
- Les quotidiennes sont dans `https://cdimage.ubuntu.com/<variante>/<nom de code>/daily-live/current/` (LTS et version en développement ; `tenacious` = 27.04). Les anciens chemins `<variante>/daily-live/current/` répondent 404.
  Serveur : aussi `ubuntu-server/<nom de code>/daily-preinstalled/current/` ; WSL : `ubuntu-wsl/<nom de code>/daily-live/current/` ; cloud : `https://cloud-images.ubuntu.com/<nom de code>/current/`.
- Cloud minimal : `https://cloud-images.ubuntu.com/minimal/releases/<nom de code>/release/`. Ubuntu Core : `https://cdimage.ubuntu.com/ubuntu-core/<16…26>/stable/current/`.
- Le texte placé au-dessus de la liste (« 256M of RAM ») peut être pris pour une taille : seules les lignes datées comptent.
- Sans empreinte chez l'éditeur : archives `netboot`, quelques bêtas, 23.10.1, 6.06, DVD de 8.04, 22.04.4 arm64 dans les archives.

## 7. Ce que NTLike a lu et reçu pour de vrai [E]
- Listes lues en entier par `ntlike download list` : Ubuntu (46 versions, 4.10 → 27.04), Ubuntu Core (6), douze variantes ; aucune erreur, taille et architecture partout.
- Fichiers reçus (0,77 Go) : `ubuntu-base-18.04.5-base-armhf.tar.gz` (cdimage), `ubuntu-24.10-beta-netboot-s390x.tar.gz` (old-releases, sans empreinte publiée), `ubuntu-26.04-minimal-cloudimg-amd64.img` et
  `ubuntu-16.04-server-cloudimg-powerpc-root.tar.xz` (cloud-images), `ubuntu-24.04.3-netboot-amd64.tar.gz` (releases, sans empreinte publiée). SHA-256 exact pour les trois qui en publient une.
- Reprise après Ctrl+C : à 76 Mo sur 107, puis SHA-256 exact ; à 64 Mo sur 88 pour le netboot. Après un arrêt brutal (`kill -9`) à 18 Mo : tout repart de zéro, car l'état n'est écrit que tous les 64 Mo.

## 8. Décisions
- Listes lues chez l'éditeur au moment du choix, jamais livrées : pages de dossier et fichiers d'empreintes, pas les `streams` d'Ubuntu (incomplets, ou 19 Mo pour le cloud).
- Signatures OpenPGP non vérifiées : .NET n'en lit pas, il faudrait une bibliothèque lourde ou `gpgv`. L'empreinte vient du site de l'éditeur, en https. Les clés du §2 restent utilisables si cela change.
- `If-Range` omis quand l'empreinte est connue (redirecteurs de miroirs, §3).
- RHEL, SLES, Zorin, elementary : page officielle seulement.

## 9. Non vérifié
Tout ce qui n'est ni Ubuntu ni NixOS : adresses, formes de listes et noms viennent d'osinfo-db 20260710, de quickemu 4.9.9 et de recherches web (§5). Le champ `source` de `downloads.json` le dit site par site.
