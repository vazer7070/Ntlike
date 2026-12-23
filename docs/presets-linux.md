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
| `variants` | Variantes modifiées, par identifiant ; vide = toutes. |
| `languages` | Langues gardées quand l'image les livre en couches séparées ; vide = toutes, dans un seul système. |
| `removeOthers` | Retire de l'image les variantes et les langues non choisies. |
| `modifyLive` | Applique aussi les modifications à la session live. |

#### `linux.repositories` : dépôts de paquets et leurs clés

| Propriété | Rôle |
|---|---|
| `add` | Dépôts ajoutés. |
| `add[].name` | Nom du fichier du dépôt, sans extension. |
| `add[].url` | Adresse du dépôt, ou `ppa:equipe/nom`. |
| `add[].suite` | Suite d'un dépôt deb (`noble`, `stable`) ; null = nom de code de l'image. Sans effet pour rpm. |
| `add[].components` | Sections d'un dépôt deb (`main`). |
| `add[].key` | Clé publique : fichier de l'ordinateur ou adresse https ; null = dépôt non signé. |
| `add[].priority` | Priorité des paquets de ce dépôt ; null = celle de la distribution. |
| `add[].buildOnly` | Le dépôt ne sert qu'à la construction et ne reste pas dans l'image. |
| `add[].enabled` | Pris en compte ; par défaut `true`. |
| `remove` | Dépôts retirés : nom de leur fichier ou partie de leur adresse, `*` accepté. |
| `disable` | Dépôts gardés mais désactivés, désignés de la même façon. |
| `mirror` | Adresse du miroir qui remplace celui de la distribution. |
| `components` | Sections activées dans les dépôts de la distribution (`universe`, `multiverse`, `non-free`). |

#### `linux.packages` : paquets retirés, ajoutés, mis à jour, retenus

| Propriété | Rôle |
|---|---|
| `removeGroups` | Groupes du catalogue à retirer, par identifiant. |
| `remove` | Paquets à retirer avec leurs réglages, `*` accepté ; ce qui dépend d'eux part aussi. |
| `removeOnly` | Paquets à retirer seuls : ce qui dépend d'eux reste. |
| `keep` | Paquets jamais retirés par conséquence. |
| `removeUnused` | Retire aussi les paquets devenus inutiles ; par défaut `true`. |
| `install` | Paquets à ajouter depuis les dépôts, avec une version facultative (`nom=version`). |
| `files` | Fichiers `.deb`, `.rpm`… de l'ordinateur, ou dossiers qui en contiennent. |
| `recommended` | Ajoute aussi les paquets recommandés ; null = choix de la distribution. |
| `upgrade` | Paquets mis à jour pendant la construction : `none` (par défaut), `security` (correctifs de sécurité seulement), `all`. |
| `hold` | Paquets gardés à leur version par les mises à jour du poste. |

#### `linux.snaps` : snaps retirés et ajoutés

| Propriété | Rôle |
|---|---|
| `remove` | Snaps à retirer. |
| `removeSnapd` | Retire tous les snaps, snapd compris, et empêche son retour. |
| `install` | Snaps à ajouter. |
| `install[].name` | Nom. |
| `install[].channel` | Canal (`latest/stable`) ; null = celui par défaut. |
| `install[].classic` | Confinement classique. |
| `install[].file` | Fichier `.snap` de l'ordinateur ; null = téléchargé du magasin. |

#### `linux.flatpaks` : applications Flatpak retirées et ajoutées

| Propriété | Rôle |
|---|---|
| `remove` | Applications à retirer, par identifiant. |
| `install` | Applications à ajouter, par identifiant (`org.videolan.VLC`). |
| `remotes` | Dépôts Flatpak ajoutés. |
| `remotes[].name` | Nom. |
| `remotes[].url` | Adresse du fichier `.flatpakrepo`. |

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
| `hostName` | Nom de l'ordinateur ; les jetons (`{SERIAL:8}`, `{MAC:6}`, `{RAND:4}`) sont calculés sur chaque poste. |
| `language` | Langue du système (`fr_FR.UTF-8`). |
| `locales` | Langues disponibles en plus. |
| `keyboardLayout` | Clavier (`fr`). |
| `keyboardVariant` | Variante du clavier (`oss`, `bepo`). |
| `timeZone` | Fuseau horaire (`Europe/Paris`). |
| `timeServers` | Serveurs de temps. |
| `accounts` | Comptes créés. |
| `accounts[].name` | Nom. |
| `accounts[].fullName` | Nom affiché. |
| `accounts[].password` | Mot de passe ; null = aucun, connexion par clé seulement. |
| `accounts[].administrator` | Peut administrer le poste (sudo). |
| `accounts[].passwordlessSudo` | Administre sans saisir de mot de passe. |
| `accounts[].groups` | Groupes supplémentaires. |
| `accounts[].sshKeys` | Clés SSH autorisées. |
| `accounts[].changePassword` | Change son mot de passe à la première ouverture de session. |
| `accounts[].uid` | Numéro ; null = le premier libre. |
| `accounts[].shell` | Interpréteur de commandes ; null = `/bin/bash`. |
| `accounts[].home` | Dossier personnel ; null = `/home/NOM`. |
| `accounts[].system` | Compte de service, sans ouverture de session. |
| `removeAccounts` | Comptes retirés, avec leur dossier. |
| `groups` | Groupes créés. |
| `groups[].name` | Nom. |
| `groups[].gid` | Numéro ; null = le premier libre. |
| `groups[].members` | Membres. |
| `rootPassword` | Mot de passe de root ; null = inchangé. |
| `lockRoot` | Verrouille (`true`) ou ouvre (`false`) le compte root ; null = inchangé. |
| `rootSshKeys` | Clés SSH autorisées pour root. |
| `sudoRules` | Lignes ajoutées aux règles sudo (`%support ALL=(ALL) NOPASSWD: /usr/bin/apt`). |

#### `linux.settings` : réglages du catalogue et valeurs libres

| Propriété | Rôle |
|---|---|
| `apply` | Réglages du catalogue à appliquer, par identifiant. |
| `sysctl` | Paramètres du noyau (`sysctl`). |
| `sysctl[].name` | Nom (`net.ipv4.ip_forward`). |
| `sysctl[].value` | Valeur. |
| `values` | Valeurs écrites dans un fichier de configuration à sections. |
| `values[].file` | Fichier de l'image (`/etc/systemd/logind.conf`). |
| `values[].section` | Section (`Login`) ; null = hors section. |
| `values[].key` | Clé. |
| `values[].value` | Valeur ; null = la clé est retirée. |
| `values[].separator` | Signe entre la clé et la valeur (`=`, ` = `, `:`, espace) ; par défaut `=`. |
| `environment` | Variables d'environnement de tous les utilisateurs. |
| `environment[].name` | Nom. |
| `environment[].value` | Valeur. |

#### `linux.services` : unités systemd

| Propriété | Rôle |
|---|---|
| `enable` | Unités démarrées avec le système. |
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
| `defaultTarget` | Démarrage du système : `graphical.target` ou `multi-user.target` ; null = inchangé. |

#### `linux.network` : interfaces, Wi-Fi, DNS, proxy

| Propriété | Rôle |
|---|---|
| `renderer` | Service qui configure le réseau : `automatic` (celui de l'image) (par défaut), `networkManager`, `networkd`. |
| `interfaces` | Cartes réseau configurées ; vide = adresse automatique, comme dans l'image. |
| `interfaces[].match` | Nom (`enp1s0`), motif (`en*`) ou adresse MAC. |
| `interfaces[].dhcp` | Adresse obtenue automatiquement ; par défaut `true`. |
| `interfaces[].addresses` | Adresses fixes, avec leur préfixe (`192.168.1.10/24`). |
| `interfaces[].gateways` | Passerelles, IPv4 et IPv6. |
| `interfaces[].dnsServers` | Serveurs DNS. |
| `interfaces[].searchDomains` | Domaines de recherche. |
| `interfaces[].mtu` | Taille maximale des trames. |
| `interfaces[].vlan` | Numéro du réseau virtuel (VLAN). |
| `interfaces[].wakeOnLan` | Réveil par le réseau. |
| `wifi` | Réseaux Wi-Fi connus. |
| `wifi[].ssid` | Nom du réseau. |
| `wifi[].security` | Protection d'un réseau Wi-Fi : `open`, `wpa2` (WPA2 personnel) (par défaut), `wpa3` (WPA3 personnel), `enterprise` (WPA entreprise, par identifiant et mot de passe (PEAP)), `enterpriseCertificate` (WPA entreprise, par certificat (EAP-TLS)). |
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
| `firewall.rules` | Règles. |
| `firewall.rules[].port` | Port, plage (`6000-6010`) ou service (`ssh`). |
| `firewall.rules[].protocol` | Protocole : `tcp`, `udp` ; null = les deux. |
| `firewall.rules[].source` | Origine autorisée (`192.168.1.0/24`) ; null = toutes. |
| `firewall.rules[].block` | Refuse au lieu d'autoriser. |
| `ssh.enabled` | Installé et démarré (`true`), ou arrêté (`false`) ; null = inchangé. |
| `ssh.port` | Port d'écoute. |
| `ssh.passwordAuthentication` | Accepte les mots de passe ; null = inchangé. |
| `ssh.rootLogin` | Accepte root ; null = inchangé. |
| `ssh.allow` | Utilisateurs et groupes (`@groupe`) acceptés ; vide = tous. |
| `authorities` | Autorités de certification ajoutées : fichiers de l'ordinateur. |
| `accessControl` | SELinux ou AppArmor : `unchanged` (par défaut), `enforcing`, `permissive` (signale sans bloquer), `disabled`. |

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
| `dark` | Apparence sombre (`true`) ou claire (`false`) ; null = inchangée. |
| `theme` | Thème des fenêtres. |
| `iconTheme` | Thème des icônes. |
| `favorites` | Applications épinglées, dans l'ordre (`firefox.desktop`) ; null = inchangées. |
| `defaultApplications` | Applications par défaut. |
| `defaultApplications[].type` | Type (`application/pdf`, `x-scheme-handler/https`). |
| `defaultApplications[].application` | Application (`firefox.desktop`). |
| `shortcuts` | Raccourcis du menu ou du bureau. |
| `shortcuts[].name` | Nom. |
| `shortcuts[].target` | Commande, dossier ou adresse. |
| `shortcuts[].icon` | Icône : nom du thème, chemin de l'image ou fichier de l'ordinateur. |
| `shortcuts[].onDesktop` | Le raccourci est aussi sur le bureau ; par défaut `true`. |
| `shortcuts[].inMenu` | Le raccourci est dans le menu des applications ; par défaut `true`. |
| `shortcuts[].terminal` | La commande s'exécute dans un terminal. |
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
| `copy[].path` | Chemin absolu dans l'image ; terminé par `/`, dossier qui reçoit la source. Un dossier copié rejoint celui qui existe, ou le remplace s'il est aussi dans `remove`. |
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

#### `linux.domain` : jonction à un domaine

| Propriété | Rôle |
|---|---|
| `enabled` | Pris en compte. |
| `domain` | Domaine (`exemple.local`). |
| `method` | Moyen de joindre le domaine : `account` (au premier démarrage, avec un compte) (par défaut), `oneTimePassword` (au premier démarrage, avec le mot de passe à usage unique d'un ordinateur déjà créé), `keytab` (hors ligne : fichier de clés (`.keytab`) déjà préparé). |
| `account` | Compte autorisé à joindre des ordinateurs. |
| `password` | Son mot de passe, ou le mot de passe à usage unique. |
| `keytabFile` | Fichier de clés de l'ordinateur, pour `keytab`. |
| `organizationalUnit` | Unité d'organisation (`OU=Postes,DC=exemple,DC=local`). |
| `server` | Contrôleur de domaine à joindre ; null = trouvé par le DNS. |
| `dnsServers` | Serveurs DNS du domaine, si le réseau ne les donne pas. |
| `allow` | Utilisateurs et groupes (`@groupe`) qui peuvent ouvrir une session ; vide = tous. |
| `administrators` | Utilisateurs et groupes du domaine qui administrent le poste. |
| `shortNames` | Noms d'utilisateurs sans le domaine (`dupont` et non `dupont@exemple.local`) ; par défaut `true`. |
| `createHomes` | Crée le dossier personnel à la première ouverture de session ; par défaut `true`. |
| `groupPolicyAccess` | Applique les stratégies de groupe d'accès de Windows. |

#### `linux.software` : logiciels hors dépôts

| Propriété | Rôle |
|---|---|
| `items` | Éléments, dans l'ordre. |
| `items[].name` | Nom. |
| `items[].kind` | Nature d'un logiciel hors dépôts : `package` (paquet `.deb`, `.rpm`… avec ses dépendances) (par défaut), `installer` (programme d'installation (`.run`, `.sh`, `.bin`) et ses arguments), `archive` (archive décompressée dans un dossier), `appImage` (fichier AppImage, avec son entrée de menu), `snap` (snap), `flatpak` (application Flatpak). |
| `items[].source` | Fichier de l'ordinateur ou adresse https ; identifiant pour un snap ou un Flatpak. |
| `items[].sha256` | Empreinte SHA-256 attendue ; null = aucune vérification. |
| `items[].arguments` | Arguments du programme d'installation. |
| `items[].secretArguments` | Arguments secrets : remplacent `{secret}` dans `arguments`, ou s'ajoutent à la fin. |
| `items[].destination` | Dossier de destination d'une archive ou d'une AppImage (`/opt/outil`). |
| `items[].moment` | Moment de l'installation : `image` (à la construction de l'image ; à la fin de l'installation pour un installeur sans système racine) (par défaut), `install` (à la fin de l'installation, dans le système installé, disques en place), `firstBoot` (au premier démarrage de chaque poste : jonction au domaine, matériel, réseau). |
| `items[].embed` | Télécharge pendant la construction ; le poste n'a plus besoin du réseau ; par défaut `true`. |
| `items[].conditions` | [Conditions](presets.md) évaluées sur le poste, à la fin de l'installation ou au premier démarrage. |
| `items[].detection` | Commande qui réussit si le logiciel est déjà présent (`command -v outil`). |
| `items[].restartAfter` | Redémarrage après l'installation, au premier démarrage seulement : `atEnd` (aucun redémarrage après l'élément ; celui qu'il demande (3010, 1641) a lieu à la fin de SetupComplete) (par défaut), `whenRequested` (redémarre après l'élément s'il le demande (codes 3010 et 1641)), `always` (redémarre toujours après l'élément, sauf s'il échoue ou s'il est ignoré). |
| `items[].successExitCodes` | Codes de sortie d'un succès. |
| `items[].timeoutMinutes` | Délai maximal en minutes ; 0 = illimité ; par défaut `30`. |
| `items[].continueOnError` | Un échec n'interrompt pas la suite ; par défaut `true`. |
| `items[].enabled` | Pris en compte ; par défaut `true`. |

#### `linux.scripts` : scripts de l'utilisateur

| Propriété | Rôle |
|---|---|
| `items` | Éléments, dans l'ordre. |
| `items[].name` | Nom. |
| `items[].moment` | Moment d'un script de l'utilisateur : `imageStart` (dans l'image, avant toute modification), `image` (dans l'image, après toutes les modifications) (par défaut), `build` (sur le système Linux qui construit, racine de l'image ouverte (`$NTL_TARGET`)), `install` (à la fin de l'installation, dans le système installé), `firstBoot` (au premier démarrage du poste), `firstLogin` (à la première ouverture de session de chaque utilisateur). |
| `items[].content` | Contenu ; le programme est celui de la première ligne (`#!/usr/bin/python3`), `bash` par défaut. |
| `items[].path` | Fichier de l'ordinateur ; ignoré si `content` est renseigné. |
| `items[].arguments` | Arguments, découpés comme par un shell, sans développer variables ni motifs. |
| `items[].secretArguments` | Arguments secrets : remplacent `{secret}` dans `arguments`, tels quels, ou s'ajoutent à la fin, découpés. |
| `items[].conditions` | [Conditions](presets.md) évaluées sur le poste, à la fin de l'installation ou au premier démarrage. |
| `items[].restartAfter` | Redémarrage après le script, au premier démarrage seulement : `atEnd` (aucun redémarrage après l'élément ; celui qu'il demande (3010, 1641) a lieu à la fin de SetupComplete) (par défaut), `whenRequested` (redémarre après l'élément s'il le demande (codes 3010 et 1641)), `always` (redémarre toujours après l'élément, sauf s'il échoue ou s'il est ignoré). |
| `items[].needsNetwork` | Le script a besoin d'Internet. |
| `items[].successExitCodes` | Codes de sortie d'un succès. Au premier démarrage, `3010`, `1641` et la création de `/run/reboot-required` demandent un redémarrage. |
| `items[].timeoutMinutes` | Délai maximal en minutes ; 0 = illimité ; par défaut `60`. |
| `items[].continueOnError` | Un échec n'interrompt pas la suite. |
| `items[].enabled` | Pris en compte ; par défaut `true`. |

#### `linux.install` : installation sans question : réponses de l'installeur

| Propriété | Rôle |
|---|---|
| `enabled` | Joint un fichier de réponses au support. |
| `unattended` | Commence sans confirmation : le disque est effacé ; par défaut `true`. |
| `keepManual` | Garde dans le menu l'installation manuelle ; par défaut `true`. |
| `variant` | Variante installée ; null = celle par défaut de l'image. |
| `layout` | Partitionnement du disque : `wholeDisk` (tout le disque, une partition par système de fichiers) (par défaut), `lvm` (tout le disque, avec LVM), `custom` (partitions de `partitions`), `ask` (l'installeur pose la question). |
| `disk` | Disque : `largest`, `smallest`, `ssd`, chemin (`/dev/nvme0n1`), modèle ou numéro de série avec `*` ; par défaut `largest`. |
| `fileSystem` | Système de fichiers de la racine : `ext4`, `xfs`, `btrfs` ; par défaut `ext4`. |
| `swapMegabytes` | Taille de l'espace d'échange en Mo ; 0 = aucun, null = choix de l'installeur. |
| `diskPassphrase` | Phrase de passe du chiffrement du disque ; null = non chiffré. |
| `partitions` | Partitions, dans l'ordre, pour `custom`. |
| `partitions[].mount` | Point de montage (`/`, `/home`) ; `swap` pour l'espace d'échange. |
| `partitions[].megabytes` | Taille en Mo ; null = tout le reste. |
| `partitions[].fileSystem` | Système de fichiers ; null = celui de la racine. |
| `partitions[].keep` | Garde le contenu existant. |
| `updates` | Installe les mises à jour pendant l'installation ; null = choix de l'installeur. |
| `thirdParty` | Installe les pilotes propriétaires et les codecs. |
| `end` | Fin de l'installation : `restart` (par défaut), `shutDown`, `wait` (attend une touche). |
| `answerFile` | Fichier de réponses complet, à la place de celui de NTLike. |
| `extra` | Lignes ajoutées telles quelles au fichier de réponses (YAML, preseed ou kickstart selon l'image). |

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
| `copy[].path` | Chemin sur le support, depuis sa racine. |
| `remove` | Chemins retirés du support ; `*` accepté, et `!` devant un chemin à garder. |
| `embedPackages` | Joint au support les paquets que les modifications téléchargeraient : l'installation se passe du réseau ; par défaut `true`. |

#### `linux.output` : ISO, disques et archives produits

| Propriété | Rôle |
|---|---|
| `compression` | Compression du système de fichiers racine : `same` (celle de la source) (par défaut), `zstd`, `xz`, `gzip`. |
| `iso.enabled` | Refait l'ISO ; sans effet si la source n'en est pas une ; par défaut `true`. |
| `iso.path` | Fichier produit ; null = nom du preset dans `{output}`. |
| `iso.label` | Étiquette ; null = celle de la source, que les chargeurs de démarrage recherchent. |
| `disk.enabled` | Pris en compte. |
| `disk.format` | Format d'un disque : `qcow2` (par défaut), `vhdx`, `vmdk`, `vdi`, `raw`. |
| `disk.boot` | Démarrage d'un disque : `uefi` (par défaut), `bios`, `both`. |
| `disk.gigabytes` | Taille en Go ; null = le contenu et 30 % de marge. |
| `disk.fileSystem` | Système de fichiers : `ext4`, `xfs`, `btrfs` ; par défaut `ext4`. |
| `disk.path` | Fichier produit ; null = nom du preset dans `{output}`. |
| `archive.enabled` | Pris en compte. |
| `archive.format` | Format d'une archive du système racine : `tarGz` (par défaut), `tarXz`, `tarZst`, `wsl` (distribution WSL (`.wsl`)), `squashFs`. |
| `archive.path` | Fichier produit ; null = nom du preset dans `{output}`. |

## Problèmes signalés

| Code | Gravité | Problème |
|---|---|---|
| `NTL-LPKG-101` | Erreur | Nom de paquet impossible. |
| `NTL-LPKG-102` | Avertissement | Paquet retiré et ajouté. |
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
| `NTL-LDSK-111` | Avertissement | Raccourci ni dans le menu ni sur le bureau. |
| `NTL-LDSK-112` | Erreur | Police non indiquée. |
| `NTL-LDSK-113` | Erreur | Clé dconf incorrecte. |
| `NTL-LDSK-114` | Erreur | Valeur dconf que GVariant ne sait pas lire : elle empêcherait de compiler toute la base. |
| `NTL-LDSK-115` | Avertissement | Clé dconf donnée plusieurs fois. |
| `NTL-LDSK-116` | Avertissement | Réglages du bureau pour une image de serveur sans environnement à installer. |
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
| `NTL-LSCR-101` | Erreur | Script sans contenu ni fichier. |
| `NTL-LSCR-102` | Erreur | Guillemet ou apostrophe non fermé dans les arguments d'un script. |
| `NTL-LSCR-103` | Erreur | Arguments secrets d'un script de première session : chaque utilisateur du poste pourrait les lire. |
| `NTL-LSCR-104` | Avertissement | Conditions sans effet au moment choisi. |
| `NTL-LSCR-105` | Avertissement | Redémarrage sans effet au moment choisi. |
| `NTL-LSCR-106` | Erreur | Délai négatif. |
| `NTL-LSCR-107` | Avertissement | Script du système qui construit, pour une image sans système racine : non exécuté. |
| `NTL-LSCR-108` | Erreur | Code de sortie impossible. |
| `NTL-LSCR-109` | Avertissement | `{secret}` dans les arguments, sans arguments secrets. |
| `NTL-LSCR-110` | Avertissement | Condition sur le numéro de build d'un script : propre à Windows, ignorée. |
