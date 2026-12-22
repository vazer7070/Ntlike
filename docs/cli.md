# Ligne de commande `ntlike`

`ntlike.exe` donne accès à toutes les fonctions de NTLike depuis une console, un script ou une chaîne d'intégration
continue : préparer et contrôler un [preset](presets.md), afficher le plan qu'il produit, construire l'image, exporter un
script PowerShell autonome, générer les fichiers de réponses et les artefacts de déploiement, piloter un serveur FOG.

Construire une image, monter un WIM ou créer un ISO exige Windows et une console administrateur. Tout le reste (presets,
plans, simulations, exports, fichiers de réponses, artefacts, FOG) fonctionne sur tout système.

- [Démarrage rapide](#démarrage-rapide)
- [Liste des commandes](#liste-des-commandes)
- [Règles générales](#règles-générales)
- [Codes de sortie](#codes-de-sortie)
- [Options communes](#options-communes)
- [Presets](#presets) : `preset new`, `preset templates`, `preset show`, `preset upgrade`, `preset schema`, `validate`
- [Construction](#construction) : `plan`, `build`, `export-script`
- [Catalogues](#catalogues) : `catalog list`, `catalog show`
- [Fichier de réponses](#fichier-de-réponses) : `unattend generate`
- [FOG](#fog) : `fog test`, `fog images`, `fog hosts`, `fog task …`, `fog artifacts`
- [WDS](#wds) : `wds status`, `wds scripts`
- [Kit de déploiement réseau](#kit-de-déploiement-réseau) : `network-kit generate`
- [Sources et images](#sources-et-images) : `info`, `image …`
- [ISO](#iso) : `iso create`
- [Secrets](#secrets) : `secret protect`, `secret check`
- [Outils et version](#outils-et-version) : `tools`, `version`
- [Intégration continue](#intégration-continue)

## Démarrage rapide

```powershell
# 1. Créer un preset à partir d'un modèle, puis l'adapter dans un éditeur de texte (ou dans l'interface graphique).
ntlike preset templates
ntlike preset new --template windows11-pro-allege -o poste.ntlike.json --name "Poste de travail"

# 2. Relire et contrôler le preset.
ntlike preset show poste.ntlike.json
ntlike validate poste.ntlike.json

# 3. Choisir l'édition (Windows, console administrateur).
ntlike info D:\ISO\Win11.iso

# 4. Voir ce que NTLike fera, sans rien exécuter.
ntlike plan poste.ntlike.json --source D:\ISO\Win11.iso --index 6

# 5. Construire l'image et l'ISO (Windows, console administrateur).
ntlike build poste.ntlike.json --source D:\ISO\Win11.iso --index 6 --iso D:\ISO\Win11-perso.iso
```

## Liste des commandes

| Commande | Rôle | Système et droits |
|---|---|---|
| [`preset new`](#ntlike-preset-new) | Crée un preset, vide ou à partir d'un modèle. | tous |
| [`preset templates`](#ntlike-preset-templates) | Liste les modèles fournis. | tous |
| [`preset show`](#ntlike-preset-show) | Résume ce que change un preset. | tous |
| [`preset upgrade`](#ntlike-preset-upgrade) | Convertit un preset à la version actuelle du format. | tous |
| [`preset schema`](#ntlike-preset-schema) | Produit le schéma JSON des presets. | tous |
| [`validate`](#ntlike-validate) | Contrôle un preset et, avec une source, son plan. | tous |
| [`plan`](#ntlike-plan) | Affiche le plan d'un preset. | tous |
| [`build`](#ntlike-build) | Construit l'image. | Windows, administrateur ; tous avec `--what-if` |
| [`export-script`](#ntlike-export-script) | Exporte le plan en script PowerShell. | tous |
| [`catalog list`](#ntlike-catalog-list) | Liste les entrées d'un catalogue. | tous |
| [`catalog show`](#ntlike-catalog-show) | Détaille une entrée de catalogue. | tous |
| [`updates list`](#ntlike-updates-list) | Mises à jour à ajouter à une source. | Windows, administrateur |
| [`updates search`](#ntlike-updates-search) | Cherche dans le catalogue Microsoft Update. | tous |
| [`updates get`](#ntlike-updates-get) | Télécharge des mises à jour. | tous ; Windows, administrateur pour une source |
| [`unattend generate`](#ntlike-unattend-generate) | Génère le fichier de réponses. | tous |
| [`fog test`](#ntlike-fog-test) | Teste la connexion au serveur FOG. | tous |
| [`fog images`](#ntlike-fog-images) | Liste les images FOG. | tous |
| [`fog hosts`](#ntlike-fog-hosts) | Liste ou cherche les hôtes FOG. | tous |
| [`fog task list`](#ntlike-fog-task-list) | Liste les tâches actives. | tous |
| [`fog task show`](#ntlike-fog-task-show) | Affiche une tâche. | tous |
| [`fog task capture`](#ntlike-fog-task-capture) | Capture le disque d'un hôte. | tous |
| [`fog task deploy`](#ntlike-fog-task-deploy) | Déploie l'image d'un hôte. | tous |
| [`fog task wait`](#ntlike-fog-task-wait) | Attend la fin d'une tâche. | tous |
| [`fog task cancel`](#ntlike-fog-task-cancel) | Annule une tâche. | tous |
| [`fog artifacts`](#ntlike-fog-artifacts) | Génère le kit de capture, le menu iPXE et les snapins. | tous |
| [`wds status`](#ntlike-wds-status) | Affiche l'état d'un serveur WDS. | Windows |
| [`wds scripts`](#ntlike-wds-scripts) | Génère les scripts et fichiers de réponses WDS. | tous |
| [`network-kit generate`](#ntlike-network-kit-generate) | Génère le kit de déploiement réseau. | tous |
| [`info`](#ntlike-info) | Affiche les éditions d'une source. | Windows, administrateur |
| [`image list`](#ntlike-image-list) | Affiche les images d'un fichier. | Windows, administrateur |
| [`image mount`](#ntlike-image-mount) | Monte une image. | Windows, administrateur |
| [`image unmount`](#ntlike-image-unmount) | Démonte une image. | Windows, administrateur |
| [`image mounted`](#ntlike-image-mounted) | Affiche les images montées. | Windows, administrateur |
| [`image remount`](#ntlike-image-remount) | Remonte une image après un redémarrage. | Windows, administrateur |
| [`image cleanup`](#ntlike-image-cleanup) | Supprime les points de montage orphelins. | Windows, administrateur |
| [`iso create`](#ntlike-iso-create) | Crée un ISO amorçable. | Windows, administrateur ; tous avec `--what-if` |
| [`secret protect`](#ntlike-secret-protect) | Chiffre un secret. | Windows |
| [`secret check`](#ntlike-secret-check) | Contrôle les secrets d'un preset. | tous |
| [`tools`](#ntlike-tools) | Affiche les outils et les droits détectés. | tous |
| [`version`](#ntlike-version) | Affiche la version de NTLike. | tous |

## Règles générales

### Syntaxe

```powershell
ntlike [commande] [sous-commande] [arguments] [options]
```

| Élément | Règle |
|---|---|
| Aide | `ntlike --help` liste les commandes ; `ntlike build --help` décrit une commande, avec des exemples. |
| Version | `ntlike --version` (ou `-v`) écrit le seul numéro de version ; `ntlike version` le détaille. |
| Valeur d'une option | `--source D:\Win11.iso`, `--source=D:\Win11.iso` ou `-s D:\Win11.iso`. Une option qui attend une valeur est refusée si elle n'en a pas. |
| Valeur qui commence par un tiret | Avec le signe égal : `--search=-x`. |
| Casse | Les noms de commandes et d'options sont en minuscules : `--Source` est refusé. |
| Option répétable | L'option est répétée pour chaque valeur : `--index 1 --index 6` (et non `--index 1,6`). |
| Option donnée deux fois | Pour les autres options, la dernière valeur l'emporte. |
| Chemin avec des espaces | Entre guillemets : `"D:\Mes images\Win11.iso"`. |
| Option ou commande inconnue | Refusée (code de sortie 2) : une faute de frappe n'est jamais ignorée. `--` n'est pas pris en charge. |

`ntlike` seul affiche l'aide générale. Un groupe sans sous-commande (`ntlike fog`) affiche l'aide du groupe avec le code
de sortie 1, puisque rien n'a été fait.

### Sorties, redirection et JSON

- Le **résultat** d'une commande va sur la sortie standard ; les erreurs, avertissements et remarques qui ne font pas
  partie du résultat vont sur la sortie d'erreur. Un fichier de réponses, un plan ou un JSON écrits sur la sortie standard
  peuvent donc être redirigés tels quels.
- `--json` produit un JSON indenté aux noms de propriétés stables, en *camelCase*. Une propriété sans valeur est
  **absente** (jamais `null`). Les valeurs d'énumération sont du texte (`"mediaFolder"`). De nouvelles propriétés peuvent
  apparaître d'une version à l'autre : ignorez celles que vous ne connaissez pas.
- Sans terminal (redirection, tâche planifiée, chaîne d'intégration), la sortie n'a ni couleur ni animation, et les
  tableaux s'élargissent au lieu de tronquer les chemins et les codes. La variable `NO_COLOR` supprime aussi les couleurs
  dans une console.
- NTLike écrit en UTF-8. Windows PowerShell 5.1 réencode ce qu'il redirige avec `>` : préférez l'option `-o`, et déclarez
  l'encodage avant de lire du JSON :

```powershell
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$editions = (ntlike info D:\ISO\Win11.iso --json | ConvertFrom-Json).editions
```

### Fichiers écrits

- Les fichiers que vous modifiez ensuite, c'est-à-dire les presets, ne sont jamais remplacés sans `--force`.
- Les fichiers produits par NTLike (plan, script, schéma, fichier de réponses, artefacts, ISO) **remplacent** un fichier
  du même nom.
- Hors Windows, un fichier qui contient des secrets n'est lisible que par son propriétaire. Sous Windows, il reçoit les
  droits de son dossier : choisissez un dossier protégé.

### Traitement des secrets

Les mots de passe et les jetons ne sont **jamais** affichés, ni acceptés en argument (une ligne de commande est visible
des autres processus et conservée dans l'historique de la console). Selon le [stockage choisi dans le
preset](presets.md#secrets), un secret est lu dans une variable d'environnement, déchiffré (Windows) ou demandé au clavier,
en saisie masquée.

- Un secret à demander (`"storage": "prompt"`) dans une session non interactive est une erreur (`NTL-SECRET-001`, code de
  sortie 3) : utilisez plutôt une variable d'environnement dans une chaîne d'intégration.
- `plan`, `validate` et `build --what-if` ne lisent aucun secret : des valeurs fictives les remplacent. L'option
  `--resolve-secrets` de `plan` et de `validate` les lit réellement, pour vérifier qu'ils sont disponibles.
- `secret check` indique où se trouve chaque secret et s'il est disponible.

### Interruption

Un premier Ctrl+C (ou un signal d'arrêt) interrompt proprement : l'action en cours est arrêtée, puis les retours arrière du
plan sont exécutés (démontage de l'image sans enregistrer, déchargement des ruches du registre). Le code de sortie est 130.
Un **second** Ctrl+C arrête aussitôt le programme : une image peut alors rester montée. Voyez `ntlike image mounted`, puis
`ntlike image unmount --dir <DOSSIER> --discard` et `ntlike image cleanup`.

### Utilisation hors Windows

Un preset peut être préparé, contrôlé et simulé sous Linux ou macOS, puis construit sous Windows avec le script exporté.
Ce qui change :

- Les éditions de la source ne sont pas lues (DISM n'existe que sous Windows). L'architecture amd64 est supposée, la
  version de Windows est inconnue et les contrôles liés à l'édition ne sont pas faits : NTLike le signale, et `--strict`
  avec `--source` échoue sur les avertissements qui en découlent (`NTL-REG-012`, `NTL-ISO-003`).
- Un chemin Windows (`D:\ISO\Win11.iso`) ne peut pas être vérifié : NTLike le signale et planifie sans ce contrôle.
- `--preset-dir D:\Presets` indique où sera le preset sur l'ordinateur de construction ; ses fichiers (pilotes, logiciels)
  restent vérifiés à côté du preset local.
- Le script exporté utilise les outils du PATH de Windows, comme avec `--portable`.

### Variables d'environnement

| Variable | Effet |
|---|---|
| `NTLIKE_DEBUG=1` | Ajoute la pile d'appels aux messages d'erreur (pour un rapport d'anomalie). |
| `NO_COLOR` | Supprime les couleurs. |

Les autres variables sont celles que vous nommez : secrets d'un preset (`"storage": "environment"`) et jetons FOG
(`--token-env`).

## Codes de sortie

| Code | Signification |
|---|---|
| 0 | Succès. |
| 1 | Erreur générale : accès refusé, écriture impossible, jeton FOG indisponible, erreur inattendue. |
| 2 | Arguments non valides : option inconnue ou sans valeur, preset introuvable, confirmation impossible sans `--yes`. |
| 3 | Le preset ou le plan contient des erreurs (ou des avertissements avec `--strict`), un secret est indisponible, ou le preset est illisible. Rien n'a été exécuté. |
| 4 | Échec de l'exécution : une étape a échoué et le plan s'est arrêté après retour arrière, ou DISM a signalé une erreur. |
| 5 | Droits d'administrateur requis. |
| 6 | Opération possible seulement sous Windows. |
| 7 | Le plan est allé jusqu'au bout, mais au moins une étape a échoué (étape facultative, ou option `--continue-on-error`). |
| 8 | Serveur FOG injoignable, requête refusée, ou tâche surveillée non aboutie (échec, annulation, délai écoulé). |
| 130 | Opération annulée : Ctrl+C, ou confirmation refusée. |

Le **script exporté** par `export-script` est indépendant de `ntlike` et a ses propres codes :

| Code du script | Signification | Code équivalent de `ntlike build` |
|---|---|---|
| 0 | Succès. | 0 |
| 1 | Arrêt sur un échec ou annulation, après retour arrière. | 4 ou 130 |
| 2 | Plan terminé avec des étapes en échec. | 7 |
| 3 | Exécution refusée : plan en erreur, reprise impossible, contenu sensible manquant. | 3 (ou 2 pour la reprise) |

## Options communes

### Preset, source et espace de travail

Ces options ont le même sens dans `plan`, `build`, `export-script` et `validate` et, sauf les quatre dernières, dans
`unattend generate`, `fog artifacts`, `wds scripts` et `network-kit generate`.

| Élément | Description |
|---|---|
| `<preset>` | Fichier preset (`*.ntlike.json`). |
| `-s`, `--source <CHEMIN>` | Source à personnaliser : fichier `.iso`, dossier de support Windows extrait, ou fichier `.wim`, `.esd` ou `.swm`. Obligatoire pour `plan`, `build` et `export-script`. |
| `-i`, `--index <INDEX>` | Édition à traiter ; option répétable. Par défaut : toutes les éditions connues de la source, sinon l'index 1. |
| `-w`, `--workspace <DOSSIER>` | Espace de travail : support extrait (`Media`), montages (`Mount`), fichiers temporaires (`Scratch`, `Temp`), journaux (`Logs`) et fichiers produits (`Output`). Par défaut : `C:\NTLike`. Disque local NTFS avec plusieurs dizaines de Go libres. |
| `--preset-dir <DOSSIER>` | Dossier du preset sur l'ordinateur de construction (jeton [`{preset}`](presets.md#chemins-et-jetons)), s'il diffère de celui du fichier. |
| `--in-place` | Pour un dossier de support : le modifier sur place au lieu de le copier dans l'espace de travail. |
| `--iso <CHEMIN>` | ISO à créer ; prioritaire sur le preset. Le jeton `{output}` désigne le dossier `Output` de l'espace de travail. |
| `--no-online-updates` | Ignore [`updates.online`](presets.md#updatesonline--mises-à-jour-en-ligne) : aucune mise à jour n'est cherchée ni téléchargée. |
| `--mounted <DOSSIER>` | Édition déjà montée dans ce dossier : le plan ne la monte ni ne la démonte. Une seule édition. |

Pour les fichiers de réponses et les artefacts, la source est facultative : elle sert à connaître l'architecture et la
version de Windows, et à nommer les éditions.

### Connexion au serveur FOG

Les commandes `fog test`, `fog images`, `fog hosts` et `fog task …` trouvent le serveur et son jeton dans le preset
(`deployment.fog`), dans les options, ou dans les deux : une option l'emporte sur le preset.

| Option | Description |
|---|---|
| `[preset]`, ou `-p`, `--preset <FICHIER>` pour `fog task …` | Preset dont les réglages FOG sont utilisés ; inutile avec `--server`. |
| `--server <URL>` | Adresse du serveur, par exemple `https://fog.exemple.local/fog`. |
| `--token-env <VARIABLE>` | Nom de la variable d'environnement qui contient le jeton d'API. Sans jeton connu, il est demandé en saisie masquée. |
| `--user-token-env <VARIABLE>` | Variable du jeton de l'utilisateur, pour l'ancienne authentification à deux jetons (avec `--token-env`). |
| `--ca-fingerprint <SHA256>` | Empreinte de l'autorité de certification de FOG, à épingler : évite de l'installer sur cet ordinateur. |
| `--allow-http` | Accepte d'envoyer les jetons en clair à un serveur HTTP (déconseillé ; FOG 1.8 les refuse sauf réglage contraire). |
| `--json` | Sortie JSON. |

L'authentification OAuth et le réglage `ignoreCertificateErrors` ne sont disponibles que par le preset.

Codes de sortie : 8 (erreur du serveur, du réseau ou du certificat), 2 (adresse ou jeton manquant), 1 (jeton illisible :
variable d'environnement non définie, par exemple), 3 (identifiants incomplets dans le preset).

## Presets

### `ntlike preset new`

Crée un preset, vide (il ne change rien à l'image) ou à partir d'un [modèle](presets.md#modèles-fournis), puis indique les
secrets qu'il faudra fournir.

| Option | Description |
|---|---|
| `-o`, `--output <FICHIER>` | Fichier à créer ; `.ntlike.json` est ajouté si le nom n'a pas d'extension. Sans cette option, le preset est écrit sur la sortie standard. |
| `-t`, `--template <MODELE>` | Modèle de départ (voir [`preset templates`](#ntlike-preset-templates)). |
| `-n`, `--name <NOM>` | Nom du preset, qui sert aussi à nommer l'ISO. Par défaut : celui du modèle ou celui du fichier. |
| `--description <TEXTE>`, `--author <AUTEUR>` | Description et auteur. |
| `--force` | Remplace le fichier s'il existe déjà. |

```powershell
ntlike preset new -o poste.ntlike.json --name "Poste de travail"
ntlike preset new --template windows11-pro-allege -o poste.ntlike.json
```

### `ntlike preset templates`

Liste les modèles fournis. `--json` : liste d'objets `id` (valeur de `--template`), `fileName`, `name` et `description`.

```powershell
ntlike preset templates
ntlike preset templates --json
```

### `ntlike preset show`

Résume, section par section, ce que change un preset : composants supprimés, réglages, comptes, logiciels, support
produit, déploiement. Les secrets sont cités avec leur mode de stockage, jamais avec leur valeur.

```powershell
ntlike preset show poste.ntlike.json
ntlike preset show poste.ntlike.json --json
```

`--json` donne le même résumé :

| Propriété | Contenu |
|---|---|
| `name`, `description`, `author`, `createdAt`, `modifiedAt` | Informations du preset. |
| `presetFile`, `schemaVersion` | Fichier lu et version du format de ce fichier. |
| `sections` | Sections qui changent quelque chose : `id`, `title` et `groups` (`title`, `items` : textes en français). |
| `secrets` | Secrets : `path` (propriété), `purpose` (usage), `storage` (`plain`, `protected`, `environment`, `prompt`). |
| `issues` | Problèmes de lecture du fichier, comme dans [`validate`](#ntlike-validate). |

### `ntlike preset upgrade`

Convertit un preset à la [version actuelle du format](presets.md#version-du-format).

- Sans `-o`, le fichier est remplacé seulement s'il doit être converti ; l'original est conservé à côté avec l'extension
  `.bak` (puis `.2.bak`…).
- Avec `-o`, le preset est toujours réécrit dans le nouveau fichier.
- Les commentaires, la propriété `$schema` et les propriétés inconnues ne sont pas conservés.

| Option | Description |
|---|---|
| `-o`, `--output <FICHIER>` | Fichier à écrire. |
| `--force` | Remplace le fichier indiqué par `-o` s'il existe déjà. |

```powershell
ntlike preset upgrade ancien.ntlike.json
ntlike preset upgrade ancien.ntlike.json -o nouveau.ntlike.json
```

### `ntlike preset schema`

Produit le [schéma JSON](presets.md#schéma-json) des presets, sur la sortie standard ou dans le fichier indiqué par `-o`
(`--output <FICHIER>`).

```powershell
ntlike preset schema -o presets.schema.json
```

### `ntlike validate`

Contrôle un preset : valeurs, cohérence, identifiants de catalogue, risques. Avec `--source`, construit aussi le plan, ce
qui vérifie les fichiers d'entrée, l'édition et les outils. Rien n'est exécuté. Les [codes des
problèmes](presets.md#validation-et-codes-des-problèmes) sont stables.

En plus des [options communes](#preset-source-et-espace-de-travail) :

| Option | Description |
|---|---|
| `--strict` | Les avertissements donnent aussi le code de sortie 3. |
| `--resolve-secrets` | Avec `--source` : lit réellement les secrets, pour vérifier qu'ils sont disponibles. |
| `--no-source-info` | Ne lit pas les éditions de la source avec DISM : plus rapide, mais sans les contrôles d'édition et d'architecture. |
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
      "message": "Les mots de passe des comptes sont encodés (base64) dans le fichier de réponses…",
      "path": "unattend.hidePasswords"
    }
  ],
  "notes": []
}
```

`severity` vaut `error`, `warning` ou `info` ; `path` est la propriété du preset concernée ; `source` rappelle la source
utilisée et n'existe qu'avec `--source` ; `migrated` signale un preset d'un ancien format ; `notes` liste les contrôles qui
n'ont pas pu être faits. `valid` tient compte de `--strict`.

Codes de sortie : 0 (valide), 3 (non valide).

## Construction

Les trois commandes ci-dessous partent du même plan : ce que montre `plan` est ce qu'exécutent `build` et le script de
`export-script`. Les [options communes](#preset-source-et-espace-de-travail) s'ajoutent à celles de chaque tableau.

### `ntlike plan`

Construit le plan et l'affiche : problèmes de planification, puis étapes avec leur identifiant, leurs actions et leurs
retours arrière. Rien n'est exécuté et aucun secret n'est lu.

| Option | Description |
|---|---|
| `-c`, `--commands` | Détaille chaque action : lignes de commande, scripts, opérations de registre (secrets masqués). |
| `-o`, `--output <FICHIER>` | Écrit le plan dans ce fichier (UTF-8, avec BOM pour le texte) au lieu de l'afficher. |
| `--json` | Sortie JSON. |
| `--strict` | Les avertissements donnent aussi le code de sortie 3. |
| `--resolve-secrets` | Lit réellement les secrets, pour vérifier qu'ils sont disponibles. |
| `--no-source-info` | Ne lit pas les éditions de la source avec DISM. |

```powershell
ntlike plan poste.ntlike.json --source D:\ISO\Win11.iso --index 6
ntlike plan poste.ntlike.json --source D:\ISO\Win11.iso --commands -o plan.txt
ntlike plan poste.ntlike.json --source D:\ISO\Win11.iso --json -o plan.json
```

```text
6. Montage de install.wim #6 [install#6:mount:006]
   Phase : Montage — cible : install.wim #6 — opération longue
   >> Ouvre la portée « install#6 »
      Retour arrière si le plan s'arrête avant sa fermeture :
      - Démontage sans enregistrer de install.wim #6
      - Nettoyage des points de montage DISM
   - Dossier de montage
   - Vérification du fichier image et du dossier de montage (local, NTFS, vide)
   - Montage de install.wim #6
```

Sous Windows sans droits d'administrateur, et sur les autres systèmes, les éditions de la source ne sont pas lues : le plan
est établi sans elles, ce qui est signalé.

Propriétés du JSON :

| Propriété | Contenu |
|---|---|
| `title`, `preset`, `presetFile`, `source`, `workspace`, `createdAt` | Origine du plan. |
| `hasErrors`, `issueCounts`, `issues`, `notes` | Problèmes, comme dans [`validate`](#ntlike-validate). |
| `editions` | Éditions lues dans la source, comme dans [`info`](#ntlike-info) ; vide si elles n'ont pas été lues. |
| `stepCount`, `steps` | Étapes, dans l'ordre d'exécution. |
| `steps[].number`, `id`, `title`, `target` | Numéro, identifiant (pour `--start-at`), titre et image concernée. |
| `steps[].phase` | `prepare`, `mount`, `removeComponents`, `updates`, `enableFeatures`, `drivers`, `registry`, `settings`, `files`, `domain`, `postSetup`, `unattend`, `deployment`, `cleanup`, `unmount`, `export`, `bootImage`, `media`, `iso`, `artifacts`, `commands` ou `publish`. |
| `steps[].longRunning`, `optional` | Opération longue ; étape dont l'échec n'arrête pas le plan. |
| `steps[].opensScope`, `closesScope` | Portée (image montée) ouverte ou fermée par l'étape. |
| `steps[].actions`, `finally`, `rollback` | Actions de l'étape, actions toujours exécutées, et actions exécutées si le plan s'arrête avant la fin de la portée. |

Une action a une nature `kind` (`runProcess`, `powerShell`, `writeTextFile`, `copy`, `createDirectory`, `deletePath`,
`applyRegistry`, `removeProvisionedAppx`, `removeCapabilities`, `disableFeatures`, `removePackages`, `removeDrivers`,
`message`), un titre `title` et, selon le cas, un chemin `path`, une copie de `source` vers `destination`, et `sensitive`
si le fichier contient des secrets. `details` (commandes, scripts) n'est présent qu'avec `--commands`.

Codes de sortie : 0 (plan exécutable), 3 (plan avec des erreurs ; il est affiché quand même).

### `ntlike build`

Construit l'image décrite par le preset. Le déroulement est toujours le même :

1. contrôle du système et des droits (Windows, administrateur) ;
2. lecture des éditions de la source et des secrets, puis téléchargement des [mises à jour en
   ligne](presets.md#updatesonline--mises-à-jour-en-ligne) si le preset les demande ;
3. affichage des problèmes et d'un résumé ; un plan qui contient une erreur est refusé ;
4. demande de confirmation, sauf avec `--yes` ;
5. exécution, étape par étape ; après un échec, les images montées sont démontées sans enregistrer ;
6. tableau récapitulatif (résultat, durée, avertissements), journaux, dossier des fichiers produits et, après un échec,
   commande de reprise.

| Option | Description |
|---|---|
| `--what-if` | Simule : chaque action est décrite, aucune n'est exécutée. Possible sur tout système, sans droits particuliers ni secrets. |
| `-y`, `--yes` | Pas de demande de confirmation. Obligatoire quand la console n'est pas interactive. |
| `--verbose` | Affiche les actions, la sortie des programmes et la progression. |
| `--log <FICHIER>` | Journal de l'exécution (ajout en fin de fichier). Par défaut : `Logs\ntlike-<date>.log` dans l'espace de travail ; aucun pour une simulation. |
| `--continue-on-error` | Poursuit après une étape en échec (code de sortie 7 si le plan va jusqu'au bout). |
| `--strict` | Refuse de construire si la planification signale des avertissements. |
| `--start-at <ETAPE>` | Reprend à cette étape ; les précédentes sont ignorées. |
| `--resume-in-open-scopes` | Avec `--start-at` : certifie que l'image est toujours montée et autorise la reprise à l'intérieur du montage. |
| `--keep-temp` | Conserve les scripts temporaires, même en cas de succès (diagnostic). |

```powershell
ntlike build poste.ntlike.json --source D:\ISO\Win11.iso --index 6 --iso D:\ISO\Win11-perso.iso
ntlike build poste.ntlike.json --source D:\ISO\Win11.iso --what-if
ntlike build poste.ntlike.json --source D:\ISO\Win11.iso --yes --log D:\Journaux\build.log
```

**Reprise après un échec.** Une fois le problème corrigé, relancez la commande affichée : elle reprend les mêmes options
avec `--start-at`, au début de la portée qui a échoué (l'image, démontée sans enregistrer, est remontée). Ne changez ni le
preset ni la source entre-temps. `--resume-in-open-scopes` ne sert qu'après un arrêt brutal (second Ctrl+C, coupure), quand
l'image est restée montée dans l'espace de travail.

Codes de sortie : 0 (image construite), 2 (`--yes` manquant, étape de reprise inconnue), 3 (plan refusé), 4 (arrêt sur un
échec), 5 et 6 (droits, système), 7 (terminé avec des étapes en échec), 130 (Ctrl+C ou confirmation refusée).

### `ntlike export-script`

Exporte le plan en un script Windows PowerShell 5.1 autonome : l'ordinateur de construction n'a pas besoin de NTLike. Les
étapes, les retours arrière et la reprise sont les mêmes qu'avec `build`.

| Option | Description |
|---|---|
| `-o`, `--output <FICHIER>` | Script à créer (`.ps1`, UTF-8 avec BOM). Obligatoire. |
| `--portable` | Utilise les outils du PATH (`dism.exe`, `reg.exe`, `powershell.exe`) au lieu des chemins de cet ordinateur : à employer si le script est exécuté ailleurs. Toujours le cas hors Windows. |
| `--sensitive-dir <DOSSIER>` | Écrit aussi les fichiers sensibles (mots de passe en clair) dans ce dossier, à fournir au script. À protéger, puis à supprimer. |
| `--include-secrets` | Inclut les contenus sensibles dans le script, en Base64 : ce n'est **pas** un chiffrement. À éviter. Incompatible avec `--sensitive-dir`. |
| `--no-comments` | Sans commentaires (titres des étapes et des actions, problèmes de planification). |
| `--no-admin-check` | Sans « #Requires -RunAsAdministrator », pour lire ou analyser le script sans élévation. |
| `--allow-errors` | Exporte malgré les erreurs de planification ; le script refuse alors de s'exécuter sans son paramètre `-AllowPlanErrors`. |
| `--strict` | Les avertissements donnent aussi le code de sortie 3 (le script n'est pas écrit). |
| `--no-source-info` | Ne lit pas les éditions de la source avec DISM. |

```powershell
ntlike export-script poste.ntlike.json --source D:\ISO\Win11.iso --index 6 -o construction.ps1
ntlike export-script poste.ntlike.json --source D:\ISO\Win11.iso -o construction.ps1 --portable --preset-dir D:\Presets
ntlike export-script poste.ntlike.json --source D:\ISO\Win11.iso -o construction.ps1 --sensitive-dir E:\Secrets
```

Par défaut, le script ne contient **aucun secret** : les fichiers sensibles (fichier de réponses avec des mots de passe,
par exemple) y sont remplacés par un paramètre. La commande les énumère, puis affiche les étapes suivantes. Fournissez-les
au choix par un dossier (`--sensitive-dir` à l'export, `-SensitiveContentDirectory` à l'exécution), par des paramètres
`SecureString` (script appelé depuis une session PowerShell) ou par la saisie masquée que propose le script (contenu d'une
seule ligne).

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File construction.ps1 -SensitiveContentDirectory E:\Secrets
```

| Paramètre du script | Effet |
|---|---|
| `-StartAtStep <identifiant>` | Reprend à cette étape (affichée par le script après un échec). |
| `-ResumeInOpenScopes` | Certifie que l'image est toujours montée. |
| `-ContinueOnError` | Poursuit après une étape en échec. |
| `-LogPath <fichier>` | Journal ; par défaut `Logs\ntlike-script.log` dans l'espace de travail. Chaîne vide : aucun. |
| `-TempDirectory <dossier>` | Fichiers temporaires du script. |
| `-Transcript` | Enregistre aussi une transcription PowerShell. |
| `-SensitiveContentDirectory <dossier>` | Dossier des fichiers sensibles. |
| `-Sensitive1`, `-Sensitive2`… | Contenu sensible, en `SecureString`. |
| `-AllowPlanErrors` | Seulement après un export avec `--allow-errors`. |

Hors Windows, NTLike prévient si le script désigne des emplacements de ce système (`/home/…`) : donnez alors les chemins
de l'ordinateur de construction avec `--source`, `--workspace` et `--preset-dir`.

Codes de sortie : 0 (script écrit), 1 (secret hors d'un fichier sensible : voir `--include-secrets`), 3 (plan refusé). Ceux
du script sont décrits [plus haut](#codes-de-sortie).

## Catalogues

Les catalogues intégrés décrivent ce que NTLike sait régler ou retirer, avec le risque de chaque changement.

| Catalogue | Autres noms acceptés | Contenu | Liste du preset |
|---|---|---|---|
| `tweaks` | `réglages` | Réglages du registre | `registry.tweaks` |
| `services` | | Services de Windows | `services.changes` |
| `appx` | `applications` | Applications provisionnées | `components.removeAppx` |
| `capabilities` | `capacités` | Capacités (fonctionnalités à la demande) | `components.removeCapabilities` |
| `features` | `fonctionnalités` | Fonctionnalités facultatives | `components.disableFeatures` |
| `packages` | `paquets` | Paquets de composants | `components.removePackages` |
| `software` | `logiciels` | Logiciels à installer | `postSetup.software` |

### `ntlike catalog list`

| Option | Description |
|---|---|
| `--search <TEXTE>` | Mots recherchés dans l'identifiant, le nom, la description, la catégorie, les remarques et les étiquettes (casse et accents ignorés). |
| `--category <CATEGORIE>` | Catégorie, ou une partie de son nom. |
| `--build <NUMERO>` | Entrées qui concernent cette build de Windows (ex. 26100). |
| `--recommended` | Réglages recommandés seulement (catalogue `tweaks`). |
| `--json` | Sortie JSON. |

```powershell
ntlike catalog list tweaks --category confidentialité --recommended
ntlike catalog list services --search télémétrie
ntlike catalog list software --json
```

Le JSON est une liste d'objets :

| Propriété | Contenu |
|---|---|
| `kind`, `id`, `name`, `description`, `category` | Catalogue, identifiant, nom, description et catégorie. |
| `risk` | `safe`, `caution`, `risky` ou `dangerous`. |
| `reference` | Nom technique : service, application, capacité, fonctionnalité, paquet, identifiant winget. |
| `recommended`, `protected` | Réglage recommandé ; composant que NTLike refuse de supprimer. |
| `notes`, `minBuild`, `maxBuild`, `tags` | Remarques, builds concernées et étiquettes. |
| `presetPath`, `presetValues` | Liste du preset et valeurs à y ajouter. |

Une recherche sans résultat n'est pas une erreur (code de sortie 0) ; les catégories existantes sont alors rappelées. Un
catalogue inconnu donne le code 2.

### `ntlike catalog show`

Détaille une entrée, désignée par son identifiant ou par son nom technique, et montre ce qu'il faut écrire dans un preset
pour l'utiliser. `--json` ajoute aux propriétés de [`catalog list`](#ntlike-catalog-list) l'entrée complète du catalogue
(`entry`).

```powershell
ntlike catalog show tweaks privacy.disable-telemetry
ntlike catalog show services DiagTrack
```

```text
À ajouter à la liste services.changes du preset :
  {"name":"DiagTrack","startMode":"disabled"}
```

## Mises à jour

Ces commandes interrogent le catalogue Microsoft Update (`www.catalog.update.microsoft.com`). Les réponses sont
gardées quelques heures. Catalogue injoignable, en erreur ou changé : code 8, avec l'adresse à ouvrir dans le navigateur.

### `ntlike updates list`

Affiche les dernières mises à jour de la version de Windows d'une source : cumulative, .NET Framework, pile de maintenance,
Safe OS (WinRE) et programme d'installation, avec leur état par rapport à l'image.

| Option | Description |
|---|---|
| `-i`, `--index <INDEX>` | Édition à examiner. Par défaut : la première. |
| `--previews` | Accepte les préversions. |
| `--refresh` | Interroge le catalogue même si une réponse récente est gardée. |
| `--json` | Sortie JSON. |

```powershell
ntlike updates list D:\ISO\Win11.iso --index 6
```

| Propriété JSON | Contenu |
|---|---|
| `source`, `windows` | Source et version de Windows. |
| `updates` | Mises à jour, avec les propriétés ci-dessous. |
| `updates[].kind` | `cumulative`, `dotNet`, `servicingStack`, `safeOS` ou `setupDynamicUpdate` ; absent pour un autre paquet. |
| `updates[].state` | `missing` (à ajouter), `included` (déjà dans l'image), `notFound` ou `failed`. |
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
| `--architecture <ARCHITECTURE>` | Numéro KB : ne garde que `amd64`, `arm64` ou `x86`. |
| `--all` | Numéro KB : télécharge toutes les mises à jour qui le portent. |
| `--previews` | Source : accepte les préversions. |
| `--json` | Sortie JSON : `folder` et `updates`, comme dans [`updates list`](#ntlike-updates-list). |

```powershell
ntlike updates get D:\ISO\Win11.iso --index 6 --output C:\NTLike\Updates
ntlike updates get KB5072033 --architecture amd64 --output D:\MAJ
```

Pour une source, le dossier a la forme attendue par [`updates.online`](presets.md#updatesonline--mises-à-jour-en-ligne) :
placé dans `{workspace}\Updates`, il sert aux constructions sans réseau.

## Fichier de réponses

### `ntlike unattend generate`

Génère le [fichier de réponses](presets.md#unattend--fichier-de-réponses) d'un preset, sans construire d'image.

| `--scenario` | Fichier | Emplacement |
|---|---|---|
| `media` | `autounattend.xml` | Racine du support d'installation (clé USB, ISO). |
| `image` | `unattend.xml` | `Windows\Panther` dans l'image. |
| `sysprep` | `sysprep-unattend.xml` | Machine de référence : `sysprep /generalize /oobe /unattend:…`. |
| `wds` | `wds-client-unattend.xml` | Fichier de réponses client WDS, écrit sans identifiants (CVE-2026-0386). |

En plus des [options communes](#preset-source-et-espace-de-travail) :

| Option | Description |
|---|---|
| `-o`, `--output <CHEMIN>` | Fichier à créer, ou dossier existant (nom du tableau ci-dessus). Sans cette option, le fichier est écrit sur la sortie standard. |
| `--scenario <SCENARIO>` | Usage du fichier. Par défaut : `media`, ou `image` si le preset l'intègre seulement à l'image. |
| `--architecture <ARCHITECTURE>` | `amd64`, `arm64` ou `x86`. Par défaut : celle du preset, de la source, sinon amd64. |
| `--build <NUMERO>` | Build de Windows (ex. 26100), pour les réglages propres à une version. |
| `--no-secrets` | Remplace les secrets par des valeurs fictives, sans rien lire ni demander : pour relire le fichier. |
| `--strict` | Les avertissements donnent aussi le code de sortie 3 (le fichier n'est pas écrit). |

```powershell
ntlike unattend generate poste.ntlike.json -o autounattend.xml
ntlike unattend generate poste.ntlike.json --scenario sysprep --build 26100 -o sysprep.xml
ntlike unattend generate poste.ntlike.json --no-secrets
```

- Le fichier contient les mots de passe des comptes, au mieux encodés, **jamais chiffrés** : NTLike le rappelle.
  Protégez-le.
- Les actions de post-installation du preset (logiciels, scripts, jonction après l'installation) n'y sont pas : elles
  exigent des fichiers placés dans l'image par `build`.
- Si le preset fournit son propre fichier (`unattend.customAnswerFile`), celui-ci est contrôlé puis copié tel quel ; `-o`
  est alors obligatoire.

Codes de sortie : 0 (fichier écrit), 3 (erreurs ou secret indisponible : rien n'est écrit).

## FOG

Les commandes de consultation et de tâches parlent à l'API du serveur FOG ; elles partagent les [options de
connexion](#connexion-au-serveur-fog).

### `ntlike fog test`

Teste la connexion : adresse, version de FOG, chiffrement, certificat et validité du jeton. Sans jeton (saisie laissée vide,
ou session non interactive), seule la route publique est vérifiée.

```powershell
ntlike fog test poste.ntlike.json
ntlike fog test --server https://fog.exemple.local/fog --token-env FOG_JETON
```

| Propriété JSON | Contenu |
|---|---|
| `server`, `apiUrl`, `version` | Adresse du serveur, adresse de l'API et version de FOG. |
| `encrypted`, `certificate` | Connexion HTTPS ; vérification du certificat : `none`, `system`, `pinned` (empreinte épinglée) ou `ignored`. |
| `authentication`, `authenticated` | Mode (`none`, `bearer`, `oAuth`, `legacyTokens`) ; jeton accepté par le serveur. |
| `identity` | Identité annoncée par le serveur (nom de champ et valeur). |

### `ntlike fog images`

Liste les images du serveur. `--search <TEXTE>` ne garde que celles dont le nom, la description ou le dossier contient ce
texte (casse et accents ignorés).

```powershell
ntlike fog images poste.ntlike.json
ntlike fog images --server https://fog.exemple.local/fog --token-env FOG_JETON --json
```

JSON : liste d'objets `id`, `name`, `description`, `path` (dossier de l'image), `osId`, `os`, `imageTypeId`,
`partitionTypeId`, `format`, `enabled` et `protected`.

### `ntlike fog hosts`

Liste les hôtes, ou trouve celui qui porte une adresse MAC. Les deux filtres s'excluent.

| Option | Description |
|---|---|
| `--mac <ADRESSE>` | Hôte qui porte cette adresse (`AA-BB-CC-DD-EE-FF`, `aa:bb:cc:dd:ee:ff`…). |
| `--search <TEXTE>` | Recherche du serveur : nom, numéro ou partie d'adresse MAC. |

```powershell
ntlike fog hosts poste.ntlike.json --search PC-
ntlike fog hosts poste.ntlike.json --mac AA-BB-CC-DD-EE-FF --json
```

JSON : liste d'objets `id`, `name`, `description`, `primaryMac`, `macs`, `ip`, `imageId`, `image` et `pending` (hôte en
attente d'approbation). Une adresse MAC inconnue donne une liste vide et le code de sortie 0.

### `ntlike fog task list`

Liste les tâches actives : en file d'attente, prises en charge ou en cours.

```powershell
ntlike fog task list --preset poste.ntlike.json
```

Toutes les commandes `fog task` décrivent une tâche avec les mêmes propriétés JSON :

| Propriété | Contenu |
|---|---|
| `id`, `name` | Numéro et nom. |
| `state`, `stateId` | État : `queued`, `checkedIn`, `inProgress`, `complete`, `cancelled`, `failed` ou `unknown` ; numéro FOG de l'état. |
| `type`, `typeId` | Nature : `deploy`, `capture`, `multicast`, `snapins` ou `other` ; numéro FOG du type. |
| `hostId`, `host`, `imageId`, `image` | Hôte et image. |
| `percent`, `timeElapsed`, `timeRemaining`, `dataCopied`, `dataTotal` | Avancement, tel que FOG le rapporte. |
| `createdAt`, `createdBy` | Date de création et auteur. |
| `outcome` | Résultat d'une attente : `completed`, `cancelled`, `failed`, `timedOut` ou `notFound`. |

### `ntlike fog task show`

Affiche l'état et l'avancement d'une tâche, désignée par son numéro.

```powershell
ntlike fog task show 45 --preset poste.ntlike.json
```

### `ntlike fog task capture`

Crée une tâche de capture. Au prochain démarrage réseau de l'hôte, le contenu de son disque **remplace l'image** qui lui est
associée dans FOG. L'hôte est désigné par son nom, une adresse MAC ou son numéro. La commande vérifie qu'une image lui est
associée, affiche ce qui va être remplacé, puis demande confirmation.

| Option | Description |
|---|---|
| `-y`, `--yes` | Pas de demande de confirmation. Obligatoire quand la console n'est pas interactive. |
| `-n`, `--name <NOM>` | Nom de la tâche dans FOG. |
| `--shutdown` | Éteint le poste à la fin ; il redémarre sinon. |
| `--no-wol` | N'envoie pas de réveil réseau (Wake-on-LAN). |
| `--wait` | Attend la fin de la tâche. |
| `--interval <SECONDES>` | Avec `--wait` : délai entre deux interrogations du serveur, de 1 à 3600 (10 par défaut). |
| `--timeout <MINUTES>` | Avec `--wait` : durée maximale de l'attente (illimitée par défaut). |

```powershell
ntlike fog task capture PC-REFERENCE --preset poste.ntlike.json --wait
```

Codes de sortie : 0 (tâche créée ou, avec `--wait`, terminée), 2 (`--yes` manquant), 8 (hôte inconnu, sans image ou déjà
occupé, tâche en échec ou annulée, délai écoulé), 130 (confirmation refusée, ou attente interrompue : la tâche continue sur
le serveur).

### `ntlike fog task deploy`

Crée une tâche de déploiement : au prochain démarrage réseau de l'hôte, **son disque est effacé** et remplacé par l'image
qui lui est associée. Les contrôles, la confirmation et les codes de sortie sont ceux de
[`fog task capture`](#ntlike-fog-task-capture), dont toutes les options sont acceptées (`--yes`, `--name`, `--shutdown`,
`--no-wol`, `--wait`, `--interval`, `--timeout`). En plus, `--no-snapins` déploie l'image sans les snapins associés à
l'hôte.

```powershell
ntlike fog task deploy PC-001 --preset poste.ntlike.json
ntlike fog task deploy AA-BB-CC-DD-EE-FF --preset poste.ntlike.json --no-snapins --yes
```

Il n'y a pas de commande pour un groupe d'hôtes ni pour le multicast : créez ces tâches dans l'interface de FOG, puis
suivez-les avec `fog task list`.

### `ntlike fog task wait`

Attend la fin d'une tâche en affichant son avancement. `--interval <SECONDES>` et `--timeout <MINUTES>` ont le même sens que
pour une capture.

```powershell
ntlike fog task wait 45 --preset poste.ntlike.json --timeout 120
```

Codes de sortie : 0 (terminée), 8 (échec, annulation, délai écoulé, tâche disparue), 130 (attente interrompue ; la tâche
continue).

### `ntlike fog task cancel`

Annule une tâche désignée par son numéro ou, avec `--host <HOTE>`, la tâche active d'un hôte (nom, adresse MAC ou numéro).
S'il n'y a rien à annuler, le code de sortie est 0. `--json` donne `cancelled` : vrai si une tâche a été annulée.

```powershell
ntlike fog task cancel 45 --preset poste.ntlike.json
ntlike fog task cancel --host PC-001 --preset poste.ntlike.json
```

### `ntlike fog artifacts`

Génère les fichiers d'intégration à [FOG](presets.md#fog) d'un preset, sans construire d'image :

- `capture-kit` : préparation et capture d'une machine de référence (`prepare-capture.ps1`, fichier de réponses sysprep,
  description de l'image) ;
- `ipxe` : entrée de menu iPXE qui démarre le WinPE du kit réseau ;
- `snapins` : paquets des logiciels du preset et leur manifeste.

En plus des [options communes](#preset-source-et-espace-de-travail) :

| Option | Description |
|---|---|
| `-o`, `--output <DOSSIER>` | Dossier où écrire les fichiers. Obligatoire. |
| `--only <ARTEFACT>` | Artefact à générer (`capture-kit`, `ipxe`, `snapins`) ; option répétable. Par défaut : ceux que le preset active. |
| `--no-secrets` | Remplace les secrets par des valeurs fictives : pour relire les fichiers. |
| `--strict` | Les avertissements donnent aussi le code de sortie 3 (rien n'est écrit). |

```powershell
ntlike fog artifacts poste.ntlike.json -o fog
ntlike fog artifacts poste.ntlike.json -o fog --only capture-kit
```

La commande signale les fichiers qui contiennent des secrets et décrit les étapes suivantes. Elle n'envoie rien au serveur.

Codes de sortie : 0 (fichiers écrits), 2 (aucun artefact demandé), 3 (erreurs ou secret indisponible : rien n'est écrit).

## WDS

### `ntlike wds status`

Affiche l'état d'un serveur WDS sans rien modifier : service, dossier RemoteInstall, mode mains libres (CVE-2026-0386),
images d'installation et de démarrage. Windows uniquement ; la lecture des images peut exiger les droits d'administrateur
du serveur.

| Option | Description |
|---|---|
| `--server <NOM>` | Serveur à interroger en PowerShell à distance (WinRM), avec le compte Windows courant. Par défaut : cet ordinateur. |
| `--json` | Sortie JSON. |

```powershell
ntlike wds status
ntlike wds status --server wds01.exemple.local --json
```

| Propriété JSON | Contenu |
|---|---|
| `server`, `system`, `build` | Serveur, version de Windows et build. |
| `installed`, `moduleAvailable` | Rôle WDS et module PowerShell présents. |
| `service`, `startType` | État du service (`running`, `stopped`…) et démarrage (`automatic`, `manual`, `disabled`). |
| `rootFolder` | Dossier RemoteInstall ; absent si le serveur n'est pas initialisé. |
| `handsFree` | Remise des fichiers de réponses aux clients non authentifiés : `notSet`, `blocked`, `allowed` (non sûr) ou `unknown`. |
| `imageGroups` | Groupes d'images. |
| `installImages` | Images d'installation : `group`, `name`, `fileName`, `version`, `enabled`. |
| `bootImages` | Images de démarrage : `name`, `fileName`, `architecture`, `version`, `enabled`. |
| `error` | Raison pour laquelle les images n'ont pas pu être lues. |

Un rôle WDS absent n'est pas une erreur (code de sortie 0, `installed` faux) ; un serveur injoignable donne le code 4.

### `ntlike wds scripts`

Génère les scripts d'import et les fichiers de réponses [WDS](presets.md#wds) d'un preset, sans construire d'image ni
modifier le serveur. En plus des [options communes](#preset-source-et-espace-de-travail) :

| Option | Description |
|---|---|
| `-o`, `--output <DOSSIER>` | Dossier où écrire les fichiers. Obligatoire. |
| `--target-dir <DOSSIER>` | Dossier Windows où les fichiers seront utilisés, inscrit dans les scripts. Par défaut : celui de `--output` sous Windows, sinon `C:\NTLike\Output\WDS`. |
| `--no-secrets` | Remplace les secrets par des valeurs fictives : pour relire les fichiers. |
| `--strict` | Les avertissements donnent aussi le code de sortie 3 (rien n'est écrit). |

```powershell
ntlike wds scripts poste.ntlike.json -o wds
ntlike wds scripts poste.ntlike.json -o wds --target-dir D:\NTLike\WDS
```

Lancez ensuite les scripts dans Windows PowerShell 5.1, en administrateur, sur le serveur WDS : le fichier `README.md`
généré les explique. L'import automatique du preset (`deployment.wds.runImport`) n'est exécuté que par `build`.

Codes de sortie : 0 (fichiers écrits), 3 (erreurs ou secret indisponible : rien n'est écrit).

## Kit de déploiement réseau

### `ntlike network-kit generate`

Génère le contenu du partage (`Share`) et les scripts WinPE (`WinPE`) du [kit de déploiement
réseau](presets.md#kit-de-déploiement-réseau), sans construire l'image WinPE elle-même : `build` s'en charge, et le fichier
`README.md` généré décrit la construction manuelle. En plus des [options communes](#preset-source-et-espace-de-travail) :

| Option | Description |
|---|---|
| `-o`, `--output <DOSSIER>` | Dossier où écrire les fichiers. Obligatoire. |
| `--no-secrets` | Remplace les secrets par des valeurs fictives : pour relire les fichiers. |
| `--strict` | Les avertissements donnent aussi le code de sortie 3 (rien n'est écrit). |

```powershell
ntlike network-kit generate poste.ntlike.json -o kit
```

Rien n'est copié sur le partage : la commande indique où placer les fichiers et l'image. `Share\Scripts\deploy.cmd` efface
le disque du poste : essayez-le d'abord sur une machine de test.

Codes de sortie : 0 (fichiers écrits), 3 (erreurs ou secret indisponible : rien n'est écrit).

## Sources et images

Ces commandes utilisent DISM : elles exigent Windows (code de sortie 6 sinon) et une console administrateur (code 5). Une
erreur de DISM donne le code 4, un index inconnu le code 2.

### `ntlike info`

Affiche les éditions d'une source : ISO, dossier de support, fichier `.wim`, `.esd` ou `.swm`. Un ISO est monté en lecture
seule le temps de la lecture ; s'il l'était déjà, il le reste.

| Option | Description |
|---|---|
| `-i`, `--index <INDEX>` | Ne détaille que cette édition ; option répétable. |
| `--json` | Sortie JSON. |

```powershell
ntlike info D:\ISO\Win11.iso
ntlike info E:\ --index 6 --json
```

| Propriété JSON | Contenu |
|---|---|
| `source`, `kind` | Source et nature : `iso`, `mediaFolder`, `wim`, `esd` ou `swm`. |
| `imageFile`, `isoLabel` | Fichier image lu et étiquette de l'ISO. |
| `editions` | Éditions, avec les propriétés ci-dessous. |
| `editions[].index`, `name`, `description` | Index, nom et description de l'édition. |
| `editions[].editionId`, `installationType`, `architecture` | Édition (`Professional`…), type d'installation (`Client`, `Server`…), architecture (`x86`, `amd64`, `arm64`). |
| `editions[].version`, `build`, `revision` | Version de Windows, build et révision. |
| `editions[].languages`, `defaultLanguage` | Langues. |
| `editions[].sizeBytes`, `created`, `modified` | Taille et dates. |

### `ntlike image list`

Affiche les images d'un fichier `.wim`, `.esd`, `.swm`, `.vhd` ou `.vhdx` : index, nom et taille.

| Option | Description |
|---|---|
| `--details` | Lit aussi l'édition, l'architecture, la version et les langues : une commande DISM par index. |
| `-i`, `--index <INDEX>` | N'affiche que cet index, avec ses détails ; option répétable. |
| `--json` | Sortie JSON : `source`, `imageFile` et `editions`, comme dans [`info`](#ntlike-info). |

```powershell
ntlike image list D:\Support\sources\boot.wim --details
```

### `ntlike image mount`

Monte une image dans un dossier vide, pour la consulter ou la modifier avec d'autres outils.

| Option | Description |
|---|---|
| `-d`, `--dir <DOSSIER>` | Dossier de montage, vide (créé au besoin), sur un disque local NTFS. Obligatoire. |
| `-i`, `--index <INDEX>` | Index à monter ; facultatif si le fichier ne contient qu'une image. |
| `-r`, `--read-only` | Lecture seule : rien ne pourra être enregistré. |

```powershell
ntlike image mount D:\Images\install.wim --index 6 --dir C:\Montage
ntlike image mount D:\Images\install.wim --index 6 --dir C:\Montage --read-only
```

Un fichier `.esd` ou `.swm` ne peut pas être monté : la commande indique alors l'export DISM à faire au préalable (code de
sortie 2). Pour appliquer un preset à une image déjà montée, utilisez `--mounted` avec `plan` ou `build`.

### `ntlike image unmount`

Démonte une image. Une et une seule des options `--commit` et `--discard` est exigée.

| Option | Description |
|---|---|
| `-d`, `--dir <DOSSIER>` | Dossier de montage. Obligatoire. |
| `--commit` | Enregistre les modifications dans le fichier image. |
| `--discard` | Abandonne les modifications. |

```powershell
ntlike image unmount --dir C:\Montage --commit
ntlike image unmount --dir C:\Montage --discard
```

### `ntlike image mounted`

Affiche les images montées sur l'ordinateur et leur état, avec la commande de réparation pour celles qui sont à remonter ou
invalides.

```powershell
ntlike image mounted --json
```

`--json` donne une liste d'objets `directory`, `imageFile`, `index`, `readWrite` (montée en écriture), `status` (`ok`,
`needsRemount`, `invalid`, `unknown`) et `advice` (réparation conseillée). La liste est vide si aucune image n'est montée.

### `ntlike image remount`

Remonte une image dont l'état est « à remonter », par exemple après un redémarrage de l'ordinateur pendant un montage.
`-d`, `--dir <DOSSIER>` : dossier de montage, obligatoire.

```powershell
ntlike image remount --dir C:\Montage
```

### `ntlike image cleanup`

Supprime les points de montage orphelins ou endommagés. Les images montées et saines ne sont pas touchées.

```powershell
ntlike image cleanup
```

## ISO

### `ntlike iso create`

Crée un ISO amorçable à partir d'un dossier de support Windows (contenu d'un ISO d'installation), sans preset. `oscdimg`
(ADK) est utilisé s'il est présent, sinon IMAPI2, fourni avec Windows.

| Option | Description |
|---|---|
| `-o`, `--output <FICHIER>` | ISO à créer (`.iso`) ; un fichier existant est remplacé. Obligatoire. |
| `--label <ETIQUETTE>` | Étiquette du volume, `NTLIKE_WIN` par défaut : 32 caractères au plus (15 sans l'ADK), lettres sans accent, chiffres, « _ » et « - ». |
| `--boot <MODE>` | `bios-uefi` (par défaut) ou `uefi` (UEFI seul). |
| `--certificate <CHOIX>` | Fichiers de démarrage UEFI : voir ci-dessous. |
| `--no-prompt` | Démarre en UEFI sans attendre l'appui sur une touche. |
| `-w`, `--workspace <DOSSIER>` | Espace de travail (montage de `boot.wim`, journaux). Par défaut : `C:\NTLike`. |
| `--what-if` | Simule la création ; possible sur tout système. |
| `--verbose` | Affiche les actions et la sortie des programmes. |
| `--log <FICHIER>` | Journal ; par défaut dans le dossier `Logs` de l'espace de travail. |

| `--certificate` | Effet |
|---|---|
| `auto` (par défaut) | Fichiers signés « Windows UEFI CA 2023 » si le `boot.wim` du support les fournit, sinon fichiers d'origine. Si `boot.wim` est illisible, un avertissement est donné et les fichiers d'origine sont gardés. |
| `pca2011` | Fichiers d'origine (certificat de 2011) ; un appareil dont le Secure Boot a révoqué ce certificat ne démarrera pas sur l'ISO. `boot.wim` n'est pas monté : les droits d'administrateur ne sont pas exigés. |
| `uefica2023` | Fichiers de 2023 imposés ; échec s'ils sont absents. Un appareil dont le Secure Boot ne connaît pas encore ce certificat ne démarrera pas sur l'ISO. |

```powershell
ntlike iso create D:\Support -o D:\ISO\Win11-perso.iso --label WIN11_PERSO
ntlike iso create D:\Support -o D:\ISO\Win11-perso.iso --boot uefi --certificate uefica2023
```

Le dossier de support est **modifié sur place** : attribut « lecture seule » retiré et, sauf avec `pca2011`, fichiers de
démarrage de 2023 copiés. Gardez-en une copie si nécessaire.

Codes de sortie : 0 (ISO créé), 3 (dossier de support incomplet), 4 (échec), 5 et 6 (droits, système), 130 (Ctrl+C).

## Secrets

### `ntlike secret protect`

Chiffre un secret avec DPAPI (Windows) et écrit sur la sortie standard l'objet JSON à coller dans un preset, à la place du
mot de passe ou du jeton. Seul le compte Windows qui l'a chiffré, sur le même ordinateur, pourra le lire : la construction
devra être lancée par ce compte.

| Option | Description |
|---|---|
| `--stdin` | Lit le secret sur l'entrée standard au lieu de le demander ; un saut de ligne final est ignoré. |
| `--scope <PORTEE>` | Portée du chiffrement ; seule `CurrentUser` est prise en charge. |

```powershell
ntlike secret protect
cmd /c "ntlike secret protect --stdin < E:\secret.txt"
```

```json
{ "storage": "protected", "protector": "dpapi-user", "data": "AQAAANCMnd8BFdERjHoAwE…" }
```

- Sans `--stdin`, le secret est demandé deux fois, en saisie masquée. Il n'est jamais accepté en argument.
- Dans Windows PowerShell 5.1, un texte transmis à un programme par `|` perd ses accents (`$OutputEncoding` vaut ASCII par
  défaut) : le secret serait altéré sans avertissement. Passez par une redirection de `cmd`, comme ci-dessus.

Codes de sortie : 0, 2 (secret vide, saisies différentes, session non interactive sans `--stdin`), 6 (autre système que
Windows).

### `ntlike secret check`

Liste les secrets d'un preset, leur mode de stockage et leur disponibilité sur cet ordinateur. Aucune valeur n'est affichée.

| Option | Description |
|---|---|
| `--decrypt` | Vérifie aussi que les secrets chiffrés sont déchiffrables par ce compte, sur cet ordinateur. |
| `--strict` | Un secret en clair donne aussi le code de sortie 3. |
| `--json` | Sortie JSON. |

```powershell
ntlike secret check poste.ntlike.json --decrypt
ntlike secret check poste.ntlike.json --strict --json
```

JSON : `preset`, `presetFile`, `valid`, et `secrets`, liste d'objets `path` (propriété), `purpose` (usage), `storage`
(`plain`, `protected`, `environment`, `prompt`), `variable` (nom de la variable d'environnement), `protector` (chiffrement),
`status` (`available`, `unavailable`, `notVerified`, `askedAtBuild`) et `detail` (explication).

Un secret à demander (`askedAtBuild`) n'est pas une erreur ici, mais une construction non interactive le refusera.

Codes de sortie : 0, 3 (secret indisponible, ou en clair avec `--strict`).

## Outils et version

### `ntlike tools`

Affiche ce que NTLike a trouvé sur cet ordinateur : système, droits, DISM (celui de Windows ou de l'ADK, s'il est plus
récent), `reg.exe`, Windows PowerShell, `oscdimg` et ADK. La sortie, en texte ou avec `--json`, est à joindre à un rapport
d'anomalie.

```powershell
ntlike tools
ntlike tools --json
```

| Propriété JSON | Contenu |
|---|---|
| `system`, `isWindows`, `architecture` | Système. |
| `elevated`, `canElevate` | Console administrateur ; compte capable d'obtenir ces droits. |
| `canBuild` | Vrai si cet ordinateur peut construire une image maintenant. |
| `dism`, `systemDism` | DISM retenu et DISM de Windows : `path`, `version`, `source` (`system`, `adk`, `searchPath`). |
| `reg`, `powerShell`, `oscdimg`, `winPEAddon` | Chemins des autres outils ; absents s'ils n'ont pas été trouvés. |
| `adk` | ADK : `installed`, `root`, `version`, `winPEAddonVersion`, `winPEArchitectures`, `missing` (composants absents). |

### `ntlike version`

Affiche la version de NTLike, celle de .NET et le système.

```powershell
ntlike version
```

## Intégration continue

Exemple PowerShell : contrôle du preset sur tout agent, puis construction sur un agent Windows lancé en administrateur. Les
secrets du preset sont stockés en mode `environment` : la chaîne les fournit par des variables d'environnement.

```powershell
$ErrorActionPreference = 'Stop'

ntlike validate poste.ntlike.json --strict
if ($LASTEXITCODE -ne 0) { throw "Preset refusé (code $LASTEXITCODE)." }

ntlike secret check poste.ntlike.json --strict
if ($LASTEXITCODE -ne 0) { throw "Secrets indisponibles (code $LASTEXITCODE)." }

ntlike build poste.ntlike.json --source D:\ISO\Win11.iso --index 6 --iso D:\ISO\Win11-perso.iso --yes --log build.log
switch ($LASTEXITCODE) {
    0       { 'Image construite.' }
    7       { throw 'Image construite, mais des étapes ont échoué : voir build.log.' }
    default { throw "Construction en échec (code $LASTEXITCODE) : voir build.log." }
}
```

- `$ErrorActionPreference` n'arrête pas un script après l'échec d'un programme : testez toujours `$LASTEXITCODE`.
- Conservez comme artefacts le journal (`--log`) et le plan (`ntlike plan … --json -o plan.json`) : les secrets y sont
  masqués.
- Après un arrêt brutal de l'agent, une image peut rester montée et bloquer la construction suivante :
  `ntlike image mounted --json` la signale, `ntlike image unmount --dir <DOSSIER> --discard` la démonte et
  `ntlike image cleanup` supprime les points de montage orphelins.
