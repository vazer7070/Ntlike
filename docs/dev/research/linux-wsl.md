# WSL 2, moteur Linux de NTLike sous Windows : recherche et essais

Date : 2026-12-22. Marques : **[essai]** fait ici et vérifié ; **[doc]** documentation Microsoft (clone `MicrosoftDocs/wsl`, f44fcd3 du
2026-12-21, fichier cité) ; **[web n]** extrait de recherche, adresse au § 11 ; **[à essayer]** seulement vérifiable sous Windows :
`tests/EndToEnd/linux/Test-Wsl.ps1` y répond.

Rien de Windows ne tourne sur la machine d'essai. Tout ce qui concerne `wsl.exe` lui-même reste donc **[doc]**, **[web]** ou **[à essayer]** ;
tout ce qui se passe dans Linux (session, annulation, outils, chroot, couches) a été essayé sur un noyau 6.18 dans des espaces privés, et les scripts
PowerShell ont tourné sous PowerShell 7 contre un faux `wsl.exe` (`essai/wsl-simule`) : cela prouve les scripts, pas WSL.

## 1. Décisions proposées

1. **Exiger le paquet WSL** (Store, MSI ou `wsl --install`), pas la version livrée dans Windows : `wsl --version` doit répondre. L'ancienne
   version n'a ni `--version`, ni `WSL_UTF8`, ni noyau récent. Détection par le registre et CIM, jamais par les textes traduits.
2. **Une session par plan**, pilotée par l'entrée standard, et non un `wsl.exe` par étape. La session (`linux/ntlike-session`) garde un espace de
   montage et de processus privé : les montages d'une étape servent aux suivantes, et tout disparaît si elle s'arrête, même tuée **[essai]**.
3. **Rien de variable sur la ligne de commande** : toujours `wsl.exe -d NTLike -u root --exec /bin/bash /opt/ntlike/ntlike-session <id>`. Scripts,
   chemins et secrets passent par l'entrée standard, en octets comptés : aucune règle de guillemets, aucune trace dans la liste des processus.
4. **Annuler = fermer l'entrée standard** ; second canal `ntlike-arreter <id>` ; en dernier `wsl --terminate NTLike`. Ne pas compter sur la mort de
   `wsl.exe` : `wslhost.exe` reprend alors la vie du processus Linux **[web 1]**.
5. **Racine de la distribution : Ubuntu Base 26.04** (35 Mo) importée par `wsl --import`, puis outils installés par apt : 2 minutes, **478 Mo** ; la 24.04 marche aussi (30 Mo, 432 Mo)
   **[essai]**. L'image WSL d'Ubuntu (389 Mo) convient mais apporte 1,3 Go de choses inutiles ici (snapd, LLVM, Mesa, cloud-init, question de premier lancement).
6. **Même programme de session pour les trois hôtes** (WSL, Linux local, SSH) : seul le transport change. Client C# prêt : `csharp/LinuxSession.cs` **[essai]**.
7. **Repli : une machine Linux par SSH**, jamais WSL 1 (§ 8).

## 2. État de la machine

`Get-WslState.ps1` rend un objet ; il ne lit que le registre, CIM et les services. La décision est à part (`Resolve-WslState`, 18 cas vérifiés par
`essai/etats.ps1` **[essai]**) ; les lectures elles-mêmes : **[à essayer]**.

| Question | Où regarder | Source |
|---|---|---|
| Version de Windows | `Win32_OperatingSystem.BuildNumber`, `ProductType` (1 = poste) | |
| Paquet WSL | `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Lxss\MSI` : `Version`, `InstallLocation`, `ProductCode` ; sinon version de `%ProgramFiles%\WSL\wsl.exe` | [web 2], à confirmer |
| Plateforme de machine virtuelle | `Win32_OptionalFeature` `VirtualMachinePlatform` : `InstallState` 1 activée, 2 désactivée, 3 absente (sans droits d'administrateur) | |
| Virtualisation | `Win32_ComputerSystem.HypervisorPresent` ; s'il est faux, `Win32_Processor.VirtualizationFirmwareEnabled` (toujours faux quand un hyperviseur tourne) | |
| Redémarrage en attente | fonction activée mais pas d'hyperviseur ; clé `Component Based Servicing\RebootPending` | |
| Hyperviseur coupé au démarrage | `bcdedit /enum` : `hypervisorlaunchtype Off` (administrateur) | [doc] troubleshooting |
| Interdit par l'entreprise | `HKLM\SOFTWARE\Policies\WSL` : `AllowWSL`, `AllowInboxWSL`, `AllowWSL1`, `AllowDiskMount`, `AllowDebugShell`, `*UserSettingConfigurable`, conteneurs WSL | noms : [doc] intune ; chemin : [web 3], à confirmer |
| Services | `WSLService` (paquet), `LxssManager` (version livrée), `vmcompute`, `HvHost` | [doc] faq, wsl-plugins |
| Distributions | `HKCU\Software\Microsoft\Windows\CurrentVersion\Lxss\{guid}` : `DistributionName`, `BasePath`, `Version`, `VhdFileName` | [doc] |

- `wsl.exe` existe dans `System32` même sans le composant (build ≥ 19555) : sa présence ne prouve rien. Il n'existe qu'en 64 bits ; un
  programme 32 bits passe par `%SystemRoot%\Sysnative\wsl.exe`. **[doc]** release-notes, basic-commands
- `wsl --version` ne répond que pour le paquet ; l'ancienne version rend `Invalid command line option: --version`. **[doc]** systemd
- **Windows dans une machine virtuelle sans virtualisation imbriquée** : `HypervisorPresent` est vrai (c'est l'hyperviseur de l'hôte) et rien ne prévient ; seul le
  premier démarrage d'une distribution échoue (`0x80370102`). Le dire à ce moment-là, avec le modèle de la machine.
- **Encodage** : les messages de `wsl.exe` sont en UTF-16LE sans marque ; `WSL_UTF8=1` (et seulement `1`) donne de l'UTF-8 depuis 0.64.0 **[web 4]**.
  Définir la variable pour le seul processus lancé (la définir pour toute la machine casse d'autres programmes), et savoir lire les deux :
  un octet nul sur deux = UTF-16. La sortie des programmes Linux n'est pas transformée.
- **Codes de retour** : celui du programme Linux (0–255) est rendu tel quel ; les échecs de `wsl.exe` rendent en général `-1`
  (`4294967295`, `0xffffffff`) **[web 5]**. Un code 1 peut venir des deux : la session écrit donc une ligne `fin` avec le vrai code.
- Dans un message traduit, seul le code reste : `Wsl/Service/WSL_E_DISTRO_NOT_FOUND`, `Wsl/InstallDistro/…/HCS_E_…`, `0x…` ; `Get-WslErrorCode` l'extrait **[essai sur le faux]**.
- Un compte **SYSTEM** ou un service (session 0) n'a pas les distributions de l'utilisateur, et « Launching Windows Subsystem for Linux from session
  zero does not currently work » pour la version paquet **[doc]** store-release-notes ; confirmé par Canonical pour un agent de CI lancé en service **[web 6]**.
  NTLike lancé par SCCM ou une tâche SYSTEM ne peut donc pas construire une image Linux par WSL ; par SSH, si.

| Système | WSL 2 | Installation |
|---|---|---|
| Windows 10 22H2 (19045) | oui (build ≥ 19041) | `wsl --install`, paquet compris si Windows est à jour |
| Windows 11 | oui | idem |
| Server 2025 (26100), Core compris ; Server 2022 (20348) | oui | `wsl.exe --install` ([doc] install-on-server) |
| Server 2019 (17763) | non : WSL 1 seulement | paquet impossible ; passer par SSH |

Erreurs utiles **[doc]** troubleshooting et référence HCS : `0x80370102` (HCS_E_HYPERV_NOT_INSTALLED : plateforme ou virtualisation absente),
`0x80370114` (fonction absente), `0x8007019e` (composant WSL absent), `0x800704ec` (stratégie), `0x1bc` (noyau de l'ancienne version absent ; message tronqué
quand Windows n'est pas en anglais), `0x80040154` (installation abîmée), « no more endpoints available from the endpoint mapper » (service
SharedAccess désactivé). Les codes sont stables, les textes sont traduits : n'afficher que le code et notre explication.

## 3. Installer WSL

- En ligne : `wsl.exe --install --no-distribution` (administrateur) active la plateforme et installe le paquet. Un redémarrage est nécessaire si la
  fonction vient d'être activée ; le code de retour dans ce cas n'est documenté nulle part (2.6.1 a corrigé la détection du redémarrage **[web 7]**) :
  **constater l'état après coup** (§ 2). **[à essayer]**
- Hors ligne **[doc]** install : `dism.exe /online /enable-feature /featurename:VirtualMachinePlatform /all /norestart` (3010 = redémarrer), puis
  `msiexec /i wsl.<version>.x64.msi /qn /norestart`. Le paquet n'a besoin que de `VirtualMachinePlatform` ; `Microsoft-Windows-Subsystem-Linux` ne sert qu'à
  WSL 1 ([doc] faq). Le `.msi` vient des publications GitHub de `microsoft/WSL` : adresse et empreinte à relever (dépôt non autorisé ici).
- Mise à jour : `wsl --update` (`--web-download` sans le Store). Son effet sur une distribution en marche n'est pas documenté : ne jamais la lancer pendant un plan.
- WSL 3.1.0 (12/12/2026, encore marquée pré-version) corrige un défaut qui pouvait supprimer des fichiers étrangers **[web 8]** : à suivre
  avant de fixer une version minimale.

## 4. La distribution « NTLike »

### Racine [essai : tailles et empreintes des sites officiels]

| Image | Archive | Dépaquetée | SHA-256 |
|---|---|---|---|
| `https://cdimage.ubuntu.com/ubuntu-base/releases/24.04/release/ubuntu-base-24.04.5-base-amd64.tar.gz` | 30 028 293 o | 84 152 320 o (tar), 91 paquets | `e77b6f10c2590cef872b33ee9f635a0e3fd1f57fb074c0e52b5c7f56147a0c86` |
| `https://cdimage.ubuntu.com/ubuntu-base/releases/26.04/release/ubuntu-base-26.04.1-base-amd64.tar.gz` | 34 931 253 o | | `a496a960472ce474a59590b8987d3a1135d3cbef1991f3b1abe8cacfea8bf85a` |
| `https://releases.ubuntu.com/noble/ubuntu-24.04.5-wsl-amd64.wsl` | 388 975 696 o | 1 275 596 800 o (tar), 523 paquets | `bb415d824822c4b878125729af451a5d18fb13d1cf5cbed9a7393ad64ac6039e` |
| `https://releases.ubuntu.com/26.04/ubuntu-26.04.1-wsl-amd64.wsl` | 418 495 746 o | | `48d56724b5c8e60f24893e83e73bbb58c60b3ca22fba3da977075420acd54104` |

arm64 : `…-base-arm64.tar.gz` 24.04.5 `a91d5a93010193712d346d761372b7c9db6dfcf093893161c64ca107f05914f2`, 26.04.1
`5a1906794ced63a71a8119c3f211ef5f0bbe0a243001b4bbd41fdf80c5b219fd`. `SHA256SUMS` et `SHA256SUMS.gpg` sont publiés à côté.

Ubuntu Base contient déjà tout ce que la session demande (`bash`, `setpriv`, `unshare`, `flock`, `setsid`, `mount`, `losetup`, `pkill`, `tee`) et apt sans
certificats (dépôt en http, paquets signés) **[essai : liste de l'archive]** : la préparation elle-même passe donc par une session.

**Limite de l'essai** : le `tar` de la machine d'essai enregistre comme simples fichiers les liens qui sortent du dossier d'extraction (417 des
9 164 liens de l'image WSL, dont `/etc/alternatives/*`). Les images d'Ubuntu ont donc servi à l'inventaire (paquets, outils, réglages) ; la preuve dans
un chroot est faite sur des racines Ubuntu 24.04 et 26.04 équivalentes, construites ici par `debootstrap` depuis les paquets signés (`essai/modele.sh`). Sous Windows, c'est WSL qui
dépaquette l'archive : cette limite n'existe pas, mais l'importation d'Ubuntu Base elle-même reste **[à essayer]**.

**Licence** : la politique de Canonical permet de redistribuer une image Ubuntu **non modifiée** ; une image modifiée demande son accord ou le retrait des
marques **[web 9]** (texte actuel à relire). Donc : **télécharger au premier usage** depuis le site d'Ubuntu, préparer sur le poste, ne jamais livrer
notre distribution toute faite.

### Importer, réparer, retirer

- `wsl --import NTLike <dossier> <archive> --version 2` : accepte `.tar`, `.tar.gz`, `.tar.xz` ; démarre toujours en root ; ne lance pas la question de
  premier usage ; pas de raccourci. **[doc]** `wsl --install --from-file <f> --name --location` existe depuis 2.4.4 mais enregistre raccourci et profil
  Terminal et prépare la question : ne pas l'utiliser.
- `<dossier>` reçoit `ext4.vhdx` : NTFS local, non compressé, non chiffré. Les distributions appartiennent à **un utilisateur Windows** : le
  programme lancé par un autre compte (administrateur de secours) ne les voit pas.
- `/etc/wsl.conf` **[doc]** wsl-config, écrit par `linux/preparer-distribution.sh`, lu après `wsl --terminate` :
  `systemd=false` (démarrage plus court, aucun service), `[interop] enabled=false` et `appendWindowsPath=false` (aucun `.exe` lancé par un script d'image),
  `[automount] root=/mnt/` et `mountFsTab=false`, `[user] default=root`. `/etc/wsl-distribution.conf` : `[shortcut] enabled=false`, `[windowsterminal] enabled=false`.
- Mettre à jour = `Update-NtlikeDistribution.ps1`, qui relance `preparer-distribution.sh` (relançable ; 15 s sans rien de neuf **[essai]**) quand `/opt/ntlike/version` diffère ;
  réparer = retirer et réimporter.
- Retirer : `wsl --terminate NTLike`, `wsl --unregister NTLike` (efface le disque sans confirmation).
- Hors ligne : préparer sur un poste relié, `wsl --export NTLike ntlike.tar.gz --format tar.gz`, importer ailleurs.

### Outils

Installation complète par `Install-NtlikeDistribution.ps1` contre le faux `wsl.exe` **[essai]** : 26.04, 120 s, **478 Mo** ; 24.04, 70 à 118 s selon la charge, 295 paquets, `dpkg --audit` vide,
**432 Mo** (548 Mo avec tous les émulateurs : `path-exclude` de dpkg ne garde que ceux d'arm64, arm et riscv64). Versions de la 24.04 : xorriso 1.5.6, squashfs-tools 4.6.1, erofs-utils 1.7.1, dnf 4.14.0,
rpm 4.18.2, pacman 6.0.2, createrepo_c 0.17.3, qemu-img 8.2.2, osslsigncode 2.8, partclone 0.3.27, cryptsetup 2.7.0.

| Groupe de `GROUPES` | Paquets |
|---|---|
| base | ca-certificates curl gnupg xorriso isomd5sum squashfs-tools erofs-utils mtools dosfstools cpio gzip xz-utils zstd lz4 bzip2 pigz unzip 7zip jq file rsync attr acl libcap2-bin psmisc udev kmod openssl whois binutils initramfs-tools-core pv python3 python3-yaml iproute2 |
| deb | dpkg-dev apt-utils debootstrap |
| rpm | rpm createrepo-c dnf |
| arch | pacman-package-manager arch-install-scripts libarchive-tools |
| demarrage | grub-common grub-pc-bin grub-efi-amd64-bin isolinux syslinux-common syslinux-utils sbsigntool osslsigncode mokutil |
| disque | gdisk parted fdisk e2fsprogs xfsprogs btrfs-progs lvm2 cryptsetup-bin qemu-utils partclone |
| emulation | qemu-user-static (24.04) ou qemu-user (26.04) |

Présents dans l'image WSL 24.04 **[essai]** : squashfs-tools, gdisk, xz, gzip, curl, gpg, python3, rsync, util-linux, e2fsprogs, systemd, snapd. **Absents** : xorriso,
erofs-utils, mtools, dosfstools, parted, kpartx, qemu-img, cpio, lz4, zstd, bzip2, 7z, unzip, rpm, dnf, createrepo_c, pacman, debootstrap, xfsprogs, btrfs-progs,
cryptsetup, lvm2, grub-*, isolinux, sbsigntool, osslsigncode, initramfs-tools, jq, attr, acl, partclone.

Par groupe, à télécharger sur Ubuntu Base **[essai : calcul d'apt]** : dnf 33,3 Mo ; rpm + createrepo-c 29,8 Mo ; zypper 37,6 Mo ; pacman 18,3 Mo ; GRUB 13,6 Mo ; signature Secure Boot
2,2 Mo ; émulateurs 14,7 Mo ; debootstrap 0,5 Mo ; systemd-nspawn 11,8 Mo ; partclone 0,8 Mo ; ISO, couches, disques et .deb ensemble 28,4 Mo.

- **26.04 plutôt que 24.04** : squashfs-tools 4.7.5 (4.6.1), erofs-utils 1.9.1 (1.7.1), dnf 4.24 et dnf5 5.4 (dnf 4.14), rpm 6.0 (4.18), pacman 7.1 (6.0),
  qemu 10.2 (8.2), 3cpio (absent). `qemu-user-static` y est remplacé par `qemu-user` (statique aussi, `/usr/bin/qemu-aarch64` sans suffixe). Coreutils y sont réécrits en Rust : la session y passe quand même ses 34 contrôles, et l'essai complet ses 28 **[essai]**.
- **Pièges d'apt** **[essai]** : `apt-get --assume-no install X` **installe** X quand X n'entraîne aucun autre paquet (apt ne pose alors pas de question). Pour connaître la
  taille sans rien faire : `apt-get --print-uris -o Acquire::ForceHash=SHA256 install …` (adresse, nom, taille, SHA-256 de chaque `.deb`) ; `-o Dir=…` ne détourne pas
  `/usr/bin/dpkg` : ajouter `-o Dir::Bin::dpkg=/bin/false`. Ces adresses permettent aussi à NTLike de télécharger lui-même les `.deb` (mandataire
  d'entreprise, barre de progression) et de les donner à la distribution.

## 5. Exécuter : la session

`linux/ntlike-session <id>` lit des demandes sur son entrée et exécute des étapes. Protocole complet en tête du fichier ; en bref :

```
ntlike 1 <jeton>            travail <dossier>          secret <nom> <octets>⏎<octets bruts>
fichier <nom> <octets>⏎…    etape <nom> <octets>⏎…     annuler        fin
```
Réponses : `##ntlike:<jeton> pret | travail | attente | debut <nom> | reste <processus…> | fin <nom> <code> | erreur <texte> | adieu`. Une étape annonce son
avancement par `##ntlike progression <0-100>`. Elle démarre avec un environnement vide (`PATH HOME LANG LC_ALL TERM NTLIKE_FICHIERS NTLIKE_SECRETS NTLIKE_TRAVAIL`), `umask 022`, entrée vide.

`linux/essai-session.py`, 34 contrôles **[essai]** : même résultat en local, à travers SSH (`essai/essai-ssh.sh`), dans une autre session, et avec le dossier de travail sur une partition à part.

| Cas | Résultat |
|---|---|
| code de retour, accents, erreurs et sortie dans l'ordre | exacts |
| 200 Mo envoyés par l'entrée | identiques, 1,0 s en local, 1,9 s par SSH, SHA-256 compris |
| 1 000 000 de lignes de sortie | aucune perdue, 1,4 à 2,0 s (3,3 à 5,8 s machine chargée) |
| étape vide | 19 à 24 ms |
| `annuler` | le script range (`trap … EXIT`), code 130, 0,1 s ; la session et ses montages continuent |
| programme sourd à SIGTERM, enfant détaché | tués après le délai (10 s, `NTLIKE_DELAI_ARRET`) |
| entrée fermée, `ntlike-arreter` | session finie en 0,3 s : processus, montages, superposition, boucle : tout a disparu |
| `ntlike-session` ou `unshare` tué par SIGKILL | idem en 0,05 s ; une boucle posée par `losetup` peut rester : la session suivante la libère |
| deux sessions sur le même dossier | la seconde attend, annulable, puis passe |
| fausse ligne de fin écrite par un paquet | sans effet (jeton) |

Client C# (`csharp/LinuxSession.cs`, .NET 10, SSH.NET 2026.0.1 déjà employé par NTLike) **[essai]**, neuf contrôles réussis en local et neuf par SSH : 200 Mo en 0,6 à 1,5 s et 2,0 à 2,6 s, 1 000 000 de lignes en 0,5 à 1,3 s,
étape vide 21 à 42 ms, annulation 0,12 s, dossier libéré 0,4 s après une coupure. Liaison coupée : exception si `wsl.exe` est tué ; par SSH l'étape finit proprement avec le code 130.

À reprendre dans le code :
- La marque peut suivre une sortie **sans fin de ligne** : la chercher partout dans la ligne, pas seulement au début **[essai]**.
- `ProcessRunner` ferme l'entrée au démarrage et décode en page de codes OEM : la session a son propre lancement (tubes ouverts, UTF-8).
- Si la session ne répond pas `pret`, tout ce qui a été reçu vient de `wsl.exe` (UTF-16 possible).
- `Process.Kill(entireProcessTree: true)` : le `wsl.exe` de `System32` lance celui de `%ProgramFiles%\WSL` ; tuer seulement le premier laisse le second et
  `wslhost.exe` **[web 1]**.
- Dossier courant du processus : un disque local (`System32`), sinon `wsl.exe` avertit qu'il ne sait pas le traduire. `--cd` n'existe que depuis 21286.
- Windows PowerShell 5.1 écrit une marque d'ordre des octets sur l'entrée quand la console est en UTF-8 ; la session l'accepte **[essai]**.
- Le programme de session peut aussi être envoyé à chaque ouverture : rien à installer sur un serveur SSH, aucune version à comparer.
- `WSLENV` : inutile, l'environnement passe dans le script. `HTTP_PROXY` (que l'`autoProxy` de WSL définit) n'est pas transmis aux étapes : l'écrire dans le script si apt en a besoin.

**Défauts trouvés en faisant tourner l'ensemble [essai]**, corrigés dans les prototypes, à ne pas refaire :
- **Boucles oubliées** : une fois l'espace de montage disparu, le chemin rendu par `losetup -l` devient relatif au montage qui portait le fichier (`/var/tmp/ntlike/x.img` → `/tmp/ntlike/x.img` quand `/var` a sa partition).
  Une comparaison de chemins ne trouve plus rien et la boucle reste. Comparer périphérique et inode (`BACK-MAJ:MIN`, `BACK-INO`), et ne détacher qu'en tenant le verrou du dossier. L'essai
  précédent passait à tort : il comparait aussi des chemins. Les boucles des autres (snaps) sont laissées : 40 sur 40, 0,85 s pour ouvrir et fermer une session en leur présence.
- `umask 077` hérité par une étape : le dossier « upper » d'une superposition naît en 700, et **la racine de l'image refaite aussi** : système installé inutilisable pour tout autre
  compte que root ; `/etc/resolv.conf` illisible pour `_apt` (« Temporary failure resolving »). Toujours aussi `chmod --reference=bas haut; chown --reference=bas haut` avant de monter.
- `… | while read -r n; do [[ test ]] && action; done` sous `pipefail` : une dernière ligne qui ne passe pas le test fait échouer l'étape entière (`mksquashfs -percentage`
  finit par une ligne vide). Écrire `if`.
- Dossier de travail repris après un échec : l'ancien « upper » reste et les changements s'ajoutent. Vider `haut travail racine` au début.
- `du -x` sur une superposition ne compte presque rien (les fichiers du bas ont un autre numéro de périphérique).
- Les périphériques `dm-*` (LVM, LUKS) et `nbd` n'appartiennent à aucun espace : ils survivent à une session tuée. Leur donner un nom `ntlike-…` et les fermer au début de l'étape suivante **[non essayé]**.

Arrêt automatique : une distribution sans programme lancé par `wsl.exe` s'arrête après 15 s (`instanceIdleTimeout`), la machine virtuelle après 60 s
(`vmIdleTimeout`) **[doc]** wsl-config. Une session ouverte la maintient ; un service systemd, non. Entre deux `wsl.exe` séparés de plus de 15 s, montages et `/run`
sont perdus : c'est la raison principale de la session unique.

## 6. Fichiers

- `C:\Dossier\x` → `/mnt/c/Dossier/x` : calcul fait par le programme (`Get-LinuxPath`), la racine `/mnt/` étant fixée par notre `wsl.conf` ; `wslpath` n'est pas
  nécessaire. Espaces et accents passent (UTF-8) ; le chemin va dans le script entre apostrophes (`'` → `'\''`).
- Seuls les disques **fixes** sont montés d'office. Clé, disque ajouté, partage : `mount -t drvfs 'E:' <dossier>` ou `'\\srv\part'` **[doc]** filesystems, dans la session (le montage
  disparaît avec elle). Droits = ceux de l'utilisateur Windows. **[à essayer]**
- `/mnt/c` passe par 9P : lent surtout pour beaucoup de petits fichiers (boucle de 1 000 ouvertures/écritures : 0,05 s sur ext4, 1,5 à 13,5 s sur `/mnt/c`
  **[web 10]**). `virtiofs=true` est expérimental (`.wslconfig`, **[doc]**). Règle : l'ISO source reste sur Windows et `xorriso` la lit par `/mnt/c` ; tout le reste
  (couches dépaquetées, superposition, chroot) vit sur l'ext4 de la distribution ; le résultat est copié à la fin. Une racine dépaquetée sur `/mnt/c` perdrait
  propriétaires, droits et fichiers spéciaux.
- `Copy-LinuxFile.ps1` copie dans les deux sens : place libre contrôlée, avancement par `pv -n`, nom provisoire puis renommage, SHA-256 des deux côtés **[essai]** 256 Mo.
- Espace : le disque virtuel peut grandir jusqu'à 1 To et `df` annonce toujours 1 To : **contrôler l'espace libre côté Windows** avant et pendant. Il ne rétrécit
  pas seul. **Ne pas activer le disque creux** : `--set-sparse true` est refusé depuis 2.5.8 (« currently disabled due to potential data corruption ») et de retour comme
  expérimental dans 3.0.2 **[web 11]** ; la documentation refuse aussi un disque creux ([doc] troubleshooting). Vider le dossier de travail à la fin de chaque plan ; pour rendre la place, refaire la distribution (2 minutes) ou `Optimize-VHD`, distribution arrêtée.
- Mémoire et processeurs : `%UserProfile%\.wslconfig` vaut pour **toutes** les distributions (50 % de la mémoire, tous les processeurs par défaut) : ne jamais le modifier
  sans le demander. Limiter plutôt les outils : `mksquashfs -mem 1G -processors N`.

## 7. Noyau, couches, autre processeur

Version **[web 12]** : 5.15 jusqu'à WSL 2.3, 6.6 ensuite (6.6.36.3 dans 2.3.11, modules chargeables), 6.18 depuis avril 2026. squashfs est là depuis le build 18945
(noyau 4.19.55), btrfs depuis 5.10.81.1 **[doc]**. iso9660 : module avant 6.18.54.1, intégré ensuite. La configuration exacte n'a pas pu être lue (dépôt
`microsoft/WSL2-Linux-Kernel` non autorisé ici) : `linux/essai-noyau.sh` **essaie** 28 capacités une par une et répondra sur un vrai WSL.

- `losetup -P` peut ne pas créer les partitions (cas du noyau d'essai **[essai]**) : utiliser le décalage lu par `sfdisk -J`
  (`losetup -o <début×512> --sizelimit <taille×512>`), qui marche partout.
- L'ISO n'est jamais montée : `xorriso` la lit et l'écrit. `wsl --mount` : administrateur, disque entier, interdit par stratégie possible : inutile à NTLike.

**Ouvrir une couche, la modifier dans un chroot, la refermer** (`linux/essai-image.sh`, racine Ubuntu 24.04 de 87 Mo, 5 000 éléments, 2 paquets ajoutés, 1 retiré), par PowerShell, le faux `wsl.exe` et la
session **[essai]**. Dans les quatre cas : couche d'origine intacte ; contenus, propriétaires, droits, liens et capacités de fichiers (`ping`) identiques entre la racine modifiée et le résultat remonté.

| Variante | Ouvrir | Changer | Refermer | Résultat |
|---|---|---|---|---|
| superposition, squashfs zstd | 0 s | 6 à 10 s | 14 à 27 s | 31 Mo |
| superposition, squashfs xz | 1 s | 6 à 7 s | 17 à 51 s | 29 Mo |
| superposition, erofs lz4hc | 0 s | 6 à 8 s | 3 à 4 s | 48 Mo |
| extraction, sans boucle ni superposition, squashfs zstd | 1 à 2 s | 5 à 7 s | 13 à 28 s | 31 Mo |

(4 processeurs partagés avec d'autres essais : les écarts viennent de la charge.) `mkfs.erofs` 1.7.1 de la 24.04 n'écrit pas de zstd (« Cannot find a valid compressor zstd ») ; une image erofs zstd demande la 26.04.

**Image arm64 sur un PC x64** (`linux/essai-arm64.sh`, `qemu-user-static` 8.2.2 par binfmt_misc avec le drapeau `F` : l'émulateur n'a pas à être copié dans l'image) **[essai]** :

| Étape | amd64 | arm64 émulé |
|---|---|---|
| 85 paquets configurés | 20 s | 309 s |
| `apt update` et installation d'un paquet | 4 s | 143 s |
| fermeture (outil de l'hôte, sans émulation) | 49 s | 72 s |

Compter 15 à 35 fois plus lent pour ce qui s'exécute dans l'image, et rien pour ce que l'hôte fait lui-même (extraire, copier, compresser) : y mettre le plus possible.
Le registre binfmt_misc de WSL est **commun à toutes les distributions** : enregistrer sous un nom à nous (`ntlike-aarch64`), le retirer à la fin ; ou un registre privé dans un espace
d'utilisateur (noyau ≥ 6.7, `essai/prive-arm64.sh` **[essai]**).

## 8. Autres machines Linux

| Solution | Pour | Contre |
|---|---|---|
| **WSL 2** | aucun serveur, tout sur le poste | virtualisation, redémarrage possible, droits d'administrateur à l'installation, session d'un utilisateur ouverte |
| **Linux par SSH** (poste, serveur FOG) | marche avec Windows 10 ancien, Server 2019, compte SYSTEM, machine virtuelle sans virtualisation ; même programme de session | compte root ou sudo ; copie des ISO |
| Conteneurs WSL (`wslc`, paquet ≥ 2.9.3) | API .NET, mémoire réglée par session ; Microsoft la conseille aux applications ([doc] faq) | très récente, conteneur privilégié nécessaire et interdit par stratégie possible, chroot et boucles non essayés |
| Machine Hyper-V | isolée | 2 à 4 Go réservés, réseau à créer, Windows Pro ou Server, même exigence de virtualisation |
| Docker Desktop | connu | payant à partir de 250 salariés ou 10 M$ de chiffre d'affaires **[web 13]** ; repose sur WSL 2 : aucun gain |
| WSL 1 | pas de virtualisation | chroot et montages liés existent ([doc] release-notes), donc le cycle par extraction du § 7 est possible ; mais ni boucle, ni superposition, ni image de disque, et aucun espace de processus documenté : `ntlike-session` n'y démarrerait pas. À ne pas prendre en charge |

**SSH [essai]** (serveur OpenSSH privé, compte root par clé) :
- `ssh -T root@… /bin/bash …/ntlike-session <id>` : 34 contrôles sur 34 sans changer une ligne. Client tué → tout a disparu en 0,25 s.
- **Compte ordinaire** (`essai/essai-sudo.sh`) : `sudo -k -S -p '' -- /bin/bash …/ntlike-session <id>` ; envoyer d'abord le mot de passe et une fin de ligne, puis le protocole, sur la même entrée : 3 Mo d'octets
  quelconques intacts, mot de passe jamais sur une ligne de commande. Mauvais mot de passe : code 1, jamais de `pret`. `sudo -k -n true` dit d'avance si un mot de passe sera demandé (code 0 : non, `NOPASSWD`) ;
  envoyé pour rien, il serait pris pour la première ligne du protocole (code 64, sans être répété dans la sortie).
- **Arrêter = fermer l'entrée.** Le signal SSH (`SshCommand.CancelAsync`) est refusé par sshd à une session root : « session signalling requires privilege separation ».
- **Réseau coupé** (`essai/essai-coupure.sh`) : le serveur ne s'en aperçoit pas et l'étape **continue**. Une nouvelle connexion et `ntlike-arreter <id>` arrêtent tout en 0,7 s : garder l'identifiant de la session
  perdue et l'envoyer dès que la machine répond. Que `KeepAliveInterval` de SSH.NET signale vite la coupure : non essayé.
- Les variables d'environnement ne traversent pas SSH (`NTLIKE_DELAI_ARRET` se règle dans la commande).

## 10. Non essayé

- Tout Windows réel ; Windows 10, Server 2022 ; entreprise avec stratégies ; mandataire d'entreprise.
- Une distribution importée depuis l'archive d'Ubuntu Base elle-même ; l'émulation arm64 avec le qemu 10.2 de la 26.04.
- Conteneurs WSL ; `virtiofs` ; `Optimize-VHD` ; images de plus de quelques centaines de mégaoctets à travers WSL.
- SSH : serveur autre qu'OpenSSH 9.6, `requiretty` dans sudoers, délai de détection d'une coupure côté SSH.NET.

## 11. Adresses

1. wsl.dev/technical-documentation/wslhost.exe/, wsl.dev/technical-documentation/boot-process/ (arrêt par la fermeture de l'entrée : seulement des rapports d'utilisateurs)
2. deepwiki.com/microsoft/WSL/4.2-installation-and-deployment
3. deepwiki.com/microsoft/WSL/4.4-enterprise-policy-management ; learn.microsoft.com/en-us/windows/wsl/intune
4. github.com/microsoft/WSL/issues/4607
5. learn.microsoft.com/en-us/answers/questions/1827253/ ; learn.microsoft.com/windows/wsl/troubleshooting
6. canonical.com/blog/improved-testing-ubuntu-wsl
7. techcommunity.microsoft.com (fil sur `Wsl/WSL_E_INSTALL_COMPONENT_FAILED`, code DISM 14107)
8. borncity.com/news/wsl-3-1-0-microsoft-korrigiert-fehler-der-fremde-dateien-loeschen-konnte/
9. canonical.com/legal/intellectual-property-policy
10. github.com/microsoft/WSL/issues/9430
11. github.com/microsoft/WSL/issues/13075 ; xenospectrum.com/en/wsl302-vnuma-sparse-vhd-scope/ ; learn.microsoft.com/en-us/answers/a/1444303
12. phoronix.com/news/linux-6.18-lts-microsoft-wsl2 ; phoronix.com/news/WSL2-Linux-Kernel-Fence-Sharing (6.18.54.1) ; newreleases.io/project/github/microsoft/WSL2-Linux-Kernel (6.6.36.3, 6.18.20.1) ; boxofcables.dev/build-a-custom-wsl-2-kernel-in-2026/
13. docs.docker.com/subscription/desktop-license/ ; docker.com/pricing/faq
