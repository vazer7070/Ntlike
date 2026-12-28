# Catalogues Linux : ce qui peut être retiré, ajouté et réglé

Recherche du 2026-12-22. Marques : **[E]** essayé ici et vérifié ; **[D]** lu dans un document ou une source (indiqués), non essayé ;
**[N]** non essayé. Images réelles : `ubuntu-26.04.1-live-server-amd64.iso` (« serveur »), `ubuntu-24.04.5.1-desktop-amd64.iso` avec sa couche
française (« bureau »). Les scripts nommés sont ceux des essais et ne sont pas publiés ; ce qui en reste est dans `src/Ntlike.Core/Templates/Linux/`.

## 1. Inventaire des paquets

`python3 -I inventaire-paquets.py RACINE [--indente] [--langue fr] [--duree]` (root : `state.json` de snapd est en 0600). N'écrit rien dans l'image.

| | serveur 26.04.1 | bureau 24.04.5.1 (fr) |
|---|---|---|
| paquets | 709 | 1596 |
| durée (disque froid / chaud) | 0,54 / 0,16 s | 1,49 / 0,43 s |
| JSON (gzip) | 183 Ko (37) | 488 Ko (92) |
| somme des tailles installées | 2 490 Mo | 3 280 Mo |
| demandés (non automatiques) | 16 | 42 |
| snaps | 3 (124 Mo) | 11 (1,8 Go) |
| noyaux dans la couche | 7.0.0-30-generic (189 Mo) | **aucun** (installé par l'installateur) |
| applications avec nom français | 0 | 121 |

**[E]** pour dpkg ; **[E]** pour rpm sur une racine Azure Linux 3.0 de 104 paquets (dépôt packages.microsoft.com, signatures vérifiées) : 0,30 à 0,61 s, 25 Ko, même
sortie avec le `rpm` de l'image ou celui de la machine. pacman : écrit d'après le format de `/var/lib/pacman/local`, **[N]**.

- dpkg est lu directement (`/var/lib/dpkg/status`, `/var/lib/apt/extended_states`, `info/*.list`) : 10 fois plus rapide que `dpkg-query` + `apt-mark` et possible sans
  exécuter de programme de l'image. rpm : programme `rpm` de l'image, sinon `rpm --root` de la machine (base sqlite, ndb ou bdb). pacman : `/var/lib/pacman/local`.
- **Piège rpm [E]** : le `rpm` et le `dnf` d'Ubuntu ou de Debian rangent la base dans `~/.rpmdb` (`/usr/lib/rpm/macros` : `%_dbpath %(bash -c 'echo ~/.rpmdb')`). `dnf --installroot` lancé depuis
  la distribution WSL « NTLike » écrit donc `/root/.rpmdb` **dans l'image**, et le système installé croit n'avoir aucun paquet. Remède essayé : une ligne `%_dbpath /var/lib/rpm` dans
  `~/.rpmmacros` (ou `/etc/rpm/macros.ntlike`) de la distribution NTLike ; `--dbpath` à chaque appel de `rpm --root`. Préférer le `rpm`/`dnf` de l'image, dans un chroot.
- Avec Python 3.13 en tête du `PATH`, le `dnf` d'Ubuntu échoue (`libdnf` compilé pour 3.12) : l'appeler par `/usr/bin/python3.12 /usr/bin/dnf`. **[E]**
- `depends`, `recommends`, `suggests` : **une liste par dépendance, contenant les paquets installés qui la satisfont**. C'est ce qui permet de calculer l'effet d'un
  retrait sans l'image (§ 2) ; « qui dépend de lui » se déduit en inversant ces listes, il n'est pas écrit.
- Les valeurs vides, fausses ou nulles ne sont pas écrites.
- Noms français des applications : le `.desktop` d'Ubuntu ne contient pas les traductions ; elles sont dans `/usr/share/locale-langpack/fr/LC_MESSAGES/<domaine>.mo`,
  domaine donné par `X-Ubuntu-Gettext-Domain`. **[E]**

## 2. Effet d'un retrait, calculé sans apt

`effet-retrait.py INVENTAIRE.json MOTIF…` → `{asked, dependents, unused, size}` : algorithme à écrire en C# pour l'aperçu immédiat. Comparé à `apt-get -s purge` et
`apt-get -s --autoremove purge` : serveur 643 paquets sur 643 auxquels apt répond, bureau 763 sur 763 : **0 écart**. **[E]**

rpm **[E]** : même calcul comparé à `dnf remove` (dnf 4) pour chacun des 104 paquets, avec et sans `clean_requirements_on_remove` : **0 écart**, à une condition : une exigence des seuls scripts
d'installation (`%{REQUIREFLAGS:deptype}` = `pre`, `post`, `pretrans`, `posttrans`) ne fait pas partir le paquet, mais retient encore ce qu'elle nomme ; l'inventaire la range donc dans `recommends`.

Règles exactes d'apt (sources 3.2.0, `depcache.cc`, `algorithms.cc`), vérifiées par la comparaison :
1. un paquet part quand une de ses dépendances `Depends`/`Pre-Depends` n'a plus aucun fournisseur installé ;
2. « inutiles » (`--autoremove`) = ce qui n'est plus atteint, par `Depends` + `Recommends` + `Suggests`, depuis les racines : demandés (`apt-mark showmanual`), `Essential`,
   `Protected`, `Priority: required`, retenus (`hold`), `APT::NeverAutoRemove`, paquets de noyau `^(linux-.*|.*-modules|.*-kernel)-<version d'un noyau installé>$` ;
3. un **méta-paquet** (section `metapackages` ou `tasks`) qui part **par conséquence** rend « demandées » toutes ses dépendances directes : elles restent. S'il est **nommé** dans
   la commande, elles partent toutes si rien d'autre ne les tient.

Pièges mesurés (bureau 24.04) **[E]** :

| Commande (`apt-get --autoremove purge …`) | paquets retirés |
|---|---|
| `gnome-terminal` | 22 |
| `--no-install-recommends … gnome-terminal` | **189** (les recommandations ne tiennent plus rien) |
| `ubuntu-desktop-minimal` | 2 |
| `ubuntu-desktop ubuntu-desktop-minimal` | **231** |

→ ne jamais mettre `--no-install-recommends` ni `APT::Install-Recommends=false` sur une commande de retrait ; ne jamais ajouter les méta-paquets aux motifs d'un groupe.

### Retirer pour de vrai : dpkg sur la liste exacte, pas apt

`apt-get purge` ne fait pas toujours ce que l'aperçu montre **[E]** :
- il **installe un remplaçant** pour garder un méta-paquet : `purge telnet inetutils-telnet ftp tnftp` installe `ftp-ssl` pour ne pas perdre `ubuntu-standard` ;
- il **refuse** de répondre pour des paquets de base, même avec `--allow-remove-essential` (`libc6`, `libpam0g`, `libsystemd0`, `systemd`… : 66 noms sur 709 au serveur, 35 sur 798 essayés au bureau) :
  « Unable to satisfy dependencies », « pkgProblemResolver::Resolve generated breaks » ;
- lui cacher les listes (`Dir::State::lists` vide) pour l'empêcher d'installer fait échouer apt 3 (« Solver timed out », code 100).

Marche à suivre essayée (`essais/retirer-exact.sh`) : calculer la liste (demandés + dépendants + inutiles), puis

```sh
dpkg --purge --force-remove-essential --force-remove-protected PAQUET…   # toute la liste en une commande : dpkg trouve l'ordre
apt-get -s autoremove     # avant et après : ce qui est devenu « inutile » en plus (dépendances d'un méta-paquet parti)
apt-mark manual …         # … est marqué comme demandé, sinon le prochain autoremove de l'utilisateur l'emporterait
```

Un script du paquet peut refuser ou échouer (`prerm`, `postrm`) : il reste alors à moitié retiré. `retirer-exact.sh` fait un **second passage** : les scripts de ce qui reste sont mis de côté
(`/var/lib/dpkg/info/PAQUET.{prerm,postrm}` → `/var/lib/ntlike/scripts/`), puis la même commande `dpkg`. Essais sur les paquets de base au § 9.

`telnet` et `ftp` : 3 s, exactement les 5 paquets prévus, 37 gardés par `apt-mark manual`. `snapd` et 3 méta-paquets : 25 s, exactement les 4 prévus, 195 gardés. Après chaque retrait :
`dpkg --audit` vide, `apt-get check` correct. Résultats par groupe au § 9.

Avant de refermer l'image : une commande `apt` quelconque y laisse `pkgcache.bin` et `srcpkgcache.bin` dans `/var/cache/apt` (114 Mo, davantage que ce que rendent la plupart des groupes), `apt-get update` 171 Mo de listes
(main, universe, restricted, multiverse de 26.04). `apt-get clean` efface les premiers, pas les listes : vider aussi `/var/lib/apt/lists`. **[E]**

**Un paquet essentiel n'a pas de dépendants visibles** : la règle Debian dispense les paquets de déclarer une dépendance envers un `Essential` (`dash` : 0 dépendant, `util-linux` : 0, `login` : 1).
L'aperçu paraît donc anodin ; l'avertissement doit venir du champ `essential` de l'inventaire et de `packages.json`, pas du calcul.

## 3. Groupes à retirer — `groups.json`, tableau `remove`

61 groupes en 9 catégories, motifs pour 4 familles (Debian 60 groupes, Fedora et RHEL 56, openSUSE 55, Arch 53) : `*` seulement, `{l}` = code de langue (tout sauf celles gardées). Un groupe sans paquet
correspondant dans l'image est masqué. Mesurés sur les deux images réelles et sur 22 images Ubuntu 24.04 et 26.04 reconstituées depuis leurs `.manifest` publics (toutes les variantes) :
10,6 s pour 55 groupes × 24 images. Fedora, openSUSE et Arch : noms des documents et de mémoire, **[N]** ; seuls ceux présents dans Azure Linux 3 ont été vus.

| Groupe (bureau 24.04) | paquets | Mo | | Groupe (serveur 26.04) | paquets | Mo |
|---|---|---|---|---|---|---|
| Snap et tous les snaps | 4 | 134 + 1821 de snaps | | Diagnostic et vidage du noyau | 48 | 474 |
| LibreOffice | 72 | 497 | | En-têtes du noyau | 18 | 282 |
| Navigateur Web | 1 | 0,1 + 274 de snaps | | Snap et tous les snaps | 2 | 147 + 124 de snaps |
| Messagerie | 2 | 0,1 + 232 de snaps | | Mise à jour du BIOS et des micrologiciels | 50 | 50,6 |
| Polices chinoises, japonaises, arabes, indiennes… | 2 | 101 | | Vim complet | 4 | 44,2 |
| Saisie du chinois, du japonais et du coréen | 12 | 74,6 | | cloud-init | 22 | 42,4 |
| Accessibilité | 30 | 68,9 | | Outils de développement | 4 | 28,4 |
| Aide du bureau | 12 | 61,1 | | Landscape | 13 | 17,1 |
| Impression | 57 | 60,1 | | RAID et LVM | 9 | 12,4 |
| cloud-init | 17 | 37,3 | | Modem et clé 3G, 4G ou 5G | 8 | 10,9 |
| Mise à jour du BIOS et des micrologiciels | 12 | 16,4 + 17 de snaps | | Disques iSCSI et multi-chemins | 12 | 7,0 |
| Rapports d'erreurs et statistiques | 17 | 32,6 | | Pages de manuel | 2 | 5,9 |
| Test de la mémoire au démarrage | 5 | 26,3 | | Outils de machine virtuelle | 6 | 4,7 |
| Lecteurs audio et vidéo | 23 | 12,9 | | Autres langues | 1 | 4,2 |
| Modem et clé 3G, 4G ou 5G | 8 | 10,3 | | Ubuntu Pro | 9 | 4,0 |
| Photos et dessin | 3 | 9,7 | | Rapports d'erreurs et statistiques | 8 | 1,6 |
| Connexion à un domaine (SSSD) | 26 | 9,5 | | telnet et ftp | 5 | 0,6 |
| Ubuntu Pro | 22 | 8,1 | | Mises à jour automatiques | 1 | 0,5 |
| Visite guidée et configuration initiale | 2 | 7,7 | | Thunderbolt | 1 | 0,5 |
| Découverte des appareils du réseau | 5 | 7,0 | | LXD | 3 | 0,1 |
| Outils système graphiques | 6 | 6,7 | |  | |  |
| Bluetooth | 4 | 5,4 | |  | |  |

- Snap : la place est dans les snaps, pas dans les paquets (`snaps`, tailles dans l'inventaire) : 1,8 Go au bureau, 124 Mo au serveur. Retirer `snapd` doit aussi effacer `/var/lib/snapd` (semences comprises),
  `/var/cache/snapd`, `/var/snap`, `/snap` (`files`), et proposer de bloquer son retour (réglage `snap.block`).
- `drags` : paquets importants que le groupe entraîne sur au moins une image (`ubuntu-pro` → `software-properties-gtk`, `update-manager` et 9 paquets au bureau ; `development` → `ubuntu-server`). À montrer avant d'accepter.
- `exclude`/`include` : fichiers à ne pas installer quand il n'y a pas de paquet à retirer (micrologiciels d'Ubuntu, tous dans `linux-firmware`, documentation, langues) : `path-exclude=`/`path-include=` de
  `/etc/dpkg/dpkg.cfg.d/`, `%_install_langs` et `tsflags=nodocs` pour rpm, `NoExtract` pour pacman. Ubuntu 26.04 coupe `linux-firmware` en paquets par fabricant.
- Pièges : `gamemode` et `libgamemode0` tenus par `ubuntu-desktop` ; `ipp-usb` appartient à l'impression **et** à la découverte du réseau ; `gcc-*-base` à garder (`keep`), sinon `libc6` part.

## 4. Groupes à ajouter — tableau `add`

62 groupes : 7 bureaux (paquets courts et complets : `full`), rôles de serveur, administration, codecs, invités de machine virtuelle, développement, matériel. `services` : unités à activer (Fedora, RHEL et
openSUSE n'activent que ce que leurs préréglages nomment ; Debian et Ubuntu activent tout). Noms Ubuntu vérifiés dans les index 24.04 et 26.04 **[E]** ; Fedora, RHEL, openSUSE et Arch **[N]** sauf Azure Linux.
`simulated` : `apt-get -s install` sur les deux images (nouveaux paquets, Mo à télécharger, Mo installés) :

| Groupe | serveur 26.04 | bureau 24.04 | | Groupe | serveur 26.04 | bureau 24.04 |
|---|---|---|---|---|---|---|
| GNOME | 847 / 614 / 2047 | présent | | Web Nginx | 2 / 0,7 / 1,9 | 2 / 0,6 / 1,6 |
| KDE Plasma | 1012 / 734 / 2611 | 593 / 442 / 1270 | | Base PostgreSQL | 13 / 18,5 / 52,7 | 11 / 43,7 / 175 |
| Xfce | 244 / 95,6 / 390 | 89 / 81,8 / 195 | | Ansible | 14 / 22,4 / 245 | 19 / 22,0 / 330 |
| Cinnamon | 699 / 442 / 1512 | 189 / 159 / 363 | | Codecs audio et vidéo | 335 / 240 / 885 | 134 / 144 / 293 |
| MATE | 450 / 426 / 1680 | 210 / 268 / 806 | | Polices Microsoft (Arial, Times…) | 8 / 2,6 / 6,5 | 3 / 0,1 / 0,3 |
| LXQt | 634 / 413 / 1509 | 339 / 297 / 846 | | Outils de compilation | 61 / 104 / 328 | 62 / 110 / 301 |
| Budgie | 793 / 473 / 1732 | 130 / 99,0 / 202 | | SDK .NET | 13 / 164 / 625 | 10 / 164 / 624 |
| Docker | 10 / 106 / 419 | 11 / 110 / 440 | | Java (JDK) | 129 / 253 / 814 | 24 / 137 / 317 |
| Podman | 31 / 89,4 / 291 | 16 / 33,5 / 131 | | Node.js | 507 / 82,6 / 373 | 444 / 128 / 427 |
| Hyperviseur KVM | 111 / 58,3 / 223 | 78 / 87,2 / 214 | | Python | 56 / 36,3 / 99,6 | 67 / 112 / 271 |
| Administration par navigateur (Cockpit) | 26 / 13,2 / 27,5 | 8 / 7,1 / 9,0 | | Flatpak | 54 / 18,7 / 66,8 | 2 / 1,7 / 6,5 |

- Bureaux par famille : Ubuntu `ubuntu-desktop-minimal`, `kde-plasma-desktop`, `xfce4`… ; Debian `gnome-core`, `task-*-desktop` ; Fedora `dnf install @kde-desktop` (groupes de `comps.xml`) ; RHEL n'a que
  GNOME (`@graphical-server-environment`, `@workstation-product-environment`), KDE par EPEL ; openSUSE `patterns-*` ; Arch groupes `gnome`, `plasma`. Ajouter l'écran de connexion à part (`sddm`, `lightdm`) : quand deux
  sont installés, debconf en choisit un (`shared/default-x-display-manager`) et écrit `/etc/X11/default-display-manager` **[D]**.
- Simuler dans une racine **neuve** : dans une racine déjà modifiée, 2 mesures sur 152 étaient fausses.
- Codecs : greffons GStreamer et `ffmpeg` ; `ubuntu-restricted-extras` y ajoute les polices Microsoft (`ttf-mscorefonts-installer` télécharge au moment de l'installation et demande une licence debconf :
  `msttcorefonts/accepted-mscorefonts-eula`) ; Fedora par RPM Fusion ; openSUSE par Packman.

## 5. Logiciels courants — `software.json`

75 logiciels, 29 dépôts d'éditeurs. Pour chacun : `packages` par famille, `repository` + `repositoryPackages`, `flatpak`, `snap`, `download` (adresse fixe), `ubuntuVersions` (versions lues dans les index).
`status` d'un dépôt : `tested` (index et signature lus ici) : les 4 de Microsoft ; `documented` (page officielle de l'éditeur) ; `recalled` (adresse connue, non confirmée par l'éditeur) : Google Chrome, TeamViewer, GitHub CLI.
Empreintes de clés présentes seulement si vérifiées ou écrites par l'éditeur ; les autres se montrent à l'ajout et se fixent alors. **Hors Microsoft, ni adresse ni clé n'a pu être téléchargée ici** : `unconfirmed` nomme les champs
que la page de l'éditeur ne donnait pas mot pour mot (1Password, Brave, MariaDB, Mozilla rpm, NodeSource, ONLYOFFICE, VirtualBox, Wazuh). Lire une fois chaque index et chaque clé avant de livrer ces données.

- **Microsoft a deux clés [E]** : `keys/microsoft.asc` (`BC52 8686 B50D 79E3 39D3 721C EB3E 94AD BE12 29CF`, RSA 2048, 2015) signe Edge, VS Code, Azure CLI, Ubuntu 24.04, Debian 12, RHEL 9 ;
  `keys/microsoft-2025.asc` (`AA86 F75E 427A 19DD 3334 6403 EE4D 7792 F748 182B`, RSA 4096, 2023) signe Ubuntu 26.04, Debian 13, RHEL 10, Fedora 43, openSUSE 16. Avec la mauvaise, `apt-get update` rend 100
  (sur 24.04, 0 et un simple avertissement si un index valide était déjà là : ajouter `--error-on=any`). **Les deux clés mises bout à bout dans un seul `.asc`** marchent avec apt 2.8.3 et 3.2.0. Les `config.repo`
  que Microsoft publie pour rpm ont `gpgcheck=0` et `repo_gpgcheck=0` : écrire le fichier soi-même avec `gpgcheck=1`.
- **Le paquet de l'éditeur ajoute son propre dépôt, et peut bloquer apt pour toute la machine [E]** : `microsoft-edge-stable` écrit `/etc/apt/sources.list.d/microsoft-edge.sources` (`repos/edge-stable`, clé
  `/usr/share/keyrings/microsoft-edge.gpg`). Si NTLike a déclaré la même adresse avec une autre clé, `apt-get update` rend ensuite **100** : « Conflicting values set for option Signed-By … The list of sources could not be
  read ». Remède essayé : un `/etc/default/microsoft-edge` vide **avant** l'installation, le paquet n'ajoute plus rien ; Chrome a le même mécanisme (`/etc/default/google-chrome`, **[D]** Google). Champ `addedByPackage`.
  VS Code (`code` 1.151, scripts réels essayés dans un paquet vide) : écrit `vscode.sources` et sa clé, sauf si un fichier `.list` ou `.sources` nomme déjà `https://packages.microsoft.com/repos/code` ; rien du tout avec
  `echo "code code/add-microsoft-repo boolean false" | debconf-set-selections` avant l'installation (champ `debconf`). Dans tous les cas, finir la construction par `apt-get update --error-on=any` et montrer l'échec.
- Durées réelles dans un chroot, téléchargement compris : `code` 50 s (251 Mo), `microsoft-edge-stable` 33 à 63 s. **[E]**
- `dotnet-sdk-10.0` : dans Ubuntu, Fedora et RHEL, **absent** des dépôts Microsoft pour Ubuntu, présent pour Debian 13. PowerShell et Defender (`mdatp`) : Ubuntu 24.04, 26.04 et Debian 13 ; `intune-portal` : Ubuntu 24.04 et 26.04 seulement, parmi les index lus. **[E]**
- Firefox, Chromium et Thunderbird d'Ubuntu n'installent que le snap (version `1:1snap1`, plus haute que la vraie) : sans snap, dépôt de Mozilla avec `Pin-Priority: 1000` (`/etc/apt/preferences.d`) **[D]** support.mozilla.org.
- Clés renouvelées en 2026 : Grafana (`gpg-full.key`), GitHub CLI (avril), HashiCorp (septembre), Mozilla rpm (août) ; Spotify change souvent : télécharger la clé à chaque construction, comparer à l'empreinte connue, prévenir si elle change.
- Écrire les dépôts apt en deb822 (`/etc/apt/sources.list.d/NOM.sources`, clé en `Signed-By: /etc/apt/keyrings/NOM.asc`, 0644, lisible par `_apt`) : un `.asc` ASCII est accepté tel quel, sans `gpg --dearmor`.
- Flatpak : `flatpak remote-add --if-not-exists flathub https://dl.flathub.org/repo/flathub.flatpakrepo` ; installation dans une image : sur le système en marche ou dans un chroot avec `--system`, `/proc` monté **[N]** (`dl.flathub.org`
  non permis ici). 8 identifiants confirmés par flathub.org (`flatpakSeen`), les autres de mémoire.
- Applications de la distribution : `applications-distribution.py` lit les métadonnées AppStream (`dep11`, `Components-amd64.yml.gz`) du dépôt : 2 186 applications pour 24.04 avec nom, description, catégories, icône : c'est la liste
  « tous les logiciels » de la page, comme le catalogue du bureau Windows, sans rien écrire à la main.

## 6. Réglages — `settings.json`

299 réglages, 741 opérations, 24 catégories. Risque : 205 sans risque, 84 à vérifier, 9 risqués, 1 dangereux. 76 ont une valeur à saisir, 12 sont recommandés (télémétrie, publicités). 200 ne dépendent d'aucun
bureau ; GNOME 109, Cinnamon 55, MATE 37, KDE 28, Budgie 27, Xfce 27, LXQt 1.

### Opérations (ensemble fermé)

| `op` | champs | écrit | relu par |
|---|---|---|---|
| `dconf` (241) | `schema path key value` (GVariant) `append lock db` | `/etc/dconf/db/local.d/90-ntlike`, verrou dans `…/locks/` ; `db: greeter` = écran de connexion | `gsettings get`, `gsettings writable` |
| `ini` (106) | `file section key value` | fichier `.ini`, `.conf`, KDE dans `/etc/xdg` | `systemd-analyze cat-config`, `NetworkManager --print-config`, `kreadconfig5/6` |
| `keyValue` (94) | `file key value format` (`plain shell spaced space colon apt`) | une ligne, commentaire d'origine gardé | `sshd -T`, `apt-config dump`, shell |
| `sysctl` (57) | `key value` | `/etc/sysctl.d/zz-ntlike.conf` | `systemd-analyze cat-config sysctl.d` |
| `unit` (57) | `name state scope` (`enabled disabled masked`) | `systemctl --root=/`, `--global` pour les sessions | `systemctl is-enabled` |
| `file` (43) | `path content mode` | fichier entier | contenu et droits |
| `json` (41) | `file pointer value` | stratégies Firefox, Chrome, Edge, Docker | analyse |
| `xfconf` (28) | `channel property type value` | `/etc/xdg/xfce4/xfconf/xfce-perchannel-xml/CANAL.xml` | `xfconf-query` |
| `kernelArgument` (23) | `add` ou `remove` | `/etc/default/grub.d/zz-ntlike.cfg` (Debian, Ubuntu), `/etc/default/grub` ailleurs | GRUB (variables finales) |
| `grub` (13), `package` (18), `mode` (5), `link` (5), `remove` | | | |
| `command` (10) | `run files undo stage` | commande du système quand il n'y a pas de fichier stable (`pam-auth-update`, `authselect`, `ufw`, `update-crypto-policies`) | contrôle propre |

Conditions, par opération : `families` (`debian` = Debian et dérivés, `ubuntu`, `fedora`, `rhel`, `suse`, `arch`), `desktops`, `exists`, `missing` (chemins). **Aucune condition de version** : une opération dont la cible n'est pas
dans l'image (clé absente des schémas, unité inconnue) est ignorée ; un réglage dont plus rien ne s'applique est masqué. C'est ce qui l'a rendu valable sur 24.04 et 26.04 sans double saisie. `stage: firstBoot` : à faire au
premier démarrage (snap).

### Ordre de priorité, mesuré

- `/etc/sysctl.d` : dernier nom par ordre alphabétique, tous dossiers confondus → `zz-ntlike.conf` passe après les fichiers d'Ubuntu (`10-*`, `99-*`). **sshd fait l'inverse** : première valeur lue → `/etc/ssh/sshd_config.d/00-ntlike.conf`
  (le `50-cloud-init.conf` écrit par l'installateur d'Ubuntu serait sinon plus fort **[D]**).
- `sudoers.d` : un nom avec un point est ignoré. `sudo-rs` de 26.04 refuse `Defaults logfile` (« unknown setting ») : réglage masqué si `/usr/lib/cargo/bin/sudo` existe.
- GNOME : un fichier `*.gschema.override` **perd** contre ceux d'Ubuntu qui visent le bureau (`[schema:ubuntu]`), quel que soit son nom. La base dconf du système gagne partout, l'utilisateur garde la main, un verrou l'impose :
  `/etc/dconf/profile/user` = `user-db:user` + `system-db:local`, `dconf update` à la fin. Il faut `dconf-cli` (absent du serveur).
- GDM : Debian et Ubuntu lisent `/usr/share/gdm/dconf/*` (recompilé à chaque démarrage par `generate-config`) ; Fedora et RHEL `/etc/dconf/db/gdm.d` **[D]**. GDM 50 (26.04) n'a plus `WaylandEnable`.
- GRUB : le bureau 24.04 n'a pas `/etc/default/grub` (écrit par l'installateur) ; un fichier dans `/etc/default/grub.d/` survit à cela. Retirer un argument demande une fonction dans ce fichier (`ntlike_sans`), l'installateur
  réécrivant `GRUB_CMDLINE_LINUX_DEFAULT`.
- 26.04 : `/etc/default/locale` est un lien vers `../locale.conf` : écrire dans la cible, ne pas remplacer le lien.
- KDE : `powerdevilrc` et `AC][Display` sont de Plasma 6 (6.7.5 lu) ; Plasma 5.27 lit un autre fichier. Clés vérifiées dans les `kcfg` des paquets et sources ; 7 clés sans `kcfg` (`NightColor/Active`, `NumLock`…) **[D]**.
- Xfce : l'action du couvercle se règle par `logind-handle-lid-switch` : dans la 4.20 la valeur 0 de `lid-action-on-*` éteint l'écran, « rien » vaut 4.

### Images sans système de fichiers (installateur Debian, Anaconda)

Le générateur lit l'image pour quatre choses : conditions `exists`/`missing` et familles, unités et schémas présents, fusion des fichiers JSON et XML existants, liste exacte des paquets à retirer. Quand il n'y a qu'un fichier de réponses
et une charge à exécuter dans le système fraîchement installé, tout cela doit se décider sur la cible **[N]** : conditions écrites en bash dans la charge (`[ -e … ]`, `/etc/os-release`), fichiers JSON et XML de NTLike écrits entiers
quand la cible n'en a pas, liste des paquets calculée par `effet-retrait.py` si Python est là, sinon lue dans `apt-get -s purge` avant l'appel à `dpkg`. `reglages.sh` n'a pas besoin d'autre chose que bash, coreutils, awk et systemctl.

### Pose et annulation

`poser-reglages.py RACINE id[=valeur]…` (générateur de référence, à refaire en C#) → script bash sur `reglages.sh` (152 lignes, sans dépendance). Avant toute écriture, l'original est copié dans `/var/lib/ntlike/origine/` ;
`restaurer` remet tout. **Annuler un réglage parmi d'autres = tout remettre, puis reposer la liste restante** : une annulation clé par clé est impossible quand deux réglages touchent le même fichier. Rien n'est supprimé : les
fichiers créés sont déplacés dans `/var/lib/ntlike/ecarte/N/`.

Contradictions (`cibles()` de `poser-reglages.py`) : même cible et valeur différente ; fichier entier contre une clé de ce fichier ; unité contre fichier du même nom dans `/etc/systemd/system`. 17 paires dans le catalogue.

**[E]** Résultats (chaque réglage seul, relu, annulé, `/etc` comparé à l'octet) :

| | serveur 26.04 | bureau 24.04 | rpm (Azure Linux 3) |
|---|---|---|---|
| réglages applicables, réussis | **272 / 272** | **286 / 286** | **224 / 224** |
| sans objet (autre famille, unité ou clé absente) | 24 | 10 | 74 |
| premier démarrage, non exécutés | 3 | 3 | 1 |
| opérations relues avec l'outil du système | 605 | 644 | 376 |
| opérations non relues (outil absent, commande) | 3 | 3 | 64 |
| annulations identiques | 284 / 284 | 289 / 289 | 265 / 265 |

Tous ensemble, en un seul script (réglages contradictoires mis de côté) : serveur 270 réglages, 606 opérations ; bureau 273, 615 ; racine rpm 251, 574 : 13 à 47 s selon la charge de la
machine, 0 échec, retour identique en 2 s. Les réglages des autres
bureaux ont été relus avec leurs outils et leurs schémas, installés dans la racine : cela prouve que la valeur est lue, **pas** que l'effet est visible à l'écran.

**Racine rpm [E]** (`essais/verifier-rpm.sh`) : Azure Linux 3 présentée comme Fedora (`ID=fedora`), avec `firewalld`, `tuned`, `authselect`, `dnf-automatic`, `rsyslog`, outils SELinux, schémas GNOME de base, sans bureau. Seule preuve
disponible ici pour la branche Fedora et RHEL ; `update-crypto-policies` et `oddjob-mkhomedir` n'y sont pas. Elle a montré cinq défauts que les images Ubuntu cachaient, corrigés dans `reglages.sh` et les données :
- **`sshd_config` sans `Include`** (Azure Linux ; RHEL 8 et OpenSSH < 8.2 ne connaissent pas ce mot **[D]**) : `/etc/ssh/sshd_config.d/` n'est pas lu, les 12 réglages SSH écrits là restaient **sans effet et sans erreur**. La ligne va alors en
  tête de `sshd_config` (`poser_sshd`). Toujours relire avec `sshd -T`.
- **`Port` s'additionne** : `Port 2222` avant un `Port 22` existant ouvre les deux ; les autres lignes `Port` passent en commentaire. Les autres clés gardent la première valeur (vu avec `MaxAuthTries`).
- **`systemctl mask` échoue sur un alias déjà posé** : `/etc/systemd/system/ctrl-alt-del.target` → `reboot.target`. Le lien est mis de côté avant.
- **`authselect enable-feature` échoue (code 2) sans profil choisi** (« No existing configuration detected ») : choisir d'abord `local`, ou `minimal` sur RHEL 8 et 9 **[D]**. Il écrit aussi dans `/etc/dconf/db/{distro.d,gdm.d}`.
- **`authselect` lance `dconf update`** : la base compilée `/etc/dconf/db/local` doit être sauvegardée dès la première écriture dconf, pas à la fin, sinon l'annulation remet une base déjà changée.
- Pare-feu : `firewall-offline-cmd --add-service=https`, `--add-port=8080/tcp` marchent dans un chroot (écrivent `/etc/firewalld/zones/public.xml`) ; `firewall-cmd` échoue sans D-Bus. SSH est déjà ouvert dans la zone `public`.
- `sshd -T` et `sshd -t` échouent tant que la machine n'a pas de clés d'hôte (« no hostkeys available ») : c'est l'état normal d'une image rpm, et d'une image Debian ou Ubuntu dont on a effacé les clés. Pour contrôler : `ssh-keygen -A`, puis les retirer.

Défauts trouvés par les essais sur Ubuntu, à ne pas refaire :
- **`ufw` dans un chroot agit sur la machine qui construit** : si `ENABLED=yes` est déjà écrit, `ufw limit 22/tcp` charge la règle dans le noyau en marche, celui de WSL ou du serveur FOG (ici : « ERROR: problem running »).
  Écrire les règles avec `ENABLED=no`, puis remettre la valeur (`poser_ufw`). Même famille de risque : `sysctl -p`, `nft`, `firewall-cmd`.
- **Un chroot ne protège pas le noyau de la machine**. Deux barrières essayées : `/proc/sys` remonté en lecture seule dans la racine (`mount -o bind,ro` : `sysctl -w` et `systemd-sysctl` n'écrivent
  plus rien et rendent quand même 0 ; `apt` et `dpkg` n'en sont pas gênés) ; `unshare --net` pour les étapes sans téléchargement (`ufw`, `nft` et `sysctl net.*` n'y voient qu'un réseau vide ; règles et `ip_forward` de la machine inchangés). `/sys` en lecture seule
  neutralise `udevadm trigger` ; `systemctl start` s'ignore seul dans un chroot.
- `systemctl disable` efface le dossier `*.target.wants` devenu vide : le recréer avant de remettre un lien. Il change aussi `/etc/rc?.d` : à compter dans l'annulation.
- `systemctl cat` refuse `--root`.
- `diff` et `grep` rendent 1 quand tout va bien : sous `set -o pipefail`, le script s'arrête.

## 7. Services — `services.json`

`inventaire-services.py RACINE [--utilisateur]` : 413 unités au serveur, 393 au bureau, et 41 / 157 pour les sessions ; état, préréglage, paquet, description, ce qui la démarre (`startedBy` : cible, socket, minuterie, D-Bus). Désactiver
un service démarré par une socket ou D-Bus ne l'arrête pas : le masquer, ou désactiver la socket avec lui.

Conseils : 143 entrées pour 285 unités (services, sockets et minuteries qui vont ensemble) : 19 à arrêter sans regret, 86 selon l'usage, 38 à garder ; `without` = « Sans lui : … ». Toutes les unités du système activées dans les deux images ont un
conseil, sauf montages de snaps, `getty@`, `remote-fs.target` et `ssl-cert` ; côté sessions, une quinzaine d'unités sans intérêt (GnuPG, IBus, `xdg-user-dirs`…) n'en ont pas. `seen` : état dans chaque image.

Même script sur la racine rpm (Azure Linux 3, 248 paquets) : 264 unités, 0,6 s, chacune avec son paquet ; 31 activées, dont `getty@`, `remote-fs.target`, `reboot.target` et `remote-cryptsetup.target` sans conseil. **[E]**

## 8. Fichiers de données

UTF-8, `schemaVersion: 1`, tableaux triés par `id` (sauf `settings.json`, rangé par catégorie), identifiants anglais stables en kebab-case ; noms, catégories et conséquences en français.

| Fichier | contenu | taille |
|---|---|---|
| `packages.json` | 45 avertissements | 28 Ko |
| `groups.json` | 61 groupes à retirer, 62 à ajouter | 167 Ko |
| `software.json` | 75 logiciels, 29 dépôts | 57 Ko |
| `settings.json` | 299 réglages, 741 opérations | 245 Ko |
| `services.json` | 143 conseils, 285 unités | 69 Ko |

- `packages.json` → `packages[]` : `id name category risk without packages{famille: motifs} seen` : 45 avertissements « Sans lui… » sur les paquets de base, à joindre au champ `essential` de l'inventaire. 19 dangereux.
- `groups.json` → `remove[]` : `id name category risk consequence packages{debian fedora suse arch} snaps flatpaks files exclude include sections keep only architectures block drags measured{real manifests} removedForReal` ;
  `add[]` : `id name category consequence packages full services simulated`. Une clé absente de `ubuntu` ou `rhel` : prendre `debian` ou `fedora`.
- `software.json` → `repositories[]` : `id publisher deb{uri suite components architectures key fingerprint pin addedByPackage debconf} rpm{baseurl|repoFile|releasePackage key} status unconfirmed source` ; `{id}`, `{codename}`, `{version}` viennent de `/etc/os-release` ;
  `software[]` : `id name category packages repository repositoryPackages flatpak flatpakSeen snap download ubuntuVersions notes source`.
- `settings.json` → `settings[]` : `id name category risk recommended input operations notes tested source` ; `input.type` : `integer text choice list` ; `tested` : images où le réglage a été posé, relu et annulé (`azure-linux-3` = racine rpm présentée comme Fedora) ; `{}` = valeur saisie, `{/60}` = secondes en minutes.
- `services.json` → `services[]` : `id name category units[{name scope seen}] risk advice(disable optional keep) suggestedState without source`.
- Inventaires (sortie des scripts) : `packages[]` avec `depends recommends suggests size manual essential held section`, `snaps[]`, `flatpaks[]`, `kernels[]`, `desktops[]` ; `units[]`.

## 9. Essais de retrait

Racines jetables, un groupe à la fois : paquets partis / durée. Serveur 20 groupes, bureau 42. « audit » : `dpkg --audit` ; « check » : `apt-get check`. Sauf mention, code 0, audit vide, check correct, et la liste partie est
la liste calculée. Les 10 premiers groupes du serveur par `apt-get --autoremove purge`, les autres par `retirer-exact.sh`. Durées d'une machine très chargée.

| Groupe | serveur 26.04 | bureau 24.04 | | Groupe | serveur 26.04 | bureau 24.04 |
|---|---|---|---|---|---|---|
| Accessibilité | – | 30 / 10 s | | Mise à jour du BIOS et des micrologiciels | 50 / 12 s | 12 / 4 s |
| Agenda, contacts, météo, cartes | – | 3 / 1 s | | Mises à jour automatiques | 1 / 7 s | 1 / 4 s |
| Aide du bureau | – | 12 / 11 s | | Modem et clé 3G, 4G ou 5G | 8 / 5 s | 8 / 3 s |
| Autres langues | 1 / 3 s | – | | Navigateur Web | – | 1 / 1 s |
| BitTorrent | – | 5 / 3 s | | Numériseurs | – | 3 / 4 s |
| Bluetooth | – | 4 / 2 s | | Outils de développement | 4 / 4 s | – |
| Bureau à distance (se connecter ailleurs) | – | 8 / 4 s | | Outils de machine virtuelle | 6 / 8 s | 3 / 2 s |
| Bureau à distance (être contrôlé) | – | 6 / 2 s | | Outils système graphiques | – | 6 / 3 s |
| Caméra | – | 6 / 2 s | | Pages de manuel | 2 / 6 s | 1 / 1 s |
| Connexion à un domaine (SSSD) | – | 26 / 6 s | | Partages Windows et NFS | – | 9 / 4 s |
| Création de clés de démarrage | – | 4 / 2 s | | Photos et dessin | – | 3 / 3 s |
| Diagnostic et vidage du noyau | 48 / 23 s | 5 / 4 s | | Polices chinoises, japonaises, arabes, indiennes… | – | 2 / 1 s |
| Disques iSCSI et multi-chemins | 12 / 10 s | – | | RAID et LVM | 9 / 7 s | – |
| Découverte des appareils du réseau | – | 5 / 4 s | | Rapports d'erreurs et statistiques | 8 / 5 s | 17 / 7 s |
| En-têtes du noyau | 18 / 26 s | – | | Saisie du chinois, du japonais et du coréen | – | 12 / 3 s |
| Extensions d'Ubuntu : dock, icônes du bureau, mosaïque | – | 8 / 1 s | | Sauvegarde | – | 8 / 4 s |
| Fenêtre et notification des mises à jour | – | 10 / 3 s | | Snap et tous les snaps | 2 / 24 s | 4 / 38 s |
| Impression | – | 57 / 21 s | | Test de la mémoire au démarrage | – | 5 / 3 s |
| Jeux | – | 5 / 2 s | | Thunderbolt | 1 / 10 s | 1 / 2 s |
| LXD | 3 / 1 s | – | | Ubuntu Pro | 9 / 6 s | 22 / 11 s |
| Landscape | 13 / 10 s | – | | VPN | – | 7 / 3 s |
| Lecteur d'empreintes et carte à puce | – | 4 / 3 s | | Vim complet | 4 / 5 s | – |
| Lecteurs audio et vidéo | – | 23 / 8 s | | Visite guidée et configuration initiale | – | 2 / 2 s |
| LibreOffice | – | 72 / 44 s | | cloud-init | 22 / 14 s | 17 / 11 s |
| Messagerie | – | 2 / 1 s | | telnet et ftp | 5 / 3 s | 5 / 2 s |

### Paquets de base, retirés de force (serveur 26.04)

`essais/retirer-base.sh` : l'effet complet est calculé, puis `dpkg` retire la liste. **[E]**

| Paquet demandé | partis avec lui | apt | dpkg sur la liste | ensuite |
|---|---|---|---|---|
| `python3` | 159 | accepte | code 0, 81 s, audit vide | `apt`, `dpkg`, `systemctl` répondent |
| `systemd` | 172 | refuse | code 0, 72 s, audit vide | `apt`, `dpkg`, Python répondent |
| `libpam0g` | 91 | refuse | 1er passage : `sudo` refuse (« no root password has been set »), 5 paquets restent ; 2e passage sans leurs scripts : code 0, 47 s | `dracut` à moitié configuré : son déclencheur appelle `getopt`, parti avec `util-linux` |
| `apt` | 5 | accepte | code 0, 5 s, audit vide ; code 1 si `/var/lib/apt/lists` ou `/var/cache/apt/archives` sont des montages (son `postrm` les efface) : les démonter avant | `dpkg` et Python répondent |
| `libc6` | 670 | refuse | s'arrête après 29 paquets : sans `dash` ni `bash`, plus aucun script de paquet ne démarre | racine perdue |

→ rien n'est à refuser, sauf que `libc6`, `dash` et `bash` ne laissent pas de système. Après tout retrait, montrer `dpkg --audit` : un déclencheur (`dracut`, `initramfs-tools`) peut échouer sur un paquet qui n'était pas dans la liste.
`SUDO_FORCE_REMOVE=yes` évite le refus de `sudo` (essayé : code 0) ; `retirer-exact.sh` le met toujours, le second passage sert aux autres refus.

## 10. Non essayé et différences

- Aucune image Fedora, RHEL, openSUSE, Arch, Debian ou Linux Mint n'est accessible ici : leurs noms de paquets, `update-crypto-policies`, `oddjobd`, `pam-config`, `patterns-*`, pacman ne sont pas vérifiés ; `authselect`,
  `tuned`, `dnf-automatic`, `firewalld` et `/etc/selinux/config` ne l'ont été que sur Azure Linux 3.
  À faire en premier dès qu'une image est là : `inventaire-paquets.py`, puis `essais/verifier-noms.py` (noms absents, motifs sans correspondance).
- Démarrage réel après réglage ou retrait : non fait dans ce domaine (chroot seulement). Effet visible des réglages de bureau : non vu.
- Cinq réglages jamais posés : `logon.no-guest` (LightDM), `flatpak.flathub`, `snap.hold-updates` et `snap.update-window` (snapd en marche), `security.crypto-policy`. Les opérations `package` des réglages n'ont pas été exécutées.
- ARM : noms de paquets identiques, tailles différentes. Dépôts Microsoft : `arm64` et `armhf` pour VS Code ; l'index `arm64` d'Edge existe mais il est vide. **[E]**
- Hôtes qui auraient permis de vérifier : `dl.fedoraproject.org`, `repo.almalinux.org` ou `cdn.redhat.com`, `download.opensuse.org`, `geo.mirror.pkgbuild.com`, `deb.debian.org` (index et images), `dl.flathub.org` et `flathub.org`
  (identifiants, installation), `packages.mozilla.org`, `dl.google.com`, `download.docker.com` et les autres dépôts d'éditeurs (clés, signatures, noms des paquets).
