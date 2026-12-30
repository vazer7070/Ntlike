# Images Linux

Comme pour Windows : ouvrir une image, choisir, **Appliquer**. Les pages changent avec le système de l'image ; celles qui servent aux deux sont
décrites dans le [guide](guide.md). Référence des options : [presets-linux.md](presets-linux.md).

- [Préparer l'ordinateur](#préparer-lordinateur)
- [Source](#source)
- [Alléger](#alléger) : [Paquets](#paquets), [Fichiers](#fichiers)
- [Intégrer](#intégrer) : [Dépôts](#dépôts), [Noyau et pilotes](#noyau-et-pilotes), [Logiciels](#logiciels)
- [Configurer](#configurer) : [Système](#système), [Réglages](#réglages), [Services](#services), [Bureau](#bureau),
  [Réseau et sécurité](#réseau-et-sécurité), [Installation](#installation), [Domaine](#domaine), [Scripts](#scripts)
- [Déployer](#déployer) : [FOG](#fog), [PXE](#pxe)
- [Finaliser](#finaliser) : [Support](#support), [Sortie](#sortie)
- [Exemples](#exemples)

## Préparer l'ordinateur

Une image Linux se modifie avec les outils de Linux. **Espace de travail**, **Système** choisit où ils tournent :

| Système | Préparation |
|---|---|
| **WSL 2** (Windows) | **Installer** met en place WSL, puis une distribution « NTLike » à part, sans toucher aux autres. Un redémarrage peut être demandé. |
| **Cet ordinateur** (Linux) | **Installer** ajoute les programmes qui manquent. |
| **Machine SSH** | Un serveur ou une machine virtuelle Linux, avec un compte root ou sudo. **Lire et accepter** enregistre la clé de la machine. |

Prévoir jusqu'à trois fois la taille de l'image, plus celle du disque ou de l'archive demandés. Sans Internet : **Installer depuis un
fichier…**, avec une distribution enregistrée par **Exporter…** sur un autre ordinateur.

## Source

![Source](images/linux-source.png)

- Un ISO, un disque (`.qcow2`, `.vhdx`, `.vmdk`, `.vdi`, `.img`), une archive (`.tar.gz`, `.wsl`…) ou un `.squashfs`.
- **Télécharger** propose Ubuntu et les autres distributions : [telechargement.md](telechargement.md#linux).
- **Systèmes à modifier** : variantes (bureau, minimal, serveur) et langues à traiter. **Modifier aussi la session live** applique les mêmes choix à
  la session qui démarre depuis le support.

| Image | Modifications |
|---|---|
| Ubuntu et ses variantes, Debian live, Mint, Fedora live, EndeavourOS, Manjaro | dans l'image même |
| Disque, archive, distribution WSL | dans l'image même |
| Installeurs de Debian, Fedora, Red Hat, AlmaLinux, Rocky, openSUSE, SUSE et Arch | pendant l'installation : réponses, paquets et étapes joints au support |

## Alléger

### Paquets

![Paquets](images/linux-paquets.png)

- **Paquets** : ceux de l'image, avec leur taille. Cocher ceux à retirer ; ce qui dépend d'eux part aussi. **Retirer seul** laisse le reste en place,
  **Garder** protège un paquet.
- **Groupes** : LibreOffice, jeux, Thunderbird, snapd… en une case.
- **Noms et motifs** : `libreoffice*`, `section:games`, `!nom` pour garder.
- **Ajouts** : groupes, noms, fichiers `.deb` ou `.rpm`, langues, et mises à jour pendant la construction.
- **Snaps**, **Flatpak** : applications à retirer et à ajouter.
- **Rechercher…**, aussi dans **Logiciels** : cherche dans les dépôts de l'image, noms et résumés. En ligne de commande :
  `ntlike image search IMAGE TEXTE`. Un nom inconnu est signalé, avec les noms proches.

Un paquet d'une autre architecture s'écrit `wine32:i386` : l'image accepte alors cette architecture.

Rien n'est interdit, pas même les paquets essentiels : la colonne **Risque** prévient.

### Fichiers

![Fichiers](images/linux-fichiers.png)

- **Image** : parcourir le système, extraire, remplacer, modifier un texte, retirer.
- Les autres onglets montrent les choix : textes écrits, fichiers copiés, chemins retirés, remplacements, liens, droits.

## Intégrer

### Dépôts

![Dépôts](images/linux-depots.png)

Ajouter, retirer, désactiver un dépôt. **Dépôts connus** en propose 42 (Docker, Microsoft, Google, NVIDIA…) avec l'empreinte de leur clé.
**Pendant la construction seulement** : le poste ne garde pas le dépôt.

**Abonnement** : jeton Ubuntu Pro, clé d'activation ou compte Red Hat, code d'enregistrement SUSE, serveur du site (Satellite, RMT, serveur de
contrats). Le poste s'enregistre à son premier démarrage, avant d'installer ses paquets.

### Noyau et pilotes

![Noyau et pilotes](images/linux-noyau.png)

Noyaux ajoutés ou retirés, paramètres, modules, sources DKMS, microprogrammes. **Signature** : clé qui signe les modules pour Secure Boot.

### Logiciels

![Logiciels](images/linux-logiciels.png)

Paquets hors dépôts, AppImage, archives, snaps, Flatpak, programmes d'installation. **Catalogue** en propose 75. **Moment** : dans l'image, à la fin de
l'installation, ou au premier démarrage. Conditions, détection, redémarrage et arguments secrets comme pour [Windows](guide.md#logiciels).

## Configurer

### Système

![Système](images/linux-systeme.png)

Nom (`PC-{SERIAL:8}`), langue, clavier, heure, comptes, groupes, clés SSH, sudo, root.

### Réglages

![Réglages](images/linux-reglages.png)

298 réglages prêts. **Copier dans Valeurs** transforme un réglage en lignes modifiables. Autres onglets : `sysctl`, valeurs de fichiers de
configuration, variables d'environnement, limites, fichiers temporaires.

### Services

![Services](images/linux-services.png)

Activer, désactiver, bloquer, créer une unité ou une tâche planifiée. **Conseillés** applique le choix conseillé aux services sans risque.

### Bureau

![Bureau](images/linux-bureau.png)

Environnement (GNOME, KDE, Xfce…), fonds d'écran, thème, dock, raccourcis, polices, ouverture de session automatique, et toute clé dconf, verrouillée
au besoin. Fond et thème du menu de démarrage, logo de démarrage : pour un serveur aussi.

- **Raccourcis**, « À l'ouverture de session » : lance le programme, le dossier ou l'adresse à chaque session. « Programmes lancés par l'image » :
  cocher ceux à ne plus lancer ; ils restent installés.
- **Apparence**, « Image des comptes » : la même pour tous ; celle d'un compte (**Système**, **Comptes**) l'emporte.
- **dconf**, **Importer…** : reprend un fichier produit par `dconf dump`.

**Imprimantes** : adresse et pilote (modèle connu de l'image, fichier `.ppd`, ou automatique avec IPP Everywhere), papier, recto-verso, droits.

### Réseau et sécurité

![Réseau et sécurité](images/linux-reseau.png)

Cartes, Wi-Fi, connexions importées (`.nmconnection`, WireGuard, OpenVPN), DNS, proxy, pare-feu, serveur SSH, autorités de certification, SELinux ou
AppArmor.

**Pare-feu**, **Bloquer ce qui sort sans règle** refuse toute sortie non autorisée, ping compris.

**Mot de passe du menu de démarrage** protège la modification des entrées, la console et les entrées de secours de GRUB ; les autres démarrent sans
lui. Au menu : utilisateur `root`, clavier QWERTY.

**Partages** : dossiers SMB ou NFS, montés à la première ouverture ou au démarrage, avec un compte ou le ticket Kerberos de chaque utilisateur ; ou de
simples signets du gestionnaire de fichiers.

### Installation

![Installation](images/linux-installation.png)

Installation sans question : les réponses sont jointes au support. Avec **Sans confirmation**, elle commence dès le démarrage et **efface le disque** ;
**Garder l'installation manuelle** laisse aussi l'entrée d'origine dans le menu.

- **Général** : variante, mises à jour, écrans gardés avec leur réponse, redémarrage ou arrêt à la fin.
- **Disque** : tout le disque, LVM, partitions choisies ou question posée. Disque désigné par sa taille, son modèle ou son numéro de série ;
  chiffrement, TPM, RAID. En RAID 1, 5, 6 ou 10, le poste démarre encore quand un disque manque, n'importe lequel. Pour remplacer un disque :
  `sgdisk -R /dev/nouveau /dev/restant` (table des partitions d'un disque resté en place), `sgdisk -G /dev/nouveau` (ses propres identifiants), `mkfs.fat -F 32` sur
  la partition EFI du nouveau, puis `mdadm --add` pour ses partitions de RAID (`zpool replace` avec ZFS). La partition EFI se remplit au démarrage suivant ;
  pour Ubuntu Server 22.04 et suivants, lancer `dpkg-reconfigure grub-efi-amd64-signed` et cocher les partitions EFI des deux disques.
  En BIOS : `grub-install /dev/nouveau` (`grub2-install` pour Fedora, Red Hat et SUSE).
- **Compléments** : commandes, lignes ajoutées aux réponses, ou fichier de réponses complet.
- **Autres installations** : d'autres entrées du menu, avec leurs différences (salle de cours, atelier…).
- **Aperçu** : le fichier de réponses, à copier ou à enregistrer.

### Domaine

![Domaine](images/linux-domaine.png)

**Annuaire** : Active Directory, FreeIPA ou LDAP. La jonction a lieu au premier démarrage par défaut.

| Moyen | Quand l'employer |
|---|---|
| **Compte du domaine** | Cas général. Le mot de passe est effacé du poste après la jonction. |
| **Mot de passe à usage unique** | Comptes d'ordinateurs créés à l'avance. |
| **Fichier de clés ou de djoin** | Poste sans réseau pendant l'installation. |

LDAP n'a pas de jonction : **Serveurs**, **Base de recherche** et **Compte de lecture** suffisent. **Tester** contacte l'annuaire depuis cet ordinateur
et, pour LDAP, lit un compte.

[Droits du compte de jonction, FreeIPA, LDAP](domaine.md#postes-linux).

### Scripts

Dans l'image, pendant la construction, à la fin de l'installation ou au premier démarrage. Journaux du poste : `/var/log/ntlike`.

## Déployer

### FOG

- **Capture**, **Directe** : la construction écrit l'image FOG, l'envoie sur le serveur et crée sa définition. Ni machine virtuelle ni capture.
- **Client** : agent FOG installé dans l'image. **Image**, **Donner au système le nom du poste** s'en passe.
- **Snapins**, groupes et hôtes comme pour Windows : [fog.md](fog.md).

### PXE

![PXE](images/linux-pxe.png)

**Installation** : l'ISO est copiée sur le serveur, et les postes l'installent par le réseau, chacun avec son nom.
[fog.md](fog.md#installer-linux-par-le-réseau)

## Finaliser

### Support

![Support](images/linux-support.png)

Menu de démarrage, fichiers du support, paquets joints pour une installation sans réseau, session live, étiquette et contrôle de l'ISO.

### Sortie

![Sortie](images/linux-sortie.png)

| Résultat | Usage |
|---|---|
| **ISO** | Support d'installation, contrôlé avant d'être livré. **Clé USB…** l'écrit sur une clé. |
| **Disque prêt à démarrer** | Machine virtuelle (VHDX, VMDK, VDI, qcow2), Azure (VHD fixe) ou disque réel (brut), en UEFI et en BIOS. |
| **Archive du système** | Distribution WSL (`.wsl`), conteneur (`.tar.gz`…) ou `squashfs`. |
| **Contenu de l'ISO** | Dossier ou archive, pour un serveur ou une clé. |

**Préparer comme un modèle** retire des disques et des archives ce qui est propre à un poste : identifiant, clés SSH, journaux, historiques.

## Exemples

### Poste bureautique

ISO d'Ubuntu Desktop en français, sans snap ni jeux, qui s'installe sans question.

1. **Espace de travail**, **Système** : **Installer**, la première fois.
2. **Accueil**, **Modèles…**, **Linux : poste bureautique**.
3. **Télécharger** : Ubuntu Desktop, puis **Utiliser**.
4. **Bureau**, **Imprimantes**, et **Réseau et sécurité**, **Partages** : mettre les siens, ou les retirer.
5. **Installation**, **Disque** : vérifier le disque choisi. Il sera effacé.
6. **Appliquer** : saisir le mot de passe du compte. L'ISO est dans `C:\NTLike\Output`.
7. **Clé USB…**, puis démarrer le poste sur la clé.

### Image pour FOG, sans capture

1. **Accueil**, **Modèles…**, **Linux : référence FOG**.
2. **Source** : ouvrir l'image, et ne garder qu'un système.
3. **FOG**, **Connexion** : adresse, jetons, **Connecter**. **SSH** : compte, puis **Lire et accepter**.
4. **FOG**, **Image** : nom de l'image. **Logiciels**, **Réglages** : compléter.
5. **Appliquer** : la construction envoie l'image et crée sa définition.
6. **FOG**, **Postes** : cocher les postes, **Lancer une tâche…**, déployer. Chacun prend le nom de son hôte.

### Sans l'interface

Serveur minimal, construit sur un ordinateur Linux :

```bash
ntlike linux install
ntlike preset new --template linux-serveur-minimal -o serveur.ntlike.json
ntlike build serveur.ntlike.json --source ~/ISO/ubuntu-26.04.1-live-server-amd64.iso
```

Contenu d'une image, sans la modifier :

```bash
ntlike image inventory ~/ISO/ubuntu-26.04.1-live-server-amd64.iso --only packages --search python
```

Plan exporté en script : `.sh` pour un ordinateur Linux, `.ps1` pour Windows, qui le joue dans WSL 2.

```bash
ntlike export-script serveur.ntlike.json --source ~/ISO/ubuntu-26.04.1-live-server-amd64.iso -o serveur.sh
```

Commandes : [cli.md](cli.md).
