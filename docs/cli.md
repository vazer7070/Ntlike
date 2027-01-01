# Ligne de commande `ntlike`

Construire une image Windows, la monter, créer un ISO Windows ou capturer par FOG avec Hyper-V demande Windows et une console
administrateur. Le reste, images Linux comprises, fonctionne sur tout système.

- [Démarrage rapide](#démarrage-rapide)
- [Liste des commandes](#liste-des-commandes)
- [Règles générales](#règles-générales)
- [Codes de sortie](#codes-de-sortie)
- [Options communes](#options-communes)
- [Presets](#presets)
- [Construction](#construction)
- [Rapports](#rapports)
- [Essai](#essai)
- [Système Linux](#système-linux)
- [Assistants](#assistants)
- [Catalogues](#catalogues)
- [Fichier de réponses](#fichier-de-réponses)
- [Image à jour](#image-à-jour)
- [Téléchargement](#téléchargement)
- [FOG](#fog)
- [PXE](#pxe)
- [WDS](#wds)
- [Kit de déploiement réseau](#kit-de-déploiement-réseau)
- [Sources et images](#sources-et-images)
- [Windows installé](#windows-installé)
- [ISO](#iso)
- [Clé USB](#clé-usb)
- [Secrets](#secrets)
- [Outils et version](#outils-et-version)
- [Intégration continue](#intégration-continue)

## Démarrage rapide

Windows, dans PowerShell ouvert en administrateur :

```powershell
# Télécharger Windows 11 en français (Famille, Professionnel, Éducation).
ntlike download list windows11 --language fr-FR
$source = (ntlike download get windows11-consumer --language fr-FR --json | ConvertFrom-Json).path

# Créer et contrôler un preset.
ntlike preset new --template windows11-pro-allege -o poste.ntlike.json --name "Poste de travail"
ntlike validate poste.ntlike.json

# Choisir Windows 11 Professionnel, relire le plan, construire.
ntlike info $source
$index = ((ntlike info $source --json | ConvertFrom-Json).editions | Where-Object editionId -eq 'Professional').index
ntlike plan poste.ntlike.json --source $source --index $index
ntlike build poste.ntlike.json --source $source --index $index --iso C:\NTLike\Output\Win11-perso.iso

# Publier sur FOG : adresse du serveur, puis jeton de l'API.
$fog = Read-Host 'Serveur FOG (https://…/fog)'
$env:FOG_TOKEN = Read-Host "Jeton de l'API"
ntlike fog publish poste.ntlike.json --server $fog --token-env FOG_TOKEN --what-if
ntlike fog publish poste.ntlike.json --server $fog --token-env FOG_TOKEN --yes
```

Une image Linux, sous Windows ou sous Linux :

```powershell
ntlike linux install
ntlike preset new --template linux-serveur-minimal -o serveur.ntlike.json
ntlike plan serveur.ntlike.json --source ubuntu-26.04.1-live-server-amd64.iso
ntlike build serveur.ntlike.json --source ubuntu-26.04.1-live-server-amd64.iso
```

## Liste des commandes

| Commande | Rôle | Système et droits |
|---|---|---|
| [`preset new`](#ntlike-preset-new) | Crée un preset, vide ou à partir d'un modèle. | tous |
| [`preset templates`](#ntlike-preset-templates) | Liste les modèles de presets fournis. | tous |
| [`preset show`](#ntlike-preset-show) | Résume ce que change un preset, sans afficher ses secrets. | tous |
| [`preset import`](#ntlike-preset-import) | Reprend un fichier de réponses, un autre preset, des règles MDT, une liste de logiciels ou cet ordinateur. | tous ; `--this-computer` : Windows |
| [`preset merge`](#ntlike-preset-merge) | Réunit deux presets et montre les conflits. | tous |
| [`preset diff`](#ntlike-preset-diff) | Compare deux presets, partie par partie. | tous |
| [`preset history`](#ntlike-preset-history) | Versions précédentes d'un preset : liste, différences, reprise. | tous |
| [`preset export`](#ntlike-preset-export) | Copie un preset sans ses données privées. | tous |
| [`preset upgrade`](#ntlike-preset-upgrade) | Convertit un preset à la version actuelle du format. | tous |
| [`preset schema`](#ntlike-preset-schema) | Écrit le schéma JSON des presets. | tous |
| [`validate`](#ntlike-validate) | Contrôle un preset et, avec `--source`, le plan qu'il produit. | tous |
| [`plan`](#ntlike-plan) | Affiche le plan d'un preset, sans rien exécuter. | tous |
| [`build`](#ntlike-build) | Construit l'image décrite par un preset. | Windows, administrateur ; tous avec `--what-if` ou pour une image Linux |
| [`export-script`](#ntlike-export-script) | Exporte le plan d'un preset en script autonome, PowerShell ou bash. | tous |
| [`report list`](#ntlike-report-list) | Liste les constructions d'un espace de travail. | tous |
| [`report show`](#ntlike-report-show) | Affiche un rapport : demandé, fait, échecs, fichiers produits. | tous |
| [`report compare`](#ntlike-report-compare) | Compare deux constructions. | tous |
| [`report delete`](#ntlike-report-delete) | Efface le journal et le rapport d'une construction ; les images restent. | tous |
| [`queue add`](#ntlike-queue-add) | Ajoute une construction à la liste. | tous |
| [`queue list`](#ntlike-queue-list) | Affiche la liste, ses résultats et ses échecs. | tous |
| [`queue remove`](#ntlike-queue-remove) | Retire des constructions de la liste, sans toucher à leurs fichiers. | tous |
| [`queue run`](#ntlike-queue-run) | Exécute les constructions en attente ; code de sortie de la plus grave. | comme `build` |
| [`trial run`](#ntlike-trial-run) | Installe l'image, seule, dans une machine virtuelle et la contrôle. | Windows, administrateur, Hyper-V ; Linux : QEMU, images Linux |
| [`trial list`](#ntlike-trial-list) | Liste les essais d'un espace de travail. | tous |
| [`trial show`](#ntlike-trial-show) | Affiche ou exporte le résultat d'un essai. | tous |
| [`trial compare`](#ntlike-trial-compare) | Compare deux essais. | tous |
| [`trial delete`](#ntlike-trial-delete) | Efface le rapport d'un essai. | tous |
| [`trial clean`](#ntlike-trial-clean) | Efface les machines laissées par un essai coupé. | comme `trial run` |
| [`trial host`](#ntlike-trial-host) | Dit si cet ordinateur peut faire des essais ; active Hyper-V sur demande. | tous ; `--enable` : administrateur |
| [`linux status`](#ntlike-linux-status) | Affiche l'état du système Linux des constructions. | tous |
| [`linux install`](#ntlike-linux-install) | Installe ce qui manque : WSL, la distribution NTLike, les programmes. | tous ; administrateur pour WSL |
| [`linux repair`](#ntlike-linux-repair) | Refait la distribution NTLike, ou réinstalle les programmes. | tous |
| [`linux remove`](#ntlike-linux-remove) | Retire la distribution NTLike ; ailleurs, le dossier de travail. | tous |
| [`linux clean`](#ntlike-linux-clean) | Vide le cache et efface les restes des constructions interrompues. | tous |
| [`linux export`](#ntlike-linux-export) | Enregistre la distribution NTLike pour un ordinateur sans Internet. | Windows |
| [`linux set`](#ntlike-linux-set) | Affiche ou change les réglages du système Linux. | tous |
| [`mcp list`](#ntlike-mcp-list) | Liste les assistants inscrits et leurs droits. | tous |
| [`mcp add`](#ntlike-mcp-add) | Inscrit un assistant, ou change ses droits. | tous |
| [`mcp remove`](#ntlike-mcp-remove) | Oublie un assistant. | tous |
| [`catalog list`](#ntlike-catalog-list) | Liste les entrées d'un catalogue. | tous |
| [`catalog show`](#ntlike-catalog-show) | Affiche une entrée et ce qu'il faut écrire dans un preset pour l'utiliser. | tous |
| [`updates list`](#ntlike-updates-list) | Mises à jour à ajouter à une source Windows. | Windows, administrateur |
| [`updates search`](#ntlike-updates-search) | Cherche dans le catalogue Microsoft Update. | tous |
| [`updates get`](#ntlike-updates-get) | Télécharge des mises à jour. | tous ; Windows, administrateur pour une source |
| [`updates cache`](#ntlike-updates-cache) | Taille des mises à jour gardées ; les supprime. | tous |
| [`languages list`](#ntlike-languages-list) | Liste les langues d'une version de Windows. | tous |
| [`languages features`](#ntlike-languages-features) | Liste les fonctionnalités à la demande, leur taille et leurs dépendances. | tous |
| [`languages image`](#ntlike-languages-image) | Liste les langues d'un Windows monté. | tous |
| [`languages sources`](#ntlike-languages-sources) | Dit ce que contiennent des dossiers et des ISO de langues. | tous |
| [`languages media`](#ntlike-languages-media) | Liste les supports de langues que Microsoft publie. | tous |
| [`languages get`](#ntlike-languages-get) | Télécharge un support de Microsoft et contrôle ses signatures. | tous ; Windows pour `.NET Framework 3.5` |
| [`drivers coverage`](#ntlike-drivers-coverage) | Dit, par modèle, quels périphériques resteront sans pilote. | tous |
| [`drivers export`](#ntlike-drivers-export) | Copie les pilotes tiers de cet ordinateur ou d'une image. | Windows, administrateur |
| [`drivers signature`](#ntlike-drivers-signature) | Contrôle la signature des pilotes d'un dossier. | tous |
| [`drivers hardware export`](#ntlike-drivers-hardware-export) | Relève le matériel de cet ordinateur. | Windows |
| [`drivers hardware script`](#ntlike-drivers-hardware-script) | Écrit le script qui relève le matériel d'un autre ordinateur. | tous |
| [`drivers hardware import`](#ntlike-drivers-hardware-import) | Convertit des relevés d'autres outils en une liste NTLike. | tous |
| [`drivers hardware show`](#ntlike-drivers-hardware-show) | Montre les ordinateurs, disques et périphériques d'une liste. | tous |
| [`drivers packs search`](#ntlike-drivers-packs-search) | Cherche un modèle dans les catalogues de Dell, HP et Lenovo. | tous ; Windows avec `--this-computer` |
| [`drivers packs get`](#ntlike-drivers-packs-get) | Télécharge et extrait le pack de pilotes d'un modèle. | tous ; Windows pour extraire un `.exe` |
| [`drivers packs list`](#ntlike-drivers-packs-list) | Liste les packs gardés sur le disque. | tous |
| [`drivers packs delete`](#ntlike-drivers-packs-delete) | Supprime du disque le pack d'un modèle. | tous |
| [`drivers packs prune`](#ntlike-drivers-packs-prune) | Supprime les anciennes révisions ou les packs inutilisés. | tous |
| [`unattend generate`](#ntlike-unattend-generate) | Génère le fichier de réponses d'un preset Windows. | tous |
| [`answer generate`](#ntlike-answer-generate) | Écrit le fichier de réponses d'un preset Linux. | tous |
| [`answer validate`](#ntlike-answer-validate) | Contrôle un fichier de réponses. | tous |
| [`compose build`](#ntlike-compose-build) | Construit ou met à jour une image en une demande : téléchargement, mises à jour, essai et publication. | Windows, administrateur ; tous avec `--what-if` ou pour une image Linux |
| [`compose set`](#ntlike-compose-set) | Garde une composition ou change ses choix, sans construire. | tous |
| [`compose list`](#ntlike-compose-list) | Liste les compositions. | tous |
| [`compose show`](#ntlike-compose-show) | Affiche une composition et son image. | tous |
| [`compose check`](#ntlike-compose-check) | Dit ce qui a été publié depuis l'image gardée, sans rien télécharger. | tous |
| [`compose delete`](#ntlike-compose-delete) | Oublie une composition ; son image reste. | tous |
| [`download list`](#ntlike-download-list) | Liste les images proposées. | tous |
| [`download get`](#ntlike-download-get) | Télécharge, vérifie et prépare une image. | tous |
| [`download url`](#ntlike-download-url) | Télécharge une image à partir de son adresse. | tous |
| [`download page`](#ntlike-download-page) | Affiche l'adresse de la page officielle. | tous |
| [`software download`](#ntlike-software-download) | Récupère les logiciels intégrés à l'image. | tous ; Windows pour winget |
| [`fog test`](#ntlike-fog-test) | Teste la connexion au serveur FOG et le jeton. | tous |
| [`fog status`](#ntlike-fog-status) | Affiche la version, les services et le stockage du serveur FOG. | tous |
| [`fog publish`](#ntlike-fog-publish) | Publie un preset sur le serveur FOG : image, snapins, groupes, WinPE, inscription, menu. | tous |
| [`fog capture`](#ntlike-fog-capture) | Capture par FOG l'image déjà construite (Hyper-V, administrateur), ou envoie l'image faite sans machine (SSH). | Windows, administrateur ; tous sans machine |
| [`fog hostname`](#ntlike-fog-hostname) | Installe sur le serveur FOG le script qui donne au poste déployé son nom d'hôte (SSH). | tous |
| [`fog drivers`](#ntlike-fog-drivers) | Envoie les pilotes par modèle au serveur FOG (SSH). | tous |
| [`fog models`](#ntlike-fog-models) | Compare les modèles des postes aux pilotes par modèle du preset. | tous |
| [`fog ssh-key`](#ntlike-fog-ssh-key) | Affiche l'empreinte de la clé SSH du serveur. | tous |
| [`fog images`](#ntlike-fog-images) | Liste les images du serveur FOG. | tous |
| [`fog groups`](#ntlike-fog-groups) | Liste les groupes. | tous |
| [`fog snapins`](#ntlike-fog-snapins) | Liste les snapins. | tous |
| [`fog hosts list`](#ntlike-fog-hosts-list) | Liste les hôtes, ou trouve celui qui porte une adresse MAC. | tous |
| [`fog hosts import`](#ntlike-fog-hosts-import) | Enregistre les hôtes d'un fichier CSV. | tous |
| [`fog hosts sync`](#ntlike-fog-hosts-sync) | Corrige les hôtes des groupes d'un preset : image, domaine, nom, docks. | tous |
| [`fog hosts create`](#ntlike-fog-hosts-create) | Enregistre un hôte. | tous |
| [`fog hosts edit`](#ntlike-fog-hosts-edit) | Modifie un hôte : seules les options données changent. | tous |
| [`fog hosts delete`](#ntlike-fog-hosts-delete) | Supprime des hôtes. | tous |
| [`fog report list`](#ntlike-fog-report-list) | Liste les ordinateurs déployés et leur verdict ; code de sortie 10 si l'un n'est pas conforme. | tous |
| [`fog report show`](#ntlike-fog-report-show) | Affiche le rapport d'un ordinateur. | tous |
| [`fog report export`](#ntlike-fog-report-export) | Écrit les rapports dans un fichier CSV, HTML ou JSON. | tous |
| [`fog report request`](#ntlike-fog-report-request) | Demande un nouveau rapport par le client FOG. | tous |
| [`fog task list`](#ntlike-fog-task-list) | Liste les tâches actives. | tous |
| [`fog task show`](#ntlike-fog-task-show) | Affiche l'état et l'avancement d'une tâche. | tous |
| [`fog task capture`](#ntlike-fog-task-capture) | Capture le disque d'un hôte dans son image. | tous |
| [`fog task deploy`](#ntlike-fog-task-deploy) | Déploie une image sur un hôte ou un groupe, dont les disques sont effacés. | tous |
| [`fog task start`](#ntlike-fog-task-start) | Lance n'importe quelle tâche de FOG sur un hôte ou un groupe. | tous |
| [`fog task wait`](#ntlike-fog-task-wait) | Attend la fin d'une tâche ; code de sortie 8 en cas d'échec ou d'annulation. | tous |
| [`fog task cancel`](#ntlike-fog-task-cancel) | Annule une tâche, celles d'un hôte ou d'un groupe, ou une tâche planifiée. | tous |
| [`fog task scheduled`](#ntlike-fog-task-scheduled) | Liste les tâches planifiées. | tous |
| [`fog task multicast`](#ntlike-fog-task-multicast) | Liste les sessions multicast en cours. | tous |
| [`fog task history`](#ntlike-fog-task-history) | Affiche les derniers changements d'état des tâches. | tous |
| [`fog menu list`](#ntlike-fog-menu-list) | Liste les entrées du menu PXE. | tous |
| [`fog menu set`](#ntlike-fog-menu-set) | Crée ou modifie une entrée du menu PXE. | tous |
| [`fog menu delete`](#ntlike-fog-menu-delete) | Supprime une entrée du menu PXE. | tous |
| [`fog registration list`](#ntlike-fog-registration-list) | Liste les profils d'inscription. | tous |
| [`fog registration set`](#ntlike-fog-registration-set) | Crée ou modifie un profil d'inscription. | tous |
| [`fog registration delete`](#ntlike-fog-registration-delete) | Supprime un profil d'inscription. | tous |
| [`fog plugin`](#ntlike-fog-plugin) | Montre l'extension d'inscription du serveur FOG, ou retire la règle d'un preset (SSH). | tous |
| [`fog api`](#ntlike-fog-api) | Envoie une requête à l'API de FOG et affiche la réponse JSON. | tous |
| [`fog artifacts`](#ntlike-fog-artifacts) | Génère le kit de capture, l'entrée de menu iPXE, les snapins et l'extension d'inscription d'un preset. | tous |
| [`pxe config`](#ntlike-pxe-config) | Écrit la configuration PXE des serveurs DHCP (Windows, ISC, Kea, dnsmasq) et le script de WDS. | tous |
| [`pxe files`](#ntlike-pxe-files) | Réunit les programmes iPXE que WDS doit servir. | tous |
| [`pxe linux`](#ntlike-pxe-linux) | Prépare l'installation par le réseau d'une ISO Linux (HTTP ou NFS, script iPXE). | tous |
| [`pxe test`](#ntlike-pxe-test) | Joue le démarrage réseau de chaque type de poste ; code de sortie 1 en cas de problème. | tous |
| [`wds status`](#ntlike-wds-status) | Affiche l'état et les images d'un serveur WDS. | Windows |
| [`wds scripts`](#ntlike-wds-scripts) | Génère les scripts et fichiers de réponses WDS d'un preset Windows. | tous |
| [`network-kit generate`](#ntlike-network-kit-generate) | Génère le partage et les scripts du kit d'un preset Windows. | tous |
| [`info`](#ntlike-info) | Affiche les éditions d'une source, ou le système et les variantes d'une image Linux. | Windows, administrateur ; tous pour Linux |
| [`image list`](#ntlike-image-list) | Affiche les images d'un fichier WIM, ESD, SWM, VHD ou VHDX, ou les couches d'une image Linux. | Windows, administrateur ; tous pour Linux |
| [`image mount`](#ntlike-image-mount) | Monte une image dans un dossier vide. | Windows, administrateur |
| [`image inventory`](#ntlike-image-inventory) | Liste le contenu d'un Windows monté ou d'une image Linux : paquets, applications, services, comptes ou fichiers. | tous |
| [`image dependencies`](#ntlike-image-dependencies) | Montre qui a besoin de quoi dans un Windows monté. | tous |
| [`image verify`](#ntlike-image-verify) | Contrôle les fonctions protégées d'un preset dans un Windows monté. | tous |
| [`image search`](#ntlike-image-search) | Cherche un paquet dans les dépôts d'une image Linux. | tous, avec un [système Linux](#ntlike-linux-status) |
| [`image unmount`](#ntlike-image-unmount) | Démonte une image, avec (`--commit`) ou sans (`--discard`) ses modifications. | Windows, administrateur |
| [`image mounted`](#ntlike-image-mounted) | Affiche les images montées et leur état. | Windows, administrateur |
| [`image remount`](#ntlike-image-remount) | Remonte une image signalée « à remonter » (ordinateur redémarré pendant un montage). | Windows, administrateur |
| [`image cleanup`](#ntlike-image-cleanup) | Abandonne la construction interrompue et supprime les points de montage orphelins ou endommagés. | Windows, administrateur ; tous pour une construction Linux |
| [`image convert`](#ntlike-image-convert) | Convertit une image, un support ou un disque ; capture un disque virtuel. | Windows, administrateur ; tous avec `--what-if` ou pour une image Linux |
| [`image edit`](#ntlike-image-edit) | Renomme, range, copie et supprime les éditions d'une image. | Windows, administrateur ; tous avec `--what-if` |
| [`image merge`](#ntlike-image-merge) | Réunit les éditions de plusieurs sources. | Windows, administrateur ; tous avec `--what-if` |
| [`host info`](#ntlike-host-info) | Affiche l'identité du Windows installé, et les autres de cet ordinateur. | Windows, administrateur |
| [`host check`](#ntlike-host-check) | Compare un Windows installé à un preset ; code de sortie 10 s'il diffère. | Windows, administrateur |
| [`host apply`](#ntlike-host-apply) | Applique un preset à un Windows installé. | Windows, administrateur |
| [`host script`](#ntlike-host-script) | Écrit le script qui compare ou corrige un poste sans NTLike. | tous |
| [`host keep`](#ntlike-host-keep) | Refait les retraits d'un preset après chaque mise à jour de Windows. | Windows, administrateur |
| [`host repair`](#ntlike-host-repair) | Vérifie et répare un Windows installé, étape par étape. | Windows, administrateur |
| [`host upgrade`](#ntlike-host-upgrade) | Met à niveau ou répare sur place, en gardant applications et fichiers. | Windows, administrateur ; tous avec `--script` |
| [`host updates`](#ntlike-host-updates) | Cherche et installe les mises à jour de l'ordinateur, ou lit leur historique. | Windows, administrateur |
| [`host draft`](#ntlike-host-draft) | Écrit un preset d'après un Windows installé et son image d'origine. | Windows, administrateur |
| [`secureboot check`](#ntlike-secureboot-check) | Dit qui a signé les fichiers de démarrage d'une source, et sur quels PC elle démarre. | tous |
| [`secureboot loader`](#ntlike-secureboot-loader) | Change le chargeur UEFI d'une clé ou d'un support : 2011, 2023 ou les deux. | tous |
| [`secureboot host`](#ntlike-secureboot-host) | Affiche Secure Boot de cet ordinateur. | Windows, administrateur |
| [`secureboot prepare`](#ntlike-secureboot-prepare) | Fait une étape vers 2023 sur cet ordinateur. | Windows, administrateur |
| [`iso create`](#ntlike-iso-create) | Crée un ISO Windows amorçable. | Windows, administrateur ; tous avec `--what-if` |
| [`usb list`](#ntlike-usb-list) | Liste les clés USB et les cartes SD. | Windows |
| [`usb create`](#ntlike-usb-create) | Crée une clé USB amorçable. | Windows, administrateur |
| [`secret protect`](#ntlike-secret-protect) | Chiffre un secret (DPAPI, Windows) et affiche l'objet JSON à coller dans un preset. | Windows |
| [`secret check`](#ntlike-secret-check) | Liste les secrets d'un preset, leur mode de stockage et leur disponibilité. | tous |
| [`tools`](#ntlike-tools) | Affiche les outils détectés (DISM, ADK, oscdimg, PowerShell, programmes Linux), les droits et le système. | tous |
| [`version`](#ntlike-version) | Affiche la version de NTLike et l'environnement d'exécution. | tous |

## Règles générales

### Syntaxe

```powershell
ntlike [commande] [sous-commande] [arguments] [options]
```

| Élément | Règle |
|---|---|
| Aide | `ntlike --help`, `ntlike build --help`. |
| Version | `ntlike --version` écrit la version et le commit du programme (`0.1.0+3fd8e2d8`) ; `ntlike version` les détaille. |
| Valeur d'une option | `--source D:\Win11.iso`, `--source=D:\Win11.iso` ou `-s D:\Win11.iso`. |
| Valeur qui commence par un tiret | Avec le signe égal : `--search=-x`. |
| Casse | Minuscules : `--Source` est refusé. |
| Option répétable | `--index 1 --index 6`. |

### Sorties, redirection et JSON

- Le résultat va sur la sortie standard ; les erreurs, avertissements et questions vont sur la sortie d'erreur.
- JSON : propriétés en *camelCase*, absentes si elles n'ont pas de valeur. De nouvelles propriétés peuvent apparaître.
- Sortie redirigée : ni couleur ni animation, tableaux jamais tronqués. `NO_COLOR` supprime les couleurs d'une console.
- NTLike écrit en UTF-8. Windows PowerShell 5.1 réencode ce qu'il redirige avec `>` : utilisez `-o`, et pour lire du JSON :

```powershell
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$editions = (ntlike info D:\ISO\Win11.iso --json | ConvertFrom-Json).editions
```

### Fichiers écrits

Un preset n'est jamais remplacé sans `--force`. Les fichiers produits (plan, script, artefacts, ISO…) remplacent ceux du
même nom. Un fichier qui contient des secrets reçoit sous Windows les droits de son dossier.

### Traitement des secrets

Mots de passe et jetons ne sont ni affichés, ni acceptés en argument. Selon leur [stockage](presets.md#secrets), ils sont lus
dans une variable d'environnement, déchiffrés ou demandés. `plan`, `validate` et `build --what-if` ne les lisent pas, sauf
avec `--resolve-secrets`. Un secret à demander dans une session non interactive est une erreur (`NTL-SECRET-001`).

### Interruption

Un premier Ctrl+C arrête l'action en cours et exécute les retours arrière (code 130). Un second arrête aussitôt : une image
peut rester montée. `ntlike build … --resume` continue la construction, `ntlike image cleanup` l'abandonne.

### Utilisation hors Windows

- Les éditions d'une source Windows ne sont pas lues : amd64 est supposé, et `--strict` échoue sur les avertissements qui en
  découlent (`NTL-REG-012`, `NTL-ISO-003`).
- Les chemins Windows ne sont pas vérifiés.
- `--preset-dir D:\Presets` indique où sera le preset sur l'ordinateur de construction.

### Variables d'environnement

| Variable | Effet |
|---|---|
| `NTLIKE_DEBUG=1` | Ajoute la pile d'appels aux erreurs. |
| `NO_COLOR` | Supprime les couleurs. |

## Codes de sortie

| Code | Signification |
|---|---|
| 0 | Succès. |
| 1 | Erreur générale ; `pxe test` : problème trouvé ; `wds scripts` : image à exporter. |
| 2 | Arguments non valides, fichier introuvable, `--yes` manquant. |
| 3 | Preset, plan ou fichier CSV en erreur (avertissement avec `--strict`), secret indisponible. |
| 4 | Échec de l'exécution, après retour arrière, ou erreur de DISM. |
| 5 | Droits d'administrateur requis. |
| 6 | Windows requis. |
| 7 | Terminé, avec des étapes ou des éléments en échec. |
| 8 | Serveur distant (FOG, SSH, téléchargement) : injoignable, refus, empreinte incorrecte, tâche en échec ou délai écoulé. |
| 9 | Une autre construction est en cours sur cet ordinateur. |
| 10 | Vérification en échec avant la première étape (droits FOG, clé SSH, Hyper-V) : rien n'a été modifié ; `image verify` : il manque un élément, ou une partie de l'image est illisible ; `secureboot check --require` : un chargeur est refusé, ou il n'y en a aucun ; `host check` : l'ordinateur diffère ; `host repair --check` : il faut réparer ; `host upgrade` : impossible ou en échec ; `drivers coverage`, `drivers signature`, `fog models` : il manque un pilote, ou une signature ; `secureboot prepare` : étape refusée ; `trial run` : un contrôle échoue ; `trial compare` : le second essai est moins bon. |
| 11 | Windows doit redémarrer : `trial host` ; après `host apply`, `keep`, `repair`, `upgrade` ou `updates`, c'est fait ; après `secureboot prepare`, redémarrez puis relancez l'étape ; après l'installation de WSL, relancez la commande. |
| 130 | Annulé : Ctrl+C ou confirmation refusée. |

Le script exporté par `export-script` a ses propres codes :

| Code du script | Signification | Code équivalent de `ntlike build` |
|---|---|---|
| 0 | Succès. | 0 |
| 1 | Arrêt sur un échec ou annulation, après retour arrière. | 4 ou 130 |
| 2 | Terminé avec des étapes en échec. | 7 |
| 3 | Refus : plan en erreur, reprise impossible, contenu sensible manquant. | 3 |

## Options communes

### Preset, source et espace de travail

| Élément | Description |
|---|---|
| `<preset>` | Fichier preset (`*.ntlike.json`). |
| `-s`, `--source <CHEMIN>` | ISO, dossier de support, fichier `.wim`, `.esd` ou `.swm`, ou image Linux. Obligatoire pour `plan`, `build` et `export-script`. |
| `-i`, `--index <INDEX>` | Édition à traiter ; répétable. Linux : numéro, identifiant ou nom de la variante. Par défaut : toutes. |
| `-w`, `--workspace <DOSSIER>` | Espace de travail, sur un disque local (NTFS sous Windows). Par défaut : `C:\NTLike`, ou `~/NTLike` pour une image Linux construite sous Linux. |
| `--preset-dir <DOSSIER>` | Dossier du preset sur l'ordinateur de construction (jeton [`{preset}`](presets.md#chemins-et-jetons)). |
| `--in-place` | Modifie le dossier de support sur place, sans le copier. |
| `--iso <CHEMIN>` | ISO à créer, au lieu de celui du preset ; `{output}` désigne le dossier `Output` de l'espace de travail. |
| `--no-online-updates` | Ignore [`updates.online`](presets.md#updatesonline--mises-à-jour-en-ligne) : aucune mise à jour n'est cherchée ni téléchargée. |
| `--mounted <DOSSIER>` | Édition déjà montée dans ce dossier, laissée montée. |

### Choix du système Linux

Les images Linux se construisent sous Linux : dans WSL 2, sur cet ordinateur ou sur une machine SSH. Sans option, les réglages de
[`linux set`](#ntlike-linux-set) servent ; ils sont communs avec la fenêtre.

`plan`, `validate`, `build`, `export-script`, `image search` et `fog capture` acceptent ces options, sans effet sur un preset Windows. `plan`, `validate` et
`export-script` n'emploient pas ce système : ils lisent eux-mêmes l'image.

| Option | Description |
|---|---|
| `--linux-host <HOTE>` | `auto` (WSL 2 sous Windows, cet ordinateur ailleurs), `wsl`, `local`, `ssh` (machine gardée) ou `[compte@]machine[:port]`. |
| `--linux-key <FICHIER>` | Clé privée SSH. Sans clé ni mot de passe gardé, le mot de passe est demandé. |
| `--linux-host-key <EMPREINTE>` | Empreinte attendue de la machine SSH (`SHA256:…`). Sans elle, la clé d'une machine inconnue est montrée et doit être acceptée. |

### Connexion au serveur FOG

Le serveur et son jeton viennent du preset (`deployment.fog`) ou des options, qui l'emportent. Sans jeton connu, il est
demandé.

| Option | Description |
|---|---|
| `[preset]`, ou `-p`, `--preset <FICHIER>` | Preset qui indique le serveur ; inutile avec `--server`. |
| `--server <URL>` | Adresse du serveur (`https://fog.exemple.local/fog`). |
| `--token-env <VARIABLE>` | Variable d'environnement du jeton d'API. |
| `--user-token-env <VARIABLE>` | Variable d'environnement du jeton de l'utilisateur (ancien FOG). |
| `--ca-fingerprint <SHA256>` | Empreinte de l'autorité de certification de FOG ; un certificat refusé affiche celle que le serveur publie. |
| `--allow-http` | Accepte un serveur en HTTP : les jetons circulent en clair. |
| `--json` | Sortie JSON. |

## Presets

### `ntlike preset new`

Crée un preset, vide ou à partir d'un [modèle](presets.md#modèles-fournis).

| Option | Description |
|---|---|
| `--author <AUTEUR>` | Auteur du preset. |
| `--description <TEXTE>` | Description du preset. |
| `--force` | Remplace le fichier s'il existe déjà. |
| `-n`, `--name <NOM>` | Nom du preset. Par défaut : celui du modèle ou du fichier. |
| `-o`, `--output <FICHIER>` | Fichier à créer. Par défaut : sortie standard. |
| `-s`, `--source <IMAGE>` | Image à modifier : elle donne le système du preset. |
| `--system <SYSTEME>` | Système d'un preset vide : `windows` (par défaut) ou `linux`. |
| `-t`, `--template <MODELE>` | Modèle de départ (`ntlike preset templates`). |

```powershell
ntlike preset new -o poste.ntlike.json --name "Poste de travail"
ntlike preset new --template windows11-pro-allege -o poste.ntlike.json
ntlike preset new --source D:\ISO\ubuntu.iso -o serveur.ntlike.json
ntlike preset new --template linux-serveur-minimal -o serveur.ntlike.json
```

### `ntlike preset templates`

Liste les modèles, ceux qui conviennent à l'image de `-s`, `--source <IMAGE>` d'abord. `--json` : objets `id`, `fileName`, `system`
(`windows` ou `linux`), `name` et `description`.

```powershell
ntlike preset templates --source D:\ISO\ubuntu.iso
ntlike preset templates --json
```

### `ntlike preset show`

Résume ce que change un preset. `--json` : sortie JSON.

```powershell
ntlike preset show poste.ntlike.json
ntlike preset show poste.ntlike.json --json
```

| Propriété JSON | Contenu |
|---|---|
| `name`, `description`, `author`, `createdAt`, `modifiedAt` | Informations du preset. |
| `presetFile`, `schemaVersion` | Fichier et version de son format. |
| `sections` | Sections actives : `id`, `title` et `groups` (`title`, `items`). |
| `secrets` | Secrets : `path`, `purpose`, `storage` (`plain`, `protected`, `environment`, `prompt`). |
| `issues` | Problèmes de lecture, comme dans [`validate`](#ntlike-validate). |

### `ntlike preset import`

Reprend les réglages d'autres fichiers, reconnus à leur contenu : fichier de réponses de n'importe quel générateur, preset de
NTLike ou de NTLite, `CustomSettings.ini` de MDT, fichier `.reg`, liste de `winget export`, `packages.config` de Chocolatey, dossier
de mises à jour (`.msu`, `.cab`). Voir [ce qui est repris](presets.md#import).

| Option | Description |
|---|---|
| `--force` | Remplace le fichier indiqué par -o s'il existe déjà. |
| `--into <PRESET>` | Preset à compléter. Par défaut : un nouveau preset. |
| `--json` | Sortie JSON. |
| `--mounted <DOSSIER>` | Lit les réglages d'une image montée. |
| `--not-imported <FICHIER>` | Écrit la liste de ce qui n'est pas repris. |
| `-o`, `--output <FICHIER>` | Preset à écrire. Par défaut : celui de --into ; sans aucun des deux, l'import est seulement montré. |
| `--parts <PARTIES>` | Parties du preset, séparées par des virgules (unattend, registry, deployment.fog…). Par défaut : toutes. |
| `--plain-secrets` | Laisse les mots de passe en clair, pour lire le preset sur un autre ordinateur. |
| `--prefer-import` | En cas de conflit, garde la valeur importée. |
| `--replace` | Remplace les parties au lieu de les compléter. |
| `--this-computer` | Lit les réglages de cet ordinateur. |
| `--what-if` | Montre l'import sans rien écrire. |
| `--wifi-keys` | Avec --this-computer : reprend aussi les clés Wi-Fi. |

```powershell
ntlike preset import autounattend.xml -o poste.ntlike.json
ntlike preset import CustomSettings.ini --into poste.ntlike.json
ntlike preset import --this-computer --parts unattend,additions -o poste.ntlike.json
```

| Propriété JSON | Contenu |
|---|---|
| `output` | Preset écrit ; null si rien n'est écrit. |
| `sources` | Fichiers lus : `source`, `kind`, `parts` (parties remplies), `notImported` et `issues`. |
| `sources[].kind` | `preset`, `answerFile`, `ntlitePreset`, `deploymentToolkit`, `registryFile`, `wingetExport`, `chocolateyPackages`, `updateFolder`, `thisComputer` ou `mountedImage`. |
| `notImported` | Éléments non repris : `path`, `value`, `reason`. |
| `changes` | Différences apportées, comme dans [`preset diff`](#ntlike-preset-diff). |
| `conflicts` | Conflits, comme dans [`preset merge`](#ntlike-preset-merge). |

### `ntlike preset merge`

Complète le premier preset avec les réglages du second : les listes se réunissent, un réglage différent des deux côtés est un conflit,
où le premier l'emporte.

| Option | Description |
|---|---|
| `--force` | Remplace le fichier s'il existe déjà. |
| `--json` | Sortie JSON. |
| `-o`, `--output <FICHIER>` | Preset à écrire. Sans lui, la fusion est seulement montrée. |
| `--parts <PARTIES>` | Parties du preset, séparées par des virgules (unattend, registry, deployment.fog…). Par défaut : toutes. |
| `--prefer-second` | En cas de conflit, garde la valeur du second preset. |
| `--replace` | Remplace les parties au lieu de les compléter. |

```powershell
ntlike preset merge base.ntlike.json atelier.ntlike.json -o poste.ntlike.json
ntlike preset merge base.ntlike.json atelier.ntlike.json --parts registry,services --prefer-second -o poste.ntlike.json
```

| Propriété JSON | Contenu |
|---|---|
| `output` | Preset écrit ; null si rien n'est écrit. |
| `changes` | Différences apportées au premier preset, comme dans [`preset diff`](#ntlike-preset-diff). |
| `conflicts` | Conflits : `path`, `item`, `current`, `other`, `tookOther` (vrai si la valeur du second est gardée). |
| `issues` | Réglages non lus dans un des fichiers et remarques : `severity`, `code`, `message`, `detail`, `path`. |

### `ntlike preset diff`

Compare deux presets, avec les noms, les valeurs et l'ordre des pages. Un secret différent est signalé sans être montré.
Un réglage que NTLike ne reconnaît pas est signalé avec son fichier, sur la sortie d'erreur.

| Option | Description |
|---|---|
| `--json` | Sortie JSON. |
| `--parts <PARTIES>` | Parties du preset, séparées par des virgules (unattend, registry, deployment.fog…). Par défaut : toutes. |

```powershell
ntlike preset diff base.ntlike.json poste.ntlike.json
ntlike preset diff base.ntlike.json poste.ntlike.json --parts unattend --json
```

| Propriété JSON | Contenu |
|---|---|
| `part`, `path`, `item` | Partie, chemin du réglage dans le preset et élément de liste. |
| `kind` | `added`, `removed`, `changed` ou `reordered`. |
| `before`, `after` | Valeurs des deux presets, comme dans le fichier. |

### `ntlike preset history`

Liste les versions précédentes d'un preset. Chaque enregistrement garde l'ancienne : 50 par preset, un an au plus, dans
`%LOCALAPPDATA%\NTLike\Historique`. Un champ de mot de passe en clair y est chiffré, ou remplacé par une demande à la
construction ; un secret écrit dans un script ou une valeur de registre y reste tel quel.

| Option | Description |
|---|---|
| `--clear` | Oublie toutes les versions de ce preset. |
| `--diff <NUMERO>` | Différences entre cette version et le preset actuel. |
| `--force` | Remplace le fichier indiqué par -o s'il existe déjà. |
| `--json` | Sortie JSON. |
| `-o`, `--output <FICHIER>` | Avec --restore : fichier à écrire au lieu du preset. |
| `--restore <NUMERO>` | Reprend cette version ; l'actuelle est gardée. |

```powershell
ntlike preset history poste.ntlike.json
ntlike preset history poste.ntlike.json --diff 2
ntlike preset history poste.ntlike.json --restore 2
```

| Propriété JSON | Contenu |
|---|---|
| `number` | Numéro : 1 est la version la plus récente. |
| `date` | Date de son enregistrement. |
| `builds` | Constructions qui l'ont employée. |

### `ntlike preset export`

Copie un preset pour le partager : mots de passe, clés, noms, domaine, adresses, comptes, réseaux Wi-Fi et chemins sont remplacés, la
même valeur toujours par le même texte. Les textes libres (scripts, descriptions) sont nettoyés et signalés : relisez-les.

| Option | Description |
|---|---|
| `--anonymous` | Remplace mots de passe, clés, noms, adresses, comptes et chemins. |
| `--force` | Remplace le fichier s'il existe déjà. |
| `--json` | Sortie JSON. |
| `-o`, `--output <FICHIER>` | Copie à écrire. Sans elle, les remplacements sont seulement montrés. |

```powershell
ntlike preset export poste.ntlike.json --anonymous
ntlike preset export poste.ntlike.json --anonymous -o partage.ntlike.json
```

| Propriété JSON | Contenu |
|---|---|
| `output` | Copie écrite ; null si rien n'est écrit. |
| `changes` | Remplacements : `path`, `before`, `after`. |
| `toReview` | Textes libres à relire. |

### `ntlike preset upgrade`

Convertit un preset à la [version actuelle du format](presets.md#version-du-format). Les commentaires et les propriétés
inconnues sont perdus ; l'original est gardé en `.bak`.

| Option | Description |
|---|---|
| `--force` | Remplace le fichier indiqué par -o s'il existe déjà. |
| `-o`, `--output <FICHIER>` | Fichier à écrire. Par défaut : le preset est remplacé, l'original gardé en .bak. |

```powershell
ntlike preset upgrade ancien.ntlike.json
ntlike preset upgrade ancien.ntlike.json -o nouveau.ntlike.json
```

### `ntlike preset schema`

Écrit le [schéma JSON](presets.md#schéma-json) des presets.

| Option | Description |
|---|---|
| `-o`, `--output <FICHIER>` | Fichier à écrire. Par défaut : sortie standard. |

```powershell
ntlike preset schema -o presets.schema.json
```

### `ntlike validate`

Contrôle un preset et, avec `--source`, le plan qu'il produit. Les [codes des
problèmes](presets.md#validation-et-codes-des-problèmes) sont stables.

En plus des [options communes](#preset-source-et-espace-de-travail) et du [choix du système Linux](#choix-du-système-linux) :

| Option | Description |
|---|---|
| `--no-source-info` | Ne lit pas les éditions de la source. |
| `--resolve-secrets` | Avec `--source` : lit les secrets du preset, au lieu de valeurs fictives. |
| `--strict` | Un avertissement donne aussi le code de sortie 3. |
| `--winre-per-edition` | Traite winre.wim dans chaque édition au lieu de copier celui de la première. |
| `--json` | Sortie JSON. |

```powershell
ntlike validate poste.ntlike.json
ntlike validate poste.ntlike.json --source D:\ISO\Win11.iso --strict
ntlike validate poste.ntlike.json --json
```

```json
{
  "preset": "Poste de travail",
  "presetFile": "poste.ntlike.json",
  "schemaVersion": 1,
  "migrated": false,
  "valid": true,
  "issueCounts": { "errors": 0, "warnings": 0, "infos": 1 },
  "issues": [
    {
      "severity": "info",
      "code": "NTL-UNATT-135",
      "message": "Les mots de passe des comptes sont encodés (base64) dans le fichier de réponses.",
      "path": "unattend.hidePasswords"
    }
  ],
  "notes": []
}
```

`severity` : `error`, `warning` ou `info` ; `path` : propriété du preset ; `detail` : explication, s'il y en a une ;
`source` : avec `--source` ; `migrated` : preset d'un ancien format ; `notes` : contrôles non faits.

## Construction

`plan`, `build` et `export-script` partent du même plan et acceptent les
[options communes](#preset-source-et-espace-de-travail) et le [choix du système Linux](#choix-du-système-linux).

### `ntlike plan`

Affiche les problèmes et les étapes, sans rien exécuter.

| Option | Description |
|---|---|
| `-c`, `--commands` | Détaille chaque action. |
| `--no-source-info` | Ne lit pas les éditions de la source. |
| `-o`, `--output <FICHIER>` | Écrit le plan dans ce fichier (UTF-8) au lieu de l'afficher. |
| `--resolve-secrets` | Lit les secrets du preset, au lieu de valeurs fictives. |
| `--strict` | Les avertissements donnent aussi le code de sortie 3. |
| `--winre-per-edition` | Traite winre.wim dans chaque édition au lieu de copier celui de la première. |
| `--json` | Sortie JSON (plan, problèmes, étapes et actions). |

```powershell
ntlike plan poste.ntlike.json --source D:\ISO\Win11.iso --index 6
ntlike plan poste.ntlike.json --source D:\ISO\Win11.iso --commands -o plan.txt
ntlike plan poste.ntlike.json --source D:\ISO\Win11.iso --json -o plan.json
```

| Propriété JSON | Contenu |
|---|---|
| `title`, `preset`, `presetFile`, `source`, `workspace`, `createdAt` | Origine du plan. |
| `hasErrors`, `issueCounts`, `issues`, `notes` | Problèmes, comme dans [`validate`](#ntlike-validate). |
| `editions`, `linuxImage` | Éditions ou image Linux de la source, comme dans [`info`](#ntlike-info) ; `editions` est vide si elles n'ont pas été lues. |
| `stepCount`, `steps` | Étapes, dans l'ordre d'exécution. |
| `steps[].number`, `id`, `title`, `target` | Numéro, identifiant (pour `--start-at`), titre et image concernée. |
| `steps[].phase` | `prepare`, `mount`, `removeComponents`, `updates`, `enableFeatures`, `drivers`, `registry`, `settings`, `files`, `domain`, `software`, `postSetup`, `unattend`, `deployment`, `cleanup`, `unmount`, `export`, `bootImage`, `media`, `iso`, `artifacts`, `commands` ou `publish`. |
| `steps[].longRunning`, `optional` | Opération longue ; étape dont l'échec n'arrête pas le plan. |
| `steps[].opensScope`, `closesScope` | Portée (image montée) ouverte ou fermée par l'étape. |
| `steps[].actions`, `finally`, `rollback` | Actions, actions toujours exécutées, retours arrière. |

Une action a une nature `kind` (`runProcess`, `powerShell`, `writeTextFile`, `copy`, `createDirectory`, `deletePath`,
`applyRegistry`, `removeProvisionedAppx`, `removeCapabilities`, `disableFeatures`, `removePackages`, `removeDrivers`,
`message`…), un titre `title` et, selon le cas, `path`, `source`, `destination`, et `sensitive` si le fichier contient des
secrets. `details` n'est présent qu'avec `--commands`.

### `ntlike build`

Construit l'image, après confirmation. Après un échec, les images sont démontées sans enregistrer et la commande de reprise
est affichée. Une seule construction à la fois par ordinateur (code 9). Si l'espace de travail contient une construction
interrompue (programme fermé, coupure de courant, image restée montée), la commande est refusée (code 2) sans `--resume` ni `--restart`.

| Option | Description |
|---|---|
| `--allow-errors` | Construit malgré les erreurs de planification. |
| `--continue-on-error` | Poursuit après une étape en échec (code de sortie 7). |
| `--keep-temp` | Conserve les scripts temporaires. |
| `--log <FICHIER>` | Journal. Par défaut : `Logs\ntlike-<date>.log` dans l'espace de travail. |
| `--processors <NOMBRE>` | Processeurs laissés aux programmes lancés. Par défaut : tous. |
| `--restart` | Abandonne la construction interrompue de l'espace de travail et recommence. |
| `--resume` | Continue la construction arrêtée de l'espace de travail. |
| `--resume-in-open-scopes` | Avec `--start-at` : l'image est toujours montée. |
| `--start-at <ETAPE>` | Reprend à cette étape (identifiant affiché par `ntlike plan`). |
| `--strict` | Refuse de construire avec des avertissements. |
| `--verbose` | Affiche les actions et la sortie des programmes. |
| `--what-if` | Simule : aucune action n'est exécutée. |
| `--winre-per-edition` | Traite winre.wim dans chaque édition au lieu de copier celui de la première. |
| `-y`, `--yes` | Sans confirmation. |

```powershell
ntlike build poste.ntlike.json --source D:\ISO\Win11.iso --index 6 --iso D:\ISO\Win11-perso.iso
ntlike build poste.ntlike.json --source D:\ISO\Win11.iso --what-if
ntlike build poste.ntlike.json --source D:\ISO\Win11.iso --yes --log D:\Journaux\build.log
ntlike build poste.ntlike.json --source D:\ISO\Win11.iso --index 6 --iso D:\ISO\Win11-perso.iso --resume
```

`--resume` refait le plan, le compare à la construction arrêtée, contrôle la source, les images montées et les ruches, puis
repart de la première étape à faire. Si le preset, un de ses fichiers ou l'image montée a changé, il repart avant ce changement
et dit combien d'étapes finies sont refaites. Un secret changé n'est pas détecté. Le journal et le rapport de chaque
construction sont dans le dossier `Constructions` de l'espace de travail. La construction arrêtée d'une [composition](#ntlike-compose-build)
est reprise par elle, avec ses mises à jour, son contrôle et son essai.

`--start-at` continue la dernière construction de ce preset et de cette source : son rapport garde les étapes d'avant, avec leurs échecs.
Si la source ou un fichier que ces étapes ont lu a été remplacé depuis, la commande le nomme et s'arrête (code 2) : `--resume` refait ce qui
doit l'être, `--restart` recommence tout.

### `ntlike queue add`

Ajoute une construction à la liste, commune à la fenêtre et à la ligne de commande. Chaque construction a son propre dossier, sous
`Liste` dans l'espace de travail : support, montage, journal, rapport et résultat. En plus des
[options communes](#preset-source-et-espace-de-travail) :

| Option | Description |
|---|---|
| `--allow-errors` | Construit malgré les erreurs de planification. |
| `--continue-on-error` | Poursuit après une étape en échec. |
| `--iso <CHEMIN>` | ISO à créer, à la place de celui du preset. |

```powershell
ntlike queue add poste.ntlike.json --source D:\ISO\Win11.iso --index 6
```

Une édition est reconnue par son nom si la source a été renumérotée entre-temps.

### `ntlike queue list`

`--json` : objets `id`, `state` (`waiting`, `running`, `succeeded`, `completedWithErrors`, `failed`, `cancelled`), `preset`, `name`,
`source`, `editions`, `workspace`, `started`, `seconds`, `error`, `log` et `report`.

```powershell
ntlike queue list --json
```

### `ntlike queue remove`

| Option | Description |
|---|---|
| `[numeros]` | Numéros affichés par `ntlike queue list`. |
| `-a`, `--all` | Retire toutes les constructions. |
| `--done` | Retire les constructions réussies. |

```powershell
ntlike queue remove 2
ntlike queue remove --done
```

### `ntlike queue run`

Exécute les constructions l'une après l'autre, sans mise en veille de l'ordinateur. Une construction en échec n'arrête pas les
suivantes. Ctrl+C arrête celle qui est en cours ; les autres restent en attente.

| Option | Description |
|---|---|
| `[numeros]` | Constructions à exécuter, même déjà faites. Par défaut : celles qui attendent. |
| `--stop-on-error` | S'arrête à la première construction en échec. |
| `--verbose` | Affiche les actions et la sortie des programmes. |
| `--what-if` | Simule chaque construction. |
| `-y`, `--yes` | Sans confirmation. |

```powershell
ntlike queue run --yes
ntlike queue run 2 3 --stop-on-error
```

Code de sortie : celui du premier échec, sinon 7 si une construction s'est terminée avec des erreurs. Les secrets « à saisir » sont
demandés au début de chaque construction.

### `ntlike export-script`

Exporte le plan en script Windows PowerShell 5.1 ou, pour une image Linux, en script bash (`.sh`) ou en script PowerShell qui le lance dans
WSL (`.ps1`) : l'extension de `--output` choisit. L'ordinateur de construction n'a pas besoin de NTLike, sauf pour publier, capturer ou
envoyer des pilotes sur FOG.

| Option | Description |
|---|---|
| `--allow-errors` | Exporte malgré les erreurs du plan. |
| `--include-secrets` | Inclut les secrets dans le script, en Base64 (non chiffrés). |
| `--no-admin-check` | Sans « #Requires -RunAsAdministrator ». |
| `--no-comments` | Sans commentaires. |
| `--no-source-info` | Ne lit pas les éditions de la source. |
| `-o`, `--output <FICHIER>` | Script à créer. Obligatoire. |
| `--portable` | Utilise les outils du PATH au lieu des chemins de cet ordinateur. |
| `--sensitive-dir <DOSSIER>` | Écrit les secrets, en clair, dans ce dossier (-SensitiveContentDirectory ou --secrets du script). |
| `--strict` | Un avertissement donne aussi le code de sortie 3. |
| `--winre-per-edition` | Traite winre.wim dans chaque édition au lieu de copier celui de la première. |

```powershell
ntlike export-script poste.ntlike.json --source D:\ISO\Win11.iso --index 6 -o construction.ps1
ntlike export-script poste.ntlike.json --source D:\ISO\Win11.iso -o construction.ps1 --portable --preset-dir D:\Presets
ntlike export-script poste.ntlike.json --source D:\ISO\Win11.iso -o construction.ps1 --sensitive-dir E:\Secrets
```

Par défaut le script ne contient aucun secret : il les demande, ou les lit dans un dossier.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File construction.ps1 -SensitiveContentDirectory E:\Secrets
```

| Paramètre du script | Effet |
|---|---|
| `-StartAtStep <identifiant>` | Reprend à cette étape. |
| `-ResumeInOpenScopes` | L'image est toujours montée. |
| `-ContinueOnError` | Poursuit après une étape en échec. |
| `-LogPath <fichier>` | Journal ; chaîne vide : aucun. |
| `-TempDirectory <dossier>` | Fichiers temporaires. |
| `-Transcript` | Transcription PowerShell. |
| `-SensitiveContentDirectory <dossier>` | Dossier des fichiers sensibles. |
| `-Sensitive1`, `-Sensitive2`… | Contenu sensible, en `SecureString`. |
| `-NtlikePath <fichier>`, `-PresetPath <fichier>` | `ntlike.exe` et preset, pour les étapes FOG que NTLike exécute lui-même. |
| `-AllowPlanErrors` | Exécute un plan en erreur (export avec `--allow-errors`). |

Le script bash s'exécute sur tout système Linux qui a les programmes nécessaires ; il nomme ceux qui manquent avant de commencer.

```bash
sudo bash construction.sh --map 'D:\ISO=/srv/iso' --workspace /srv/ntlike --secrets /root/secrets
```

| Option du script bash | Effet |
|---|---|
| `--list` | Affiche les étapes et les secrets demandés. |
| `--secrets DOSSIER` | Un fichier par secret, au nom donné par `--list` ; sans cette option, ils sont demandés. |
| `--map 'ANCIEN=NOUVEAU'` | Remplace un dossier de l'ordinateur d'origine ; répétable. |
| `--workspace DOSSIER` | Espace de travail et résultats. |
| `--work DOSSIER` | Dossier temporaire et cache. |
| `--preset FICHIER`, `--ntlike PROGRAMME` | Preset et programme `ntlike`, pour les étapes FOG que NTLike exécute lui-même. |

Les secrets sont demandés une fois chacun, avant la première étape, ceux des étapes FOG compris. Un secret enregistré comme variable
d'environnement y est lu si elle existe. Sans terminal, le script nomme ceux qui manquent et s'arrête. Un secret qui ne peut pas être
demandé (un fichier calculé à partir d'un autre, par exemple) arrête l'export : utilisez `--sensitive-dir`.

Le script `.ps1` a les mêmes options (`-Secrets`, `-Map`, `-Workspace`, `-Work`, `-Preset`, `-Ntlike`) et lance `ntlike.exe` depuis Windows.

Le script demande PowerShell 7 (`pwsh`) si le preset a des commandes libres.

## Rapports

Chaque construction écrit un rapport à côté du premier fichier produit : `<preset>.rapport.html`, à lire ou à imprimer, et
`<preset>.rapport.json`. L'option `build.report` du preset l'arrête.

### `ntlike report list`

| Option | Description |
|---|---|
| `-w`, `--workspace <DOSSIER>` | Espace de travail. Par défaut : `C:\NTLike`, ou `~/NTLike` sous Linux. |
| `--json` | Sortie JSON. |

```powershell
ntlike report list
ntlike report list --workspace D:\NTLike --json
```

| Propriété JSON | Contenu |
|---|---|
| `id`, `preset`, `date` | Identifiant (le même que dans l'image), preset et dernière activité. |
| `state` | `running` (en cours ou interrompue), `succeeded`, `completedWithErrors`, `failed`, `cancelled` ou `abandoned`. |
| `seconds`, `finishedSteps`, `steps` | Durée, étapes finies et nombre d'étapes. |
| `outputs`, `report` | Fichiers produits et rapport HTML. |

### `ntlike report show`

Sans argument, la dernière construction.

| Option | Description |
|---|---|
| `-w`, `--workspace <DOSSIER>` | Espace de travail. Par défaut : `C:\NTLike`, ou `~/NTLike` sous Linux. |
| `--json` | Sortie JSON : le contenu de `<preset>.rapport.json`. |

```powershell
ntlike report show
ntlike report show D:\ISO\Poste.rapport.json --json
```

Format 1 de `<preset>.rapport.json` ; une propriété ajoutée ne change pas ce numéro.

| Contenu du fichier | Sens |
|---|---|
| `format` | Version du format. |
| `id`, `preset`, `system`, `version` | Identifiant, preset, `windows` ou `linux`, version de NTLike et commit (`0.1.0+3fd8e2d8`). |
| `state`, `error`, `started`, `ended`, `seconds` | Résultat, raison d'un échec, dates et temps passé. |
| `resumed`, `savedSeconds` | Nombre de reprises ; temps épargné par les étapes gardées et winre.wim. |
| `source`, `outputs` | Fichiers : `label`, `name`, `bytes`, `sha256`. |
| `editions`, `logs` | Éditions ou systèmes ; journaux texte, relatifs au dossier du rapport (nom seul sur un autre disque). |
| `sections` | `id`, `title` et `entries` : `section`, `status`, `name`, `detail`, `image`, `stepId`. |
| `sections[].entries[].status` | `done`, `removed`, `added`, `changed`, `kept` (gardé par une protection), `returned` (retiré puis revenu), `notFound`, `refused` (`detail` dit pourquoi), `failed`, `notRun` ou `info`. |
| `images` | Une par édition : `name`, `bytesBefore`, `bytesAfter`, `differences` (`kind`, `status`, `name`, `before`, `after`) et `content`, son inventaire à la fermeture. |
| `steps` | `number`, `title`, `image`, `state` (`succeeded`, `warnings`, `failed`, `notRun`…), `seconds`, `error`, `warnings`. |

### `ntlike report compare`

| Option | Description |
|---|---|
| `-o`, `--output <FICHIER>` | Page HTML à écrire. |
| `-w`, `--workspace <DOSSIER>` | Espace de travail. Par défaut : `C:\NTLike`, ou `~/NTLike` sous Linux. |
| `--json` | Sortie JSON : `isSame`, `results`, `entries`, `images`. |

```powershell
ntlike report compare avant.rapport.json apres.rapport.json
ntlike report compare 20261228-143012-3F2A91 20261229-091500-B81D07 -o differences.html
```

### `ntlike report delete`

| Option | Description |
|---|---|
| `-w`, `--workspace <DOSSIER>` | Espace de travail. Par défaut : `C:\NTLike`, ou `~/NTLike` sous Linux. |
| `-y`, `--yes` | Sans confirmation. |

```powershell
ntlike report delete 20261228-143012-3F2A91 --yes
```

## Essai

L'image construite est installée, seule, dans une machine virtuelle, puis contrôlée d'après son preset : version, nom, comptes,
langue, retraits, fonctions gardées, logiciels, services, pilotes, secrets laissés, journal d'événements, espace libre.

- Sous Windows : Hyper-V (Pro, Entreprise, Éducation, Server), images Windows et Linux. Sous Linux : QEMU et OVMF, images Linux.
- L'image n'est jamais modifiée. Ce que l'essai ajoute (fichier de réponses minimal, compte) est donné à côté, et dit.
- La machine s'appelle `NTLike-Essai-…` et porte une marque ; elle est effacée à la fin. Celle d'un essai coupé l'est au suivant.
  Aucune autre machine n'est touchée, et aucun commutateur n'est créé.
- Sans commutateur, le réseau est isolé : domaine, logiciels à télécharger et activation ne sont pas contrôlés.
- Un compte d'administrateur du preset sert à entrer dans la machine. Sans lui, et pour Linux, elle est éteinte et son disque est lu.
- L'image est « Conforme » seulement si le système a démarré et fini son installation : une machine arrêtée sur une question, un Linux qui n'a rien écrit
  ou des comptes refusés font échouer l'essai. Un scénario demandé et pas joué est dans le rapport, avec sa raison.
- Les réglages viennent de la partie [`trial`](presets.md#trial--essai-dans-une-machine-virtuelle) du preset ; les options les remplacent.

### `ntlike trial run`

| Option | Description |
|---|---|
| `--build <IDENTIFIANT>` | Image de cette construction. Sans elle ni image : la dernière construction du preset. |
| `--capability <NOM>` | Scénario `maintenance` : capacité à ajouter. |
| `--capability-source <ISO>` | Scénario `maintenance` : ISO des fonctionnalités à la demande. |
| `--disk <GO>` | Taille du disque, en Go. |
| `-i`, `--index <INDEX>` | Édition installée depuis un WIM, ou depuis une ISO sans fichier de réponses. Par défaut : celle du preset, sinon 1. |
| `--ignore <CONTROLE>` | Contrôle sans effet sur le résultat, `*` et `?` acceptés ; répétable. |
| `--keep` | Garde la machine à la fin. |
| `--memory <MO>` | Mémoire de la machine, en Mo. |
| `--network` | Démarre par le réseau du commutateur (WDS, FOG, kit réseau), sans image. |
| `-o`, `--output <FICHIER>` | Copie du rapport : .html ou .json. |
| `--password-env <VARIABLE>` | Variable d'environnement qui contient le mot de passe de `--user`. |
| `--processors <NOMBRE>` | Processeurs de la machine. |
| `--scenario <SCENARIO>` | normal, twoDisks, powerCut, reinstall ou maintenance ; répétable. Remplace ceux du preset. |
| `--switch <NOM>` | Commutateur Hyper-V ; pour QEMU, `user` ou un pont. Sans lui, réseau isolé. |
| `--timeout <MINUTES>` | Durée maximale d'un scénario. |
| `--update-file <FICHIER>` | Scénario `maintenance` : mise à jour .msu ou .cab. |
| `--user <COMPTE>` | Administrateur de la machine, quand le preset n'en a pas ; son mot de passe est demandé. |
| `--what-if` | Montre ce qui serait essayé, sans rien créer. |
| `-w`, `--workspace <DOSSIER>` | Espace de travail. Par défaut : `C:\NTLike`, ou `~/NTLike` sous Linux. |
| `--json` | Sortie JSON. |

```powershell
ntlike build poste.ntlike.json --source D:\ISO\Win11.iso --iso D:\ISO\Poste.iso --yes
ntlike trial run poste.ntlike.json
ntlike trial run poste.ntlike.json D:\ISO\Poste.iso --scenario twoDisks --scenario powerCut -o D:\ISO\Poste.essai.html
ntlike trial run poste.ntlike.json --scenario maintenance --update-file D:\MAJ\windows11.0-kb5000001-x64.msu
```

Le code de sortie est 10 quand un contrôle échoue ; « à regarder » ne fait pas échouer l'essai. Chaque nuit, dans un script : `if ($LASTEXITCODE -eq 0)` entre
la construction et l'essai. `--json` écrit le rapport entier. Avec `--what-if`, `edition.name` est le nom que montre `ntlike info`, et
`edition.imageName` celui qui est écrit dans l'image, quand il est différent.

| Code | Gravité | Signification |
|---|---|---|
| `NTL-VM-001` | Erreur | Image introuvable, ou qui ne se démarre pas dans une machine virtuelle ; Hyper-V ne prend que les disques VHD et VHDX. |
| `NTL-VM-002` | Avertissement | L'installation attendra quelqu'un devant l'écran : disque, compte, nom de l'ordinateur ou réponses manquants. |
| `NTL-VM-003` | Avertissement | Aucun compte n'ouvre la machine : elle est contrôlée éteinte, ou, gardée, personne ne pourra l'ouvrir. De même si le service `vmicvmsession` est désactivé ou retiré, ou pour une image antérieure à Windows 10 et Windows Server 2016. |
| `NTL-VM-004` | Avertissement | Le preset compte sur un réseau que la machine n'a pas : domaine, logiciels ou paquets à télécharger. |
| `NTL-VM-005` | Avertissement | Windows 11 refuse une machine sans Secure Boot, sans puce TPM ou de moins de 4096 Mo de mémoire. |
| `NTL-VM-006` | Erreur, Avertissement | Scénario impossible avec cette image ; erreur s'il n'en reste aucun. |
| `NTL-VM-007` | Avertissement | Maintenance sans mise à jour ni capacité, ou dont la source manque. |
| `NTL-VM-008` | Avertissement | Mémoire ou disque trop petit pour Windows. |
| `NTL-VM-009` | Avertissement | La règle du disque ne choisira pas celui de la machine. |
| `NTL-VM-010` | Erreur | QEMU n'essaie que les images Linux. |
| `NTL-VM-011` | Erreur | Démarrage par le réseau sans commutateur. |
| `NTL-VM-012` | Erreur, Avertissement | Édition absente de l'image ; avertissement quand le preset n'en désigne aucune et que l'essai prend la première. |
| `NTL-VM-013` | Avertissement | Pas assez de place dans l'espace de travail pour la copie du disque ou le Windows installé. |

### `ntlike trial list`

| Option | Description |
|---|---|
| `-w`, `--workspace <DOSSIER>` | Espace de travail. Par défaut : `C:\NTLike`, ou `~/NTLike` sous Linux. |
| `--json` | Sortie JSON. |

```powershell
ntlike trial list
```

JSON, par essai : `id`, `date`, `preset`, `image`, `build`, `state` (`right`, `review`, `failed`, `skipped`), `verdict`, `seconds` et `folder`.

### `ntlike trial show`

| Option | Description |
|---|---|
| `-o`, `--output <FICHIER>` | Fichier à écrire : .html, captures comprises, ou .json. |
| `-w`, `--workspace <DOSSIER>` | Espace de travail. Par défaut : `C:\NTLike`, ou `~/NTLike` sous Linux. |
| `--json` | Sortie JSON. |

```powershell
ntlike trial show
ntlike trial show 20261229-221503-4F2A9C -o essai.html
```

### `ntlike trial compare`

Code 10 quand le second essai est moins bon que le premier.

| Option | Description |
|---|---|
| `-o`, `--output <FICHIER>` | Page HTML à écrire. |
| `-w`, `--workspace <DOSSIER>` | Espace de travail. Par défaut : `C:\NTLike`, ou `~/NTLike` sous Linux. |
| `--json` | Sortie JSON. |

```powershell
ntlike trial compare 20261228-201500-1B7D30 20261229-221503-4F2A9C -o avant-apres.html
```

JSON : `before`, `after`, `verdict`, `isWorse` et `differences`.

### `ntlike trial delete`

Efface un rapport et ses captures ; une machine gardée reste.

| Option | Description |
|---|---|
| `-w`, `--workspace <DOSSIER>` | Espace de travail. Par défaut : `C:\NTLike`, ou `~/NTLike` sous Linux. |
| `--json` | Sortie JSON. |

```powershell
ntlike trial delete 20261229-221503-4F2A9C
```

### `ntlike trial clean`

| Option | Description |
|---|---|
| `--kept` | Efface aussi les machines gardées. |
| `--what-if` | Montre les machines d'essai, sans rien effacer. |
| `-y`, `--yes` | Sans confirmation. |
| `-w`, `--workspace <DOSSIER>` | Espace de travail. Par défaut : `C:\NTLike`, ou `~/NTLike` sous Linux. |
| `--json` | Sortie JSON. |

```powershell
ntlike trial clean --what-if
ntlike trial clean --kept --yes
```

JSON, par machine : `name`, `folder`, `kept`, `busy`, `bytes` et `erased`.

### `ntlike trial host`

| Option | Description |
|---|---|
| `--enable` | Active Hyper-V. L'ordinateur n'est pas redémarré : code 11 s'il doit l'être. |
| `-y`, `--yes` | Sans confirmation. |
| `-w`, `--workspace <DOSSIER>` | Espace de travail. Par défaut : `C:\NTLike`, ou `~/NTLike` sous Linux. |
| `--json` | Sortie JSON. |

```powershell
ntlike trial host
ntlike trial host --enable
```

JSON : `engine`, `state`, `problem`, `detail`, `edition`, `processors`, `freeMemoryMb` et `switches`.

## Système Linux

Sous Windows, NTLike installe WSL 2 et sa propre distribution, « NTLike », sans toucher aux autres. Toutes les commandes, sauf
`linux export`, acceptent le [choix du système Linux](#choix-du-système-linux).

### `ntlike linux status`

Code de sortie 0 si le système est prêt, 11 si Windows doit redémarrer, 1 sinon. `--json` : sortie JSON.

```powershell
ntlike linux status
ntlike linux status --linux-host root@srv-linux --json
```

| Propriété JSON | Contenu |
|---|---|
| `kind`, `name` | Système : `wsl`, `local` ou `ssh` (`auto` est déjà résolu), et son nom. |
| `ready`, `state`, `message`, `detail` | Prêt ou non, état, phrase et précision. |
| `action` | Ce qui le remet en état : `none`, `install`, `repair`, `restart`, `configure` ou `trustKey`. |
| `system`, `kernel`, `architecture`, `wslVersion` | Versions. |
| `freeSpace`, `cacheSize`, `leftoverSize` | Place libre, cache et restes de constructions interrompues, en octets. |
| `missingPrograms`, `canInstallTools` | Programmes absents ; NTLike peut les installer (`apt`). |
| `hostKey` | Empreinte présentée par une machine SSH inconnue. |

| État | Sens |
|---|---|
| `ready` | Prêt. |
| `wslMissing`, `windowsTooOld`, `platformOff`, `virtualizationOff` | WSL absent, Windows trop ancien, plateforme ou virtualisation désactivée. |
| `restartPending`, `forbiddenByPolicy`, `systemAccount` | Redémarrage attendu, WSL interdit par une stratégie, compte système. |
| `distributionMissing`, `distributionBroken`, `distributionOutdated` | Distribution NTLike absente, inutilisable ou à mettre à jour. |
| `toolsMissing`, `rightsMissing`, `wrongSystem` | Programmes absents, droits insuffisants, système inadapté. |
| `sshNotConfigured`, `sshUnreachable`, `sshRefused` | Machine SSH à indiquer, injoignable, identifiants refusés. |
| `sshKeyUnknown`, `sshKeyChanged` | Clé de la machine à accepter, ou différente de celle acceptée. |
| `failed` | Autre échec, décrit par `detail`. |

### `ntlike linux install`

Installe ce qui manque. Windows demande ses droits d'administrateur pour WSL ; la distribution n'en a pas besoin. Sur un autre système
Debian ou Ubuntu, les programmes absents sont installés par `apt` après confirmation ; ailleurs, ils sont nommés.

| Option | Description |
|---|---|
| `--distribution <FICHIER>` | Distribution enregistrée par `ntlike linux export`, ou racine Ubuntu ; sans elle, téléchargée. |
| `--wsl-package <FICHIER>` | Paquet `wsl.<version>.x64.msi`, pour un ordinateur sans Internet. |
| `-y`, `--yes` | Sans confirmation. |
| `--json` | État après l'installation, comme `ntlike linux status`. |

```powershell
ntlike linux install
ntlike linux install --distribution D:\NTLike\ntlike.tar.gz --wsl-package D:\NTLike\wsl.2.6.3.0.x64.msi --yes
```

Code de sortie 11 : redémarrez Windows, puis relancez la commande.

### `ntlike linux repair`

Refait la distribution, cache compris ; sur un autre système, réinstalle les programmes. Mêmes options que
[`linux install`](#ntlike-linux-install) : `--distribution <FICHIER>`, `--wsl-package <FICHIER>`, `--yes`, `--json`.

```powershell
ntlike linux repair --yes
```

### `ntlike linux remove`

Retire la distribution NTLike et son disque ; WSL et les autres distributions restent. Sur un autre système, efface le cache et le dossier
de travail, sauf ce qui n'est pas de NTLike ; les programmes restent. `--yes` : sans confirmation.

```powershell
ntlike linux remove --yes
```

### `ntlike linux clean`

`--json` : place libérée, en octets (`freed`). Refusé pendant une construction.

```powershell
ntlike linux clean
```

### `ntlike linux export`

`-o`, `--output <FICHIER>` : archive à écrire, à donner ensuite à `ntlike linux install`. Le cache est vidé avant.

```powershell
ntlike linux export -o D:\NTLike\ntlike.tar.gz
```

### `ntlike linux set`

Sans option, affiche les réglages ; sinon, garde ceux indiqués, avec le [système choisi](#choix-du-système-linux). Une valeur vide efface un
réglage facultatif.

| Option | Description |
|---|---|
| `--linux-password-env <VARIABLE>` | Variable d'environnement qui contient le mot de passe SSH ; sans elle, il est demandé. |
| `--work-dir <DOSSIER>` | Dossier de travail sur le système Linux ; un dossier `ntlike` y est créé s'il a un autre nom. Par défaut : `/var/tmp/ntlike`. |
| `--cache-limit <GO>` | Taille maximale du cache, en gigaoctets ; 0 : aucune limite. Par défaut : 20. |
| `--wsl-dir <DOSSIER>` | Dossier Windows du disque de la distribution, avant son installation. |
| `--mirror <ADRESSE>` | Dépôt Ubuntu des programmes de la distribution. |
| `--json` | Sortie JSON. |

```powershell
ntlike linux set --linux-host admin@srv-linux:2222 --linux-key C:\Users\admin\.ssh\id_ed25519
ntlike linux set --linux-host auto --cache-limit 40
```

| Propriété JSON | Contenu |
|---|---|
| `host` | `auto`, `wsl`, `local` ou `ssh`. |
| `ssh`, `keyFile`, `hostKey` | Machine (`compte@machine:port`), clé privée et empreinte acceptée. |
| `workDirectory`, `cacheLimit`, `wslDirectory`, `mirror` | Dossier de travail, limite du cache, dossier du disque et dépôt. |

## Assistants

`ntlike mcp` sert un assistant par le protocole MCP (Model Context Protocol) : l'application le lance elle-même et lui parle
par l'entrée et la sortie standard. [`mcp add`](#ntlike-mcp-add) affiche la configuration à y mettre.

| Option | Description |
|---|---|
| `--application <NOM>` | Application inscrite : ses droits sont lus au lancement. Inconnue, elle ne fait que lire. |
| `--allow-changes` | Permet de changer un preset, de construire et d'agir sur FOG. |
| `--show-names` | Montre aussi les noms, les comptes, les adresses et les dossiers d'un preset. |

| Outil | Contenu |
|---|---|
| `image`, `host` | Une image ; le Windows installé. |
| `catalogue` | Réglages possibles et cette documentation. |
| `preset` | Lecture, contrôle, comparaison, versions et schéma d'un preset. |
| `plan`, `build`, `report` | Étapes, opération en cours, constructions et rapports. |
| `compose` | Compositions, leur image, et ce qui a été publié depuis. |
| `trial` | Essais, leur comparaison, et ce que cet ordinateur peut essayer. |
| `fog`, `downloads` | Le serveur FOG du preset ; images, mises à jour et pilotes en ligne. |
| `preset_edit`, `build_run`, `compose_run`, `trial_run`, `fog_run`, `host_run`, `download_get` | Avec `--allow-changes` seulement : ils n'existent pas sinon. |

- **Secrets** : aucune valeur ne sort, ni dans une réponse, ni dans une erreur. L'assistant peut demander qu'un secret soit saisi à la
  construction, ou nommer une variable d'environnement. Un mot de passe tapé dans un script n'est reconnu que sous ses formes courantes
  (`-Password`, `/p:`, `net user`, `password=`…) : mieux vaut un secret du preset.
- **Accord** : l'application vous pose la question, avec la commande complète, pour chaque action sur FOG ou sur ce Windows, pour garder,
  construire ou oublier une composition, et pour lancer un essai ou effacer ses machines ; pour une
  construction qui remplace un fichier ou un dossier, modifie l'original, écrit hors du dossier de travail, publie (partage, FOG, WDS, PXE)
  ou lance une commande, à n'importe quelle étape ; pour un preset, quand un secret changerait de destination ou quand le fichier contient
  des réglages que NTLike ne connaît pas et effacerait. Si elle ne sait pas demander, l'assistant donne la commande à lancer.
- **Secret à saisir** : rien ne démarre ; l'assistant donne la commande, à lancer vous-même dans une console.
- **Preset ouvert** : quand NTLike est ouvert, l'assistant lit et modifie le preset affiché ; « Annuler » défait sa modification. NTLike est
  lancé en administrateur : lancez l'application de la même façon, sinon elle ne voit pas le preset ouvert et demande avant d'écrire un
  fichier. À plusieurs fenêtres, l'assistant nomme le fichier.
- **Annuler** : dans un fichier, `undo` remonte une modification à la fois, puis les versions gardées.
- **Construction** : elle se fait avec les droits de l'application. Si celle-ci se ferme, la construction va à son terme.

### `ntlike mcp list`

| Option | Description |
|---|---|
| `--json` | Sortie JSON. |

```powershell
ntlike mcp list
```

| Propriété JSON | Contenu |
|---|---|
| `name` | Application. |
| `allowChanges`, `showNames` | Droits. |

### `ntlike mcp add`

`ntlike mcp add <nom>` inscrit l'application et affiche sa configuration. Sans option, elle ne fait que lire ; refaire la commande remplace ses
droits, au prochain lancement.

| Option | Description |
|---|---|
| `--allow-changes` | Permet de changer un preset, de construire et d'agir sur FOG. |
| `--show-names` | Montre aussi les noms, les comptes, les adresses et les dossiers d'un preset. |

```powershell
ntlike mcp add Bureau
ntlike mcp add Bureau --allow-changes
```

### `ntlike mcp remove`

`ntlike mcp remove <nom>` retire les droits de l'application : elle ne fait plus que lire.

```powershell
ntlike mcp remove Bureau
```

## Catalogues

| Catalogue | Autres noms acceptés | Contenu | Liste du preset |
|---|---|---|---|
| `tweaks` | `réglages` | Réglages du registre | `registry.tweaks` |
| `services` | | Services de Windows | `services.changes` |
| `appx` | `applications` | Applications provisionnées | `components.removeAppx` |
| `capabilities` | `capacités` | Fonctionnalités à la demande | `components.removeCapabilities` |
| `features` | `fonctionnalités` | Fonctionnalités facultatives | `components.disableFeatures` |
| `packages` | `paquets` | Paquets de composants | `components.removePackages` |
| `software` | `logiciels` | Logiciels à installer | `postSetup.software` |
| `linux-settings` | | Réglages de Linux | `linux.settings.apply` |
| `linux-services` | | Services de Linux | `linux.services.disable` ou `mask` |
| `linux-remove` | | Groupes de paquets à retirer | `linux.packages.removeGroups` |
| `linux-install` | | Groupes de paquets à ajouter | `linux.packages.installGroups` |
| `linux-repositories` | | Dépôts d'éditeurs | `linux.repositories.add` ou `linux.flatpaks.remotes` |
| `linux-software` | | Logiciels pour Linux | `linux.packages.install` ou `linux.software.items` |

### `ntlike catalog list`

| Option | Description |
|---|---|
| `--build <NUMERO>` | Ne garde que les entrées qui concernent cette build de Windows (ex. 26100). |
| `--category <CATEGORIE>` | Catégorie, ou une partie de son nom (casse et accents ignorés). |
| `--distribution <NOM>` | Catalogues Linux : entrées de cette distribution, avec leurs valeurs (« ubuntu 24.04 »). Sans elle, valeurs d'Ubuntu. |
| `--recommended` | Réglages recommandés seulement (tweaks, linux-settings). |
| `--search <TEXTE>` | Entrées qui contiennent ces mots. |
| `--json` | Sortie JSON (liste des entrées, avec la valeur à écrire dans un preset). |

```powershell
ntlike catalog list tweaks --category confidentialité --recommended
ntlike catalog list services --search télémétrie
ntlike catalog list protections
ntlike catalog list software --json
ntlike catalog list linux-remove --distribution "ubuntu 24.04"
```

| Propriété JSON | Contenu |
|---|---|
| `kind`, `id`, `name`, `description`, `category` | Catalogue (`tweaks`…, `protections`, `linuxSettings`, `linuxServices`, `linuxRemove`, `linuxInstall`, `linuxRepositories`, `linuxSoftware`), identifiant, nom, description et catégorie. |
| `risk` | `safe`, `caution`, `risky` ou `dangerous`. |
| `reference` | Nom technique : service, application, paquet, identifiant winget. |
| `recommended`, `protected` | Réglage recommandé ; composant dont Windows dépend (avertissement). |
| `notes`, `minBuild`, `maxBuild`, `tags` | Remarques, builds concernées et étiquettes. |
| `presetPath`, `presetValues` | Liste du preset et valeurs à y ajouter. |
| `presetAlso` | Autres listes à remplir (`path`, `values`), comme le dépôt d'un logiciel. |

### `ntlike catalog show`

Détaille une entrée et ce qu'il faut écrire dans un preset ; `--distribution <NOM>` comme dans `catalog list`. `--json` ajoute l'entrée complète (`entry`) aux propriétés de
[`catalog list`](#ntlike-catalog-list).

```powershell
ntlike catalog show tweaks privacy.disable-telemetry
ntlike catalog show services DiagTrack
ntlike catalog show linux-software microsoft-edge --distribution debian
```

```text
À ajouter à la liste services.changes du preset :
  {"name":"DiagTrack","startMode":"disabled"}
```

## Mises à jour

Mises à jour de Windows. Celles d'une image Linux viennent de ses dépôts, à la construction
([`linux.packages.upgrade`](presets-linux.md)). Ces commandes interrogent le catalogue Microsoft Update (`www.catalog.update.microsoft.com`). Les réponses sont
gardées quelques heures. Catalogue injoignable, en erreur ou changé : code 8, avec l'adresse à ouvrir dans le navigateur.

### `ntlike updates list`

Affiche les dernières mises à jour de la version de Windows d'une source : cumulative, .NET Framework, pile de maintenance,
Safe OS (WinRE) et programme d'installation, avec leur état par rapport à l'image.

| Option | Description |
|---|---|
| `-i`, `--index <INDEX>` | Édition à examiner. Par défaut : la première. |
| `--mount` | Monte l'édition, son WinRE et boot.wim en lecture seule pour y lire les mises à jour installées (`.wim` seulement). Sans elle, l'état est déduit de la révision et des dates. |
| `--previews` | Accepte les préversions. |
| `--refresh` | Interroge le catalogue même si une réponse récente est gardée. |
| `--json` | Sortie JSON. |

```powershell
ntlike updates list D:\ISO\Win11.iso --index 6
```

| Propriété JSON | Contenu |
|---|---|
| `source`, `windows` | Source et version de Windows. |
| `support` | Fin du support de l'édition, si elle est passée. |
| `installed` | Avec `--mount` : par image, `image`, `revision`, `updates` (`identity`, `kb`, `kind`, `version`, `installedAt`, `state` : 112 = installé) et `error` si elle n'a pas pu être lue. |
| `updates` | Mises à jour, avec les propriétés ci-dessous. |
| `updates[].kind` | `cumulative`, `dotNet`, `servicingStack`, `safeOS` ou `setupDynamicUpdate` ; absent pour un autre paquet. |
| `updates[].state` | `missing` (à ajouter), `included` (déjà dans l'image), `notFound` ou `failed`. |
| `updates[].needsVerification` | Vaut `true` si la date seule suggère une installation non confirmée. L'état reste `missing` et la mise à jour est proposée. |
| `updates[].id`, `kb`, `title` | Identifiant dans le catalogue, numéro KB et titre. |
| `updates[].classification`, `version` | Classification ; version d'un pilote. |
| `updates[].date`, `size` | Date et taille en octets. |
| `updates[].error` | Raison d'une recherche impossible. |
| `updates[].files` | Fichiers téléchargés (`updates get`). |

### `ntlike updates search`

Cherche un texte, un numéro KB ou un identifiant matériel. Un mot précédé de `-` au début du texte est exclu.

| Option | Description |
|---|---|
| `--page <NUMERO>` | Page de résultats. Par défaut : 1. |
| `--refresh` | Interroge le catalogue même si une réponse récente est gardée. |
| `--json` | Sortie JSON : `query`, `page`, `hasMore` (d'autres pages suivent), `address` et `updates`, comme dans [`updates list`](#ntlike-updates-list). |

```powershell
ntlike updates search KB5072033
ntlike updates search "PCI\VEN_8086&DEV_15BB" --json
```

### `ntlike updates get`

Télécharge ce qui manque à une source, une mise à jour par son numéro KB, ou un résultat de `updates search` par son
identifiant. Chaque fichier est vérifié avec l'empreinte publiée ; un fichier déjà présent n'est pas repris.

| Option | Description |
|---|---|
| `-o`, `--output <DOSSIER>` | Dossier de destination ; un sous-dossier par mise à jour. Obligatoire. |
| `-i`, `--index <INDEX>` | Source : édition à examiner. Par défaut : la première. |
| `--mount` | Source : lit les mises à jour installées, comme dans [`updates list`](#ntlike-updates-list). |
| `--architecture <ARCHITECTURE>` | Numéro KB : ne garde que `amd64`, `arm64` ou `x86`. |
| `-a`, `--all` | Numéro KB : télécharge toutes les mises à jour qui le portent. |
| `--previews` | Source : accepte les préversions. |
| `--json` | Sortie JSON : `folder` et `updates`, comme dans [`updates list`](#ntlike-updates-list). |

```powershell
ntlike updates get D:\ISO\Win11.iso --index 6 --output C:\NTLike\Updates
ntlike updates get KB5072033 --architecture amd64 --output D:\MAJ
```

Pour une source, le dossier a la forme attendue par [`updates.online`](presets.md#updatesonline--mises-à-jour-en-ligne) :
placé dans `{workspace}\Updates`, il sert aux constructions sans réseau.

### `ntlike updates cache`

Affiche la place occupée par ce qui est gardé d'une construction à l'autre : mises à jour téléchargées, paquets extraits
(`%LOCALAPPDATA%\NTLike\Paquets`, communs à tous les presets) et éditions gardées
([`updates.keepServicedImage`](presets.md#updates-et-drivers--mises-à-jour-et-pilotes)).

| Option | Description |
|---|---|
| `-w`, `--workspace <DOSSIER>` | Espace de travail. Par défaut : `C:\NTLike`. |
| `--clear` | Supprime tout. |
| `--older-than <JOURS>` | Avec `--clear` : ne supprime que ce qui date de plus de ce nombre de jours. |
| `--json` | Sortie JSON (place occupée, place libérée). |

```powershell
ntlike updates cache --clear --older-than 30
```

Avec `--json` :

| Propriété | Contenu |
|---|---|
| `workspace` | Espace de travail. |
| `size` | Place occupée, en octets : `downloads`, `extracted`, `images`, `total`. |
| `freed` | Avec `--clear` : place libérée, dans la même forme. |

## Langues et fonctionnalités à la demande

Les réglages d'une construction sont dans [`languages`](presets.md#languages--langues) et
[`features`](presets.md#features--fonctionnalités-capacités-et-applications-à-ajouter).

### `ntlike languages list`

Liste les langues dont l'interface existe : module complet, ou module d'interface au-dessus d'une langue de base.

| Option | Description |
|---|---|
| `--build <NUMERO>` | Build de Windows, ex. `26100`. Par défaut : toutes. |
| `--windows-server` | Langues de Windows Server. |
| `--json` | Sortie JSON : `tag`, `name`, `kind` (`pack`, `interface`), `bases`, `features`. |

```powershell
ntlike languages list --build 26100
```

### `ntlike languages features`

Liste les fonctionnalités à la demande que Microsoft documente, hors langues.

| Option | Description |
|---|---|
| `--build <NUMERO>` | Build de Windows, ex. `26100`. Par défaut : toutes. |
| `--windows-server` | Fonctionnalités de Windows Server. |
| `--json` | Sortie JSON : `identity`, `name`, `category`, `size` (octets), `requires`, `hasLanguages`, `preinstalled`, `system`, `minBuild`, `maxBuild`. |

```powershell
ntlike languages features --build 26100
```

### `ntlike languages image`

Liste les langues d'une édition, de WinRE ou de boot.wim, une fois montés : interface et composants installés.

| Option | Description |
|---|---|
| `--json` | Sortie JSON : `tag`, `name`, `hasInterface`, `features`. |

```powershell
ntlike languages image D:\Mount
```

### `ntlike languages sources`

Reconnaît des dossiers et des ISO à leur contenu, sans les monter, et les retient pour les presets suivants. Sans argument : ceux
déjà retenus.

| Option | Description |
|---|---|
| `--forget` | Oublie ces sources ; leurs fichiers restent. |
| `--json` | Sortie JSON : `path`, `build`, `size`, `languages`, `winPE`, `setup` (langues du programme d'installation), `languageFeatures`, `otherFeatures`. |

```powershell
ntlike languages sources D:\ISO\LanguagesAndOptionalFeatures.iso
```

### `ntlike languages media`

Liste les supports dont Microsoft publie l'adresse, et la page qui la donne.

| Option | Description |
|---|---|
| `--build <NUMERO>` | Build de Windows. |
| `--windows-server` | Windows Server. |
| `--json` | Sortie JSON : `id`, `name`, `system`, `minBuild`, `maxBuild`, `architecture`, `content`, `address`, `page`. |

```powershell
ntlike languages media --build 26100
```

### `ntlike languages get`

Télécharge un support donné par [`languages media`](#ntlike-languages-media). Il n'est gardé que si ses fichiers sont signés par
Microsoft et intacts ; il est ensuite retenu comme source.

| Option | Description |
|---|---|
| `-o`, `--output <DOSSIER>` | Dossier de destination. Obligatoire. |
| `--json` | Sortie JSON : `path` et `media`, comme dans [`languages media`](#ntlike-languages-media). |

```powershell
ntlike languages get windows-11-24h2 --output D:\ISO
```

## Pilotes et matériel

Pilotes pour Windows. Une liste de matériel est un fichier `*.materiel.json` de NTLike, ou un relevé d'un autre outil :

| Relevé | Commande qui le produit |
|---|---|
| pnputil, en texte (toute langue), XML ou CSV | `pnputil /enum-devices /deviceids /format xml > poste.xml` |
| PowerShell | `Get-PnpDevice \| Export-Csv poste.csv` |
| Informations système | `msinfo32 /nfo poste.nfo` |
| NTLite | Liste de matériel exportée en XML. |

### `ntlike drivers coverage`

Compare du matériel aux pilotes ajoutés et à ceux de l'image, et choisit comme Windows : rang (signature, fonction, identifiant), date,
version. Windows installé et les images de démarrage sont séparés ; celles-ci n'ont besoin que du stockage et du réseau. Les pilotes par
modèle de FOG comptent pour Windows installé. Sans image montée, ou d'après une liste de `Get-PnpDevice` ou de msinfo32, un périphérique
sans pilote est « à vérifier ». Code de sortie 10 si un périphérique reste sans pilote.

| Option | Description |
|---|---|
| `--hardware <CHEMIN>` | Liste de matériel ou dossier de listes ; répétable, en plus de `drivers.hardware`. |
| `--drivers <DOSSIER>` | Dossier de pilotes ajouté à toutes les images ; répétable. |
| `--mounted <DOSSIER>` | Image montée : ses propres pilotes comptent. |
| `--image <IMAGE>` | `install`, `bootSetup`, `bootWinPE` ou `winRE`. Par défaut : toutes ; `--mounted` désigne `install`. |
| `--built` | L'image montée est terminée : seuls ses pilotes comptent, sans ceux du preset. |
| `--build <NUMERO>` | Build de Windows (26100), sans image montée. |
| `--architecture <ARCHITECTURE>` | amd64, arm64 ou x86. Par défaut : celle de l'image, sinon du matériel. |
| `-w`, `--workspace <DOSSIER>` | Espace de travail où sont les packs téléchargés. |
| `--covered` | Montre aussi les périphériques couverts et leur pilote. |
| `--json` | Sortie JSON (tous les périphériques). |

| Propriété JSON | Contenu |
|---|---|
| `model`, `computers`, `images` | Modèle, nombre d'ordinateurs et images. |
| `images[].image`, `isComplete`, `missing`, `unknown`, `generic`, `devices` | Image, résultat, nombre de périphériques sans pilote, à vérifier et servis par un pilote générique. |
| `devices[].name`, `class`, `isPresent`, `ids` | Nom, classe, branché ou non, identifiants. |
| `devices[].state` | `covered` (pilote ajouté), `windows`, `generic` (pilote minimal), `unknown` (à vérifier) ou `missing`. |
| `devices[].driver`, `others`, `extensions`, `refused` | Pilote choisi, autres candidats, extensions, pilotes refusés faute de signature : `infName`, `source`, `provider`, `version`, `date`, `rank`, `id`, `signature` (`microsoft`, `attestation`, `vendor`, `none` ou `broken`). |

```powershell
ntlike drivers coverage poste.ntlike.json --mounted D:\Mount
ntlike drivers coverage --hardware D:\parc.materiel.json --drivers D:\Pilotes --build 26100
```

### `ntlike drivers export`

Copie les pilotes tiers (`dism /Export-Driver`) dans un dossier, un sous-dossier par classe : il sert ensuite de source. Un export
déjà présent est complété. Sans argument, ceux de cet ordinateur ; sinon ceux d'une image montée ou d'un fichier `.wim`, `.vhd`, `.vhdx`.

| Option | Description |
|---|---|
| `-o`, `--output <DOSSIER>` | Dossier des pilotes, rangés par classe. Obligatoire. |
| `-i`, `--index <INDEX>` | Index de l'image d'un fichier. Par défaut : 1. |
| `--used` | Seulement les pilotes que le matériel emploie : celui de cet ordinateur, ou de `--hardware`. |
| `--hardware <FICHIER>` | Liste de matériel de `--used`. |
| `--json` | Sortie JSON : `folder`, `drivers` (`infName`, `class`, `provider`, `version`, `path`) et `leftOut` (pilotes sans usage). |

```powershell
ntlike drivers export --output D:\Pilotes\Poste --used
ntlike drivers export D:\Images\reference.vhdx --output D:\Pilotes\Reference
```

### `ntlike drivers signature`

Dit qui a signé chaque pilote et si son `.inf` est bien celui du catalogue. Sous Windows, la chaîne de confiance est vérifiée aussi. Code
de sortie 10 si un pilote n'est pas signé, ou mal.

`--json` : `path`, `class`, `provider`, `version`, `signature` (`microsoft`, `attestation`, `vendor`, `none`, `broken`), `signer`, `reason`
et `isTrusted` (absent hors de Windows).

```powershell
ntlike drivers signature D:\Pilotes
```

### `ntlike drivers hardware export`

Relève le modèle, les périphériques, leurs identifiants et les disques de cet ordinateur, sans droit d'administrateur.

| Option | Description |
|---|---|
| `-o`, `--output <FICHIER>` | Liste à écrire. Par défaut : modèle et nom de l'ordinateur, dans le dossier courant. |
| `--json` | Sortie JSON (liste NTLike), sans fichier. |

```powershell
ntlike drivers hardware export
ntlike drivers hardware export --output \\serveur\Materiel\accueil.materiel.json
```

### `ntlike drivers hardware script`

Écrit `Export-NtlikeHardware.ps1`, à lancer sur un ordinateur sans NTLike (PowerShell 4.0 ou suivant) :
`powershell -ExecutionPolicy Bypass -File Export-NtlikeHardware.ps1`.

| Option | Description |
|---|---|
| `-o`, `--output <FICHIER>` | Script à écrire. Par défaut : `Export-NtlikeHardware.ps1`. |
| `--force` | Remplace un fichier existant. |

```powershell
ntlike drivers hardware script --output D:\Export-NtlikeHardware.ps1
```

### `ntlike drivers hardware import`

Réunit des fichiers ou des dossiers de relevés dans une liste.

| Option | Description |
|---|---|
| `-o`, `--output <FICHIER>` | Liste à écrire. Obligatoire. |
| `--force` | Remplace un fichier existant. |

```powershell
ntlike drivers hardware import D:\Releves --output D:\parc.materiel.json
```

### `ntlike drivers hardware show`

| Option | Description |
|---|---|
| `--missing` | Seulement les périphériques que Windows signale sans pilote ou en erreur. |
| `-p`, `--preset <FICHIER>` | Preset dont la règle désigne le disque à effacer. |
| `--json` | Sortie JSON (liste NTLike). |

```powershell
ntlike drivers hardware show D:\parc.materiel.json --missing
ntlike drivers hardware show D:\parc.materiel.json --preset poste.ntlike.json
```

## Packs de pilotes

Pilotes pour Windows. Ceux d'une image Linux viennent de ses dépôts, avec [`linux.kernel`](presets-linux.md#linuxkernel--noyaux-modules-pilotes-et-microprogrammes).

### `ntlike drivers packs search`

Cherche un modèle dans les catalogues de Dell, HP et Lenovo : chaque mot du texte est dans le constructeur, le modèle, un
identifiant ou le système. Les catalogues sont gardés un jour.

| Option | Description |
|---|---|
| `--os <SYSTEME>` | Système (`11 24H2`, `10`, `PE 11`) : un pack par modèle, le plus proche avant à défaut. |
| `--manufacturer <NOM>` | Dell, HP ou Lenovo. Par défaut : tous. |
| `--this-computer` | Cherche le modèle de cet ordinateur (Windows), à la place du texte. |
| `--refresh` | Relit les catalogues même si une copie récente est gardée. |
| `--json` | Sortie JSON : `packs` et `catalogs`, ci-dessous. |

| Propriété JSON | Contenu |
|---|---|
| `packs[].manufacturer`, `model`, `identifiers` | Constructeur, modèle (absent si le pack vaut pour tous) et identifiants du firmware. |
| `packs[].osVersion` | Système, comme [`drivers.packs[].osVersion`](presets.md#driverspacks--packs-des-constructeurs). |
| `packs[].version`, `date`, `size` | Version, date et taille en octets. |
| `packs[].address`, `sha256`, `sha1`, `md5` | Adresse et empreintes publiées. |
| `catalogs[].manufacturer`, `readAt`, `error` | Date de la copie utilisée, et raison d'un échec. |

```powershell
ntlike drivers packs search "Latitude 5450"
ntlike drivers packs search 21ML --os "11 24H2" --json
```

### `ntlike drivers packs get`

Télécharge le pack d'un modèle, vérifie son empreinte et l'extrait dans `<dossier>\<constructeur>\<modèle>\<système>`. Le
modèle est un nom, un identifiant, ou l'adresse https d'un pack hors catalogue. Un programme (`.exe`) n'est lancé que si sa
signature est celle du constructeur.

| Option | Description |
|---|---|
| `-o`, `--output <DOSSIER>` | Dossier de destination. Obligatoire. |
| `--os <SYSTEME>` | Système (`11 24H2`, `10`, `PE 11`). Par défaut : le plus récent. |
| `--manufacturer <NOM>` | Constructeur ; suffit, sans modèle, pour un pack `PE`. |
| `--this-computer` | Modèle de cet ordinateur (Windows). |
| `--archive` | Garde le fichier du constructeur sans l'extraire. |
| `--sha256 <EMPREINTE>` | Empreinte attendue d'une adresse. |
| `--refresh` | Relit les catalogues même si une copie récente est gardée. |
| `--json` | Sortie JSON : `path` et `pack`, comme dans [`drivers packs search`](#ntlike-drivers-packs-search). |

```powershell
ntlike drivers packs get "Latitude 5450" --os "11 24H2" --output D:\Pilotes
ntlike drivers packs get --manufacturer Dell --os "PE 11" --output D:\Pilotes
```

Placé dans `{workspace}\Drivers`, le dossier sert aux constructions sans réseau.

### `ntlike drivers packs list`

Packs gardés dans l'espace de travail : tous les presets les partagent.

| Option | Description |
|---|---|
| `-w`, `--workspace <DOSSIER>` | Espace de travail. Par défaut : `C:\NTLike`. |
| `--packs-dir <DOSSIER>` | Autre dossier de packs (celui de `drivers packs get --output`). |
| `--json` | Sortie JSON : `folder`, `size`, `lastUsed`, `isSuperseded` (révision plus récente présente) et `packs`, comme dans [`drivers packs search`](#ntlike-drivers-packs-search). |

```powershell
ntlike drivers packs list
```

### `ntlike drivers packs delete`

Le modèle est un nom, un identifiant ou le dossier du pack.

| Option | Description |
|---|---|
| `--os <SYSTEME>` | Système (`11 24H2`). |
| `-w`, `--workspace <DOSSIER>` | Espace de travail. Par défaut : `C:\NTLike`. |
| `--packs-dir <DOSSIER>` | Autre dossier de packs (celui de `drivers packs get --output`). |
| `--json` | Sortie JSON : packs supprimés, comme dans [`drivers packs list`](#ntlike-drivers-packs-list). |
| `-y`, `--yes` | Sans confirmation. |

```powershell
ntlike drivers packs delete "Latitude 5450" --yes
```

### `ntlike drivers packs prune`

Supprime les packs qui répondent à l'un des critères.

| Option | Description |
|---|---|
| `--old-revisions` | Packs dont une révision plus récente est sur le disque. |
| `--unused-for <JOURS>` | Packs sans emploi depuis ce nombre de jours. |
| `--not-in <PRESET>` | Packs qu'aucun de ces presets ne demande ; répétable, dossier accepté. |
| `-w`, `--workspace <DOSSIER>` | Espace de travail. Par défaut : `C:\NTLike`. |
| `--packs-dir <DOSSIER>` | Autre dossier de packs (celui de `drivers packs get --output`). |
| `--json` | Sortie JSON : packs supprimés, comme dans [`drivers packs list`](#ntlike-drivers-packs-list). |
| `-y`, `--yes` | Sans confirmation. |

```powershell
ntlike drivers packs prune --old-revisions
ntlike drivers packs prune --not-in D:\Presets --unused-for 180 --yes
```

## Fichier de réponses

### `ntlike unattend generate`

Génère le [fichier de réponses](presets.md#unattend--fichier-de-réponses) d'un preset.

| `--scenario` | Fichier | Emplacement |
|---|---|---|
| `media` | `autounattend.xml` | Racine du support d'installation. |
| `image` | `unattend.xml` | `Windows\Panther` dans l'image. |
| `sysprep` | `sysprep-unattend.xml` | `sysprep /generalize /oobe /unattend:…` |
| `wds` | `wds-client-unattend.xml` | Client WDS, sans identifiants (CVE-2026-0386). |

En plus des [options communes](#preset-source-et-espace-de-travail) :

| Option | Description |
|---|---|
| `--architecture <ARCHITECTURE>` | amd64, arm64 ou x86. Par défaut : celle du preset ou de la source. |
| `--build <NUMERO>` | Build de Windows (ex. 26100). Par défaut : celle de la source. |
| `--no-secrets` | Remplace les secrets par des valeurs fictives. |
| `-o`, `--output <CHEMIN>` | Fichier ou dossier. Par défaut : sortie standard. |
| `--scenario <SCENARIO>` | media (racine du support), image (Windows\Panther), sysprep ou wds. Par défaut : celui du preset. |
| `--strict` | Un avertissement donne aussi le code de sortie 3. |

```powershell
ntlike unattend generate poste.ntlike.json -o autounattend.xml
ntlike unattend generate poste.ntlike.json --scenario sysprep --build 26100 -o sysprep.xml
ntlike unattend generate poste.ntlike.json --no-secrets
```

Le fichier contient les mots de passe en clair ou encodés. Les logiciels, scripts et jonctions d'après l'installation n'y
sont pas : `build` les place dans l'image. Avec `unattend.customAnswerFile`, le fichier du preset est contrôlé puis copié tel
quel ; `-o` est alors obligatoire.

### `ntlike answer generate`

Écrit les [réponses d'installation](presets-linux.md) d'un preset Linux, dans le format de l'installeur de l'image : autoinstall, preseed,
kickstart, AutoYaST, Agama ou archinstall. L'image facultative suit le preset. En plus des [options communes](#preset-source-et-espace-de-travail) :

| Option | Description |
|---|---|
| `--format <FORMAT>` | Sans image : autoinstall (par défaut), desktop, preseed, ubiquity, kickstart, autoyast, agama ou archinstall. |
| `--no-secrets` | Remplace les secrets par des valeurs fictives. |
| `-o`, `--output <CHEMIN>` | Fichier ou dossier. Par défaut : sortie standard. |
| `--profile <NOM>` | Autre installation du preset (linux.install.profiles), par son nom. |
| `--strict` | Un avertissement donne aussi le code de sortie 3. |

```powershell
ntlike answer generate poste.ntlike.json D:\ISO\ubuntu.iso -o autoinstall.yaml
ntlike answer generate poste.ntlike.json --format preseed --no-secrets
ntlike answer generate poste.ntlike.json D:\ISO\ubuntu.iso -o reponses\
```

Un dossier reçoit un fichier par installation. Paquets ajoutés, scripts et réglages sont faits par `build`, pas par ce
fichier.

### `ntlike answer validate`

Contrôle un fichier de réponses, et ce qu'il demande à l'image si elle est donnée. Code de sortie 3 s'il est refusé.

| Option | Description |
|---|---|
| `--format <FORMAT>` | autoinstall, desktop, preseed, ubiquity, kickstart, autoyast, agama ou archinstall. Par défaut : reconnu au contenu. |
| `--json` | Sortie JSON : `format`, `valid` et `problems` (`error`, faux pour un avertissement, `line` et `message`). |

```powershell
ntlike answer validate autoinstall.yaml
ntlike answer validate preseed.cfg D:\ISO\debian.iso
```

## Image à jour

Une composition décrit une image à garder à jour : système, version, éditions, langues, mises à jour, preset et fichier produit. Une commande
la télécharge, la prépare, y met les mises à jour (`install.wim`, WinRE, `boot.wim`, programme d'installation), l'essaie si demandé, la
publie comme le preset le demande et la met à la place de la précédente.

- L'image vient de Microsoft ou de la distribution, les mises à jour du catalogue Microsoft Update ou des dépôts de l'image.
- Une langue sans support publié est ajoutée au support d'une autre langue.
- L'image précédente reste en place, sur le disque comme sur le serveur, tant que la nouvelle n'a pas été contrôlée, essayée et publiée.
- Coupée, la commande reprend où elle s'est arrêtée : relancez-la. Si Microsoft a publié entre-temps, elle recommence.
- Les compositions sont dans le dossier `Compositions` de l'espace de travail ; l'application les montre dans « Télécharger », « Image à jour ».

### `ntlike compose build`

`ntlike compose <nom>` est la même commande. Les options d'une nouvelle composition la créent, celles d'une composition gardée la changent ;
les autres choix restent.

| Option | Description |
|---|---|
| `-a`, `--all` | Toutes les compositions de l'espace de travail, l'une après l'autre. |
| `--architecture <ARCHITECTURE>` | `x64` (par défaut), `arm64` ou `x86`. |
| `--edition <EDITION>` | Édition (`Professional`, `Core`…) ou index ; répétable. Linux : partie du nom du fichier (`live-server`). `none` : toutes. |
| `--evaluation` | Support d'évaluation de Microsoft. |
| `--format <FORMAT>` | `iso` (par défaut), `folder` ou `wim`. |
| `--if-newer` | Ne fait rien si l'image gardée est à jour (code 0) ; sans confirmation, pour une tâche planifiée. |
| `--language <LANGUE>` | Langue, celle de l'installation d'abord ; répétable. Par défaut : `fr-FR` ; avec `--source`, celles de l'image. |
| `--log <FICHIER>` | Journal. Par défaut : `Logs\ntlike-<date>.log` dans l'espace de travail. |
| `-o`, `--output <CHEMIN>` | Fichier ou dossier produit ; `{output}` et `{workspace}` acceptés, « \ » à la fin : dossier où le ranger. Par défaut, ou `none` : `Output` de l'espace de travail. |
| `-p`, `--preset <FICHIER>` | Preset appliqué à l'image, publication comprise. `none` : aucun. |
| `--release <VERSION>` | Version (`25H2`, `24.04`). Par défaut, ou `none` : la plus récente à chaque mise à jour. |
| `--restart` | Recommence une construction arrêtée au lieu de la reprendre. |
| `-s`, `--source <IMAGE>` | ISO, dossier ou fichier `.wim`, `.esd` ou `.swm` du disque, à la place d'un téléchargement. `none` : télécharger. |
| `--system <SYSTEME>` | `windows11` (par défaut), `windows10`, `server`, ou une distribution (`ubuntu`, `debian`…). |
| `--trial <CHOIX>` | Essai avant publication : `required`, `whenPossible` ou `none` (par défaut). |
| `--updates <CHOIX>` | `latest` (par défaut), `none`, ou un build ou numéro KB à atteindre (`26100.4349`, `KB5060842`). |
| `--verbose` | Affiche les actions et la sortie des programmes. |
| `--what-if` | Montre ce qui serait fait, sans rien télécharger ni construire. |
| `--without-trial` | Publie sans l'essai demandé. |
| `-w`, `--workspace <DOSSIER>` | Espace de travail. Par défaut : `C:\NTLike`, ou `~/NTLike` sous Linux. |
| `-y`, `--yes` | Sans confirmation. |
| `--json` | Sortie JSON. |

```powershell
ntlike compose build --system windows11 --edition Professional --language fr-FR
ntlike compose "Windows 11 Pro fr-FR" --if-newer
ntlike compose Bureautique --preset poste.ntlike.json --trial required
ntlike compose Serveur --system ubuntu --release 24.04 --edition live-server --yes
```

`--if-newer` compare ce que contient l'image gardée à ce qui est publié, jamais une date. Une source injoignable donne le code 8, pas « à jour ».
Un emplacement changé est une raison de construire : `--if-newer` y refait l'image.
Avec `--format wim`, l'image n'est pas découpée, même si le preset le demande (`output.splitImage`).
L'échec d'une étape facultative ne refuse pas l'image : `compose show` le garde en avertissement.
Une définition illisible (fichier modifié à la main) est listée « Illisible » ; `--all` construit les autres, puis finit par le code 3.
`compose set` ne la remplace pas ; corrigez le fichier, ou oubliez-la avec `compose delete`.
Une image seule (`.wim`, `.esd`, `.swm`) ne donne que `--format wim` ; son fichier n'est jamais modifié.
Avec `--trial required`, une image mal essayée ne remplace ni ne publie rien ; un essai « à regarder » la publie, avec un avertissement ; sans machine virtuelle sur l'ordinateur, la commande est refusée
avant tout téléchargement. Chaque nuit :

```powershell
$action = New-ScheduledTaskAction -Execute (Get-Command ntlike).Source -Argument 'compose build --all --if-newer'
$trigger = New-ScheduledTaskTrigger -Daily -At 21:00
Register-ScheduledTask -TaskName NTLike -Action $action -Trigger $trigger -User SYSTEM -RunLevel Highest
```

Un secret chiffré du preset ne se lit qu'avec le compte qui l'a chiffré : planifiez la tâche avec ce compte, ou donnez le secret par
[variable d'environnement](#variables-denvironnement). Un secret à saisir n'a personne pour le taper.

JSON : `name`, `state` (`built`, `nothingToDo`, `planned`, `refused`, `unreachable`, `failed`, `cancelled`, `busy`), `error`, `detail`, `needed`,
`reasons`, `items`, `downloadBytes`, `diskBytes`, `durationSeconds`, `image`, `version`, `report` et `issues` ; une liste avec `--all`.

| Code | Gravité | Signification |
|---|---|---|
| `NTL-CMP-001` | Erreur | Nom de composition absent ou non valable. |
| `NTL-CMP-002` | Erreur | Système ou version inconnus. |
| `NTL-CMP-003` | Erreur | Édition absente du support. |
| `NTL-CMP-004` | Erreur | Langue non valable. |
| `NTL-CMP-005` | Erreur | Build ou numéro KB illisible. |
| `NTL-CMP-006` | Erreur | Aucun support publié ne répond à la demande, ou le catalogue Microsoft Update n'a pas la mise à jour choisie. |
| `NTL-CMP-007` | Erreur | Catalogue ou dépôt injoignable : impossible de dire s'il y a du nouveau. |
| `NTL-CMP-008` | Erreur | Preset absent, illisible ou d'un autre système. |
| `NTL-CMP-009` | Erreur | Image de départ absente ou illisible. |
| `NTL-CMP-010` | Erreur | Cet ordinateur ne peut pas construire l'image. |
| `NTL-CMP-011` | Erreur | L'essai obligatoire ne peut pas se faire sur cet ordinateur. |
| `NTL-CMP-012` | Erreur, Information | Emplacement du résultat inutilisable, dossier qui contient d'autres fichiers, résultat qui remplacerait l'image de départ, dossier ou ISO demandé d'une image seule ; l'image précédente reste à son ancienne place. |
| `NTL-CMP-101` | Avertissement | Langue non publiée, ajoutée au support d'une autre langue. |
| `NTL-CMP-102` | Avertissement | L'image gardée, ou un de ses dépôts, n'a pas été relue : ce qu'elle avait à sa construction compte. |
| `NTL-CMP-103` | Avertissement | L'image sera publiée sans essai. |
| `NTL-CMP-104` | Avertissement | Place libre insuffisante. |
| `NTL-CMP-105` | Information | Les étapes d'une image Linux seront connues une fois l'image téléchargée. |
| `NTL-CMP-107` | Information, Avertissement | Le preset fige un build (`updates.online.build`) : il vaut pour une composition aux dernières mises à jour ; celle qui choisit garde son choix. Avertissement aussi quand l'image gardée est au-delà de ce build : elle y sera ramenée. |
| `NTL-CMP-106` | Avertissement | Une autre composition écrit au même emplacement : chacune remplace l'image de l'autre et la refait à son tour. |

### `ntlike compose set`

Garde une composition ou change ses choix, sans construire. Sans nom, il est tiré des choix.

| Option | Description |
|---|---|
| `--architecture <ARCHITECTURE>` | `x64` (par défaut), `arm64` ou `x86`. |
| `--edition <EDITION>` | Édition ou index ; répétable. Linux : partie du nom du fichier. `none` : toutes. |
| `--evaluation` | Support d'évaluation de Microsoft. |
| `--format <FORMAT>` | `iso` (par défaut), `folder` ou `wim`. |
| `--language <LANGUE>` | Langue, celle de l'installation d'abord ; répétable. Par défaut : `fr-FR` ; avec `--source`, celles de l'image. |
| `-o`, `--output <CHEMIN>` | Fichier ou dossier produit. Par défaut, ou `none` : `Output` de l'espace de travail. |
| `-p`, `--preset <FICHIER>` | Preset appliqué à l'image, publication comprise. `none` : aucun. |
| `--release <VERSION>` | Version. Par défaut, ou `none` : la plus récente à chaque mise à jour. |
| `-s`, `--source <IMAGE>` | ISO, dossier ou fichier `.wim`, `.esd` ou `.swm` du disque, à la place d'un téléchargement. `none` : télécharger. |
| `--system <SYSTEME>` | `windows11` (par défaut), `windows10`, `server`, ou une distribution. |
| `--trial <CHOIX>` | Essai avant publication : `required`, `whenPossible` ou `none` (par défaut). |
| `--updates <CHOIX>` | `latest` (par défaut), `none`, ou un build ou numéro KB à atteindre. |
| `-w`, `--workspace <DOSSIER>` | Espace de travail. Par défaut : `C:\NTLike`, ou `~/NTLike` sous Linux. |
| `--json` | Sortie JSON. |

```powershell
ntlike compose set Serveur --system ubuntu --release 24.04 --edition live-server
ntlike compose set Bureautique --updates 26100.4349
```

### `ntlike compose list`

| Option | Description |
|---|---|
| `-w`, `--workspace <DOSSIER>` | Espace de travail. Par défaut : `C:\NTLike`, ou `~/NTLike` sous Linux. |
| `--json` | Sortie JSON. |

```powershell
ntlike compose list
```

JSON, par composition : `name`, `system`, `definition`, `image`, `version`, `built`, `build`, `updates`, `trial` (`right`, `review`, `failed`,
`skipped`), `checked` (dernière recherche), `error` (dernier échec) et `warnings` (échecs d'étapes facultatives de l'image gardée).

### `ntlike compose show`

| Option | Description |
|---|---|
| `-w`, `--workspace <DOSSIER>` | Espace de travail. Par défaut : `C:\NTLike`, ou `~/NTLike` sous Linux. |
| `--json` | Sortie JSON : les propriétés de `compose list`. |

```powershell
ntlike compose show Bureautique
```

### `ntlike compose check`

Dit ce qui a été publié depuis l'image gardée, ce qu'il faut télécharger, la place et la durée. Rien n'est téléchargé ni construit.

| Option | Description |
|---|---|
| `-w`, `--workspace <DOSSIER>` | Espace de travail. Par défaut : `C:\NTLike`, ou `~/NTLike` sous Linux. |
| `--json` | Sortie JSON : les propriétés de `compose build`. |

```powershell
ntlike compose check Bureautique
```

### `ntlike compose delete`

Oublie une composition ; son image reste.

| Option | Description |
|---|---|
| `-w`, `--workspace <DOSSIER>` | Espace de travail. Par défaut : `C:\NTLike`, ou `~/NTLike` sous Linux. |
| `-y`, `--yes` | Sans confirmation. |

```powershell
ntlike compose delete Bureautique
```

## Téléchargement

Images de Windows et de Linux, depuis les serveurs de Microsoft et des distributions. Les listes sont gardées un jour, un mois pour les anciennes
versions de Linux ; `--refresh` les relit.

### `ntlike download list`

La famille est `windows10`, `windows11`, `server` ou une distribution : `ubuntu`, `kubuntu`, `debian`, `fedora`… `--families` les affiche
toutes. Par défaut : Windows. Sans `--release`, une distribution montre sa dernière version maintenue longtemps, sinon la plus récente.

| Option | Description |
|---|---|
| `--architecture <ARCHITECTURE>` | x64, arm64 ou x86 ; pour Linux, aussi riscv64, ppc64el, s390x… |
| `--catalog <ADRESSE>` | Ajoute un catalogue de Microsoft (products.xml ou .cab ; adresse https ou fichier). |
| `--edition <EDITION>` | Famille (consumer, business, enterprise, ltsc, iotLtsc, server…) ou édition (serveur, bureau, cloud…). |
| `--evaluation` | Versions d'évaluation seulement. |
| `--families` | Noms des familles Windows et des distributions Linux. |
| `--language <LANGUE>` | Langue (fr-FR). |
| `--refresh` | Relit les listes chez l'éditeur. |
| `--release <VERSION>` | Version (25H2, 2022, 24.04, noble…). |
| `--versions` | Noms des versions, anciennes comprises. |
| `--json` | Sortie JSON. |

`--language`, `--catalog` et `--evaluation` ne concernent que Windows.

```powershell
ntlike download list
ntlike download list --families
ntlike download list windows11 --language fr-FR --architecture x64
ntlike download list windows10 --versions
ntlike download list windows10 --release 1809 --language fr-FR
ntlike download list server --release 2025 --evaluation --json
ntlike download list ubuntu --versions
ntlike download list ubuntu --release 24.04 --edition serveur
```

Pour Windows :

| Propriété JSON | Contenu |
|---|---|
| `id`, `name`, `version`, `build`, `language`, `architecture` | Identifiant (pour `download get`) et image. |
| `editionFamily` | `consumer`, `business`, `enterprise`, `ltsc`, `iotLtsc`, `china`, `server`, `hyperV` ou `other`. |
| `edition`, `editions` | Édition principale et éditions du fichier. |
| `evaluationDays` | Durée de la version d'évaluation. |
| `format`, `size` | `esd` ou `iso` ; taille en octets. |
| `sha256`, `sha1` | Empreintes publiées. |
| `address`, `pageAddress` | Adresse du fichier ; page officielle, sinon. |
| `encrypted` | Fichier chiffré par Microsoft : non téléchargeable. |

Pour une distribution :

| Propriété JSON | Contenu |
|---|---|
| `id`, `name`, `version`, `architecture`, `edition` | Identifiant (pour `download get`) et image. |
| `fileName`, `size`, `date`, `endOfSupport` | Fichier ; taille en octets, arrondie si l'éditeur l'arrondit ; date du fichier ; fin de maintenance. |
| `checksum`, `checksumAddress` | Empreinte publiée (SHA-256, SHA-512, SHA-1 ou MD5) ; adresse où elle se lit. |
| `address`, `pageAddress` | Adresse du fichier ; page officielle. |

Avec `--families` :

| Propriété JSON | Contenu |
|---|---|
| `id`, `name` | Nom à donner à la commande ; nom affiché. |
| `linux` | Distribution Linux. |
| `listed` | L'éditeur publie une liste ; sinon, seule sa page est donnée. |
| `pageAddress` | Page officielle. |

Avec `--versions`, pour Windows :

| Propriété JSON | Contenu |
|---|---|
| `family`, `version` | `windows10`, `windows11` ou `server` ; nom de la version. |
| `available` | Des fichiers sont publiés. |
| `pageAddress` | Page officielle, sinon. |

Avec `--versions`, pour une distribution :

| Propriété JSON | Contenu |
|---|---|
| `family`, `version`, `name`, `codename` | Distribution ; version, nom affiché, nom de code. |
| `date`, `endOfSupport` | Sortie ; fin de maintenance. |
| `longTerm` | Version maintenue longtemps (LTS). |

### `ntlike download get`

Télécharge une image, contrôle son empreinte et prépare le support d'installation (Windows, administrateur pour un `.esd`).
Un téléchargement interrompu reprend. Le code 0 signifie : fichier complet et vérifié. Sortie redirigée : une ligne par 5 %.

L'identifiant est celui de `download list`, ou une partie : `windows11-consumer`, `windows11-25h2-business`, `server-2025`. Entre
plusieurs images, x64 passe d'abord, puis la version et le build les plus récents ; s'il en reste plusieurs, la commande les
affiche (code 2).

Pour Linux, l'identifiant s'écrit `distribution/version/fichier`. Le dernier morceau peut être une partie du nom, l'édition ou
l'architecture (`ubuntu/24.04/serveur-arm64`) ; sans lui, la commande prend l'image de bureau amd64 la plus récente, sinon la première de
la liste. Le nom de code vaut la version : `ubuntu/noble`.

| Option | Description |
|---|---|
| `--force` | Télécharge à nouveau une image déjà présente. |
| `--language <LANGUE>` | Langue (fr-FR). |
| `--no-prepare` | Garde le fichier .esd, sans préparer le support d'installation. |
| `-o`, `--output <CHEMIN>` | Dossier ou fichier. Par défaut : `C:\NTLike\Images` ; hors Windows, dossier courant. |
| `-y`, `--yes` | Sans confirmation. |
| `--json` | Sortie JSON. |

```powershell
ntlike download get windows11-consumer --language fr-FR
ntlike download get windows11-enterprise --language fr-FR -o D:\ISO\Win11.iso
ntlike download get server-2025 --language en-US --yes --json
ntlike download get ubuntu/24.04/serveur
ntlike download get ubuntu/24.04/ubuntu-24.04-server-cloudimg-amd64.img -o D:\Images
```

| Propriété JSON | Contenu |
|---|---|
| `path` | Fichier ou dossier obtenu. |
| `state` | `ready`, `toPrepare` (`.esd` à préparer sous Windows) ou `incomplete`. |
| `size`, `sha256` | Taille et empreinte. |
| `verified` | Une empreinte publiée a été contrôlée. |

### `ntlike download url`

Télécharge une image Windows ou Linux à partir d'une adresse, par exemple celle que donne la page officielle.

| Option | Description |
|---|---|
| `--allow-http` | Accepte une adresse http sans empreinte. |
| `--force` | Télécharge à nouveau une image déjà présente. |
| `--no-prepare` | Garde le fichier .esd, sans préparer le support d'installation. |
| `-o`, `--output <CHEMIN>` | Dossier ou fichier. Par défaut : `C:\NTLike\Images` ; hors Windows, dossier courant. |
| `--sha256 <EMPREINTE>` | Empreinte attendue ; SHA-512, SHA-1 et MD5 aussi, d'après leur longueur. |
| `-y`, `--yes` | Sans confirmation. |
| `--json` | Sortie JSON. |

```powershell
ntlike download url https://serveur.exemple.local/Win11.iso -o D:\ISO\Win11.iso
```

### `ntlike download page`

Affiche l'adresse de la page officielle d'une image (identifiant ou partie, comme `download get`), d'une famille ou d'une distribution.

```powershell
ntlike download page windows11
ntlike download page windows11-enterprise
ntlike download page rhel
```

### `ntlike software download`

Récupère, sans construire l'image, les logiciels du preset (`postSetup.software` ou `linux.software.items`) dont l'option `embed` est
activée. Un script exporté pour Windows lance cette commande. Un contenu sans version ni empreinte est récupéré une fois par jour.

[Options communes](#preset-source-et-espace-de-travail), et :

| Option | Description |
|---|---|
| `--item <NUMÉRO>` | Position du logiciel dans le preset, à partir de 1. Par défaut : tous. |
| `-d`, `--dir <DOSSIER>` | Dossier des fichiers ; sans `--item`, un sous-dossier par logiciel. Par défaut : `Software` de l'espace de travail. |
| `--architecture <ARCHITECTURE>` | Architecture de l'image : `x64`, `arm64` ou `x86`. Par défaut : celle de la source, sinon `x64`. |
| `--what-if` | Simule : aucune action n'est exécutée. |
| `-y`, `--yes` | Sans confirmation. |

```powershell
ntlike software download poste.ntlike.json --yes
ntlike software download poste.ntlike.json --item 2 --dir D:\Logiciels\7-Zip
```

## FOG

Les [options de connexion](#connexion-au-serveur-fog) sont communes. Un hôte se désigne par son nom, une adresse MAC ou son
numéro ; une image, un groupe ou un snapin, par son nom ou son numéro.

### `ntlike fog test`

Teste l'adresse, le certificat et le jeton.

```powershell
ntlike fog test poste.ntlike.json
ntlike fog test --server https://fog.exemple.local/fog --token-env FOG_JETON
```

| Propriété JSON | Contenu |
|---|---|
| `server`, `apiUrl`, `version` | Serveur, API et version de FOG. |
| `encrypted`, `certificate` | HTTPS ; vérification du certificat : `none`, `system`, `pinned` ou `ignored`. |
| `authentication`, `authenticated` | Mode (`none`, `bearer`, `oAuth`, `legacyTokens`) ; jeton accepté. |
| `smbiosIdentity` | Conduite derrière un dock partagé (`FOG_HOST_IDENTIFY_SMBIOS`) : `off`, `log`, `enforce` ou `register` ; absente si le compte ne lit pas les réglages. |
| `identity` | Identité annoncée par le serveur. |

### `ntlike fog status`

Affiche la version, les services et le stockage. La place libre demande le compte web du preset (`deployment.fog.publish`).

```powershell
ntlike fog status poste.ntlike.json
ntlike fog status poste.ntlike.json --json
```

| Propriété JSON | Contenu |
|---|---|
| `server`, `version` | Serveur et version de FOG. |
| `services` | `setting`, `label`, `enabled`. |
| `nodes` | Nœuds de stockage : `id`, `name`, `path`, `online`, `freeBytes`, `totalBytes`. |
| `caFingerprint`, `caExpiresAt` | Autorité de certification publiée. |

### `ntlike fog publish`

Publie le [preset](presets.md#fog) et le résultat de sa construction : image, snapins, groupes, domaine, WinPE, menu,
inscription. Une ligne par élément, avec les avertissements du preset qui le concernent ; code 7 si l'un d'eux échoue, 3 si le jeton manque,
8 si le serveur ne répond pas ou le refuse. Une inscription impossible arrête tout avant la première écriture.

| Option | Description |
|---|---|
| `-o`, `--output <DOSSIER>` | Dossier produit par une construction. Par défaut : Output de l'espace de travail. |
| `--what-if` | Compare le preset et le serveur, sans rien écrire. |
| `-w`, `--workspace <DOSSIER>` | Espace de travail. Par défaut : `C:\NTLike`, ou `~/NTLike` pour une image Linux construite sous Linux. |
| `-y`, `--yes` | Sans confirmation. |

```powershell
ntlike fog publish poste.ntlike.json --what-if
ntlike fog publish poste.ntlike.json --server https://fog.contoso.local/fog --token-env FOG_TOKEN --yes
```

| Propriété JSON | Contenu |
|---|---|
| `preview`, `hasChanges`, `hasFailures` | Simulation ; changements ; échecs. |
| `items` | Éléments, avec les propriétés ci-dessous. |
| `items[].kind` | `image`, `snapin`, `group`, `activeDirectory`, `winPE`, `menuEntry`, `registration`, `plugin` ou `menuSettings`. |
| `items[].name`, `id` | Nom et numéro FOG. |
| `items[].outcome` | `unchanged`, `created`, `updated`, `skipped` ou `failed`. |
| `items[].changes`, `notes`, `warnings`, `error` | Champs changés, remarques, avertissements, erreur. |

### `ntlike fog capture`

Capture par FOG l'image déjà construite : disque virtuel, machine Hyper-V, tâche de capture et attente. Windows,
administrateur, Hyper-V. Relancée, la commande reprend avec la machine déjà prête. Avec la méthode directe (`fog.capture.method`, celle de
Linux), l'image faite par la construction est envoyée par SSH puis déclarée au serveur, depuis tout système ; celle de Windows est d'abord
faite, si elle manque, à partir du disque virtuel. Avec les
[options communes](#preset-source-et-espace-de-travail) et, pour l'image directe de Windows, le
[choix du système Linux](#choix-du-système-linux) :

| Option | Description |
|---|---|
| `--recreate` | Refait le disque et la machine virtuelle, ou l'image directe de Windows, même s'ils sont prêts. |
| `--no-send` | Méthode directe, Windows : fait l'image sans l'envoyer. |
| `--host-key <EMPREINTE>` | Empreinte acceptée de la clé SSH du serveur (SHA256:…) ; remplace celle du preset. |
| `--what-if` | Simule : aucune action n'est exécutée. |
| `-y`, `--yes` | Sans confirmation. |

```powershell
ntlike fog capture poste.ntlike.json --what-if
ntlike fog capture poste.ntlike.json --yes
```

### `ntlike fog hostname`

Installe par SSH, dans les scripts de FOS du serveur, celui qui donne au poste le nom de son hôte FOG. Avec un preset Linux, il
l'écrit dans chaque système Linux déployé (FOS ne le fait que pour Windows). Avec un preset Windows, il dépose le nom et l'adresse
principale de l'hôte dans `C:\Windows\Setup\ntlike-fog-host.txt`, lus par le modèle de nom et par la jonction. Une fois suffit pour
toutes les images. Avec les
[options communes](#preset-source-et-espace-de-travail) :

| Option | Description |
|---|---|
| `--host-key <EMPREINTE>` | Empreinte acceptée de la clé SSH du serveur (SHA256:…) ; remplace celle du preset. |
| `--what-if` | Simule : aucune action n'est exécutée. |
| `-y`, `--yes` | Sans confirmation. |

```powershell
ntlike fog hostname postes-linux.ntlike.json --yes
```

### `ntlike fog drivers`

Envoie par SSH les [pilotes par modèle](presets.md#fog) au serveur. Au premier contact, l'empreinte du serveur est affichée
et doit être acceptée. Avec les [options communes](#preset-source-et-espace-de-travail) :

| Option | Description |
|---|---|
| `--host-key <EMPREINTE>` | Empreinte acceptée de la clé SSH du serveur (SHA256:…) ; remplace celle du preset. |
| `--what-if` | Simule : aucune action n'est exécutée. |
| `-y`, `--yes` | Sans confirmation. |

```powershell
ntlike fog drivers poste.ntlike.json --what-if
ntlike fog drivers poste.ntlike.json --host-key SHA256:AbCdEf0123456789AbCdEf0123456789AbCdEf01234 --yes
```

### `ntlike fog models`

Compare les modèles de l'inventaire de FOG aux [pilotes par modèle](presets.md#fog) du preset : sans dossier, dossier vide, incomplet ou
complet d'après le matériel importé. Code de sortie 10 si un modèle du parc n'a pas de pilotes ou s'il en manque. Avec les
[options de connexion](#connexion-au-serveur-fog) :

| Option | Description |
|---|---|
| `--hardware <CHEMIN>` | Liste de matériel ou dossier de listes ; répétable, en plus de celles du preset. |
| `--mounted <DOSSIER>` | Image montée que FOG déploie : ses pilotes comptent. |
| `-w`, `--workspace <DOSSIER>` | Espace de travail où sont les packs téléchargés. |

`--json` : `model`, `state` (`noEntry`, `folderMissing`, `folderEmpty`, `notChecked`, `incomplete`, `complete`), `text`, `hosts`, `folders` et
`missing` (identifiants sans pilote).

```powershell
ntlike fog models poste.ntlike.json
ntlike fog models poste.ntlike.json --hardware D:\Materiel --json
```

### `ntlike fog ssh-key`

Affiche l'empreinte de la clé SSH d'un serveur, à comparer avec celle du serveur puis à donner à `--host-key`.

```powershell
ntlike fog ssh-key fog.exemple.local
```

### `ntlike fog images`

| Option | Description |
|---|---|
| `--search <TEXTE>` | Nom, description ou dossier qui contient ce texte. |

```powershell
ntlike fog images poste.ntlike.json
ntlike fog images --server https://fog.exemple.local/fog --token-env FOG_JETON --json
```

JSON : `id`, `name`, `description`, `path`, `osId`, `os`, `imageTypeId`, `partitionTypeId`, `format`, `enabled` et
`protected`.

### `ntlike fog groups`

```powershell
ntlike fog groups poste.ntlike.json
```

JSON : `id`, `name`, `description`, `hosts` (nombre d'hôtes) et `kernelArgs`.

### `ntlike fog snapins`

```powershell
ntlike fog snapins poste.ntlike.json
```

JSON : `id`, `name`, `description`, `file`, `args`, `runWith` et `enabled`.

### `ntlike fog hosts list`

Liste les hôtes ; `list` peut être omis.

| Option | Description |
|---|---|
| `--mac <ADRESSE>` | Hôte qui porte cette adresse MAC. |
| `--search <TEXTE>` | Nom, numéro ou partie d'adresse MAC. |

```powershell
ntlike fog hosts list poste.ntlike.json --search PC-
ntlike fog hosts list poste.ntlike.json --mac AA-BB-CC-DD-EE-FF --json
```

JSON : `id`, `name`, `description`, `primaryMac`, `macs`, `ip`, `imageId`, `image` et `pending` (en attente d'approbation).

### `ntlike fog hosts import`

Enregistre les hôtes d'un CSV (séparateur, encodage et colonnes reconnus), y compris celui qu'exporte FOG : tous ses réglages d'hôte sont repris, et
un avertissement nomme les colonnes et les objets qui ne le sont pas. Code 3 si une ligne est invalide : les autres sont enregistrées.

| Option | Description |
|---|---|
| `--column <CHAMP=COLONNE>` | Titre ou rang de la colonne d'un champ (nom, mac, description, image, groupes, snapins, domaine, ou, disque) ; répétable. |
| `--group <GROUPE>` | Groupe ajouté à tous les hôtes, créé s'il manque ; répétable. |
| `--ignore-mac <ADRESSE>` | Adresse d'un dock, ou préfixe de constructeur, que FOG ignore ; répétable. Par défaut : ceux du preset. |
| `--image <IMAGE>` | Image des lignes qui n'en nomment pas (nom ou numéro). |
| `--mac-prefix <PRÉFIXE>` | Impose un nom composé de 1 à 3 lettres, chiffres ou tirets, puis des 12 chiffres hexadécimaux de la première MAC. |
| `--update` | Met à jour les hôtes déjà enregistrés. Une ligne sans nom garde celui de l'hôte. |
| `--what-if` | Contrôle les lignes, sans rien écrire. |
| `-y`, `--yes` | Sans confirmation. |

```powershell
ntlike fog hosts import postes.csv --preset poste.ntlike.json --what-if
ntlike fog hosts import inventaire.csv --preset poste.ntlike.json --mac-prefix UC --what-if
ntlike fog hosts import postes.csv --preset poste.ntlike.json --group "Salle 12" --update --yes
ntlike fog hosts import postes.csv --preset poste.ntlike.json --column "nom=Poste" --column mac=2 --yes
```

La colonne `disque` prend `seul`, `plus petit`, `plus grand`, `/dev/…` ou un numéro de série (plusieurs : séparés par une virgule). Sans valeur, la
règle `deployment.fog.publish.targetDisk` du preset s'applique, sauf à un hôte qui a déjà son disque principal.

Avec `--mac-prefix UC`, la MAC `A4:BB:CC:01:02:03` donne `UCA4BBCC010203`. Le préfixe contient au moins une lettre et ne commence pas par un tiret.
Quand la ligne a plusieurs adresses, la première donne le nom et devient la principale ; les autres sont des adresses supplémentaires.
Avec `--update`, l'hôte dont c'est l'adresse principale est renommé si le nouveau nom est libre ; sans `--update`, il reste tel quel.
Le nom du CSV, s’il est renseigné, doit correspondre. Sont refusés, même avec `--update` : une MAC partagée entre plusieurs lignes, un nom pris par
un autre hôte, une première adresse secondaire, ignorée ou en attente d'approbation. Les autres lignes restent importables.

Une adresse ignorée passe après les autres sur sa ligne et ne donne pas de nom ; l'hôte la garde, mais FOG ne s'en sert plus ni pour
l'imagerie ni pour l'agent. Déjà donnée à un autre hôte, elle est laissée de côté.

JSON : `line`, `action` (`create`, `update`, `skip`, `invalid`), `name`, `macs`, `image`, `groups`, `id`, `existingName` (nom actuel, s'il diffère),
`disk` (disque choisi pour l'hôte) et `problem`.

### `ntlike fog hosts sync`

Compare chaque hôte des groupes du preset (publication et inscription) à ce qu'il demande : image, domaine, unité, compte de jonction,
nom imposé, adresses de docks à ignorer. Montre les écarts, puis écrit seulement ce qui diffère et relit chaque hôte. Convient à une
tâche planifiée avec `--yes` : code 0 si tout est conforme ou corrigé, 7 si un hôte a échoué ou si un groupe manque sur le serveur (il est nommé, les
autres sont traités), 8 si le serveur ou tous les groupes manquent.

| Option | Description |
|---|---|
| `--password` | Envoie le mot de passe de jonction à tous les hôtes, même conformes. |
| `--rename` | Renomme aussi les hôtes d'après leur adresse principale et le modèle de nom. |
| `--what-if` | Montre les écarts, sans rien écrire. |
| `-y`, `--yes` | Sans confirmation. |

```powershell
ntlike fog hosts sync poste.ntlike.json --what-if
ntlike fog hosts sync poste.ntlike.json --rename --yes --json
```

Le domaine n'est donné que si le client FOG fait la jonction, et sous le nom voulu : un hôte pas encore joint attend son nom si FOG le
nomme d'après son adresse ou, avec `computerNameFallback: none`, autrement que le modèle. L'application forcée suit l'extension
d'inscription ; sans elle, chaque hôte garde la sienne. Pour le domaine, ce que le preset laisse vide (unité, compte) vient des réglages de FOG.
FOG ne dit pas quel mot de passe il garde : il est envoyé avec un domaine nouveau, ou à tous avec `--password`. Avec `--rename`, deux
hôtes ne reçoivent jamais le même nom ; celui dont l'adresse manque ou est ignorée garde le sien. L'image d'un hôte dont une tâche est
en cours n'est pas changée.

JSON : `id`, `name`, `state` (`unchanged`, `toUpdate`, `updated`, `failed`), `changes` (`label`, `before`, `after`) et `notes`.

### `ntlike fog hosts create`

| Option | Description |
|---|---|
| `--description <TEXTE>` | Description. |
| `--domain <DOMAINE>` | Domaine que le client FOG fait rejoindre. |
| `--domain-password-env <VARIABLE>` | Variable d'environnement du mot de passe de jonction. |
| `--domain-user <COMPTE>` | Compte de jonction. |
| `--enforce` | Impose le nom et la jonction même si une session est ouverte. |
| `--group <GROUPE>` | Groupe à rejoindre, créé s'il manque ; répétable. |
| `--image <IMAGE>` | Image (nom ou numéro). |
| `--mac <ADRESSE>` | Adresse MAC ; répétable. |
| `--ou <DN>` | Unité d'organisation. |
| `--product-key-env <VARIABLE>` | Variable d'environnement de la clé de produit. |
| `--snapin <SNAPIN>` | Snapin à associer (nom ou numéro) ; répétable. |

```powershell
ntlike fog hosts create PC-001 --mac AA-BB-CC-DD-EE-FF --image Win11 --group "Salle 12" --preset poste.ntlike.json
ntlike fog hosts create PC-002 --mac AA-BB-CC-DD-EE-00 --domain exemple.local --domain-user jonction --domain-password-env JONCTION --preset poste.ntlike.json
```

JSON : comme [`fog hosts list`](#ntlike-fog-hosts-list).

### `ntlike fog hosts edit`

| Option | Description |
|---|---|
| `--description <TEXTE>` | Description. |
| `--domain <DOMAINE>` | Domaine que le client FOG fait rejoindre. |
| `--domain-password-env <VARIABLE>` | Variable d'environnement du mot de passe de jonction. |
| `--domain-user <COMPTE>` | Compte de jonction. |
| `--enforce` | Impose le nom et la jonction même si une session est ouverte. |
| `--group <GROUPE>` | Groupe à rejoindre, créé s'il manque ; répétable. |
| `--ignore-mac <ADRESSE>` | Adresse d'un dock, ou préfixe, que FOG ignore pour l'imagerie et l'agent ; répétable. |
| `--image <IMAGE>` | Image (nom ou numéro). |
| `--mac <ADRESSE>` | Adresse MAC ; répétable. |
| `-n`, `--name <NOM>` | Nouveau nom. |
| `--no-domain` | Arrête la jonction au domaine par le client FOG. |
| `--ou <DN>` | Unité d'organisation. |
| `--product-key-env <VARIABLE>` | Variable d'environnement de la clé de produit. |
| `--remove-group <GROUPE>` | Groupe à quitter ; répétable. |
| `--remove-snapin <SNAPIN>` | Snapin à dissocier ; répétable. |
| `--snapin <SNAPIN>` | Snapin à associer (nom ou numéro) ; répétable. |

```powershell
ntlike fog hosts edit PC-001 --image Win11 --group "Salle 12" --preset poste.ntlike.json
ntlike fog hosts edit PC-001 --name PC-100 --no-domain --preset poste.ntlike.json
ntlike fog hosts edit PC-001 --ignore-mac 00-50-B6 --preset poste.ntlike.json
```

### `ntlike fog hosts delete`

| Option | Description |
|---|---|
| `-y`, `--yes` | Sans confirmation. |

```powershell
ntlike fog hosts delete PC-001 --preset poste.ntlike.json --yes
```

### `ntlike fog report list`

Ordinateurs déployés, d'après le rapport qu'ils ont rendu (`postSetup.report` du preset). Un ordinateur que FOG a déployé et qui
n'a rien rendu depuis est dans la liste. Avec un preset, ce qu'il demande est comparé à ce que l'ordinateur a reçu.

| Option | Description |
|---|---|
| `--folder <DOSSIER>` | Dossier partagé où les ordinateurs déposent leur rapport, au lieu de FOG. |
| `--only-preset` | Seulement les ordinateurs de ce preset. |
| `--problems` | Seulement les ordinateurs à vérifier, en échec ou sans rapport. |

```powershell
ntlike fog report list --preset poste.ntlike.json --problems
ntlike fog report list --folder \\serveur\rapports --json
```

Code de sortie 10 si un ordinateur n'est pas conforme, même quand il n'est pas montré.

JSON : `name`, `verdict` (`right`, `review`, `failed` ou `missing`), `reasons`, `model`, `serial`, `image`, `domain`, `deployed`,
`secureBoot`, `agentSeen`, `hostId`, `file` et `report` (le rapport complet : image, nom, domaine, client FOG, périphériques, logiciels, durées,
démarrage, disque, journal).

### `ntlike fog report show`

Rapport d'un ordinateur, désigné par son nom ou son numéro de série. Mêmes options que `list`, sans `--problems`.

| Option | Description |
|---|---|
| `--folder <DOSSIER>` | Dossier partagé où les ordinateurs déposent leur rapport, au lieu de FOG. |
| `--only-preset` | Seulement les ordinateurs de ce preset. |

```powershell
ntlike fog report show PC-001 --preset poste.ntlike.json
```

JSON : comme [`fog report list`](#ntlike-fog-report-list). Code de sortie 10 si l'ordinateur n'est pas conforme.

### `ntlike fog report export`

| Option | Description |
|---|---|
| `--computer <NOM>` | Seulement cet ordinateur, en détail (.html ou .json). |
| `--folder <DOSSIER>` | Dossier partagé où les ordinateurs déposent leur rapport, au lieu de FOG. |
| `--only-preset` | Seulement les ordinateurs de ce preset. |
| `--problems` | Seulement les ordinateurs à vérifier, en échec ou sans rapport. |

```powershell
ntlike fog report export ordinateurs.csv --preset poste.ntlike.json
ntlike fog report export PC-001.html --computer PC-001 --folder \\serveur\rapports
```

L'extension choisit la forme : `.csv` (point-virgule, pour Excel en français), `.html` (une page, sans fichier extérieur) ou
`.json`. JSON : `file` et `computers`.

### `ntlike fog report request`

Lance le snapin du rapport sur des ordinateurs, désignés par leur nom ou leur numéro de série ; par défaut, tous ceux qui sont à
vérifier, en échec ou sans rapport. Le client FOG le fait à son prochain passage.

| Option | Description |
|---|---|
| `--folder <DOSSIER>` | Refusé : la demande passe par FOG. |
| `--only-preset` | Seulement les ordinateurs de ce preset. |
| `--waiting` | Seulement les ordinateurs dont le dernier rapport attend encore une étape. |

```powershell
ntlike fog report request PC-001 --preset poste.ntlike.json
ntlike fog report request --waiting --preset poste.ntlike.json
```

JSON : `host` et `error`. Code de sortie 8 si FOG refuse une demande.

### `ntlike fog task list`

Liste les tâches actives.

```powershell
ntlike fog task list --preset poste.ntlike.json
```

| Propriété JSON | Contenu |
|---|---|
| `id`, `name` | Numéro et nom. |
| `state`, `stateId` | `queued`, `checkedIn`, `inProgress`, `complete`, `cancelled`, `failed` ou `unknown` ; numéro FOG. |
| `type`, `typeId` | `deploy`, `capture`, `multicast`, `snapins`, autre nom de [`fog task start`](#ntlike-fog-task-start) ou `other` ; numéro FOG. |
| `hostId`, `host`, `imageId`, `image` | Hôte et image. |
| `percent`, `timeElapsed`, `timeRemaining`, `dataCopied`, `dataTotal` | Avancement. |
| `createdAt`, `createdBy` | Création. |
| `outcome` | Résultat d'une attente : `completed`, `cancelled`, `failed`, `timedOut` ou `notFound`. |

### `ntlike fog task show`

```powershell
ntlike fog task show 45 --preset poste.ntlike.json
```

### `ntlike fog task capture`

Le disque de l'hôte **remplace** le contenu de son image au prochain démarrage réseau.

| Option | Description |
|---|---|
| `--at <DATE>` | Planifie la tâche (ex. "2026-12-24 22:00", heure de cet ordinateur). |
| `--cron <EXPRESSION>` | Répète la tâche (ex. "0 22 * * 1-5", heure du serveur). |
| `--image <IMAGE>` | Image à employer au lieu de celle de l'hôte (nom ou numéro) ; un hôte visé seul garde ensuite cette image. |
| `--interval <SECONDES>` | Délai entre deux interrogations du serveur. |
| `-n`, `--name <NOM>` | Nom de la tâche. |
| `--no-wol` | N'allume pas le poste par le réseau. |
| `--shutdown` | Éteint le poste à la fin. |
| `--timeout <MINUTES>` | Durée maximale de l'attente ; la tâche continue ensuite. |
| `--wait` | Attend la fin ; code de sortie 8 en cas d'échec ou d'annulation. |
| `-y`, `--yes` | Sans confirmation. |

```powershell
ntlike fog task capture PC-REFERENCE --preset poste.ntlike.json --wait
```

### `ntlike fog task deploy`

Le disque de l'hôte, ou de tous ceux du groupe, est **effacé** au prochain démarrage réseau.

| Option | Description |
|---|---|
| `--at <DATE>` | Planifie la tâche (ex. "2026-12-24 22:00", heure de cet ordinateur). |
| `--cron <EXPRESSION>` | Répète la tâche (ex. "0 22 * * 1-5", heure du serveur). |
| `--group <GROUPE>` | Vise tous les hôtes d'un groupe (nom ou numéro). |
| `--image <IMAGE>` | Image à employer au lieu de celle de l'hôte (nom ou numéro) ; un hôte visé seul garde ensuite cette image. |
| `--interval <SECONDES>` | Délai entre deux interrogations du serveur. |
| `-n`, `--name <NOM>` | Nom de la tâche. |
| `--no-snapins` | Sans les snapins. |
| `--no-wol` | N'allume pas le poste par le réseau. |
| `--replace` | Avec `--group` : remplace les tâches en attente (sinon ces hôtes sont ignorés). |
| `--shutdown` | Éteint le poste à la fin. |
| `--timeout <MINUTES>` | Durée maximale de l'attente ; la tâche continue ensuite. |
| `--wait` | Attend la fin ; code de sortie 8 en cas d'échec ou d'annulation. |
| `-y`, `--yes` | Sans confirmation. |

```powershell
ntlike fog task deploy PC-001 --preset poste.ntlike.json
ntlike fog task deploy --group "Salle 12" --at "2026-12-24 22:00" --preset poste.ntlike.json --yes
```

### `ntlike fog task start`

Lance une tâche de FOG, tout de suite, à une date (`--at`) ou périodiquement (`--cron`).

| Type | Tâche |
|---|---|
| `deploy` | Déploiement |
| `deploy-no-snapins` | Déploiement sans snapins |
| `deploy-debug` | Déploiement avec console |
| `capture` | Capture |
| `capture-debug` | Capture avec console |
| `multicast` | Déploiement multicast |
| `snapins` | Tous les snapins |
| `snapin` | Un snapin |
| `wake` | Réveil par le réseau |
| `inventory` | Inventaire matériel |
| `password-reset` | Réinitialisation d'un mot de passe |
| `wipe-fast` | Effacement rapide du disque |
| `wipe` | Effacement du disque |
| `wipe-full` | Effacement complet du disque |
| `debug` | Console de dépannage |
| `memtest` | Test de la mémoire |
| `testdisk` | Récupération de partitions (TestDisk) |
| `disk-surface` | Test de la surface du disque |
| `recover` | Récupération de fichiers |
| `disk-diagnostics` | Diagnostic du disque |
| `performance` | Test de performance |
| `secureboot-enroll` | Inscription de la clé Secure Boot |
| `secureboot-test` | Essai d'inscription de la clé Secure Boot |
| `secureboot-dbx` | Mise à jour de la liste de révocation Secure Boot |
| `firmware-inventory` | Inventaire des firmwares |
| `firmware-update` | Mise à jour des firmwares |
| `network-discovery` | Découverte du réseau |

Un numéro de type FOG est aussi accepté.

| Option | Description |
|---|---|
| `--account <COMPTE>` | Compte Windows dont le mot de passe est effacé (password-reset). |
| `--at <DATE>` | Planifie la tâche (ex. "2026-12-24 22:00", heure de cet ordinateur). |
| `--cron <EXPRESSION>` | Répète la tâche (ex. "0 22 * * 1-5", heure du serveur). |
| `--debug` | Ouvre une console sur le poste avant l'exécution. |
| `--group <GROUPE>` | Vise tous les hôtes d'un groupe (nom ou numéro). |
| `--image <IMAGE>` | Image à employer au lieu de celle de l'hôte (nom ou numéro) ; un hôte visé seul garde ensuite cette image. |
| `--interval <SECONDES>` | Délai entre deux interrogations du serveur. |
| `-n`, `--name <NOM>` | Nom de la tâche. |
| `--no-wol` | N'allume pas le poste par le réseau. |
| `--replace` | Avec `--group` : remplace les tâches en attente (sinon ces hôtes sont ignorés). |
| `--shutdown` | Éteint le poste à la fin. |
| `--snapin <SNAPIN>` | Snapin à exécuter (nom ou numéro). |
| `--split` | Multicast : une session par groupe de stockage. |
| `--stop-on-failure` | Arrête au premier snapin en échec. |
| `--timeout <MINUTES>` | Durée maximale de l'attente ; la tâche continue ensuite. |
| `--wait` | Attend la fin ; code de sortie 8 en cas d'échec ou d'annulation. |
| `-y`, `--yes` | Sans confirmation. |

```powershell
ntlike fog task start inventory PC-001 --preset poste.ntlike.json
ntlike fog task start multicast --group "Salle 12" --preset poste.ntlike.json --yes
ntlike fog task start snapin PC-001 --snapin 7-Zip --cron "0 22 * * 1-5" --preset poste.ntlike.json --yes
ntlike fog task start password-reset PC-001 --account Administrateur --preset poste.ntlike.json
```

JSON : comme [`fog task list`](#ntlike-fog-task-list) (une liste pour un groupe), ou
[`fog task scheduled`](#ntlike-fog-task-scheduled) pour une tâche planifiée.

### `ntlike fog task wait`

| Option | Description |
|---|---|
| `--interval <SECONDES>` | Délai entre deux interrogations du serveur. |
| `--timeout <MINUTES>` | Durée maximale de l'attente ; la tâche continue ensuite. |

```powershell
ntlike fog task wait 45 --preset poste.ntlike.json --timeout 120
```

Ctrl+C arrête l'attente, pas la tâche.

### `ntlike fog task cancel`

Confirmation demandée dans une console interactive. S'il n'y a rien à annuler, le code est 0. JSON : `cancelled`.

| Option | Description |
|---|---|
| `--group <GROUPE>` | Tâches actives de ce groupe (nom ou numéro). |
| `--host <HOTE>` | Tâche active de cet hôte (nom, adresse MAC ou numéro). |
| `--multicast <NUMERO>` | Session multicast. |
| `--scheduled <NUMERO>` | Tâche planifiée. |
| `-y`, `--yes` | Sans confirmation. |

```powershell
ntlike fog task cancel 45 --preset poste.ntlike.json --yes
ntlike fog task cancel --host PC-001 --preset poste.ntlike.json
ntlike fog task cancel --scheduled 7 --preset poste.ntlike.json
```

### `ntlike fog task scheduled`

```powershell
ntlike fog task scheduled --preset poste.ntlike.json
```

JSON : `id`, `name`, `type`, `typeId`, `schedule`, `recurring`, `hostId`, `groupId` et `imageId`.

### `ntlike fog task multicast`

```powershell
ntlike fog task multicast --preset poste.ntlike.json
```

JSON : `id`, `name`, `clients`, `percent`, `state` et `startedAt`.

### `ntlike fog task history`

| Option | Description |
|---|---|
| `--count <N>` | Nombre de lignes. |

```powershell
ntlike fog task history --preset poste.ntlike.json --count 100
```

JSON : `taskId`, `at`, `host`, `type`, `image`, `state` et `by`.

### `ntlike fog menu list`

```powershell
ntlike fog menu list poste.ntlike.json
```

JSON : `id`, `name`, `label`, `visibility` (numéro FOG), `default`, `order`, `args`, `winpeId` et `script`.

### `ntlike fog menu set`

Seules les options données changent une entrée existante. Un script rend la main au menu avec `goto MENU`.

| Option | Description |
|---|---|
| `--default` | Entrée choisie par défaut. |
| `--kernel-args <ARGUMENTS>` | Arguments du noyau de FOG (ex. mode=autoreg), au lieu d'un script. |
| `--label <TEXTE>` | Libellé affiché. |
| `--order <N>` | Rang dans le menu. |
| `--script <FICHIER>` | Script iPXE. |
| `--visible <POSTES>` | tous, inconnus, enregistres, attente, debogage, avance, avance-connexion ou cachee. |
| `--winpe <NUMERO>` | WinPE déjà envoyé à FOG, au lieu d'un script. |

```powershell
ntlike fog menu set winpe --label "WinPE de secours" --script winpe.ipxe --visible tous --preset poste.ntlike.json
ntlike fog menu set inscription --kernel-args mode=autoreg --visible inconnus --preset poste.ntlike.json
```

### `ntlike fog menu delete`

| Option | Description |
|---|---|
| `-y`, `--yes` | Sans confirmation. |

```powershell
ntlike fog menu delete winpe --preset poste.ntlike.json --yes
```

### `ntlike fog registration list`

Profils d'inscription des postes inconnus.

```powershell
ntlike fog registration list poste.ntlike.json
```

JSON : `id`, `slug`, `name`, `mask`, `nextNumber`, `imageId`, `deploy`, `enabled`, `menu` et `productKey`.

### `ntlike fog registration set`

| Option | Description |
|---|---|
| `--deploy <CHOIX>` | Déploie l'image dès l'inscription (oui ou non). |
| `--enabled <CHOIX>` | Profil actif (oui ou non). |
| `--firmware-key <CHOIX>` | Enregistre la clé de produit lue dans le firmware (oui ou non). |
| `--image <IMAGE>` | Image des postes (nom ou numéro). |
| `--mask <MODELE>` | Nom des postes : chaque * est un chiffre du numéro (PC-***). |
| `--menu <CHOIX>` | Entrée du profil dans le menu PXE (oui ou non). |
| `-n`, `--name <NOM>` | Nom affiché. |
| `--next <N>` | Premier numéro d'un nouveau profil. |

```powershell
ntlike fog registration set salle12 --mask "S12-***" --image Win11 --deploy oui --preset poste.ntlike.json
```

FOG ne change le compteur d'un profil existant que dans sa page web : `--next` donne alors un avertissement et le code 7. Un modèle à
plusieurs blocs d'étoiles (`PC-**-**`) est accepté avec un avertissement : FOG nomme alors les postes par leur adresse MAC.

### `ntlike fog registration delete`

| Option | Description |
|---|---|
| `-y`, `--yes` | Sans confirmation. |

```powershell
ntlike fog registration delete salle12 --preset poste.ntlike.json --yes
```

### `ntlike fog plugin`

Montre l'[extension d'inscription](presets.md#fog) installée par `fog publish` : active ou non, règle du preset à jour ou non,
règles des autres presets.

| Option | Description |
|---|---|
| `--host-key <EMPREINTE>` | Empreinte acceptée de la clé SSH du serveur (SHA256:…) ; remplace celle du preset. |
| `--remove` | Retire la règle du preset, et l'extension si aucune autre règle ne reste. |
| `-y`, `--yes` | Sans confirmation. |

```powershell
ntlike fog plugin poste.ntlike.json
ntlike fog plugin poste.ntlike.json --remove --yes
```

JSON : `active`, `upToDate` et `rules`.

### `ntlike fog api`

Envoie une requête à l'API de FOG (`get`, `post`, `put`, `delete`) et affiche sa réponse. Une liste est rendue entière, toutes
pages réunies. Aucune confirmation n'est demandée.

| Option | Description |
|---|---|
| `--data <JSON>` | Corps JSON, ou @fichier. Par défaut : l'entrée standard redirigée. |
| `--filter <CHAMP=VALEUR>` | Critère d'une liste ; répétable. |

```powershell
ntlike fog api get host --filter name=PC-001 --preset poste.ntlike.json
ntlike fog api put setting 12 --data "@reglage.json" --preset poste.ntlike.json
ntlike fog api delete host 12 --preset poste.ntlike.json
```

### `ntlike fog artifacts`

Écrit les fichiers d'intégration à FOG, sans rien envoyer : `capture-kit` (préparation d'une machine de référence), `ipxe`
(entrée de menu du WinPE), `snapins`, `registration` (installateur de l'extension d'inscription, pour un serveur sans accès SSH).
D'un preset Linux, seulement les deux derniers. En plus des [options communes](#preset-source-et-espace-de-travail) :

| Option | Description |
|---|---|
| `--item <NUMÉRO>` | Seulement le snapin de ce logiciel : sa position dans le preset, à partir de 1. |
| `--no-secrets` | Remplace les secrets par des valeurs fictives. |
| `--only <ARTEFACT>` | capture-kit, ipxe, snapins ou registration ; répétable. Par défaut : ceux du preset. |
| `-o`, `--output <DOSSIER>` | Dossier de sortie. Obligatoire. |
| `--strict` | Un avertissement donne aussi le code de sortie 3. |

```powershell
ntlike fog artifacts poste.ntlike.json -o fog
ntlike fog artifacts poste.ntlike.json -o fog --only capture-kit
ntlike fog artifacts poste.ntlike.json -o fog --only registration
ntlike fog artifacts poste.ntlike.json -o fog --item 2
```

## PXE

### `ntlike pxe config`

Écrit la configuration des serveurs DHCP (script PowerShell pour Windows Server, fichiers pour ISC dhcpd, Kea et dnsmasq) et, avec `wds`, le
script qui fait démarrer iPXE par WDS.

| Option | Description |
|---|---|
| `--dhcp <SERVEUR>` | windows, isc, kea, dnsmasq (proxyDHCP) ou wds ; répétable. Par défaut : ceux du preset. |
| `-o`, `--output <DOSSIER>` | Dossier de sortie. Obligatoire. |
| `--tftp <ADRESSE>` | Adresse ou nom du serveur TFTP, au lieu de celui du preset. |

```powershell
ntlike pxe config poste.ntlike.json -o pxe
ntlike pxe config poste.ntlike.json -o pxe --dhcp dnsmasq --tftp 192.168.1.10
ntlike pxe config serveur.ntlike.json -o pxe --dhcp wds
```

### `ntlike pxe files`

Réunit les programmes iPXE que `Set-NtlikeWdsBoot.ps1` copie sur le serveur WDS : ceux du serveur FOG du preset, sinon ceux que FOG publie sur
GitHub, dont l'empreinte est vérifiée. wimboot, qui démarre les images de WDS en UEFI, est téléchargé chez son éditeur s'il manque à l'origine. Avec les
[options communes](#preset-source-et-espace-de-travail) :

| Option | Description |
|---|---|
| `--from <ORIGINE>` | Dossier, archive (.zip, .tar.gz) ou adresse http, https, tftp ; remplace celle du preset. |
| `-o`, `--output <DOSSIER>` | Dossier à remplir ; par défaut `PXE\ipxe` dans la sortie du preset. |
| `-y`, `--yes` | Sans confirmation. |
| `--what-if` | Simule sans rien écrire. |

```powershell
ntlike pxe files serveur.ntlike.json -o pxe\ipxe
ntlike pxe files serveur.ntlike.json -o pxe\ipxe --from tftp://192.168.1.10
```

### `ntlike pxe linux`

Met une ISO Linux à disposition des postes : noyau, système et script `boot.ipxe`, envoyés au serveur par SSH (`fog.ssh`) ou écrits dans un
dossier. L'entrée du menu de FOG se crée avec `ntlike fog publish`. Avec les [options communes](#preset-source-et-espace-de-travail) :

| Option | Description |
|---|---|
| `--iso <FICHIER>` | ISO à servir ; par défaut celle que le preset a produite. |
| `-o`, `--output <DOSSIER>` | Écrit les fichiers dans ce dossier, au lieu de les envoyer. |
| `--url <URL>` | Adresse web du dossier servi ; remplace celle du preset. |
| `--nfs <PARTAGE>` | Lit le système sur ce partage NFS (`serveur:/dossier`). |
| `--host-key <EMPREINTE>` | Empreinte acceptée de la clé SSH du serveur ; remplace celle du preset. |
| `-y`, `--yes` | Sans confirmation. |
| `--what-if` | Simule sans rien envoyer. |

```powershell
ntlike pxe linux serveur.ntlike.json --yes
ntlike pxe linux serveur.ntlike.json --iso serveur.iso -o pxe --url http://192.168.1.10/serveur
```

### `ntlike pxe test`

Joue le démarrage réseau de chaque type de poste : réponses DHCP et proxyDHCP, fichiers TFTP ou HTTP, script iPXE. Ne demande
aucune adresse et ne modifie rien. Le port UDP 68 demande un administrateur. Code 1 si un point est en erreur.

| Option | Description |
|---|---|
| `--client <TYPE>` | Type de poste : bios, uefi-x64, uefi-x86, uefi-arm64, ipxe ou http ; répétable. |
| `--dhcp-timeout <SECONDES>` | Attente des réponses DHCP. Par défaut : 6. |
| `--tftp <ADRESSE>` | Serveur TFTP attendu. |
| `--json` | Sortie JSON. |

```powershell
ntlike pxe test poste.ntlike.json
ntlike pxe test --tftp 192.168.1.10 --client uefi-x64 --json
```

| Propriété JSON | Contenu |
|---|---|
| `success` | Aucun point en erreur. |
| `checks` | Points vérifiés : `status` (`ok`, `warning`, `error`), `subject`, `message`, `remedy`. |
| `offers` | Réponses DHCP : `client`, `server`, `address`, `bootServer`, `bootFile`, `proxy`. |

## WDS

### `ntlike wds status`

| Option | Description |
|---|---|
| `--server <NOM>` | Serveur interrogé par WinRM. Par défaut : cet ordinateur. |
| `--json` | Sortie JSON (service, dossier, mode mains libres, programmes de démarrage, groupes et images). |

```powershell
ntlike wds status
ntlike wds status --server wds01.exemple.local --json
```

| Propriété JSON | Contenu |
|---|---|
| `server`, `system`, `build` | Serveur, version de Windows et build. |
| `installed`, `moduleAvailable` | Rôle WDS et module PowerShell présents. |
| `service`, `startType` | État (`running`, `stopped`…) et démarrage (`automatic`, `manual`, `disabled`). |
| `rootFolder` | Dossier RemoteInstall. |
| `bootPrograms` | Programme donné aux postes : `architecture`, `program`, `noPrompt` (sans attente de F12). |
| `handsFree` | Fichiers de réponses remis aux clients non authentifiés : `notSet`, `blocked`, `allowed` (non sûr) ou `unknown`. |
| `dhcpBlocked` | WDS occupe le port 67 du serveur DHCP installé sur le même ordinateur, qui ne répond plus aux postes. |
| `imageGroups` | Groupes d'images. |
| `installImages` | `group`, `name`, `fileName`, `version`, `enabled`. |
| `bootImages` | `name`, `fileName`, `architecture`, `version`, `enabled`. |
| `error` | Raison pour laquelle les images n'ont pas pu être lues. |

### `ntlike wds scripts`

Écrit les scripts d'import et les fichiers de réponses [WDS](presets.md#wds), à lancer sur le serveur. Image Windows seulement ; pour démarrer
Linux par WDS : [`ntlike pxe config --dhcp wds`](#ntlike-pxe-config). En plus des
[options communes](#preset-source-et-espace-de-travail) :

| Option | Description |
|---|---|
| `--no-secrets` | Remplace les secrets par des valeurs fictives. |
| `-o`, `--output <DOSSIER>` | Dossier de sortie. Obligatoire. |
| `--strict` | Un avertissement donne aussi le code de sortie 3. |
| `--target-dir <DOSSIER>` | Dossier Windows inscrit dans les scripts. Par défaut : `--output` sous Windows, sinon `{output}`\WDS. |

```powershell
ntlike wds scripts poste.ntlike.json -o wds
ntlike wds scripts poste.ntlike.json -o wds --target-dir D:\NTLike\WDS
```

WDS n'importe que des `.wim` : une image produite en `.esd` ou `.swm` est exportée à côté des scripts sous Windows,
administrateur ; sinon la commande `dism.exe` à lancer est affichée (code 1).

## Kit de déploiement réseau

### `ntlike network-kit generate`

Écrit le contenu du partage (`Share`) et les scripts WinPE du [kit](presets.md#kit-de-déploiement-réseau) ; `build` construit
le WinPE. En plus des [options communes](#preset-source-et-espace-de-travail) :

| Option | Description |
|---|---|
| `--no-secrets` | Remplace les secrets par des valeurs fictives. |
| `-o`, `--output <DOSSIER>` | Dossier de sortie. Obligatoire. |
| `--strict` | Un avertissement donne aussi le code de sortie 3. |

```powershell
ntlike network-kit generate poste.ntlike.json -o kit
```

## Sources et images

Windows et administrateur, sauf mention contraire et images Linux.

### `ntlike info`

Affiche les éditions d'un ISO, d'un dossier de support, d'un `.wim`, `.esd` ou `.swm`, ou décrit une image Linux : ISO,
dossier, disque (`.img`, `.qcow2`, `.vhdx`, `.vmdk`), squashfs, archive tar ou `.wsl`. Une image Linux se lit sur tous les
systèmes, sans droits.

| Option | Description |
|---|---|
| `-i`, `--index <INDEX>` | Ne détaille que cette édition ; option répétable. Linux : numéro, identifiant ou nom. |
| `--json` | Sortie JSON. |

```powershell
ntlike info D:\ISO\Win11.iso
ntlike info E:\ --index 6 --json
ntlike info D:\ISO\ubuntu-26.04.1-live-server-amd64.iso
```

| Propriété JSON | Contenu |
|---|---|
| `source`, `kind` | Source et nature : `iso`, `mediaFolder`, `wim`, `esd` ou `swm`. |
| `imageFile`, `isoLabel` | Fichier image lu et étiquette de l'ISO. |
| `editions` | Éditions, avec les propriétés ci-dessous. |
| `editions[].index`, `name`, `description` | Index, nom et description. |
| `editions[].editionId`, `installationType`, `architecture` | Édition (`Professional`…), type (`Client`, `Server`…), architecture (`x86`, `amd64`, `arm64`). |
| `editions[].version`, `build`, `revision` | Version de Windows. |
| `editions[].languages`, `defaultLanguage` | Langues. |
| `editions[].sizeBytes`, `created`, `modified` | Taille et dates. |

Image Linux :

| Propriété JSON | Contenu |
|---|---|
| `source`, `system` | Source et `linux`. |
| `kind` | `casper`, `debianLive`, `debianInstaller`, `anaconda`, `liveOs`, `suseInstaller`, `archiso`, `rootFileSystem` ou `disk`. |
| `family` | `debian`, `redHat`, `suse`, `arch` ou `unknown`. |
| `distribution`, `name`, `version`, `codename`, `edition` | Système. |
| `architecture`, `date`, `isoLabel` | Architecture (`amd64`, `arm64`…), date (AAAAMMJJ) et étiquette de l'ISO. |
| `installer` | `subiquity`, `desktopProvision`, `ubiquity`, `calamares`, `debianInstaller`, `anaconda`, `yast`, `agama`, `archinstall` ou `none`. |
| `disk` | Disque : `format` (`raw`, `qcow2`, `vhdx`, `vhd`, `vmdk`, `vdi`), `sizeBytes` et nombre de `partitions`. |
| `variants` | Variantes : `index`, `id`, `name`, `description`, `sizeBytes`, `isDefault`, `layers` et `languages`. |
| `layers`, `liveLayers` | Couches ou partitions, et noms de celles de la session live. |
| `layers[].path`, `offset`, `sizeBytes` | Fichier sur le support, position dans l'image et taille. |
| `layers[].format` | `squashFs`, `erofs`, `fileSystem`, `archive` ou `directory`. |

### `ntlike image list`

| Option | Description |
|---|---|
| `--details` | Édition, architecture, version et langues de chaque index ; couches d'une image Linux. |
| `-i`, `--index <INDEX>` | N'affiche que cet index, avec ses détails ; option répétable. |
| `--json` | Sortie JSON. |

```powershell
ntlike image list D:\Support\sources\boot.wim --details
ntlike image list D:\ISO\ubuntu-24.04.5.1-desktop-amd64.iso --index ubuntu-desktop
```

JSON : `source`, `imageFile` et `editions`, ou une image Linux, comme dans [`info`](#ntlike-info).

### `ntlike image mount`

| Option | Description |
|---|---|
| `-d`, `--dir <DOSSIER>` | Dossier de montage, vide (créé au besoin). Obligatoire. |
| `-i`, `--index <INDEX>` | Index à monter. Facultatif si le fichier ne contient qu'une image. |
| `-r`, `--read-only` | Lecture seule. |

```powershell
ntlike image mount D:\Images\install.wim --index 6 --dir C:\Montage
ntlike image mount D:\Images\install.wim --index 6 --dir C:\Montage --read-only
```

Une image Linux ne se monte pas : lisez-la avec [`image inventory`](#ntlike-image-inventory). DISM ne monte ni `.esd` ni `.swm` : la commande d'export est alors affichée. Un preset s'applique à une image déjà montée avec
`--mounted`.

### `ntlike image inventory`

Liste ce que contient un Windows monté ou une image Linux, sous les noms à écrire dans un preset. Hors Windows ou sans administrateur, les
applications et les fonctionnalités de Windows, lues par DISM, manquent. Une image Linux se lit telle quelle, sur tous les systèmes et sans droits.

| Option | Description |
|---|---|
| `-i`, `--index <VARIANTE>` | Linux : système à lire (numéro, identifiant ou nom). Par défaut : celui que l'image propose. |
| `--language <LANGUE>` | Linux : couche de cette langue et noms traduits. Par défaut : `fr` pour les noms. |
| `--live` | Linux : lit la session live. |
| `--only <LISTE>` | Parties à lire, ci-dessous ; répétable. |
| `--path <CHEMIN>` | Linux : contenu de ce dossier ; avec `--search`, de ses sous-dossiers aussi. |
| `--search <TEXTE>` | Nom, titre ou détail qui contient ce texte. |
| `--json` | Sortie JSON. |

```powershell
ntlike image inventory C:\Montage --only apps,services
ntlike image inventory C:\Montage --search xbox --json
ntlike image inventory C:\ --only apps,features
ntlike image inventory D:\ISO\ubuntu.iso --only packages,snaps --search firefox
ntlike image inventory D:\ISO\ubuntu.iso --path /etc/netplan
```

| `--only` | Windows | Linux |
|---|---|---|
| Par défaut | `apps`, `capabilities`, `features`, `packages`, `services`, `tasks`, `drivers`, `system-apps`, `answer-files` | `packages`, `apps`, `snaps`, `flatpaks`, `repositories`, `services`, `users`, `groups`, `settings` (réglages du catalogue et leur état), `kernel`, `desktop` |
| Sur demande | | `modules`, `dconf`, `printers`, `files`, `media` (fichiers du support) |

| Propriété JSON | Contenu |
|---|---|
| `kind` | Windows : `app`, `capability`, `feature`, `package`, `service`, `task`, `driver`, `systemApp` ou `answerFile` (fichier de réponses déjà dans l'image). Linux : `package`, `app`, `snap`, `flatpak`, `repository`, `service`, `user`, `group`, `setting`, `kernel`, `kernelParameter`, `environment`, `session`, `theme`, `iconTheme`, `background`, `autostart`, `module`, `dconf`, `printer`, `file` ou `media`. |
| `name`, `title` | Nom à écrire dans un preset ; nom affiché. |
| `state` | État (`installed`, `enabled`…), mode de démarrage d'un service, `inbox` ou `added` pour un pilote ; nature d'un fichier. |
| `version`, `sizeBytes` | Version et taille. |
| `detail` | Programme, classe de pilote, nom complet du paquet, `hidden` pour un paquet masqué ; adresse d'un dépôt, valeur d'un réglage, droits d'un fichier. |

### `ntlike image dependencies`

Lit dans l'image elle-même qui a besoin de quoi : services et groupes de services, bibliothèques des applications, paquets parents, capacités,
fonctionnalités, programmes et classes COM des tâches, pilotes. Le catalogue y ajoute les [fonctions](presets.md#fonctions-protégées) (impression,
domaine…). Le nom peut être celui d'une fonction (`printing`), un chemin de l'image, ou une partie du nom ; `--preset` montre à la place ce qui ne
fonctionnerait plus avec les retraits d'un preset.

| Option | Description |
|---|---|
| `-a`, `--all` | Liens indirects aussi. |
| `-p`, `--preset <FICHIER>` | Montre plutôt ce qui ne fonctionnerait plus avec les retraits de ce preset. |
| `--json` | Sortie JSON. |

```powershell
ntlike image dependencies C:\Montage Spooler
ntlike image dependencies C:\Montage printing --all --json
ntlike image dependencies C:\Montage --preset poste.ntlike.json
```

| Propriété JSON | Contenu |
|---|---|
| `kind` | `function`, `app`, `systemApp`, `capability`, `feature`, `package`, `service`, `task`, `driver` ou `file`. |
| `name`, `title` | Nom à écrire dans un preset, ou identifiant d'une fonction ; nom affiché. |
| `present` | `false` si l'élément est cité mais absent de l'image. |
| `requiredBy`, `dependsOn` | Éléments qui en ont besoin ; éléments dont il a besoin. |
| `reason` | Où le lien est écrit : `DependOnService`, `manifeste`, `paquet parent`, `catalogue`… |
| `alternatives` | Autres éléments qui rendraient le même service. |
| `cause` | Avec `--preset` : retrait en cause. |

### `ntlike image verify`

Dit pour chaque [fonction protégée](presets.md#fonctions-protégées) du preset si l'image a encore tout ce qu'il lui faut : services et ceux dont ils
dépendent, applications, capacités, fonctionnalités, paquets, tâches, pilotes et fichiers. Une construction fait ce contrôle elle-même. Ailleurs :
`--before` avant de modifier l'image, puis la même commande sans cette option. Sans état d'origine, la commande dit seulement ce qui est présent.

Le résultat est aussi écrit dans `Logs\protections-<index>.json` de l'espace de travail. Applications, capacités et fonctionnalités se lisent avec DISM :
sous Linux, elles ne sont pas contrôlées. Code de sortie 10 s'il manque un élément ou si une partie de l'image est illisible. En plus des
[options communes](#preset-source-et-espace-de-travail) :

| Option | Description |
|---|---|
| `--mounted <DOSSIER>` | Dossier de montage ou racine d'un Windows. |
| `--before` | Garde l'état de l'image avant ses modifications ; la commande suivante compare. |
| `--json` | Sortie JSON. |

```powershell
ntlike image verify poste.ntlike.json --mounted C:\Montage --before
ntlike image verify poste.ntlike.json --mounted C:\Montage --json
```

| Propriété JSON | Contenu |
|---|---|
| `index`, `edition` | Édition contrôlée. |
| `functions` | Une fonction par élément : `id`, `name`, `state` (`complete`, `incomplete`, `absent` de l'image d'origine, ou `present` sans image d'origine), `itemCount`. |
| `missing` | Ce que la fonction a perdu : `list`, `name`, `disabled` si l'élément est seulement désactivé. |
| `notInstalled`, `kept` | Capacités et fonctionnalités non installées ; éléments que les retraits du preset auraient pris. |
| `unread` | Listes que l'image n'a pas laissé lire, pour l'édition et pour chaque fonction : son état ne dit rien d'elles. |
| `succeeded` | `false` s'il manque un élément. |

### `ntlike image search`

Cherche dans le nom et le résumé des paquets que proposent les dépôts d'une image Linux, tels que le preset les change. Les dépôts sont lus par le
gestionnaire de paquets de l'image dans le système Linux des constructions, sans rien écrire dans l'image ; la liste est gardée sur l'ordinateur et
sert aussi aux autres commandes et à l'application, qui signalent alors un nom inconnu. Pour une image sans système à ouvrir (installeur Debian,
Anaconda, installeur SUSE), ce sont les paquets de son support et ceux des dépôts du poste ; RHEL et SUSE n'ouvrent les leurs qu'aux abonnés.

| Option | Description |
|---|---|
| `-p`, `--preset <FICHIER>` | Preset dont les dépôts sont ajoutés à ceux de l'image. |
| `--refresh` | Lit de nouveau les dépôts. |
| `--json` | Sortie JSON. |

Options du système Linux : [Choix du système Linux](#choix-du-système-linux).

```powershell
ntlike image search D:\ISO\ubuntu.iso libreoffice
ntlike image search D:\ISO\ubuntu.iso code --preset poste.ntlike.json --json
```

| Propriété JSON | Contenu |
|---|---|
| `date`, `count` | Date de la lecture ; nombre de paquets que les dépôts proposent. |
| `partial` | `true` si un dépôt n'a pas pu être lu : un nom absent n'est alors pas signalé. |
| `packages` | Paquets trouvés : `name`, `version`, `section` (section d'un dépôt deb, nom du dépôt ailleurs), `sizeBytes` (une fois installé), `summary`. |

### `ntlike image unmount`

Une et une seule des options `--commit` et `--discard`. Un dossier encore utilisé est une erreur qui nomme les programmes à fermer, avec leur PID ; un
dossier seulement ouvert dans l'Explorateur n'a pas de nom.

| Option | Description |
|---|---|
| `--commit` | Enregistre les modifications dans le fichier image. |
| `-d`, `--dir <DOSSIER>` | Dossier de montage. Obligatoire. |
| `--discard` | Abandonne les modifications. |

```powershell
ntlike image unmount --dir C:\Montage --commit
ntlike image unmount --dir C:\Montage --discard
```

### `ntlike image mounted`

```powershell
ntlike image mounted --json
```

`--json` : `directory`, `imageFile`, `index`, `readWrite`, `status` (`ok`, `needsRemount`, `invalid`, `unknown`) et `advice`.

### `ntlike image remount`

| Option | Description |
|---|---|
| `-d`, `--dir <DOSSIER>` | Dossier de montage. Obligatoire. |

```powershell
ntlike image remount --dir C:\Montage
```

### `ntlike image cleanup`

Démonte sans enregistrer les images de la construction interrompue, ferme ses ruches ou sa session Linux et efface ses
fichiers temporaires, puis supprime les points de montage orphelins.

| Option | Description |
|---|---|
| `-w`, `--workspace <DOSSIER>` | Espace de travail dont la construction interrompue est abandonnée. Par défaut : `C:\NTLike`, ou `~/NTLike` sous Linux. |

```powershell
ntlike image cleanup
ntlike image cleanup --workspace D:\NTLike
```

### `ntlike image convert`

Convertit un ISO, un support, un fichier `.wim`, `.esd` ou `.swm` (n'importe laquelle de ses parties), ou capture un disque virtuel
préparé par sysprep. Le résultat est écrit à côté, relu, puis mis à sa place ; la source n'est jamais modifiée, sauf si le résultat la
remplace. Le dossier d'un support peut être sa propre destination : seule son image d'installation change.

| Option | Description |
|---|---|
| `--disk-size <GO>` | Taille d'un disque virtuel. Par défaut : 64. |
| `--fixed` | Disque virtuel de taille fixe. |
| `-i`, `--index <INDEX>` | Édition à garder, dans l'ordre du résultat ; répétable. Linux : numéro, identifiant ou nom de la variante. Par défaut : toutes. |
| `-n`, `--name <NOM>` | Nom de l'édition, quand le résultat n'en a qu'une. |
| `--no-recovery` | Disque virtuel sans partition de récupération. |
| `-o`, `--output <CHEMIN>` | Résultat, selon son extension : `.wim`, `.esd`, `.swm`, `.vhdx`, `.iso` ; sans extension : dossier d'un support. Obligatoire. |
| `--boot <MODE>` | Démarrage de l'ISO : bios-uefi (BIOS et UEFI) ou uefi (UEFI seul). |
| `--certificate <CHOIX>` | Démarrage UEFI de l'ISO : auto, pca2011, uefica2023 ou both, comme [`iso create`](#ntlike-iso-create). |
| `--format <FORMAT>` | Image d'installation d'un dossier ou d'un ISO : wim, esd ou swm. Par défaut : celle de la source. |
| `--keep-edition-files` | Laisse `ei.cfg` et `PID.txt` comme ils sont, même s'ils cachent des éditions. |
| `--label <ETIQUETTE>` | Étiquette de l'ISO. Par défaut : celle de l'ISO source, sinon `NTLIKE_WIN`. |
| `--no-prompt` | L'ISO démarre sans attendre l'appui sur une touche (UEFI). |
| `--part-size <MO>` | Taille d'une partie `.swm`. Par défaut : 3800, pour une clé FAT32. |
| `--compression <CHOIX>` | WIM et SWM : none, fast ou max. Par défaut : celle de la source pour une copie, sinon max. |
| `--force` | Remplace un résultat existant. |
| `--log <FICHIER>` | Journal. Par défaut : `Logs\ntlike-<date>.log` dans l'espace de travail. |
| `--no-integrity` | N'écrit ni ne relit la table d'intégrité. |
| `--verbose` | Affiche les actions et la sortie des programmes. |
| `--what-if` | Affiche les actions, sans les exécuter. |
| `-w`, `--workspace <DOSSIER>` | Espace de travail (fichiers temporaires, journaux). Par défaut : `C:\NTLike`. |
| `-y`, `--yes` | Sans confirmation. |

```powershell
ntlike image convert D:\ISO\Win11.iso -o D:\Images\install.wim --index 6
ntlike image convert D:\Support -o D:\Support --format swm --force
ntlike image convert D:\VM\modele.vhdx -o D:\Images\modele.wim --name "Modèle 2026"
ntlike image convert D:\ISO\noble.img -o D:\VM\noble.vhdx
```

Une image Linux devient un disque (`.qcow2`, `.vhdx`, `.vmdk`, `.vdi`, `.raw`, `.vhd`), une archive (`.tar`, `.tar.gz`, `.tar.xz`,
`.tar.zst`, `.squashfs`, `.wsl`) ou, pour une ISO, son contenu (`.zip`). Aucun changement n'est appliqué à son système ; un disque est copié à l'identique. Options du système Linux :
[Choix du système Linux](#choix-du-système-linux).

### `ntlike image edit`

Change les éditions d'un fichier `.wim`, `.esd`, `.swm` ou d'un support. Sans `--output`, le fichier lui-même est remplacé, après
confirmation. Les numéros sont ceux d'avant la commande ; les copies sont ajoutées à la fin. Un jeu `.swm` garde la taille de ses parties.

| Option | Description |
|---|---|
| `--delete <INDEX>` | Supprime une édition ; répétable. |
| `--describe <INDEX=TEXTE>` | Description ; répétable. |
| `--display-description <INDEX=TEXTE>` | Description montrée par l'installation, si elle diffère ; répétable. |
| `--display-name <INDEX=NOM>` | Nom montré par l'installation, s'il diffère ; répétable. |
| `--duplicate <INDEX=NOM>` | Copie une édition à la fin, sous un autre nom ; répétable. |
| `--edition-id <INDEX=ID>` | Identifiant d'édition (Professional, Enterprise…) ; répétable. |
| `--order <INDEX>` | Éditions en tête, dans cet ordre ; répétable. Les autres suivent. |
| `-o`, `--output <CHEMIN>` | Copie à écrire, selon son extension comme [`image convert`](#ntlike-image-convert). Par défaut : l'image elle-même. |
| `-n`, `--name <INDEX=NOM>` | Nom d'une édition, et celui que montre l'installation ; répétable. |
| `--compression <CHOIX>` | WIM et SWM : none, fast ou max. Par défaut : celle de la source pour une copie, sinon max. |
| `--force` | Remplace un résultat existant. |
| `--log <FICHIER>` | Journal. Par défaut : `Logs\ntlike-<date>.log` dans l'espace de travail. |
| `--no-integrity` | N'écrit ni ne relit la table d'intégrité. |
| `--verbose` | Affiche les actions et la sortie des programmes. |
| `--what-if` | Affiche les actions, sans les exécuter. |
| `-w`, `--workspace <DOSSIER>` | Espace de travail (fichiers temporaires, journaux). Par défaut : `C:\NTLike`. |
| `-y`, `--yes` | Sans confirmation. |

```powershell
ntlike image edit D:\Images\install.wim --name 1=Atelier --delete 3
ntlike image edit D:\Images\install.wim --order 6 --duplicate "6=Salle 12" -o D:\Images\postes.wim
```

### `ntlike image merge`

Réunit dans une image ou un support les éditions de plusieurs sources : deux langues, deux canaux, ou plusieurs versions de Windows.
Deux éditions du même nom sont distinguées par leur langue, leur version ou leur architecture. `boot.wim` et les autres fichiers
viennent du support le plus récent ; `ei.cfg` est changé ou ajouté et `PID.txt` retiré, pour que toutes les éditions soient proposées.

| Option | Description |
|---|---|
| `-i`, `--index <SOURCE:INDEX>` | Édition à garder, dans l'ordre du résultat ; répétable. `2:6` : édition 6 de la deuxième source. Par défaut : toutes. |
| `--media <SOURCE>` | Rang de la source qui donne `boot.wim` et les autres fichiers. Par défaut : la plus récente. |
| `-o`, `--output <CHEMIN>` | Résultat, selon son extension : `.wim`, `.esd`, `.swm`, `.vhdx`, `.iso` ; sans extension : dossier d'un support. Obligatoire. |
| `--boot <MODE>` | Démarrage de l'ISO : bios-uefi (BIOS et UEFI) ou uefi (UEFI seul). |
| `--certificate <CHOIX>` | Démarrage UEFI de l'ISO : auto, pca2011, uefica2023 ou both, comme [`iso create`](#ntlike-iso-create). |
| `--format <FORMAT>` | Image d'installation d'un dossier ou d'un ISO : wim, esd ou swm. Par défaut : celle de la source. |
| `--keep-edition-files` | Laisse `ei.cfg` et `PID.txt` comme ils sont, même s'ils cachent des éditions. |
| `--label <ETIQUETTE>` | Étiquette de l'ISO. Par défaut : celle de l'ISO source, sinon `NTLIKE_WIN`. |
| `--no-prompt` | L'ISO démarre sans attendre l'appui sur une touche (UEFI). |
| `--part-size <MO>` | Taille d'une partie `.swm`. Par défaut : 3800, pour une clé FAT32. |
| `--compression <CHOIX>` | WIM et SWM : none, fast ou max. Par défaut : celle de la source pour une copie, sinon max. |
| `--force` | Remplace un résultat existant. |
| `--log <FICHIER>` | Journal. Par défaut : `Logs\ntlike-<date>.log` dans l'espace de travail. |
| `--no-integrity` | N'écrit ni ne relit la table d'intégrité. |
| `--verbose` | Affiche les actions et la sortie des programmes. |
| `--what-if` | Affiche les actions, sans les exécuter. |
| `-w`, `--workspace <DOSSIER>` | Espace de travail (fichiers temporaires, journaux). Par défaut : `C:\NTLike`. |
| `-y`, `--yes` | Sans confirmation. |

```powershell
ntlike image merge D:\ISO\Win11.iso D:\ISO\Win10.iso -o D:\ISO\Postes.iso --index 1:6 --index 2:6
```

## Windows installé

Ces commandes lisent ou modifient un Windows déjà installé : cet ordinateur, ou avec `--target` un autre volume ou un disque virtuel éteint.
Elles demandent Windows et une console administrateur ; `host script` et `host upgrade --script` fonctionnent partout. Une modification demande une
confirmation qui nomme l'ordinateur (`--yes` : sans confirmation), écrit un journal et un rapport, et rend 11 quand Windows doit redémarrer.

| Option | Description |
|---|---|
| `--target <CIBLE>` | Autre volume (`E:\`) ou disque virtuel (`.vhd`, `.vhdx`), attaché le temps de la commande et écrit seulement par une modification. Par défaut : cet ordinateur. |
| `-w`, `--workspace <DOSSIER>` | Espace de travail. Par défaut : `C:\NTLike`. |
| `--what-if` | Simule : aucune action n'est exécutée. |
| `-y`, `--yes` | Sans confirmation. |
| `--verbose` | Affiche les actions et la sortie des programmes. |
| `--log <FICHIER>` | Journal. Par défaut : `Logs\ntlike-<date>.log` dans l'espace de travail. |

### `ntlike host info`

Nom, version et édition du Windows installé, et autres volumes qui portent un Windows. Options `--target` et `-w`, `--workspace` ci-dessus.

| Option | Description |
|---|---|
| `--json` | Sortie JSON. |

```powershell
ntlike host info
ntlike host info --target E:\ --json
```

| Propriété JSON | Contenu |
|---|---|
| `computer`, `root`, `online` | Nom, racine, et `true` pour le Windows démarré. |
| `edition`, `release`, `version`, `language`, `installation` | `Professional`, `25H2`, `26200.6584`, `fr-FR`, `Client` ou `Server`. |
| `architecture` | `x86`, `arm`, `amd64` ou `arm64`. |
| `others` | Volumes qui portent un autre Windows. |

### `ntlike host check`

Compare un Windows installé à un preset et liste les différences par section. Code de sortie 0 s'il est conforme, 10 s'il diffère ou n'a pas pu être lu en
entier : assez rapide pour une tâche planifiée. Rien n'est modifié. Un logiciel sans détection et les mises à jour du catalogue Microsoft sont notés comme
non vérifiables. Les langues qui manquent, celles en trop, la langue du système, de l'écran d'accueil et des nouveaux comptes, et l'édition sont comparées
aussi. Options `--target` et `-w`, `--workspace` [plus haut](#windows-installé).

| Option | Description |
|---|---|
| `--users` | Compare aussi les réglages personnels et la langue des comptes existants. |
| `-o`, `--output <FICHIER>` | Écrit le résultat : `.html` ou `.json`. |
| `--json` | Sortie JSON. |

```powershell
ntlike host check poste.ntlike.json
ntlike host check poste.ntlike.json --users -o poste.html
ntlike host check poste.ntlike.json --target D:\VM\poste.vhdx --json
```

| Propriété JSON | Contenu |
|---|---|
| `format`, `kind`, `written`, `preset` | Version du format, `ntlike-installed`, date, nom du preset. |
| `computer` | `name`, `edition`, `release`, `version`. |
| `differences` | `section`, `kind` (`present` : aurait dû être retiré ; `missing` : aurait dû être ajouté ; `different`), `name`, `expected`, `actual`, `state` (la différence en clair). |
| `isCompliant`, `verdict` | `true` si rien ne diffère et que tout a été lu ; « Conforme », « 5 différences » ou « Lecture incomplète ». |
| `notes`, `incomplete` | Ce qui n'a pas pu être vérifié ; `true` si une section n'a pas pu être lue. |

### `ntlike host apply`

Applique un preset à un Windows installé : applications, capacités, fonctionnalités, paquets, fichiers, tâches, services, registre, ajouts, pilotes,
mises à jour, langues, édition et logiciels. Ce qui n'a pas de sens sur un Windows en service (fichier de réponses, support, FOG, images de démarrage) est dit une
seule fois. Un retrait définitif est annoncé avant la confirmation. Une étape qui échoue n'arrête pas les suivantes et reste au rapport. Une correction
arrêtée se relance : ce qui est fait n'est pas refait.

- Langues : prises dans `languages.sources`, dans le support de Microsoft déjà téléchargé, sinon dans Windows Update (Windows client ;
  avec des sources, même introuvables, seulement si `features.limitAccess` vaut `false`). La mise à jour cumulative du preset est ajoutée de nouveau après une langue prise dans un fichier.
- Édition : la confirmation nomme les deux éditions, et dit quand le changement est sans retour. Une clé publique d'une autre édition la change aussi.
  Windows vérifie d'abord la clé, puis redémarre seul dans les deux heures ; ne le redémarrez pas pendant le changement. Windows Server démarré : NTLike affiche la commande DISM à lancer, qui contient la clé. Un serveur passe de Standard à Datacenter, jamais l'inverse.

Options `--target`, `-w`, `--workspace`, `--what-if`, `-y`, `--yes`, `--verbose` et `--log` [plus haut](#windows-installé).

| Option | Description |
|---|---|
| `--users` | Écrit aussi les réglages personnels et la langue dans les comptes existants. |
| `--restore-point` | Crée d'abord un point de restauration (Windows client). |
| `--no-online-updates` | Ignore `updates.online` : aucune mise à jour n'est cherchée ni téléchargée. |

```powershell
ntlike host apply poste.ntlike.json --what-if
ntlike host apply poste.ntlike.json --restore-point --users
ntlike host apply poste.ntlike.json --target E:\ --yes
```

### `ntlike host script`

Écrit un script Windows PowerShell (4.0 et suivants) qui compare ou corrige un poste sans NTLike : clé USB, partage, GPO. Il ne contient aucun secret, donc rien de ce
qui en demande un.

| Option | Description |
|---|---|
| `-o`, `--output <FICHIER>` | Script à créer. Obligatoire. |
| `--force` | Remplace un fichier existant. |

```powershell
ntlike host script poste.ntlike.json -o poste.ps1
powershell -ExecutionPolicy Bypass -File poste.ps1 -Action Check
powershell -ExecutionPolicy Bypass -File poste.ps1 -Action Apply
```

| Action du script | Effet |
|---|---|
| `Check` | Compare ; code 10 s'il y a des différences. |
| `Apply` | Corrige ; code 3010 si Windows doit redémarrer, 7 si une partie a échoué, 10 s'il manque encore ce que ce script n'installe pas (logiciels, mises à jour, applications ajoutées, édition dont la clé n'est pas publique), qu'il nomme. |
| `Again` | Refait seulement les retraits, langues comprises. |
| `Register`, `Unregister` | Met en place, ou retire, la tâche qui refait les retraits après une mise à jour. |

### `ntlike host keep`

Met en place la tâche planifiée qui refait les retraits d'un preset quand une mise à jour de Windows les a ramenés, l'affiche ou la retire. Sans mise à
jour, ce qu'une personne a réinstallé reste. Un script de
l'ordinateur la fait, sans NTLike, et écrit son journal. `--target` est refusée : la tâche est celle de l'ordinateur démarré. Dans une image, l'option `components.removeAgain` du preset fait la même chose. Options `-w`,
`--workspace`, `--what-if`, `-y`, `--yes`, `--verbose` et `--log` [plus haut](#windows-installé).

| Option | Description |
|---|---|
| `--remove` | Retire la tâche. |
| `--json` | Sortie JSON : état de la tâche. |

```powershell
ntlike host keep
ntlike host keep poste.ntlike.json
ntlike host keep --remove --yes
```

| Propriété JSON | Contenu |
|---|---|
| `registered`, `preset` | Tâche en place, et preset de ses retraits. |
| `version`, `written`, `removed`, `failed` | Dernière exécution : version de Windows, date, retraits refaits, échecs. |
| `log` | Journal. |

### `ntlike host repair`

Vérifie ou répare un Windows installé : toutes les étapes, ou celles qui sont nommées (`host repair store files`), toujours dans cet ordre : `store` (magasin de composants), `files` (fichiers système), `update` (Windows Update),
`apps` (applications), `recovery` (environnement de récupération), `boot` (fichiers de démarrage), `wmi`. Chaque étape dit ce qu'elle a trouvé.
`update` remet à zéro l'historique affiché par Windows Update ; `boot` fait de ce Windows celui qui démarre par défaut : sans étape nommée, ces deux-là ne
sont faites que si leur vérification trouve un défaut ; nommées, elles le sont toujours. Avec
`--target`, `apps`, `recovery` et `wmi` sont ignorées : elles demandent un Windows démarré. Options `--target`, `-w`, `--workspace`, `--what-if`,
`-y`, `--yes`, `--verbose` et `--log` [plus haut](#windows-installé).

| Option | Description |
|---|---|
| `--check` | Vérifie seulement ; code de sortie 10 s'il faut réparer. |
| `-s`, `--source <IMAGE>` | Image du même Windows : `.wim`, `.esd`, `.iso` ou dossier d'installation. |
| `--limit-access` | Ne prend rien dans Windows Update. |
| `--json` | Sortie JSON, avec `--check`. |

```powershell
ntlike host repair --check
ntlike host repair store --source D:\Win11.iso --limit-access
ntlike host repair boot --target E:\ --yes
```

| Propriété JSON | Contenu |
|---|---|
| `kind` | Étape : `store`, `files`, `update`, `apps`, `recovery`, `boot`, `wmi`. |
| `state` | `healthy`, `damaged`, `repaired`, `failed` ou `skipped`. |
| `text`, `details`, `restart` | Ce qui a été trouvé, précisions, redémarrage nécessaire. |

### `ntlike host upgrade`

Met à niveau cet ordinateur sur place, ou répare Windows avec `--force`, en gardant applications et fichiers : le Setup d'un support, personnalisé ou non.
La commande contrôle d'abord langue, architecture, édition, version, place, BitLocker et redémarrage en attente. Une autre édition est seulement annoncée :
Setup décide, et ne garde les applications que dans la même famille. Une mise à niveau n'a pas de fichier de
réponses. Avec `--preset`, le preset est appliqué au nouveau Windows avant l'ouverture de session ; s'il en change l'édition, la confirmation nomme les deux. `--target` est refusée. Options `-w`, `--workspace`, `--what-if`, `-y`, `--yes`,
`--verbose` et `--log` [plus haut](#windows-installé) ; les autres réglages sont ceux de
[`deployment.upgrade`](presets.md#deployment--fog-wds-et-kit-réseau).

| Option | Description |
|---|---|
| `-p`, `--preset <FICHIER>` | Preset appliqué au nouveau Windows ; ses options `deployment.upgrade` servent. |
| `--check` | Contrôle seulement ; code de sortie 10 si c'est impossible. |
| `--scan` | Comme `--check`, avec l'analyse de compatibilité de Setup. |
| `--result` | Relit les journaux de la dernière mise à niveau ; code de sortie 10 si elle a échoué. |
| `--users` | Le preset écrit aussi les réglages personnels dans les comptes existants. |
| `--script <FICHIER>` | Écrit le script de mise à niveau, pour un partage ou un autre outil. Celui du preset, `<nom>.preset.ps1`, est écrit à côté et doit y rester. |
| `--force` | Refait la même version (réparation) ; remplace aussi le fichier de `--script`. |
| `--downloads <CHOIX>` | Ce que Setup télécharge : `Enable`, `Disable`, `NoDrivers`, `NoLcu` ou `NoDriversNoLcu`. |
| `--ignore-warnings` | Passe les avertissements de compatibilité de Setup. |
| `--unsupported-hardware` | Accepte un ordinateur sans TPM 2.0, Secure Boot ou processeur pris en charge. |
| `--json` | Sortie JSON, avec `--check`, `--scan` ou `--result`. |

```powershell
ntlike host upgrade D:\ISO\Win11-perso.iso --scan
ntlike host upgrade \\nas\win11 --preset poste.ntlike.json --yes
ntlike host upgrade --result
```

| Propriété JSON | Contenu |
|---|---|
| `from`, `edition`, `version`, `languages`, `architecture` | Windows actuel, puis ce que le support installerait. |
| `findings` | Contrôles : `severity` (`info`, `warning`, `error`), `text`, `detail`. |
| `isBlocked` | `true` si Setup refuserait. |
| `state` | Avec `--result` : `none`, `pending`, `succeeded` ou `failed`. |
| `code`, `extend`, `target` | Avec `--result` : codes de Setup (`0xC1900208`) et version visée. |
| `advice`, `details`, `logs` | Avec `--result` : quoi faire, ce que disent les journaux, leur dossier. |

### `ntlike host updates`

Cherche les mises à jour de l'ordinateur avec l'agent Windows Update et installe celles qui sont choisies ; `--preset` installe plutôt celles d'un preset,
fichiers et `updates.online` compris, avec DISM. Avec `bootImage.serviceWinRE`, les mises à jour Safe OS et les pilotes qui visent WinRE vont dans celui de
l'ordinateur, si sa partition a 250 Mo libres. Si le magasin de composants endommagé refuse une mise à jour (`0x80073712`, `0x8007371B`), il est réparé
une fois, avec l'image donnée par `features.featureSource`, sinon Windows Update, puis la mise à jour est refaite ; `host apply` fait de même. Options
`--target` (avec `--preset`), `-w`, `--workspace`, `--what-if`, `-y`, `--yes`, `--verbose` et `--log` [plus haut](#windows-installé).

| Option | Description |
|---|---|
| `--install` | Installe par l'agent Windows Update ; sans numéro KB, tout sauf les facultatives. |
| `--with-drivers` | Prend aussi les pilotes proposés. |
| `-p`, `--preset <FICHIER>` | Installe plutôt les mises à jour de ce preset avec DISM. |
| `--history` | Affiche l'historique et ses échecs. |
| `--json` | Sortie JSON d'une liste. |

```powershell
ntlike host updates
ntlike host updates KB5072033 --yes
ntlike host updates --history --json
ntlike host updates --preset poste.ntlike.json --what-if
```

| Propriété JSON | Contenu |
|---|---|
| `id`, `title`, `kb`, `size`, `category` | Mise à jour proposée : identifiant, titre, numéro, octets, classification. |
| `driver`, `optional`, `downloaded`, `restart` | Pilote, facultative, déjà téléchargée, demande un redémarrage. |
| `date`, `state`, `uninstall` | Avec `--history` : date, `running`, `succeeded`, `partial`, `failed` ou `aborted`, désinstallation. |
| `code`, `meaning`, `stateText` | Avec `--history` : code d'erreur, sa signification, le tout en une phrase. |

### `ntlike host draft`

Écrit un preset d'après un Windows installé : ce qui a été retiré, activé ou réglé depuis son image d'origine, montée en lecture seule. Prenez l'image du
même build : sinon des différences viennent de la version. Logiciels, pilotes, comptes et fichiers ne sont pas repris. Options `--target` et `-w`,
`--workspace` [plus haut](#windows-installé).

| Option | Description |
|---|---|
| `-i`, `--index <INDEX>` | Édition de l'image. Par défaut : celle de Windows. |
| `-o`, `--output <FICHIER>` | Preset à créer. Obligatoire. |
| `--force` | Remplace un fichier existant. |

```powershell
ntlike host draft D:\Win11\sources\install.wim -o poste.ntlike.json
```

## Secure Boot

### `ntlike secureboot check`

Lit les fichiers de démarrage d'une source et vérifie leur signature comme le micrologiciel. Une source est un fichier EFI, une ISO, un WIM, un dossier, une
clé, ou un serveur PXE (`tftp://`, `http://`). Rien n'est monté ni modifié. Un `install.esd` ou un jeu de `.swm` n'est pas
lu, ce que le contrôle signale.

| Option | Description |
|---|---|
| `--cert <FICHIER>` | Certificat du site, que ses PC acceptent (.cer, .pem, .esl) ; répétable. |
| `--dbx <FICHIER>` | Base des révocations à appliquer en plus (`DBXUpdate.bin`, `.esl`). |
| `--require <PC>` | Code de sortie 10 si ces PC refusent la source, ou si elle n'a aucun chargeur : 2011, 2023 (les deux) ou revoked. |
| `-p`, `--preset <FICHIER>` | Prévoit aussi les chargeurs que ce preset produira à partir de la source. |
| `--json` | Sortie JSON. |

Les trois dernières colonnes sont trois sortes de PC : ceux qui ne font confiance qu'aux certificats de 2011, ceux qui ont aussi ceux de 2023, et ceux qui
ont révoqué « Windows Production PCA 2011 », dont le gestionnaire de démarrage doit alors avoir le SVN 5.0.
Toutes refusent les fichiers que Microsoft a révoqués, jusqu'à sa liste du 7 juillet 2026 ; `--dbx` en ajoute une plus récente.

```powershell
ntlike secureboot check D:\ISO\Win11.iso
ntlike secureboot check D:\ISO\Win11.iso --preset poste.ntlike.json
ntlike secureboot check E:\ --require revoked
ntlike secureboot check tftp://192.168.1.10 --cert site.cer --json
```

JSON : une entrée par source, avec `source`, `files` et `problems`.

| Propriété de `files` | Description |
|---|---|
| `place`, `file`, `isEntry` | Emplacement, chemin du fichier, et s'il est le premier que le micrologiciel ouvre. |
| `architecture`, `version`, `hash` | Architecture, version de Windows et empreinte Authenticode. |
| `signatures` | Pour chaque signature, `authority`, `signer` et `problem` : autorité, signataire, et raison d'un refus. |
| `svn`, `sbat` | Numéros de version de sécurité de Windows et de shim. |
| `shim` | Chargeur shim qui ouvre ce fichier. |
| `pc` | Pour `2011`, `2023` et `revoked`, `starts` et `reason` : s'il démarre, et pourquoi. |

### `ntlike secureboot loader`

Change le chargeur UEFI d'une clé ou d'un dossier de support avec les fichiers de son propre `boot.wim`.

| Option | Description |
|---|---|
| `--use <CHOIX>` | auto (2023 si `boot.wim` l'a), 2011, 2023, ou both : 2023, et 2011 dans `efi\boot2011`. Obligatoire. |

```powershell
ntlike secureboot loader E:\ --use both
```

Avec `both`, un PC qui ne connaît que 2011 démarre par « Boot from file » de son menu UEFI, sur `efi\boot2011\bootx64.efi`.

### `ntlike secureboot host`

Affiche les certificats, les révocations et l'avancement vers 2023 de cet ordinateur. Les ordinateurs déployés rendent le même état dans leur
[rapport](#ntlike-fog-report-list).

| Option | Description |
|---|---|
| `--json` | Sortie JSON. |
| `-w`, `--workspace <DOSSIER>` | Espace de travail. Par défaut : `C:\NTLike`. |

```powershell
ntlike secureboot host --json
```

### `ntlike secureboot prepare`

Fait une étape de Microsoft sur cet ordinateur ; relancée après un redémarrage, elle reprend où elle en est. Code 11 tant qu'un redémarrage
est nécessaire, 0 quand l'étape est en place, 10 si elle est refusée (ordinateur pas prêt, Windows trop ancien), 4 si Windows ne peut pas la finir :
l'événement affiché dit pourquoi. Voir
[`secureBoot`](presets.md#secureboot--certificats-des-ordinateurs-installés) pour les contrôles faits avant.

| Étape | Effet |
|---|---|
| `deploy` | Certificats et gestionnaire de démarrage de 2023. |
| `revoke` | Révoque « Windows Production PCA 2011 ». Ne se défait pas. |
| `svn` | Numéro de version minimal du gestionnaire de démarrage. Ne se défait pas. |
| `stop` | Annule ce que Windows n'a pas encore fait. |

| Option | Description |
|---|---|
| `--target <CIBLE>` | Refusée : une étape se fait sur l'ordinateur démarré. |
| `-w`, `--workspace <DOSSIER>` | Espace de travail. Par défaut : `C:\NTLike`. |
| `--what-if` | Simule : aucune action n'est exécutée. |
| `-y`, `--yes` | Sans confirmation. |
| `--verbose` | Affiche les actions et la sortie des programmes. |
| `--log <FICHIER>` | Journal ; par défaut dans le dossier `Logs` de l'espace de travail. |

```powershell
ntlike secureboot prepare deploy
ntlike secureboot prepare revoke --what-if
```

## ISO

### `ntlike iso create`

Crée un ISO amorçable à partir d'un dossier de support, avec `oscdimg` (ADK) ou IMAPI2 (Windows). Les fichiers de
démarrage choisis sont copiés de `boot.wim` dans ce dossier ; avec `pca2011`, seulement s'il a le chargeur de 2023.

| Option | Description |
|---|---|
| `--boot <MODE>` | Démarrage : bios-uefi (BIOS et UEFI) ou uefi (UEFI seul). |
| `--certificate <CHOIX>` | Démarrage UEFI : auto (2023 si le support le permet), pca2011, uefica2023 ou both. |
| `--label <ETIQUETTE>` | Étiquette du volume (32 caractères au plus, 15 sans l'ADK). |
| `--log <FICHIER>` | Journal. Par défaut : `Logs\ntlike-<date>.log` dans l'espace de travail. |
| `--no-prompt` | Démarre sans attendre l'appui sur une touche (UEFI). |
| `-o`, `--output <FICHIER>` | ISO à créer (remplacé s'il existe). Obligatoire. |
| `--verbose` | Affiche les actions et la sortie des programmes. |
| `--what-if` | Affiche les actions, sans les exécuter. |
| `-w`, `--workspace <DOSSIER>` | Espace de travail (montage de boot.wim, journaux). |

| `--certificate` | Effet |
|---|---|
| `auto` | Fichiers signés « Windows UEFI CA 2023 » si `boot.wim` les fournit, sinon fichiers d'origine. |
| `pca2011` | Fichiers d'origine ; refusés si le Secure Boot a révoqué le certificat de 2011. |
| `uefica2023` | Fichiers de 2023 imposés ; refusés si le Secure Boot ne connaît pas ce certificat. |
| `both` | Fichiers de 2023, et chargeur de 2011 dans `efi\boot2011` : l'ISO démarre avec 2023, une clé donne le choix. |

```powershell
ntlike iso create D:\Support -o D:\ISO\Win11-perso.iso --label WIN11_PERSO
ntlike iso create D:\Support -o D:\ISO\Win11-perso.iso --boot uefi --certificate uefica2023
```

## Clé USB

### `ntlike usb list`

Liste les clés USB et les cartes SD : numéro du disque, modèle, taille, numéro de série et contenu.

| Option | Description |
|---|---|
| `-a`, `--all` | Tous les disques, internes compris. |
| `--json` | Sortie JSON. |

```powershell
ntlike usb list
ntlike usb list --all --json
```

| Propriété JSON | Contenu |
|---|---|
| `disks[].number` | Numéro à donner à `usb create --disk`. |
| `disks[].model`, `serialNumber`, `bus`, `sizeBytes` | Modèle, numéro de série, raccordement (`USB`, `SD`, `NVMe`…), taille. |
| `disks[].removable` | Clé USB ou carte SD. |
| `disks[].usable` | Faux pour le disque de Windows et pour un disque dynamique : `usb create` les refuse. |
| `disks[].offline`, `readOnly` | Hors connexion, en lecture seule : `usb create` lève ces deux états. |
| `disks[].partitions` | `letter`, `label`, `fileSystem`, `sizeBytes`, `freeBytes` de chaque partition. |


### `ntlike usb create`

Efface un disque et y copie un ISO, de Windows ou de Linux, ou un dossier de support : dossier `Media` de l'espace de travail,
contenu d'un ISO d'installation, ou `NetworkKit\Media` pour le WinPE du kit réseau. La source n'est jamais modifiée.

| Option | Description |
|---|---|
| `--disk <NUMERO>` | Disque à effacer (`ntlike usb list`). Obligatoire. |
| `--label <ETIQUETTE>` | Étiquette du volume, `WINDOWS` par défaut : 11 caractères au plus. |
| `--layout <PARTITIONS>` | Partitions : voir ci-dessous. |
| `--loader <CHOIX>` | Chargeur UEFI d'une clé Windows : auto, 2011, 2023 ou both (2023, et 2011 dans `efi\boot2011`). Par défaut : celui de l'image. |
| `--persistent` | La session live d'Ubuntu garde ses changements sur la clé. |
| `-w`, `--workspace <DOSSIER>` | Espace de travail (fichiers temporaires, journaux). Par défaut : `C:\NTLike`. |
| `-y`, `--yes` | Efface le disque sans confirmation. |
| `--what-if` | Simule la création ; Windows seulement, car le disque est lu. |
| `--verbose` | Affiche les actions et la sortie des programmes. |
| `--log <FICHIER>` | Journal ; par défaut dans le dossier `Logs` de l'espace de travail. |

| `--layout` | Partitions | Démarrage |
|---|---|---|
| `mbr` (par défaut) | MBR, une partition FAT32 | UEFI et BIOS ; UEFI pour Linux |
| `gpt` | GPT, une partition FAT32 | UEFI |
| `ntfs` | MBR, une partition FAT32 de démarrage et une partition NTFS avec tout le contenu | UEFI et BIOS |
| `raw` (par défaut pour une ISO Linux) | celles de l'image, copiée telle quelle | UEFI et BIOS |

Une partition FAT32 a 32 Go au plus, et ses fichiers 4 Go au plus : un `install.wim` plus grand est découpé en `.swm` sur
la clé (`dism /Split-Image`). Un `install.esd` ne se découpe pas : prenez `--layout ntfs`.

`raw` copie aussi un disque brut (`linux.output.disk.format` : `raw`). Un qcow2, un VHDX, un VMDK, un VDI ou un VHD dynamique donnerait une clé
qui ne démarre pas : NTLike le signale.

Windows voit un SSD USB comme un disque fixe : son installation peut ne pas y lire `autounattend.xml`. NTLike le signale aussi.

```powershell
ntlike usb create D:\ISO\Win11.iso --disk 2
ntlike usb create C:\NTLike\Media --disk 2 --layout ntfs --label WIN11 --yes
ntlike usb create D:\ISO\ubuntu-26.04-desktop-amd64.iso --disk 2
ntlike usb create D:\ISO\ubuntu-26.04-desktop-amd64.iso --disk 2 --layout gpt --persistent
```

La place, la taille des fichiers et l'identité du disque (modèle, taille, numéro de série) sont contrôlées avant
l'effacement. Les disques de Windows, de l'image et de l'espace de travail sont refusés. Après un échec ou Ctrl+C, la clé
garde l'étiquette `INACHEVEE` et l'ISO est démonté.

## Secrets

### `ntlike secret protect`

Écrit l'objet JSON à coller dans un preset à la place du secret. Seul le compte Windows qui l'a chiffré, sur le même
ordinateur, pourra le lire.

| Option | Description |
|---|---|
| `--scope <PORTEE>` | CurrentUser : ce compte Windows, sur cet ordinateur. |
| `--stdin` | Lit le secret sur l'entrée standard. |

```powershell
ntlike secret protect
cmd /c "ntlike secret protect --stdin < E:\secret.txt"
```

```json
{ "storage": "protected", "protector": "dpapi-user", "data": "AQAAANCMnd8BFdERjHoAwE…" }
```

Dans Windows PowerShell 5.1, un texte transmis par `|` perd ses accents : redirigez avec `cmd`, comme ci-dessus.

### `ntlike secret check`

Liste les secrets d'un preset et leur disponibilité, jamais leur valeur.

| Option | Description |
|---|---|
| `--decrypt` | Vérifie que les secrets chiffrés sont déchiffrables ici. |
| `--strict` | Un secret en clair donne aussi le code de sortie 3. |
| `--json` | Sortie JSON (propriété, usage, stockage et état de chaque secret). |

```powershell
ntlike secret check poste.ntlike.json --decrypt
ntlike secret check poste.ntlike.json --strict --json
```

JSON : `preset`, `presetFile`, `valid`, et `secrets`, liste d'objets `path`, `purpose`, `storage` (`plain`, `protected`,
`environment`, `prompt`), `variable`, `protector`, `status` (`available`, `unavailable`, `notVerified`, `askedAtBuild`) et
`detail`.

## Outils et version

### `ntlike tools`

`--json` : sortie JSON. Le système Linux affiché est celui [choisi](#choix-du-système-linux).

```powershell
ntlike tools
ntlike tools --json
```

| Propriété JSON | Contenu |
|---|---|
| `system`, `isWindows`, `architecture` | Système. |
| `elevated`, `canElevate` | Console administrateur ; compte capable de l'être. |
| `canBuild` | Cet ordinateur peut construire une image Windows maintenant. |
| `linux` | Système Linux, comme dans [`linux status`](#ntlike-linux-status). |
| `dism`, `systemDism` | DISM retenu et DISM de Windows : `path`, `version`, `source` (`system`, `adk`, `searchPath`). |
| `reg`, `powerShell`, `oscdimg`, `winPEAddon` | Chemins des autres outils. |
| `adk` | ADK : `installed`, `root`, `version`, `winPEAddonVersion`, `winPEArchitectures`, `missing`. |

### `ntlike version`

```powershell
ntlike version
```

## Intégration continue

```powershell
$ErrorActionPreference = 'Stop'

ntlike validate poste.ntlike.json --strict
if ($LASTEXITCODE -ne 0) { throw "Preset refusé (code $LASTEXITCODE)." }

ntlike build poste.ntlike.json --source D:\ISO\Win11.iso --index 6 --iso D:\ISO\Win11-perso.iso --yes --log build.log
switch ($LASTEXITCODE) {
    0       { 'Image construite.' }
    7       { throw 'Image construite, mais des étapes ont échoué : voir build.log.' }
    default { throw "Construction en échec (code $LASTEXITCODE) : voir build.log." }
}
```

- `$ErrorActionPreference` n'arrête pas un script après l'échec d'un programme : testez `$LASTEXITCODE`.
- Les secrets du preset viennent de variables d'environnement (`"storage": "environment"`).
- Après un arrêt brutal de l'agent, `ntlike image mounted --json` signale une image restée montée ;
  `ntlike image unmount --dir <DOSSIER> --discard` puis `ntlike image cleanup` libèrent la place.
