# Limites, risques et secrets

## État des essais

Ce qui a fonctionné pour de vrai, et ce qui n'a été vérifié que par des tests automatiques ou des simulations.
Constats de l'audit du 24 décembre 2026, avec leurs preuves : [recette.md](recette.md).

### Construction et installation

Essais du 22 décembre 2026 au 2 janvier 2027 sur un serveur Windows Server 2025, avec Windows 11 Entreprise 25H2 d'évaluation, en français.

| Point | État |
|---|---|
| Téléchargement de l'image d'évaluation | réussi, 14 min |
| Construction : retraits, registre, pilotes, WinRE, `boot.wim`, ISO, disque virtuel | réussie, 53 min avec l'import dans WDS |
| Import dans WDS | réussi, 21 min |
| Installation : nom, fuseau, comptes, pilotes, pare-feu, service, imprimante, tâches, certificats, police, stratégies, logiciels, redémarrages | réussis |
| Installation sans réseau et sans personne, session rouverte après chaque redémarrage | réussie, de 14 à 21 min jusqu'à la fin de la première session |
| Jonction au domaine (contrôleur Samba) : nom définitif, unité d'organisation, administrateurs locaux, session d'un compte du domaine | réussie |
| winget et Chocolatey pendant l'installation, winget récupéré à la construction | réussi |
| Commandes de première session du fichier de réponses | perdues dans trois installations sur quatre, quand la post-installation redémarrait pendant cette session ; NTLike les lance depuis lui-même, après ses redémarrages : correction non essayée sur un vrai Windows |
| Suppression du fichier de réponses après la première session | réussie |
| Lancement après l'OOBE, comme avec une clé du constructeur ; courant coupé au milieu d'une étape | réussis : l'étape a repris, aucune n'a été faite deux fois |
| Carte réseau choisie par son adresse MAC, DNS, IPv6 et NetBIOS, proxy, lecteurs réseau | réussis ; une adresse fixe donnée à une carte sans câble sert dès qu'il est branché |
| Fond d'écran, écran de verrouillage | réussis : images entières |
| Script de chaque utilisateur, première session ouverte avant la fin de l'installation | réussi : repris après le dernier redémarrage |
| Choix du disque par une règle, dans le fichier de réponses | réussi, 6 min : Windows installé sur le plus petit de deux disques, l'autre intact ; avec **Seul disque interne** et plusieurs disques, rien d'effacé, disque demandé ; édition trouvée d'après la clé : simulée seulement |
| Disque occupé, partitions gardées, NVMe ou USB, Windows 10 et Windows Server avec une règle de disque | essayés avec des disques simulés seulement |
| Choix du disque par une règle, dans le kit réseau | essayé avec des disques simulés seulement ; dans FOG, essayé avec son vrai système de déploiement et deux disques |
| Rapport de chaque ordinateur | réussi à la fin d'une installation de Windows 11, avec un serveur FOG 1.8.1 et son agent sous Linux, et sur un vrai Windows Server 2025 avec un dossier partagé ; jamais avec l'ancien client FOG, sur un partage de domaine ni après un vrai déploiement |
| Retraits avec des fonctions protégées ; construction coupée, puis reprise | réussis avec le vrai DISM sur un vrai Windows Server 2025 : après deux coupures, mêmes fichiers, services, applications et paquets que sans coupure |
| Mises à jour présentes ou manquantes, mise à jour .NET et Defender intégrés, second passage | réussis avec le vrai DISM : rien n'est ajouté deux fois |
| Mises à jour cumulative, Safe OS et Setup, paquets imbriqués, WinRE, composants de Microsoft, `/ResetBase` au premier démarrage ou avant une capture | essayés avec un DISM, un sysprep et un catalogue simulés |
| Windows démarré : comparer, corriger, retirer de nouveau après une mise à jour, réparer, ajouter puis retirer une langue, changer la langue par défaut, contrôler un support de mise à niveau | réussi sur un vrai Windows Server 2025 ; changement d'édition et mise à niveau : essayés avec des programmes simulés |
| Windows éteint (disque ou disque virtuel) | réussi avec un vrai Windows 11 sur un disque virtuel : applications, capacités, fonctionnalités, services, fichiers, réglages et démarrage corrigés, preset repris d'après son image ; langues et pilotes : essayés avec un DISM simulé |
| WinRE de l'ordinateur mis à jour, réparation du magasin pendant une mise à jour | essayés avec des programmes simulés seulement |
| Limite des processeurs, programme nommé quand un montage est utilisé, modifications gardées malgré lui | réussis avec le vrai DISM sur un vrai Windows Server 2025 |
| Langues : lecture d'une image, ISO des langues | réussies sur un vrai Windows Server 2025 : langues de `boot.wim`, `install.wim` et WinRE comme DISM les donne, ISO de Windows 11 24H2 téléchargée et ses signatures contrôlées |
| Langues, capacités, `lang.ini`, .NET Framework 3.5 depuis Windows 11 26H1 : ajout à une image | essayé avec un DISM et un serveur simulés |
| Secure Boot : signataire d'un fichier, PC qui le démarrent | réussi avec les fichiers publics de shim, d'iPXE, de GRUB, d'Ubuntu et de FOG : 15 démarrages dans QEMU, tous conformes à ce que NTLike annonce ; signataires, empreintes et SVN d'une ISO de Windows 11 25H2 comparés à ce que Windows y lit |
| Secure Boot : chargeur changé sur une ISO de Windows, état de l'ordinateur | réussis sur un vrai Windows Server 2025 ; ISO de 2011 et de 2023 démarrées avec Secure Boot dans Hyper-V, la double jamais |
| Secure Boot : certificats de 2023 installés, 2011 révoqué, SVN | réussis avec Windows 11 25H2 dans Hyper-V : l'ISO de 2011 est ensuite refusée, Windows et l'ISO de 2023 démarrent ; jamais avec le micrologiciel d'un vrai PC |
| Fenêtre de NTLike | réussie sur un vrai Windows Server 2025 avec l'ISO de Windows 11 25H2 : image montée, 31 pages lues, petite image reçue et préparée, rien de monté après la fermeture ; construction lancée depuis la fenêtre : jamais |
| Assistant relié à la fenêtre de NTLike | réussi sur un vrai Windows Server 2025 avec un client du protocole et les programmes publiés ; plusieurs fenêtres, ou une fenêtre lancée en administrateur face à une application qui ne l'est pas : simulé seulement ; jamais avec un assistant du commerce |
| Essai d'une image dans une machine virtuelle | réussi avec QEMU et une image Ubuntu ; avec Hyper-V, donc pour Windows, simulé seulement |
| Conversion, éditions modifiées, sources réunies | réussies avec le vrai DISM sur une petite image, contenu comparé : copie, édition renommée, copiée ou supprimée, recompression coupée puis refaite, image découpée puis rassemblée, support fait de deux sources ; capture d'un disque virtuel et ISO en résultat : simulées seulement |
| Liste de constructions | réussie avec trois images Linux ; jamais avec Windows |
| Image à jour (`ntlike compose`) | Debian 13 composée réellement ; Windows seulement avec de faux serveurs et un DISM simulé |
| Import d'un fichier de réponses | réussi avec 36 fichiers publics : NTLike récrit le même contenu |
| Import de cet ordinateur, d'une liste winget | réussi sur un vrai Windows Server 2025 |
| Import d'un preset NTLite, d'un `CustomSettings.ini` | essayé avec des extraits publiés, des exemples de documentation et des données de test |
| Redémarrage demandé par un pilote de modèle FOG sur un clone | non essayé sur un vrai poste |
| Nom d'après les cartes réseau ou la fiche FOG, nom de repli **Aucun**, étape en attente rejouée par SYSTEM avec ses secrets | réussis sur un vrai Windows Server 2025, sans renommer le poste |
| Compte préparé par WDS, nom avec `{RANDOM}`, contrôle du compte ordinateur | essayés avec un annuaire simulé |
| Nom demandé pendant l'installation | essayé avec une fenêtre simulée, jamais pendant une vraie installation |
| Sysmon démarré, tâches activées, dépendances de services retirées, dossiers du menu Démarrer, support du fabricant, `.msi` pour un seul utilisateur, ancien fichier de réponses supprimé, mode S | vérifiés par des tests automatiques, jamais sur un vrai Windows |
| Retour des applications bloqué | stratégie écrite dans le registre de l'image ; son effet n'a pas été vérifié sur un vrai Windows |

Une seule image réelle a été ouverte. Windows 10, Windows Server, les autres langues et ARM64 n'ont été essayés qu'avec des données de test :
construire d'abord une image, et l'installer dans une machine virtuelle.

### Téléchargement et clé USB

| Point | État |
|---|---|
| Listes de Windows 10 et 11, versions plus anciennes, évaluations de Windows 11 Entreprise et de Windows Server 2012 R2 à 2025 | lues sur les serveurs de Microsoft le 23 décembre 2026 |
| Listes d'Ubuntu, d'Ubuntu Core et des variantes d'Ubuntu | lues en entier sur les serveurs d'Ubuntu le 23 décembre 2026 ; quatre fichiers reçus, dont deux après une coupure |
| Listes de NixOS | lues le 22 décembre 2026, aucun fichier reçu |
| Listes des autres distributions Linux | jamais lues chez l'éditeur : écrites d'après la documentation et des outils qui les lisent |
| Préparation d'un `.esd` avec le vrai DISM | réussie avec un petit `.esd` fait pour l'essai, jamais avec un de Microsoft |
| Mises à jour en ligne | catalogue de Microsoft lu, mise à jour .NET et Defender téléchargés puis intégrés à une image de Windows 11 25H2 ; mises à jour cumulative, Safe OS et Setup : non essayées avec une vraie construction |
| Packs de pilotes Dell, HP et Lenovo | non essayés avec de vrais fichiers |
| Pilotes d'un poste exportés, signatures contrôlées, pilotes ajoutés à une image | réussis avec les 12 pilotes d'un Windows Server 2025, comparés à DISM et à Windows |
| Relevé du matériel d'un poste | réussi avec Windows PowerShell 5.1 sur deux machines virtuelles Windows Server 2025 : aucun périphérique oublié, mêmes identifiants et mêmes pilotes que Windows ; jamais sur un vrai PC |
| Matériel sans pilote | même pilote, même rang et mêmes périphériques sans pilote que ces deux Windows ; pilotes d'une image de Windows 11 25H2 comparés à DISM et au registre ; jamais sur un vrai PC |
| Clé USB (MBR, GPT, FAT32 et NTFS) | réussie dans Hyper-V, sur un disque virtuel : fichiers comparés, clé refaite après une coupure, démarrage en UEFI et en BIOS, image appliquée au bon disque, Windows installé jusqu'à la première session depuis la clé MBR en UEFI avec Secure Boot ; jamais sur une vraie clé ni un vrai PC |
| Clé USB d'une ISO Linux | réussie dans Hyper-V : Ubuntu 26.04.1 écrite telle quelle, relue, démarrée avec Secure Boot |

### FOG et démarrage réseau

Ce qui a été essayé est dans [fog.md](fog.md#ce-qui-a-été-essayé). Restent à vérifier :

- un ordinateur réel, UEFI ARM64 et UEFI 32 bits ;
- le vrai WinPE signé par Microsoft avec Secure Boot, et en BIOS ;
- la capture dans une machine Hyper-V ;
- la capture par FOS d'un disque GPT ;
- le démarrage d'un vrai Windows déployé depuis une image faite sans machine ;
- l'installation d'une autre distribution qu'Ubuntu par le réseau, et la mémoire annoncée pour elle ;
- l'installation de Linux par le réseau en BIOS, ou par le web au lieu de NFS ;
- Secure Boot jusqu'au noyau d'une distribution ;
- l'installation, par Windows, des pilotes copiés par FOG ;
- l'agent FOG : jonction au domaine ;
- l'extension d'inscription : son installation par SSH, et l'inscription d'une vraie machine (essayée avec les requêtes de FOS) ;
- le client FOG historique (Mono) sous Linux ;
- plusieurs nœuds de stockage ;
- FOG en HTTPS de bout en bout.

### WDS et kit réseau

L'import dans WDS et `Set-NtlikeWdsBoot.ps1` ont été essayés sur un vrai Windows Server 2025. Des machines Hyper-V, BIOS et UEFI, y ont démarré le menu de
NTLike sans touche, avec Secure Boot aussi, puis Windows PE depuis ce menu. La tâche planifiée a suivi les images de WDS, et `-Remove` a rendu le serveur
comme avant. Restent à vérifier :

- WDS, FOG et Linux sur de vrais postes ;
- Windows depuis le menu avec Secure Boot, les postes ARM64 et UEFI 32 bits ;
- le kit réseau et la gestion du serveur depuis la page **WDS**.

### Images Linux

Essais du 22 au 29 décembre 2026.

| Point | État |
|---|---|
| Ubuntu Server 26.04.1 personnalisé depuis Windows Server 2025, avec WSL 2 | réussi, 4 min |
| Distribution NTLike : installation, réparation, export, installation sans Internet, retrait | réussis |
| Installation de WSL sur un ordinateur qui ne l'a pas | non essayée |
| Construction par une machine SSH | essayée avec un serveur local seulement |
| Ubuntu Server 20.04 (installeur Debian) installé sans personne, sur deux disques chiffrés avec LVM | réussi en UEFI dans une machine virtuelle : aucune question, connexion et étapes du premier démarrage |
| Ubuntu Server 26.04.1, exemple « serveur minimal », installé sans personne en UEFI dans une machine virtuelle | réussi en 64 min : système démarré, puis comptes, réseau, LVM, pare-feu, partage et étapes du premier démarrage vérifiés ; un délai de systemd allongé pour cette machine lente |
| Ubuntu Server 26.04.1 sur deux disques en miroir, en ZFS puis en LVM, installé sans personne en UEFI, puis démarré avec chaque disque seul | réussi dans une machine virtuelle ; un disque perdu n'a pas été remplacé |
| Ubuntu Server 20.04 (installeur Debian) sur deux disques en RAID 1, installé sans personne en UEFI | réussi dans une machine virtuelle : démarré avec les deux disques, avec chaque disque seul, puis avec un disque remplacé. La dernière étape, corrigée depuis, a été relancée sur le système installé, pas rejouée par l'installeur |
| RAID avec Anaconda, YaST, Agama et archinstall | réponses contrôlées. Réussi dans une machine virtuelle Ubuntu organisée comme eux : démarrage avec chaque disque seul, disque remplacé, second système en RAID du même poste laissé intact. Jamais joué par un vrai installeur |
| RAID 5, 6 ou 10 avec un disque en moins, RAID chiffré, RAID démarré en BIOS | jamais essayés |
| Xubuntu 20.04.6 (ancien installeur graphique d'Ubuntu), deux comptes, six logiciels retirés, installé sans personne en BIOS dans une machine virtuelle | réussi : aucune question, étapes de la fin d'installation et du premier démarrage sans échec, logiciels toujours absents, session ouverte avec le mot de passe du preset |
| Session live de la même image, ouverte depuis l'ISO en UEFI | réussie : bureau, langue et heure du preset |
| Ubuntu Desktop 24.04.5, exemple « poste bureautique », installé sans personne en UEFI dans une machine virtuelle | réussi : aucune question ; au premier démarrage, nom, compte, session GNOME en français, applications épinglées, marque-page réseau et pare-feu ; imprimante en attente, faute d'imprimante |
| Disque prêt à démarrer, Ubuntu 24.04 (qcow2) | ouvert en BIOS et en UEFI ; avec Secure Boot, en ext4 seulement |
| Disque chiffré (LUKS et LVM), Ubuntu Server 26.04 | déverrouillé et agrandi, invite de connexion atteinte en UEFI ; en BIOS, arrêté avant |
| Image Ubuntu 24.04 minimale convertie en VHDX, VMDK et QCOW2 | réussie, contenu identique à la source |
| Disques VHDX, VHD, VMDK et VDI | contenu comparé ; jamais démarrés dans Hyper-V, VMware ni VirtualBox |
| Distribution `.wsl` | contenu contrôlé ; jamais importée dans un vrai Windows |
| Disque, archive et `.wsl` modifiés puis rendus dans leur format | réussi, original intact ; disque déjà chiffré jamais ouvert |
| Clé USB avec changements gardés | démarrée en UEFI depuis un fichier ; jamais écrite sur une vraie clé |
| Premier démarrage : nom, réseau, logiciels, scripts | réussi sur Ubuntu Server 26.04.1 et Ubuntu Desktop 24.04.5 |
| Jonction à un domaine | réussie sur Ubuntu 26.04 avec un contrôleur Samba ; jamais avec un contrôleur Microsoft |
| FreeIPA : compte, mot de passe à usage unique, clés, sessions, sudo, clés SSH, hors connexion | réussis sur Ubuntu 26.04 avec un vrai serveur ; jamais sur Fedora, Red Hat, Debian ni openSUSE, ni à la fin d'une vraie installation ; dossiers montés non essayés |
| LDAP avec SSSD, mots de passe vérifiés par l'annuaire ou par Kerberos | réussis sur Ubuntu 26.04 avec de vrais serveurs |
| Mot de passe du menu de démarrage | réussi sur Ubuntu 24.04, en BIOS ; simulé pour les autres familles. Avec systemd-boot, seule la modification des entrées est interdite |
| Fond du menu et logo de démarrage | fond vu sur Ubuntu 24.04, en BIOS et en UEFI, sans Secure Boot ; le logo cède la place à l'écran texte si la carte graphique met plus de 8 secondes à paraître. Thèmes GRUB et Plymouth non essayés |
| Pare-feu fermé en sortie (ufw, nftables, firewalld) | réussi en IPv4 avec les paquets d'Ubuntu ; en IPv6, blocage seulement |
| Dépôts, snaps et applications Flatpak du catalogue | dépôts de Microsoft seulement ; aucun snap ni Flatpak installé pour de vrai |
| Recherche de paquets | réussie dans les dépôts d'Ubuntu 26.04 et 20.04 ; pour les autres familles, dans un petit dépôt fait pour l'essai |
| Abonnement Ubuntu Pro | rattachement, services et jeton refusé essayés avec le vrai client et un serveur de contrats d'essai |
| Abonnements Red Hat et SUSE | essayés avec des programmes de remplacement, jamais auprès de Red Hat, de SUSE, d'un Satellite ou d'un RMT |
| Dossier de paquets ajouté comme dépôt | réussi dans une image live et avec un support d'installation |
| Imprimantes et partages | impression et montage réussis dans une machine virtuelle Ubuntu, avec des serveurs CUPS, Samba et NFS ; jamais avec un serveur d'impression Windows, une imprimante USB ni un ticket Kerberos |
| Réglages, services, noyau, bureau | étapes essayées dans dix systèmes réels ; sessions GNOME (Ubuntu 24.04) et Xfce (Xubuntu 20.04) ouvertes, images des comptes vues à l'écran de connexion de Xfce ; ouverture automatique, fond d'écran choisi, KDE et MATE jamais vus dans une session |
| VLAN, Wi-Fi, SELinux (`semanage`), Secure Boot (MOK) | fichiers contrôlés, jamais essayés sur un poste démarré |
| Debian, Fedora, Red Hat, SUSE, Arch | étapes essayées sur leurs systèmes officiels pour conteneurs, sans installation complète |
| Supports refaits pour Fedora, Red Hat, openSUSE et Arch | menu atteint en BIOS, en UEFI et depuis une clé, avec des images réduites faites pour l'essai ; jamais avec l'ISO officiel |
| Réponses pour Kickstart, AutoYaST, Agama et archinstall | acceptées par les contrôleurs de leurs éditeurs ; jamais jouées par un vrai installeur |
| Partitions d'Arch : LVM, LUKS, RAID, partitions gardées | réussies sur des disques virtuels |
| Comptes ajoutés à une image live (Xubuntu 20.04) | utilisateur de la session live créé, avec les scripts de l'image |
| Image live avec SELinux actif | démarrée avec Azure Linux 3 ; jamais avec Fedora |

## Ce que NTLike ne fait pas

| Sujet | Limite |
|---|---|
| Système | Construire une image Windows demande Windows 64 bits et un compte administrateur. |
| Images Linux | Construire demande WSL 2 ou une machine Linux. WSL ne marche pas avec le compte SYSTEM (tâche planifiée) : employer une machine SSH. |
| Installeurs de Debian, Fedora, Red Hat, SUSE et Arch | Pas de système à modifier dans l'image : les changements se font pendant l'installation. |
| Entra ID sous Linux | Par un script. |
| RHEL et SUSE Linux Enterprise | Leurs dépôts ne s'ouvrent qu'aux abonnés : la recherche ne montre que les paquets du support. |
| RHEL « boot » et SUSE « Online » sans miroir | La clé d'abonnement est dans le fichier de réponses, lisible sur le support. RHEL n'y accepte qu'une clé d'activation, pas un compte. |
| Installeur de SUSE | Ne reçoit pas l'autorité de certification d'un serveur RMT. Une extension qui demande son propre code (LTSS, HA) s'ajoute par une commande. Avec AutoYaST, les commandes ajoutées sont lancées par `/bin/sh` : sur la version 15, la syntaxe `<( )` de bash y est refusée. |
| Nom fourni par plusieurs paquets | Debian et Ubuntu : `mail-transport-agent` est refusé ; nommer le paquet voulu. |
| Secret d'un script de première session | Sous Linux, il reste lisible par chaque utilisateur du poste. |
| Image d'un compte de plus de 1 Mo | Sous Linux, elle est ignorée, avec un avertissement, si le système n'a aucun outil pour la réduire. |
| Réseau sous Linux | Ni pont ni agrégat de cartes. |
| Premier démarrage sous Linux | Demande systemd. |
| RAID, un disque absent | Fedora, Red Hat et SUSE attendent environ deux minutes avant de démarrer. Ubuntu 24.04 et plus anciens : un volume ZFS chiffré ou en RAID 5, 6 ou 10 ne démarre pas. |
| RAID, partition EFI | Debian et SUSE en ont une par disque, recopiée à chaque démarrage et à chaque arrêt : une coupure de courant juste après une mise à jour du chargeur laisse l'ancien sur les autres disques jusqu'au démarrage suivant. Arch : relancer `grub-install --no-nvram` après une mise à jour de GRUB. |
| Installeur de Debian | Il pose la question s'il faut garder une partition. Pas de RAID chiffré ; la phrase de passe est demandée pour chaque disque. Avec `console=ttyS0` et une autre langue que l'anglais, il demande la langue. |
| Image live de Debian installée par l'installeur de Debian | Le compte saisi à l'installation n'est pas créé si le preset en ajoute déjà un. |
| YaST et Agama | Les changements ne se font que pendant une installation préparée. Un volume LVM existant ne peut pas être repris. |
| Arch | Pas de version figée ni de mises à jour de sécurité seules. La signature du système modifié est remplacée par une somme de contrôle. |
| Disque Linux ouvert comme source | En xfs, btrfs, LVM ou LUKS, son contenu n'est lu qu'à la construction. |
| Téléchargement Linux | La somme de contrôle est vérifiée, pas la signature OpenPGP de sa liste. |
| Plusieurs versions de Windows dans une image | Microsoft ne décrit que plusieurs éditions et plusieurs architectures : essayer le support avant de le distribuer. |
| Image `.wim` ou `.esd` seule dans la liste | Une construction la modifie sur place : deux constructions sur le même fichier s'enchaînent. Un ISO ou un dossier de support est copié. |
| Disque virtuel chiffré par BitLocker | Son Windows ne se lit pas : il n'est ni converti ni capturé. |
| Reprise | Le preset doit être enregistré. Un mot de passe changé entre-temps n'est pas détecté. Une image perdue pendant son enregistrement est refaite depuis la source, ou depuis le point de reprise. Si l'enregistrement échoue après l'écriture du fichier, les étapes sont refaites sur l'image déjà modifiée. |
| Reprise d'une image Linux | Les étapes du système sont refaites depuis la source ; seule une construction coupée à sa fermeture est gardée. |
| Rapport d'une image Linux | Pas d'inventaire avant et après : il dit seulement ce que les étapes ont fait. |
| Fonction protégée | Garde ce que NTLike connaît et les dépendances déclarées par Windows ; un logiciel peut avoir d'autres besoins. Sans image ouverte, les services requis et leurs fichiers ne sont connus qu'à la construction. |
| Retraits et mises à jour | Une fois Windows installé, une mise à jour peut ramener des éléments retirés. Avec **Retirer de nouveau après une mise à jour** (**Composants**), une tâche du poste les retire encore. |
| Retour des applications bloqué | Seulement pour les 26 applications de la liste de Microsoft : le format de sa liste libre dans le registre n'est pas publié. |
| Sysmon déjà installé | Windows ne dit pas clairement quelle configuration il a chargée : la comparaison d'un Windows installé la donne « non comparée », et la correction la charge de nouveau. |
| Taille d'une capacité ou d'une fonctionnalité | Celle d'une capacité n'apparaît que si Microsoft la publie ou si ses paquets la déclarent ; celle d'une fonctionnalité n'est pas connue. |
| Langues à télécharger | Microsoft ne publie pas d'adresse d'ISO pour Windows 11 21H2 et 26H1, Windows 10 1809 à 1909, Windows Server 2016 et 23H2 ; en ARM64, seulement pour les langues de Windows 10. Sinon, fournir l'ISO ou le dossier. |
| Langues de Windows et de Windows Server | Elles ne sont pas interchangeables. |
| Une édition par langue | Impossible avec une image déjà montée. |
| Langues d'un Windows installé | Windows Server démarré : il faut l'ISO de langues de sa version. Windows 11 démarré : la langue de secours ne peut pas être réglée. Un compte existant change à sa prochaine session. |
| Origine d'une capacité | Quatre capacités n'ont pas de nom de paquet connu (Azure Arc, Assistance rapide, console héritée, compatibilité des applications Server Core) : leur source affichée est la première qui contient des capacités ; DISM dit pendant la construction si celle-ci y manque. |
| .NET Framework 3.5 d'un Windows installé, depuis la build 28000 | Installé par le programme indiqué dans `features.netFx3Installer`, seulement sur un Windows démarré. |
| Support étendu (ESU) | Les mises à jour de Windows 10 postérieures au 14 octobre 2025 ne s'intègrent pas à une image : la dernière qui s'intègre est utilisée. Les éditions LTSC ont leurs propres dates. |
| WinRE d'un Windows installé | Celui d'un Windows éteint n'est pas mis à jour, et la partition de récupération n'est pas agrandie. |
| Dossier de montage utilisé | Un dossier ouvert seulement dans l'Explorateur n'est pas reconnu comme utilisé par lui. |
| Magasin de composants endommagé | Celui d'une image en construction n'est pas réparé : prendre une autre image. Le script exporté ne fait pas non plus cette réparation sur un Windows installé. |
| Conversion en ESD arrêtée par un plantage | Seule la première édition est refaite. |
| Mise à jour déjà présente | Certains paquets de Windows 11 24H2 et suivants ne s'ouvrent pas sans DISM : leur numéro KB ou leur révision décide. Un script exporté ne fait pas ce contrôle. |
| `/ResetBase` au premier démarrage | Le nettoyage commence dix minutes après l'ouverture de session. Ne pas éteindre le poste avant la fin (`ResetBase.log`). Avant une capture, `prepare-capture.ps1` le termine ou le laisse à chaque poste ; avec un autre outil de capture, attendre la fin. |
| Rapport de chaque ordinateur | FOG garde 4 096 octets par snapin : le rapport qu'il reçoit est raccourci, le rapport complet reste sur l'ordinateur et dans le dossier partagé. L'ordinateur écrit dans ce dossier avec son propre compte ; sans domaine, le partage doit accepter les anonymes. Une image Linux n'envoie son rapport que par FOG. Le snapin passe une seule fois : le rapport que l'ordinateur refait ensuite arrive dans FOG par **Demander un rapport**. |
| Avancement | Compté en étapes, pas en temps : l'export de l'image ou l'ISO peuvent sembler arrêtés. |
| Chocolatey | Pas de téléchargement pendant la construction : le poste a besoin d'Internet. |
| winget | Microsoft ne prend pas en charge `winget.exe` sous le compte SYSTEM. Certains paquets échouent ; choisir alors **Première ouverture de session**, ou le fichier MSI. |
| Stratégies de groupe | Les Préférences d'une GPO ne sont pas reprises. |
| Clé du constructeur (OEM) | Hors éditions Entreprise et Server, Windows ignore `SetupComplete.cmd`. Garder **Lancement** à **Automatique** ; avec **SetupComplete.cmd**, les logiciels et scripts prévus avant la première session ne s'exécutent pas. |
| Lancement automatique | Au premier démarrage, un événement 7000 ou 7009 peut paraître une fois dans le journal Système : le service NTLikeLaunch crée la tâche de lancement puis s'efface. |
| Type de réseau d'une carte | Posé seulement si la carte est reliée pendant la post-installation. |
| Lecteurs réseau | Une fenêtre de PowerShell peut paraître un instant à l'ouverture de session. |
| Nom donné par FOG d'après la carte intégrée | FOS ne voit que les cartes reliées : un portable branché par un dock seulement ne peut pas être nommé ainsi. |
| Nom demandé pendant l'installation | Si la fenêtre ne peut pas s'afficher, le nom est aléatoire et l'étape est en échec. Un compte préparé (`unsecureJoin`) rejoint le domaine sous un nom aléatoire. |
| Jonction par le fichier de réponses | Windows n'essaie qu'une fois : sans réseau pendant l'installation, le poste reste hors du domaine. |
| Compte ordinateur existant | Contrôlé seulement avec une jonction **Après l'installation**, si le compte porte l'identifiant SMBIOS noté par NTLike ou par WDS, ou l'adresse que WDS note sur un compte préparé : elle est comparée aux cartes du poste. |
| Inscription liée à un réseau dans FOG | L'avertissement sur l'entrée par défaut du menu PXE ne tient pas compte des profils d'inscription que FOG réserve à un réseau. |
| Hôte renommé dans FOG après le déploiement | Le poste garde la fiche du déploiement : le redéployer, ou supprimer `C:\Windows\Setup\ntlike-fog-host.txt`. |
| BypassNRO | De moins en moins fiable : créer un compte local dans le fichier de réponses. |
| Wi-Fi | Le profil n'est ajouté que si le poste a une carte Wi-Fi. |
| Kit réseau | Un seul disque par déploiement. BitLocker n'est pas activé. Un disque dynamique, un espace de stockage ou un membre de RAID fait poser la question. |
| Règle du disque | Le choix automatique s'appuie sur VBScript et WMI dans WinPE. Sans eux, le disque est demandé. Dans l'installation de Windows, un SSD SATA n'est pas reconnu et le numéro de série d'un NVMe peut différer : le disque est alors demandé. Le client WDS ne l'applique pas : le disque se choisit sur le poste. |
| Disque dans FOG | FOG ne reconnaît ni modèle, ni plage de taille, ni NVMe : il demande alors le disque si le poste en a plusieurs. Il n'inventorie qu'un disque par poste. Revenir à **Choisi par FOG** n'efface pas la règle déjà écrite sur les hôtes : la publication les compte. |
| Secure Boot : chargeur | Une ISO ne démarre qu'avec un seul chargeur UEFI, et `bcdboot` n'en écrit qu'un sur le disque. |
| Secure Boot : contrôle d'un support | Ni un `install.esd` à compression solide, ni un jeu de `.swm`. Les fichiers révoqués sont ceux de la liste de Microsoft du 7 juillet 2026 ; une révocation plus récente demande un fichier `dbx`. |
| Secure Boot : certificats de 2023 | C'est Windows qui les installe. Un micrologiciel dont le constructeur n'a pas signé la nouvelle KEK garde ceux de 2011 : il lui faut sa mise à jour. |
| Assistants | Une application réglée pour accepter seule les questions répond à votre place. Un assistant qui a aussi un terminal peut agir en dehors de NTLike. Le preset ouvert n'est accessible qu'au même utilisateur, au même niveau d'élévation ; construire sous Windows demande une application lancée en administrateur. Un mot de passe tapé dans un script n'est masqué que sous ses formes courantes. |
| Recherche | Donne le focus à quatre réglages sur cinq ; pour les autres, seule la page s'ouvre. |
| Filtre **Différents de l'image** | Demande une image ouverte, et ne compte pas ce qu'elle ne montre pas. |
| Essai dans une machine virtuelle | Hyper-V demande Windows Professionnel, Entreprise, Éducation ou Server. Lancé sous Linux, NTLike n'essaie que les images Linux, avec QEMU et sans puce TPM. Le gardien local que Hyper-V crée pour la première puce TPM reste sur l'ordinateur. Hyper-V ne prend que les disques VHD et VHDX. Si `vmicvmsession` est désactivé ou retiré, la machine est contrôlée éteinte, sur son disque : logiciels, pilotes et secrets ne le sont pas. Pour une image que NTLike n'a pas construite, une fonction protégée absente est « à regarder » : rien ne dit si Windows l'avait. |
| Image à jour : mots de passe à saisir | Demandés avant le téléchargement pour Windows ; pour Linux, une fois l'image téléchargée. |
| Image à jour renommée après une coupure | La construction recommence au début ; l'ancienne image reste sous son ancien nom. |
| Image à jour : emplacement changé | L'image est refaite au nouvel emplacement, pas copiée ; l'ancien fichier reste où il était. |
| Image à jour depuis un fichier `.wim`, `.esd` ou `.swm` | Le fichier est copié dans l'espace de travail avant d'être modifié : il faut sa place en plus. Le résultat ne peut être qu'un WIM. |
| Import WDS avec remplacement | L'image est importée deux fois, pour que l'ancienne reste jusqu'au bout : deux fois plus long, et la place d'une image de plus. |
| Windows Server d'évaluation | La conversion se fait sur le serveur installé, pas dans l'image. Jamais essayée. |
| Pilotes fournis avec Windows | Leur retrait supprime le paquet, mais certains fichiers `.sys` restent. |
| Pilotes de `boot.wim` et de WinRE | Connus seulement une fois l'image montée ; avant, l'état est « À vérifier ». |
| Listes de matériel de pnputil (XML) et de NTLite | Formats non documentés : un champ inconnu est ignoré. |
| Listes de matériel de `Get-PnpDevice` et de msinfo32 | Identifiants incomplets : un périphérique sans pilote reste « À vérifier ». Le relevé de NTLike et `pnputil /enum-devices /deviceids` les donnent tous. |
| Langue retirée par son nom sur un Windows démarré | Celle du système reste tant que la nouvelle n'est pas réglée. Celle d'un compte est retirée : ce compte prend celle du système. |
| Édition d'un Windows installé | Sans retour, sauf d'Entreprise ou d'Éducation vers Professionnel. Windows Server démarré : DISM veut la clé sur sa ligne de commande ; NTLike donne la commande et ne la lance pas. |
| Preset appliqué après une mise à niveau | Sans logiciels, scripts de post-installation, mises à jour, pilotes ni applications ajoutées : lancer ensuite `ntlike host apply`. |
| Copie anonyme | Un numéro de série de disque Linux est reconnu à sa forme (au moins dix signes dont quatre chiffres, ou la fin d'un chemin `/dev/disk/by-id`) : un modèle qui y ressemble est remplacé aussi. |
| Correction d'un Windows installé | Pas de retour arrière : garder un point de restauration ou une sauvegarde. Windows Server n'a pas de point de restauration. |
| Mise à niveau avec une image personnalisée | Microsoft ne prend en charge que les mises à jour, langues et fonctionnalités à la demande ajoutées, pas les applications, réglages ou pilotes modifiés. |
| Preset repris d'un Windows installé | Demande son image d'origine en `.wim`. Pilotes, logiciels, comptes et fichiers ne sont pas repris. |
| Import | Les commentaires d'un fichier de réponses ne sont pas repris ; de `CustomSettings.ini`, seule la section `[Default]` l'est ; de NTLite, seulement ce que Windows nomme lui-même. Les applications du Microsoft Store et, sur cet ordinateur, les logiciels hors catalogue sont listés, pas repris. **Non repris** garde les noms du fichier d'origine. |

## Retraits risqués

NTLike prévient et laisse faire. Un retrait ne se répare pas toujours sur le poste installé : garder la source et le preset, et reconstruire.

| Retrait | Conséquence |
|---|---|
| Magasin de composants réduit | Plus aucune mise à jour, fonctionnalité ni langue. L'image ainsi réduite n'a jamais été démarrée. |
| Windows Update | Plus de correctifs de sécurité. |
| Defender, SmartScreen, Sécurité Windows | Plus de protection sans autre antivirus. |
| WebView2 | Widgets, Outlook, Teams et d'autres logiciels ne démarrent plus. |
| Microsoft Store, Programme d'installation d'application | Plus d'applications du Store, plus de winget ni de `.msix`. |
| WinRE | Plus de réparation du démarrage ni de réinitialisation. |
| Impression, Bureau à distance, biométrie | Fonctions perdues, y compris pour les logiciels qui les utilisent. |
| Dépendance d'un service retirée | Le service démarre, mais ce qu'il demandait à l'autre échoue. |
| Plateforme de sécurité des antivirus (wesp) | Les antivirus qui s'appuient dessus ne protègent plus. |
| Commande tar, netplwiz, ctl3d32 | Les scripts qui appellent `tar.exe`, la fenêtre des comptes avancés et les logiciels des années 1990 ne fonctionnent plus. |
| Pilotes fournis avec Windows | Poste sans disque, sans réseau ou sans clavier, si le matériel en dépend. |
| Fichiers ou paquets choisis à la main | Installation ou démarrage impossibles, sans avertissement de Windows. |

Une mise à jour de Windows peut réinstaller une partie de ce qui a été retiré. L'effet de chaque [ensemble](presets.md#ensembles-à-retirer) sur un
Windows installé n'a pas été vérifié un par un.

## Secrets

### Où ils sont

| Endroit | Forme | Supprimé |
|---|---|---|
| Preset, « Demandé à la construction » ou variable d'environnement | Absent du preset | |
| Preset, « Chiffré » | Chiffré par Windows, lisible seulement sur cet ordinateur | Avec le preset |
| Preset, « En clair » | Lisible | Avec le preset |
| Fichier de réponses, dans l'image, l'ISO ou la clé | Base64, soit lisible ; en clair pour la jonction | Sur le poste, à la fin de la post-installation. Jamais sur l'ISO ni la clé |
| Scripts de l'image | En clair, réservés à SYSTEM et aux administrateurs du poste | À la fin de la post-installation ; mot de passe de jonction : une fois l'ordinateur joint, ou après trente jours sans réseau |
| Script exporté | Demandés au lancement ; sinon encodés, ou dans un dossier à part | À la main |
| WinPE du kit réseau, si l'option est cochée | En clair, servi par PXE | Jamais |
| Snapins et mot de passe de jonction | Lisibles par les administrateurs de FOG | À la main |
| Image importée dans WDS | Lisible par tout utilisateur du domaine | À la main |
| `Images\*.image.json` | Adresse de téléchargement complète | Avec l'image |

NTLike n'écrit aucun secret dans ses journaux. **Oublier les mots de passe saisis**, page **Appliquer**, efface ceux de la session.

### Ce qui reste possible

- Les arguments secrets d'un installateur se voient dans la liste des processus du poste pendant l'installation.
- Pour chaque utilisateur, un script ou des arguments secrets sont lisibles par tous les utilisateurs du poste.
- Le mot de passe d'un compte commun de lecteur réseau peut être retrouvé par tout utilisateur du poste.
- Une stratégie de journalisation de PowerShell écrit dans le journal d'événements le texte des scripts du preset, secrets compris : NTLike le signale
  sans l'effacer.
- Le mot de passe de l'ouverture de session automatique reste sur le poste si **Nettoyer les fichiers de réponses** est désactivé et que le preset n'a
  aucun travail de post-installation : NTLike n'y installe alors rien qui puisse l'effacer.
- Un poste arrêté avant la fin de l'installation garde ses secrets : l'effacer.

Utiliser des comptes limités : jonction seule, lecture seule du partage, jeton FOG à durée courte. Changer leur mot de passe après un déploiement.

## Preset reçu

Un preset peut contenir des programmes. Il peut :

- lancer n'importe quelle commande sur l'ordinateur de construction, en administrateur (page **Commandes**) ;
- installer des logiciels et exécuter des scripts sur chaque poste ;
- créer des comptes administrateurs, ajouter des certificats de confiance, ouvrir le pare-feu ;
- envoyer des données au serveur FOG ou WDS qu'il indique ;
- lire les variables d'environnement qu'il nomme.

L'ouvrir n'exécute rien. Avant d'appliquer un preset reçu, relire **Commandes**, **Logiciels**, **Post-installation** et le plan :

```powershell
ntlike preset show recu.ntlike.json
ntlike plan recu.ntlike.json --source D:\ISO\Win11.iso --commands -o plan.txt
```
