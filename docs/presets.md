# Presets NTLike

Un **preset** décrit, dans un fichier JSON, tout ce que NTLike doit faire d'une image Windows : composants à retirer,
mises à jour et pilotes à intégrer, réglages du registre et des services, fichier de réponses, jonction au domaine,
logiciels à installer, support à produire et intégration au déploiement (FOG, WDS, kit de déploiement réseau WinPE).

Un preset est réutilisable : il ne contient pas les paramètres propres à une construction (fichier ISO ou WIM source,
éditions à traiter, dossier de travail), que l'on choisit au moment de lancer NTLike.

- [Format du fichier](#format-du-fichier)
- [Exemple minimal](#exemple-minimal)
- [Sections](#sections)
- [Chemins et jetons](#chemins-et-jetons)
- [Motifs à jokers](#motifs-à-jokers)
- [Secrets](#secrets)
- [Nom de l'ordinateur](#nom-de-lordinateur)
- [Jonction au domaine](#jonction-au-domaine)
- [Déploiement : FOG, WDS et kit réseau](#déploiement--fog-wds-et-kit-réseau)
- [Modèles fournis](#modèles-fournis)
- [Schéma JSON](#schéma-json)
- [Exemples complets](#exemples-complets)
- [Validation et codes des problèmes](#validation-et-codes-des-problèmes)

## Format du fichier

| Élément | Règle |
|---|---|
| Extension | `.ntlike.json` (par exemple `poste-comptabilite.ntlike.json`). |
| Encodage | UTF‑8, de préférence sans BOM (un BOM est accepté). UTF‑16 et UTF‑32 sont lus s'ils commencent par un BOM. |
| Taille | 16 Mio au plus. |
| Contenu | Un objet JSON (`{ … }`) dont les propriétés sont écrites en *camelCase* (`computerNameMode`, `removeAppx`…). |
| Tolérances à la lecture | Commentaires `// …` et `/* … */`, virgules finales, casse des noms de propriétés et des valeurs (`UefiGpt` = `uefiGpt`), nombres écrits entre guillemets. |
| Valeurs d'énumération | Texte en *camelCase*, par exemple `"diskLayout": "uefiGpt"`. Les cibles d'image se combinent avec des virgules : `"targets": "install, winRE"`. |
| Barres obliques inverses | En JSON, chaque `\` s'écrit `\\` : `"D:\\Pilotes\\Dell"`, `"\\\\serveur\\partage"`. |

### Version du format

La propriété `schemaVersion` indique la version du format (actuellement **1**).

- Absente, la version 1 est supposée (information `NTL-PRESET-013`).
- Plus récente que celle que connaît votre version de NTLike, le preset est refusé (`NTL-PRESET-004`) : mettez NTLike à jour.
- Plus ancienne, le preset est converti en mémoire vers la version actuelle (`NTL-PRESET-012`) ; enregistrez-le de nouveau
  pour conserver la conversion.

### Propriété `$schema`

La propriété facultative `$schema` indique aux éditeurs (Visual Studio Code, par exemple) où trouver le
[schéma JSON](#schéma-json) qui décrit le format, pour la complétion et le contrôle de la saisie. NTLike l'ignore.

```jsonc
{
  "$schema": "../docs/presets.schema.json", // chemin relatif au fichier preset, ou adresse du schéma
  "schemaVersion": 1,
  "name": "Mon preset"
}
```

### Propriétés inconnues et valeurs `null`

- Une propriété inconnue (faute de frappe, propriété d'une autre version) est **signalée** par l'avertissement
  `NTL-PRESET-010`, avec la correction probable (« Vouliez-vous écrire « computerName » ? »), puis ignorée. Elle n'est pas
  conservée si NTLike réenregistre le preset.
- Une valeur `null` là où le modèle n'en accepte pas est ignorée (`NTL-PRESET-011`) : la valeur par défaut est conservée.
- Une propriété écrite deux fois dans le même objet est une erreur (`NTL-PRESET-006`).
- Une erreur de syntaxe ou de type arrête le chargement ; le message donne le chemin de la propriété (par exemple
  `unattend.localAccounts[0].name`), la ligne et la colonne.

### Fichiers enregistrés par NTLike

NTLike écrit les presets de façon reproductible : UTF‑8 sans BOM, fins de ligne LF, indentation de deux espaces, saut de
ligne final, propriétés dans l'ordre du modèle, `schemaVersion` à la version actuelle. Toutes les propriétés sont écrites,
valeurs par défaut comprises, sauf celles qui valent `null`. Les commentaires, la propriété `$schema` et les propriétés
inconnues ne sont pas conservés. L'enregistrement passe par un fichier temporaire : un preset existant n'est jamais laissé
à moitié écrit.

## Exemple minimal

Les propriétés absentes prennent leur valeur par défaut : ce preset se contente d'appliquer deux réglages du registre.

```json
{
  "schemaVersion": 1,
  "name": "Réglages de confidentialité",
  "description": "Télémétrie réduite et extensions de fichiers visibles.",
  "registry": {
    "tweaks": [
      "privacy.disable-telemetry",
      "shell.show-file-extensions"
    ]
  }
}
```

## Sections

| Propriété | Contenu |
|---|---|
| `schemaVersion` | Version du format (voir plus haut). |
| `name`, `description`, `author` | Nom affiché (« Nouveau preset » par défaut), description et auteur. |
| `createdAt`, `modifiedAt` | Dates au format ISO 8601, par exemple `"2026-12-21T10:00:00+01:00"`. |
| `components` | Suppression d'ensembles, d'applications, de capacités, de fonctionnalités, de paquets, de tâches et de fichiers. |
| `features` | Activation de fonctionnalités, ajout de capacités et d'applications provisionnées. |
| `languages` | Langues à ajouter ou à retirer, langue par défaut, WinRE et programme d'installation. |
| `updates` | Intégration de mises à jour (.msu, .cab). |
| `drivers` | Intégration et suppression de pilotes. |
| `registry` | Réglages du catalogue, fichiers .reg et opérations de registre personnalisées. |
| `services` | Mode de démarrage et suppression des services. |
| `settings` | Langue, fuseau horaire, édition, associations d'applications, menu Démarrer, apparence, informations OEM, fichiers à copier. |
| `additions` | Certificats, Wi-Fi, cartes et lecteurs réseau, proxy, pare-feu, variables, services, tâches, raccourcis, polices, imprimantes, stratégies, alimentation. |
| `commands` | Commandes libres exécutées pendant la construction. |
| `unattend` | Fichier de réponses (`autounattend.xml` du support, `unattend.xml` de l'image). |
| `domain` | Groupe de travail ou jonction au domaine. |
| `postSetup` | Logiciels et scripts exécutés après l'installation. |
| `secureBoot` | Certificats Secure Boot des ordinateurs installés. |
| `bootImage` | Images de démarrage (boot.wim) et de récupération (WinRE). |
| `media` | Contenu du support d'installation. |
| `output` | Reconstruction, compression, éditions, découpage, création de l'ISO et du disque virtuel. |
| `build` | Rapport, inventaires, identité et point de reprise de la construction. |
| `trial` | Essai de l'image dans une machine virtuelle. |
| `deployment` | Intégrations FOG (`fog`), WDS (`wds`), kit de déploiement réseau (`network`) et démarrage PXE (`pxe`). |
| `system` | `windows` (par défaut, non écrit) ou `linux`. |
| `linux` | Image Linux : voir [presets-linux.md](presets-linux.md). |

Le [schéma JSON](#schéma-json) donne la liste exhaustive des propriétés, de leurs types et de leurs valeurs par défaut.
Les tableaux ci-dessous les décrivent.

### `components` : suppression de composants

| Propriété | Défaut | Description |
|---|---|---|
| `removeBundles` | `[]` | Ensembles du catalogue retirés en entier : applications, paquets, fichiers, services, tâches et registre (`edge`, `onedrive`) ; liste dans [Ensembles à retirer](#ensembles-à-retirer). |
| `removeAppx` | `[]` | Applications provisionnées à supprimer ; motif comparé au nom affiché puis au nom du paquet (`Microsoft.BingWeather*`). |
| `removeSystemApps` | `[]` | Applications système (`Windows\SystemApps`) à supprimer ; motif comparé au dossier, à la famille et au nom complet. |
| `removeCapabilities` | `[]` | Capacités (fonctionnalités à la demande) à supprimer, par leur identité (`App.StepsRecorder~~~~*`). |
| `disableFeatures` | `[]` | Fonctionnalités facultatives à désactiver (`SMB1Protocol`). |
| `removeFeaturePayload` | `false` | Supprime aussi les fichiers des fonctionnalités désactivées : les réactiver demandera une source. |
| `removePackages` | `[]` | Paquets du magasin de composants à supprimer, par leur identité ; ceux que Windows masque ou dit permanents sont rendus supprimables. |
| `unhidePackages` | `false` | Rend supprimables tous les paquets masqués ou permanents, pas seulement ceux de `removePackages`. |
| `removePaths` | `[]` | Fichiers ou dossiers à supprimer, relatifs à la racine de l'image (`Windows\System32\OneDriveSetup.exe`) ; jokers possibles à chaque niveau (`Windows\Web\*\img*.jpg`). `!Windows\Web\Screen` garde ce dossier quand `Windows\Web` est supprimé. |
| `removeTasks` | `[]` | Tâches planifiées à supprimer, par leur chemin (`\Microsoft\Windows\Application Experience\*`). |
| `disableTasks` | `[]` | Tâches planifiées à désactiver pendant la post-installation ; mêmes motifs. |
| `enableTasks` | `[]` | Tâches planifiées à activer pendant la post-installation ; mêmes motifs. Une tâche aussi dans `disableTasks` est activée. |
| `trimComponentStore` | `false` | Réduit le magasin de composants (`WinSxS`) au strict nécessaire : l'image n'accepte plus ni mise à jour, ni fonctionnalité, ni langue. |
| `protect` | `[]` | Fonctions protégées : un retrait qui leur prendrait quelque chose le laisse en place, le reste est retiré ; liste dans [Fonctions protégées](#fonctions-protégées). |
| `level` | `unlimited` | Limite des retraits : `unlimited` (tout), `keepUpdates` (rien de ce que demandent Windows Update et l'ajout d'une mise à jour ou d'une fonctionnalité) ou `native` (seulement ce que DISM sait retirer). Un ensemble dont `native` laisse des fichiers, applications système, tâches, services ou paquets n'écrit pas non plus ses valeurs de registre et ne désactive pas ses services. |
| `removeAgain` | `false` | Refait ces retraits quand une mise à jour de Windows les a ramenés : tâche planifiée du poste, sans NTLike, avec son journal. FOG la met aussi en place, ou la retire, par snapin (`fog.generateSnapins`). |
| `blockAppsReturn` | `false` | Écrit la stratégie de Microsoft qui interdit le retour des applications retirées (`RemoveDefaultMicrosoftStorePackages`) : ni Windows, ni le Store ne les réinstallent. Windows 11 24H2 (mise à jour d'avril 2026, 26100.8328) et suivants, éditions Entreprise et Éducation ; vaut pour les 26 applications de la liste de Microsoft, sauf celles que le preset installe (`features.addAppx`, `postSetup.software`). |
| `cleanApps` | `false` | Supprime les anciennes versions d'applications que plus rien n'utilise et remplace les fichiers identiques des autres par des liens. Au niveau `native`, seuls ces liens sont faits. |

Un motif précédé de `!` désigne ce qui est conservé, quelle que soit sa place et même si un ensemble le retire :
`["*", "!Microsoft.WindowsStore*"]` retire tout sauf le Store.

### `features` : fonctionnalités, capacités et applications à ajouter

| Propriété | Défaut | Description |
|---|---|---|
| `enableFeatures` | `[]` | Fonctionnalités facultatives à activer, avec leurs dépendances (`NetFx3`). |
| `featureSource` | `{media}\sources\sxs` | Source des fichiers des fonctionnalités (indispensable pour `NetFx3`). |
| `limitAccess` | `true` | N'utilise pas Windows Update pour obtenir les fichiers. |
| `addCapabilities` | `[]` | Capacités à ajouter (`OpenSSH.Server~~~~0.0.1.0`, `Language.Basic~~~fr-FR~0.0.1.0`). |
| `capabilitySource` | — | Dossier ou ISO des capacités (support « Languages and Optional Features »), comme `languages.sources`. |
| `netFx3Installer` | — | Programme d'installation de .NET Framework 3.5, lancé au premier démarrage : à partir de la build 28000, `NetFx3` n'est plus une fonctionnalité. |
| `startSysmon` | `false` | Démarre la surveillance de Sysmon au premier démarrage (`sysmon -i`), avec la fonctionnalité `Sysmon` de Windows 11 et Windows Server 2025. Déjà installé dans l'image, il est seulement démarré. |
| `sysmonConfiguration` | — | Fichier XML de configuration de Sysmon, lu pendant la construction ; absent : configuration d'origine. Un Sysmon déjà installé la reçoit aussi (`sysmon -c`). |
| `addAppx` | `[]` | Applications Appx/MSIX à provisionner : `packagePath`, `dependencyPackagePaths`, `licensePath` (absent : sans licence), `regions`, `enabled`. |

### `languages` : langues

| Propriété | Défaut | Description |
|---|---|---|
| `add` | `[]` | Langues à ajouter (`de-DE`, `ca-ES`). Une langue de base est ajoutée avec un module d'interface qui en dépend. |
| `features` | toutes | Composants ajoutés avec chaque langue, quand elle les a (Windows 10 et suivants) : `basic` (saisie et orthographe), `fonts`, `ocr`, `handwriting`, `textToSpeech`, `speech`. |
| `remove` | `[]` | Langues à retirer, ou motif : `["*", "!fr-FR"]` ne garde que le français. Un motif ne retire ni une langue ajoutée, ni la langue par défaut. |
| `default` | — | Langue par défaut : interface, formats, clavier et programmes non Unicode ; absente : celle de l'image. |
| `retailDefaults` | `false` | La langue par défaut règle aussi le fuseau horaire et le clavier que Microsoft lui associe. |
| `fallback` | — | Langue d'interface de repli. |
| `sources` | `[]` | Dossiers et fichiers ISO où prendre les langues et les fonctionnalités, en plus de `features.capabilitySource`. |
| `download` | `false` | Télécharge l'ISO de Microsoft qui manque, quand son adresse est publique. |
| `recovery` | `false` | Ajoute les langues à WinRE (`bootImage.serviceWinRE`). |
| `setup` | `false` | Ajoute les langues au programme d'installation (`bootImage.enabled`) : boot.wim, `sources` et `lang.ini`. |
| `layout` | `multilingual` | `multilingual` : toutes les langues dans chaque édition ; `imagePerLanguage` : une édition par langue. |
| `keepUnused` | `false` | Empêche Windows de retirer après l'installation les langues que personne n'utilise. |

Les réglages de `settings` et du fichier de réponses sont appliqués après, et l'emportent.

### `updates` et `drivers` : mises à jour et pilotes

| Propriété | Défaut | Description |
|---|---|---|
| `updates.packages` | `[]` | Mises à jour : `path` (fichier .msu ou .cab, ou dossier), `recurse` (`true` : sous-dossiers compris), `targets` (`install`), `kind` (`auto` : type déduit du nom du fichier et de ses dossiers), `order` (ordre imposé), `editions` (toutes : index d'install.wim ou identifiants, `["6", "Enterprise*"]`), `enabled` (`true`). |
| `updates.online` | désactivé | Dernières mises à jour du catalogue Microsoft, cherchées avant chaque construction (voir [ci-dessous](#updatesonline--mises-à-jour-en-ligne)). |
| `updates.autoOrder` | `true` | Ordonne les mises à jour : pile de maintenance, cumulatives de point de contrôle, cumulative, paquet d'activation, autres, .NET. |
| `updates.startComponentCleanup` | `false` | Nettoie le magasin de composants après l'intégration. |
| `updates.resetBase` | `false` | Avec `startComponentCleanup` : image plus petite, mais mises à jour intégrées impossibles à désinstaller. |
| `updates.resetBaseAtFirstStart` | `false` | Le poste installé fait ce nettoyage lui-même, en arrière-plan, dix minutes après l'ouverture de session. Interrompu, il reprend au démarrage suivant ; journal : `ResetBase.log`. |
| `updates.keepServicedImage` | `false` | Garde chaque édition une fois ses retraits, mises à jour et pilotes faits (`{workspace}\Images\Gardees`). La construction suivante repart d'elle si rien de cela n'a changé, ni la source, ni les commandes lancées avant le montage. Une édition dont une étape a échoué, même facultative, n'est pas gardée. |
| `updates.defender.inImage` | `false` | Met à jour la plateforme, le moteur et les définitions de Microsoft Defender dans l'image, si elles y sont plus anciennes. |
| `updates.defender.kit` | téléchargé | Kit de Microsoft : `defender-update-kit-*.zip`, ou le `defender-dism-*.cab` qu'il contient. |
| `updates.defender.atFirstStart` | `false` | Installe les dernières définitions au premier démarrage. |
| `updates.defender.installer` | téléchargé | Fichier `mpam-fe.exe` de Microsoft. |
| `updates.components` | `[]` | Composants publiés à part, ajoutés dans leur dernière version par winget : `appInstaller` (winget) et `terminal` dans l'image ; `windowsAppRuntime`, `powerShell` et `wsl` au premier démarrage. |
| `drivers.sources` | `[]` | Pilotes : `path` (dossier ou fichier .inf), `recurse` (`true`), `targets` (`install`), `enabled`, `label` (libellé libre), `onlyForHardware` (`false` ; `true` : seulement les pilotes du matériel de `drivers.hardware`, pour chaque image à part). |
| `drivers.hardware` | `[]` | Matériel des ordinateurs à servir : fichiers ou dossiers (`.materiel.json` de NTLike, `pnputil /enum-devices`, `Get-PnpDevice` en CSV, `.nfo` de msinfo32). La construction vérifie ensuite que chaque périphérique a un pilote dans l'image. |
| `drivers.skipDuplicates` | `false` | D'un même pilote présent plusieurs fois, n'ajoute que la version la plus récente. |
| `drivers.packs` | `[]` | Packs de pilotes des constructeurs, téléchargés avant la construction (voir [ci-dessous](#driverspacks--packs-des-constructeurs)). |
| `drivers.forceUnsigned` | `false` | Accepte les pilotes non signés (déconseillé). |
| `drivers.skipArchitectureMismatch` | `true` | Ignore les .inf qui ne déclarent pas l'architecture de l'image. |
| `drivers.removeDrivers` | `[]` | Pilotes tiers à supprimer : motif sur le nom publié (`oem*.inf`) ou sur le nom du fichier d'origine. |
| `drivers.removeDriverTargets` | `install` | Images dans lesquelles ces pilotes sont supprimés. |
| `drivers.removeInboxDrivers` | `[]` | Pilotes fournis avec Windows à supprimer : motif sur le nom du .inf (`prn*.inf`). |

`kind` n'est à préciser que si NTLike ne reconnaît pas le paquet : `servicingStack` (pile de maintenance), `cumulative`,
`checkpoint` (point de contrôle, Windows 11 24H2 et suivants), `enablement` (paquet d'activation, ex. 24H2 vers 25H2),
`dotNet`, `safeOS` (récupération), `setupDynamicUpdate` (programme d'installation du support), `oobe` (premier démarrage),
`windowsSecurity` (application Sécurité Windows, installée au premier démarrage), `languagePack`, `featureOnDemand`,
`winPEComponent` ou `other`.

Pendant la construction :

- Un paquet que l'image contient déjà, ou qu'un plus récent y remplace, n'est pas ajouté : le rapport dit « Déjà présent ».
- WinRE reçoit les mises à jour de l'édition d'où il vient. boot.wim et le programme d'installation n'ont qu'une version,
  la plus récente des éditions traitées : ils ne reçoivent pas ce que `editions` réserve à une autre version. Une mise à
  jour du programme d'installation ne remplace que les fichiers plus anciens du support.
- Après l'ajout d'une langue, d'une capacité ou de .NET 3.5, la mise à jour cumulative est ajoutée une seconde fois.
- À la fin, chaque image est relue : le rapport liste les mises à jour installées et nomme celles qui manquent.
- Les fichiers extraits sont gardés pour tous les presets. À chaque nouvelle extraction, ceux qui n'ont pas servi depuis
  60 jours sont effacés, puis les plus anciens au-delà de 20 Go, sauf ceux des dernières 24 heures
  ([`ntlike updates cache`](cli.md#ntlike-updates-cache)).

#### `updates.online` : mises à jour en ligne

Avant chaque construction, NTLike cherche dans le catalogue Microsoft Update les dernières mises à jour de la version de
Windows traitée, télécharge ce qui manque et l'ajoute aux `packages`, sans modifier le preset.

| Propriété | Défaut | Description |
|---|---|---|
| `enabled` | `false` | Active la recherche. |
| `kinds` | tous | Types cherchés : `cumulative`, `dotNet`, `servicingStack` (avant Windows 11 et Windows Server 2022), `safeOS` (seulement si `bootImage.serviceWinRE` est activé) `setupDynamicUpdate` (seulement avec un support) et `oobe` (Windows 11). |
| `includePreviews` | `false` | Accepte les préversions. |
| `build` | `null` | Build à atteindre (`26100.4349`) ou article de sa mise à jour cumulative (`KB5060842`), au lieu du plus récent. Les autres mises à jour sont celles publiées au plus tard le même jour. |
| `folder` | `{workspace}\Updates` | Dossier des fichiers, un sous-dossier par version et architecture (`Windows11-25H2-x64`, ou `Windows11-26100-x64` si l'image ne dit que son build). |

- Chaque fichier est vérifié avec l'empreinte publiée par Microsoft, puis resservi aux constructions suivantes, qui le vérifient de nouveau.
  Un aperçu et `ntlike validate` se contentent de sa taille et de sa date.
- Une mise à jour déjà contenue dans l'image, ou déjà dans `packages`, n'est pas ajoutée.
- Une source qui réunit plusieurs versions donne une recherche par version ; chaque édition reçoit les siennes.
- Support terminé : le plan dit quelles mises à jour existent encore. Celles du support étendu (ESU) ne s'intègrent pas à une image ;
  la dernière qui s'intègre est proposée.
- Sans réseau, la dernière réponse du catalogue et les fichiers déjà téléchargés servent, avec un avertissement ; si un fichier manque, le plan porte une erreur.
  Pour construire sans elles : `enabled` à `false`, ou `ntlike build --no-online-updates`.
- `ntlike validate` ne cherche rien ; `ntlike plan` et `ntlike build --what-if` nomment ce qui serait téléchargé.

#### `drivers.packs` : packs des constructeurs

```json
{
  "schemaVersion": 1,
  "drivers": {
    "packs": [
      { "manufacturer": "Dell", "model": "Latitude 5450", "targets": "install, boot" },
      { "manufacturer": "Lenovo", "identifiers": [ "21ML" ], "osVersion": "11 23H2" },
      { "manufacturer": "Autre", "model": "Portable", "address": "https://exemple.fr/portable.zip" }
    ]
  }
}
```

| Propriété | Défaut | Description |
|---|---|---|
| `manufacturer` | — | `Dell`, `HP`, `Lenovo` ; absent : cherché chez les trois ; un autre nom demande `address`. |
| `model` | — | Nom du modèle, tel que le firmware ou le constructeur l'écrit ; facultatif avec `identifiers`, `address`, ou pour le pack `PE` d'un constructeur. |
| `identifiers` | `[]` | SKU du système (Dell), produit de la carte mère (HP), type de machine (Lenovo) ; ils passent avant le nom. |
| `osVersion` | version de l'image | Version du pack : `11 24H2`, `10`, `PE 11`. |
| `targets` | `install` | Images qui reçoivent les pilotes. |
| `enabled` | `true` | |
| `address` | — | Pack hors catalogue : .cab, .zip, ou .exe d'un des trois constructeurs. |
| `sha256` | — | Empreinte de ce fichier ; obligatoire pour une adresse http ou un .exe. |
| `latest` | `false` | Cherche un pack plus récent à chaque construction ; sinon celui déjà téléchargé ressert sans réseau. |
| `onlyForHardware` | `false` | N'ajoute que les pilotes du matériel de `drivers.hardware`, pour chaque image à part ; sans effet pour les pilotes copiés par FOG. |

- Sans `osVersion`, le pack est celui de la version de l'image, sinon de la version la plus proche avant, avec un avertissement ;
  les images de démarrage reçoivent le pack Windows PE du constructeur, s'il en publie un.
- Les pilotes sont gardés dans `Drivers\<constructeur>\<modèle>\<système>` de l'espace de travail.
- Un pack .exe n'est lancé que si son empreinte est la bonne et si sa signature est valide et au nom du constructeur ; il ne
  s'extrait que sous Windows.
- `ntlike validate` ne cherche rien ; `ntlike plan` et `ntlike build --what-if` nomment ce qui serait téléchargé.

`targets` désigne les images concernées : `install` (image d'installation), `winRE` (environnement de récupération contenu
dans l'image d'installation), `bootWinPE` (boot.wim, index 1), `bootSetup` (boot.wim, index 2, programme d'installation),
`boot` (les deux index de boot.wim), `all` (toutes). Les images de démarrage et de récupération ne sont traitées que si
`bootImage` le demande (voir [`bootImage`](#bootimage-et-output--images-de-démarrage-et-support)). L'image Windows PE du kit
de déploiement réseau reçoit aussi les pilotes (pas les mises à jour) qui visent `bootWinPE`.

### `registry` et `services` : registre et services

| Propriété | Défaut | Description |
|---|---|---|
| `registry.tweaks` | `[]` | Identifiants de réglages du catalogue intégré (`privacy.disable-telemetry`, `shell.show-file-extensions`…). |
| `registry.regFiles` | `[]` | Fichiers .reg à importer. Leurs clés « en ligne » sont traduites vers l'image ; `HKCU` désigne le profil par défaut des nouveaux utilisateurs. |
| `registry.operations` | `[]` | Opérations personnalisées (tableau suivant). |
| `services.changes` | `[]` | Services à modifier : `name` (nom court, par exemple `DiagTrack`) et `startMode` (`disabled` par défaut, `manual`, `automatic`, `automaticDelayed`, `boot`, `system`). |
| `services.remove` | `[]` | Services et pilotes à supprimer de l'image, par leur nom court ; motifs à jokers acceptés. |
| `services.removeDependencies` | `[]` | Services qui démarrent sans un autre, désactivé ou supprimé : `name` (nom court) et `dependencies` (noms courts retirés de `DependOnService`, dans l'image et sur un Windows installé). |

Une opération de registre (`registry.operations[]`) comprend :

| Propriété | Défaut | Description |
|---|---|---|
| `kind` | `setValue` | `setValue`, `deleteValue`, `createKey` ou `deleteKey`. |
| `key` | — | Clé « en ligne » : `HKLM\SOFTWARE\…`, `HKLM\SYSTEM\CurrentControlSet\…`, `HKCU\…` (profil par défaut), `HKU\.DEFAULT\…` ou `HKCR\…`. N'écrivez jamais `ControlSet001` : `CurrentControlSet` est résolu lors de la construction. |
| `name` | — | Nom de la valeur ; absent ou vide : valeur par défaut de la clé. |
| `type` | `dWord` | `string`, `expandString`, `multiString`, `dWord`, `qWord`, `binary` ou `none`. |
| `data` | — | Donnée en texte : nombre décimal ou hexadécimal (`0x…`) pour `dWord` et `qWord`, lignes séparées par `\n` pour `multiString`, octets en hexadécimal (`01,ff,00` ou `01ff00`) pour `binary`. |
| `comment` | — | Commentaire libre. |
| `onlyIfKeyExists` | `false` | N'applique l'opération que si la clé existe déjà (par exemple le réglage d'un service absent de certaines éditions). |
| `sensitive` | `false` | La donnée est un secret (clé de licence, mot de passe d'un agent…) : elle est masquée dans l'aperçu et les journaux, et le script exporté la demande à son lancement. Elle reste en clair dans le preset et dans le registre de l'image. |

### `settings` : paramètres système

| Propriété | Description |
|---|---|
| `allIntl` | Langue d'interface par défaut, paramètres régionaux et clavier en une fois (`fr-FR`). |
| `inputLocale` | Disposition de clavier : `040c:0000040c` (plusieurs séparées par `;`) ou `fr-FR`. |
| `systemLocale`, `userLocale`, `uiLanguage` | Paramètres régionaux du système et de l'utilisateur, langue d'interface (le module linguistique doit être présent dans l'image). |
| `timeZone` | Identifiant Windows du fuseau horaire (`Romance Standard Time` pour Paris ; liste : `tzutil /l`). |
| `edition` | Édition vers laquelle l'image, ou un Windows installé, est convertie (`Professional`) ; une évaluation de Windows Server l'est sur le poste, après l'installation. |
| `productKey` | Clé de produit écrite dans l'image ou installée sur un Windows démarré ; utilisée aussi pour convertir une évaluation (à défaut, clé KMS publique de l'édition). Sur un Windows démarré, une clé publique d'une autre édition la change. |
| `defaultAppAssociations` | Fichier .xml exporté par `dism /Export-DefaultAppAssociations`. |
| `startLayout` | Disposition du menu Démarrer : `LayoutModification.json` (Windows 11) ou `.xml` (Windows 10). |
| `startFolders` | Dossiers montrés à côté du bouton d'alimentation du menu Démarrer de Windows 11 : `settings`, `fileExplorer`, `documents`, `downloads`, `music`, `pictures`, `videos`, `network`, `personalFolder` ; vide : ceux de Windows. |
| `oem` | Informations OEM : `manufacturer`, `model`, `supportUrl`, `supportPhone`, `supportHours`, `supportProvider` (qui assure le support), `supportAppUrl` (adresse de son application), `logoPath` (image .bmp de 120 × 120 pixels). |
| `appearance` | Apparence : `wallpaper` (fond d'écran), `lockScreen` (écran de verrouillage), `userPicture` (image de compte), `enforce` (l'utilisateur ne peut pas les changer ; sans lui, une mise à jour de Windows peut remettre sa propre image). |
| `files` | Fichiers ou dossiers à copier : `source` (ordinateur de construction), `destination` (relative à la racine de l'image ; un dossier se termine par `\`), `targets` (`install`, `winRE`, `bootWinPE`, `bootSetup`), `overwrite` (faux : un fichier déjà présent est gardé), `enabled`. |
| `oemFolder` | Dossier `$OEM$` à fusionner (`$$` : dossier Windows, `$1` : racine du lecteur système). |

### `additions` : ajouts à Windows

| Propriété | Contenu |
|---|---|
| `certificates` | Certificats : `path` (.cer, .crt, .pem, .p7b ou .pfx), `store` (`root`, `intermediateAuthority`, `trustedPublisher`, `trustedPeople`, `disallowed`, `personal`), `password` (secret, .pfx), `enabled`. |
| `wifiProfiles` | Réseaux Wi-Fi : `ssid`, `security` (`open`, `wpa2Personal`, `wpa3Personal`), `key` (secret), `hidden`, `autoConnect`, ou `profileFile` (profil exporté par `netsh wlan export profile key=clear`), `enabled`. |
| `networkAdapters` | Cartes réseau : voir plus bas. |
| `proxy` | Proxy : `server` (`proxy:3128`, ou une adresse par protocole : `http=proxy:3128;https=proxy:3129`), `exceptions` (`*.contoso.com`, `10.*`, `<local>` pour les noms sans point), `autoConfigUrl` (script de configuration automatique), `scope` (`machine` : tous les comptes et les services, sans que l'utilisateur puisse le changer ; `newAccounts` : réglage de départ des nouveaux comptes). |
| `networkDrives` | Lecteurs réseau de tous les utilisateurs : voir plus bas. |
| `hosts` | Lignes du fichier `hosts` : `address`, `names`, `enabled`. |
| `firewallRules` | Règles du pare-feu : `name`, `direction` (`inbound`, `outbound`), `action` (`allow`, `block`), `protocol` (`any`, `tcp`, `udp`, `icmpV4`, `icmpV6`), `localPorts`, `remotePorts`, `remoteAddresses`, `program`, `service`, `profiles` (`domain`, `private`, `public`, `all`), `enabled`. |
| `environmentVariables` | Variables de l'ordinateur : `name`, `value`, `mode` (`set`, `append` pour `Path`, `remove`), `enabled`. |
| `services` | Services créés : `name`, `displayName`, `description`, `commandLine` (programme et ses arguments, ou fichier .sys d'un pilote), `startMode`, `account` (`localSystem`, `localService`, `networkService`), `dependsOn`, `enabled`. Le programme est copié par `settings.files`. |
| `tasks` | Tâches planifiées : `name` (chemin compris), `program`, `arguments`, `trigger` (`startup`, `logon`, `daily`, `weekly`), `time` (`HH:mm`), `runAs` (`system`, `interactiveUser`), `highestPrivileges`, ou `xmlFile` (tâche exportée), `enabled`. |
| `shortcuts` | Raccourcis : `name`, `target` (programme, dossier ou adresse web), `arguments`, `workingDirectory`, `icon`, `location` (`publicDesktop`, `startMenu`, `startup`), `enabled`. |
| `fonts` | Polices (.ttf, .otf, .ttc) ou dossiers de polices. |
| `printers` | Imprimantes : `name` (ou `\\serveur\imprimante`), `host` (adresse IP ou nom), `driverName`, `driverInf`, `enabled`. |
| `policies` | Stratégies locales : `path` (`Registry.pol`, dossier `GroupPolicy` ou sauvegarde d'une GPO), `scope` (`computer`, `user`), `enabled`. |
| `power` | Alimentation : `plan` (`keep`, `balanced`, `highPerformance`, `powerSaver`, `ultimate`), `planFile` (.pow), `displayTimeoutAc`, `displayTimeoutDc`, `sleepTimeoutAc`, `sleepTimeoutDc` (minutes, `0` : jamais), `hibernate`. Un réglage imposé par une stratégie de groupe reste inchangé (avertissement dans le journal). |

Certificats, `hosts`, pare-feu, variables, services, raccourcis, polices, stratégies `Registry.pol` et scripts de stratégie
(démarrage, arrêt, ouverture et fermeture de session) sont écrits dans l'image. Les Préférences d'une GPO, que la stratégie
locale ne prend pas en charge, ne sont pas reprises : un avertissement les nomme.
Fichiers .pfx, Wi-Fi, tâches, imprimantes, alimentation et stratégies de sécurité (`GptTmpl.inf`, `audit.csv`) sont appliqués
pendant la post-installation, avant les logiciels ; les fichiers qui contiennent un secret sont ensuite supprimés du poste.

**Cartes réseau** (`networkAdapters`). Une valeur absente laisse le réglage de Windows.

| Propriété | Contenu |
|---|---|
| `match` | Nom (`Ethernet`), motif du nom ou du modèle (`Intel*`) ou adresse MAC ; absent : première carte connectée. |
| `computers` | Postes concernés : nom, numéro de série ou adresse MAC, motifs acceptés ; vide : tous. |
| `dhcp` | Adresse IPv4 automatique (défaut). Avec `addresses`, la carte a les deux. |
| `addresses`, `gateways`, `dnsServers` | Adresses fixes avec leur préfixe (`192.168.1.10/24`), passerelles et serveurs DNS, IPv4 et IPv6. |
| `dnsSuffix` | Suffixe DNS de la connexion. |
| `metric`, `mtu`, `vlan` | Priorité de la carte (1 à 9999, la plus petite l'emporte), MTU, numéro de VLAN si le pilote le permet. |
| `newName` | Nouveau nom de la carte. |
| `category` | Type du réseau : `keep`, `private`, `public`. |
| `disableIpv6`, `disableNetBios`, `wakeOnLan`, `enabled` | IPv6 et NetBIOS coupés, réveil par le réseau, ligne active. |

Pour un parc entier, le bouton « Importer… » de l'onglet « Cartes » lit un fichier `.csv` d'une ligne par poste. Sa première ligne nomme
les colonnes : `mac`, ou `poste` (nom ou numéro de série), `adresse`, `masque` (`255.255.255.0` ou `24`), `passerelle`, `dns`, `suffixe`, `vlan`.
Avec une adresse MAC, le nom du poste n'est pas repris.

Les lignes sont lues dans l'ordre et une carte ne reçoit que la première qui la désigne. Une adresse fixe ou un nouveau nom ne
sert qu'à une carte, connectée de préférence. Exemple pour deux postes :

```json
{
  "schemaVersion": 1,
  "additions": {
    "networkAdapters": [
      { "match": "00-11-22-33-44-55", "dhcp": false, "addresses": ["192.168.1.10/24"], "gateways": ["192.168.1.1"], "dnsServers": ["192.168.1.2"] },
      { "computers": ["CAISSE-02"], "dhcp": false, "addresses": ["192.168.1.11/24"], "gateways": ["192.168.1.1"], "dnsServers": ["192.168.1.2"] }
    ]
  }
}
```

Comment les cartes sont réglées, selon le déploiement :

| Déploiement | Moyen |
|---|---|
| Fichier de réponses écrit par NTLike : ISO, clé USB, WDS, kit réseau, disque virtuel, image FOG jamais démarrée, sysprep du kit de capture | Le script `C:\Windows\Setup\NTLike\Network\Adapters.ps1`, lancé pendant l'installation (passe specialize), puis au début de la post-installation. |
| Aucun fichier de réponses, ou un fichier personnalisé | Le même script, au début de la post-installation. |
| `domain.mode` à `unattend` | En plus, l'adresse et les serveurs DNS dans le fichier de réponses (`Microsoft-Windows-TCPIP`, `Microsoft-Windows-DNS-Client`), car Windows joint le domaine avant de lancer un script. Seule une carte désignée par son nom exact ou son adresse MAC, sans `computers`, peut y être écrite (`NTL-ADD-238` pour les autres). |

Le script passe avant une jonction faite par la post-installation. Pendant l'installation, il ne connaît le nom d'un poste que
si le fichier de réponses le donne ; un nom posé plus tard par NTLike est connu au second passage, un nom donné par le client FOG
ne l'est pas : désignez alors les postes par leur adresse MAC ou leur numéro de série. Une carte réglée dans la passe specialize
d'un fragment (`unattend.fragments`) garde les réglages du fragment. Journaux : `NetworkAdapters.log`, dans le dossier de
`postSetup.logDirectory`, puis celui de la post-installation.

**Proxy** (`proxy`). Avec `machine`, la stratégie « Paramètres machine de serveur proxy » (`ProxySettingsPerUser`)
est posée dans l'image, puis `netsh winhttp` règle les services pendant la post-installation. Les services ne suivent
`autoConfigUrl` qu'à partir de Windows 11 et de Windows Server 2022. Windows n'enregistre ni compte ni mot de passe de proxy.

**Lecteurs réseau** (`networkDrives`).

| Propriété | Contenu |
|---|---|
| `letter`, `path` | Lettre et dossier partagé (`\\serveur\partage`, `\\serveur\%USERNAME%$`, `%LOGONSERVER%\partage`) ou adresse WebDAV (`https://…`). |
| `label` | Nom affiché dans l'Explorateur, pour un dossier partagé. |
| `account`, `password` | Compte commun et son mot de passe (secret) ; sans compte, chacun se connecte avec le sien. |
| `mode` | `everySession` : à chaque ouverture de session ; `once` : une fois par utilisateur, qui peut ensuite retirer le lecteur. |
| `enabled` | Ligne active. |

La tâche planifiée `\NTLike\NetworkDrives` connecte les lecteurs dans la session de chaque utilisateur, compte créé plus tard et
compte du domaine compris. Elle ne retarde pas l'ouverture de session : elle attend le serveur cinq minutes, et recommence à chaque
connexion à un réseau. Un lecteur réseau déjà connecté sur la même lettre est remplacé, un disque du poste jamais. Journal :
`%LOCALAPPDATA%\NTLike\NetworkDrives.log`. Le mot de passe d'un compte commun est chiffré sur le poste, mais tout utilisateur du
poste peut le retrouver : donnez à ce compte la lecture seule. Il ne peut pas être relu sur une copie du poste faite par une
capture : ajoutez alors les lecteurs avec le compte de chacun.

### `commands` : commandes libres

Liste de commandes exécutées sur l'ordinateur de construction, sans contrôle ni restriction :

| Propriété | Défaut | Description |
|---|---|---|
| `name` | — | Nom affiché. |
| `stage` | `beforeUnmount` | Moment : `beforeBuild`, `sourceReady`, `imageMounted`, `registryLoaded`, `beforeUnmount`, `winREMounted`, `winPEMounted`, `setupMounted`, `mediaReady` ou `afterBuild`. |
| `kind` | `powerShell` | `powerShell`, `cmd` ou `dism` (une ligne d'arguments par appel, `/Image` ajouté pour une image montée). |
| `path`, `content`, `arguments` | — | Script existant et ses arguments, ou contenu. |
| `successExitCodes` | `[0]` | Codes de sortie d'un succès. |
| `continueOnError`, `timeoutMinutes`, `enabled` | `false`, `0`, `true` | Poursuite en cas d'échec, délai maximal (`0` : illimité), activation. |

Le contenu et les arguments acceptent `{mount}`, `{media}`, `{workspace}`, `{output}`, `{temp}`, `{preset}`, et pour une image
montée `{index}`, `{edition}`, `{architecture}` et `{build}`. Variables fournies au script :

| Variable | Valeur |
|---|---|
| `NTLIKE_STAGE` | Moment (`ImageMounted`…). |
| `NTLIKE_WORKSPACE`, `NTLIKE_TEMP`, `NTLIKE_OUTPUT`, `NTLIKE_MEDIA`, `NTLIKE_PRESET` | Dossiers de la construction. |
| `NTLIKE_INSTALL_IMAGE` | Fichier install.wim traité. |
| `NTLIKE_MOUNT`, `NTLIKE_IMAGE_FILE`, `NTLIKE_INDEX` | Image montée. |
| `NTLIKE_EDITION`, `NTLIKE_EDITION_ID`, `NTLIKE_ARCHITECTURE`, `NTLIKE_BUILD` | Édition montée. |
| `NTLIKE_HIVE_SOFTWARE`, `NTLIKE_HIVE_SYSTEM`, `NTLIKE_HIVE_DEFAULT`, `NTLIKE_HIVE_DEFAULTUSER` | `registryLoaded` : clés des ruches chargées (`HKLM\NTLIKE_SOFTWARE`…). |
| `NTLIKE_CONTROLSET` | `registryLoaded` : jeu de contrôle actif (`ControlSet001`). |

### `unattend` : fichier de réponses

| Propriété | Défaut | Description |
|---|---|---|
| `enabled` | `false` | Produit un fichier de réponses. |
| `writeToMedia` | `true` | Écrit `autounattend.xml` à la racine du support (ISO ou clé USB). |
| `embedInImage` | `false` | Copie le fichier dans l'image (`Windows\Panther\unattend.xml`), à la place de celui qu'elle contient. |
| `removeExisting` | `false` | Supprime les fichiers de réponses déjà dans l'image (`Windows\Panther`, `Windows\Panther\Unattend`, `Windows\System32\Sysprep`, racine du disque) et la valeur `UnattendFile` du registre, même sans en créer un. |
| `customAnswerFile` | — | Fichier de réponses personnalisé utilisé tel quel, à la place du fichier généré. |
| `uiLanguage`, `systemLocale`, `userLocale` | `fr-FR` | Langue et paramètres régionaux. |
| `inputLocale` | `040c:0000040c` | Clavier (français AZERTY). |
| `timeZone` | `Romance Standard Time` | Fuseau horaire (identifiant Windows). Vide, comme les langues et le clavier : non écrit, Windows choisit ou demande. |
| `productKey` | — | Clé de produit (`XXXXX-XXXXX-XXXXX-XXXXX-XXXXX`), par exemple une clé d'installation générique. Une clé qui n'est pas publiée par Microsoft (MAK, clé commerciale) rend les fichiers de réponses sensibles et n'est jamais écrite dans celui du client WDS. |
| `autoProductKey` | `true` | Sans `productKey` : insère pour une édition de Windows Server la clé client KMS (GVLK) publiée par Microsoft, qui demande un serveur KMS pour l'activation ; une édition cliente reçoit une clé vide, pour que l'installation ne la demande pas. |
| `editionIndex`, `editionName` | — | Édition à installer (un seul des deux ; l'index est prioritaire), désignée dans l'image **source** ; `editionName` accepte aussi le nouveau nom donné par `output.renames`. NTLike écrit l'index de l'image produite, renumérotée si `output.removeOtherEditions` supprime des éditions. |
| `diskLayout` | `none` | Partitionnement automatique : `none`, `uefiGpt`, `uefiGptWithRecovery`, `biosMbr` ou `biosMbrWithRecovery`. |
| `targetDisk` | `number` | Disque à effacer et à partitionner : voir [Disque cible](#disque-cible). |
| `diskId`, `wipeDisk` | `0`, `true` | Avec la règle `number` seule : numéro du disque à partitionner et effacement préalable. |
| `efiPartitionSizeMb`, `systemPartitionSizeMb`, `recoveryPartitionSizeMb` | `300`, `500`, `1024` | Tailles (Mo) de la partition EFI (UEFI), de la partition système (BIOS) et de la partition de récupération ; reprises par le kit de déploiement réseau. |
| `bypassHardwareRequirements` | `false` | Contourne les vérifications matérielles de Windows 11 (TPM, démarrage sécurisé, mémoire, processeur, stockage). |
| `disableDynamicUpdate` | `false` | Désactive la mise à jour dynamique pendant l'installation. |
| `winPEDriverPaths` | `[]` | Pilotes chargés pendant l'installation (contrôleur de stockage, par exemple). |
| `computerNameMode`, `computerName` | `random`, — | Nom de l'ordinateur : voir [Nom de l'ordinateur](#nom-de-lordinateur). |
| `computerNameAddress`, `computerNameIgnoredAddresses`, `computerNameFallback` | `builtInWiredFirst`, `[]`, `otherIdentifier` | Modèle : carte de référence, adresses ignorées et nom de repli. |
| `registeredOwner`, `registeredOrganization` | — | Propriétaire et organisation enregistrés. |
| `localAccounts` | `[]` | Comptes locaux : `name` (20 caractères au plus), `displayName`, `description`, `password` (secret), `isAdministrator` (`true`). |
| `enableBuiltInAdministrator`, `administratorPassword` | `false`, — | Administrateur intégré et son mot de passe (secret). |
| `autoLogon` | désactivée | Ouverture de session automatique : `enabled`, `username`, `password` (secret), `logonCount` (`1` ; les redémarrages de la post-installation ne comptent pas pour un administrateur), `domain`. |
| `hideOnlineAccountScreens`, `hideLocalAccountScreen`, `hideEulaPage`, `hideOemRegistration` | `true` | Écrans de l'OOBE masqués. |
| `hideWirelessSetup` | si un compte est fourni | Masque la page « Connexion à un réseau », qui arrête sinon l'installation d'un poste sans réseau. |
| `protectYourPc` | `off` | Réglages de confidentialité de l'OOBE : `recommended`, `updatesOnly` ou `off`. |
| `bypassNetworkRequirement` | `false` | Termine l'OOBE sans connexion Internet (BypassNRO, de moins en moins fiable : préférez un compte local). |
| `acceptEula`, `disableCeip`, `skipAutoActivation` | `true`, `true`, `false` | Licence, programme d'amélioration, activation automatique. |
| `enableRemoteDesktop`, `remoteDesktopRequireNla` | `false`, `true` | Bureau à distance ; authentification au niveau du réseau (NLA) exigée, recommandé. |
| `disableUac`, `copyProfile` | `false` | Contrôle de compte d'utilisateur (le désactiver est déconseillé), copie du profil personnalisé vers le profil par défaut (image préparée en mode audit, puis sysprep). |
| `persistAllDeviceInstalls`, `doNotCleanUpNonPresentDevices` | `false` | Généralisation par sysprep : conserve les pilotes installés (postes au matériel identique uniquement) et les périphériques absents. |
| `skipRearm` | `false` | Généralisation par sysprep : ne réinitialise pas l'état d'activation (essais répétés seulement, jamais en production). |
| `winPECommands`, `specializeCommands`, `firstLogonCommands` | `[]` | Commandes : `enabled` (vrai par défaut), `commandLine`, `order`, `description`, `requiresUserInput` (première ouverture de session), `willReboot` (`Never`, `Always`, `OnRequest`). Quand le fichier de réponses est dans l'image ou sur son support, NTLike lance lui-même celles de la première session, après les redémarrages de la post-installation ; un fichier de réponses enregistré à part les contient. |
| `fragments` | `[]` | Composants ajoutés au fichier de réponses : `name`, `pass` (`windowsPE`, `offlineServicing`, `generalize`, `specialize`, `auditSystem`, `auditUser`, `oobeSystem`), `xml` (élément `component`), `enabled`. |
| `hidePasswords` | `true` | Encode les mots de passe des comptes en base64 : c'est un **masquage**, pas un chiffrement. |
| `architecture` | déduite | Architecture des composants (`x86`, `amd64`, `arm64`) ; déduite de l'image si absente. |

Les réglages de Windows PE (partitionnement, contournement matériel, pilotes et commandes de Windows PE) ne s'appliquent
que depuis le support : ils demandent `writeToMedia`.

### `domain` et `postSetup` : domaine et post-installation

| Propriété | Défaut | Description |
|---|---|---|
| `domain.mode` | `none` | Méthode : voir [Jonction au domaine](#jonction-au-domaine). |
| `domain.workgroup` | `WORKGROUP` | Groupe de travail (mode `workgroup`). |
| `domain.domain`, `domain.organizationalUnit` | — | Nom DNS du domaine et unité d'organisation (`OU=Postes,DC=corp,DC=contoso,DC=local`). |
| `domain.username`, `domain.credentialDomain`, `domain.password` | — | Compte de jonction (délégué aux seuls droits de jonction), son domaine s'il diffère, mot de passe (secret). |
| `domain.unsecureJoin`, `domain.machinePassword` | `false`, — | Mode `unattend` : jonction à un compte ordinateur créé à l'avance, sans compte de jonction ; mot de passe éventuel de ce compte ordinateur (secret, en clair dans le fichier de réponses). |
| `domain.offlineBlobFile`, `domain.blobMethod` | —, `unattend` | Fichier produit par `djoin /provision /savefile` et façon de l'appliquer (`unattend` ou `requestOdj`). |
| `domain.retryCount`, `domain.retryDelaySeconds`, `domain.rebootAfterJoin` | `10`, `30`, `true` | Jonction après installation : tentatives (1 à 100), délai entre deux tentatives (0 à 3600 secondes), redémarrage. |
| `domain.checkExistingAccount` | `false` | Jonction après installation : s'arrête si le compte de ce nom appartient à un autre ordinateur (identifiant SMBIOS noté sur le compte). |
| `domain.localAdministrators` | `[]` | Groupes ou comptes du domaine ajoutés aux administrateurs locaux après la jonction : `CORP\Support-Postes`, `support@corp.contoso.local`, ou le nom seul si `domain.domain` est renseigné. |
| `postSetup.software` | `[]` | Logiciels (tableau suivant). |
| `postSetup.scripts` | `[]` | Scripts : `name`, `path` (fichier) ou `content` (texte du script), `kind` (`powerShell`, `cmd`, ou `registry` : texte ou fichier .reg importé par `reg.exe`), `phase`, `arguments`, `order`, `enabled`, `continueOnError`, `timeoutMinutes`, `containsSecret` (arguments et sortie absents des journaux, script supprimé après son exécution), ainsi que `secretArguments`, `workingDirectory`, `conditions`, `restartAfter` et `registryView` décrits plus bas. |
| `postSetup.launch` | `automatic` | Ce qui lance la phase `setupComplete` sur le poste : `automatic` (`SetupComplete.cmd` ou, si Windows l'ignore, un second déclencheur après l'OOBE ; jamais deux fois), `setupComplete` (`SetupComplete.cmd` seul, que Windows ignore avec une clé OEM sauf sur Entreprise et Server), `afterOobe` (sans `SetupComplete.cmd`), `beforeOobe` (pendant l'installation, avant la configuration initiale), `firstLogon` (à la première ouverture de session). |
| `postSetup.waitForNetwork`, `postSetup.networkTimeoutSeconds` | `true`, `300` | Attente du réseau avant les étapes qui en ont besoin (winget, téléchargements, jonction) ; 90 s au plus après une première attente vaine. |
| `postSetup.cleanupAnswerFiles` | `true` | Supprime les copies du fichier de réponses (qui peuvent contenir des secrets) à la fin. Le mot de passe d'une ouverture automatique au nombre limité part après la dernière, même avec `false`. |
| `postSetup.deletePayloadWhenDone` | `true` | Supprime les installateurs copiés dans l'image une fois l'installation terminée. |
| `postSetup.rebootWhenDone` | `false` | Redémarre à la fin de la post-installation. |
| `postSetup.logDirectory` | `C:\Windows\Logs\NTLike` | Dossier des journaux sur le poste installé (chemin local absolu, sans accent). |
| `postSetup.wingetUseClientModule` | `false` | Installe les paquets winget avec le module PowerShell `Microsoft.WinGet.Client`, la méthode que Microsoft prend en charge sous le compte SYSTEM (demande l'accès à PSGallery), avant d'essayer `winget.exe`. |
| `postSetup.chocolateyBootstrapUrl` | `https://community.chocolatey.org/install.ps1` | Script d'installation de Chocolatey, téléchargé si `choco.exe` est absent du poste. |
| `postSetup.maximumRestarts` | `10` | Redémarrages intermédiaires permis (`restartAfter`) dans chaque phase ; au-delà, la suite continue et le redémarrage a lieu à la fin. |
| `postSetup.report.enabled` | `false` | Écrit dans le dossier des journaux le rapport de l'ordinateur (`Report.json`) à la fin du premier démarrage, même après un échec, et le refait tant qu'une étape attend (jonction, nom, logiciel, première session). |
| `postSetup.report.sendToFog` | `true` | Rend ce rapport à FOG par un snapin à part, « NTLike - Rapport - *preset* », produit avec `generateSnapins` et envoyé par la publication, même sans `uploadSnapins`. Sans effet si `deployment.fog.enabled` est faux. |
| `postSetup.report.folder` | — | Dossier partagé (`\\serveur\partage\dossier`) où l'ordinateur dépose son rapport avec son propre compte ; nouvel essai tous les quarts d'heure. |
| `postSetup.report.everyStartup` | `false` | Refait le rapport à chaque démarrage, même quand plus rien n'attend. |
| `postSetup.report.compare` | `false` | Compare aussi Windows au preset, comme [`ntlike host check`](cli.md#ntlike-host-check) : les différences entrent dans le verdict. |
| `postSetup.report.ignoredDevices` | `[]` | Périphériques qui ne comptent pas dans le verdict : nom ou identifiant matériel, `*` et `?` acceptés. |

Un logiciel (`postSetup.software[]`) se décrit explicitement :

| Propriété | Défaut | Description |
|---|---|---|
| `name` | — | Nom affiché dans les journaux. |
| `kind` | `exe` | `msi`, `exe`, `msix`, `winget`, `chocolatey`, `powerShell`, `command` ou `registry` (fichier .reg). |
| `source` | — | Fichier local (copié dans l'image) ou adresse https (téléchargée sur le poste). |
| `copyWholeFolder` | `false` | Copie tout le dossier du fichier source (installateurs en plusieurs fichiers). |
| `arguments` | — | Arguments silencieux (pour `msi`, ajoutés après `/qn /norestart ALLUSERS=1` ; `ALLUSERS` ou `MSIINSTALLPERUSER` donné ici remplace cet `ALLUSERS=1`, et un paquet fait pour un seul utilisateur ne le reçoit pas pendant une session). Ils sont écrits **en clair** dans le journal : un mot de passe ou une clé va dans `secretArguments`. |
| `secretArguments` | — | Arguments secrets ([secret](#secrets)) : remplacent `{secret}` dans `arguments`, ou s'ajoutent à la fin. Absents des journaux de NTLike et de Windows Installer (aucun n'est alors produit), et de la ligne de commande d'un script PowerShell. Pour les autres types, Windows peut enregistrer la ligne de commande (audit des processus, commande qui appelle `powershell.exe`) : le contrôle final de `PostSetup.log` nomme alors son journal. Lus dans un fichier réservé aux administrateurs, supprimé après usage ; en phase `everyUserFirstLogon`, le fichier reste et chaque utilisateur peut le lire. |
| `workingDirectory` | dossier du fichier | Dossier de travail sur le poste (`%ProgramFiles%\Outil`), ou sous-dossier du dossier du fichier. |
| `conditions` | — | Conditions évaluées sur le poste (tableau suivant) ; non remplies, l'élément est ignoré et le journal dit pourquoi. |
| `restartAfter` | `atEnd` | Redémarrage après l'élément : `atEnd` (aucun ; un code 3010 ou 1641 redémarre à la fin), `whenRequested` (si l'élément le demande par 3010 ou 1641), `always` (s'il réussit). La suite reprend ensuite dans l'ordre, sans rejouer ce qui est fait. |
| `registryView` | `bits64` | Vue du Registre où importer un fichier .reg : `bits64` ou `bits32`. |
| `detection` | — | Reconnaît le logiciel (tableau suivant) : déjà présent, il est ignoré ; absent après son installation, l'étape échoue. |
| `embed` | `false` | Récupère pendant la construction ce qui vient d'Internet, pour des postes sans réseau : adresse https, ou paquet winget et ses dépendances (`winget download`, winget nécessaire sur l'ordinateur de construction ; parmi les `arguments`, seuls `--custom` et `--override` s'appliquent). Un échec arrête la construction, sauf avec `continueOnError` : le poste télécharge alors lui-même. Sans effet pour Chocolatey. |
| `snapin` | `withImage` | Avec les snapins FOG (`deployment.fog`) : `withImage` (dans l'image et en snapin), `only` (en snapin seulement, absent de l'image), `never` (dans l'image seulement). Un snapin s'installe une fois par ordinateur, sous le compte SYSTEM, quelle que soit la phase, avec les mêmes conditions, détection, arguments secrets et redémarrages que dans l'image. |
| `sha256` | — | Empreinte SHA-256 attendue du fichier copié ou téléchargé, vérifiée sur le poste avant l'exécution. |
| `packageId`, `version` | — | Identifiant et version du paquet winget ou Chocolatey. |
| `phase` | `setupComplete` | `setupComplete` (une fois, en SYSTEM, avant la première ouverture de session), `firstLogon` (première ouverture de session d'un administrateur, reprise après chaque redémarrage) ou `everyUserFirstLogon` (chaque utilisateur, sans élévation, avant son bureau). Une session ouverte avant la fin de `setupComplete` attend cette phase : `firstLogon` jusqu'au bout, `everyUserFirstLogon` cinq minutes au plus. |
| `successExitCodes` | `[0, 3010, 1641]` | Codes de sortie considérés comme une réussite. |
| `timeoutMinutes`, `continueOnError`, `order`, `enabled` | `30`, `true`, `0`, `true` | Délai maximal (`0` : illimité), poursuite en cas d'échec, ordre, activation. |
| `catalogId` | — | Entrée du catalogue de logiciels dont vient l'élément (information : tout ce qui est exécuté est décrit par les autres propriétés). |

Conditions (`conditions`) : une valeur d'une liste suffit, tout ce qui est renseigné doit être rempli. Les textes acceptent `*` et `?`,
sans tenir compte de la casse.

| Propriété | Comparée avec |
|---|---|
| `architectures` | Architecture de Windows : `x86`, `amd64`, `arm64`. |
| `editions` | `EditionID` du Registre : `Professional`, `Enterprise*`, `Server*`… |
| `minimumBuild`, `maximumBuild` | Numéro de build (`22000` : Windows 11). |
| `manufacturers` | Fabricant du microprogramme (DMI) : `Dell*`, `LENOVO`… |
| `models` | Modèle, famille, référence et nom du produit du microprogramme : `Latitude 5*`, `ThinkPad X1*`… |
| `computerKinds` | `laptop`, `desktop` ou `virtualMachine`, d'après le châssis et le modèle. |
| `computerNames` | Nom de l'ordinateur, un renommage en attente compris : `COMPTA-*`. |

Détection (`detection`) :

| Propriété | Description |
|---|---|
| `kind` | `msi`, `file`, `registry` ou `script`. |
| `productCode` | Code de produit MSI (`{GUID}`), cherché parmi les programmes installés, 64 et 32 bits. |
| `path` | Fichier ou dossier (`%ProgramFiles%\Outil\outil.exe`). |
| `registryKey`, `valueName`, `valueData`, `registryView` | Clé (`HKLM\…`, `HKCU\…`), valeur (absente : la clé suffit) et donnée attendue (absente : n'importe laquelle ; un nombre s'écrit aussi en hexadécimal : `0x80000000`), vue `bits64` ou `bits32`. |
| `minimumVersion` | Version minimale du produit MSI, du fichier ou de la valeur ; sans objet pour un script. |
| `script` | Script PowerShell : le logiciel est présent s'il renvoie 0 et écrit autre chose que « False ». |

### `secureBoot` : certificats des ordinateurs installés

| Propriété | Défaut | Description |
|---|---|---|
| `deploy2023` | `false` | Ajoute les certificats de 2023 au micrologiciel et installe le gestionnaire de démarrage qu'ils signent. |
| `revoke2011` | `false` | Révoque « Windows Production PCA 2011 ». **Ne se défait pas** tant que Secure Boot est actif. |
| `applySvn` | `false` | Applique le numéro de version minimal du gestionnaire de démarrage (SVN). **Ne se défait pas** tant que Secure Boot est actif. |

Ce sont les trois étapes de Microsoft ([KB5025885](https://support.microsoft.com/help/5025885)), dans cet ordre, faites par la tâche
`Secure-Boot-Update` de Windows. Au premier démarrage, chaque étape redémarre l'ordinateur si Windows le demande, puis se vérifie. Avec FOG, chacune
est aussi un snapin à lancer sur les ordinateurs choisis, avec un snapin « arrêt » qui annule ce que Windows n'a pas encore fait.

Avant une étape qui ne se défait pas, le script relit l'ordinateur et s'arrête si les certificats de 2023 et leur gestionnaire de démarrage ne sont pas
tous en place, ou si Windows signale un problème connu du micrologiciel. Il suspend BitLocker pour deux redémarrages ; pour les certificats, seulement
si Windows les a refusés à cause de lui (événement 1032). Un ordinateur sans Secure Boot actif est laissé tel
quel. Une fois 2011 révoqué, un support ou un serveur PXE signé en 2011 ne démarre plus l'ordinateur ; avec une mise à jour
de Windows d'avril 2026 ou après, un gestionnaire de démarrage de SVN inférieur à 5.0 non plus : [`secureboot check`](cli.md#ntlike-secureboot-check)
les montre.

### `bootImage` et `output` : images de démarrage et support

| Propriété | Défaut | Description |
|---|---|---|
| `bootImage.enabled` | `false` | Traite boot.wim (pilotes et mises à jour qui le visent, contournement des vérifications). |
| `bootImage.processWinPE`, `bootImage.processSetup` | `true` | Index 1 (Windows PE) et index 2 (programme d'installation) de boot.wim. |
| `bootImage.bypassHardwareRequirements` | `false` | Contourne les vérifications de Windows 11 dans le programme d'installation (index 2). |
| `bootImage.serviceWinRE` | `false` | Traite l'environnement de récupération (Winre.wim) contenu dans l'image d'installation, même si `bootImage.enabled` vaut `false`. Sur un Windows installé et démarré : son propre WinRE. |
| `output.rebuildImage` | `true` | Réexporte l'image pour récupérer l'espace libéré (recommandé). |
| `output.compression` | `maximum` | `none`, `fast`, `maximum` (WIM standard) ou `recovery` (fichier .esd, plus petit, non montable). |
| `output.removeOtherEditions` | `false` | Supprime les éditions qui n'ont pas été traitées. |
| `output.renames` | `[]` | Éditions à renommer : `index`, `name`, `description`. |
| `output.splitImage`, `output.splitSizeMb` | `false`, `3800` | Découpe l'image en fichiers .swm (clé USB FAT32 et fichiers de plus de 4 Go). |
| `output.createIso`, `output.isoPath` | `false`, — | Crée une ISO ; chemin par défaut : `{workspace}\Output\<preset>.iso`. |
| `output.isoLabel` | `NTLIKE_WIN` | Étiquette du volume (32 caractères au plus ; majuscules, chiffres et « _ » conseillés). |
| `output.isoBootMode`, `output.isoNoPrompt` | `biosAndUefi`, `false` | Démarrage BIOS et UEFI ou UEFI seul (`uefiOnly`) ; démarrage sans « Press any key to boot from CD or DVD ». |
| `output.isoBootCertificate` | `auto` | Certificat Secure Boot des fichiers de démarrage UEFI de l'ISO : « Windows UEFI CA 2023 » si boot.wim fournit ces fichiers, sinon fichiers d'origine (`auto`) ; fichiers d'origine (`pca2011`), pour des postes dont la base Secure Boot n'a pas été mise à jour ; certificat 2023 exigé (`uefiCa2023`) ; 2023, avec le chargeur de 2011 dans `efi\boot2011` (`both`) : une ISO n'en démarre qu'un, une clé donne le choix. |

Le disque virtuel (`output.virtualDisk`) se règle par `enabled`, `path` (par défaut `{output}\<preset>.vhdx`), `sizeGb`
(`64`), `fixedSize` (taille fixe), `editionIndex` (édition appliquée, dans l'image produite) et `recoveryPartition`.

### `media` : contenu du support

| Propriété | Défaut | Description |
|---|---|---|
| `files` | `[]` | Fichiers ou dossiers copiés sur le support : `source`, `destination` (relative à sa racine ; un dossier se termine par `\`), `enabled`. |
| `removePaths` | `[]` | Fichiers ou dossiers retirés du support ; jokers dans le dernier élément (`support\*`) ; `!support\logging` garde ce dossier. |
| `editionConfig` | — | Fichier `sources\ei.cfg` : `editionId` (édition imposée), `channel` (`retail`, `oem`, `volume`), `volumeLicense`. |
| `setupProductKey` | — | Clé écrite dans `sources\PID.txt`. |

### `build` : construction

| Propriété | Défaut | Description |
|---|---|---|
| `report` | `true` | Écrit `<preset>.rapport.html` et `<preset>.rapport.json` à côté du résultat. |
| `inventory` | `true` | Windows : relève le contenu de chaque édition à son ouverture et avant sa fermeture, pour le rapport. |
| `imageIdentity` | `true` | Écrit dans l'image l'identifiant de la construction, le nom du preset, la date et la version de NTLike : `HKLM\SOFTWARE\NTLike\Build`, ou `/etc/ntlike-build` sous Linux. |
| `resumePoint` | `none` | Windows : point de reprise gardé après les mises à jour de chaque édition. `commit` les enregistre dans install.wim (quelques minutes) ; `copy` garde en plus une copie du fichier (sa taille en espace libre). |

### `trial` : essai dans une machine virtuelle

Lu par `ntlike trial` et par la page Essai. Rien de ceci ne change l'image.

| Propriété | Défaut | Description |
|---|---|---|
| `scenarios` | `[]` | Scénarios, chacun dans sa machine ; vide = `normal`. `twoDisks` : un second disque, plein, doit rester intact. `powerCut` : courant coupé pendant le premier démarrage. `reinstall` : l'image est installée une seconde fois. `maintenance` : une mise à jour et une capacité sont ajoutées au système installé. Linux : `normal` seulement. |
| `memoryMb`, `processors`, `diskSizeGb` | `4096`, `2`, `80` | Machine virtuelle. Un disque virtuel déjà fait garde sa taille. |
| `secureBoot` | `auto` | `auto` (selon l'image), `windows`, `microsoftUefiCa` ou `off`. |
| `tpm` | `true` | Puce TPM 2.0 virtuelle. |
| `switch` | — | Commutateur Hyper-V. Absent = réseau isolé : domaine, logiciels à télécharger et activation ne sont pas contrôlés. |
| `timeoutMinutes` | `180` | Durée maximale d'un scénario, sans le contrôle dans la machine (45 min au plus). |
| `keepMachine` | `false` | Garde la machine à la fin. |
| `ignoredChecks` | `[]` | Contrôles sans effet sur le résultat : nom ou partie, `*` et `?` acceptés. |
| `update` | — | `maintenance` : fichier .msu ou .cab à installer. |
| `capability`, `capabilitySource` | — | `maintenance` : capacité à ajouter, et l'ISO des fonctionnalités qui la contient (sans elle, Windows Update). |

### `deployment` : FOG, WDS et kit réseau

| Propriété | Défaut | Description |
|---|---|---|
| `fog.enabled`, `fog.serverUrl` | `false`, `http://fog-server/fog` | Intégration FOG et adresse de son interface web : indiquez la vôtre, en https (supposé si l'adresse n'a pas de schéma). |
| `fog.apiToken`, `fog.userToken` | — | Jetons de l'API FOG (secrets) : jeton `fog_…` dans `apiToken`, ou les deux jetons de l'API historique. |
| `fog.oAuthClientId`, `fog.oAuthClientSecret`, `fog.oAuthScope` | — | Client OAuth 2 de l'API (secret) et portées demandées, séparées par des espaces (`host.view host.task` ; absentes : celles du client). |
| `fog.authMode` | `auto` | Authentification à l'API, déduite des valeurs renseignées ; sinon `bearerToken`, `oAuthClientCredentials` ou `legacyTokens`. |
| `fog.allowInsecureHttp`, `fog.ignoreCertificateErrors` | `false` | Envoi des identifiants en http, erreurs de certificat ignorées (déconseillés). |
| `fog.caFingerprint`, `fog.caCertificatePath` | — | Autorité de certification de FOG : empreinte SHA-256, qui épingle le certificat du serveur (NTLike et agent), et fichier du certificat copié dans l'image pour l'agent. |
| `fog.installClient`, `fog.clientKind` | `true`, `agent` | Client FOG installé dans l'image : agent FOG (`agent`, recommandé par FOG 1.8) ou client historique FOGService (`legacy`). |
| `fog.clientMsiPath`, `fog.clientDownloadUrl`, `fog.clientMsiSha256` | — | Paquet du client, **à fournir** : fichier .msi copié dans l'image, ou adresse https d'où le poste le télécharge pendant la post-installation ; empreinte SHA-256 vérifiée avant l'installation (obligatoire avec une adresse http). Linux : programme `fog-agent-linux-…` des versions publiées de l'agent, téléchargé pendant la construction, ou `SmartInstaller.exe` du serveur (`…/client/download.php?smartinstaller`) pour le client historique, installé avec Mono au premier démarrage. |
| `fog.agentEnrollmentToken` | — | Jeton d'inscription de l'agent (secret) : approuve automatiquement les postes dans FOG. |
| `fog.clientServerAddress`, `fog.clientHttps`, `fog.clientTray` | —, `false`, `false` | Nom ou adresse IP du serveur pour le client (absent : celui de `serverUrl`), https même si `serverUrl` est en http, icône de notification (client historique). |
| `fog.delayClientUntilSetupComplete` | `true` | Installe le client en dernier ; avec le kit de capture, désactive son service avant sysprep et le réactive au premier démarrage de chaque poste (évite un renommage ou une jonction prématurés). |
| `fog.imageName`, `fog.imagePath`, `fog.osId`, `fog.imageTypeId`, `fog.partitionTypeId`, `fog.storageGroupId` | — | Définition de l'image dans FOG (nom de 40 caractères au plus, dossier, système, type d'image, type de partition, groupe de stockage). |
| `fog.imageCompression` | — | Compression de la capture, de 0 à 22 ; — = réglage du serveur. |
| `fog.generateCaptureKit` | `true` | Kit de capture : fichier de réponses de sysprep et script de préparation (client, tâche de capture par l'API, sysprep). |
| `fog.generateIpxeMenu`, `fog.generateSnapins` | `false` | Entrée de menu iPXE qui démarre le kit réseau ; snapins FOG créés à partir des logiciels de post-installation. |
| `fog.ipxeFilesBaseUrl` | `${boot-url}/ntlike` | Adresse du dossier qui publie les fichiers du kit (`BCD`, `boot.sdi`, `boot.wim`) ; par défaut, dossier `ntlike` à la racine web de FOG. |
| `fog.ipxeMenuEntryName`, `fog.ipxeMenuDescription` | `ntlike.winpe`, `NTLike WinPE` | Nom de l'entrée dans FOG (unique) et libellé affiché par iPXE (sans accent de préférence). |
| `fog.publish.enabled` | `false` | Publie sur le serveur FOG à la fin de la construction. |
| `fog.publish.createImage`, `fog.publish.uploadSnapins`, `fog.publish.uploadWinPE` | `true`, `false`, `false` | Crée ou met à jour l'image, les snapins (fichiers compris), le WinPE du kit réseau et son entrée dans le menu PXE. Sans `createImage`, une image absente est quand même créée si la capture d'un Windows doit la remplir et qu'une inscription ou un groupe la demande. |
| `fog.publish.activeDirectoryDefaults` | `false` | Écrit dans FOG les valeurs Active Directory de `domain`. |
| `fog.publish.groups` | `[]` | Groupes créés s'ils manquent ; leurs hôtes reçoivent l'image et les snapins. |
| `fog.publish.targetDisk` | `number` | Disque des hôtes de ces groupes, des postes importés d'un CSV et de ceux qui s'inscrivent avec l'extension : voir [Disque cible](#disque-cible). `number` ne change rien aux fiches : FOG choisit, sauf pour un hôte qui garde une règle publiée avant, ce qui est signalé. |
| `fog.publish.groupKernelArguments` | — | Arguments du noyau de FOG donnés à ces groupes et à chacun de leurs hôtes : FOG n'applique pas au poste ceux de son groupe. Les autres arguments d'un hôte restent. |
| `fog.publish.groupActiveDirectory` | `false` | Donne aux hôtes de ces groupes la jonction au domaine de `domain`, faite par le client FOG. |
| `fog.publish.userName`, `fog.publish.password` | — | Compte de l'interface web de FOG, pour ce que l'API ne permet pas : envoyer un WinPE et donner des groupes à un profil d'inscription. |
| `fog.registration.enabled`, `fog.registration.slug`, `fog.registration.name` | `false`, `ntlike`, — | Profil d'inscription : un poste inconnu qui démarre par le réseau s'inscrit et se déploie sans intervention. |
| `fog.registration.nameMask`, `fog.registration.nextNumber` | `PC-{SYSSERIAL}`, `1` | Nom des postes : `{SYSSERIAL}` (numéro de série), `***` (numéro à trois chiffres) ou `MAC` ; premier numéro. Un nom avec `*` crée un profil d'inscription ; les autres emploient l'inscription rapide de FOG. |
| `fog.registration.deployImmediately`, `fog.registration.addMenuEntry`, `fog.registration.defaultForUnknownHosts` | `true`, `true`, `false` | Déploie l'image après l'inscription ; entrée du menu PXE ; entrée choisie par défaut, sans aucune touche. |
| `fog.registration.groups` | `[]` | Groupes rejoints par le poste. |
| `fog.registration.useFirmwareProductKey`, `fog.registration.productKey` | `false`, — | Enregistre sur l'hôte la clé de produit du firmware ; FOG n'accepte pas d'autre clé à l'inscription. |
| `fog.registration.plugin.enabled` | `false` | Extension « ntlike » du serveur FOG, installée par SSH à la publication : à l'inscription automatique, elle calcule le nom avec les jetons de Windows (`nameMask` `UC{MAC:12}`, `PC-{SERIAL:8}`), refuse un nom déjà pris et complète l'hôte. |
| `fog.registration.plugin.images`, `fog.registration.plugin.groups` | `[]` | Images et groupes concernés, en plus de l'image publiée et des groupes de l'inscription. |
| `fog.registration.plugin.joinDomain`, `fog.registration.plugin.enforce`, `fog.registration.plugin.primaryDisk` | `true`, `true`, — | Donne le domaine et l'unité quand le client FOG fait la jonction (compte des réglages de FOG, aucun secret dans l'extension) ; nom et domaine appliqués même session ouverte ; disque principal pour FOS (`/dev/nvme0n1`) ; vide, la règle `fog.publish.targetDisk`. |
| `fog.registration.smbiosIdentity` | — | Réglage `FOG_HOST_IDENTIFY_SMBIOS` du serveur : `off`, `log`, `enforce` ou `register` (un ordinateur neuf sur un dock déjà connu s'inscrit à part) ; absent = inchangé. |
| `fog.menu.enabled`, `fog.menu.timeoutSeconds`, `fog.menu.defaultEntry` | `false`, —, — | Applique les réglages du menu PXE : durée d'affichage et entrée par défaut. |
| `fog.menu.hidden`, `fog.menu.hiddenTimeoutSeconds`, `fog.menu.noMenu` | — | Menu masqué et attente de la touche qui l'affiche ; aucun menu pour un poste inscrit : sans tâche, il démarre sur son disque. |
| `fog.menu.biosExitType`, `fog.menu.efiExitType` | — | Méthode de démarrage sur le disque en BIOS et en UEFI (`sanboot`, `grub`, `grub_first_hdd`, `grub_first_cdrom`, `grub_first_found_windows`, `refind_efi`, `exit`). |
| `fog.capture.enabled`, `fog.capture.method` | `false`, — | Image FOG faite par la construction. `machine` : FOS capture une machine Hyper-V jetable, sans sysprep (Windows par défaut). `direct` : l'ordinateur qui construit écrit les fichiers de l'image et les envoie par SSH, sans machine ni FOS (Linux par défaut ; Windows : à partir du disque virtuel, avec le système Linux de NTLike). |
| `fog.capture.hostName`, `fog.capture.virtualSwitch` | `NTLIKE-CAPTURE`, — | Machine : hôte FOG ; commutateur relié au réseau de FOG (absent : premier commutateur externe). |
| `fog.capture.memoryMb`, `fog.capture.diskSizeGb`, `fog.capture.editionIndex` | `4096`, `40`, — | Mémoire de la machine, taille du disque ; édition de Windows mise dans l'image. |
| `fog.capture.timeoutMinutes`, `fog.capture.removeWhenDone` | `120`, `true` | Machine : délai maximal ; suppression de la machine et de l'hôte à la fin. |
| `fog.capture.variant` | — | Linux : variante mise dans l'image, par son nom ou son identifiant (absent : la première). |
| `fog.capture.fileSystem`, `fog.capture.swapMb` | `ext4`, `0` | Linux : système de fichiers de la racine (`ext4`, `xfs`, `btrfs`) ; partition d'échange, en Mo. La racine prend toute la place du disque déployé. |
| `fog.capture.ssh.enabled`, `fog.capture.ssh.host`, `fog.capture.ssh.port` | `false`, —, `22` | Méthode directe : accès SSH au nœud de stockage qui garde l'image, quand ce n'est pas le serveur FOG (sinon : `fog.ssh`). Sans `host`, l'adresse du nœud dans FOG. |
| `fog.capture.ssh.userName`, `fog.capture.ssh.password`, `fog.capture.ssh.keyFile`, `fog.capture.ssh.hostKeyFingerprint` | — | Comme dans `fog.ssh`, pour ce nœud. |
| `fog.linuxHostName` | `true` | Linux : le nom du poste dans FOG est écrit dans le système à chaque déploiement, par un script de FOS installé sur le serveur avec l'accès SSH (sinon à lancer : `{output}\FOG\HostName\install.sh`). Sans effet si FOG_CHANGE_HOSTNAME_EARLY est coupé. |
| `fog.modelDrivers.enabled`, `fog.modelDrivers.serverDirectory` | `false`, `/images/drivers` | Pilotes copiés par FOG au déploiement d'après le modèle du poste ; dossier sur le serveur. |
| `fog.modelDrivers.models` | `[]` | Modèles : `model` (nom annoncé par le poste), `match` (`exact`, `prefix`, `contains`), `path` (dossier des .inf), `pack` (pack du constructeur, utilisé quand `path` est vide : `manufacturer`, `model`, `identifiers`, `osVersion`, `address`, `sha256`, `latest`, `enabled`, comme dans [`drivers.packs`](#driverspacks--packs-des-constructeurs) ; `targets` et `onlyForHardware` y sont sans effet), `enabled`. |
| `fog.ssh.enabled`, `fog.ssh.host`, `fog.ssh.port` | `false`, —, `22` | Accès SSH au serveur FOG, pour les fichiers que son API n'accepte pas. |
| `fog.ssh.userName`, `fog.ssh.password`, `fog.ssh.keyFile` | — | Compte, mot de passe (secret) ou clé privée, dont le mot de passe est alors la phrase secrète. |
| `fog.ssh.hostKeyFingerprint` | — | Empreinte de la clé du serveur (`SHA256:…`), exigée pour se connecter. |
| `pxe.enabled`, `pxe.dhcpServers` | `false`, `windows, dnsmasqProxy` | Configurations écrites dans `{output}\PXE` : `windows`, `isc`, `kea`, `dnsmasqProxy` (sans toucher au serveur DHCP) et `wds` (iPXE servi par WDS : `Set-NtlikeWdsBoot.ps1`). |
| `pxe.serverAddress`, `pxe.subnet`, `pxe.subnetMask` | —, —, `255.255.255.0` | Adresse IP ou nom du serveur TFTP (absente : serveur FOG ; pour WDS seul, l'hôte de l'adresse web du script suffit) et étendue concernée. |
| `pxe.rangeStart`, `pxe.rangeEnd`, `pxe.gateway`, `pxe.dnsServers` | —, —, —, `[]` | Plage distribuée, passerelle et DNS : avec `subnet`, ISC dhcpd et Kea reçoivent une configuration complète au lieu d'un extrait. |
| `pxe.biosBootFile`, `pxe.uefiX64BootFile`, `pxe.uefiX86BootFile`, `pxe.uefiArm64BootFile` | `undionly.kkpxe`, —, —, — | Fichier de démarrage par type de poste (absent : celui du serveur FOG) ; un texte vide retire ce type. |
| `pxe.ipxeBootFile`, `pxe.httpBootUrl` | `default.ipxe`, — | Script donné à iPXE une fois chargé ; adresse web des mêmes fichiers pour le démarrage HTTP des postes UEFI. |
| `pxe.wds.bootFiles` | — | Programmes iPXE pour WDS : dossier, archive (.zip, .tar.gz) ou adresse http, https, tftp (absent : ceux du serveur FOG du preset, sinon ceux que FOG publie sur GitHub). wimboot, s'il y manque, vient de son éditeur. |
| `pxe.wds.menuSeconds`, `pxe.wds.defaultEntry` | `10`, `script` | Durée du menu qu'iPXE montre (`0` : sans fin, `null` : aucun menu) ; entrée démarrée sans choix : `script` (`ipxeBootFile`, ou l'image Linux), `windows` ou `disk`. |
| `pxe.wds.windowsEntry`, `pxe.wds.diskEntry` | `true` | Entrées du menu qui démarrent les images de WDS et le disque du poste. |
| `pxe.wds.iis`, `pxe.wds.webFolder` | `false`, — | Publie par IIS, sur le serveur WDS, ses images de démarrage et le dossier de l'adresse web (absent : celui de l'image, à côté du script). |
| `pxe.linux.enabled`, `pxe.linux.source` | `false`, `http` | Linux : prépare l'installation par le réseau de l'ISO produite, script `boot.ipxe` compris. Système lu par `http` (une image Ubuntu entière tient alors dans la mémoire du poste) ou `nfs`. Implicite avec `fog.generateIpxeMenu`, dont l'entrée charge ce script. |
| `pxe.linux.url`, `pxe.linux.nfsPath` | — | Adresse web du dossier servi (absente : `http://SERVEUR/ntlike/NOM`) ; partage NFS (absent : `SERVEUR:/images/ntlike/NOM`). |
| `pxe.linux.publish`, `pxe.linux.serverFolder`, `pxe.linux.folder` | `true`, —, — | Envoi au serveur par `fog.ssh` ; dossier du serveur (absent : `ntlike/NOM` sous la racine web de FOG) ; dossier de l'ordinateur ou partage (sans envoi : `{output}\PXE\NOM`). |
| `pxe.linux.entry`, `pxe.linux.menuSeconds` | — | Entrée du menu de l'image à démarrer, par son titre (`*` et `?` admis) ; durée d'un menu de toutes ses entrées (`0` : sans fin, absent : aucun menu). |
| `pxe.linux.kernelParameters`, `pxe.linux.removeKernelParameters` | `[]` | Paramètres du noyau ajoutés et retirés (`*` et `?` admis). |
| `pxe.linux.bootFiles` | — | Installeur Debian : dossier ou adresse de `linux` et `initrd.gz` prévus pour le réseau (absent : ceux de l'image, sinon ceux de la distribution). |
| `pxe.linux.fogHostName` | `true` | Le système installé prend le nom de son hôte dans FOG. |
| `pxe.linux.machines` | `[]` | Postes reconnus à leur adresse : `mac`, `name` (nom donné au système), `entry`, `kernelParameters`. |
| `wds.enabled`, `wds.server`, `wds.useRemoting` | `false`, —, `false` | Intégration WDS, serveur (vide : serveur local), exécution à distance. |
| `wds.imageGroup`, `wds.installImageName`, `wds.installImageDescription` | `NTLike`, —, — | Groupe d'images et nom de l'image d'installation dans WDS. |
| `wds.importInstallImage`, `wds.installImageIndex` | `true`, — | Importe l'image d'installation produite ; index dans l'image **produite** (absent : première édition traitée). |
| `wds.attachUnattend`, `wds.attachUnattendSecrets` | `true`, `false` | Associe le fichier de réponses à l'image d'installation (`ImageUnattend.xml`), sauf s'il est déjà intégré à l'image ; s'il contient des mots de passe, seulement avec `attachUnattendSecrets`. |
| `wds.importBootImage`, `wds.bootImagePath`, `wds.bootImageName` | `false`, —, — | Importe une image de démarrage : WinPE du kit de déploiement réseau par défaut, ou un autre fichier .wim. |
| `wds.stagingPath` | `C:\NTLikeStaging` | Dossier local du serveur WDS où les images sont copiées avant l'import. |
| `wds.configureClientUnattend`, `wds.includeBiosClients`, `wds.allowHandsFreeOverride` | `false` | Fichier de réponses client WDS (mode « mains libres »), associé aussi aux clients BIOS x64, et réactivation de ce mode sur le serveur : voir [WDS](#wds). |
| `wds.clientDomain`, `wds.clientUsername`, `wds.clientPassword` | — | Compte du client WDS, écrit dans son fichier de réponses seulement avec `allowHandsFreeOverride` ; sinon le client le demande. |
| `wds.runImport` | `false` | Exécute l'import depuis NTLike (sinon seuls les scripts sont produits) ; un autre serveur est atteint par PowerShell à distance. |
| `upgrade.enabled`, `upgrade.media` | `false`, — | Snapin FOG « NTLike - Mise à niveau - *preset* », jamais associé à un groupe : à lancer sur les ordinateurs choisis. Il garde applications et fichiers. Support : partage, dossier ou `.iso`, vu de l'ordinateur et lisible par son compte. Sert aussi à [`ntlike host upgrade`](cli.md#ntlike-host-upgrade). |
| `upgrade.downloads`, `upgrade.bitLocker` | `enable`, `tryKeepActive` | Ce que Setup télécharge (`enable`, `disable`, `noDrivers`, `noLcu`, `noDriversNoLcu`) et protection BitLocker pendant la mise à niveau (`tryKeepActive`, `alwaysSuspend`, `forceKeepActive`). |
| `upgrade.applyPreset`, `upgrade.applyToUsers` | `true`, `false` | Applique le preset au nouveau Windows, avant l'ouverture de session ; avec les réglages personnels des comptes existants. Les logiciels, les mises à jour, les pilotes et les applications ajoutées n'en font pas partie. |
| `upgrade.ignoreWarnings`, `upgrade.allowUnsupportedHardware` | `false` | Passe les avertissements de compatibilité de Setup ; accepte un ordinateur sans TPM 2.0, Secure Boot ou processeur pris en charge. |
| `upgrade.arguments` | — | Arguments de plus pour `setup.exe` (`/InstallDrivers \\serveur\pilotes`). |
| `network.enabled`, `network.sharePath` | `false`, `\\serveur\NTLikeDeploy$` | Kit de déploiement réseau et partage qui contient les images. |
| `network.shareUser`, `network.sharePassword` | — | Compte de lecture du partage (`DOMAINE\compte`) et son mot de passe (secret). Sans `embedSharePassword`, le mot de passe est demandé à chaque démarrage du kit. |
| `network.embedSharePassword` | `false` | Intègre ce mot de passe au WinPE, **en clair** : quiconque obtient le kit ou démarre un poste en PXE peut le lire. |
| `network.diskLayout` | `uefiGpt` | Partitionnement du disque du poste (effacé), avec les dispositions et les tailles de `unattend`. |
| `network.targetDisk`, `network.diskId` | `number`, `0` | Disque à effacer : voir [Disque cible](#disque-cible) ; son numéro avec la règle `number`. |
| `network.confirmBeforeWipe` | `true` | Demande de taper `OUI` avant d'effacer le disque. Avec `false`, seulement si le disque à effacer n'est pas certain : voir [Kit de déploiement réseau](#kit-de-déploiement-réseau). |
| `network.autoDetectFirmware` | `false` | Choisit GPT ou MBR d'après le mode de démarrage du poste (UEFI ou BIOS), au lieu de s'arrêter s'il ne correspond pas à `diskLayout`. |
| `network.driversByModel`, `network.autoReboot` | `true` | Pilotes du dossier `Drivers\<Modèle>` du modèle détecté ; redémarrage à la fin. |
| `network.collectHardware` | `false` | Écrit le matériel de chaque poste dans `Materiel` du partage, avant l'installation : fichiers à donner à [`drivers.hardware`](#updates-et-drivers--mises-à-jour-et-pilotes). Le compte du partage doit pouvoir y écrire. |
| `network.kitImageSource` | `auto` | Origine du WinPE : ADK s'il est installé, sinon boot.wim du support (`auto`) ; `adk`, `mediaBootImage` ou `none` (scripts et instructions seulement). |
| `network.winPEOptionalComponents` | `[]` | Composants facultatifs de l'ADK à ajouter au WinPE (`WinPE-WMI`). NTLike ajoute de lui-même ceux dont le kit a besoin (`confirmBeforeWipe` à `false`, `useBootEx`). |
| `network.keyboardLayout`, `network.networkTimeoutSeconds` | —, `120` | Clavier du WinPE (`040c:0000040c` ; absent : celui du fichier de réponses) et attente du réseau (10 à 3600 secondes). |
| `network.bootCertificate` | `auto` | Chargeur UEFI du support et de l'ISO du kit, pris dans son boot.wim : ceux de l'ADK ou du support d'origine (`auto`), `pca2011`, `uefiCa2023` ou `both`, comme `output.isoBootCertificate`. |
| `network.forceBootEx` | `false` | Avec `useBootEx` : fichiers de 2023 sur tout ordinateur, sans lire son micrologiciel. |
| `network.useBootEx` | `false` | Écrit des fichiers de démarrage signés « Windows UEFI CA 2023 » si l'image les contient et si le micrologiciel du poste accepte ce certificat. |
| `network.stageImage`, `network.publishToShare` | `true`, `false` | Copie l'image produite dans le contenu du partage préparé par NTLike (`Output\NetworkKit\Share`) ; copie ce contenu vers `sharePath` à la fin de la construction. |
| `network.imageFileName`, `network.imageIndex` | `Images\install.wim`, `1` | Fichier image (relatif au partage) et index à appliquer, dans l'image **produite** (renumérotée si `output.removeOtherEditions` supprime des éditions). |

### Disque cible

La même règle, `targetDisk`, sert au fichier de réponses (`unattend`), au kit réseau (`deployment.network`) et à FOG
(`deployment.fog.publish`).

| Propriété | Défaut | Description |
|---|---|---|
| `choice` | `number` | `only` : seul disque interne, demandé s'il y en a plusieurs ; `smallest` : le plus petit ; `largest` : le plus grand ; `nvmeThenSsd` : premier NVMe, sinon premier SSD ; `number` : `diskId`. Un preset créé par NTLike commence avec `only`. |
| `models`, `serialNumbers` | `[]` | Modèles et numéros de série acceptés, avec `*` et `?` ; un modèle sans `*` est cherché dans le nom du disque. |
| `minSizeGb`, `maxSizeGb` | — | Tailles acceptées, en Go du fabricant. |
| `allowUsb` | `false` | Accepte aussi un disque USB ou amovible. Le support d'installation est toujours écarté. |
| `usedDisk` | `erase` | Si le disque a déjà des partitions : `erase` l'efface, `ask` demande, `emptyOnly` s'arrête. |
| `keepOtherPartitions` | `false` | Sur un disque qui porte déjà Windows, ne refait que les partitions système, MSR, Windows et récupération ; les autres restent. Un disque vide est partitionné en entier. |

- Les filtres retiennent des disques, puis `choice` en désigne un. Un lecteur de cartes vide ne compte pas. Deux disques à égalité,
  une taille ou un modèle illisible : NTLike demande au lieu de choisir.
- **Fichier de réponses** : avec `number` seul, l'installation de Windows partitionne le disque `diskId`, comme avant. Avec une autre
  règle, un script du fichier de réponses choisit le disque, le partitionne et y applique l'image. S'il ne peut pas trancher, l'écran
  de choix du disque s'ouvre et rien n'est effacé. L'édition vient de `editionIndex` ou `editionName`, sinon de la clé, puis de
  `media.editionConfig` ; à défaut, le poste la demande. Les réglages d'installation d'un fragment windowsPE sont alors sans effet
  (`NTL-UNATT-099`). Sans WinPE-StorageWMI, absent des supports Windows, un SSD SATA n'est pas reconnu et le numéro de série d'un NVMe
  peut différer (`NTL-UNATT-098`). Le client WDS ne sait pas lancer ce script : le disque s'y choisit sur le poste
  (`NTL-UNATT-095`).
- **FOG** : la règle est écrite dans la fiche de chaque hôte (`smallsize=1`, `largesize=1`, `diskselect=multi` ou disque principal) ;
  FOG ne lit pas ces réglages sur un groupe au démarrage. Ce qu'il ne sait pas appliquer est signalé (`NTL-FOG-071`).

## Chemins et jetons

Les chemins du preset peuvent commencer par un **jeton**, remplacé au moment de la construction :

| Jeton | Remplacé par |
|---|---|
| `{workspace}` | Racine de l'espace de travail (par défaut `C:\NTLike`). |
| `{temp}` | Dossier temporaire de l'espace de travail (`{workspace}\Temp`). |
| `{output}` | Dossier des fichiers produits (`{workspace}\Output`). |
| `{preset}` | Dossier du fichier preset (racine de l'espace de travail si le preset n'a pas été ouvert depuis un fichier). |
| `{media}` | Racine du support Windows (copie dans `{workspace}\Media`, ou dossier source lui-même s'il n'est pas copié). |
| `{mount}` | Dossier de montage de l'image en cours de traitement (seulement pendant les étapes qui travaillent sur une image montée ; jamais pour l'ISO). |

`{preset}` rend un preset **portable** : placez les fichiers qu'il utilise à côté de lui (`{preset}\Pilotes`,
`{preset}\Logiciels\7-Zip-x64.msi`) et copiez le dossier entier.

Selon la propriété, un chemin désigne un emplacement différent :

| Emplacement | Exemples de propriétés | Forme attendue |
|---|---|---|
| Ordinateur de construction | Fichiers et résultats de la section `linux` (`linux.files.copy[].source`, `linux.output.iso.path`…), `drivers.sources[].path`, `updates.packages[].path`, `registry.regFiles`, `settings.files[].source`, `postSetup.software[].source`, `output.isoPath` | Chemin absolu (`D:\Pilotes`), chemin réseau (`\\serveur\partage\Pilotes`) ou jeton. Un chemin relatif part du dossier du preset (de `{output}` pour `output.isoPath`) et est signalé (`NTL-PRESET-028`). |
| Image Windows | `settings.files[].destination`, `components.removePaths` | Relatif à la racine de l'image (`Windows\Web\Wallpaper\Entreprise\`) : ni lettre de lecteur, ni chemin réseau, ni `..`. |
| Partage du kit réseau | `deployment.network.imageFileName` | Relatif au partage (`Images\install.wim`). |
| Poste installé | `postSetup.logDirectory` | Chemin absolu sur le poste (`C:\Windows\Logs\NTLike`). |

Les éléments désactivés (`"enabled": false`) ne sont pas vérifiés.

## Motifs à jokers

Les listes de suppression acceptent des **motifs** : `*` remplace zéro, un ou plusieurs caractères, `?` exactement un
caractère, et la casse est ignorée. Les motifs sont comparés, au moment de la construction, au contenu réel de l'image :
un preset ne dépend donc pas des numéros de version (`Microsoft.BingWeather*` désigne
`Microsoft.BingWeather_4.53.52892.0_x64__8wekyb3d8bbwe`).

| Liste | Motif comparé à | Exemple |
|---|---|---|
| `components.removeAppx` | Nom affiché, puis nom du paquet | `Microsoft.BingNews*` |
| `components.removeCapabilities` | Identité de la capacité | `App.StepsRecorder~~~~*`, `Browser.InternetExplorer*` |
| `components.disableFeatures` | Nom de la fonctionnalité | `SMB1Protocol`, `MicrosoftWindowsPowerShellV2*` |
| `components.removePackages` | Identité du paquet | `Microsoft-Windows-Hello-Face-Package*` |
| `components.removeSystemApps` | Dossier, famille ou nom complet | `Microsoft.BioEnrollment*`, `ImmersiveControlPanel` |
| `components.removePaths` | Chemin dans l'image | `Windows\Web\Screen\*`, `Windows\System32\OneDriveSetup.exe` |
| `components.removeTasks`, `disableTasks`, `enableTasks` | Chemin de la tâche | `\Microsoft\Windows\Maps\*` |
| `services.remove` | Nom du service ou du pilote | `DiagTrack`, `Xbl*` |
| `drivers.removeDrivers` | Nom publié ou nom du fichier d'origine | `oem12.inf`, `prnms*.inf` |
| `drivers.removeInboxDrivers` | Nom du .inf fourni avec Windows | `prnms*.inf`, `netwtw*.inf` |

Les listes d'ajout (`features.enableFeatures`, `features.addCapabilities`) attendent des noms exacts.

Un motif précédé de `!` conserve ce qu'il désigne, quelle que soit sa place dans la liste. Un dossier supprimé garde ses
éléments conservés et perd tout le reste (`Windows\Web` et `!Windows\Web\Screen`).

NTLike retire tout ce qui est demandé et **avertit** quand Windows en dépend :

- motif presque entièrement composé de jokers (`*`, `*.*`, `?*`) ;
- Microsoft Store, App Installer (winget), frameworks (`Microsoft.VCLibs.*`, `Microsoft.UI.Xaml.*`, `Microsoft.NET.Native.*`,
  `Microsoft.WindowsAppRuntime.*`), applications système du menu Démarrer, de la barre des tâches, du premier démarrage et
  des connexions, WebView2, pile de maintenance, paquet de fondation ;
- services et pilotes sans lesquels Windows ne démarre pas, n'a plus de réseau, de clavier ou d'affichage ;
- fichiers et dossiers indispensables (`Windows\System32`, `Windows\System32\cmd.exe`…).

DISM peut refuser certains paquets : l'échec est signalé et la construction continue. Le journal indique, pour chaque liste, le
nombre d'éléments retirés et les motifs sans correspondance.

Seules les valeurs inutilisables sont des erreurs : caractères interdits, chemin hors de l'image (lecteur, réseau, `..`), nom
court 8.3 ou chemin qui passe par un lien de compatibilité (`Documents and Settings`), dont la cible peut être un dossier de
l'ordinateur.

## Ensembles à retirer

`components.removeBundles` accepte ces identifiants. Le contenu d'un ensemble absent de l'image est ignoré.

| Identifiant | Ensemble | Conséquence |
|---|---|---|
| `edge` | Microsoft Edge | Plus de navigateur tant qu'un autre n'est pas installé. |
| `webview2` | WebView2 | Widgets, Outlook, Teams et de nombreux logiciels ne fonctionnent plus. |
| `edge-update` | Mise à jour d'Edge et de WebView2 | Edge et WebView2 ne reçoivent plus de correctifs de sécurité. |
| `onedrive` | OneDrive | Les fichiers ne sont plus synchronisés avec le cloud. |
| `teams` | Microsoft Teams | Teams n'est plus préinstallé ; il peut être réinstallé. |
| `outlook` | Outlook, Courrier et Calendrier | Plus d'application de messagerie préinstallée. |
| `phone-link` | Mobile connecté | Le téléphone n'est plus accessible depuis Windows. |
| `cross-device` | Expérience multi-appareils | Plus de partage ni de reprise d'activité entre appareils. |
| `copilot` | Copilot | Plus d'assistant Copilot dans Windows. |
| `ai` | Recall et composants IA | Plus de Recall, de Click to Do ni de fonctions IA locales. |
| `widgets` | Widgets | Plus d'actualités ni de météo dans la barre des tâches. |
| `gaming` | Xbox et jeux | Plus de Game Bar ; les jeux du Xbox Game Pass ne démarrent plus. |
| `media-apps` | Clipchamp et applications multimédias | Plus d'application pour lire ou monter des vidéos. |
| `media-player` | Windows Media Player (ancien) | Certains logiciels de lecture vidéo ne fonctionnent plus. |
| `codecs` | Codecs vidéo et image du Store | Les fichiers HEVC, AV1, VP9, HEIF, WebP et RAW ne s'ouvrent plus. |
| `store` | Microsoft Store | Les applications du Store ne s'installent ni ne se mettent à jour. |
| `app-installer` | Programme d'installation d'application (winget) | Winget et les fichiers .msix ne fonctionnent plus. |
| `consumer-content` | Contenu suggéré et applications promotionnelles | Plus d'applications ni de publicités proposées par Windows. |
| `cortana` | Cortana | Plus d'assistant vocal Cortana. |
| `family` | Contrôle parental | Les comptes d'enfants ne sont plus surveillés. |
| `defender` | Antivirus Microsoft Defender | Plus aucune protection antivirus sans un autre logiciel. |
| `smartscreen` | SmartScreen | Les programmes et sites malveillants ne sont plus signalés. |
| `security-center` | Sécurité Windows | Plus d'interface pour l'antivirus et le pare-feu, ni d'alerte. |
| `telemetry` | Télémétrie et commentaires | Plus de données envoyées à Microsoft ; Intune et Autopatch en ont besoin. |
| `error-reporting` | Rapports d'erreurs | Les plantages ne sont plus signalés à Microsoft. |
| `windows-update` | Windows Update | Plus aucune mise à jour, de sécurité comprise. |
| `delivery-optimization` | Optimisation de la distribution | Windows Update et le Store peuvent ne plus rien télécharger. |
| `location` | Localisation | Les applications ne connaissent plus la position du PC. |
| `maps` | Cartes | Plus d'application Cartes ni de cartes hors connexion. |
| `biometrics` | Biométrie et Windows Hello | Plus de connexion par visage ni par empreinte digitale. |
| `speech` | Reconnaissance et synthèse vocales | Le Narrateur et la dictée n'ont plus de voix ni de modèle. |
| `handwriting-ocr` | Écriture manuscrite et reconnaissance de texte | Plus de saisie au stylet ni de texte extrait des images. |
| `input-asia` | Saisie d'Asie de l'Est | Plus de saisie en chinois, en japonais ni en coréen. |
| `printing` | Impression | Plus aucune imprimante, PDF compris. |
| `fax-scan` | Télécopie et numérisation | Les scanners ne fonctionnent plus. |
| `remote-desktop` | Bureau à distance | Plus de connexion à distance, depuis ce PC ni vers lui. |
| `remote-assistance` | Assistance à distance et Assistance rapide | Un tiers ne peut plus prendre la main sur le PC. |
| `hyper-v` | Hyper-V, Sandbox et conteneurs | Plus de machine virtuelle, de Sandbox ni de WSL 2 sur ce PC. |
| `wsl` | Sous-système Linux | Plus de distribution Linux dans Windows. |
| `internet-explorer` | Internet Explorer et mode IE | Les sites qui demandent le mode Internet Explorer ne s'ouvrent plus. |
| `legacy` | WMIC, VBScript, PowerShell 2 et SMB 1 | Certains anciens scripts, installeurs et NAS ne fonctionnent plus. |
| `backup` | Sauvegarde Windows et historique des fichiers | Plus de sauvegarde intégrée, locale ou dans le cloud. |
| `system-restore` | Restauration du système | Plus de points de restauration. |
| `windows-re` | Environnement de récupération (WinRE) | Plus de réparation du démarrage ni de réinitialisation du PC. |
| `netplwiz` | Comptes d'utilisateurs avancés (netplwiz) | La fenêtre netplwiz ne s'ouvre plus. |
| `ctl3d32` | Contrôles 3D (ctl3d32) | Certains logiciels des années 1990 ne démarrent plus. |
| `tar` | Commande tar | Les scripts qui utilisent tar.exe échouent. |
| `perception-simulation` | Simulation de réalité mixte | Plus de casque simulé pour les développeurs de réalité mixte. |
| `help` | Aide et astuces | Plus d'application d'aide ni de présentation de Windows. |
| `wallpapers` | Fonds d'écran et thèmes | Seul le fond d'écran par défaut reste proposé. |
| `demo-content` | Contenu de démonstration | Plus de mode magasin, de vidéos de test ni d'écrans de veille 3D. |

Les réglages du preset priment sur ceux d'un ensemble : un service de `services.changes`, une valeur de `registry` (réglage,
fichier .reg ou opération) ou un motif `!` est respecté.

## Fonctions protégées

`components.protect` accepte ces identifiants. Aucune n'est protégée par défaut. Un retrait de la liste ou d'un ensemble qui toucherait
une fonction protégée laisse en place ce dont elle a besoin (« Conservé pour l'impression : Spooler ») et fait le reste. Les services
dont les siens dépendent, et les fichiers de tous, lus dans l'image, sont gardés avec elle. À la fin,
l'étape « Vérification des fonctions protégées » dit pour chacune si elle est complète.

| Identifiant | Fonction | Contenu |
|---|---|---|
| `domain` | Domaine et ouverture de session | Jonction, ouverture de session et stratégies de groupe. |
| `network` | Réseau et partages | Connexion filaire, noms, pare-feu et partages de fichiers. |
| `wifi` | Wi-Fi | Connexion aux réseaux sans fil, 802.1X compris. |
| `vpn` | VPN | Connexions VPN de Windows et IPsec. |
| `mobile-broadband` | Modem mobile | Connexion 4G et 5G intégrée. |
| `bluetooth` | Bluetooth | Association et usage des appareils Bluetooth. |
| `printing` | Impression | Imprimantes locales et réseau, impression en PDF. |
| `scanning` | Numérisation | Scanners et application Télécopie et numérisation. |
| `windows-update` | Windows Update | Recherche et installation des mises à jour, WSUS compris. |
| `servicing` | Ajout de mises à jour, fonctionnalités et langues | Mises à jour, capacités et langues, sur le poste et hors ligne. |
| `security` | Sécurité Windows | Antivirus Defender, pare-feu, SmartScreen et application Sécurité Windows. |
| `tpm` | TPM, Secure Boot et BitLocker | Attestation demandée par les antitriches et le chiffrement des disques. |
| `recovery` | WinRE et réinitialisation | Environnement de récupération et « Réinitialiser ce PC ». |
| `upgrade` | Mise à niveau sur place | Passage à une version suivante de Windows en gardant fichiers et logiciels. |
| `edition` | Activation et changement d'édition | Clé de produit, abonnement Entreprise et passage à une autre édition. |
| `app-install` | Installation d'applications Appx et MSIX | Applications du Store et paquets MSIX, y compris ceux ajoutés à l'image. |
| `store` | Microsoft Store | Achat, installation et mise à jour des applications du Store. |
| `winget` | winget | Installation de logiciels par winget, y compris ceux du preset. |
| `webview2` | WebView2 | Moteur web des widgets, d'Outlook, de Teams et de nombreux logiciels. |
| `remote-desktop` | Bureau à distance | Se connecter au poste et se connecter à un autre. |
| `remote-management` | Administration à distance | WMI, WinRM, registre et journaux lus par les outils d'inventaire et de parc. |
| `quick-assist` | Assistance rapide | Dépannage à distance d'un utilisateur. |
| `device-management` | Intune et Autopilot | Inscription, stratégies et configuration envoyées par Intune ou un autre MDM. |
| `sysprep` | Sysprep et premier démarrage | Préparation du poste modèle, clonage FOG ou WDS, premier démarrage. |
| `hyper-v` | Hyper-V | Machines virtuelles, sur le poste et lorsque Windows en est une. |
| `wsl` | WSL | Distributions Linux dans Windows. |
| `search` | Menu Démarrer et recherche | Menu Démarrer, barre des tâches, recherche et application Paramètres. |
| `touch-keyboard` | Clavier tactile | Clavier tactile, panneau d'écriture manuscrite et panneau des emojis. |
| `office` | Office | Installation, activation et connexion de Microsoft 365 et d'Office. |
| `onenote` | OneNote | OneNote, sa recherche et l'encre manuscrite. |
| `onedrive` | OneDrive | Synchronisation et fichiers à la demande. |
| `screen-capture` | Capture d'écran | Outil Capture d'écran et enregistrement par les logiciels de visioconférence. |
| `camera-audio` | Caméra, micro et son | Webcam, micro et haut-parleurs, visioconférence. |
| `biometrics` | Windows Hello | Visage, empreinte et code PIN. |
| `smart-card` | Cartes à puce | Lecteurs et ouverture de session par carte. |
| `backup` | Sauvegarde et clichés instantanés | VSS, points de restauration, historique des fichiers et logiciels de sauvegarde. |
| `legacy-software` | Anciens logiciels | Logiciels 32 bits, .msi, .NET 3.5, VBScript et DirectPlay. |

`ntlike catalog show protection printing` donne le contenu exact d'une fonction et les sources de cette connaissance.

## Secrets

Les mots de passe et jetons sont des **secrets**. Chacun peut être stocké de quatre façons :

```jsonc
// Demandé à chaque construction (libellé facultatif affiché lors de la saisie) : recommandé.
{ "storage": "prompt", "data": "Mot de passe du compte Support" }

// Lu dans une variable d'environnement de l'ordinateur de construction (nom de la variable dans « data ») :
// pratique pour une construction automatisée.
{ "storage": "environment", "data": "NTLIKE_JOIN_PASSWORD" }

// Chiffré par NTLike sous Windows (DPAPI) : déchiffrable seulement sur cet ordinateur (et, avec « dpapi-user »,
// par le même compte). Le preset n'est alors plus portable.
{ "storage": "protected", "protector": "dpapi-user", "data": "AQAAANCMnd8BFdERjHoAwE…" }

// En clair dans le preset : déconseillé, signalé par l'avertissement NTL-PRESET-024.
{ "storage": "plain", "data": "MotDePasse" }
```

Propriétés qui contiennent un secret :

| Propriété | Secret |
|---|---|
| `unattend.administratorPassword` | Mot de passe de l'administrateur intégré. |
| `unattend.localAccounts[].password` | Mot de passe d'un compte local. |
| `unattend.autoLogon.password` | Mot de passe de l'ouverture de session automatique. |
| `domain.password` | Mot de passe du compte de jonction au domaine. |
| `domain.machinePassword` | Mot de passe d'un compte ordinateur créé à l'avance (avec `domain.unsecureJoin`). |
| `additions.certificates[].password` | Mot de passe d'un certificat (`.pfx`). |
| `additions.wifiProfiles[].key` | Clé d'un réseau Wi-Fi. |
| `additions.networkDrives[].password` | Mot de passe du compte commun d'un lecteur réseau. |
| `postSetup.software[].secretArguments`, `postSetup.scripts[].secretArguments` | Arguments secrets d'un logiciel ou d'un script. |
| `deployment.fog.apiToken`, `deployment.fog.userToken`, `deployment.fog.oAuthClientSecret` | Jetons et secret OAuth 2 de l'API FOG. |
| `deployment.fog.agentEnrollmentToken` | Jeton d'inscription de l'agent FOG. |
| `deployment.fog.publish.password` | Mot de passe du compte de l'interface web de FOG. |
| `deployment.fog.ssh.password` | Mot de passe SSH du serveur FOG, ou phrase secrète de la clé privée. |
| `deployment.fog.capture.ssh.password` | Mot de passe SSH du nœud de stockage, ou phrase secrète de la clé privée. |
| `deployment.wds.clientPassword` | Mot de passe du client WDS (écrit dans le fichier de réponses du client seulement avec `allowHandsFreeOverride`). |
| `deployment.network.sharePassword` | Mot de passe du compte de lecture du partage du kit réseau. |

Où se retrouvent les secrets une fois la construction faite :

- **Fichier de réponses** : avec `hidePasswords` (activé par défaut), les mots de passe des comptes sont encodés en base64,
  ce qui les **masque sans les chiffrer** ; le mot de passe de jonction au domaine (mode `unattend`) y est toujours en
  clair. Laissez `postSetup.cleanupAnswerFiles` activé pour supprimer les copies laissées sur le poste.
- **Image** : avec la jonction après installation (`postSetup`), le mot de passe de jonction est stocké dans l'image
  jusqu'à la jonction. Le jeton d'inscription de l'agent FOG l'est jusqu'à la fin de la post-installation : préférez un jeton à
  durée et à nombre d'usages limités.
- **WDS** : le partage REMINST, qui contient les images et leur fichier de réponses (`ImageUnattend.xml`), est lisible par
  tout utilisateur authentifié du domaine. NTLike n'associe pas à l'image un fichier de réponses qui contient un mot de
  passe, sauf avec `wds.attachUnattendSecrets` ; les secrets intégrés à l'image elle-même y sont lisibles dans tous les cas.
- **Kit réseau** : le mot de passe du partage n'est stocké dans le kit WinPE qu'avec `embedSharePassword` ; sinon il est
  demandé à chaque démarrage.

Dans tous les cas, utilisez des comptes dédiés aux droits minimaux (jonction seule, lecture seule du partage). NTLike
n'affiche jamais la valeur d'un secret dans ses journaux ni dans les messages de validation.

## Nom de l'ordinateur

`unattend.computerNameMode` choisit la façon de nommer les postes :

| Mode | `computerName` | Effet |
|---|---|---|
| `random` (défaut) | absent ou `*` | Nom aléatoire attribué par Windows. |
| `fixed` | `PC-0042` | Nom imposé : un seul poste par preset. |
| `prompt` | absent, `PC-` ou `PC-{SERIAL:8}` | Nom demandé par une fenêtre pendant l'installation ; `computerName` y est proposé. |
| `pattern` | `PC-{SERIAL:8}` | Nom calculé sur le poste après l'installation à partir de jetons. |

Jetons d'un modèle ou d'un nom proposé : `{SERIAL:n}` (numéro de série), `{MAC:n}` (adresse MAC), `{RANDOM:n}` (caractères aléatoires), où
`n` est le nombre de caractères retenus, de 1 à 15, par exemple `LAB-{MAC:6}` ou `WS-{RANDOM:5}`. Un numéro de série absent ou
générique (« Default string ») est remplacé par l'adresse MAC, et inversement ; sans aucun des deux, le nom reçoit des
caractères aléatoires.

Règles vérifiées (celles de Microsoft pour les noms NetBIOS et DNS, communes au preset, au fichier de réponses et à la
jonction au domaine) :

- 2 à 15 caractères (limite NetBIOS, modèle compris) ;
- lettres non accentuées, chiffres et tirets seulement, sans tiret initial ni final ;
- pas uniquement des chiffres ;
- pas un nom réservé : les abréviations de deux lettres des comptes bien connus dans les descripteurs de sécurité de Windows
  (`BA`, `SY`, `DC`, `PO`…, liste « SID Strings »), `GATEWAY`, `GW`, `TAC` (RFC 952) et les mots réservés de Windows
  (`ANONYMOUS`, `BATCH`, `BUILTIN`, `DIALUP`, `DOMAIN`, `ENTERPRISE`, `INTERACTIVE`, `INTERNET`, `LOCAL`, `NETWORK`, `NULL`,
  `PROXY`, `RESTRICTED`, `SELF`, `SERVER`, `SERVICE`, `SYSTEM`, `USERS`, `WORLD`) ;
- pas le nom d'un compte local, et `*` seulement en mode `random`.

Un nom calculé par un modèle est corrigé sur le poste s'il enfreint ces règles : tirets de début et de fin retirés, préfixe
`PC` pour un nom vide ou numérique, préfixe `PC-` pour un nom d'un seul caractère ou réservé (`BA` devient `PC-BA`).

Un nom fixe avec un déploiement en série (WDS, kit réseau, image capturée par FOG) donnerait le même nom à tous les postes.

Avec un modèle, trois réglages disent d'où vient l'identifiant et quoi faire sans lui :

| Propriété | Défaut | Rôle |
|---|---|---|
| `computerNameAddress` | `builtInWiredFirst` | Carte qui remplace `{MAC}` : filaire intégrée d'abord (puis Wi-Fi intégré, puis USB), filaire intégrée seulement (`builtInWiredOnly`), n'importe quelle carte connectée (`anyConnected`) ou adresse principale de l'hôte FOG (`fogHost`). |
| `computerNameIgnoredAddresses` | `[]` | Adresses MAC ou préfixes de constructeur (6 à 12 chiffres) jamais utilisés : docks et adaptateurs USB qui passent d'un poste à l'autre. Sert aussi à l'extension d'inscription de FOG, à `fog hosts import` et à `fog hosts sync`. |
| `computerNameFallback` | `otherIdentifier` | Sans l'identifiant demandé : l'autre identifiant, puis des caractères aléatoires ; ou `none` : le poste n'est pas renommé et sa jonction au domaine attend. |

Avec `none`, la jonction par le fichier de réponses est faite après l'installation, puisque le nom n'est connu qu'à ce moment. Sans
nom, elle est retentée à chaque démarrage, sans jamais créer de compte sous un autre nom ; la raison est dans le journal de la
post-installation. La carte retenue, son adresse et la règle y sont écrites aussi.

Avec `fogHost`, un script de FOS dépose l'adresse et le nom de l'hôte dans le Windows déployé ; il s'installe par SSH avec
`ntlike build` ou `ntlike fog hostname`. Sans cette fiche, la carte filaire intégrée sert, ou rien avec `none`.

Avec `none`, la jonction attend aussi si FOG nomme l'hôte autrement que le modèle, sauf s'il ne lui a donné que son adresse ; un modèle avec
`{RANDOM}` prend le nom de l'hôte FOG. Pour sortir de l'attente, voir [domaine.md](domaine.md).

## Jonction au domaine

| Mode (`domain.mode`) | Fonctionnement | Points d'attention |
|---|---|---|
| `none` (défaut) | Aucune configuration. | — |
| `workgroup` | Groupe de travail `domain.workgroup`. | 15 caractères au plus. |
| `unattend` | Jonction pendant l'installation, par le fichier de réponses. | Le mot de passe de jonction est **en clair** dans le fichier de réponses ; un contrôleur de domaine doit être joignable pendant l'installation ; refusé avec le fichier associé à une image WDS. Avec un compte ordinateur créé à l'avance, `unsecureJoin` évite tout compte de jonction. |
| `offlineBlob` | Jonction hors ligne avec le fichier produit par `djoin /provision /domain … /machine … /savefile …`, appliqué par le fichier de réponses (`blobMethod` `unattend`) ou directement dans l'image (`requestOdj`). | Aucun identifiant d'utilisateur dans l'image, mais un fichier ne vaut que pour **un** compte ordinateur : un preset (ou un fichier) par poste, avec le même nom d'ordinateur. |
| `postSetup` | Jonction après l'installation, avec plusieurs tentatives (`retryCount`, `retryDelaySeconds`). | Le mot de passe reste sur le poste jusqu'à la jonction ; sans réseau, le poste réessaie pendant trente jours. |
| `fogClient` | Jonction par le client FOG, avec les paramètres Active Directory de l'hôte dans FOG. | Demande le client FOG, installé par NTLike (`deployment.fog`) ou déjà présent dans l'image ; les identifiants ne sont remis qu'à un hôte approuvé dans FOG. |

Indiquez le compte de jonction (`domain.username`) seul (`svc-jonction`) ou sous forme d'UPN
(`svc-jonction@corp.contoso.local`), avec `credentialDomain` si son domaine diffère ; la forme `DOMAINE\compte` est refusée.

**Poste réinstallé sous le même nom.** Son compte ordinateur existe déjà dans le domaine. Depuis les mises à jour du
11 octobre 2022 (KB5020276), Windows n'accepte de le réutiliser que dans l'un de ces cas :

- le compte de jonction a lui-même **créé** ce compte ordinateur ;
- le compte ordinateur a été créé par un membre des groupes Admins du domaine, Administrateurs de l'entreprise ou
  Administrateurs ;
- le propriétaire du compte ordinateur figure dans la stratégie de groupe « Domain controller: Allow computer account
  re-use during domain join » (mises à jour du 14 mars 2023 ou ultérieures sur les postes et les contrôleurs de domaine).

Être propriétaire du compte ne suffit pas. Sinon, la jonction échoue avec l'erreur 2732 (`0xaac`) : utilisez toujours le même
compte de jonction, supprimez l'ancien compte ordinateur avant la réinstallation ou configurez cette stratégie. Cette règle
de Windows vaut pour tous les modes. En mode `postSetup`, NTLike arrête les tentatives et explique cette erreur dans le journal
de la post-installation ; il arrête aussi les tentatives si les identifiants sont refusés, pour ne pas verrouiller le compte de
jonction. Windows détaille chaque jonction dans `C:\Windows\debug\netsetup.log`.

**Compte d'un autre ordinateur.** Avec `domain.checkExistingAccount`, une jonction après l'installation cherche d'abord le compte de ce
nom. S'il porte l'identifiant SMBIOS d'un autre ordinateur, la jonction s'arrête et le dit ; s'il porte celui du poste, c'est une
réinstallation et le compte est repris. Un compte sans identifiant est repris avec un avertissement.
Sur un compte préparé dans WDS d'après l'adresse, c'est cette adresse qui est comparée à celles des cartes du poste.

## Déploiement : FOG, WDS et kit réseau

### FOG

- Utilisez une adresse **https** : l'API v1 de FOG refuse les identifiants transmis en http (sauf réglage contraire du
  serveur) et un jeton envoyé en http peut être intercepté.
- Identifiants acceptés : un jeton de l'API v1 (`fog_` suivi de 128 caractères hexadécimaux) dans `apiToken`, qui suffit
  seul, un client OAuth 2 (`oAuthClientId` et `oAuthClientSecret`) ou la paire de l'API historique (jeton d'API et jeton
  utilisateur, tels qu'affichés par l'interface de FOG).
- NTLike ne fournit pas le client FOG et ne devine pas son adresse : indiquez le paquet .msi téléchargé depuis votre serveur
  (`clientMsiPath`, recommandé) ou son adresse (`clientDownloadUrl`), ou désactivez `installClient`.
- Pour une image de référence capturée par FOG, ajoutez le réglage `system.prevent-device-encryption` : le chiffrement
  automatique du disque empêcherait la capture.
- Dossier d'image FOG : nom simple (lettres, chiffres, « - », « _ »), à l'exclusion des noms réservés `.`, `..`, `.chunks`,
  `.fog-pull`, `postdownloadscripts` et `dev`.
- Système de l'image (`osId`) : 9 (Windows 10), 10 (Windows 11) ou 11 (Windows Server) ; laissé vide, NTLike le déduit de la
  build. Évitez 99 (« Other ») : FOG n'écrit alors aucun nom d'ordinateur sur le disque déployé (réglage
  `FOG_CHANGE_HOSTNAME_EARLY` du serveur) et refuse les images redimensionnables (type 1, utilisé par défaut).
- Avec un système Windows, FOG n'écrit ce nom que dans `ControlSet001`, avant le premier démarrage. Il n'est pas vérifié
  qu'il survive à une image généralisée par sysprep : contrôlez le nom d'un premier poste déployé.
- Lancez `prepare-capture.ps1` (kit de capture) depuis la session d'un administrateur, dans une console PowerShell élevée,
  **jamais depuis un snapin FOG**, une tâche planifiée SYSTEM ou SetupComplete : Microsoft ne prend pas en charge sysprep
  sous le compte SYSTEM (Windows 11 24H2 et 25H2, Windows Server 2025). Le script refuse alors de le lancer.
- La post-installation s'exécute sur la **machine de référence**, puis est supprimée : logiciels et réglages font partie de
  l'image capturée, mais une jonction en mode `postSetup` et un nom en mode `pattern` ne valent que pour cette machine. Pour les
  postes déployés, confiez la jonction au client FOG (`fogClient`) ou au fichier de réponses (`unattend`).
- Le script supprime les anciens fichiers de réponses de la machine de référence avant sysprep et, si `cleanupAnswerFiles` est
  actif, chaque poste déployé efface les mots de passe du sien à la fin de l'installation, puis le supprime au plus tard après la
  première ouverture de session. Le mot de passe d'une ouverture automatique part après la dernière. `CloneSetup.log`, dans le dossier
  des journaux, dit ce qui reste.
- Si vous n'utilisez que le client FOG, sans capturer d'image, désactivez `generateCaptureKit`.

### WDS

- Le mode « mains libres » (fichier de réponses client WDS) est désactivé par défaut depuis les mises à jour de sécurité
  d'avril 2026 (CVE-2026-0386). Le réactiver sur le serveur (`allowHandsFreeOverride`) rouvre la vulnérabilité : les
  fichiers de réponses client du serveur redeviennent accessibles sans authentification, compte du client WDS compris.
  Préférez le kit de déploiement réseau.
- Le partage REMINST est lisible par tout utilisateur authentifié du domaine : l'image et le fichier de réponses importés
  dans WDS y livrent leurs mots de passe (jonction, comptes). Un fichier de réponses qui en contient n'est associé à
  l'image qu'avec `attachUnattendSecrets`.
- WDS refuse le boot.wim du support de Windows 11 : démarrez les postes sur le WinPE du kit de déploiement réseau.
- WDS n'importe que des .wim : l'édition d'une image ESD ou découpée est d'abord exportée.

### Kit de déploiement réseau

Le kit est un WinPE qui partitionne le disque du poste, applique l'image depuis un partage, injecte les pilotes du modèle
détecté et redémarre. Il peut être démarré en PXE par WDS ou par FOG (menu iPXE), ou depuis son ISO.

- Le partage doit être un chemin réseau (`\\serveur\partage`) accessible avec un compte dédié en **lecture seule**.
- Le mot de passe de ce compte est demandé à chaque démarrage. Pour un déploiement sans intervention, `embedSharePassword`
  l'écrit en clair dans le WinPE, que toute machine du réseau peut télécharger (PXE, http).
- Le disque indiqué est **entièrement effacé**, après confirmation au clavier. Désactivez `confirmBeforeWipe` seulement si
  aucun poste ne peut démarrer le kit par erreur.
- Sans `confirmBeforeWipe`, le disque que la règle désigne est effacé sans question. Si elle n'en désigne aucun avec certitude,
  si le disque est en lecture seule, hors ligne, membre d'un ensemble de disques ou trop petit pour l'image, le poste affiche ses
  disques, le motif, et l'opérateur tape le numéro du disque à effacer.
- Lire les disques demande `WinPE-WMI`, `WinPE-Scripting` et, sans confirmation ou pour reconnaître un SSD, un numéro de série ou des
  partitions à garder, `WinPE-StorageWMI`, que NTLike ajoute au WinPE de
  l'ADK. Avec le boot.wim du support, le kit demande le disque sur le poste s'il ne peut pas lire ce qu'il lui faut
  (`NTL-NET-028`, `NTL-NET-029`).
- `X:\NTLike\deploy.log`, copié dans `C:\Windows\Logs\NTLike` du poste, liste chaque disque vu (numéro, modèle, taille, bus, numéro
  de série), pourquoi il est écarté et lequel est choisi.
- `diskLayout` doit correspondre au mode de démarrage des postes ; sinon le kit s'arrête sans modifier le disque, sauf avec
  `autoDetectFirmware`.
- Si l'image a plusieurs éditions traitées, le kit demande laquelle déployer (celle d'`imageIndex` par défaut), sauf sans
  `confirmBeforeWipe`. Vos autres images s'ajoutent dans `Scripts\menu-local.txt` sur le partage, une par ligne :
  `titre|fichier du partage|index|fichier de réponses`.

## Import

`ntlike preset import` et le menu « Preset » reconnaissent un fichier à son contenu. Rien n'est appliqué avant l'accord de
l'utilisateur, et ce qui n'est pas repris est toujours listé.

| Source | Repris |
|---|---|
| Fichier de réponses de Windows, quel que soit son générateur | Tout. Un réglage que le preset n'a pas reste en XML dans `unattend.fragments` ; le fichier écrit ensuite est comparé à l'original et chaque différence est dite. |
| Preset de NTLite | Seulement ce que Windows nomme lui-même : mises à jour, applications, capacités, fonctionnalités, pilotes, fichiers `.reg`, réglages de fichier de réponses. Les noms propres à NTLite sont listés. |
| `CustomSettings.ini` de MDT | Section `[Default]` : langues, clavier, fuseau, clé, nom d'ordinateur (`%SerialNumber%` devient `{SERIAL}`), organisation, mot de passe administrateur, domaine ou groupe de travail, administrateurs locaux, serveur WSUS. |
| Fichier `.reg` | Opérations du registre, une par valeur. |
| `winget export`, `packages.config` de Chocolatey | Logiciels, avec leur version et leurs options ; ceux du catalogue y sont reconnus. |
| Dossier de mises à jour | Fichiers `.msu` et `.cab`, sous-dossiers compris. |
| Cet ordinateur, ou une image montée | Langues, clavier, fuseau, organisation, édition, imprimantes réseau, lecteurs réseau, logiciels du catalogue, services et réglages différents de ceux d'origine ; Wi-Fi de cet ordinateur, clés sur demande. |

Une fusion **complète** ou **remplace** chaque partie du preset. Compléter réunit les listes et ne remplit que ce qui est encore à sa
valeur d'origine ; deux valeurs différentes sont un conflit, montré, où celle du preset l'emporte sauf choix contraire. Un réglage
écrit dans la source compte même s'il vaut celui d'un preset neuf. Un preset encore vide prend le système, Windows ou Linux, de ce
qu'il reçoit. Les fichiers d'un preset repris dans un autre dossier restent les siens : `{preset}` et les chemins relatifs
deviennent le chemin de son dossier.

## Modèles fournis

NTLike fournit dix presets d'exemple, cinq pour Windows et cinq pour [Linux](presets-linux.md), intégrés à l'application comme modèles et copiés dans le dossier `samples/` du
dépôt. Ils ne contiennent aucun secret en clair (saisie à la construction ou variables d'environnement).

| Fichier | Nom | Scénario |
|---|---|---|
| `windows11-pro-allege.ntlike.json` | Windows 11 Pro allégé (poste autonome) | Applications grand public retirées, télémétrie et suggestions réduites, compte local dont le mot de passe est demandé à la construction, 7-Zip, VLC et Firefox par winget, ISO. |
| `windows11-entreprise-domaine-hors-ligne.ntlike.json` | Windows 11 Entreprise + domaine (jonction hors ligne) | Jonction hors ligne avec un fichier `djoin` par poste, pilotes et mises à jour intégrés, .NET Framework 3.5. À fournir à côté du preset : `Domaine\PC-0042.txt`, dossiers `Pilotes` et `MisesAJour`. |
| `reference-fog-sysprep.ntlike.json` | Référence FOG (capture sysprep) | Image de référence capturée par FOG : client FOG en https, kit de capture, jetons lus dans des variables d'environnement. À fournir à côté du preset : `FOG\fog-agent-x64.msi`. |
| `deploiement-wds.ntlike.json` | Déploiement WDS | Image importée dans WDS avec un fichier de réponses sans secret, démarrage sur le WinPE du kit réseau. |
| `kit-deploiement-reseau-winpe.ntlike.json` | Kit de déploiement réseau WinPE | WinPE démarré depuis le menu iPXE de FOG, nom tiré du numéro de série, jonction au domaine après l'installation. |
| `linux-poste-bureautique.ntlike.json` | Linux : poste bureautique | Ubuntu Desktop en français, sans snap ni jeux : Firefox de Mozilla, LibreOffice, VLC, une imprimante et un partage. |
| `linux-serveur-minimal.ntlike.json` | Linux : serveur minimal | Ubuntu Server sans snap ni LXD : SSH sans root, pare-feu, réglages durcis, correctifs automatiques, disque en LVM. |
| `linux-poste-domaine.ntlike.json` | Linux : poste du domaine | Ubuntu Desktop joint à Active Directory au premier démarrage : sessions hors connexion, administrateurs du domaine, partage avec le ticket de l'utilisateur. |
| `linux-salle-de-classe.ntlike.json` | Linux : salle de classe | Ubuntu Desktop en libre service : session ouverte seule, dossier remis à neuf à chaque démarrage, terminal et extensions bloqués. |
| `linux-reference-fog.ntlike.json` | Linux : référence FOG | Image FOG écrite par la construction, sans capture, envoyée par SSH et déclarée au serveur ; chaque poste prend le nom de son hôte. |

Ceux de Linux, sauf la référence FOG, installent sans question et effacent le disque. Adaptez les noms de serveurs, de domaines et de partages
(`contoso.local`) avant de les utiliser.

## Schéma JSON

Le fichier `docs/presets.schema.json` (JSON Schema, version 2020-12) décrit le format : propriétés autorisées, types,
valeurs possibles et valeurs par défaut. Il est produit à partir du modèle de NTLike et vérifié à chaque version.

Pour en profiter dans votre éditeur, ajoutez à votre preset la propriété `$schema` avec le chemin du schéma relatif au
fichier (les modèles du dossier `samples/` utilisent `"../docs/presets.schema.json"`) ; dans Visual Studio Code, vous
pouvez aussi associer le motif `*.ntlike.json` au schéma dans le réglage `json.schemas`.

Le schéma ne contrôle que la structure : les règles de cohérence (noms, chemins, secrets, risques de déploiement) sont
vérifiées par la [validation](#validation-et-codes-des-problèmes) de NTLike.

## Exemples complets

### Poste autonome allégé, installé depuis une clé USB

```json
{
  "schemaVersion": 1,
  "name": "Poste autonome allégé",
  "components": {
    "removeAppx": [
      "Microsoft.BingNews*",
      "Microsoft.BingWeather*",
      "Microsoft.GamingApp*",
      "Microsoft.WindowsFeedbackHub*"
    ],
    "removeCapabilities": [
      "App.StepsRecorder*",
      "MathRecognizer*"
    ],
    "disableFeatures": [
      "SMB1Protocol"
    ]
  },
  "registry": {
    "tweaks": [
      "privacy.disable-telemetry",
      "consumer.disable-consumer-features",
      "shell.disable-widgets",
      "shell.show-file-extensions"
    ]
  },
  "unattend": {
    "enabled": true,
    "diskLayout": "uefiGpt",
    "wipeDisk": true,
    "computerNameMode": "pattern",
    "computerName": "PC-{SERIAL:8}",
    "localAccounts": [
      {
        "name": "Support",
        "displayName": "Support informatique",
        "password": { "storage": "prompt", "data": "Mot de passe du compte Support" },
        "isAdministrator": true
      }
    ]
  },
  "output": {
    "splitImage": true,
    "createIso": true,
    "isoPath": "{output}\\Poste-autonome.iso",
    "isoLabel": "W11_AUTONOME"
  }
}
```

### Poste joint au domaine après l'installation, avec des logiciels

```json
{
  "schemaVersion": 1,
  "name": "Poste du service comptable",
  "author": "Service informatique",
  "drivers": {
    "sources": [
      { "path": "{preset}\\Pilotes", "label": "Pilotes des modèles du parc" }
    ]
  },
  "unattend": {
    "enabled": true,
    "computerNameMode": "pattern",
    "computerName": "COMPTA-{SERIAL:6}",
    "localAccounts": [
      {
        "name": "Support",
        "password": { "storage": "environment", "data": "NTLIKE_SUPPORT_PASSWORD" }
      }
    ]
  },
  "domain": {
    "mode": "postSetup",
    "domain": "corp.contoso.local",
    "organizationalUnit": "OU=Comptabilite,OU=Postes,DC=corp,DC=contoso,DC=local",
    "username": "svc-jonction",
    "password": { "storage": "environment", "data": "NTLIKE_JOIN_PASSWORD" },
    "localAdministrators": [ "CORP\\Support-Postes" ]
  },
  "postSetup": {
    "software": [
      { "name": "7-Zip", "kind": "msi", "source": "{preset}\\Logiciels\\7-Zip-x64.msi", "order": 10 },
      { "name": "Mozilla Firefox", "kind": "winget", "packageId": "Mozilla.Firefox", "phase": "firstLogon", "order": 20 }
    ],
    "scripts": [
      {
        "name": "Raccourci de l'intranet",
        "kind": "powerShell",
        "content": "New-Item -ItemType Directory -Force -Path \"$env:PUBLIC\\Desktop\" | Out-Null",
        "order": 30
      }
    ]
  }
}
```

### Registre, services et fichiers

```json
{
  "schemaVersion": 1,
  "name": "Personnalisation de l'entreprise",
  "registry": {
    "operations": [
      {
        "kind": "setValue",
        "key": "HKLM\\SOFTWARE\\Contoso\\Poste",
        "name": "Version",
        "type": "string",
        "data": "2026.12",
        "comment": "Version de l'image, lue par les scripts d'inventaire"
      },
      {
        "kind": "setValue",
        "key": "HKCU\\Software\\Contoso",
        "name": "PremierDemarrage",
        "type": "dWord",
        "data": "1"
      }
    ]
  },
  "services": {
    "changes": [
      { "name": "DiagTrack", "startMode": "disabled" },
      { "name": "MapsBroker", "startMode": "manual" }
    ]
  },
  "settings": {
    "timeZone": "Romance Standard Time",
    "oem": {
      "manufacturer": "Contoso",
      "supportUrl": "https://support.contoso.example",
      "supportPhone": "01 23 45 67 89"
    },
    "files": [
      {
        "source": "{preset}\\Fonds\\entreprise.jpg",
        "destination": "Windows\\Web\\Wallpaper\\Contoso\\entreprise.jpg"
      }
    ]
  }
}
```

## Validation et codes des problèmes

NTLike vérifie le preset au chargement puis avant chaque construction. Chaque problème porte un code stable
(`NTL-<DOMAINE>-<numéro>`), le chemin de la propriété concernée et un message en français :

- **Erreur** : le preset ne peut pas être construit tel quel (valeur invalide, réglages contradictoires, risque
  inacceptable) ;
- **Avertissement** : réglage risqué ou probablement involontaire, à vérifier ;
- **Information** : rappel d'un comportement (disque effacé, mot de passe seulement masqué…).

Certaines vérifications dépendent de ce que NTLike sait de la construction : avec le catalogue des réglages, un réglage
inconnu est une erreur (`NTL-REG-102`), sinon seule sa forme est vérifiée (`NTL-REG-103`) ; la build de l'image ciblée,
lorsqu'elle est connue, active les règles propres à certaines versions de Windows (`NTL-REG-111`, `NTL-UNATT-134`, format
de la disposition du menu Démarrer pour `NTL-FILE-103`) et écarte `NTL-WDS-111` pour une image antérieure à Windows 11 ;
une édition serveur active `NTL-UNATT-144` ; les catalogues de langues et de fuseaux horaires permettent de signaler des
valeurs inconnues (`NTL-DISM-105`, `NTL-DISM-106`, `NTL-UNATT-146`, `NTL-UNATT-147`).

### Chargement du fichier

| Code | Gravité | Signification |
|---|---|---|
| `NTL-PRESET-001` | Erreur | JSON mal formé (virgule ou guillemet manquant, accolade non fermée…). Le message indique la ligne, la colonne et souvent la correction probable. |
| `NTL-PRESET-002` | Erreur | Document vide, ou racine qui n'est pas un objet JSON (`{ … }`). |
| `NTL-PRESET-003` | Erreur | `schemaVersion` invalide : nombre entier supérieur ou égal à 1 attendu. |
| `NTL-PRESET-004` | Erreur | Le preset a été écrit par une version plus récente de NTLike (version de schéma plus élevée) : mettez NTLike à jour pour l'ouvrir. |
| `NTL-PRESET-005` | Erreur | Valeur d'un type inattendu (texte au lieu d'un nombre, objet au lieu d'une liste…) ou valeur d'énumération inconnue : le message donne le chemin, la ligne et les valeurs possibles. |
| `NTL-PRESET-006` | Erreur | Propriété écrite deux fois dans le même objet (la casse n'est pas prise en compte : `name` et `Name` sont la même propriété). |
| `NTL-PRESET-007` | Erreur | Fichier illisible : plus de 16 Mio, octets nuls (UTF‑16 ou UTF‑32 sans BOM) ou encodage invalide. Enregistrez le preset en UTF‑8. |
| `NTL-PRESET-008` | Erreur | Aucune migration n'est disponible pour passer d'une version de schéma à la suivante : défaut de NTLike, à signaler. |
| `NTL-PRESET-010` | Avertissement | Propriété inconnue, ignorée (une correction est proposée en cas de faute de frappe probable). Elle n'est pas conservée si le preset est réenregistré. |
| `NTL-PRESET-011` | Avertissement | Valeur `null` là où le modèle n'en accepte pas : elle est ignorée et la valeur par défaut est conservée. |
| `NTL-PRESET-012` | Information / Avertissement | Preset migré depuis une version de schéma antérieure (information) ; avertissement si la migration a dû faire un choix à votre place. Réenregistrez le preset. |
| `NTL-PRESET-013` | Information | `schemaVersion` absent : version 1 supposée. |

### Général

| Code | Gravité | Signification |
|---|---|---|
| `NTL-PRESET-020` | Avertissement | Le preset n'a pas de nom. |
| `NTL-PRESET-021` | Avertissement | Preset construit par programme avec une version de schéma différente de la version actuelle ; il sera enregistré dans la version actuelle. |
| `NTL-PRESET-022` | Erreur | Valeur d'énumération non définie (preset construit par programme). |
| `NTL-PRESET-023` | Erreur | Section, valeur obligatoire ou élément de liste `null` (preset construit par programme). |
| `NTL-PRESET-024` | Avertissement | Secret (mot de passe, jeton) stocké en clair dans le preset. |
| `NTL-PRESET-025` | Erreur | Secret inutilisable : variable d'environnement sans nom ou dont le nom contient « = » ou un caractère de contrôle, secret chiffré sans `protector` ou sans `data`. |
| `NTL-PRESET-026` | Erreur | Chemin vide là où un fichier ou un dossier est attendu (pilotes, mises à jour, fichiers .reg, fichiers à copier, applications à provisionner, pilotes de Windows PE, autorités et connexions de `linux`). |
| `NTL-PRESET-027` | Avertissement | Jeton inconnu dans un chemin (seuls `{media}`, `{workspace}`, `{mount}`, `{temp}`, `{output}` et `{preset}` sont remplacés). |
| `NTL-PRESET-028` | Avertissement | Chemin relatif sur l'ordinateur de construction : il part du dossier du preset (de `{output}` pour `output.isoPath`). |
| `NTL-PRESET-029` | Avertissement | Nom de variable d'environnement inhabituel (espace, lettre accentuée, chiffre initial…) : seuls les lettres non accentuées, les chiffres et « _ » sont utilisables partout. |
| `NTL-PRESET-031` | Information | Section propre à l'autre système (Windows ou Linux) : gardée dans le fichier, sans effet sur l'image. Dans un preset Linux, aussi `deployment.wds` et `deployment.network` quand ils sont activés. |
| `NTL-PRESET-030` | Information | Secret chiffré (DPAPI) : il ne peut être déchiffré que sur l'ordinateur qui l'a chiffré (et, pour `dpapi-user`, avec le même compte). Le preset n'est pas portable. |

### Composants et fonctionnalités

| Code | Gravité | Signification |
|---|---|---|
| `NTL-COMP-101` | Erreur | Entrée vide dans une liste de composants, de fonctionnalités, de capacités ou de fichiers. |
| `NTL-COMP-102` | Avertissement | Motif presque uniquement composé de jokers (`*`) : il retire presque tout. |
| `NTL-COMP-103` | Avertissement | Entrée en double (casse ignorée) dans une liste. |
| `NTL-COMP-104` | Avertissement | Le motif retire un composant dont Windows dépend : Microsoft Store, App Installer, frameworks, shell, menu Démarrer, OOBE, connexion Entra, Sécurité Windows, pile de maintenance, paquet de fondation (voir [Motifs à jokers](#motifs-à-jokers)). |
| `NTL-COMP-105` | Avertissement | Suppression ou désactivation d'un composant dont dépendent d'autres fonctions : achats du Store, source de winget, Microsoft Edge, services avancés de .NET 4, mises à jour intégrées. |
| `NTL-COMP-106` | Avertissement | App Installer (`Microsoft.DesktopAppInstaller`) ou la source de winget (`Microsoft.Winget.Platform.Source`) est supprimé alors que des logiciels de la post-installation utilisent winget. |
| `NTL-COMP-107` | Avertissement | Suppression de paquets du magasin de composants (`removePackages`) ou affichage des paquets masqués (`unhidePackages`) : l'image peut ne plus accepter les mises à jour. |
| `NTL-COMP-108` | Avertissement | Suppression de fichiers dans l'image (`removePaths`) sans `removeAgain` : une mise à jour de Windows peut les remettre. |
| `NTL-COMP-109` | Avertissement | Fichier ou dossier à supprimer dont Windows ou NTLike a besoin (`Windows`, `Windows\System32`, `Program Files`, `Users`…), ou motif qui en désigne un (`Windows\System32\*.dll`). |
| `NTL-COMP-110` | Avertissement | Fonctionnalité désactivée (`components.disableFeatures`) puis activée (`features.enableFeatures`). |
| `NTL-COMP-111` | Avertissement | Capacité retirée (`components.removeCapabilities`) puis ajoutée (`features.addCapabilities`). |
| `NTL-COMP-112` | Erreur | .NET Framework 3.5 (`NetFx3`) activé sans source (`features.featureSource`). |
| `NTL-COMP-113` | Avertissement | `removeFeaturePayload` : les fichiers des fonctionnalités désactivées sont supprimés ; les réactiver demandera une source. |
| `NTL-COMP-114` | Avertissement | Le motif retire WebView2, utilisé par Windows et de nombreuses applications. |
| `NTL-COMP-115` | Erreur | Chemin à supprimer incorrect : lecteur, chemin réseau, `..`, caractère interdit, nom court 8.3 ou lien de compatibilité (`Documents and Settings`). |
| `NTL-COMP-116` | Avertissement | Ensemble inconnu dans `removeBundles` : il est ignoré. |
| `NTL-COMP-117` | Avertissement | Ensemble à risque élevé : conséquence de son retrait, sauf si `protect` garde cette fonction. |
| `NTL-COMP-118` | Erreur | Nom ou motif impossible (caractère interdit) dans une liste d'applications système, de tâches, de services ou de pilotes de Windows. |
| `NTL-COMP-119` | Avertissement | `trimComponentStore` : Windows n'acceptera plus ni mise à jour, ni fonctionnalité, ni langue. |
| `NTL-COMP-120` | Avertissement | Application système à supprimer dont Windows dépend. |
| `NTL-COMP-121` | Avertissement | Service à supprimer dont Windows dépend. |
| `NTL-COMP-122` | Avertissement | Un script de la post-installation ajoute une fonctionnalité, une capacité ou une mise à jour, ce que `trimComponentStore` rend impossible. |
| `NTL-COMP-123` | Avertissement | Fonctionnalité ou capacité ajoutée, alors qu'un ensemble de `removeBundles` retire les fichiers ou les services dont elle a besoin. |
| `NTL-COMP-124` | Information | Éléments qu'un retrait laisse en place pour une fonction protégée (`protect`). |
| `NTL-COMP-125` | Avertissement | Retraits qui dépassent la limite `level` : ils ne sont pas faits. |
| `NTL-COMP-126` | Avertissement | Fonction inconnue dans `protect` : elle est ignorée. |
| `NTL-COMP-127` | Avertissement | Service désactivé par `services.changes` alors qu'une fonction protégée en a besoin. |
| `NTL-COMP-128` | Avertissement | Sysmon démarré (`features.startSysmon`) sans la fonctionnalité `Sysmon` dans `features.enableFeatures`. |
| `NTL-COMP-129` | Avertissement | Sysmon de Sysinternals installé avec la fonctionnalité Sysmon de Windows : Microsoft ne permet pas les deux. |
| `NTL-COMP-130` | Avertissement | Tâche de `enableTasks` aussi dans `disableTasks` (elle reste activée) ou supprimée (elle n'est pas activée). |
| `NTL-COMP-131` | Avertissement | `blockAppsReturn` sans application retirée que la stratégie de Microsoft connaisse. |

### Langues

| Code | Gravité | Signification |
|---|---|---|
| `NTL-LANG-101` | Erreur | Langue écrite dans une forme invalide : `fr-FR` attendu, ou un motif dans `languages.remove`. |
| `NTL-LANG-102` | Avertissement | Langue inconnue du catalogue : son module est cherché dans les sources sous ce nom. |
| `NTL-LANG-103` | Information | Langue répétée dans une liste. |
| `NTL-LANG-104` | Avertissement | Langue à la fois ajoutée et retirée : elle est ajoutée. |
| `NTL-LANG-105` | Avertissement | `languages.default` et la langue de `settings` ou de `unattend` diffèrent : la seconde l'emporte. |
| `NTL-LANG-106` | Avertissement | Langue retirée de l'image, alors que `settings` ou `unattend` l'emploie. |
| `NTL-LANG-107` | Avertissement | `languages.recovery` ou `languages.setup` sans traitement de WinRE ou de boot.wim (`bootImage`). |
| `NTL-LANG-108` | Erreur | Source de langues sans chemin. |
| `NTL-LANG-109` | Avertissement | Langue par défaut sans interface (`fr-BE`) : seuls les formats et le clavier changent. |
| `NTL-LANG-110` | Avertissement | Langue de repli égale à la langue par défaut. |
| `NTL-LANG-111` | Avertissement | Une édition par langue, sans langue à ajouter. |
| `NTL-LANG-112` | Avertissement | Une édition par langue, alors que `settings` ou `unattend` choisit la même langue pour toutes. |

### Mises à jour

| Code | Gravité | Signification |
|---|---|---|
| `NTL-UPD-020` | Avertissement | `updates.online` activé sans aucun type (`kinds` vide) : rien n'est cherché. |
| `NTL-UPD-021` | Avertissement | Type de `updates.online.kinds` qui ne se cherche pas en ligne (module linguistique, composant Windows PE…) : il est ignoré. |
| `NTL-UPD-022` | Erreur | Dossier `updates.online.folder` incorrect (caractère interdit). |
| `NTL-UPD-040` | Erreur | `updates.online.build` n'est ni un build et sa révision, ni un article. |
| `NTL-UPD-101` | Erreur | Mise à jour sans image cible (`targets` vaut `none`). |
| `NTL-UPD-102` | Avertissement | Mise à jour visant une image qui ne sera pas traitée (`winRE` sans `bootImage.serviceWinRE`, `bootWinPE` ou `bootSetup` sans traitement de boot.wim). |
| `NTL-UPD-103` | Avertissement | `resetBase` sans `startComponentCleanup` : sans effet. |
| `NTL-UPD-104` | Avertissement | Fichier de mise à jour inattendu : .msu, .cab ou dossier attendu. |
| `NTL-UPD-105` | Avertissement | Mise à jour indiquée plusieurs fois pour les mêmes éditions. |
| `NTL-UPD-106` | Erreur | Édition incorrecte : un index (`6`) ou un identifiant (`Professional`, `*Education*`). |
| `NTL-UPD-107` | Avertissement | `resetBase` et `resetBaseAtFirstStart` ensemble : le nettoyage est fait deux fois. |
| `NTL-UPD-108` | Erreur | `updates.defender.kit` n'est ni un .zip ni un .cab. |
| `NTL-UPD-109` | Erreur | `updates.defender.installer` n'est pas un .exe. |

### Pilotes

| Code | Gravité | Signification |
|---|---|---|
| `NTL-DRV-020` | Erreur | Pack de pilotes sans modèle, identifiant ni adresse. |
| `NTL-DRV-021` | Erreur | Adresse d'un pack qui n'est ni en https ni en http. |
| `NTL-DRV-022` | Erreur | Empreinte SHA-256 d'un pack mal écrite. |
| `NTL-DRV-023` | Erreur | `osVersion` d'un pack non reconnue (`11 24H2`, `10`, `PE 11`). |
| `NTL-DRV-024` | Erreur | Pack à une adresse http, ou programme .exe, sans empreinte SHA-256. |
| `NTL-DRV-101` | Erreur | Source ou pack de pilotes sans image cible. |
| `NTL-DRV-102` | Avertissement | Source ou pack de pilotes visant une image qui ne sera pas traitée (voir `NTL-UPD-102` ; le kit de déploiement réseau reçoit aussi les pilotes de `bootWinPE`). |
| `NTL-DRV-103` | Avertissement | `forceUnsigned` : pilotes non signés acceptés ; Windows 64 bits refusera de les charger (hors mode test). |
| `NTL-DRV-104` | Erreur | Entrée vide dans la liste des pilotes à supprimer. |
| `NTL-DRV-105` | Avertissement | Le motif retire tous les pilotes tiers (par exemple `*.inf`). |
| `NTL-DRV-106` | Avertissement | Pilote de Windows à supprimer dont dépend le démarrage, le disque, le réseau, le clavier ou l'affichage. |
| `NTL-DRV-107` | Avertissement | `onlyForHardware` sans aucune liste dans `drivers.hardware` : tous les pilotes sont ajoutés. |

### Registre

| Code | Gravité | Signification |
|---|---|---|
| `NTL-REG-101` | Erreur | Identifiant de réglage vide. |
| `NTL-REG-102` | Erreur | Réglage inconnu du catalogue (vérification faite lorsque le catalogue est disponible). |
| `NTL-REG-103` | Avertissement | Identifiant de réglage de forme inhabituelle (vérification faite sans catalogue) : `domaine.nom-du-reglage` en minuscules attendu. |
| `NTL-REG-104` | Avertissement | Réglage indiqué plusieurs fois. |
| `NTL-REG-105` | Avertissement | Fichier de registre : extension .reg attendue. |
| `NTL-REG-106` | Erreur | Opération de registre sans clé. |
| `NTL-REG-107` | Erreur | Clé absente de l'image : `HKLM\HARDWARE`, `HKCC`, profil d'un utilisateur ou racine inconnue. |
| `NTL-REG-108` | Avertissement | Jeu de contrôle écrit en dur (`ControlSet001`) : utilisez `CurrentControlSet`, résolu lors de la construction (le jeu actif d'une image capturée peut différer). |
| `NTL-REG-109` | Erreur | Donnée invalide pour le type de valeur (DWORD, QWORD ou binaire). |
| `NTL-REG-110` | Avertissement | Réglage qui affaiblit la sécurité (`security.disable-uac`, `security.disable-smartscreen`). |
| `NTL-REG-111` | Avertissement | `oobe.bypass-nro` n'est plus fiable à partir de la build 26200 : définissez un compte local dans le fichier de réponses. |
| `NTL-REG-112` | Avertissement | Ruche protégée (`SAM`, `SECURITY`, `COMPONENTS`, `DRIVERS`, `ELAM`) : écrite quand même. |
| `NTL-REG-113` | Avertissement | Suppression d'une clé essentielle de Windows : appliquée quand même. |
| `NTL-REG-114` | Erreur | Suppression de la racine d'une ruche. |

### Services

| Code | Gravité | Signification |
|---|---|---|
| `NTL-SVC-101` | Erreur | Nom de service vide. |
| `NTL-SVC-102` | Erreur | Nom de service invalide : nom court attendu (par exemple `DiagTrack`), sans « \ » ni « / ». |
| `NTL-SVC-103` | Avertissement | Service modifié plusieurs fois : seule la dernière modification compte. |
| `NTL-SVC-104` | Avertissement | Désactivation d'un service dont dépend une fonction importante (Windows Update, Microsoft Defender, Bureau à distance, Windows Hello, Bluetooth…). |
| `NTL-SVC-105` | Avertissement | Mode `boot` ou `system` : réservé aux pilotes chargés au démarrage. |
| `NTL-SVC-106` | Avertissement | Bureau à distance activé alors qu'un service dont il dépend est désactivé. |

### Paramètres système et fichiers

| Code | Gravité | Signification |
|---|---|---|
| `NTL-DISM-101` | Erreur | Langue ou paramètres régionaux invalides dans `settings` : forme `fr-FR` attendue. |
| `NTL-DISM-102` | Erreur | Disposition de clavier invalide dans `settings.inputLocale` : `040c:0000040c` (plusieurs séparées par « ; ») ou `fr-FR` attendu. |
| `NTL-DISM-103` | Erreur | Fuseau horaire invalide dans `settings.timeZone`, ou au format IANA (`Europe/Paris`) : identifiant Windows attendu (`Romance Standard Time`). |
| `NTL-DISM-104` | Avertissement | Associations d'applications par défaut : fichier .xml attendu (exporté par `dism /Export-DefaultAppAssociations`). |
| `NTL-DISM-105` | Avertissement | Langue inconnue du catalogue de langues. |
| `NTL-DISM-106` | Avertissement | Fuseau horaire inconnu du catalogue des fuseaux. |
| `NTL-DISM-160` | Erreur | `settings.edition` : identifiant d'édition attendu (`Professional`, `ServerDatacenter`). |
| `NTL-DISM-161` | Erreur | `settings.productKey` : 5 groupes de 5 caractères attendus. |
| `NTL-FILE-102` | Erreur | Destination de copie vide, ou hors de l'image (lettre de lecteur, chemin réseau, « .. »), ou qui traverse un lien de compatibilité (`Documents and Settings`) : chemin relatif à la racine de l'image attendu. |
| `NTL-FILE-103` | Avertissement | Disposition du menu Démarrer incompatible avec la version ciblée (.json pour Windows 11, .xml pour Windows 10). |
| `NTL-FILE-104` | Avertissement | Adresse du support OEM : URL http(s) complète attendue. |
| `NTL-FILE-105` | Avertissement | Logo OEM : image .bmp attendue (120 × 120 pixels). |
| `NTL-FILE-106` | Avertissement | La copie remplace un élément nécessaire à Windows ou écrit par NTLike. |
| `NTL-FILE-107` | Erreur | Copie sans image de destination (`targets` vide). |
| `NTL-FILE-108` | Avertissement | Copie destinée à une image qui n'est pas traitée (WinRE, boot.wim). |

### Ajouts à Windows

| Code | Gravité | Signification |
|---|---|---|
| `NTL-ADD-101` | Erreur | Certificat : fichier .cer, .crt, .pem, .p7b ou .pfx attendu. |
| `NTL-ADD-102` | Avertissement | Certificat sans clé privée dans le magasin personnel. |
| `NTL-ADD-110` | Erreur | Nom de réseau Wi-Fi vide ou de plus de 32 octets. |
| `NTL-ADD-111` | Erreur | Clé Wi-Fi manquante. |
| `NTL-ADD-112` | Avertissement | Clé ignorée : réseau Wi-Fi ouvert. |
| `NTL-ADD-120` | Erreur | Fichier `hosts` : adresse IP invalide. |
| `NTL-ADD-121` | Erreur | Fichier `hosts` : aucun nom, ou nom avec un espace ou `#`. |
| `NTL-ADD-130` | Erreur | Règle de pare-feu sans nom, ou texte contenant une barre verticale. |
| `NTL-ADD-131` | Erreur | Port invalide : `3389`, `5000-5010`, `RPC` ou `RPCEPMap` attendu. |
| `NTL-ADD-132` | Erreur | Ports indiqués sans protocole TCP ou UDP. |
| `NTL-ADD-133` | Erreur | Adresse distante invalide : adresse, sous-réseau, plage, `LocalSubnet`, `DNS`, `DHCP`, `WINS`, `DefaultGateway`, `Internet` ou `Intranet` attendu. |
| `NTL-ADD-134` | Erreur | Règle de pare-feu sans profil réseau. |
| `NTL-ADD-140` | Erreur | Nom de variable d'environnement vide ou contenant `=`. |
| `NTL-ADD-141` | Erreur | Mode `append` sans valeur. |
| `NTL-ADD-142` | Avertissement | Variable de Windows remplacée ou supprimée (`Path`, `ComSpec`…). |
| `NTL-ADD-150` | Erreur | Nom de service ou de dépendance invalide. |
| `NTL-ADD-151` | Erreur | Service sans ligne de commande. |
| `NTL-ADD-152` | Avertissement | Programme du service : chemin avec espaces sans guillemets. |
| `NTL-ADD-153` | Avertissement | Démarrage `boot` ou `system` d'un service qui n'est pas un pilote. |
| `NTL-ADD-160` | Erreur | Nom de tâche planifiée invalide. |
| `NTL-ADD-161` | Erreur | Tâche sans programme ni fichier XML. |
| `NTL-ADD-162` | Erreur | Heure de tâche invalide : `HH:mm` attendu. |
| `NTL-ADD-170` | Erreur | Nom de raccourci vide ou avec un caractère interdit. |
| `NTL-ADD-171` | Erreur | Raccourci sans cible. |
| `NTL-ADD-172` | Avertissement | Raccourci vers une adresse web : arguments et dossier ignorés. |
| `NTL-ADD-180` | Erreur | Chemin de police vide. |
| `NTL-ADD-190` | Erreur | Nom d'imprimante vide ou invalide. |
| `NTL-ADD-191` | Erreur | Imprimante réseau sans adresse ou sans pilote. |
| `NTL-ADD-200` | Erreur | Chemin de stratégie vide. |
| `NTL-ADD-210` | Erreur | Durée d'alimentation négative ou trop grande. |
| `NTL-ADD-220` | Erreur | Apparence : image .jpg, .png ou .bmp attendue, ou contenu illisible (WebP ou HEIC renommé, fichier vide). |
| `NTL-ADD-230` | Erreur | Carte réseau : adresse MAC invalide. |
| `NTL-ADD-231` | Erreur | Adresse fixe invalide ou sans préfixe (`192.168.1.10/24`). |
| `NTL-ADD-232` | Erreur | Passerelle ou serveur DNS : adresse IP attendue. |
| `NTL-ADD-233` | Erreur | Suffixe DNS, nouveau nom de carte ou poste invalide. |
| `NTL-ADD-234` | Erreur | Métrique, MTU ou VLAN hors limites. |
| `NTL-ADD-235` | Avertissement | La même adresse fixe serait donnée à plusieurs postes. |
| `NTL-ADD-236` | Avertissement | Passerelle hors du réseau de la carte. |
| `NTL-ADD-237` | Avertissement | Carte déjà réglée par une ligne précédente. |
| `NTL-ADD-238` | Avertissement | Le fichier de réponses joint le domaine avant que cette carte ne soit réglée. |
| `NTL-ADD-239` | Avertissement | Un fragment du fichier de réponses règle déjà cette carte et l'emporte. |
| `NTL-ADD-240` | Erreur | Proxy invalide : `proxy:3128` attendu, sans compte. |
| `NTL-ADD-241` | Erreur | Adresse du script de configuration automatique invalide. |
| `NTL-ADD-242` | Erreur | Exception du proxy vide, ou avec une espace, `;` ou un guillemet. |
| `NTL-ADD-243` | Avertissement | Exceptions sans proxy. |
| `NTL-ADD-245` | Erreur | Lecteur réseau : une lettre attendue. |
| `NTL-ADD-246` | Erreur | Lecteur réseau : `\\serveur\partage` ou adresse http(s) attendu. |
| `NTL-ADD-247` | Avertissement | Compte sans mot de passe, ou mot de passe sans compte. |
| `NTL-ADD-248` | Avertissement | Les utilisateurs du poste pourront lire le mot de passe du compte commun. |
| `NTL-ADD-249` | Avertissement | Lettre déjà utilisée par une ligne précédente : lecteur ignoré. |
| `NTL-ADD-250` | Avertissement | `C:` ou `D:`, d'habitude un disque du poste. |
| `NTL-ADD-251` | Avertissement | Compte commun connecté une seule fois : Windows redemandera le mot de passe. |
| `NTL-ADD-252` | Avertissement | Deux comptes pour un même serveur, ce que Windows refuse. |
| `NTL-ADD-253` | Avertissement | Adresse IPv6 ignorée : IPv6 est désactivé sur la carte. |
| `NTL-ADD-254` | Avertissement | Adresse fixe déjà donnée par une ligne précédente. |

### Commandes libres

| Code | Gravité | Signification |
|---|---|---|
| `NTL-CMD-101` | Erreur | Commande sans fichier ni contenu. |
| `NTL-CMD-102` | Avertissement | Fichier et contenu indiqués : le contenu est exécuté. |
| `NTL-CMD-103` | Erreur | `{mount}` utilisé à un moment où aucune image n'est montée. |
| `NTL-CMD-104` | Avertissement | Moment jamais atteint avec ces réglages (WinRE ou boot.wim non traité). |
| `NTL-CMD-105` | Erreur | Délai négatif. |
| `NTL-CMD-106` | Avertissement | Aucun code de succès : `0` est utilisé. |

### Import

Remarques de `ntlike preset import`, montrées avant de reprendre un fichier.

| Code | Gravité | Signification |
|---|---|---|
| `NTL-IMP-001` | Avertissement | Le fichier de réponses écrit avec le preset différera de l'original à cet endroit. |
| `NTL-IMP-002` | Information | Réglages sans équivalent, gardés en XML dans `unattend.fragments`. |
| `NTL-IMP-003` | Avertissement | Partie du fichier que Windows ne lit pas : elle n'est pas reprise. |
| `NTL-IMP-004` | Information | Les commentaires du fichier ne sont pas repris. |
| `NTL-IMP-005` | Avertissement | Un mot de passe reste en clair dans un réglage gardé en XML. |
| `NTL-IMP-006` | Avertissement | Fichier déjà employé par Windows, qui en a effacé les mots de passe : ils sont à saisir. |
| `NTL-IMP-007` | Information | Commande ajoutée par NTLike lui-même : il la remettra, elle n'est pas reprise. |
| `NTL-IMP-008` | Avertissement | Réglages Linux repris dans un preset Windows, ou l'inverse : ils sont sans effet. |

### Fichier de réponses

| Code | Gravité | Signification |
|---|---|---|
| `NTL-UNATT-101` | Avertissement | Fichier de réponses activé mais utilisé nulle part (ni support, ni image, ni déploiement). |
| `NTL-UNATT-102` | Information | Fichier de réponses désactivé alors que des réglages y sont définis : ils seront ignorés. |
| `NTL-UNATT-103` | Information | Fichier de réponses personnalisé utilisé tel quel : les autres réglages d'`unattend`, la jonction au domaine et les commandes de NTLike n'y sont pas ajoutés. |
| `NTL-UNATT-104` | Erreur | Langue invalide (`uiLanguage`, `systemLocale`, `userLocale`) : forme `fr-FR` attendue. |
| `NTL-UNATT-105` | Erreur | Disposition de clavier invalide (`inputLocale`). |
| `NTL-UNATT-106` | Erreur | Fuseau horaire invalide ou au format IANA (`timeZone`). |
| `NTL-UNATT-107` | Erreur | Clé de produit invalide : 5 groupes de 5 caractères. |
| `NTL-UNATT-108` | Avertissement | Index et nom d'édition indiqués ensemble : l'index est prioritaire. |
| `NTL-UNATT-109` | Erreur | Index d'édition inférieur à 1. |
| `NTL-UNATT-110` | Avertissement | Disposition de disque sans effacement : le partitionnement échouera si le disque contient déjà des partitions. |
| `NTL-UNATT-111` | Information | Le disque indiqué, ou choisi par `targetDisk`, sera entièrement effacé, sans confirmation. |
| `NTL-UNATT-112` | Erreur | Disposition de disque invalide : numéro de disque négatif, partition EFI ou partition système (BIOS) de moins de 100 Mo, taille de la partition de récupération nulle. |
| `NTL-UNATT-113` | Erreur | Nom d'ordinateur (mode `fixed`) ou modèle (mode `pattern`) manquant. |
| `NTL-UNATT-114` | Erreur | Nom d'ordinateur (ou noms prévus par le modèle : texte fixe et longueurs des jetons) de plus de 15 caractères. |
| `NTL-UNATT-115` | Erreur | Caractères interdits dans le nom d'ordinateur (espace, `. , ; : * ? " < > \| / \ @ # $ % ( ) + = [ ] { } ~ ^ ' ! &`, accent grave). |
| `NTL-UNATT-116` | Erreur | Nom d'ordinateur composé uniquement de chiffres. |
| `NTL-UNATT-117` | Erreur | `*` (nom aléatoire) en mode `fixed` ou `pattern` : choisissez le mode `random`. |
| `NTL-UNATT-118` | Erreur | Nom d'ordinateur non conforme au DNS (lettre accentuée, « _ », tiret initial ou final). |
| `NTL-UNATT-119` | Avertissement | Nom ignoré : indiqué en mode `random`, ou nom proposé en mode `prompt` contraire aux règles d'un modèle, ou `*`. |
| `NTL-UNATT-120` | Erreur | Jeton inconnu dans le modèle de nom, ou longueur de jeton hors de 1 à 15. |
| `NTL-UNATT-121` | Erreur | Modèle de nom sans jeton : utilisez le mode `fixed` pour un nom fixe. |
| `NTL-UNATT-122` | Erreur | Nom d'ordinateur identique au nom d'un compte local. |
| `NTL-UNATT-123` | Erreur | Nom de compte local vide, de plus de 20 caractères, avec un caractère interdit ou un point final. |
| `NTL-UNATT-124` | Erreur | Nom de compte réservé par Windows (Administrateur, Invité, System…). |
| `NTL-UNATT-125` | Erreur | Compte local défini plusieurs fois. |
| `NTL-UNATT-126` | Avertissement | Compte local sans mot de passe. |
| `NTL-UNATT-127` | Avertissement | Aucun compte local administrateur (ni administrateur intégré activé). |
| `NTL-UNATT-128` | Information | Aucun compte local : l'installation demandera d'en créer un. |
| `NTL-UNATT-129` | Avertissement | Administrateur intégré activé sans mot de passe. |
| `NTL-UNATT-130` | Erreur | Ouverture de session automatique sans compte (`username`). |
| `NTL-UNATT-131` | Avertissement | Ouverture de session automatique sans mot de passe. |
| `NTL-UNATT-132` | Erreur | Nombre d'ouvertures de session automatiques inférieur à 1. |
| `NTL-UNATT-133` | Avertissement | Ouverture de session automatique avec un compte qui n'est pas défini dans `localAccounts`. |
| `NTL-UNATT-134` | Avertissement | `bypassNetworkRequirement` (BypassNRO) sur une build 26200 ou plus récente sans compte local : il n'est plus fiable. |
| `NTL-UNATT-135` | Information | Mots de passe des comptes masqués (`hidePasswords`) : encodage base64, pas un chiffrement. |
| `NTL-UNATT-136` | Avertissement | Mots de passe des comptes écrits en clair dans le fichier de réponses (`hidePasswords` désactivé). |
| `NTL-UNATT-137` | Avertissement | Le fichier de réponses contient des mots de passe mais ne sera pas supprimé après l'installation (`postSetup.cleanupAnswerFiles`). |
| `NTL-UNATT-138` | Erreur | Commande vide dans le fichier de réponses. |
| `NTL-UNATT-139` | Erreur | `willReboot` invalide : `Never`, `Always` ou `OnRequest` attendu. |
| `NTL-UNATT-140` | Avertissement | Contrôle de compte d'utilisateur désactivé (`disableUac`). |
| `NTL-UNATT-141` | Erreur | Nom complet d'un compte de plus de 256 caractères. |
| `NTL-UNATT-142` | Avertissement | Disposition de disque, contournement matériel, pilotes ou commandes de Windows PE sans `writeToMedia` : ils ne s'appliquent que depuis le support. |
| `NTL-UNATT-143` | Information | `copyProfile` : utile seulement pour une image de référence préparée en mode audit puis capturée. |
| `NTL-UNATT-144` | Avertissement | Windows Server sans mot de passe de l'administrateur : l'installation s'arrêtera pour le demander. |
| `NTL-UNATT-145` | Avertissement | Fichier de réponses personnalisé : fichier .xml attendu. |
| `NTL-UNATT-146` | Avertissement | Langue inconnue du catalogue de langues. |
| `NTL-UNATT-147` | Avertissement | Fuseau horaire inconnu du catalogue des fuseaux. |
| `NTL-UNATT-148` | Avertissement | Partition de récupération de moins de 500 Mo : probablement trop petite pour WinRE et ses mises à jour. |
| `NTL-UNATT-149` | Avertissement | Nom d'ordinateur fixe avec un déploiement WDS (fichier de réponses associé), par le kit réseau ou d'une image capturée par FOG : tous les postes porteraient le même nom. |
| `NTL-UNATT-150` | Erreur | Nom d'ordinateur d'un seul caractère : un nom d'hôte DNS en compte au moins deux. |
| `NTL-UNATT-151` | Erreur | Nom d'ordinateur réservé : abréviation SDDL de deux lettres (`BA`, `SY`, `DC`…), `GATEWAY`, `GW`, `TAC` ou mot réservé de Windows (`SERVER`, `DOMAIN`, `USERS`…). |
| `NTL-UNATT-152` | Erreur | Fragment invalide : XML mal formé, composant sans nom ou passe inconnue. |
| `NTL-UNATT-153` | Avertissement | Fragment d'une passe de Windows PE alors que le fichier de réponses n'est pas écrit sur le support. |
| `NTL-UNATT-154` | Erreur | Adresse ignorée invalide : adresse MAC ou préfixe de 6 à 12 chiffres hexadécimaux attendu. |
| `NTL-UNATT-155` | Avertissement | Nom d'après l'adresse de l'hôte FOG, sans intégration FOG ou sans accès SSH pour installer le script qui la donne au poste. Sans cette adresse, le nom vient de la carte filaire intégrée ; avec `computerNameFallback: none`, l'ordinateur n'est ni renommé ni joint. |
| `NTL-UNATT-156` | Information | Carte de référence ou nom de repli choisis sans modèle de nom : sans effet. |
| `NTL-UNATT-180` | Erreur | Tailles de `targetDisk` : minimum supérieur au maximum, ou valeur inférieure à 1 Go. |
| `NTL-UNATT-181` | Avertissement | `targetDisk.allowUsb` : un disque USB laissé sur le poste peut être effacé. |
| `NTL-UNATT-182` | Avertissement | Un fragment, ou le fichier de réponses personnalisé, met Windows en mode S (`SkuPolicyRequired`) : seules les applications du Microsoft Store s'ouvriront. |

### Domaine

| Code | Gravité | Signification |
|---|---|---|
| `NTL-DOM-101` | Erreur | Nom de groupe de travail manquant ou invalide (15 caractères au plus, sans `" / \ [ ] : ; \| = , + * ? < >`). |
| `NTL-DOM-102` | Erreur | Nom du domaine manquant. |
| `NTL-DOM-103` | Erreur | Compte de jonction manquant. |
| `NTL-DOM-104` | Erreur | Mot de passe du compte de jonction manquant. |
| `NTL-DOM-105` | Erreur | Compte de jonction refusé : nom seul ou UPN attendu, pas la forme `DOMAINE\compte` ; indiquez le domaine du compte dans `credentialDomain` si besoin. |
| `NTL-DOM-106` | Erreur | Nom de domaine invalide : nom DNS attendu (`corp.contoso.local`). |
| `NTL-DOM-107` | Avertissement | Nom de domaine sur un seul niveau : préférez le nom DNS complet. |
| `NTL-DOM-108` | Erreur | Unité d'organisation qui n'a pas la forme d'un nom distinctif terminé par le domaine (`OU=Postes,DC=corp,DC=contoso,DC=local`). |
| `NTL-DOM-109` | Erreur | Méthode de jonction passant par le fichier de réponses alors qu'il n'est pas produit, ou qu'un fichier personnalisé est utilisé tel quel. |
| `NTL-DOM-110` | Avertissement | Jonction par fichier de réponses : le mot de passe de jonction (ou celui du compte ordinateur créé à l'avance) y est écrit en clair, il n'est jamais masqué. |
| `NTL-DOM-111` | Erreur | Jonction hors ligne sans fichier (`offlineBlobFile`). |
| `NTL-DOM-112` | Information | Un fichier de jonction hors ligne correspond à un seul compte ordinateur : un preset (ou un fichier) par poste. |
| `NTL-DOM-113` | Avertissement | Jonction après installation sans attente du réseau (`postSetup.waitForNetwork`). |
| `NTL-DOM-114` | Avertissement | Jonction après installation : de 1 à 100 tentatives et de 0 à 3600 secondes entre deux tentatives ; la valeur est ramenée dans cet intervalle. |
| `NTL-DOM-115` | Avertissement | Jonction déléguée au client FOG alors que l'intégration FOG est désactivée : le client doit déjà être dans l'image ou être installé autrement. |
| `NTL-DOM-116` | Avertissement | Jonction déléguée au client FOG, que le preset n'installe pas : le client doit déjà être dans l'image ou être installé autrement. |
| `NTL-DOM-117` | Information | Jonction par le client FOG : les identifiants ne sont remis qu'à un hôte approuvé dans FOG. |
| `NTL-DOM-118` | Avertissement | Administrateurs locaux du domaine sans jonction réalisée par NTLike (fichier de réponses, hors ligne ou après l'installation) : ils sont ignorés. |
| `NTL-DOM-119` | Avertissement | Administrateur local ignoré : `DOMAINE\groupe`, `groupe@domaine` ou, si `domain` est renseigné, nom seul attendu. |
| `NTL-DOM-120` | Erreur | Entrée vide dans la liste des administrateurs locaux. |
| `NTL-DOM-121` | Information | Paramètres de jonction ignorés par le mode choisi. |
| `NTL-DOM-122` | Avertissement | Jonction après installation : le mot de passe de jonction est stocké dans l'image jusqu'à la jonction. |
| `NTL-DOM-123` | Avertissement | Jonction hors ligne avec un déploiement en série (WDS, FOG, kit réseau) : tous les postes réutiliseraient le même compte ordinateur. |
| `NTL-DOM-124` | Information | Jonction hors ligne avec un nom d'ordinateur non fixe : donnez au poste le nom utilisé lors de `djoin /provision /machine`. |
| `NTL-DOM-125` | Erreur | Domaine du compte de jonction (`credentialDomain`) invalide : nom NetBIOS ou DNS attendu. |
| `NTL-DOM-140` | Avertissement | Jonction par le client FOG et inscription automatique sans l'extension qui donne le domaine : les postes inscrits seuls ne sont pas joints. |
| `NTL-DOM-141` | Avertissement | Jonction par le client FOG et inscription sans déploiement immédiat : l'agent attend une approbation dans FOG. |
| `NTL-DOM-142` | Information | `checkExistingAccount` sans jonction après l'installation : sans effet. |

### Post-installation

| Code | Gravité | Signification |
|---|---|---|
| `NTL-POST-101` | Avertissement | Logiciel sans nom : les journaux lui donnent un nom générique. |
| `NTL-POST-102` | Avertissement | Logiciel ou script indiqué plusieurs fois (même nom). |
| `NTL-POST-103` | Erreur | Logiciel sans fichier (`source`) ou, pour `command`, sans fichier ni ligne de commande. |
| `NTL-POST-104` | Erreur | Paquet winget ou Chocolatey sans identifiant (`packageId`). |
| `NTL-POST-105` | Avertissement | Adresse http sans `sha256` : le fichier peut être modifié en chemin. |
| `NTL-POST-106` | Erreur | Adresse de téléchargement non prise en charge (https attendu). |
| `NTL-POST-107` | Avertissement | Extension inattendue pour le type de logiciel. |
| `NTL-POST-108` | Avertissement | Logiciel qui a besoin du réseau alors que `waitForNetwork` est désactivé. |
| `NTL-POST-109` | Avertissement | Phase `firstLogon` sans fichier de réponses produit : elle est lancée par une valeur RunOnce, à la première ouverture de session d'un administrateur seulement. |
| `NTL-POST-110` | Avertissement | Phase `firstLogon` avec un fichier de réponses personnalisé, que NTLike ne modifie pas : même lancement par RunOnce. |
| `NTL-POST-111` | Avertissement | Installateur pour la machine (exe, msix, Chocolatey) en phase `everyUserFirstLogon`, qui s'exécute sans élévation. Pour un `.msi`, c'est le paquet qui le dit. |
| `NTL-POST-112` | Avertissement | Délai maximal de 0 ou moins : illimité. Un installateur ou un script bloqué bloquerait toute la post-installation. |
| `NTL-POST-113` | Avertissement | Aucun code de sortie de réussite : seul 0 est accepté. |
| `NTL-POST-114` | Avertissement | Script sans nom : les journaux lui donnent un nom générique. |
| `NTL-POST-115` | Erreur | Script sans fichier (`path`) ni contenu (`content`). |
| `NTL-POST-116` | Avertissement | Script avec un fichier et un contenu : le contenu est utilisé. |
| `NTL-POST-117` | Avertissement | Extension de script inattendue (.ps1 pour PowerShell, .cmd ou .bat pour cmd). |
| `NTL-POST-118` | Erreur | Délai d'attente du réseau inférieur à 1 seconde. |
| `NTL-POST-119` | Avertissement | Dossier des journaux refusé (chemin local absolu, sans accent ni ``& \| < > ^ " !``) : le dossier par défaut est utilisé. |
| `NTL-POST-120` | Avertissement | `copyWholeFolder` avec une URL : ignoré, seul le fichier est téléchargé. |
| `NTL-POST-121` | Erreur | Adresse qui contient des identifiants : lisibles dans l'image et sans effet au téléchargement. |
| `NTL-POST-122` | Erreur | Empreinte SHA-256 invalide (64 caractères hexadécimaux attendus). |
| `NTL-POST-123` | Erreur | Identifiant ou version de paquet winget ou Chocolatey invalide. |
| `NTL-POST-124` | Erreur | `copyWholeFolder` à la racine d'un lecteur ou d'un partage : tout son contenu serait copié. |
| `NTL-POST-125` | Erreur | Adresse du script de Chocolatey (`chocolateyBootstrapUrl`) inutilisable ou avec des identifiants. |
| `NTL-POST-126` | Erreur | `detection` sans son critère, ou critère illisible (code de produit, clé, version minimale). |
| `NTL-POST-127` | Avertissement | `{secret}` sans `secretArguments`, ou `secretArguments` pour un type qui ne reçoit pas d'arguments (msix, registry). |
| `NTL-POST-128` | Avertissement | `embed` sans effet : fichier local, déjà copié, ou paquet Chocolatey. |
| `NTL-POST-129` | Avertissement | `minimumBuild` plus grand que `maximumBuild` : l'élément n'est jamais exécuté. |
| `NTL-POST-130` | Avertissement | `restartAfter` dans la phase `everyUserFirstLogon` : sans effet. |
| `NTL-POST-131` | Avertissement | Ouvertures de session automatiques trop peu nombreuses pour les redémarrages de la phase `firstLogon` (compte non administrateur). |
| `NTL-POST-132` | Erreur | `workingDirectory` invalide. |
| `NTL-POST-133` | Avertissement | `maximumRestarts` à 0 ou moins : `restartAfter` est sans effet. |
| `NTL-POST-134` | Avertissement | Script de Chocolatey en http : il peut être modifié en chemin. |
| `NTL-POST-135` | Avertissement | `snapin` à `only` sans snapin FOG demandé : le logiciel ne serait installé nulle part. |
| `NTL-POST-136` | Avertissement | `launch` à `beforeOobe` avec `restartAfter` : le redémarrage et la suite attendent la fin de l'installation. |
| `NTL-POST-137` | Avertissement | Paquet .msi pour un seul utilisateur (`MSIINSTALLPERUSER=1`) installé avant toute session : choisissez la phase `everyUserFirstLogon`. |
| `NTL-RAP-101` | Avertissement | `report.folder` n'est pas un chemin réseau : il est ignoré. |
| `NTL-RAP-102` | Avertissement | `report.folder` sans jonction au domaine : le partage doit accepter les anonymes. |
| `NTL-RAP-103` | Avertissement | Rapports vers FOG sans snapins produits ni publication. |
| `NTL-RAP-104` | Information | Rapports vers FOG sans client FOG dans l'image. |
| `NTL-RAP-105` | Information | `report.folder` sur une image Linux, dont les rapports passent par FOG. |

### Support, éditions et ISO

| Code | Gravité | Signification |
|---|---|---|
| `NTL-ISO-101` | Erreur | Étiquette de l'ISO vide. |
| `NTL-ISO-102` | Erreur | Étiquette de l'ISO de plus de 32 caractères. |
| `NTL-ISO-103` | Erreur | Caractères interdits dans l'étiquette (`" \ / : * ? < > \|`, caractères de contrôle). |
| `NTL-ISO-104` | Avertissement | Étiquette avec des caractères autres que majuscules, chiffres et « _ ». |
| `NTL-ISO-105` | Avertissement | Chemin de l'ISO sans extension .iso. |
| `NTL-ISO-106` | Erreur | Jeton `{mount}` dans le chemin de l'ISO (l'image est démontée à ce moment-là) : utilisez `{output}`. |
| `NTL-ISO-107` | Information | Chemin de l'ISO indiqué alors que la création d'ISO est désactivée. |
| `NTL-MEDIA-101` | Erreur | Découpage (.swm) impossible avec la compression `recovery` (ESD). |
| `NTL-MEDIA-102` | Erreur | Taille de découpage inférieure à 1 Mo. |
| `NTL-MEDIA-103` | Erreur | Édition renommée plusieurs fois (même index). |
| `NTL-MEDIA-104` | Erreur | Index d'édition à renommer inférieur à 1. |
| `NTL-MEDIA-105` | Avertissement | Renommage sans nom ni description : sans effet. |
| `NTL-MEDIA-107` | Avertissement | Traitement de boot.wim activé (`bootImage.enabled`) sans index à traiter (`processWinPE`, `processSetup`). |
| `NTL-MEDIA-108` | Avertissement | Contournement des exigences matérielles sans traitement du programme d'installation (boot.wim, index 2). |
| `NTL-MEDIA-109` | Avertissement | Taille de découpage de 4096 Mo ou plus : les fichiers .swm ne tiennent pas sur une clé USB en FAT32. |
| `NTL-MEDIA-120` | Erreur | Fichier du support sans source. |
| `NTL-MEDIA-121` | Erreur | Destination invalide sur le support : chemin relatif à sa racine attendu. |
| `NTL-MEDIA-122` | Avertissement | Fichier nécessaire à l'installation remplacé sur le support. |
| `NTL-MEDIA-123` | Erreur | Chemin à retirer du support invalide, ou racine du support. |
| `NTL-MEDIA-124` | Avertissement | Fichier nécessaire à l'installation retiré du support. |
| `NTL-MEDIA-125` | Erreur | `media.setupProductKey` : 5 groupes de 5 caractères attendus. |
| `NTL-VHD-101` | Erreur | Chemin du disque virtuel refusé par Windows. |
| `NTL-VHD-102` | Erreur | Taille du disque virtuel hors limites : 1 à 65536 Go (.vhdx), 2040 Go au plus (.vhd). |
| `NTL-VHD-103` | Avertissement | Disque virtuel de moins de 20 Go : Windows n'y tiendra sans doute pas. |
| `NTL-VHD-104` | Erreur | Index de l'édition du disque virtuel inférieur à 1. |

### Conversion d'images

Ces codes ne viennent pas d'un preset, mais de `ntlike image convert`, `edit` et `merge`, et de la fenêtre « Convertir » de la page « Source ».

| Code | Gravité | Signification |
|---|---|---|
| `NTL-IMG-001` | Erreur | Aucune édition à écrire, plusieurs éditions pour un disque virtuel, ou source qui est déjà un disque virtuel. |
| `NTL-IMG-002` | Erreur | Édition absente de la source. |
| `NTL-IMG-003` | Erreur | Résultat sans chemin, chemin inutilisable, ou extension qui n'est pas celle du format. |
| `NTL-IMG-004` | Erreur | Le résultat existe déjà, ou ses parties `.swm` porteraient le nom de celles d'une autre image : `--force`, ou la confirmation de la fenêtre, les remplace. |
| `NTL-IMG-005` | Erreur | Le résultat écraserait une source, ou serait dans le dossier d'une source. |
| `NTL-IMG-006` | Erreur | Un dossier ou un ISO sans support complet parmi les sources. |
| `NTL-IMG-007` | Erreur | Parties d'un jeu .swm qui n'ont pas le même nom. |
| `NTL-IMG-008` | Erreur | Taille d'une partie ou du disque hors limites. |
| `NTL-IMG-009` | Erreur | Caractère interdit dans le nom ou la description d'une édition. |
| `NTL-IMG-101` | Avertissement | Éditions d'une architecture que ce programme d'installation n'installe pas. |
| `NTL-IMG-102` | Avertissement | Éditions plus récentes que le programme d'installation. |
| `NTL-IMG-103` | Avertissement | `ei.cfg` changé ou ajouté, ou `PID.txt` retiré sur le résultat, pour que toutes les éditions soient proposées. |
| `NTL-IMG-104` | Avertissement | Le fichier de réponses du support choisit une édition : il est copié tel quel. |
| `NTL-IMG-105` | Avertissement | Plusieurs éditions portent le même nom. |
| `NTL-IMG-106` | Avertissement | Plusieurs versions de Windows sur un même support : Microsoft ne le décrit pas. |
| `NTL-IMG-107` | Avertissement | Fichier trop grand pour une clé FAT32. |
| `NTL-IMG-108` | Information | Compression ESD, la plus lente. |
| `NTL-IMG-109` | Avertissement | `ei.cfg` ou `PID.txt` gardé alors qu'il choisit une édition qui peut manquer au résultat. |
| `NTL-IMG-110` | Information | Nom d'édition changé pour rester unique. |

### FOG

| Code | Gravité | Signification |
|---|---|---|
| `NTL-FOG-040` | Avertissement | Extension d'inscription sans accès SSH : à installer à la main avec `{output}\FOG\Registration\install.sh`, qu'écrit aussi `ntlike fog artifacts --only registration`. |
| `NTL-FOG-041` | Erreur | Modèle de nom de l'extension invalide, ou jetons de FOG et de Windows mélangés. |
| `NTL-FOG-042` | Avertissement | Modèle de nom de l'inscription, avec ou sans extension, différent de celui du fichier de réponses (l'adresse MAC seule est acceptée), ou nom demandé pendant l'installation. Avec `computerNameFallback: none`, la jonction attend tant que les noms diffèrent. |
| `NTL-FOG-043` | Information | L'extension donne le domaine, mais le compte de jonction reste celui des réglages de FOG. |
| `NTL-FOG-044` | Avertissement | Disque principal qui n'est pas un chemin Linux (`/dev/…`). |
| `NTL-FOG-045` | Information | Docks connus (`computerNameIgnoredAddresses`) et inscription sans `smbiosIdentity` `register` : un ordinateur neuf sur un dock déjà connu est pris pour un autre. |
| `NTL-FOG-101` | Erreur | Adresse du serveur FOG invalide : adresse de l'interface web attendue (`https://fog.exemple.local/fog` ; sans schéma, https est supposé). |
| `NTL-FOG-102` | Avertissement | Identifiants de l'API FOG envoyés en http : NTLike s'y refuse sans `allowInsecureHttp`, et FOG 1.8 les refuse aussi (sauf réglage contraire du serveur). |
| `NTL-FOG-103` | Avertissement | Adresse du serveur FOG par défaut (`fog-server`). |
| `NTL-FOG-104` | Avertissement | Erreurs de certificat ignorées : les jetons pourraient être interceptés. |
| `NTL-FOG-105` | Avertissement | Jeton FOG en clair de format inattendu (`fog_` suivi de 128 caractères hexadécimaux, ou jeton base64 de l'interface FOG). |
| `NTL-FOG-106` | Avertissement | Identifiants de l'API FOG incomplets pour la méthode `authMode` : l'API historique exige le jeton d'API et le jeton utilisateur, OAuth l'identifiant et le secret du client (un jeton `fog_…` de l'API v1 suffit à lui seul). |
| `NTL-FOG-107` | Erreur | Adresse du serveur pour le client FOG : nom d'hôte ou adresse IP seul attendu. |
| `NTL-FOG-108` | Erreur | Client FOG : paquet .msi attendu. |
| `NTL-FOG-110` | Erreur | Nom d'image FOG de plus de 40 caractères. |
| `NTL-FOG-111` | Erreur | Dossier d'image FOG refusé (« / », « \ » ou nom réservé : `.`, `..`, `.chunks`, `.fog-pull`, `postdownloadscripts`, `dev`). |
| `NTL-FOG-112` | Avertissement | Dossier d'image FOG : lettres, chiffres, « - » et « _ » conseillés. |
| `NTL-FOG-113` | Erreur | Identifiant de système FOG inconnu (9 = Windows 10, 10 = Windows 11, 11 = Windows Server). |
| `NTL-FOG-114` | Erreur | Type d'image (1 à 4) ou de partition (1 à 12) FOG inconnu. |
| `NTL-FOG-115` | Erreur | Groupe de stockage FOG inférieur à 1. |
| `NTL-FOG-116` | Avertissement | Menu iPXE demandé alors que le kit de déploiement réseau n'est pas activé. |
| `NTL-FOG-117` | Avertissement | Snapins demandés, mais aucun logiciel de post-installation activé n'en fait un. |
| `NTL-FOG-118` | Avertissement | Intégration FOG activée sans rien à produire. |
| `NTL-FOG-120` | Information | Image de référence FOG : ajoutez `system.prevent-device-encryption`, sinon le chiffrement automatique du disque empêcherait la capture. |
| `NTL-FOG-121` | Avertissement | Identifiant de système FOG qui ne correspond pas à un Windows récent. |
| `NTL-FOG-122` | Avertissement | Système FOG 99 (« Other ») : aucun nom d'ordinateur écrit sur le disque déployé, images redimensionnables refusées. |
| `NTL-FOG-123` | Avertissement | Jonction après l'installation (choisie, ou due à `computerNameFallback: none` ou à un nom demandé) avec le kit de capture : seule la machine de référence est jointe, pas les postes déployés à partir de son image. |
| `NTL-FOG-124` | Avertissement | Nom que les postes déployés ne gardent pas : modèle avec le kit de capture (seule la machine de référence le reçoit), ou nom demandé avec le client FOG (il donne celui de l'hôte). |
| `NTL-FOG-125` | Erreur | Client FOG à installer sans paquet, ou sans programme pour Linux : indiquez `clientMsiPath` ou `clientDownloadUrl`. |
| `NTL-FOG-126` | Erreur | Adresse de téléchargement du client FOG invalide, ou en http sans empreinte `clientMsiSha256`. |
| `NTL-FOG-127` | Erreur | Empreinte SHA-256 du client FOG ou de l'autorité de FOG invalide. |
| `NTL-FOG-128` | Erreur | Menu iPXE : adresse des fichiers du kit ou nom de l'entrée invalide. |
| `NTL-FOG-130` | Avertissement | Nom de l'hôte de la capture adapté : 15 caractères au plus, lettres sans accent, chiffres et tirets. |
| `NTL-FOG-131` | Erreur | Mémoire de la machine de capture hors limites (32 Mo à 12 To). |
| `NTL-FOG-132` | Avertissement | Moins de 1024 Mo de mémoire : FOG ne démarrera sans doute pas. |
| `NTL-FOG-133` | Erreur | Taille du disque de capture hors limites (1 à 65536 Go). |
| `NTL-FOG-134` | Avertissement | Disque de capture de moins de 20 Go : Windows n'y tiendra sans doute pas. |
| `NTL-FOG-135` | Erreur | Index de l'édition capturée inférieur à 1. |
| `NTL-FOG-136` | Erreur | Délai de la capture inférieur à 1 minute. |
| `NTL-FOG-137` | Erreur | Pilotes par modèle : nom du modèle vide. |
| `NTL-FOG-138` | Erreur | Pilotes par modèle : ni dossier des pilotes, ni pack. |
| `NTL-FOG-139` | Avertissement | Pilotes par modèle sans aucun modèle activé. |
| `NTL-FOG-140` | Erreur | Dossier des pilotes sur le serveur FOG : chemin Linux absolu attendu, sans `..`. |
| `NTL-FOG-141` | Erreur | Serveur SSH : nom ou adresse IP attendu. |
| `NTL-FOG-142` | Erreur | Port SSH hors limites (1 à 65535). |
| `NTL-FOG-143` | Avertissement | Compte SSH absent, ou sans mot de passe ni clé. |
| `NTL-FOG-144` | Avertissement | Empreinte SSH du serveur FOG, ou du nœud de stockage, absente : rien n'est envoyé avant son enregistrement. |
| `NTL-FOG-145` | Erreur | Empreinte SSH non valide (`SHA256:` et 43 caractères attendus). |
| `NTL-FOG-146` | Erreur | Image FOG Linux : système de fichiers autre que `ext4`, `xfs` ou `btrfs`. |
| `NTL-FOG-147` | Erreur | Image FOG Linux : partition d'échange hors limites (0 à 1 048 576 Mo). |
| `NTL-FOG-148` | Avertissement | `imageTypeId` autre que 1 : l'image faite sans FOS est toujours à un disque redimensionnable. |
| `NTL-FOG-149` | Avertissement | Image FOG Linux sans compte : aucune ouverture de session possible sur les postes. |
| `NTL-FOG-150` | Information | Nom d'ordinateur du preset Linux, qui remplacera celui de FOG au premier démarrage. |
| `NTL-FOG-151` | Avertissement | Image faite sans machine et accès SSH non activé : ses fichiers restent dans `{output}\FOG\Images`. |
| `NTL-FOG-201` | Erreur | Compression de l'image FOG hors de 0 à 22. |
| `NTL-FOG-202` | Avertissement | Inscription des postes ou menu PXE sans `fog.publish.enabled` : ils ne sont appliqués qu'à la publication. |
| `NTL-FOG-203` | Avertissement | Publication FOG sans jeton d'API ni client OAuth. |
| `NTL-FOG-204` | Avertissement | Envoi de snapins, mais aucun logiciel de post-installation activé n'en fait un. |
| `NTL-FOG-205` | Avertissement | Envoi du WinPE sans kit de déploiement réseau. |
| `NTL-FOG-206` | Avertissement | Envoi du WinPE sans compte de l'interface web de FOG ; seule l'entrée de menu est créée, si `ipxeFilesBaseUrl` est renseigné. |
| `NTL-FOG-207` | Avertissement | Compte de l'interface web de FOG incomplet. |
| `NTL-FOG-208` | Erreur | Nom de groupe FOG vide ou de plus de 50 caractères. |
| `NTL-FOG-209` | Avertissement | Réglages Active Directory de FOG demandés sans `domain.domain`. |
| `NTL-FOG-210` | Avertissement | Réglages de groupe FOG sans groupe. |
| `NTL-FOG-211` | Erreur | Identifiant du profil d'inscription : minuscules, chiffres et tirets, 64 au maximum. |
| `NTL-FOG-212` | Erreur | Premier numéro négatif. |
| `NTL-FOG-213` | Erreur | Modèle de nom des postes vide. |
| `NTL-FOG-214` | Avertissement | Modèle de nom que Windows refuserait (plus de 15 caractères, caractère interdit ou chiffres seuls). |
| `NTL-FOG-215` | Avertissement | Modèle de nom sans jeton (deuxième poste refusé), ou avec `{SYSSERIAL}` et `*` ensemble. |
| `NTL-FOG-216` | Avertissement | Groupes d'un profil d'inscription sans compte de l'interface web de FOG. |
| `NTL-FOG-217` | Avertissement | Plusieurs groupes sans numéro dans le nom : FOG n'accepte que le premier. |
| `NTL-FOG-218` | Avertissement | Clé de produit d'inscription ignorée : FOG n'enregistre que celle du firmware. |
| `NTL-FOG-219` | Avertissement | Tout poste inconnu qui démarre par le réseau sera effacé et installé sans question : l'entrée par défaut du menu est celle du preset, ou `fog.reg` si le nom n'a pas de numéro. |
| `NTL-FOG-220` | Erreur | Durée du menu PXE négative. |
| `NTL-FOG-221` | Erreur | Méthode de démarrage sur le disque inconnue de FOG. |
| `NTL-FOG-222` | Avertissement | Réglage du menu PXE qui annule ce que le preset y met : `menu.noMenu` avec une entrée ajoutée, que les postes inscrits ne voient pas ; `menu.hidden` avec une inscription par défaut. |
| `NTL-FOG-223` | Erreur | Plusieurs blocs d'étoiles ou jeton MAC de Windows dans le modèle de nom FOG. |
| `NTL-FOG-070` | Erreur | Tailles de `publish.targetDisk` : minimum supérieur au maximum, ou valeur inférieure à 1 Go. |
| `NTL-FOG-071` | Avertissement | FOG n'applique pas toute la règle de `publish.targetDisk`. |
| `NTL-FOG-072` | Information | `publish.targetDisk` sans groupe ni extension d'inscription : seul l'import des postes l'emploie. |
| `NTL-FOG-073` | Avertissement | `publish.targetDisk` avec une inscription qui déploie aussitôt, sans `registration.plugin` : un poste inconnu est déployé sans la règle du disque. |

### Démarrage réseau (PXE)

| Code | Gravité | Signification |
|---|---|---|
| `NTL-PXE-101` | Avertissement | Aucun serveur DHCP choisi : aucune configuration n'est écrite. |
| `NTL-PXE-102` | Avertissement | Serveur PXE inconnu (ni `serverAddress`, ni serveur FOG) : aucune configuration n'est écrite. |
| `NTL-PXE-103` | Erreur | Serveur PXE : adresse IPv4 ou nom attendu. |
| `NTL-PXE-104` | Erreur | Adresse IPv4 attendue (étendue, plage, passerelle ou DNS). |
| `NTL-PXE-105` | Erreur | Masque de sous-réseau non valide. |
| `NTL-PXE-106` | Erreur | Plage d'adresses hors du réseau ou inversée. |
| `NTL-PXE-107` | Erreur | Fichier de démarrage non représentable : 1 à 255 caractères, sans guillemet double. |
| `NTL-PXE-108` | Erreur | Adresse du démarrage HTTP : http ou https attendu, sans paramètre. |
| `NTL-PXE-109` | Avertissement | Plage d'adresses incomplète : ignorée. |
| `NTL-PXE-121` | Avertissement | Installation de Linux : serveur inconnu, rien n'est préparé. |
| `NTL-PXE-122` | Erreur | Adresse du dossier servi : http ou https attendu, sans paramètre. |
| `NTL-PXE-123` | Erreur | Partage NFS : `serveur:/dossier` attendu. |
| `NTL-PXE-124` | Erreur | Adresse MAC non valide. |
| `NTL-PXE-125` | Erreur | Nom de poste non valide. |
| `NTL-PXE-126` | Avertissement | Adresse MAC en double : seul le premier poste compte. |
| `NTL-PXE-127` | Avertissement | ISO non produite : le réseau installera l'image d'origine. |
| `NTL-PXE-128` | Avertissement | Image sans installeur : rien à servir. |
| `NTL-PXE-129` | Avertissement | Cette image ne se lit pas par NFS : elle passe par HTTP. |
| `NTL-PXE-130` | Erreur | Durée du menu négative. |
| `NTL-PXE-131` | Avertissement | L'image servie contient des secrets du preset, listés avec l'avertissement : tout poste du réseau peut les lire. Les mots de passe des comptes n'y sont qu'en empreintes ; les clés Wi-Fi, les mots de passe des partages, les jetons et les phrases de passe y sont en clair. |
| `NTL-PXE-132` | Avertissement | WDS : aucun script iPXE (`ipxeBootFile` vide), les postes n'ont que l'entrée Windows et leur disque. |
| `NTL-PXE-133` | Erreur | Origine des programmes iPXE : dossier, archive, http, https ou tftp attendu. |
| `NTL-PXE-134` | Erreur | Durée du menu servi par WDS négative. |
| `NTL-PXE-135` | Avertissement | IIS demandé sans adresse web, et sans entrée Windows pour un poste UEFI : rien à publier. |
| `NTL-PXE-136` | Avertissement | IIS demandé, mais les fichiers partent vers le serveur FOG par SSH, sans entrée Windows pour un poste UEFI : rien à publier. |
| `NTL-PXE-137` | Erreur | Dossier publié par IIS impossible (caractère interdit). |
| `NTL-PXE-138` | Avertissement | IIS avec une adresse https : le site et son certificat doivent déjà exister. |
| `NTL-PXE-139` | Avertissement | Aucun programme iPXE choisi : WDS garde les siens. |

### WDS

| Code | Gravité | Signification |
|---|---|---|
| `NTL-WDS-101` | Erreur | Groupe d'images WDS vide ou invalide (1 à 64 caractères, sans `\ / : * ? " < > \|`). |
| `NTL-WDS-102` | Avertissement | Fichier de réponses client sans `allowHandsFreeOverride` : WDS ne l'utilise pas depuis avril 2026 (CVE-2026-0386). |
| `NTL-WDS-103` | Avertissement | Réactivation du mode « mains libres » sur le serveur : rouvre CVE-2026-0386 (fichiers de réponses client accessibles sans authentification). |
| `NTL-WDS-104` | Avertissement | Réactivation du mode « mains libres » sans fichier de réponses client : sans effet. |
| `NTL-WDS-105` | Avertissement | Compte du client WDS : demandé au démarrage ou, avec `allowHandsFreeOverride`, lisible sans authentification. |
| `NTL-WDS-107` | Avertissement | `attachUnattend` alors que le fichier de réponses est désactivé. |
| `NTL-WDS-108` | Avertissement | Mot de passe de jonction dans le fichier de réponses : fichier non associé à l'image, donc postes non joints, ou, avec `attachUnattendSecrets`, mot de passe lisible par tout compte du domaine (REMINST). |
| `NTL-WDS-109` | Avertissement | Mots de passe des comptes dans le fichier de réponses : fichier non associé à l'image ou, avec `attachUnattendSecrets`, mots de passe lisibles par tout compte du domaine (REMINST). |
| `NTL-WDS-110` | Avertissement | Secrets intégrés à l'image importée dans WDS (fichier de réponses, jonction après installation), lisibles sur REMINST. |
| `NTL-WDS-111` | Avertissement | WDS refuse le boot.wim du support de Windows 11 : importez le WinPE du kit de déploiement réseau ou une autre image de démarrage (`bootImagePath`). |
| `NTL-WDS-112` | Information | Image ESD ou découpée : l'édition importée dans WDS est d'abord exportée en .wim. |
| `NTL-WDS-113` | Avertissement | `useRemoting` sans serveur WDS : sans effet. |
| `NTL-WDS-114` | Avertissement | `runImport` vers un autre serveur sans `useRemoting` : l'import passe par PowerShell à distance (WinRM). |
| `NTL-WDS-115` | Erreur | Serveur, dossier de transit, index, nom d'image ou image de démarrage WDS invalide. |

### Kit de déploiement réseau

| Code | Gravité | Signification |
|---|---|---|
| `NTL-NET-101` | Erreur | Partage du kit : chemin réseau `\\serveur\partage` attendu (lettres sans accent, chiffres, espaces et `. - _ $`). |
| `NTL-NET-102` | Avertissement | Partage par défaut (`\\serveur\…`) : indiquez le vôtre. |
| `NTL-NET-103` | Avertissement | Aucun compte pour le partage : le nom d'utilisateur et le mot de passe seront demandés à chaque démarrage du kit. |
| `NTL-NET-104` | Avertissement | `embedSharePassword` sans compte ou sans mot de passe du partage : ils sont demandés au démarrage du kit. |
| `NTL-NET-105` | Avertissement | Le mot de passe du partage est intégré au kit WinPE (`embedSharePassword`) : compte dédié en lecture seule uniquement. |
| `NTL-NET-106` | Avertissement | Compte du partage : `DOMAINE\compte` ou `SERVEUR\compte` attendu. |
| `NTL-NET-107` | Erreur | Kit sans disposition de disque. |
| `NTL-NET-108` | Erreur | Numéro de disque négatif ou index d'image inférieur à 1. |
| `NTL-NET-109` | Erreur | Fichier image : chemin relatif au partage attendu (`Images\install.wim`). |
| `NTL-NET-110` | Erreur | Fichier image : extension .wim, .swm ou .esd attendue. |
| `NTL-NET-111` | Information | Kit sans fichier de réponses : les postes s'arrêteront sur les écrans de l'OOBE. |
| `NTL-NET-112` | Information | Le kit efface entièrement un disque du poste cible (après confirmation au clavier, sauf si `confirmBeforeWipe` est désactivé). |
| `NTL-NET-113` | Erreur | Compte du partage, disposition de clavier, composant WinPE ou taille de partition (EFI et système : 100 Mo au moins) refusé par le kit. |
| `NTL-NET-114` | Avertissement | Partition de récupération de moins de 500 Mo : Windows RE n'y tiendra sans doute pas. |
| `NTL-NET-115` | Erreur | Tailles de `targetDisk` : minimum supérieur au maximum, ou valeur inférieure à 1 Go. |
| `NTL-NET-116` | Avertissement | `targetDisk.allowUsb` : un disque USB laissé sur le poste peut être effacé. |

### Secure Boot

| Code | Gravité | Signification |
|---|---|---|
| `NTL-SB-101` | Avertissement | Le preset révoque 2011 et crée une ISO signée en 2011. |
| `NTL-SB-102` | Avertissement | Le preset révoque 2011 et le kit réseau démarre, ou écrit sur le disque, des fichiers signés en 2011, ou garde le chargeur d'origine. |
| `NTL-SB-103` | Avertissement | Le fichier UEFI annoncé par le DHCP n'est pas signé : Secure Boot le refuse. |
| `NTL-SB-104` | Avertissement | Révocation sans les certificats de 2023, ou SVN sans révocation : l'étape est refusée sur un ordinateur qui n'a pas déjà fait la précédente. |

### Windows installé

| Code | Gravité | Signification |
|---|---|---|
| `NTL-HOST-101` | Information | `components.removeAgain` sans aucun retrait à refaire. |
| `NTL-HOST-102` | Avertissement | `deployment.upgrade` sans support : aucun snapin n'est créé. |
| `NTL-HOST-103` | Avertissement | Support de mise à niveau sur un lecteur local : chaque ordinateur doit l'avoir. |
| `NTL-HOST-104` | Erreur | Argument de Setup que NTLike règle déjà (`/Auto`, `/Quiet`, `/DynamicUpdate`…) ou qu'une mise à niveau refuse. |
| `NTL-HOST-105` | Information | Mise à niveau demandée sans FOG : aucun snapin n'est créé. |
