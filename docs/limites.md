# Limites, risques et secrets

## État des essais

Ce qui a fonctionné pour de vrai, et ce qui n'a été vérifié que par des tests automatiques ou des simulations.

### Construction et installation

Essais des 22 et 23 décembre 2026 sur un serveur Windows Server 2025, avec Windows 11 Entreprise 25H2 d'évaluation, en français.

| Point | État |
|---|---|
| Téléchargement de l'image d'évaluation | réussi, 14 min |
| Construction : retraits, registre, pilotes, WinRE, `boot.wim`, ISO, disque virtuel | réussie, 53 min avec l'import dans WDS |
| Import dans WDS | réussi, 21 min |
| Installation : nom, fuseau, comptes, pilotes, pare-feu, service, imprimante, tâches, 7-Zip, redémarrages | réussis |
| Installation sans réseau et sans personne, session rouverte après chaque redémarrage | réussie, 21 min jusqu'à la fin de la première session |
| Jonction au domaine (contrôleur Samba) : nom, unité d'organisation, session d'un compte du domaine | réussie |
| winget pendant l'installation, ou récupéré à la construction | réussi |
| Chocolatey pendant l'installation | coupé par un redémarrage de Windows ; corrigé depuis, correction non essayée |
| Commandes de première session du fichier de réponses | perdues ; corrigé depuis, correction non essayée |
| Suppression du fichier de réponses en fin d'installation | jusqu'à une heure après la première session ; immédiate depuis, non essayé |
| Lancement avec une clé du constructeur, reprise après une coupure de courant | non essayés sur un vrai poste |
| Cartes réseau, proxy et lecteurs réseau | essayés avec des commandes simulées seulement |
| Nom de repli **Aucun** : attente, tâche planifiée, contrôle du compte ordinateur | essayés avec un Windows et un annuaire simulés |

Une seule image réelle a été ouverte. Windows 10, Windows Server, les autres langues et ARM64 n'ont été essayés qu'avec des données de test :
construire d'abord une image, et l'installer dans une machine virtuelle.

### Téléchargement et clé USB

| Point | État |
|---|---|
| Listes de Windows 10 et 11, versions plus anciennes, évaluations de Windows 11 Entreprise et de Windows Server 2012 R2 à 2025 | lues sur les serveurs de Microsoft le 23 décembre 2026 |
| Listes d'Ubuntu, d'Ubuntu Core et des variantes d'Ubuntu | lues en entier sur les serveurs d'Ubuntu le 23 décembre 2026 ; quatre fichiers reçus, dont deux après une coupure |
| Listes de NixOS | lues le 22 décembre 2026, aucun fichier reçu |
| Listes des autres distributions Linux | jamais lues chez l'éditeur : écrites d'après la documentation et des outils qui les lisent |
| Préparation d'un `.esd` avec le vrai DISM | non essayée |
| Mises à jour en ligne | non essayées avec une vraie construction |
| Packs de pilotes Dell, HP et Lenovo | non essayés avec de vrais fichiers |
| Clé USB | jamais écrite pour de vrai, ni démarrée |

### FOG et démarrage réseau

Ce qui a été essayé est dans [fog.md](fog.md#ce-qui-a-été-essayé). Restent à vérifier :

- un ordinateur réel, UEFI ARM64 et UEFI 32 bits ;
- le vrai WinPE signé par Microsoft avec Secure Boot, et en BIOS ;
- le script du DHCP de Windows Server ;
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

Seul l'import dans WDS a été essayé sur un vrai serveur. Le démarrage d'iPXE par WDS l'a été en machine virtuelle, BIOS et UEFI, avec un serveur
WDS simulé : jusqu'au noyau d'Ubuntu 20.04, et jusqu'à la demande du programme de démarrage de Windows. Restent à vérifier :

- `Set-NtlikeWdsBoot.ps1` et IIS sur un vrai Windows Server ;
- le retour à Windows jusqu'au bout : un défaut de `wdsmgfw.efi` lancé par iPXE 2.0.0 est signalé ;
- Secure Boot activé, les postes ARM64 et UEFI 32 bits ;
- le kit réseau et la gestion du serveur depuis la page **WDS**.

## Ce que NTLike ne fait pas

| Sujet | Limite |
|---|---|
| Système | Construire demande Windows 64 bits et un compte administrateur. |
| Reprise | Possible à une étape choisie tant que NTLike reste ouvert. Ensuite, recommencer. |
| Avancement | Compté en étapes, pas en temps : l'export de l'image ou l'ISO peuvent sembler arrêtés. |
| Chocolatey | Pas de téléchargement pendant la construction : le poste a besoin d'Internet. |
| winget | Microsoft ne prend pas en charge `winget.exe` sous le compte SYSTEM. Certains paquets échouent ; choisir alors **Première ouverture de session**, ou le fichier MSI. |
| Stratégies de groupe | Les Préférences d'une GPO ne sont pas reprises. |
| Clé du constructeur (OEM) | Hors éditions Entreprise et Server, Windows ignore `SetupComplete.cmd`. Garder **Lancement** à **Automatique** ; avec **SetupComplete.cmd**, les logiciels et scripts prévus avant la première session ne s'exécutent pas. |
| Lancement automatique | Au premier démarrage, un événement 7000 ou 7009 peut paraître une fois dans le journal Système : le service NTLikeLaunch crée la tâche de lancement puis s'efface. |
| Type de réseau d'une carte | Posé seulement si la carte est reliée pendant la post-installation. |
| Lecteurs réseau | Une fenêtre de PowerShell peut paraître un instant à l'ouverture de session. |
| Nom donné par FOG d'après la carte intégrée | FOS ne voit que les cartes reliées : un portable branché par un dock seulement ne peut pas être nommé ainsi. |
| Compte ordinateur existant | Contrôlé seulement avec une jonction **Après l'installation**, si le compte porte l'identifiant SMBIOS noté par NTLike ou par WDS. |
| BypassNRO | De moins en moins fiable : créer un compte local dans le fichier de réponses. |
| Wi-Fi | Le profil n'est ajouté que si le poste a une carte Wi-Fi. |
| Kit réseau | Un seul disque, effacé en entier. BitLocker n'est pas activé. |
| Windows Server d'évaluation | La conversion se fait sur le serveur installé, pas dans l'image. Jamais essayée. |
| Pilotes fournis avec Windows | Leur retrait supprime le paquet, mais certains fichiers `.sys` restent. |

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
| Scripts de l'image | En clair, réservés à SYSTEM et aux administrateurs du poste | À la fin de la post-installation |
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
- Une stratégie de journalisation des blocs de script PowerShell écrit dans le journal d'événements le texte des scripts qui contiennent un secret :
  NTLike le signale sans l'effacer.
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
