# Presets d'images Linux

Un preset dont `system` vaut `linux` s'applique à une image Linux. Il garde les sections communes de [presets.md](presets.md)
(`commands`, `deployment`) et remplace les sections de Windows par `linux`. Une section de l'autre système est gardée, mais sans effet.

```json
{
  "schemaVersion": 1,
  "name": "Serveur Ubuntu",
  "system": "linux",
  "linux": {
    "packages": { "remove": ["snapd"], "install": ["htop"] },
    "files": { "write": [{ "path": "/etc/motd", "content": "Bienvenue\n" }] }
  }
}
```

## `linux` : image Linux

#### `linux.image` : systèmes de l'image à modifier et à garder

| Propriété | Rôle |
|---|---|
| `variants` | Variantes modifiées, par identifiant ou nom ; vide = toutes, `none` = aucune. |
| `languages` | Langues gardées quand l'image les livre en couches séparées ; vide = toutes, dans un seul système. |
| `removeOthers` | Retire de l'image les variantes et les langues non choisies. |
| `modifyLive` | Applique aussi les modifications à la session live. |
| `passphrase` | Phrase de passe d'une image de disque chiffrée (LUKS). Voir [Secrets](presets.md#secrets). |

#### `linux.repositories` : dépôts de paquets et leurs clés

| Propriété | Rôle |
|---|---|
| `add` | Dépôts ajoutés. |
| `add[].name` | Nom du fichier du dépôt, sans extension. |
| `add[].url` | Adresse du dépôt, `ppa:equipe/nom`, fichier `.repo`, ou paquet `.deb` ou `.rpm` qui ajoute le dépôt. `{id}`, `{version}` et `{codename}` sont remplacés par ceux de l'image. Un dossier de l'ordinateur ne sert qu'à la construction. |
| `add[].suite` | Suite d'un dépôt deb (`noble`, `stable`) ; null = nom de code de l'image. Sans effet pour rpm. |
| `add[].components` | Sections d'un dépôt deb (`main`). |
| `add[].architectures` | Architectures d'un dépôt deb (`amd64`) ; vide = celles de l'image. |
| `add[].key` | Clé publique : fichier de l'ordinateur ou adresse https ; null = dépôt non signé, ou clé d'un PPA demandée à Launchpad. |
| `add[].fingerprint` | Empreinte attendue de la clé (40 ou 64 chiffres hexadécimaux), ou plusieurs séparées par une virgule ; les autres clés du fichier sont écartées, et la construction s'arrête si aucune ne convient. Null = la clé reçue est acceptée telle quelle. |
| `add[].signature` | Contrôle des signatures : `automatic` (par défaut : contrôle si une clé est donnée), `required` (paquets et listes), `packages` (paquets seulement), `none`. |
| `add[].priority` | Priorité ; null = celle de la distribution. Le plus grand nombre l'emporte pour apt (500 d'ordinaire), le plus petit pour dnf et zypper (99 d'ordinaire) ; pour pacman, tout nombre place le dépôt avant les autres. |
| `add[].buildOnly` | Le dépôt ne sert qu'à la construction et ne reste pas dans l'image. |
| `add[].enabled` | Dépôt actif dans l'image ; par défaut `true`. |
| `remove` | Dépôts retirés : nom de leur fichier ou de leur section, ou partie de leur adresse (avec un `.`, un `/` ou un `*`). Un dépôt livré par un paquet (Fedora, AlmaLinux…) est désactivé : son fichier reviendrait à la mise à jour. |
| `disable` | Dépôts gardés mais désactivés, désignés de la même façon. |
| `enable` | Dépôts désactivés dans l'image et remis en marche, désignés de la même façon. |
| `mirror` | Adresse du miroir qui remplace celui de la distribution : dossier qui contient `dists` (deb), `releases` ou la version (rpm), `core` (Arch). |
| `securityMirror` | Miroir des correctifs de sécurité ; null = `mirror` pour Ubuntu, inchangé pour Debian. |
| `mirrorBuildOnly` | Les miroirs ne servent qu'à la construction : le poste garde ceux de la distribution. |
| `suites` | Suites ajoutées à celles de la distribution (`backports`, `proposed`) ; dépôts à activer pour rpm et pacman (`crb`, `multilib`). |
| `components` | Sections activées dans les dépôts de la distribution (`universe`, `multiverse`, `non-free`). |

#### `linux.registration` : abonnement à l'éditeur

Ubuntu Pro, Red Hat (ou Satellite, qui sert aussi AlmaLinux et Rocky), SUSE Linux Enterprise. Un poste déjà enregistré le reste.

Quand l'installation ne trouve ses paquets ou les mises à jour demandées que chez l'éditeur (RHEL « boot », SUSE « Online »), sans miroir, l'enregistrement est écrit dans le fichier de réponses : la clé est alors sur le support. RHEL demande pour cela une clé d'activation, pas un compte.

| Propriété | Rôle |
|---|---|
| `key` | Jeton Ubuntu Pro, clé d'activation Red Hat (ou plusieurs séparées par une virgule), code d'enregistrement SUSE. Voir [Secrets](presets.md#secrets). |
| `organization` | Organisation Red Hat ou Satellite, exigée avec une clé d'activation. |
| `account` | Compte Red Hat ou Satellite, à la place d'une clé d'activation. |
| `password` | Son mot de passe. |
| `email` | Adresse électronique du compte SUSE. |
| `server` | Serveur du site : Satellite ou sa capsule, RMT (sans clé), serveur de contrats Ubuntu Pro ; null = celui de l'éditeur. |
| `serverCertificate` | Autorité de certification de ce serveur : fichier de l'ordinateur ; null = une autorité que le poste connaît déjà. |
| `enable` | Activé ensuite : services Ubuntu Pro (`esm-infra`, `livepatch`, `usg`), dépôts Red Hat, modules SUSE (`sle-module-containers`, `PackageHub/15.7/x86_64` ; la version et l'architecture de l'image complètent le nom). |
| `disable` | Désactivé ensuite, désigné de la même façon, avant ce que `enable` active (`*` : tous les dépôts Red Hat). |
| `when` | `firstBoot` (au premier démarrage de chaque poste ; par défaut), `install` (à la fin de l'installation ; au premier démarrage pour un disque, une archive ou une image FOG faits par la construction). |

#### `linux.packages` : paquets retirés, ajoutés, mis à jour, retenus

| Propriété | Rôle |
|---|---|
| `removeGroups` | Groupes du catalogue à retirer, par identifiant (`libreoffice`, `games`, `snapd`). |
| `remove` | Paquets à retirer avec leurs réglages ; ce qui dépend d'eux part aussi. `*`, `section:games` et `hunspell-{l}` (toute langue non gardée) sont acceptés ; `!nom` sort un paquet du choix. Ceux que l'installeur d'Ubuntu remet avec le noyau (en-têtes, microprogrammes) repartent à la fin de l'installation. |
| `removeOnly` | Paquets à retirer seuls : ce qui dépend d'eux reste. |
| `keep` | Paquets jamais retirés par conséquence. |
| `removeUnused` | Retire aussi les paquets devenus inutiles ; par défaut `true`. |
| `keepConfiguration` | Garde les réglages des paquets retirés (`/etc`) ; sans effet pour rpm, qui garde ceux qui ont été modifiés. |
| `block` | Paquets qui ne reviendront pas, même comme dépendance d'un autre ; `*` accepté. |
| `excludeFiles` | Fichiers effacés et refusés aux mises à jour (`/usr/share/man`), `*` accepté ; `!` devant une exception. |
| `installGroups` | Groupes du catalogue à ajouter, par identifiant ; `gnome:full` pour la version complète. |
| `install` | Paquets à ajouter depuis les dépôts, avec une version (`nom=version`) ou une suite (`nom/noble-backports`) facultative, ou une architecture (`wine32:i386`, que NTLike fait accepter par l'image) ; `@groupe` pour dnf et pacman, `tache^` pour apt, `pattern:nom` pour zypper. |
| `files` | Fichiers `.deb`, `.rpm`… de l'ordinateur, ou dossiers qui en contiennent. |
| `recommended` | Ajoute aussi les paquets recommandés ; null = choix de la distribution. |
| `upgrade` | Paquets mis à jour pendant la construction : `none` (par défaut), `security` (correctifs de sécurité seulement), `all`. |
| `automaticUpdates` | Mises à jour faites seules par le poste : `unchanged` (par défaut : choix de la distribution), `none`, `security`, `all`. |
| `languages` | Langues ajoutées et gardées (`fr`, `pt_BR`) : traductions, dictionnaires, pages de manuel. Celle du système est déjà gardée. |
| `hold` | Paquets gardés à leur version par les mises à jour du poste ; `nom=1.2*` pour une version précise. |

#### `linux.snaps` : snaps retirés et ajoutés

| Propriété | Rôle |
|---|---|
| `remove` | Snaps à retirer ; `*` accepté, `!` devant une exception. Ce qui ne servait qu'à eux part aussi. |
| `removeSnapd` | Retire tous les snaps, snapd compris, et empêche son retour. |
| `install` | Snaps à ajouter. |
| `install[].name` | Nom. |
| `install[].channel` | Canal (`latest/stable`) ; null = celui par défaut. |
| `install[].classic` | Confinement classique. |
| `install[].file` | Fichier `.snap` de l'ordinateur ; null = téléchargé du magasin. |
| `install[].assertion` | Fichier `.assert` qui accompagne le snap ; sans lui, le snap n'est ni vérifié ni mis à jour. |

#### `linux.flatpaks` : applications Flatpak retirées et ajoutées

| Propriété | Rôle |
|---|---|
| `remove` | Applications à retirer, par identifiant ; `*` accepté, `!` devant une exception. |
| `install` | Applications à ajouter, par identifiant (`org.videolan.VLC`), précédé d'un dépôt au besoin (`flathub/org.videolan.VLC`). |
| `files` | Fichiers `.flatpak` et `.flatpakref` de l'ordinateur. |
| `remotes` | Dépôts Flatpak ajoutés. |
| `remotes[].name` | Nom. |
| `remotes[].url` | Adresse ou fichier `.flatpakrepo` ; une autre adresse est celle d'un dépôt sans signature. |

#### `linux.kernel` : noyaux, modules, pilotes et microprogrammes

| Propriété | Rôle |
|---|---|
| `install` | Noyaux à ajouter : paquets des dépôts (`linux-generic-hwe-24.04`) ou fichiers de l'ordinateur (`.deb`, `.rpm`…). |
| `remove` | Noyaux à retirer : version, paquet ou motif (`*-generic`). Ceux que `install` ajoute restent. |
| `headers` | Ajoute les en-têtes de chaque noyau, pour construire des modules sur le poste. |
| `parameters` | Paramètres du noyau du système installé ; « clé=valeur » remplace la même clé. |
| `removeParameters` | Paramètres retirés de ceux de la distribution (`splash`) ; `*` accepté. |
| `loadModules` | Modules chargés au démarrage. |
| `blockModules` | Modules jamais chargés. |
| `moduleOptions` | Options des modules. |
| `moduleOptions[].module` | Nom du module. |
| `moduleOptions[].options` | Options, séparées par des espaces (`power_save=0`). |
| `drivers` | Pilotes ajoutés : paquets, sources DKMS, modules compilés. |
| `drivers[].path` | Fichier ou dossier de l'ordinateur : `.deb`, `.rpm`, `.ko`, archive ou dossier de sources DKMS. |
| `drivers[].package` | Paquet des dépôts (`nvidia-driver-580`) ; ignoré si `path` est renseigné. |
| `drivers[].inInitramfs` | Charge le module dès l'initramfs (contrôleur de disque, réseau d'un démarrage PXE). |
| `initramfsModules` | Modules chargés dès l'initramfs. |
| `firmware` | Microprogrammes ajoutés : fichiers de l'ordinateur, ou dossiers dont le contenu rejoint `/usr/lib/firmware`. |
| `recommendedDrivers` | Installe au premier démarrage les pilotes que la distribution recommande pour le matériel. |
| `signing.keyFile` | Clé privée au format PEM : fichier de l'ordinateur. Elle ne reste ni dans l'image ni sur le support. |
| `signing.certificateFile` | Certificat de cette clé, DER ou PEM : fichier de l'ordinateur. |
| `signing.enrollmentPassword` | Mot de passe à saisir sur le poste, au redémarrage qui suit le premier démarrage, pour y inscrire le certificat ; null = certificat non inscrit. |

#### `linux.identity` : nom, langue, clavier, heure, comptes

| Propriété | Rôle |
|---|---|
| `hostName` | Nom de l'ordinateur ; les jetons (`{SERIAL:8}`, `{MAC:6}`, `{RAND:4}`, `{ASSET}`) sont calculés sur chaque poste. |
| `language` | Langue du système (`fr_FR.UTF-8`). |
| `locales` | Langues disponibles en plus. |
| `languagePacks` | Ajoute depuis les dépôts les traductions, dans ces langues, de ce qui est installé ; par défaut `true`. |
| `keyboardLayout` | Clavier (`fr`). |
| `keyboardVariant` | Variante du clavier (`oss`, `bepo`). |
| `keyboardOptions` | Options du clavier (`ctrl:nocaps,grp:alt_shift_toggle`). |
| `timeZone` | Fuseau horaire (`Europe/Paris`). |
| `timeServers` | Serveurs de temps. |
| `accounts` | Comptes créés. |
| `accounts[].name` | Nom. |
| `accounts[].fullName` | Nom affiché. |
| `accounts[].password` | Mot de passe, ou son empreinte (`$6$…`, `$y$…`) ; null = aucun, connexion par clé seulement. |
| `accounts[].administrator` | Peut administrer le poste (sudo). |
| `accounts[].passwordlessSudo` | Administre sans saisir de mot de passe. |
| `accounts[].groups` | Groupes supplémentaires. |
| `accounts[].sshKeys` | Clés SSH autorisées. |
| `accounts[].changePassword` | Change son mot de passe à la première ouverture de session. |
| `accounts[].uid` | Numéro ; null = le premier libre. |
| `accounts[].shell` | Interpréteur de commandes ; null = `/bin/bash`. |
| `accounts[].home` | Dossier personnel ; null = `/home/NOM`. |
| `accounts[].picture` | Image du compte : fichier de l'ordinateur ou chemin de l'image ; null = `linux.desktop.userPicture`. |
| `accounts[].system` | Compte de service, sans ouverture de session. |
| `removeAccounts` | Comptes retirés, avec leur dossier. |
| `groups` | Groupes créés. |
| `groups[].name` | Nom. |
| `groups[].gid` | Numéro ; null = le premier libre. |
| `groups[].members` | Membres. |
| `removeGroups` | Groupes retirés. |
| `rootPassword` | Mot de passe de root, ou son empreinte ; null = inchangé. |
| `lockRoot` | Verrouille (`true`) ou ouvre (`false`) le compte root ; null = inchangé. |
| `rootSshKeys` | Clés SSH autorisées pour root. |
| `sudoRules` | Lignes ajoutées aux règles sudo (`%support ALL=(ALL) NOPASSWD: /usr/bin/apt`). |

#### `linux.settings` : réglages du catalogue et valeurs libres

| Propriété | Rôle |
|---|---|
| `apply` | Réglages du catalogue à appliquer, par identifiant ; `identifiant=valeur` pour ceux qui se choisissent (`boot.menu-delay=3`). |
| `sysctl` | Paramètres du noyau (`sysctl`). |
| `sysctl[].name` | Nom (`net.ipv4.ip_forward`). |
| `sysctl[].value` | Valeur. |
| `values` | Valeurs écrites dans un fichier de configuration, à sections ou non. |
| `values[].file` | Fichier de l'image (`/etc/systemd/logind.conf`). |
| `values[].section` | Section (`Login`) ; null = hors section. |
| `values[].key` | Clé. |
| `values[].value` | Valeur ; null = la clé est retirée. |
| `values[].separator` | Signe entre la clé et la valeur (`=`, ` = `, `:`, espace) ; par défaut `=`. |
| `environment` | Variables d'environnement de tous les utilisateurs. |
| `environment[].name` | Nom. |
| `environment[].value` | Valeur. |
| `limits` | Limites des processus (`limits.conf`). |
| `limits[].domain` | Utilisateur, groupe (`@groupe`) ou `*` ; par défaut `*`. |
| `limits[].kind` | Portée d'une limite : `both` (souple et stricte ; par défaut), `soft` (souple : l'utilisateur peut la relever jusqu'à la limite stricte), `hard` (stricte). |
| `limits[].item` | Ressource (`nofile`, `nproc`, `core`). |
| `limits[].value` | Valeur, ou `unlimited`. |
| `temporaryFiles` | Règles des fichiers temporaires (`tmpfiles.d`), une par ligne : `d /srv/echange 1777 root root 7d`. |

#### `linux.services` : unités systemd et tâches planifiées

| Propriété | Rôle |
|---|---|
| `enable` | Unités démarrées avec le système ; `*` accepté, `user/NOM` pour une unité des sessions. |
| `disable` | Unités qui ne démarrent plus seules. |
| `mask` | Unités impossibles à démarrer. |
| `unmask` | Unités de nouveau autorisées. |
| `add` | Unités ajoutées. |
| `add[].name` | Nom de l'unité (`sauvegarde.service`). |
| `add[].content` | Contenu du fichier. |
| `add[].enabled` | Démarre avec le système ; sans effet pour un complément ; par défaut `true`. |
| `override` | Compléments d'unités existantes (`override.conf`). |
| `override[].name` | Nom de l'unité (`sauvegarde.service`). |
| `override[].content` | Contenu du fichier. |
| `override[].enabled` | Démarre avec le système ; sans effet pour un complément ; par défaut `true`. |
| `tasks` | Tâches planifiées : une minuterie systemd et son service. |
| `tasks[].name` | Nom (`sauvegarde`). |
| `tasks[].schedule` | Moment : `daily`, `Mon *-*-* 03:00` (systemd), `0 3 * * 1` (cron) ou `@reboot`. |
| `tasks[].command` | Commande, ou script de plusieurs lignes. |
| `tasks[].user` | Compte qui l'exécute ; par défaut `root`. |
| `tasks[].persistent` | Une exécution manquée, poste éteint, a lieu au démarrage suivant ; par défaut `true`. |
| `tasks[].enabled` | Pris en compte ; par défaut `true`. |
| `defaultTarget` | Démarrage du système : `graphical.target` ou `multi-user.target` ; null = inchangé. |

#### `linux.network` : interfaces, Wi-Fi, DNS, proxy

| Propriété | Rôle |
|---|---|
| `renderer` | Service qui configure le réseau : `automatic` (celui de l'image ; par défaut), `networkManager`, `networkd`. |
| `interfaces` | Cartes réseau configurées ; vide = adresse automatique, comme dans l'image. |
| `interfaces[].match` | Nom (`enp1s0`), motif (`en*`) ou adresse MAC. |
| `interfaces[].dhcp` | Adresse obtenue automatiquement ; par défaut `true`. |
| `interfaces[].addresses` | Adresses fixes, avec leur préfixe (`192.168.1.10/24`). |
| `interfaces[].gateways` | Passerelles, IPv4 et IPv6. |
| `interfaces[].dnsServers` | Serveurs DNS. |
| `interfaces[].searchDomains` | Domaines de recherche. |
| `interfaces[].mtu` | Taille maximale des trames. |
| `interfaces[].vlan` | Numéro du réseau virtuel (VLAN). Une carte peut avoir une ligne sans VLAN et une ligne par VLAN. |
| `interfaces[].wakeOnLan` | Réveil par le réseau. |
| `wifi` | Réseaux Wi-Fi connus. |
| `wifi[].ssid` | Nom du réseau. |
| `wifi[].security` | Protection d'un réseau Wi-Fi : `open`, `wpa2` (WPA2 personnel ; par défaut), `wpa3` (WPA3 personnel), `enterprise` (WPA entreprise, par identifiant et mot de passe (PEAP)), `enterpriseCertificate` (WPA entreprise, par certificat (EAP-TLS)). |
| `wifi[].key` | Clé du réseau, ou mot de passe de l'identifiant. |
| `wifi[].identity` | Identifiant d'un réseau d'entreprise. |
| `wifi[].authorityFile` | Autorité qui signe le serveur d'authentification : fichier de l'ordinateur. |
| `wifi[].certificateFile` | Certificat et clé du poste (`.p12`) ; le mot de passe est dans `key`. |
| `wifi[].hidden` | Le réseau n'annonce pas son nom. |
| `wifi[].autoConnect` | Connexion automatique ; par défaut `true`. |
| `connections` | Connexions importées : fichiers `.nmconnection`, netplan `.yaml`, WireGuard `.conf`, OpenVPN `.ovpn`. |
| `dnsServers` | Serveurs DNS de tout le système. |
| `searchDomains` | Domaines de recherche. |
| `hosts` | Lignes ajoutées à `/etc/hosts`. |
| `proxy.url` | Adresse pour http et https (`http://proxy:3128`). |
| `proxy.autoConfigUrl` | Adresse d'un script de configuration automatique, pour le bureau. |
| `proxy.exceptions` | Adresses jointes directement. |
| `disableIpv6` | Désactive IPv6. |

#### `linux.security` : pare-feu, SSH, certificats

| Propriété | Rôle |
|---|---|
| `firewall.enabled` | Actif (`true`) ou arrêté (`false`) ; null = inchangé. |
| `firewall.blockIncoming` | Refuse ce qui arrive sans règle ; par défaut `true`. |
| `firewall.blockOutgoing` | Refuse ce qui sort sans règle, sauf l'attribution d'adresse et les réponses aux connexions acceptées ; avec `enabled` à `true`. |
| `firewall.rules` | Règles ; les refus passent avant les autorisations. |
| `firewall.rules[].direction` | Sens : `incoming` (arrivée, par défaut) ou `outgoing` (sortie). |
| `firewall.rules[].port` | Port, plage (`6000-6010`) ou service (`ssh`) ; vide avec une adresse ou un protocole sans port = tous. |
| `firewall.rules[].protocol` | Protocole : `tcp`, `udp`, `sctp`, ou, sans port, `icmp` (ping), `igmp`, `gre`, `esp`, `ah` ; null = tcp et udp. |
| `firewall.rules[].source` | Adresse ou réseau d'origine (`192.168.1.0/24`) ; null = tous. |
| `firewall.rules[].destination` | Adresse ou réseau de destination ; null = tous. |
| `firewall.rules[].block` | Refuse au lieu d'autoriser. |
| `ssh.enabled` | Installé et démarré (`true`), ou arrêté (`false`) ; null = inchangé. |
| `ssh.port` | Port d'écoute. |
| `ssh.passwordAuthentication` | Accepte les mots de passe ; null = inchangé. |
| `ssh.rootLogin` | Accepte root ; null = inchangé. |
| `ssh.allow` | Utilisateurs et groupes (`@groupe`) acceptés ; vide = tous. |
| `authorities` | Autorités de certification ajoutées : fichiers de l'ordinateur. |
| `accessControl` | SELinux ou AppArmor : `unchanged` (par défaut), `enforcing`, `permissive` (signale sans bloquer), `disabled`. |

#### `linux.boot` : mot de passe et images du démarrage

| Propriété | Rôle |
|---|---|
| `password` | Mot de passe demandé pour modifier une entrée du menu GRUB, ouvrir sa console ou choisir une entrée de secours ; les autres démarrent sans lui. L'utilisateur du menu est `root`. Seule son empreinte est dans l'image. |
| `background` | Fond du menu : image de l'ordinateur, ou chemin de l'image sous `/usr`, `/opt`, `/srv`, `/var` ou `/etc`. |
| `menuTheme` | Thème de GRUB : dossier ou archive (`.zip`, `.tar.*`) avec un `theme.txt` ; remplace le fond. |
| `logo` | Logo de l'écran de démarrage (Plymouth) : image de l'ordinateur, ou chemin de l'image. |
| `splashTheme` | Thème de Plymouth : dossier ou archive avec un fichier `.plymouth`. |

#### `linux.desktop` : environnement de bureau

| Propriété | Rôle |
|---|---|
| `environment` | Environnement installé et choisi (`gnome`, `kde`, `xfce`, `cinnamon`, `mate`, `lxqt`, `budgie`, ou un paquet des dépôts) ; null = celui de l'image. |
| `removeEnvironments` | Environnements retirés. |
| `session` | Session proposée par défaut (`ubuntu`, `plasma`) ; null = celle de l'environnement. |
| `autoLogin` | Compte dont la session s'ouvre sans mot de passe. |
| `skipWelcome` | Passe l'assistant de première ouverture de session. |
| `wallpaper` | Image de fond : fichier de l'ordinateur, ou chemin de l'image sous `/usr`, `/opt`, `/srv` ou `/var`. |
| `lockScreen` | Image de l'écran de verrouillage ; null = celle du fond. |
| `loginScreen` | Image de l'écran de connexion. |
| `userPicture` | Image des comptes, présents et à venir : fichier de l'ordinateur ou chemin de l'image. Celle d'un compte (`accounts[].picture`) l'emporte. |
| `dark` | Apparence sombre (`true`) ou claire (`false`) ; null = inchangée. |
| `theme` | Thème des fenêtres. |
| `iconTheme` | Thème des icônes. |
| `favorites` | Applications épinglées, dans l'ordre (`firefox.desktop`) ; null = inchangées. |
| `defaultApplications` | Applications par défaut. |
| `defaultApplications[].type` | Type (`application/pdf`, `x-scheme-handler/https`). |
| `defaultApplications[].application` | Application (`firefox.desktop`). |
| `shortcuts` | Raccourcis du menu, du bureau ou de l'ouverture de session. |
| `shortcuts[].name` | Nom. |
| `shortcuts[].target` | Commande, dossier, fichier ou adresse ; ceux que le preset ajoute conviennent. |
| `shortcuts[].icon` | Icône : nom du thème, chemin de l'image ou fichier de l'ordinateur. |
| `shortcuts[].onDesktop` | Le raccourci est aussi sur le bureau ; par défaut `true`. |
| `shortcuts[].inMenu` | Le raccourci est dans le menu des applications ; par défaut `true`. |
| `shortcuts[].atLogin` | La cible s'ouvre avec chaque session, pour tous les comptes. |
| `shortcuts[].terminal` | La commande s'exécute dans un terminal. |
| `removeAutostart` | Programmes que l'image lance avec chaque session et qu'elle ne lancera plus (`update-notifier.desktop`) : nom de leur fichier dans `/etc/xdg/autostart`, le modèle des comptes ou les comptes présents. Les programmes restent installés. |
| `fonts` | Polices ajoutées : fichiers ou dossiers de l'ordinateur. |
| `dconf` | Clés de la base dconf (GNOME, Cinnamon, MATE, Budgie). |
| `dconf[].key` | Clé complète (`/org/gnome/desktop/interface/clock-show-seconds`). |
| `dconf[].value` | Valeur au format GVariant (`true`, `'texte'`, `uint32 5`). |
| `dconf[].locked` | L'utilisateur ne peut pas la changer. |
| `dconf[].loginScreen` | La clé vaut pour l'écran de connexion (GDM), pas pour les comptes. |

#### `linux.files` : fichiers ajoutés, retirés, modifiés

| Propriété | Rôle |
|---|---|
| `write` | Fichiers texte écrits dans l'image. |
| `write[].path` | Chemin absolu dans l'image, sensible à la casse. |
| `write[].content` | Contenu, écrit avec des fins de ligne LF. |
| `write[].mode` | Droits en octal (`0644`) ; par défaut `0644`. Un fichier complété garde les siens. |
| `write[].owner` | Propriétaire et groupe (`root:root`) ; par défaut `root:root`. |
| `write[].append` | Ajoute le contenu à la fin du fichier au lieu de le remplacer, sauf s'il y est déjà. |
| `copy` | Fichiers et dossiers copiés depuis l'ordinateur de construction. |
| `copy[].source` | Chemin sur l'ordinateur de construction (jetons `{preset}`, `{workspace}`…). |
| `copy[].path` | Chemin absolu dans l'image ; terminé par `/`, il reçoit la source, comme un dossier de l'image reçoit un fichier. Un dossier copié rejoint celui qui existe, ou le remplace s'il est aussi dans `remove`. |
| `copy[].mode` | Droits des fichiers, en octal ; null = 0644, ou 0755 pour un programme. |
| `copy[].owner` | Propriétaire et groupe (`root:root`) ; par défaut `root:root`. |
| `remove` | Chemins retirés de l'image : `*` et `?` valent pour un nom, `**` pour tous les niveaux, `!` devant un chemin le garde. La dernière ligne qui désigne un élément l'emporte. |
| `edit` | Textes remplacés dans des fichiers de l'image. |
| `edit[].path` | Chemin absolu dans l'image ; `*` accepté. |
| `edit[].find` | Texte recherché, d'une ou de plusieurs lignes ; toutes ses occurrences sont remplacées. |
| `edit[].replace` | Texte qui le remplace. |
| `edit[].regex` | `find` est une expression régulière étendue (`sed -E`) et `replace` reprend ses groupes (`\1`, `&`). Elle s'applique à chaque ligne, ou au fichier entier si elle contient `\n`. |
| `links` | Liens symboliques créés. |
| `links[].path` | Chemin du lien dans l'image. |
| `links[].target` | Destination. |
| `permissions` | Droits et propriétaires changés. |
| `permissions[].path` | Chemin absolu dans l'image ; `*` accepté. |
| `permissions[].mode` | Droits en octal (`0640`) ou en lettres (`u+rwX,o-w`) ; null = inchangés. |
| `permissions[].folderMode` | Droits des dossiers ; null = ceux de `mode`, avec le droit d'entrer là où il donne celui de lire. |
| `permissions[].owner` | Propriétaire et groupe ; null = inchangés. |
| `permissions[].recursive` | S'applique aussi à tout le contenu du dossier. |

#### `linux.domain` : jonction à un domaine, ou comptes d'un annuaire

| Propriété | Rôle |
|---|---|
| `enabled` | Pris en compte. |
| `directory` | Annuaire : `activeDirectory` (par défaut), `freeIpa` (FreeIPA, Red Hat IdM), `ldap` (annuaire LDAP, sans jonction). |
| `domain` | Domaine (`exemple.local`) ; facultatif pour `ldap` quand `ldap.searchBase` le donne (`dc=…`), ou avec `ldap.servers` (et `realm` pour Kerberos). |
| `netbiosDomain` | Nom court du domaine (`EXEMPLE`) ; null = demandé au contrôleur. Active Directory. |
| `realm` | Domaine Kerberos de FreeIPA, ou de `ldap` avec `ldap.signIn` à `kerberos` ; null = le domaine en majuscules. |
| `certificateAuthority` | Certificat de l'autorité de FreeIPA ou de LDAP (PEM, DER ou PKCS #7) ; null = celui que donne FreeIPA, ou les autorités du système. |
| `ldap.servers` | Serveurs LDAP, du préféré au dernier : `ldap1.exemple.local`, `ldap://ldap1:389`, `ldaps://ldap1` ; vide = trouvés par le DNS du domaine (`_ldap._tcp`). |
| `ldap.searchBase` | Base de recherche (`dc=exemple,dc=local`) ; null = d'après le domaine. |
| `ldap.schema` | Disposition des comptes et des groupes : `rfc2307` (membres par leur nom, `memberUid` ; par défaut), `rfc2307bis` (membres par leur entrée, `member`), `activeDirectory`. |
| `ldap.startTls` | Chiffre les connexions `ldap://` par StartTLS ; par défaut `true`. |
| `ldap.verifyCertificate` | Refuse un serveur dont le certificat n'est pas valable ; par défaut `true`. |
| `ldap.signIn` | Qui vérifie les mots de passe : `ldap` (l'annuaire ; par défaut), `kerberos` (le domaine `realm`). |
| `ldap.kerberosServer` | Serveur Kerberos ; null = trouvé par le DNS. |
| `ldap.accessFilter` | Filtre LDAP des comptes acceptés (`(memberOf=cn=postes,ou=groups,dc=exemple,dc=local)`), quand `allow` est vide. |
| `method` | Moyen de joindre le domaine : `account` (avec un compte du domaine ; par défaut), `oneTimePassword` (avec le mot de passe à usage unique d'un ordinateur déjà créé dans l'annuaire), `keytab` (hors ligne : fichier de clés (`.keytab`) ou fichier de `djoin /provision`). |
| `when` | Quand le domaine est joint, sauf pour `keytab` d'Active Directory : `firstBoot` (au premier démarrage de chaque poste ; par défaut), `install` (à la fin de l'installation), `build` (à la construction, pour un seul poste au nom fixe : l'image ne reçoit que les clés de l'ordinateur). |
| `account` | Compte autorisé à joindre des ordinateurs. Pour `ldap`, nom complet du compte de lecture (`cn=lecture,dc=exemple,dc=local`) ; null = lecture anonyme. |
| `password` | Son mot de passe, ou le mot de passe à usage unique (vide : celui d'un compte ordinateur réinitialisé d'Active Directory). |
| `keytabFile` | Fichier de clés de l'ordinateur (`.keytab`), ou fichier de `djoin` d'Active Directory, pour `keytab`. |
| `keepPassword` | Garde toujours le mot de passe de l'ordinateur : la même image peut être redéployée sur le même poste. |
| `organizationalUnit` | Unité d'organisation (`OU=Postes,DC=exemple,DC=local`). Active Directory. |
| `server` | Contrôleur de domaine ou serveur FreeIPA à joindre ; null = trouvé par le DNS. |
| `dnsServers` | Serveurs DNS du domaine, si le réseau ne les donne pas. |
| `client` | Service qui relie le poste au domaine : `sssd` (SSSD ; par défaut), `winbind` (winbind, de Samba, pour Active Directory seulement). |
| `installPackages` | Ajoute depuis les dépôts les paquets nécessaires ; par défaut `true`. |
| `allow` | Utilisateurs et groupes (`@groupe`) qui peuvent ouvrir une session ; vide = tous. |
| `administrators` | Utilisateurs et groupes (`@groupe`) du domaine qui administrent le poste. |
| `passwordlessSudo` | Ils administrent sans saisir de mot de passe. |
| `shortNames` | Noms d'utilisateurs sans le domaine (`dupont` et non `dupont@exemple.local`) ; par défaut `true`. |
| `createHomes` | Crée le dossier personnel à la première ouverture de session ; par défaut `true`. |
| `homeFolder` | Dossier personnel, avec `%u` (utilisateur) et `%d` (domaine) ; null = `/home/%u`, ou `/home/%u@%d` avec les noms complets. Avec FreeIPA et LDAP, il remplace celui de l'annuaire. |
| `shell` | Interpréteur de commandes ; null = `/bin/bash`. Avec FreeIPA et LDAP, il remplace celui de l'annuaire. |
| `offlineLogin` | Ouvre les sessions déjà ouvertes une fois quand le domaine est injoignable ; par défaut `true`. |
| `directoryIds` | Prend les numéros d'utilisateurs et de groupes de l'annuaire (`uidNumber`, `gidNumber`) au lieu de les calculer. |
| `sudoRules` | Applique les règles sudo de FreeIPA ou de LDAP ; par défaut `true`. |
| `sshKeys` | Accepte dans SSH les clés publiques de FreeIPA ou de LDAP (`sshPublicKey`) ; par défaut `true`. |
| `automountLocation` | Emplacement FreeIPA dont le poste monte les dossiers (`default`) ; null = aucun. |
| `forceJoin` | Inscrit dans FreeIPA un poste qui y est déjà, après un redéploiement ; par défaut `true`. |
| `groupPolicyAccess` | Applique les stratégies de groupe d'accès de Windows (SSSD). |
| `dynamicDns` | Le poste inscrit son adresse dans le DNS du domaine ; par défaut `true`. |
| `timeFromDomain` | Prend l'heure des contrôleurs de domaine, ou des serveurs de temps que FreeIPA annonce dans le DNS, sauf si `linux.identity.timeServers` en nomme d'autres ; par défaut `true`. |
| `extraLines` | Lignes ajoutées à `sssd.conf` (section du domaine) ou à `smb.conf` (`[global]`) ; une ligne `[section]` en ouvre une autre. |
| `joinArguments` | Arguments ajoutés à la commande de jonction (`--use-ldaps` pour adcli, `--ssh-trust-dns` pour ipa-client-install). |
| `retryCount` | Nombre de tentatives quand le domaine ne répond pas ; par défaut `10`. |
| `retryDelaySeconds` | Secondes entre deux tentatives ; par défaut `30`. |

#### `linux.printers` : imprimantes ajoutées

Une imprimante dont le pilote est connu entre dans l'image sans être jointe. Une imprimante automatique est interrogée en arrière-plan à partir du
premier démarrage, jusqu'à sa réponse.

| Propriété | Rôle |
|---|---|
| `name` | Nom de la file, sans espace (`Accueil`). |
| `address` | Adresse : `ipp://`, `ipps://`, `socket://`, `lpd://`, `smb://`, `usb://`, `dnssd://`, `\\serveur\imprimante`, ou seulement le nom ou l'adresse IP de l'imprimante. |
| `ppdFile` | Pilote : fichier `.ppd` (ou `.ppd.gz`) de l'ordinateur ; null = `model`. |
| `model` | Pilote : modèle que le système connaît, par son nom (`HP LaserJet 4250`) ou son identifiant dans `lpinfo -m`, ou `raw` (le serveur convertit lui-même) ; null = automatique (IPP Everywhere, AirPrint), en `ipp`, `ipps` ou `dnssd`. |
| `packages` | Paquets du pilote, pris dans les dépôts (`printer-driver-brlaser`). CUPS et ce que demande l'adresse sont ajoutés d'eux-mêmes. |
| `location` | Emplacement (`Hall, étage 2`). |
| `description` | Nom affiché ; null = le nom. |
| `paperSize` | Papier par défaut (`A4`) ; null = celui du pilote. |
| `twoSided` | Recto-verso par défaut : `unchanged` (celui du pilote ; par défaut), `oneSided` (recto), `longEdge` (recto-verso, reliure du grand côté), `shortEdge` (recto-verso, reliure du petit côté). |
| `color` | Couleur (`true`) ou noir et blanc (`false`) par défaut ; null = celle du pilote. |
| `options` | Autres options du pilote ou de CUPS : `InputSlot=Tray2`, `printer-error-policy=abort-job`. |
| `isDefault` | Imprimante par défaut du poste. |
| `shared` | Partagée sur le réseau par le poste. |
| `allow` | Utilisateurs et groupes (`@groupe`) qui peuvent imprimer ; vide = tous. |
| `deny` | Utilisateurs et groupes qui ne peuvent pas imprimer ; sans effet avec `allow`. |
| `signIn` | Identité présentée : `none` (aucune ; par défaut), `account` (le même compte pour tous), `ask` (demandée à chacun quand il imprime), `kerberos` (le ticket de l'utilisateur, sur un poste du domaine). |
| `account` | Compte (`EXEMPLE\impression`), avec `account`. |
| `password` | Son mot de passe, gardé sur le poste dans un fichier lisible par root seul. |

#### `linux.shares` : partages réseau

Les paquets nécessaires sont ajoutés, et un serveur absent ne retient jamais le démarrage.

| Propriété | Rôle |
|---|---|
| `source` | Partage : `//serveur/partage`, `\\serveur\partage` ou `smb://` (SMB), `serveur:/chemin` ou `nfs://` (NFS) ; pour un signet, toute adresse que le gestionnaire de fichiers sait ouvrir (`sftp://`, `davs://`). Un compte et un port peuvent y être écrits (`smb://alice@serveur:4450/partage`), jamais un mot de passe. |
| `opening` | Façon de l'ouvrir : `folder` (dossier du système, pour tous ; par défaut), `bookmark` (signet du gestionnaire de fichiers : chacun ouvre le partage sous sa propre identité). |
| `folder` | Dossier de l'image où le partage apparaît ; null = `/mnt/` suivi du nom du partage. |
| `name` | Nom dans le gestionnaire de fichiers ; null = celui du partage. |
| `signIn` | Identité présentée au serveur : `none` (invité pour SMB, adresse du poste pour NFS ; par défaut), `account` (le même compte pour tous, SMB), `kerberos` (le ticket de chaque utilisateur, sur un poste du domaine). |
| `account` | Compte (`EXEMPLE\alice`), avec `account` ; null = celui de l'adresse. |
| `password` | Son mot de passe, gardé sur le poste dans un fichier lisible par root seul. |
| `version` | Version du protocole (`3.1.1`, `2.1`, `1.0` ; `4.2`, `3`) ; null = la plus récente que le serveur accepte. |
| `group` | Groupe du poste qui a accès au dossier d'un partage SMB ; null = tous les utilisateurs. Sans effet avec NFS ou `kerberos` : le serveur décide. |
| `readOnly` | Lecture seule. |
| `onDemand` | Monté à la première ouverture du dossier, et non au démarrage ; par défaut `true`. |
| `options` | Autres options de montage, séparées par des virgules ; elles l'emportent (`soft,timeo=100`). |

#### `linux.software` : logiciels hors dépôts

| Propriété | Rôle |
|---|---|
| `items` | Éléments, dans l'ordre. |
| `items[].name` | Nom. |
| `items[].catalogId` | Entrée du catalogue de NTLike dont vient ce logiciel ; null = ajouté à la main. |
| `items[].kind` | Nature d'un logiciel hors dépôts : `package` (paquet `.deb`, `.rpm`… avec ses dépendances ; par défaut), `installer` (programme d'installation (`.run`, `.sh`, `.bin`) et ses arguments), `archive` (archive décompressée dans un dossier), `appImage` (fichier AppImage, avec son entrée de menu), `snap` (snap), `flatpak` (application Flatpak). |
| `items[].source` | Fichier de l'ordinateur ou adresse https ; nom d'un paquet des dépôts, identifiant d'un snap ou d'un Flatpak. |
| `items[].sha256` | Empreinte SHA-256 attendue ; null = aucune vérification. |
| `items[].copyWholeFolder` | Copie aussi le dossier qui contient le fichier : installateur en plusieurs fichiers. |
| `items[].arguments` | Arguments du programme d'installation ou du gestionnaire de paquets ; commande lancée dans le dossier pour une archive. |
| `items[].secretArguments` | Arguments secrets : remplacent `{secret}` dans `arguments`, comme une seule valeur quels que soient ses caractères, ou s'ajoutent à la fin. |
| `items[].destination` | Dossier de destination d'une archive ou d'une AppImage (`/opt/outil`). |
| `items[].moment` | Moment de l'installation : `image` (à la construction de l'image ; à la fin de l'installation pour un installeur sans système racine ; par défaut), `install` (à la fin de l'installation, dans le système installé, disques en place), `firstBoot` (au premier démarrage de chaque poste : jonction au domaine, matériel, réseau). |
| `items[].embed` | Télécharge pendant la construction ; le poste n'a plus besoin du réseau ; par défaut `true`. |
| `items[].conditions` | [Conditions](presets.md#domain-et-postsetup--domaine-et-post-installation) évaluées sur le poste, à la fin de l'installation ou au premier démarrage. `editions` : distribution, version ou variante (`ubuntu`, `ubuntu-24.04`, `workstation`) ; les numéros de build sont propres à Windows. |
| `items[].detection` | Commande qui réussit si le logiciel est déjà présent (`command -v outil`). |
| `items[].restartAfter` | Redémarrage après l'installation, au premier démarrage seulement : `atEnd` (après toutes les étapes, si l'une d'elles le demande ; par défaut), `whenRequested` (aussitôt, si l'installation crée `/run/reboot-required`), `always` (aussitôt, sauf si l'installation échoue ou est ignorée). La suite reprend après le redémarrage. |
| `items[].successExitCodes` | Codes de sortie d'un succès. |
| `items[].timeoutMinutes` | Délai maximal en minutes ; 0 = illimité ; par défaut `30`. |
| `items[].continueOnError` | Un échec n'interrompt pas la suite ; par défaut `true`. |
| `items[].snapin` | Snapin FOG, si [`deployment.fog`](presets.md#fog) en demande : `withImage` (image et snapin ; par défaut), `only` (snapin seulement), `never` (image seulement). |
| `items[].enabled` | Pris en compte ; par défaut `true`. |

#### `linux.scripts` : scripts de l'utilisateur

| Propriété | Rôle |
|---|---|
| `items` | Éléments, dans l'ordre. |
| `items[].name` | Nom. |
| `items[].moment` | Moment d'un script de l'utilisateur : `imageStart` (dans l'image, avant toute modification), `image` (dans l'image, après toutes les modifications ; par défaut), `build` (sur le système Linux qui construit, racine de l'image ouverte (`$NTL_TARGET`)), `install` (à la fin de l'installation, dans le système installé), `firstBoot` (au premier démarrage du poste), `firstLogin` (à la première ouverture de session de chaque utilisateur). |
| `items[].content` | Contenu ; le programme est celui de la première ligne (`#!/usr/bin/python3`), `bash` par défaut. |
| `items[].path` | Fichier de l'ordinateur ; ignoré si `content` est renseigné. |
| `items[].arguments` | Arguments, découpés comme par un shell, sans développer variables ni motifs. |
| `items[].secretArguments` | Arguments secrets : remplacent `{secret}` dans `arguments`, tels quels, ou s'ajoutent à la fin, découpés. Avec `firstLogin`, chaque utilisateur du poste peut les lire. |
| `items[].conditions` | [Conditions](presets.md#domain-et-postsetup--domaine-et-post-installation) évaluées sur le poste, à la fin de l'installation ou au premier démarrage. `editions` : distribution, version ou variante (`ubuntu`, `ubuntu-24.04`, `workstation`) ; les numéros de build sont propres à Windows. |
| `items[].restartAfter` | Redémarrage après le script, au premier démarrage seulement : `atEnd` (après toutes les étapes, si l'une d'elles le demande ; par défaut), `whenRequested` (aussitôt, si le script le demande), `always` (aussitôt, sauf si le script échoue ou est ignoré). La suite reprend après le redémarrage. |
| `items[].needsNetwork` | Le script a besoin d'Internet. |
| `items[].successExitCodes` | Codes de sortie d'un succès. Au premier démarrage, `3010`, `1641` et la création de `/run/reboot-required` demandent un redémarrage. |
| `items[].timeoutMinutes` | Délai maximal en minutes ; 0 = illimité ; par défaut `60`. |
| `items[].continueOnError` | Un échec n'interrompt pas la suite. |
| `items[].enabled` | Pris en compte ; par défaut `true`. |

#### `linux.firstBoot` : déroulement du premier démarrage

| Propriété | Rôle |
|---|---|
| `holdLogin` | L'écran de connexion n'apparaît qu'à la fin des étapes ; par défaut `true`. |
| `networkTimeoutSeconds` | Attente du réseau, en secondes, pour les étapes qui en ont besoin ; par défaut `300`. |
| `maximumRestarts` | Nombre maximal de redémarrages demandés par les étapes ; au-delà, la suite continue sans redémarrer ; par défaut `10`. |
| `restartWhenDone` | Redémarre toujours à la fin. |

#### `linux.install` : installation sans question : réponses de l'installeur

| Propriété | Rôle |
|---|---|
| `enabled` | Joint un fichier de réponses au support. |
| `unattended` | Commence sans confirmation : le disque est effacé ; par défaut `true`. |
| `keepManual` | Garde dans le menu l'installation manuelle ; par défaut `true`. |
| `variant` | Variante installée ; null = celle par défaut de l'image. Installeur Debian : tâches séparées par des virgules (`standard, ssh-server`), `minimal` = aucune ; ubiquity : `minimal`. |
| `layout` | Partitionnement du disque : `wholeDisk` (tout le disque, une partition par système de fichiers ; par défaut), `lvm` (tout le disque, avec LVM), `custom` (partitions de `partitions`), `ask` (l'installeur pose la question). |
| `disk` | Disque : `largest`, `smallest`, `ssd`, chemin (`/dev/nvme0n1`), modèle ou numéro de série avec `*` ; par défaut `largest`. |
| `moreDisks` | Autres disques, dans l'ordre, choisis par les mêmes règles : ils agrandissent le groupe LVM ou forment le RAID. |
| `raid` | RAID logiciel sur tous les disques choisis : `none` (par défaut), `raid0` (réparties, sans copie), `raid1` (copiées sur chaque disque ; un miroir ZFS pour les volumes ZFS non chiffrés), `raid5`, `raid6`, `raid10`. |
| `keepExisting` | Garde ce que contient le disque et s'installe dans la plus grande place libre. |
| `firmware` | Partitions de démarrage créées : `automatic` (celles qu'il faut au poste ; par défaut), `uefi`, `bios`. |
| `efiMegabytes` | Taille de la partition EFI en Mo ; null = 512. |
| `bootMegabytes` | Taille de `/boot` à part, en Mo ; 0 = aucune, null = seulement s'il en faut une (chiffrement ; Fedora et Red Hat : aussi LVM, RAID autre que `raid1`, F2FS). |
| `bootloader` | Disque ou partition du chargeur de démarrage ; `none` = aucun, null = le disque du système. Un disque qui n'est pas choisi par ailleurs n'est pas effacé. |
| `removableBootloader` | Copie le chargeur au chemin de secours de l'UEFI (`EFI/BOOT/BOOTX64.EFI`) : le disque démarre sur un autre poste. |
| `fileSystem` | Système de fichiers de la racine : `ext4`, `xfs`, `btrfs`, `zfs` ; par défaut `ext4`. |
| `swapMegabytes` | Taille de l'espace d'échange en Mo ; 0 = aucun, null = choix de l'installeur. |
| `diskPassphrase` | Phrase de passe du chiffrement de tous les disques choisis ; null = non chiffrés. Avec plusieurs disques, un poste installé par l'installeur Debian la demande pour chacun. |
| `recoveryPassphrase` | Seconde phrase de passe du disque, gardée par l'administrateur. |
| `tpm` | Le TPM du poste ouvre le disque chiffré ; la phrase de passe reste valable. |
| `eraseDisk` | Remplit d'abord le disque chiffré de données aléatoires : des heures sur un grand disque. |
| `volumeGroup` | Nom du groupe LVM ; null = choix de l'installeur. |
| `partitions` | Partitions, dans l'ordre, pour `custom`. |
| `partitions[].mount` | Point de montage (`/`, `/home`) ; `swap` pour l'espace d'échange. |
| `partitions[].megabytes` | Taille en Mo ; null = tout le reste. |
| `partitions[].fileSystem` | Système de fichiers ; null = celui de la racine. |
| `partitions[].keep` | Garde le contenu existant ; `device` dit de quelle partition. |
| `partitions[].device` | Partition existante employée : numéro (`3`) sur son disque ; étiquette, UUID ou chemin (`/dev/sdb1`), sur n'importe lequel ; null = nouvelle. |
| `partitions[].name` | Nom du volume logique ; null = d'après le point de montage. |
| `partitions[].label` | Étiquette du système de fichiers. |
| `partitions[].options` | Options de montage (`noatime,nodev`). |
| `partitions[].disk` | Numéro du disque choisi, à partir de 1 : le principal, puis les autres dans l'ordre ; par défaut `1`. |
| `partitions[].lvm` | Dans le groupe LVM ; null = oui si le disque est chiffré ou si `volumeGroup` est donné. Hors du groupe, elle est chiffrée à part ; les installeurs de Debian et de Mint l'y laissent. |
| `updates` | Installe les mises à jour pendant l'installation ; null = choix de l'installeur. |
| `thirdParty` | Installe les pilotes propriétaires et les codecs. |
| `mirror` | Miroir employé par l'installeur ; null = celui de `linux.repositories`, sinon le choix de l'installeur. |
| `proxy` | Proxy de l'installeur ; null = celui de `linux.network`. |
| `offline` | L'installeur ne cherche aucun paquet sur le réseau (`true`) ou en prend sur un miroir (`false`) ; null = selon l'image. Le poste installé garde les dépôts de sa distribution. |
| `oem` | Le compte est créé par l'utilisateur au premier démarrage. |
| `questions` | Écrans gardés, avec la réponse déjà remplie : `storage`, `identity`, `network`, `locale`, `keyboard`…, ou nom d'une question de l'installeur Debian (`netcfg/get_hostname`). |
| `commandsBefore` | Commandes exécutées par l'installeur avant le partitionnement. |
| `commandsAfter` | Commandes exécutées par l'installeur à la fin ; le système installé est dans `/target` (Fedora, Red Hat : `/mnt/sysimage` ; openSUSE, SUSE, Arch : `/mnt`). |
| `removeFromMedia` | Paquets retirés du support de l'installeur Debian ; `*` accepté. |
| `end` | Fin de l'installation : `restart` (par défaut), `shutDown`, `wait` (attend une touche). |
| `answerFile` | Fichier de réponses complet, à la place de celui de NTLike. Les étapes de fin d'installation se font alors au premier démarrage. |
| `extra` | Lignes ajoutées au fichier de réponses (YAML, preseed ou kickstart selon l'image) ; objet JSON pour Agama et archinstall, sections XML pour AutoYaST. Leurs commandes et leurs scripts suivent ceux de NTLike ; le reste remplace ce qu'il a écrit. |
| `profiles` | Autres installations proposées dans le menu, chacune avec ses différences. |
| `profiles[].name` | Titre dans le menu. |
| `profiles[].hostName` | Nom de l'ordinateur, avec les mêmes jetons ; null = celui de `linux.identity`. |
| `profiles[].variant` | Variante installée ; null = celle de la première installation. |
| `profiles[].layout` | Partitionnement du disque ; null = celui de la première installation. |
| `profiles[].disk` | Disque ; null = celui de la première installation. |
| `profiles[].fileSystem` | Système de fichiers de la racine ; null = celui de la première installation. |
| `profiles[].partitions` | Partitions ; vide = celles de la première installation. |
| `profiles[].end` | Fin de l'installation ; null = celle de la première installation. |
| `profiles[].answerFile` | Fichier de réponses complet. |
| `profiles[].extra` | Lignes ajoutées au fichier de réponses, à la place de celles de la première installation. |

#### `linux.media` : contenu du support et menu de démarrage

| Propriété | Rôle |
|---|---|
| `kernelParameters` | Paramètres du noyau pour le support seulement (`nomodeset`). |
| `removeKernelParameters` | Paramètres retirés de ceux de l'image (`splash`) ; `*` accepté. |
| `menuTimeout` | Attente du menu en secondes ; null = inchangée, 0 = démarre aussitôt, -1 = attend un choix. |
| `menuDefault` | Entrée choisie par défaut : titre, ou numéro à partir de 1 ; null = inchangée. |
| `removeEntries` | Entrées retirées du menu : titre, `*` accepté. |
| `copy` | Fichiers et dossiers copiés sur le support. |
| `copy[].source` | Fichier ou dossier de l'ordinateur. |
| `copy[].path` | Chemin sur le support, depuis sa racine ; un dossier du support, ou un « / » à la fin, reçoit le fichier sous son nom. |
| `remove` | Chemins retirés du support ; `*` accepté, et `!` devant un chemin à garder. |
| `embedPackages` | Joint au support les paquets que les modifications téléchargeraient : l'installation se passe du réseau ; par défaut `true`. |
| `packages` | Paquets ajoutés au dépôt du support avec ce qui leur manque, pour une installation sans réseau : noms, fichiers `.deb` ou dossiers de l'ordinateur. |
| `installedKernel` | Le support démarre aussi avec le noyau ajouté au système (`linux.kernel.install`), quand sa session live est à part. |
| `initrdFiles` | Fichiers ajoutés à l'initramfs du support. |
| `initrdFiles[].source` | Fichier ou dossier de l'ordinateur. |
| `initrdFiles[].path` | Chemin depuis la racine de l'initramfs. Un script de `/scripts/<étape>/` s'exécute après ceux de l'image. |
| `startCommands` | Commandes exécutées en root au démarrage de la session live, une par ligne. |
| `whitelabel` | Présentation du programme d'installation d'Ubuntu Desktop : fichier `whitelabel.yaml`, ou dossier copié dans `/usr/share/desktop-provision`. |

#### `linux.output` : ISO, disques et archives produits

| Propriété | Rôle |
|---|---|
| `compression` | Compression du système de fichiers racine : `same` (celle de la source ; par défaut), `zstd`, `xz`, `gzip`. |
| `compact` | Retire aussi des couches partagées ce que tous les systèmes gardés ont perdu : image plus petite, construction plus longue. |
| `variants` | Systèmes mis en disque et en archive ; vide = tous ceux que l'image installe. |
| `generalize` | Retire des disques, des archives et de l'image FOG ce qui est propre à un poste : identifiant, clés SSH, baux, journaux, historiques, état de cloud-init ; par défaut `true`. |
| `iso.enabled` | Refait l'ISO ; sans effet si la source n'en est pas une ; par défaut `true`. |
| `iso.path` | Fichier produit, ou dossier (« \ » ou « / » à la fin), qui le reçoit sous le nom du preset ; null = ce nom dans `{output}`. |
| `iso.label` | Étiquette ; null = celle de la source, que les chargeurs de démarrage recherchent. |
| `iso.check` | Contrôle l'ISO avant de la livrer (démarrage, sommes, systèmes, menus, dépôt) ; un défaut arrête la construction ; par défaut `true`. |
| `disk.enabled` | Produit un disque prêt à démarrer. Noyau et GRUB sont ajoutés s'ils manquent. |
| `disk.format` | Format : `qcow2` (par défaut), `vhdx`, `vhd`, `vhdFixed` (taille fixe, Azure), `vmdk` (compressé, à importer), `vdi`, `raw`. |
| `disk.moreFormats` | Autres formats du même disque. |
| `disk.boot` | Démarrage : `both` (UEFI et BIOS) (par défaut), `uefi`, `bios`. |
| `disk.gigabytes` | Taille en Go ; null = le contenu, 40 % de marge et 4 Go. Une image de disque ouverte garde au moins la sienne ; la place ajoutée va au système si seul un échange le suit. |
| `disk.partitions` | `simple` : démarrage, espace d'échange et une racine (par défaut) ; `install` : celles de `linux.install`. |
| `disk.fileSystem` | Système de fichiers de `simple` : `ext4`, `xfs`, `btrfs` ; par défaut `ext4`. |
| `disk.swapMegabytes` | Partition d'échange de `simple` en Mo ; 0 = aucune (par défaut). |
| `disk.grow` | Au démarrage, le système prend la place ajoutée au disque ; par défaut `true`. |
| `disk.rebuild` | D'une image de disque, refait un disque neuf au lieu de modifier une copie du sien. |
| `disk.path` | Fichier produit, ou dossier (« \ » ou « / » à la fin) ; null = nom du preset dans `{output}`. L'extension suit le format : ajoutée si elle manque, remplacée si c'est celle d'un autre format. |
| `archive.enabled` | Produit une archive du système racine. |
| `archive.format` | Format : `tarGz` (par défaut), `tarXz`, `tarZst`, `tar`, `wsl` (distribution WSL, `.wsl`), `squashFs`, `folder` (dossier pour `systemd-nspawn`). |
| `archive.moreFormats` | Autres formats du même système. |
| `archive.path` | Fichier produit, ou dossier (« \ » ou « / » à la fin) ; null = nom du preset dans `{output}`. L'extension suit le format, comme pour un disque ; le nom d'un dossier est gardé. |
| `archive.wsl.name` | Nom de la distribution WSL ; null = la distribution et sa version. |
| `archive.wsl.user` | Compte ouvert par défaut ; null = le premier compte du système. |
| `archive.wsl.askAccount` | Sans compte dans le système, le premier lancement en crée un ; sinon il s'ouvre en root ; par défaut `true`. |
| `archive.wsl.systemd` | Démarre systemd ; null = choix de l'image, sinon oui. |
| `archive.wsl.icon` | Icône du menu Démarrer (`.ico`). |
| `content.enabled` | Livre à part le contenu de l'ISO refait, pour une installation par le réseau ou une clé USB. |
| `content.format` | Format : `folder` (par défaut), `tarGz`, `tarZst`, `zip`. |
| `content.networkOnly` | Seulement ce qui sert au démarrage par le réseau : noyau, initramfs et systèmes. |
| `content.splitMegabytes` | Taille maximale d'un fichier du dossier en Mo ; au-delà, il est découpé en `.001`, `.002`…, que rien ne réunit au démarrage ; 0 = jamais (par défaut). |
| `content.path` | Fichier ou dossier produit ; null = nom du preset dans `{output}`. |

## Problèmes signalés

| Code | Gravité | Problème |
|---|---|---|
| `NTL-LBOO-101` | Erreur | Format d'image non lu : PNG, JPEG, BMP, TGA, GIF ou PSD. |
| `NTL-LBOO-102` | Erreur | Archive de thème d'un format non lu. |
| `NTL-LBOO-103` | Avertissement | Mot de passe du menu vide. |
| `NTL-LBOO-104` | Information | Mot de passe du menu avec un clavier autre que QWERTY, le seul que GRUB connaisse. |
| `NTL-LBOO-105` | Information | Fond du menu donné avec un thème, qui a le sien. |
| `NTL-LBOO-106` | Information | Images d'un menu qui reste caché. |
| `NTL-LBOO-107` | Avertissement | Logo ou thème d'un écran de démarrage qu'un réglage retire. |
| `NTL-LDEV-101` | Erreur | Nom d'imprimante manquant ou impossible. |
| `NTL-LDEV-102` | Erreur | Deux imprimantes du même nom. |
| `NTL-LDEV-103` | Erreur | Adresse de l'imprimante manquante ou impossible. |
| `NTL-LDEV-104` | Erreur | Mot de passe écrit dans l'adresse de l'imprimante. |
| `NTL-LDEV-105` | Avertissement | Protocole d'impression que CUPS ne connaît pas seul. |
| `NTL-LDEV-106` | Avertissement | Fichier `.ppd` et modèle donnés tous les deux. |
| `NTL-LDEV-107` | Erreur | Option d'imprimante sans la forme `NOM=VALEUR`. |
| `NTL-LDEV-108` | Erreur | Utilisateur ou groupe impossible. |
| `NTL-LDEV-109` | Avertissement | Utilisateurs refusés sans effet : une liste d'autorisés décide. |
| `NTL-LDEV-110` | Erreur | Pilote automatique demandé avec un protocole qui n'en a pas. |
| `NTL-LDEV-111` | Erreur | Compte de l'imprimante manquant. |
| `NTL-LDEV-112` | Avertissement | Compte sans effet avec le protocole de l'imprimante. |
| `NTL-LDEV-113` | Avertissement | Impression avec un ticket Kerberos sans jonction à un domaine. |
| `NTL-LDEV-114` | Avertissement | Plusieurs imprimantes par défaut. |
| `NTL-LDEV-115` | Avertissement | Imprimantes ajoutées, mais un réglage arrête l'impression. |
| `NTL-LDEV-116` | Avertissement | Imprimante partagée derrière un pare-feu fermé, celui du preset ou celui de Fedora, Red Hat et openSUSE. |
| `NTL-LDEV-121` | Erreur | Adresse du partage manquante ou impossible. |
| `NTL-LDEV-122` | Erreur | Dossier du partage impossible. |
| `NTL-LDEV-123` | Avertissement | Partage qui cacherait un dossier du système. |
| `NTL-LDEV-124` | Erreur | Deux partages dans le même dossier. |
| `NTL-LDEV-125` | Avertissement | Compte sans effet avec NFS, ou compte de l'adresse avec un ticket Kerberos. |
| `NTL-LDEV-126` | Erreur | Options de montage sur plusieurs lignes. |
| `NTL-LDEV-127` | Erreur | Nom de groupe impossible. |
| `NTL-LDEV-128` | Erreur | Version du protocole impossible. |
| `NTL-LDEV-129` | Avertissement | Signet pour une image sans bureau. |
| `NTL-LDEV-130` | Erreur | Compte du partage manquant. |
| `NTL-LDEV-131` | Avertissement | Partage ouvert avec un ticket Kerberos sans jonction à un domaine. |
| `NTL-LDEV-132` | Erreur | Mot de passe écrit dans l'adresse du partage. |
| `NTL-LDEV-133` | Erreur | L'adresse du partage nomme un autre compte que son champ. |
| `NTL-LDEV-134` | Avertissement | Groupe sans effet avec NFS ou un ticket Kerberos : le serveur décide. |
| `NTL-LDEV-135` | Avertissement | Mot de passe dans les options de montage, lisible par tous. |
| `NTL-LDOM-101` | Erreur | Nom du domaine manquant ; pour LDAP, base de recherche et serveurs manquants aussi. |
| `NTL-LDOM-102` | Erreur | Nom du domaine ou du contrôleur invalide. |
| `NTL-LDOM-103` | Avertissement | Domaine sur un seul niveau. |
| `NTL-LDOM-104` | Erreur | Nom court du domaine impossible. |
| `NTL-LDOM-105` | Erreur | Unité d'organisation invalide. |
| `NTL-LDOM-106` | Avertissement | Unité d'organisation d'un autre domaine, ou sans effet. |
| `NTL-LDOM-107` | Avertissement | Contrôleur donné par son adresse. |
| `NTL-LDOM-108` | Erreur | Serveur DNS invalide. |
| `NTL-LDOM-109` | Erreur | Compte de jonction manquant. |
| `NTL-LDOM-110` | Erreur | Mot de passe du compte de jonction manquant. |
| `NTL-LDOM-111` | Information | Compte d'ordinateur à réinitialiser dans l'annuaire. |
| `NTL-LDOM-112` | Erreur | Fichier de clés manquant. |
| `NTL-LDOM-113` | Avertissement | Jonction à un autre moment que celui demandé. |
| `NTL-LDOM-114` | Erreur | Utilisateur ou groupe impossible. |
| `NTL-LDOM-115` | Avertissement | Stratégies de groupe sans effet. |
| `NTL-LDOM-116` | Erreur | Dossier personnel ou interpréteur impossible. |
| `NTL-LDOM-117` | Avertissement | Ligne sans « = », ignorée. |
| `NTL-LDOM-118` | Erreur | Arguments de jonction impossibles. |
| `NTL-LDOM-119` | Avertissement | Nombre de tentatives ou délai ramené aux limites. |
| `NTL-LDOM-120` | Erreur | Nom d'ordinateur manquant ou variable alors que son compte ne vaut que pour lui. |
| `NTL-LDOM-121` | Avertissement | Aucun nom d'ordinateur choisi : même compte pour tous les postes. |
| `NTL-LDOM-122` | Avertissement | Nom tiré au hasard et jonction à la fin de l'installation. |
| `NTL-LDOM-123` | Avertissement | Nom d'ordinateur de plus de 15 caractères. |
| `NTL-LDOM-124` | Avertissement | Mot de passe à usage unique avec winbind. |
| `NTL-LDOM-125` | Avertissement | Client FreeIPA absent des dépôts officiels du système. |
| `NTL-LDOM-126` | Erreur | Base de recherche LDAP invalide. |
| `NTL-LDOM-127` | Erreur | Serveur LDAP ou Kerberos invalide. |
| `NTL-LDOM-128` | Avertissement | Annuaire LDAP lu en clair, avec le mot de passe du compte de lecture s'il y en a un. |
| `NTL-LDOM-129` | Avertissement | Certificat du serveur LDAP non vérifié. |
| `NTL-LDOM-130` | Avertissement | Compte de lecture sans mot de passe, ou l'inverse : lecture anonyme. |
| `NTL-LDOM-131` | Erreur | Fichier avec une clé privée au lieu du certificat de l'autorité. |
| `NTL-LDOM-132` | Avertissement | Compte de lecture sans son nom complet. |
| `NTL-LDOM-133` | Avertissement | Filtre LDAP sans effet, ou parenthèse manquante. |
| `NTL-LDOM-134` | Avertissement | Winbind sans effet avec FreeIPA et LDAP. |
| `NTL-LDOM-135` | Erreur | Domaine Kerberos invalide. |
| `NTL-LDSK-101` | Erreur | Environnement de bureau impossible. |
| `NTL-LDSK-102` | Avertissement | Environnement installé et retiré. |
| `NTL-LDSK-103` | Erreur | Session impossible. |
| `NTL-LDSK-104` | Erreur | Compte de la session automatique impossible. |
| `NTL-LDSK-105` | Avertissement | Compte de la session automatique retiré par le preset. |
| `NTL-LDSK-106` | Avertissement | Fichier sans extension d'image. |
| `NTL-LDSK-107` | Erreur | Nom de thème impossible. |
| `NTL-LDSK-108` | Erreur | Nom d'application impossible. |
| `NTL-LDSK-109` | Erreur | Type de fichier incorrect. |
| `NTL-LDSK-110` | Erreur | Raccourci sans nom, ou cible incorrecte. |
| `NTL-LDSK-111` | Avertissement | Raccourci ni dans le menu, ni sur le bureau, ni à l'ouverture de session. |
| `NTL-LDSK-112` | Erreur | Police non indiquée. |
| `NTL-LDSK-113` | Erreur | Clé dconf incorrecte. |
| `NTL-LDSK-114` | Erreur | Valeur dconf que GVariant ne sait pas lire : elle empêcherait de compiler toute la base. |
| `NTL-LDSK-115` | Avertissement | Clé dconf donnée plusieurs fois. |
| `NTL-LDSK-116` | Avertissement | Réglages du bureau pour une image de serveur sans environnement à installer. |
| `NTL-LDSK-117` | Avertissement | Image des comptes sans extension d'image. |
| `NTL-LDSK-118` | Erreur | Programme de session impossible : ce n'est pas un nom de fichier. |
| `NTL-LFBT-101` | Erreur | Attente du réseau négative. |
| `NTL-LFBT-102` | Erreur | Nombre de redémarrages négatif. |
| `NTL-LFIC-101` | Erreur | Chemin incorrect dans l'image. |
| `NTL-LFIC-102` | Avertissement | Élément essentiel au système retiré. |
| `NTL-LFIC-103` | Avertissement | Ligne « ! » sans effet : aucune ligne placée avant elle ne retire ce qu'elle garde. |
| `NTL-LFIC-104` | Erreur | Droits incorrects. |
| `NTL-LFIC-105` | Erreur | Propriétaire incorrect. |
| `NTL-LFIC-106` | Erreur | Fichier à copier non indiqué. |
| `NTL-LFIC-107` | Avertissement | Chemin sous `/proc`, `/sys`, `/dev` ou `/run` : il disparaît au démarrage. |
| `NTL-LFIC-108` | Erreur | Texte recherché non indiqué. |
| `NTL-LFIC-109` | Erreur | Expression régulière incorrecte. |
| `NTL-LFIC-110` | Erreur | Destination de lien absente, ou lien vers lui-même. |
| `NTL-LFIC-111` | Avertissement | Ni droits ni propriétaire à changer. |
| `NTL-LFIC-112` | Avertissement | Même chemin ajouté plusieurs fois. |
| `NTL-LFLT-101` | Erreur | Identifiant Flatpak impossible. |
| `NTL-LFLT-102` | Erreur | Dépôt Flatpak sans nom ou sans adresse. |
| `NTL-LFLT-103` | Avertissement | Application Flatpak retirée et ajoutée. |
| `NTL-LFLT-104` | Erreur | Fichier qui n'est ni un `.flatpak` ni un `.flatpakref`. |
| `NTL-LFLT-105` | Avertissement | Dépôt Flatpak sans clé. |
| `NTL-LFLT-106` | Avertissement | Application Flatpak ajoutée à une image sans dépôt Flatpak. |
| `NTL-LIMG-101` | Avertissement | Variante absente de l'image. |
| `NTL-LIMG-102` | Avertissement | Langue absente de l'image. |
| `NTL-LIMG-103` | Avertissement | Image sans session live. |
| `NTL-LIMG-104` | Avertissement | Aucun système de l'image n'est choisi. |
| `NTL-LIMG-105` | Avertissement | Toutes les variantes seraient retirées. |
| `NTL-LIMG-106` | Avertissement | La couche des autres langues est retirée : l'installation dans une autre langue échouera. |
| `NTL-LIMG-107` | Information | Couche d'une variante retirée, gardée pour la session live. |
| `NTL-LINS-101` | Erreur | Installation sans nom dans le menu. |
| `NTL-LINS-102` | Erreur | Taille de partition impossible. |
| `NTL-LINS-103` | Erreur | Nom impossible pour LVM. |
| `NTL-LINS-104` | Erreur | Pas assez de disques pour ce RAID. |
| `NTL-LINS-105` | Erreur | RAID et contenu à garder sur les mêmes disques. |
| `NTL-LINS-106` | Erreur | Aucune partition « / ». |
| `NTL-LINS-107` | Erreur | Point de montage vide ou impossible. |
| `NTL-LINS-108` | Erreur | Point de montage donné deux fois. |
| `NTL-LINS-109` | Erreur | Partition à garder non désignée. |
| `NTL-LINS-110` | Avertissement | Phrase de passe du disque lisible sur le support. |
| `NTL-LINS-111` | Avertissement | Réglage du chiffrement sans effet : le disque n'est pas chiffré. |
| `NTL-LINS-112` | Avertissement | TPM sans phrase de passe : le disque ne sera pas chiffré. |
| `NTL-LINS-113` | Avertissement | Aucun compte : personne ne pourra ouvrir de session. |
| `NTL-LINS-114` | Avertissement | L'installeur de cette image n'accepte pas de réponses de NTLike. |
| `NTL-LINS-115` | Avertissement | Partition sur un disque qui n'est pas choisi. |
| `NTL-LINS-116` | Erreur | Deux partitions, ou une partition et le groupe LVM, prennent tout le reste d'un disque. |
| `NTL-LINS-117` | Avertissement | Système de fichiers inconnu de NTLike. |
| `NTL-LINS-118` | Avertissement | Partition gardée d'un disque chiffré : elle reste en clair. |
| `NTL-LINS-119` | Avertissement | Chargeur de démarrage demandé sur une partition à un installeur qui n'accepte qu'un disque. |
| `NTL-LINS-120` | Avertissement | L'installeur demandera où s'installer. |
| `NTL-LINS-121` | Avertissement | L'installeur de Debian, de Linux Mint et des anciens Ubuntu Desktop ne partitionne que le premier disque. |
| `NTL-LINS-122` | Erreur | L'installeur de l'image ne sait pas créer ce volume ZFS : Debian, Linux Mint et anciens Ubuntu Desktop ; ailleurs, groupe LVM, partition gardée, chiffrement de plusieurs disques ou partitions. |
| `NTL-LINS-123` | Erreur | L'installeur de l'image ne sait pas créer de RAID. |
| `NTL-LINS-124` | Avertissement | Disque du chargeur de démarrage sans effet en UEFI (AutoYaST, archinstall). |
| `NTL-LINS-125` | Erreur | Compte dont le nom n'a que des chiffres : Fedora, openSUSE, SUSE et Arch le refusent. |
| `NTL-LINS-126` | Avertissement | Étiquette trop longue pour son système de fichiers : elle sera coupée. |
| `NTL-LINS-127` | Avertissement | Chargeur de démarrage demandé sur un seul disque d'un RAID : le poste ne démarrera plus sans lui. |
| `NTL-LINS-130` | Avertissement | L'installeur d'Ubuntu ne remplit pas le disque de données aléatoires. |
| `NTL-LINS-131` | Avertissement | Compte au premier démarrage demandé à un installeur sans assistant. |
| `NTL-LINS-132` | Avertissement | L'installeur d'Ubuntu pose toujours le chargeur de démarrage. |
| `NTL-LINS-133` | Avertissement | `cloud-init` est retiré : certaines clés d'autoinstall n'auront aucun effet. |
| `NTL-LINS-134` | Erreur | L'installeur Debian ne sait pas chiffrer un RAID. |
| `NTL-LINS-135` | Avertissement | Réglage sans effet avec ZFS : l'installeur d'Ubuntu garde sa propre disposition sur un disque seul. |
| `NTL-LINS-136` | Avertissement | Partition EFI de moins de 35 Mo : l'installeur de Debian la refuse, elle en fera 35. |
| `NTL-LINS-137` | Avertissement | Étiquette donnée deux fois : l'installeur de Debian s'arrêterait, une seule partition la portera. |
| `NTL-LINS-140` | Erreur | L'installeur de Fedora et de Red Hat ne sait pas créer de volume ZFS ou JFS. |
| `NTL-LINS-141` | Avertissement | Btrfs ou F2FS demandé à une distribution dont le noyau ne l'a pas. |
| `NTL-LINS-142` | Avertissement | Installation sans réseau d'une image qui ne porte aucun paquet. |
| `NTL-LINS-143` | Avertissement | Pilotes propriétaires et codecs demandés à l'installeur de Fedora ou de Red Hat. |
| `NTL-LINS-144` | Avertissement | « / » ou `/boot` que le chargeur de démarrage de Fedora ou de Red Hat ne lit pas (LVM, RAID, F2FS ou chiffrement, sans `/boot` lisible). |
| `NTL-LINS-145` | Avertissement | Image de Red Hat sans paquets, sans miroir ni enregistrement : l'installation s'arrêtera. |
| `NTL-LINS-146` | Avertissement | Partition « / » gardée : l'installeur de Fedora et de Red Hat refuse une racine qui n'est pas vide. |
| `NTL-LINS-150` | Erreur | L'installeur d'openSUSE et de SUSE ne sait pas créer de volume ZFS, F2FS ou JFS. |
| `NTL-LINS-151` | Avertissement | Installation sans réseau d'une image d'openSUSE ou de SUSE qui ne porte aucun paquet. |
| `NTL-LINS-152` | Erreur | `extra` n'est pas un objet JSON (Agama) ou des sections XML (AutoYaST). |
| `NTL-LINS-153` | Avertissement | Pilotes propriétaires et codecs demandés à l'installeur d'openSUSE ou de SUSE. |
| `NTL-LINS-154` | Avertissement | Mises à jour demandées à SUSE Linux Enterprise sans dépôt ni enregistrement. |
| `NTL-LINS-155` | Avertissement | Micrologiciel choisi pour un installeur qui suit toujours celui du poste (AutoYaST, Agama). |
| `NTL-LINS-156` | Avertissement | Image de SUSE Linux Enterprise sans paquets, sans miroir ni enregistrement : l'installation s'arrêtera. |
| `NTL-LINS-160` | Erreur | Volume ZFS demandé pour Arch, qui ne l'a pas dans ses dépôts. |
| `NTL-LINS-161` | Avertissement | Installation d'Arch sans réseau : l'image ne porte aucun paquet. |
| `NTL-LINS-162` | Erreur | `extra` n'est pas un objet JSON (archinstall). |
| `NTL-LINS-163` | Avertissement | Bureau que l'archinstall de l'image ne connaît pas. |
| `NTL-LINS-164` | Avertissement | Pilotes propriétaires demandés à archinstall, qui n'en ajoute pas. |
| `NTL-LKRN-101` | Erreur | Noyau à ajouter ou à retirer impossible. |
| `NTL-LKRN-102` | Avertissement | Tous les noyaux sont retirés et aucun n'est ajouté. |
| `NTL-LKRN-103` | Erreur | Paramètre du noyau vide, sur plusieurs lignes ou avec un guillemet non fermé. |
| `NTL-LKRN-104` | Avertissement | Paramètre du noyau ajouté et retiré. |
| `NTL-LKRN-105` | Erreur | Nom de module impossible. |
| `NTL-LKRN-106` | Avertissement | Module chargé et bloqué. |
| `NTL-LKRN-107` | Erreur | Options d'un module vides ou sur plusieurs lignes. |
| `NTL-LKRN-108` | Erreur | Pilote sans fichier ni paquet, ou paquet impossible. |
| `NTL-LKRN-109` | Avertissement | Paquet d'une autre famille de distributions. |
| `NTL-LKRN-110` | Avertissement | Pilotes recommandés demandés hors d'Ubuntu et de ses dérivées. |
| `NTL-LKRN-111` | Erreur | Clé ou mot de passe d'inscription sans certificat. |
| `NTL-LKRN-112` | Erreur | Microprogramme non indiqué. |
| `NTL-LKRN-113` | Avertissement | Programme d'installation ou pilote Windows donné comme pilote. |
| `NTL-LKRN-114` | Avertissement | Clé de signature et image sans système racine : les pilotes ne sont pas signés. |
| `NTL-LKRN-115` | Information | Clé de signature sans pilote à signer. |
| `NTL-LMED-101` | Erreur | Attente du menu impossible. |
| `NTL-LMED-102` | Erreur | Fichier à copier non indiqué. |
| `NTL-LMED-103` | Erreur | Chemin de destination impossible. |
| `NTL-LMED-104` | Erreur | Chemin à retirer impossible. |
| `NTL-LMED-105` | Avertissement | Le retrait d'un dossier empêche le support de démarrer ou d'installer. |
| `NTL-LMED-106` | Erreur | Paramètre du noyau vide, sur plusieurs lignes, avec un guillemet non fermé, ou « --- ». |
| `NTL-LMED-107` | Erreur | Entrée du menu non indiquée. |
| `NTL-LMED-108` | Erreur | Commande au démarrage vide. |
| `NTL-LMED-109` | Avertissement | Entrée par défaut absente du menu de l'image. |
| `NTL-LMED-110` | Avertissement | Entrée à retirer absente du menu de l'image. |
| `NTL-LMED-111` | Avertissement | Toutes les entrées qui démarrent l'image sont retirées. |
| `NTL-LMED-112` | Erreur | Étiquette de l'ISO de plus de 32 caractères, ou avec un accent. |
| `NTL-LMED-113` | Avertissement | Étiquette écrite sans ses espaces ni ses signes : les menus de l'image cherchent leur support par ce nom. |
| `NTL-LMED-114` | Erreur | Paquet à joindre au support impossible. |
| `NTL-LMED-115` | Avertissement | Noyau ajouté demandé pour le support, sans noyau ajouté. |
| `NTL-LMED-116` | Avertissement | Aucun résultat : ni ISO, ni disque, ni archive, ni contenu, ni image FOG. |
| `NTL-LMED-117` | Avertissement | Commandes au démarrage d'une image qui n'a pas de session live. |
| `NTL-LMED-118` | Avertissement | Présentation de l'installeur hors d'Ubuntu Desktop depuis 23.04. |
| `NTL-LMED-119` | Avertissement | Paquets joints demandés pour une image sans support où les mettre : Fedora live, Arch, archive, disque. |
| `NTL-LMED-120` | Avertissement | Ubuntu, Debian : le retrait emporte le noyau ou le chargeur que l'installeur prend sur le support ; il lui faudra Internet. |
| `NTL-LNET-101` | Erreur | Carte réseau sans nom. |
| `NTL-LNET-102` | Erreur | Nom de carte impossible. |
| `NTL-LNET-103` | Avertissement | Carte réglée deux fois. |
| `NTL-LNET-104` | Erreur | Adresse sans préfixe, ou invalide. |
| `NTL-LNET-105` | Avertissement | Adresse IPv6 alors qu'IPv6 est désactivé. |
| `NTL-LNET-106` | Avertissement | Carte sans aucune adresse. |
| `NTL-LNET-107` | Erreur | Passerelle invalide. |
| `NTL-LNET-108` | Erreur | Serveur DNS invalide. |
| `NTL-LNET-109` | Erreur | Domaine de recherche invalide. |
| `NTL-LNET-110` | Erreur | Numéro de VLAN hors de 1 à 4094. |
| `NTL-LNET-111` | Erreur | MTU hors de 68 à 65535. |
| `NTL-LNET-112` | Erreur | Nom du réseau Wi-Fi absent ou trop long. |
| `NTL-LNET-113` | Avertissement | Wi-Fi protégé sans clé. |
| `NTL-LNET-114` | Avertissement | Wi-Fi d'entreprise sans identifiant. |
| `NTL-LNET-115` | Avertissement | Serveur d'authentification du Wi-Fi non vérifié. |
| `NTL-LNET-116` | Erreur | Wi-Fi par certificat, sans certificat. |
| `NTL-LNET-120` | Erreur | Format de connexion importée inconnu. |
| `NTL-LNET-130` | Avertissement | Ligne hosts sans adresse ou sans nom. |
| `NTL-LNET-140` | Erreur | Adresse de proxy invalide. |
| `NTL-LNET-141` | Avertissement | Mot de passe du proxy lisible sur le poste. |
| `NTL-LNET-142` | Erreur | Adresse du script de proxy invalide. |
| `NTL-LNET-143` | Erreur | Exception de proxy invalide. |
| `NTL-LOUT-101` | Erreur | Taille du disque impossible. |
| `NTL-LOUT-102` | Erreur | Taille de la partition d'échange impossible. |
| `NTL-LOUT-103` | Avertissement | Système de fichiers qu'un disque produit n'a pas : ext4 à la place. |
| `NTL-LOUT-104` | Avertissement | Partitions de l'installation que le disque ne reprend pas toutes. |
| `NTL-LOUT-105` | Avertissement | Ni disque ni archive : l'image installe son système. |
| `NTL-LOUT-106` | Avertissement | Système absent de l'image. |
| `NTL-LOUT-107` | Avertissement | Nom de distribution que Windows peut refuser. |
| `NTL-LOUT-108` | Avertissement | Icône WSL qui n'est pas un `.ico`. |
| `NTL-LOUT-109` | Erreur | Taille des parties impossible. |
| `NTL-LOUT-110` | Information | Disque chiffré : le fichier prend toute sa taille. |
| `NTL-LOUT-111` | Erreur | Disque plus petit que ses partitions. |
| `NTL-LOUT-112` | Avertissement | Contenu demandé pour une image qui n'est pas une ISO. |
| `NTL-LOUT-113` | Avertissement | Aucun compte sur le disque. |
| `NTL-LOUT-114` | Avertissement | Copie d'une image de disque : ses partitions restent, et le chiffrement, le système de fichiers, l'échange ou le démarrage demandés sont sans effet. |
| `NTL-LPKG-101` | Erreur | Nom de paquet impossible. |
| `NTL-LPKG-102` | Avertissement | Paquet retiré et ajouté. |
| `NTL-LPKG-103` | Erreur | Groupe de paquets inconnu. |
| `NTL-LPKG-104` | Avertissement | Groupe sans contenu pour cette image. |
| `NTL-LPKG-105` | Avertissement | Paquet bloqué et ajouté. |
| `NTL-LPKG-106` | Avertissement | Retrait qui empêche une fonction importante ; il est fait quand même. |
| `NTL-LPKG-107` | Erreur | Fichier qui n'est pas un paquet de cette distribution. |
| `NTL-LPKG-108` | Erreur | Chemin incorrect dans les fichiers refusés. |
| `NTL-LPKG-109` | Erreur | Code de langue impossible. |
| `NTL-LPKG-110` | Avertissement | Arch : ajout sans mise à jour complète. |
| `NTL-LPKG-111` | Avertissement | Arch, openSUSE Tumbleweed : correctifs de sécurité seuls demandés. |
| `NTL-LPKG-112` | Avertissement | Autres langues retirées sans langue choisie : seul l'anglais reste. |
| `NTL-LPKG-113` | Avertissement | Paquet absent des dépôts, une fois ceux-ci lus (« Rechercher… », `ntlike image search`). |
| `NTL-LPKG-114` | Avertissement | Logiciel dont le paquet est absent des dépôts lus. |
| `NTL-LREP-101` | Erreur | Nom de dépôt impossible. |
| `NTL-LREP-102` | Erreur | Deux dépôts du même nom. |
| `NTL-LREP-103` | Erreur | Adresse de dépôt ou de miroir absente ou impossible. |
| `NTL-LREP-104` | Erreur | Dépôt d'un format que l'image ne lit pas (`.repo` pour deb, PPA hors d'Ubuntu…). |
| `NTL-LREP-105` | Avertissement | PPA d'Ubuntu ajouté à Debian. |
| `NTL-LREP-106` | Avertissement | Adresse de dépôt ajoutée deux fois. |
| `NTL-LREP-107` | Erreur | Empreinte de clé impossible. |
| `NTL-LREP-108` | Avertissement | Dépôt sans clé : ses paquets ne sont pas vérifiés. |
| `NTL-LREP-109` | Avertissement | Clé de dépôt acceptée sans empreinte attendue. |
| `NTL-LREP-110` | Erreur | Suite, section ou architecture impossible. |
| `NTL-LREP-111` | Avertissement | Sections demandées pour une image sans dépôt deb. |
| `NTL-LSCR-101` | Erreur | Script sans contenu ni fichier. |
| `NTL-LSCR-102` | Erreur | Guillemet ou apostrophe non fermé dans les arguments d'un script. |
| `NTL-LSCR-103` | Avertissement | Arguments secrets d'un script de première session : chaque utilisateur du poste peut les lire. |
| `NTL-LSCR-104` | Avertissement | Conditions sans effet au moment choisi. |
| `NTL-LSCR-105` | Avertissement | Redémarrage sans effet au moment choisi. |
| `NTL-LSCR-106` | Erreur | Délai négatif. |
| `NTL-LSCR-107` | Avertissement | Script du système qui construit, pour une image sans système racine : non exécuté. |
| `NTL-LSCR-108` | Erreur | Code de sortie impossible. |
| `NTL-LSCR-109` | Avertissement | `{secret}` dans les arguments, sans arguments secrets. |
| `NTL-LSCR-110` | Avertissement | Condition sur le numéro de build d'un script : propre à Windows, ignorée. |
| `NTL-LSEC-101` | Erreur | Port du pare-feu invalide, règle sans port ni adresse, ou port d'un protocole qui n'en a pas. |
| `NTL-LSEC-102` | Erreur | Protocole inconnu. |
| `NTL-LSEC-103` | Erreur | Origine d'une règle invalide. |
| `NTL-LSEC-104` | Information | Règles alors que le pare-feu est arrêté. |
| `NTL-LSEC-105` | Avertissement | Pare-feu actif sans règle pour le port de SSH. |
| `NTL-LSEC-106` | Erreur | Destination d'une règle invalide. |
| `NTL-LSEC-107` | Erreur | Origine et destination de familles différentes (IPv4 et IPv6). |
| `NTL-LSEC-108` | Avertissement | Sorties à refuser alors que le pare-feu n'est pas activé. |
| `NTL-LSEC-109` | Avertissement | Le pare-feu ferme en sortie ce dont le preset a besoin : DNS, heure, domaine ou annuaire, abonnement, dépôts, FOG, partages, imprimantes, proxy. |
| `NTL-LSEC-110` | Erreur | Port SSH invalide. |
| `NTL-LSEC-111` | Erreur | Utilisateur ou groupe SSH invalide. |
| `NTL-LSEC-112` | Avertissement | SSH sans mot de passe, et aucun compte n'a de clé, ni `root` s'il peut entrer. |
| `NTL-LSEC-120` | Erreur | Clé privée au lieu d'un certificat. |
| `NTL-LSET-101` | Erreur | Réglage absent du catalogue. |
| `NTL-LSET-102` | Erreur | Valeur impossible, ou manquante, pour ce réglage. |
| `NTL-LSET-103` | Avertissement | Valeur hors de l'intervalle habituel. |
| `NTL-LSET-104` | Avertissement | Le réglage n'attend pas de valeur. |
| `NTL-LSET-105` | Avertissement | Réglage en double. |
| `NTL-LSET-106` | Avertissement | Réglages contradictoires. |
| `NTL-LSET-107` | Avertissement | Le réglage ne concerne pas cette distribution. |
| `NTL-LSET-108` | Erreur | Paramètre du noyau impossible. |
| `NTL-LSET-109` | Erreur | Chemin du fichier incorrect. |
| `NTL-LSET-110` | Erreur | Clé vide. |
| `NTL-LSET-111` | Erreur | Texte sur plusieurs lignes. |
| `NTL-LSET-112` | Erreur | Nom de variable impossible. |
| `NTL-LSET-113` | Erreur | Limite impossible. |
| `NTL-LSET-114` | Erreur | Règle de fichiers temporaires impossible. |
| `NTL-LSET-115` | Avertissement | Signe inhabituel entre la clé et la valeur. |
| `NTL-LSNP-101` | Erreur | Nom de snap impossible. |
| `NTL-LSNP-102` | Avertissement | Snap retiré et ajouté. |
| `NTL-LSNP-103` | Avertissement | Snaps ajoutés alors que snapd est retiré. |
| `NTL-LSNP-104` | Avertissement | Snap de l'ordinateur sans son fichier `.assert`. |
| `NTL-LSOF-101` | Erreur | Logiciel sans source. |
| `NTL-LSOF-102` | Erreur | Format de paquet d'une autre famille. |
| `NTL-LSOF-103` | Avertissement | Adresse http sans empreinte. |
| `NTL-LSOF-104` | Erreur | Identifiants dans l'adresse. |
| `NTL-LSOF-105` | Erreur | Empreinte SHA-256 invalide. |
| `NTL-LSOF-106` | Erreur | Dossier de destination non absolu. |
| `NTL-LSOF-107` | Information | Snap demandé pendant la construction : installé au premier démarrage. |
| `NTL-LSOF-108` | Information | Installateur sans argument. |
| `NTL-LSOF-109` | Avertissement | Dossier entier demandé pour une adresse. |
| `NTL-LSOF-110` | Erreur | Délai négatif. |
| `NTL-LSOF-111` | Avertissement | Conditions sans effet pendant la construction. |
| `NTL-LSOF-112` | Avertissement | Condition sur le numéro de build de Windows. |
| `NTL-LSOF-113` | Avertissement | Arguments secrets lisibles dans l'image. |
| `NTL-LSOF-114` | Avertissement | Logiciel en snapin seulement, sans snapin demandé dans l'intégration FOG. |
| `NTL-LSUB-101` | Avertissement | Abonnement sans clé ni compte : aucun enregistrement. |
| `NTL-LSUB-102` | Erreur | Clé d'activation Red Hat sans organisation. |
| `NTL-LSUB-103` | Erreur | Compte Red Hat sans mot de passe, ou mot de passe sans compte. |
| `NTL-LSUB-104` | Erreur | Adresse du serveur d'abonnement impossible. |
| `NTL-LSUB-105` | Avertissement | Abonnement sans objet pour cette distribution. |
| `NTL-LSUB-106` | Avertissement | Programme d'enregistrement retiré par le preset : le retrait l'emporte. |
| `NTL-LSUB-107` | Avertissement | Clé d'activation et compte Red Hat donnés : seule la clé sert. |
| `NTL-LSUB-108` | Avertissement | Champ sans effet pour cet éditeur, ou autorité de certification sans serveur. |
| `NTL-LSUB-109` | Erreur | Nom de service, de dépôt ou de module impossible. |
| `NTL-LSUB-110` | Avertissement | Service, dépôt ou module activé et désactivé : il reste activé. |
| `NTL-LSUB-111` | Avertissement | Serveur Satellite sans son autorité de certification. |
| `NTL-LSUB-112` | Avertissement | Enregistrement à la fin de l'installation d'une image sans installeur : fait au premier démarrage. |
| `NTL-LSUB-113` | Avertissement | Paquets ajoutés à la construction, avant que les dépôts de l'éditeur s'ouvrent. |
| `NTL-LSUB-114` | Avertissement | L'installeur a besoin de la clé pour trouver ses paquets : elle est lisible sur le support. |
| `NTL-LSUB-115` | Avertissement | Autorité de certification que l'installeur de SUSE ne reçoit pas. |
| `NTL-LSVC-101` | Erreur | Nom d'unité impossible. |
| `NTL-LSVC-102` | Avertissement | Unité activée et désactivée ou bloquée. |
| `NTL-LSVC-103` | Avertissement | Service essentiel désactivé ou bloqué. |
| `NTL-LSVC-104` | Avertissement | Unité ou tâche en double. |
| `NTL-LSVC-105` | Erreur | Contenu d'unité sans section. |
| `NTL-LSVC-106` | Erreur | Nom de tâche impossible. |
| `NTL-LSVC-107` | Erreur | Moment d'une tâche impossible. |
| `NTL-LSVC-108` | Erreur | Tâche sans commande. |
| `NTL-LSVC-109` | Erreur | Cible de démarrage impossible. |
| `NTL-LSVC-110` | Avertissement | Une prise, une minuterie ou un chemin démarrera encore le service. |
| `NTL-LSVC-111` | Erreur | Compte d'une tâche impossible. |
| `NTL-LSYS-101` | Erreur | Nom d'ordinateur impossible. |
| `NTL-LSYS-102` | Erreur | Langue impossible. |
| `NTL-LSYS-103` | Erreur | Clavier impossible. |
| `NTL-LSYS-104` | Avertissement | Variante de clavier sans clavier. |
| `NTL-LSYS-105` | Erreur | Fuseau horaire impossible. |
| `NTL-LSYS-106` | Erreur | Serveur de temps impossible. |
| `NTL-LSYS-107` | Erreur | Nom de compte ou de groupe impossible. |
| `NTL-LSYS-108` | Avertissement | Nom refusé par certaines distributions. |
| `NTL-LSYS-109` | Avertissement | Compte en double. |
| `NTL-LSYS-110` | Erreur | Numéro de compte ou de groupe impossible. |
| `NTL-LSYS-111` | Erreur | Numéro donné à deux comptes. |
| `NTL-LSYS-112` | Erreur | Dossier personnel ou interpréteur incorrect. |
| `NTL-LSYS-113` | Erreur | Nom affiché impossible. |
| `NTL-LSYS-114` | Avertissement | Compte sans mot de passe. |
| `NTL-LSYS-115` | Avertissement | Aucun mot de passe à changer. |
| `NTL-LSYS-116` | Erreur | Clé SSH privée ou sur plusieurs lignes. |
| `NTL-LSYS-117` | Avertissement | Clé SSH d'une forme inconnue. |
| `NTL-LSYS-118` | Avertissement | Compte root retiré. |
| `NTL-LSYS-119` | Avertissement | Aucun administrateur : ni compte, ni root. |
| `NTL-LSYS-120` | Avertissement | Root ouvert sans mot de passe. |
| `NTL-LSYS-121` | Avertissement | Règle sudo que `visudo` refusera. |
| `NTL-LSYS-122` | Avertissement | Compte que son nom rend administrateur. |
| `NTL-LSYS-123` | Avertissement | Image d'un compte sans extension d'image. |
| `NTL-LSYS-124` | Avertissement | Image d'un compte de service, qu'aucun écran ne montre. |
| `NTL-LSYS-125` | Avertissement | Fuseau horaire que tz database n'a pas. |
