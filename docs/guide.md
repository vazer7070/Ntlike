# Guide

Les pages, dans l'ordre du menu, puis quatre [exemples complets](#exemples), pour une image Windows. Pour une image Linux :
[linux.md](linux.md). Les pages remplissent un preset, un fichier `.ntlike.json` à enregistrer et à réutiliser ; l'image n'est modifiée que
par **Appliquer**. Les pages **FOG**, **PXE** et **WDS** agissent aussi directement sur les serveurs, et **Clé USB…** sur la clé.

- [Source](#source) : [Accueil](#accueil), [Source](#page-source), [Télécharger](#télécharger), [Espace de travail](#espace-de-travail),
  [Windows installé](#windows-installé), [Reprendre l'existant](#reprendre-lexistant),
  [Annuler, chercher, relire](#annuler-chercher-relire), [Assistants](#assistants)
- [Alléger](#alléger) : [Composants](#composants), [Tâches planifiées](#tâches-planifiées), [Fichiers](#fichiers)
- [Intégrer](#intégrer) : [Mises à jour](#mises-à-jour), [Pilotes](#pilotes), [Fonctionnalités](#fonctionnalités), [Ajouts](#ajouts),
  [Logiciels](#logiciels)
- [Configurer](#configurer) : [Réglages](#réglages), [Services](#services), [Registre](#registre), [Paramètres système](#paramètres-système),
  [Bureau](#bureau), [Réseau et sécurité](#réseau-et-sécurité), [Fichier de réponses](#fichier-de-réponses), [Domaine](#domaine),
  [Post-installation](#post-installation), [Commandes](#commandes)
- [Déployer](#déployer) : FOG, PXE, WDS, Kit réseau
- [Finaliser](#finaliser) : [Images de démarrage](#images-de-démarrage), [Support](#support), [Sortie](#sortie), [Appliquer](#appliquer)

## Source

### Accueil

![Accueil](images/accueil.png)

Ouvrir une image, un preset, ou un des dix [modèles](presets.md#modèles-fournis). Une image ou un preset se dépose aussi sur cette page.

### Page Source

![Source](images/source.png)

- Ouvrir un ISO, un `.wim`, un `.esd`, un `.swm`, ou le dossier d'un support.
- Cocher les éditions à traiter. Les autres restent dans l'image, sauf si **Sortie** les supprime.
- **Montage** ouvre une édition en lecture seule : les autres pages montrent alors ce qu'elle contient. C'est facultatif.
  **Lecture-écriture** sert à modifier l'image soi-même, avec d'autres outils.
- **Convertir…** fait d'une image un WIM, un ESD, un SWM, un disque virtuel, un dossier ou un ISO, avec les éditions choisies. Un disque virtuel passé par
  sysprep devient une image. Plusieurs images sont réunies dans un support ou un seul fichier ; le programme d'installation est celui de la plus récente.
- Le menu **…** d'une édition la renomme, la copie, la déplace ou la supprime. NTLike demande confirmation avant de remplacer le fichier.

### Télécharger

![Télécharger](images/telecharger.png)

Images de Windows depuis Microsoft, et de Linux depuis chaque distribution : [telechargement.md](telechargement.md).

**Image à jour** : choisir le système, la version, les éditions, la langue et les mises à jour, puis **Ajouter** et **Construire**. **Mettre à jour** refait
l'image quand l'éditeur publie du nouveau ; la précédente reste en place jusque-là. Détail : [telechargement.md](telechargement.md#image-à-jour).

Deux compositions au même emplacement se remplacent l'une l'autre, et chacune refait son image à son tour (`NTL-CMP-106`) : donnez-leur des noms
différents. Le build qu'un preset fige (`updates.online.build`) vaut pour une composition aux dernières mises à jour (`NTL-CMP-107`) ; celle qui
choisit un build garde le sien. Une définition modifiée à la main qui ne se lit plus est listée **Illisible**, et `ntlike compose build --all` finit
par le code 3 : corrigez le fichier, ou oubliez-la avec `ntlike compose delete`.

### Espace de travail

![Espace de travail](images/espace-de-travail.png)

Dossier des constructions, `C:\NTLike` par défaut : 40 Go libres, sur un disque local en NTFS.

| Dossier | Contenu |
|---|---|
| `Media` | Support modifié |
| `Output` | Résultats : ISO, FOG, WDS, PXE, kit réseau |
| `Images`, `Updates`, `Drivers`, `Software` | Téléchargements |
| `Logs` | Journaux des constructions |

**Outils** montre les programmes trouvés ; **Linux**, le système qui modifie les [images Linux](linux.md#préparer-lordinateur). L'ADK est
facultatif : il apporte `oscdimg` (ISO plus rapide), WinPE, et un DISM récent. Un DISM plus ancien que l'image peut échouer : installer
l'ADK de la version de l'image.

**Anciens montages** nettoie ce qu'une construction interrompue a laissé. Si le dossier de montage est utilisé par un autre programme, le journal donne
le nom et le numéro (PID) des programmes à fermer.

**Processeurs utilisés** limite les processeurs laissés à DISM et aux autres programmes d'une construction ; **Automatique** les laisse tous. En ligne de
commande : `ntlike build --processors 4`.

### Windows installé

**Ouvrir** lit cet ordinateur, un autre volume ou un disque virtuel ; **Composants**, **Mises à jour** et les autres pages montrent alors ce qu'il
contient. La lecture ne modifie rien. Chaque modification nomme l'ordinateur et demande une confirmation. Un disque virtuel n'est écrit que pendant une
modification confirmée ; NTLike nomme avant les points de contrôle qu'elle rendrait inutilisables.

- **Preset** : **Comparer** donne « Conforme » ou les différences, à enregistrer en HTML ou en JSON ; **Appliquer…** les corrige. **Script…** fait de même
  sur un poste sans NTLike. **Reprendre ce Windows…** écrit un preset de départ d'après son image d'origine (`.wim` de la même version).
  Les langues et l'édition en font partie. Un Windows client prend ses langues dans les fichiers fournis, sinon dans Windows Update ; Windows Server demande
  l'ISO de langues de sa version. **Changer d'édition** : la confirmation nomme les deux éditions et dit quand le changement est sans retour. Windows
  redémarre seul dans les deux heures ; ne le redémarrez pas pendant le changement.
- **Réparer** : magasin de composants, fichiers système, Windows Update, applications, récupération, démarrage, WMI. **Vérifier** ne modifie rien.
  Tout coché, Windows Update et le démarrage ne sont refaits que s'ils sont abîmés ; cochés seuls, ils le sont toujours.
- **Mettre à niveau** : réinstalle Windows ou le met à niveau avec un support, en gardant applications et fichiers. **Contrôler** et **Analyser** disent avant
  si c'est possible ; **Dernier résultat** lit les journaux de Setup. Une autre édition est annoncée, pas refusée : Setup décide. **Script…** écrit aussi
  celui du preset, à garder à côté. **Comptes existants** y ajoute les réglages personnels de chaque compte.
- **Mettre à jour** : Windows Update ou les mises à jour du preset, l'historique et ses échecs, et la tâche qui refait les retraits après une mise à jour.
  Si une mise à jour du preset échoue parce que le magasin de composants est endommagé (`0x80073712`, `0x8007371B`), NTLike le répare une fois, puis
  l'installe de nouveau ; le rapport montre les deux. Avec `bootImage.serviceWinRE`, l'étape **Environnement de récupération (WinRE)** met les mises à jour
  Safe OS et les pilotes de WinRE dans celui de l'ordinateur, si sa partition a 250 Mo libres.

Pour faire une image de ce PC : [capture d'une machine de référence](fog.md#avec-une-machine-de-référence).

### Reprendre l'existant

Le menu **Preset** importe un fichier de réponses, un preset de NTLike ou de NTLite, `CustomSettings.ini` de MDT, un `.reg`, une liste winget ou Chocolatey,
un dossier de mises à jour, l'image montée ou cet ordinateur. Un fichier déposé sur la fenêtre est reconnu à son contenu. Chaque réglage est montré avant
d'être pris ; ceux d'un fichier de réponses sans équivalent vont dans son onglet **Autres**. Un preset vide prend le système, Windows ou Linux, de ce
qu'il reçoit. Les fichiers d'un preset repris dans un autre dossier restent les siens : `{preset}` et les chemins relatifs deviennent le chemin de son dossier.

- **Comparer…** montre les différences entre deux presets, avec les noms et l'ordre des pages. La recherche trouve un réglage par son nom, sa valeur ou son
  chemin dans le fichier, montré dans l'infobulle. Un réglage que NTLike ne reconnaît pas dans l'autre fichier est signalé au-dessus de la comparaison.
- **Versions…** liste les 50 derniers enregistrements, un an au plus, avec la date de leur dernière construction. Les champs de mot de passe y sont
  chiffrés ; un secret écrit dans un script ou une valeur de registre y reste tel quel. Un travail interrompu est proposé au démarrage suivant.
- **Copie anonyme…** remplace mots de passe, clés, noms, adresses et chemins, et en montre la liste : la relire avant de partager le fichier.

### Annuler, chercher, relire

- **Annuler** et **Rétablir** (`Ctrl+Z`, `Ctrl+Y`) défont tout changement du preset, import compris.
- `Ctrl+F` cherche dans toutes les pages, les catalogues et l'image ouverte.
- **Modifications…** (`Ctrl+M`), dans le menu **Preset**, montre ce que le preset change, page par page ; chaque ligne s'annule seule.
  **Non enregistrées** s'en tient aux changements depuis le dernier enregistrement.
- L'étoile d'une ligne la garde dans le filtre **Favoris**, pour toutes les images et tous les presets.
- NTLike prévient avant d'enregistrer un preset dont le fichier a changé depuis son ouverture.

### Assistants

Une application qui parle le protocole MCP peut lire le preset ouvert et, si vous l'autorisez, le modifier et construire. `ntlike mcp add <nom>` donne la
configuration à y mettre : [référence](cli.md#assistants).

NTLike est lancé en administrateur : lancez l'application de la même façon, sinon elle ne voit pas le preset ouvert et vous demande avant d'écrire un
fichier. Une construction qui attend un mot de passe à saisir ne démarre pas : l'assistant vous donne la commande à lancer.

## Alléger

### Composants

![Composants](images/composants.png)

Applications, applications système, capacités, fonctionnalités, paquets, et ensembles (Edge, OneDrive, Copilot, Defender…). La colonne **Risque**
prévient ; rien n'est interdit. Conséquence de chaque ensemble : [presets.md](presets.md#ensembles-à-retirer).

- **Protections** : cocher ce qui doit marcher (impression, domaine, Bureau à distance, Windows Update…). Les retraits qui l'abîmeraient ne sont pas
  faits et affichent « Conservé pour … » ; décocher les rétablit. Les services dont une fonction dépend et leurs fichiers, lus dans l'image, sont gardés
  avec elle. L'image est contrôlée avant d'être enregistrée : ce qui manque est signalé, sans arrêter la construction.
- **Niveau** : **Natif** se limite à ce que Windows sait retirer lui-même, **Mises à jour conservées** garde les paquets, le magasin de composants,
  Windows Update et les services dont il dépend, **Sans limite** permet tout.
- **Dépendances** : une ligne sélectionnée montre à quoi elle sert et ce dont elle dépend. Si un retrait casse autre chose, **Les retirer aussi** ou
  **Garder**.
- Un **Composant d'interface (Filons)**, ou d'un autre mot, est une partie de Windows 11 que Microsoft ne documente pas ; les applications qu'elle
  contient sont affichées. La protection **Clavier tactile** garde aussi l'écriture manuscrite et le panneau des emojis.

**Avancé** : retirer les anciennes versions des applications, supprimer les fichiers des fonctionnalités désactivées, rendre supprimables les paquets
masqués, réduire le magasin de composants. Ce dernier choix est définitif : plus aucune mise à jour. **Bloquer le retour des applications** écrit la
stratégie de Microsoft qui empêche Windows et le Store de réinstaller les applications retirées, sauf celles que le preset installe : Windows 11 24H2
à jour d'avril 2026 et suivants, éditions Entreprise et Éducation.

### Tâches planifiées

![Tâches planifiées](images/taches.png)

Retirer, désactiver, activer ou créer des tâches. **Activer** remet en marche une tâche désactivée, dans l'image comme sur un Windows installé.
**Importer (.xml)…** reprend une tâche exportée du Planificateur.

### Fichiers

![Fichiers](images/fichiers.png)

- **Image** : parcourir l'image montée, extraire, remplacer, retirer.
- **À retirer** : motifs, `Windows\Web\*\img*.jpg` ; `!` devant un motif conserve.
- **À copier** : fichiers et dossiers ajoutés à l'image, et dossier `$OEM$`.

## Intégrer

### Mises à jour

![Mises à jour](images/mises-a-jour.png)

- **Paquets** : fichiers `.msu` et `.cab`, rangés dans le bon ordre. **Éditions** réserve une mise à jour à un index (`6`) ou à un identifiant
  (`Enterprise*`) ; vide : toutes.
- **En ligne** : **Mises à jour de la source** cherche les dernières pour l'image ouverte ; la recherche accepte un numéro de KB ou un
  identifiant matériel. **Télécharger et ajouter** les fige dans le preset. **À chaque construction** cherche les nouvelles à chaque fois, une
  fois par version de Windows si la source en réunit plusieurs.
- **Composants** : Microsoft Defender à jour dans l'image ou au premier démarrage ; winget, Terminal, Windows App Runtime, PowerShell 7 ou WSL dans leur
  dernière version.

Une mise à jour que l'image contient déjà est passée. À la fin, le rapport liste les mises à jour de chaque image et nomme celles qui manquent.

**Garder l'image une fois mise à jour** : la construction suivante repart de l'édition gardée si la source, les retraits, les mises à jour et les
pilotes n'ont pas changé. `ntlike updates cache` montre la place occupée ; **Vider** la libère.

Chaque fichier est contrôlé avec l'empreinte de Microsoft. **Mises à jour définitives (/ResetBase)** réduit l'image, sans désinstallation possible
ensuite. [Référence](presets.md#updatesonline--mises-à-jour-en-ligne).

### Pilotes

![Pilotes](images/pilotes.png)

- **À ajouter** : dossiers de `.inf`. **Exporter les pilotes de ce PC…** copie ceux d'un poste déjà installé. **Seulement pour le matériel importé**
  n'ajoute que les pilotes utiles aux postes ; **Contenu** montre ceux qui sont écartés et la place gagnée.
- **Matériel** : relever ce PC, ou importer les listes d'autres postes (pnputil, `Get-PnpDevice`, msinfo32, NTLite). Chaque modèle est complet, ou nomme les
  périphériques sans pilote ; **Chercher le pilote** interroge le catalogue de Microsoft.
- **Par modèle** : packs Dell, HP et Lenovo. **Ce PC** ou **Postes de FOG** propose les modèles ; pour un autre fabricant, donner l'adresse du
  pack. Les packs gardés sur le disque se suppriment un par un, par ancienneté, ou quand ils ne servent plus.
- **Pilotes tiers**, **Fournis avec Windows** : pilotes à retirer.

**Images** choisit où vont les pilotes. Un contrôleur de stockage inconnu du programme d'installation doit aller aussi dans les images de
démarrage.

### Fonctionnalités

![Fonctionnalités](images/fonctionnalites.png)

Activer ou désactiver. .NET Framework 3.5 prend ses fichiers dans `sources\sxs` du support, choisi par défaut. À partir de Windows 11 26H1, il s'installe
au premier démarrage avec le programme de Microsoft.

**Surveillance du système (Sysmon)** : une fois la fonctionnalité activée, **Démarrer Sysmon** lance la surveillance au premier démarrage, avec votre
fichier de configuration ou celle d'origine. Une image d'avant 2026 ne l'a qu'avec les mises à jour du preset.

### Langues

Cocher les langues à ajouter ou à retirer, et choisir celle par défaut. **Options** : composants ajoutés avec chaque langue, programme d'installation,
WinRE, toutes les langues dans chaque édition ou une édition par langue.

**Fichiers à fournir** nomme ce qui manque : **Télécharger** prend l'ISO de Microsoft quand son adresse est publique, sinon donner l'ISO ou le dossier.
Les fichiers donnés une fois sont proposés la fois suivante.

En ligne de commande : `ntlike languages list --build 26100`, `ntlike languages image D:\Montage`, `ntlike languages get windows-11-24h2 --output D:\ISO`.

### Ajouts

![Ajouts](images/ajouts.png)

Capacités (OpenSSH, outils RSAT…) et applications `.appx` ou `.msix`. **Tous les outils RSAT** les coche d'un coup. **Dossiers et ISO**
liste, comme pour les langues, où prendre leurs fichiers ; Windows Update peut aussi les fournir.

### Logiciels

![Logiciels](images/logiciels.png)

Installés sur le poste, après Windows : MSI, EXE, MSIX, winget, Chocolatey, PowerShell, commande, `.reg`. **Catalogue** en propose 168 ;
**Dossier…** ajoute tous les installateurs d'un dossier.

| Besoin | Réglage |
|---|---|
| Moment | **Phase** : avant la première session (compte SYSTEM), première session, ou chaque utilisateur. Une session ouverte plus tôt attend la fin de la phase SYSTEM (cinq minutes au plus pour « chaque utilisateur ») |
| Seulement certains postes | **Conditions** : modèle `Latitude 5*`, fabricant, portable ou fixe, nom `COMPTA-*`, édition, build |
| Ne pas réinstaller, vérifier le résultat | **Détection** : code MSI, fichier, registre ou script |
| Redémarrer entre deux logiciels | **Redémarrage** : la suite reprend où elle en était |
| Mot de passe ou clé de licence | **Arguments secrets** : absents des journaux de NTLike ; `{secret}` les place dans les arguments. Si Windows note la ligne de commande des programmes (audit des processus), `PostSetup.log` le dit |
| Poste sans Internet | **Télécharger pendant la construction** : adresse https ou winget, pas Chocolatey |
| FOG | [**Snapin FOG**](fog.md#snapins) : image et snapin, image seulement, ou snapin seulement |

Un paquet `.msi` fait pour un seul utilisateur est reconnu, et proposé à la première session de chaque utilisateur.

## Configurer

### Réglages

![Réglages](images/reglages.png)

385 réglages prêts : confidentialité, sécurité, interface, Edge, Windows Update… **Recommandés** choisit ceux que NTLike conseille. **Copier dans
Registre** transforme un réglage en opérations modifiables.

### Services

![Services](images/services.png)

Mode de démarrage, suppression, création. **Conseillés** applique le mode conseillé aux services sans risque. Quand d'autres services dépendent de
celui que vous retirez, **Retirer la dépendance** les laisse démarrer sans lui, **Les retirer aussi** les retire, **Garder** annule le retrait.

### Registre

![Registre](images/registre.png)

- **Opérations** : ajoutées une par une ou importées d'un `.reg`, appliquées dans l'ordre.
- **Image** : registre de l'édition montée ; toute modification devient une opération.
- **Fichiers .reg** : importés tels quels.

`HKCU` écrit dans le profil par défaut, donc pour chaque nouvel utilisateur.

### Paramètres système

![Paramètres système](images/parametres-systeme.png)

Nom, conversion d'édition et clé, langues, fuseau horaire, alimentation, associations de fichiers, menu Démarrer, informations du fabricant.

**Dossiers du menu** choisit les dossiers montrés à côté du bouton d'alimentation du menu Démarrer de Windows 11, pour les nouveaux comptes. Dans
« Fabricant », **Support assuré par** et **Application** complètent les coordonnées du support.

### Bureau

![Bureau](images/bureau.png)

Fond d'écran, écran de verrouillage, image de compte, raccourcis, polices.

### Réseau et sécurité

![Réseau et sécurité](images/reseau-securite.png)

Cartes, proxy, lecteurs réseau, certificats, Wi-Fi, pare-feu, fichier `hosts`, variables d'environnement, imprimantes, stratégies de groupe
(`Registry.pol`, dossier `GroupPolicy` ou sauvegarde de GPO).

- **Cartes** : adresse fixe ou automatique, passerelles, DNS, VLAN, nom et type de réseau, pour la première carte connectée, un nom, un motif ou
  une adresse MAC. **Postes** limite une ligne à certains ordinateurs ; **Importer…** lit un `.csv` d'une ligne par poste.
- **Proxy** : adresse, exceptions, script de configuration ; pour tous les comptes et les services, ou au départ des nouveaux comptes.
- **Lecteurs** : à chaque session ou une fois, avec le compte de chacun ou un compte commun. Un serveur absent ne retarde pas l'ouverture de
  session.

### Fichier de réponses

![Fichier de réponses](images/fichier-de-reponses.png)

1. Cocher **Créer le fichier de réponses**.
2. **Sur le support** pour une ISO ou une clé USB ; **Dans l'image** pour FOG, WDS ou un disque virtuel.
3. **Général** : édition, clé, langue. **Disque** : partitions et disque à effacer. **Seul disque interne** convient à la plupart des postes ; s'il y en a
   plusieurs, l'installation demande lequel. **Comptes** : au moins un compte local, sinon Windows en demande un. **Système** : écrans masqués,
   Bureau à distance.
4. **Aperçu** montre le fichier produit.

**Déjà dans l'image** montre les fichiers de réponses d'une image capturée : **Reprendre…** les charge dans le preset, **Supprimer l'ancien de
l'image** les efface. **Image en mode S** prévient que seules les applications du Microsoft Store s'ouvriront.

Donner toujours le même nom à un poste réinstallé, docks compris : [domaine.md](domaine.md#nom-du-poste). Avec **Demandé à l'installation**, une
fenêtre demande le nom pendant l'installation ; **Nom proposé** la remplit d'avance.

### Domaine

![Domaine](images/domaine.png)

[domaine.md](domaine.md).

### Post-installation

![Post-installation](images/post-installation.png)

Scripts exécutés sur le poste, avant la première session, à la première session ou pour chaque utilisateur. **Aperçu** montre les fichiers
produits.

**Options**, **Lancement** choisit ce qui démarre les logiciels et les scripts prévus avant la première session :

| Choix | Moment |
|---|---|
| **Automatique** | Fin de l'installation, sur toutes les éditions, clé du constructeur comprise |
| **SetupComplete.cmd** | Fin de l'installation ; ignoré par Windows avec une clé du constructeur, sauf éditions Entreprise et Server |
| **Après l'OOBE** | Après les écrans de configuration de Windows |
| **Avant l'OOBE** | Avant ces écrans : le réseau n'est pas toujours prêt, et un redémarrage attend la fin de l'installation |
| **Première session** | À la première ouverture de session d'une personne |

Les mots de passe sont effacés du poste dès qu'ils ne servent plus. Ce qui reste est signalé dans `PostSetup.log` par « Secret encore présent ».
Sur un poste déployé à partir d'une image capturée avec le kit FOG, ce journal est `CloneSetup.log`.

Journaux du poste : `C:\Windows\Logs\NTLike`.

**Options**, **Rapport de chaque ordinateur** : à la fin du premier démarrage, l'ordinateur note son image, son nom, son domaine, ses pilotes manquants, ses
logiciels et ses erreurs, avec un verdict. Le rapport part par FOG, dans un dossier partagé, ou reste dans `C:\Windows\Logs\NTLike\Report.json`.
Dans l'onglet **Rapports**, **En attente seulement** montre les ordinateurs à qui en demander un nouveau. [Lire les rapports](fog.md#rapports).

### Commandes

![Commandes](images/commandes.png)

Commandes exécutées sur l'ordinateur de construction, au moment choisi : édition montée, registre chargé, support prêt… **Essayer** lance le
script tout de suite. [Variables disponibles](presets.md#commands--commandes-libres).

## Déployer

| Page | Document |
|---|---|
| **FOG**, **PXE** | [fog.md](fog.md) ; iPXE démarré par WDS : [wds.md](wds.md#démarrer-ipxe-par-wds) |
| **WDS**, **Kit réseau** | [wds.md](wds.md) |
| **Secure Boot** | [ci-dessous](#secure-boot) |

| Besoin | Page **FOG** |
|---|---|
| Nommer et joindre un poste inconnu dès son premier démarrage réseau | **Inscription**, [extension du serveur](fog.md#extension-dinscription) |
| Mettre au même niveau les postes déjà inscrits | **Postes**, [**Appliquer aux postes…**](fog.md#appliquer-aux-postes-déjà-inscrits) |
| Voir les modèles sans dossier de pilotes, ou dont le dossier est incomplet | **Pilotes**, **Parc** |
| Partager un dock entre plusieurs portables | [Docks et adaptateurs USB](fog.md#docks-et-adaptateurs-usb) |

### Secure Boot

Les certificats de Microsoft de 2011 ont expiré en 2026 ; ceux de 2023 les remplacent. L'onglet **Supports** dit qui a signé chaque fichier de démarrage
d'une ISO, d'une clé, d'un dossier ou d'un serveur PXE, et quels PC l'acceptent :

| Colonne | PC |
|---|---|
| **2011 seul** | sans les certificats de 2023 |
| **2011 et 2023** | avec les deux |
| **2011 révoqué** | qui refusent ce que 2011 a signé, et les gestionnaires de démarrage de SVN inférieur à 5.0 |

**Après construction** montre ce que donnera le preset. Le chargeur se choisit dans **Sortie** (ISO), **Clé USB** et **Kit réseau**. Pour un parc mélangé,
**2023, avec 2011 pour une clé** met les deux sur le support : l'ISO démarre avec 2023 ; sur une clé, le menu du micrologiciel peut ouvrir
`efi\boot2011\bootx64.efi`.

Passer un parc à 2023 :

1. **Ordinateurs**, **Lire les rapports** : état des postes, et chargeur conseillé.
2. **Installer les certificats de 2023**, au premier démarrage des postes à déployer ; pour les autres, un snapin FOG ou **Enregistrer le script…**.
3. Refaire les supports et le serveur PXE avec le chargeur de 2023.
4. Ensuite seulement, **Révoquer 2011**. La révocation et le SVN ne se défont pas ; garder la clé de récupération BitLocker.

`ntlike secureboot check D:\ISO\Win11.iso --require revoked` rend le code 10 si un PC qui a révoqué 2011 refuse l'ISO, ou si rien
n'y démarre.

## Finaliser

### Images de démarrage

![Images de démarrage](images/images-de-demarrage.png)

Choisir les images à traiter : programme d'installation, Windows PE, Windows RE. Elles reçoivent les pilotes et les mises à jour qui les visent.
**Contourner les exigences matérielles** retire les contrôles de Windows 11 (TPM, processeur, mémoire).

### Support

![Support](images/support.png)

Fichiers ajoutés ou retirés à la racine du support ; édition imposée et clé (`ei.cfg`, `PID.txt`).

### Sortie

![Sortie](images/sortie.png)

| Résultat | Usage |
|---|---|
| ISO | Machine virtuelle, clé USB, gravure. Démarrage BIOS et UEFI. |
| `.wim`, `.esd`, `.swm` | WDS, kit réseau, autre outil. `.esd` : plus petit, plus long à écrire. |
| VHDX | Hyper-V, ou démarrage natif. |
| **Clé USB…** | Clé d'installation. |

**Supprimer les éditions non traitées** réduit l'image. **Certificat** : si un ordinateur avec Secure Boot refuse l'ISO, choisir l'autre certificat. La page
[Secure Boot](#secure-boot) dit quels PC l'acceptent.

#### Clé USB

![Clé USB](images/cle-usb.png)

**Tout le disque choisi est effacé**, partitions comprises. Seuls les disques USB et les cartes SD sont proposés ; **Tous les disques** montre aussi
les autres. Le disque de Windows, celui de l'image et celui de l'espace de travail sont refusés.

| Partitions | Démarrage | Fichiers de plus de 4 Go |
|---|---|---|
| **FAT32 (UEFI et BIOS)** | UEFI et BIOS | `install.wim` découpé |
| **FAT32, GPT (UEFI)** | UEFI | `install.wim` découpé |
| **FAT32 et NTFS (fichiers de plus de 4 Go)** | UEFI et BIOS | acceptés ; nécessaire pour un `install.esd` de plus de 4 Go |
| **Copie brute (Linux, UEFI et BIOS)** | UEFI et BIOS | acceptés |

Une ISO de Linux est copiée telle quelle, sauf autre choix ; en FAT32, elle ne démarre qu'en UEFI. **Garder les changements** (Ubuntu) laisse à la
session live la place libre de la clé. Après une copie brute, Windows peut proposer de formater la clé : refuser.

Une clé nommée `INACHEVEE` n'est pas terminée : recommencer.

```powershell
ntlike usb list
ntlike usb create C:\NTLike\Output\Win11-perso.iso --disk 2
```

### Appliquer

![Appliquer](images/appliquer.png)

1. **Vérification** : corriger les erreurs. Un clic ouvre la page concernée.
2. **Plan** : relire les étapes.
3. **Simuler** déroule les étapes sans rien modifier.
4. **Appliquer**.

NTLike travaille sur une copie de la source, sauf avec **Modifier le dossier source sans le copier**. Après un échec, corriger et reprendre à l'étape
choisie. **Script** exporte la même construction en PowerShell, à lancer sur un ordinateur sans NTLike.

- **Construction interrompue** (fermeture, panne, coupure) : la page la montre en haut. **Reprendre** continue à la dernière étape sûre ; **Abandonner**
  démonte les images sans les enregistrer et efface les fichiers temporaires.
- **Construction en échec ou annulée** : la dernière a **Reprendre** sur sa ligne de l'**Historique**, même après la fermeture de NTLike. L'étape en échec
  est refaite.
- **Rapport** : `<preset>.rapport.html`, à côté du résultat, dit ce qui a été demandé et ce qui a été fait, avant et après une reprise. **Historique** garde les
  constructions ; `ntlike report compare` en compare deux.
- **Liste** : constructions exécutées l'une après l'autre, chacune avec son espace de travail, son journal et son rapport. Un échec n'arrête pas les
  suivantes, sauf avec **Arrêter au premier échec**. En ligne de commande : `ntlike queue`.
- **Point de reprise** : l'image est enregistrée après les mises à jour. Quelques minutes de plus par édition, et rien à refaire avant ce point si la
  suite échoue.

Une compression ESD arrêtée par un plantage ou par un manque de mémoire est refaite une fois avec la moitié des processeurs ; le rapport le dit. Quand
WinRE est mis à jour, NTLike compare sa taille avec la partition de récupération demandée et donne les deux nombres si elle est trop petite. Un disque
virtuel prend de lui-même la taille nécessaire.

Durées constatées sur un serveur d'essai, Windows 11 Entreprise x64 :

| Construction | Durée |
|---|---|
| 87 étapes, ISO de 6,6 Go | 31 min |
| 105 étapes, avec import dans WDS (21 min) | 53 min |

Les mises à jour cumulatives et le nombre d'éditions allongent beaucoup la construction.

### Essai

Installe l'image de la dernière construction dans une machine virtuelle, la contrôle d'après le preset, puis efface la machine. Avec un compte
d'administrateur et son mot de passe dans le preset, Windows est contrôlé en marche ; sans lui, son disque est lu, machine éteinte.

- **Scénarios** : installation, deux disques, coupure de courant, réinstallation, maintenance (mise à jour et capacité).
- Sans commutateur choisi, la machine est isolée : domaine, logiciels à télécharger et activation ne sont pas contrôlés, et le rapport le dit.
- `ntlike trial run poste.ntlike.json` fait de même, avec le code de sortie 10 si un contrôle échoue ; `ntlike trial compare` compare deux essais ;
  `ntlike trial clean` efface ce qu'un essai coupé a laissé.
- Sans `--index`, l'essai d'un WIM ou d'une ISO sans fichier de réponses prend l'édition du preset ; l'édition installée est contrôlée.
- Un scénario demandé et pas joué reste dans le rapport avec sa raison ; `ntlike trial compare` compte comme moins bien un contrôle qui
  n'est plus fait.

## Exemples

### Poste allégé

ISO de Windows 11 sans applications grand public, avec un compte local et trois logiciels.

1. **Accueil**, **Modèles…**, **Windows 11 Pro allégé (poste autonome)**.
2. **Télécharger** : Windows 11, français, x64, puis **Utiliser**.
3. **Source** : cocher **Windows 11 Professionnel** seulement.
4. **Fichier de réponses**, **Comptes** : changer le nom du compte.
5. **Sortie** : **Supprimer les éditions non traitées**.
6. **Appliquer** : saisir le mot de passe du compte. L'ISO est dans `C:\NTLike\Output`.
7. **Clé USB…**, puis démarrer le poste sur la clé.

### Image de référence pour FOG

1. **Accueil**, **Modèles…**, **Référence FOG (capture sysprep)**.
2. Poser l'agent téléchargé depuis FOG à côté du preset : `FOG\fog-agent-x64.msi`.
3. **FOG** : adresse, jeton, **Connecter**, puis **Accepter le certificat**.
4. **FOG**, **Image** : nom de l'image, et **Publier pour FOG pendant la construction**.
5. **Logiciels**, **Réglages** : compléter.
6. **Appliquer**.
7. Suivre [la capture avec une machine de référence](fog.md#avec-une-machine-de-référence).
8. **FOG**, **Postes** : cocher les postes, **Lancer une tâche…**, déployer.

Sans personnalisation à la main, la [capture automatique](fog.md#sans-sysprep) évite les étapes 7 et sysprep.

Image du parc refaite chaque mois : dans **Télécharger**, **Image à jour**, choisir ce preset et **Essai avant remplacement**, puis mettre
`ntlike compose build --all --if-newer` dans le planificateur de tâches ([exemple](cli.md#ntlike-compose-build)).

### Poste joint à un domaine

Le poste reçoit les dernières mises à jour, les pilotes de son modèle, un nom tiré du numéro de série, 7-Zip, et un outil réservé aux portables
Latitude. Déposer l'installateur dans `Logiciels`, à côté du preset.

```json
{
  "schemaVersion": 1,
  "name": "Poste du service comptable",
  "updates": { "online": { "enabled": true } },
  "drivers": { "packs": [ { "manufacturer": "Dell", "model": "Latitude 5450" } ] },
  "unattend": {
    "enabled": true,
    "computerNameMode": "pattern",
    "computerName": "COMPTA-{SERIAL:6}",
    "localAccounts": [
      { "name": "Support", "password": { "storage": "prompt", "data": "Mot de passe du compte Support" } }
    ]
  },
  "domain": {
    "mode": "postSetup",
    "domain": "corp.contoso.local",
    "organizationalUnit": "OU=Postes,DC=corp,DC=contoso,DC=local",
    "username": "svc-jonction",
    "password": { "storage": "environment", "data": "NTLIKE_JOIN_PASSWORD" },
    "localAdministrators": [ "CORP\\Support-Postes" ]
  },
  "postSetup": {
    "software": [
      { "name": "7-Zip", "kind": "winget", "packageId": "7zip.7zip", "embed": true, "order": 10 },
      {
        "name": "Outil des portables",
        "kind": "msi",
        "source": "{preset}\\Logiciels\\outil.msi",
        "conditions": { "models": [ "Latitude*" ] },
        "restartAfter": "whenRequested",
        "order": 20
      }
    ]
  },
  "output": { "removeOtherEditions": true, "createIso": true, "isoPath": "{output}\\Comptabilite.iso" }
}
```

```powershell
$env:NTLIKE_JOIN_PASSWORD = Read-Host 'Mot de passe de svc-jonction'
ntlike info D:\ISO\Win11.iso
ntlike build comptabilite.ntlike.json --source D:\ISO\Win11.iso --index 6
```

`ntlike info` donne le numéro de l'édition. L'installation ne demande que le disque.

Droits du compte de jonction : [domaine.md](domaine.md#droits-du-compte-de-jonction).

### Serveur

Windows Server 2025 Standard avec IIS, installé sur le disque 0, effacé sans question, puis joint au domaine.

```json
{
  "schemaVersion": 1,
  "name": "Serveur web",
  "features": { "enableFeatures": [ "IIS-WebServer" ] },
  "updates": { "online": { "enabled": true } },
  "unattend": {
    "enabled": true,
    "editionName": "Windows Server 2025 SERVERSTANDARD",
    "diskLayout": "uefiGptWithRecovery",
    "computerNameMode": "fixed",
    "computerName": "SRV-WEB01",
    "administratorPassword": { "storage": "prompt", "data": "Mot de passe Administrateur" },
    "enableRemoteDesktop": true
  },
  "domain": {
    "mode": "postSetup",
    "domain": "corp.contoso.local",
    "organizationalUnit": "OU=Serveurs,DC=corp,DC=contoso,DC=local",
    "username": "svc-jonction",
    "password": { "storage": "environment", "data": "NTLIKE_JOIN_PASSWORD" },
    "localAdministrators": [ "CORP\\Admins-Serveurs" ]
  },
  "additions": {
    "firewallRules": [ { "name": "Web", "protocol": "tcp", "localPorts": "80,443" } ]
  },
  "output": { "createIso": true, "isoPath": "{output}\\Serveur-web.iso" }
}
```

- `editionName` est le nom affiché par `ntlike info` pour l'édition voulue. « SERVERSTANDARDCORE » est l'édition sans bureau.
- NTLike signale qu'aucun compte local n'est créé : sur Windows Server, le mot de passe de l'administrateur suffit.
- Le nom fixe vaut pour un seul serveur : changer `computerName` pour le suivant.
- Avec une image d'évaluation, ajouter `"settings": { "edition": "ServerStandard" }` : le serveur se convertit après l'installation.
