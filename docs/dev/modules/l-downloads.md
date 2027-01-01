# Module L : téléchargement des images

Obtenir une image de Windows chez Microsoft, ou de Linux chez l'éditeur de la distribution (voir [Linux](#linux)), la vérifier, la préparer et la
ranger. Le code est dans
`src/Ntlike.Core/Downloads/` (sans interface, multiplateforme), les adresses dans `src/Ntlike.Core/Catalog/Data/downloads.json`,
les tests dans `tests/Ntlike.Core.Tests/Downloads/`. La page est décrite dans `docs/dev/ui/downloads.md`.

## Sources

Les images, les catalogues et leurs empreintes viennent toujours de Microsoft, ou de l'adresse donnée par l'utilisateur. Un seul serveur tiers est lu, pour
savoir où sont les anciens catalogues. NTLike s'annonce `NTLike/<version>`. Aucune adresse datée de catalogue n'est livrée : elles sont lues à l'exécution.

| Source | Adresse | Lue | Vérification | Essai réel |
|---|---|---|---|---|
| Windows 11 26H2 et 25H2 | Pages 108844 et 108396 du Centre de téléchargement : lien vers `products*.xml` ou `.cab` | À l'ouverture de la page, une fois par jour | https, hôte de Microsoft ; SHA-1 ou SHA-256 par fichier | 23 décembre 2026 : 26300.9457 et 26200.6584 |
| Windows 11 24H2, Windows 10 22H2 | `fwlink 2156292` et `841361` | À l'ouverture de la page, une fois par jour | Idem | 23 décembre 2026 : 26100.4349 et 19045.3803 |
| Versions plus anciennes de 10 et 11 | Index du projet WoR (`index`) : dates et liens des catalogues | Sur demande, une fois par jour ; un catalogue daté est gardé pour toujours | Seuls les liens https de Microsoft sont suivis | 23 décembre 2026 : index, puis Windows 10 1809 (17763.379) |
| Évaluations, toutes langues (`evaluations`) | Pages `evalcenter/download-<produit>` | Pour le produit regardé, une fois par jour | Aucune empreinte publiée : taille annoncée par le serveur, puis contenu de l'ISO | 23 décembre 2026 : Windows 11 Entreprise et IoT, Server 2025, 2022, 2019, 2016, 2012 R2, Hyper-V Server 2019 |
| Évaluations en-US recensées (`isoImages`) | Adresses de dockur/windows | Livrées avec NTLike | SHA-256 pour les fichiers recensés avec leur empreinte | Windows 11 Entreprise 25H2, téléchargée en entier |
| Adresse de l'utilisateur | https, http, chemin réseau ou local | — | SHA-256 facultatif ; http sans empreinte seulement si `AllowInsecure` | — |
| Pages publiques (`pages`) | Ouvertes dans le navigateur, jamais automatisées | — | — | — |

- **Page du Centre de téléchargement** (`DownloadLinks`) : attributs et bloc JSON sont lus de la même façon. Le catalogue n'est téléchargé de nouveau que si le lien
  a changé. Page changée ou injoignable : la dernière copie sert, sinon la version est « indisponible », avec sa page et l'import.
- **Index** (`CatalogIndex`) : tout élément ou attribut qui porte un lien https vers un `.cab` ou un `.xml` compte ; la date, le build et « 10 » ou « 11 » sont cherchés sur
  lui, ses voisins, ses ancêtres et dans l'adresse. Il annonce les versions sans lire leurs catalogues.
- **Choix du catalogue** (`CatalogSearch`) : le plus récent dont le build est celui de la version ; sans build, celui que la date de sortie (`releases`) désigne. Au plus cinq
  catalogues lus pour une version.
- **Évaluations** (`EvaluationReader`) : la langue vient de `culture`, sinon de l'adresse de l'ISO au bout des redirections de chaque lien (six au plus, demandées par `HEAD`, ou
  `GET` si le serveur le refuse) ; l'ISO n'est pas ouverte. Quatre liens à la fois, 150 au plus. Page illisible : les adresses en-US recensées restent, et l'erreur nomme
  le serveur où les liens mènent.
- **Version** : lue dans le nom du fichier (`26300.1234.…`) par `WindowsReleases` ; un build inconnu est montré par son numéro.
- **http** : les `.esd` sont servis en http. C'est accepté parce que l'empreinte vient du catalogue, lu en https. Un catalogue qui désigne un hôte
  hors de `microsoft.com` et `windowsupdate.com` perd ces fichiers.
- **Chiffrement** : un fichier chiffré (élément `Key`, ou en-tête reconnu après réception) est marqué inutilisable. Rien n'est déchiffré.
- **Cache** : `%LOCALAPPDATA%\NTLike\Catalogues`. Un catalogue injoignable garde sa dernière copie ; sans copie, sa version est listée comme indisponible et les autres
  restent utilisables.

## Transfert (`FileDownloader`)

- Reçoit `<fichier>.partiel` ; `<fichier>.partiel.json` note l'adresse (sans ses paramètres), la taille, le validateur et l'empreinte. Le fichier
  prend son nom quand la taille et l'empreinte sont exactes.
- Reprise par `Range` et `If-Range`. Fichier changé ou serveur sans reprise : nouveau départ, signalé dans `Notice`, trois fois au plus par session.
- **Version** : sans empreinte attendue, une reprise n'est demandée que si le serveur a donné un ETag fort ou une date, et la réponse doit confirmer
  cette version : deux fichiers de même taille ne sont jamais mélangés. Un ETag doit être répété ; une date envoyée par `If-Range` peut manquer dans le
  206 (RFC 9110, 15.3.7). Avec une empreinte, le contrôle final suffit.
- **Sans version ni empreinte** : chaque coupure recommence le fichier ; le quatrième recommencement est refusé et `VersionUnknown` demande l'empreinte. La page
  remet alors l'adresse à côté du champ de l'empreinte, `download url` et `drivers packs get` proposent `--sha256`.
- **Plage reçue** (206) : elle commence à la position demandée, sa longueur est celle annoncée, et la taille totale est connue (réponse, catalogue ou état).
  La fin d'une plage n'est pas la fin du fichier : la suite est demandée.
- **416** : `bytes */taille` égale à ce qui est reçu termine le fichier ; une taille plus petite le recommence.
- **Réponse inutilisable à une reprise** (416 sans taille valable, 206 multipart, de mauvaise plage ou sans total, 200 partiel) : le fichier est redemandé une
  seule fois sans `Range`, et le reste de la session s'en passe. Le `.partiel` n'est vidé qu'à l'arrivée d'un 200 valable ; sinon, erreur et partie reçue gardée.
- **200 avec `Content-Range`** : refusé seulement si la plage annoncée ne couvre pas tout le fichier.
- **Taille attendue de zéro** : la source est consultée quand même ; un fichier vide n'est accepté que si le serveur le confirme.
- **Annulation** : un jeton déjà annulé n'ouvre pas le `.partiel` ; annulé pendant la vérification ou le dernier avancement, le fichier complet reste en
  `.partiel` et n'est pas publié.
- Nouvelles tentatives espacées après une erreur réseau ; le compteur repart à zéro dès que des octets arrivent. Silence de 60 s = coupure.
- Empreinte calculée au fil de l'eau ; à la reprise, la partie présente est relue (étape `Verify`).
- Place vérifiée avant de commencer, préparation comprise.
- Annuler le jeton met en pause : la partie reçue reste. `FileDownloader.Discard` la supprime.

## Préparation (`MediaPreparer`)

Un `.esd` de Microsoft contient le support entier : image 1 = fichiers du support, 2 = Windows PE, 3 = programme d'installation, 4 et suivantes = éditions.

1. `/Apply-Image` de l'image 1 dans `<nom>.preparation` ;
2. `/Export-Image` des images 2 et 3 vers `sources\boot.wim`, la seconde amorçable ;
3. `/Export-Image` des éditions vers `sources\install.wim` ;
4. le dossier prend son nom définitif, le `.esd` est supprimé (sauf `KeepEsd`).

Un remplacement passe par `<nom>.ancien.preparation`, supprimé une fois le nouveau support en place, même s'il vient d'une préparation coupée.

L'avancement suit celui de DISM, pondéré par la taille des images. Annulation ou échec : le dossier de travail est supprimé, le `.esd` reste. Disque plein :
reconnu au code 112 de DISM ou à la place libre mesurée avant ce nettoyage. Windows et les
droits d'administrateur sont nécessaires (`PreparationBlocker`). Une ISO ne demande aucune préparation.

## Bibliothèque (`ImageLibrary`)

Tout l'état est sur le disque : une description `<nom>.image.json` à côté de chaque image, écrite dès l'ajout. Un téléchargement inachevé est donc
retrouvé après un redémarrage. Les ISO, WIM, ESD et dossiers de support copiés à la main sont listés aussi, et jamais écrasés.

La description garde l'adresse complète donnée par l'utilisateur, paramètres compris : une adresse à jeton y est donc lisible.

## API publique

Point d'entrée de la page et de `ntlike download list|get|url`.

```csharp
using var http = DownloadHttp.CreateClient();
using var direct = DownloadHttp.CreateClient(followRedirects: false);
var catalogs = new DownloadCatalogService(http, processRunner, DownloadCatalogService.DefaultCacheFolder, direct: direct);

// list : ne lit l'index ou une page d'évaluation que si la demande l'exige
var query = new DownloadQuery
{
    Version = "24H2",
    Language = "fr-FR",
    Architecture = ImageArchitectures.Parse("x64"),
    EditionFamily = DownloadEditionFamily.Consumer,
};
var catalog = await catalogs.LoadAsync(WindowsFamily.Windows11, query, refresh: false, cancellationToken);
var images = catalog.Find(query);

// un identifiant suffit, quelle que soit la source
var image = await catalogs.FindAsync("windows11-24h2-iot-ltsc-fr-fr", cancellationToken);

// get, ou url avec library.Add(adresse, sha256, allowInsecure)
var library = new ImageLibrary(folder);
var downloader = new ImageDownloader(new FileDownloader(http), new MediaPreparer(dism));
var item = await downloader.RunAsync(library, library.Add(images[0]), options: null, progress, cancellationToken);
// item.State : Ready (item.Path sert de source) ou ToPrepare (droits manquants)
```

| Type | Rôle |
|---|---|
| `DownloadCatalogService` | `LoadAsync(famille, refresh, jeton)` (versions courantes), `LoadAsync(famille, DownloadQuery, refresh, jeton)`, `LoadOlderAsync`, `LoadVersionAsync(famille, version)`, `LoadEvaluationsAsync(famille, version)`, `FindAsync(id)`, `ImportAsync(fichier ou adresse, jeton)`, `PageOf(famille)`, `LooksLikeCatalog(texte)` |
| `DownloadCatalog` | `Newest(images)` (version et build les plus récents de chaque famille), `Images` (la plus récente d'abord), `Versions`, `Catalogs` et `Evaluations` (état et erreur de chacun), `HasOlderVersions`, `UnreadEvaluations`, `Find(DownloadQuery)` |
| `DownloadVersion` | `IsAvailable` ; `IsAnnounced` : connue de l'index, catalogue pas encore lu |
| `DownloadableImage` | `Id` stable, `Name`, `Version`, `Build`, `Language`, `Architecture`, `EditionFamily`, `EditionText`, `Size`, `IsDownloadable`, `IsEncrypted`, `PageAddress` |
| `ImageLibrary` | `Add(image)`, `Add(adresse, sha256, allowInsecure)`, `List()`, `Find(nom)`, `Describe(entrée)`, `Delete(image)` |
| `ImageDownloader` | `RunAsync` : télécharge, vérifie, prépare, range ; relancer reprend |
| `ImageDownloaderOptions` | `Prepare`, `KeepEsd`, `PreparationBlocker` |
| `DownloadProgress` | `Stage` (`Download`, `Verify`, `Prepare`), `Percent` de l'étape, `Bytes`, `Total`, `BytesPerSecond`, `Remaining`, `Notice` |
| `DownloadText` | `Size`, `Rate`, `Amount`, `Duration` en français |
| `FileDownloader` | Transfert seul : `DownloadAsync(DownloadRequest)`, `Check(DownloadRequest)` (raison d'un refus) |
| `DownloadException` | `Kind`, `CanRetry`, message d'une phrase prêt à afficher |

- `ntlike download get` et `download page` acceptent une partie d'identifiant : chaque partie entre tirets doit être une partie de
  l'identifiant, puis langue demandée, x64, version et build les plus récents. Un identifiant complet passe avant.
- `OperationCanceledException` = pause ; la même commande reprend. `DownloadException` = échec.
- `LoadOlderAsync` échoue si l'index est illisible et n'a jamais été lu. Les autres lectures ne lèvent pas : la raison est dans `Catalogs` ou `Evaluations`.
- Une image sans `Address` s'obtient sur `PageAddress`, puis par `Add(adresse)`.
- `progress` reçoit au plus cinq rapports par seconde, depuis un autre fil.

## Linux

`src/Ntlike.Core/Downloads/Linux/` lit les listes des distributions ; transfert, bibliothèque et reprise sont ceux de Windows.

```csharp
var linux = new LinuxDownloadService(http, LinuxDownloadService.DefaultCacheFolder);
var versions = await linux.GetVersionsAsync("ubuntu", refresh: false, cancellationToken);   // pages d'index seulement
var files = await linux.GetFilesAsync("ubuntu", "24.04", refresh: false, cancellationToken); // dossiers de cette version
var file = await linux.FindAsync("ubuntu/24.04/serveur-arm64", cancellationToken);          // système[/version[/fichier]]
var entry = library.Add(await linux.ResolveAsync(file!, cancellationToken));                 // taille exacte, empreinte
```

### Catalogue (`Catalog/Linux/downloads.json`)

Aucun fichier n'y est décrit un par un : il dit où l'éditeur les liste.

| Champ | Rôle |
|---|---|
| `systems[]` | `id`, `name`, `page` officielle, `versions` connues (nom de code, dates, LTS), `editions` (expression → nom, la première qui convient), `order` (éditions montrées d'abord), `prefer` (fichier proposé), `sites` |
| `sites[].index`, `match` | Page qui liste les versions ; groupe `version` ou `codename` |
| `sites[].folders`, `into` | Dossiers d'une version ; `into` : sous-dossiers à suivre |
| `sites[].kind` | `folders`, `files`, ou une liste propre à un éditeur : `fedora`, `arch`, `manjaro`, `popOs`, `nixOs` (`PublisherLists`) |
| `sites[].unreleased` | Images quotidiennes : une version pas encore sortie est proposée aussi |
| `sites[].archive` | Contenu figé : cache d'un mois au lieu d'un jour |
| `sites[].source` | D'où vient l'adresse, et si le site a été lu (« Lu et vérifié le… ») ou non (« site non lu ») |
| `shared` | Sites communs aux variantes d'Ubuntu |

### Règles

- **Lecture** (`PageReader`) : une page par adresse, gardée sur le disque ; une copie sert si le site est muet, et `Errors` nomme le site. Un site muet n'empêche pas les autres.
- **Pages de dossier** (`FolderListing`) : tableaux d'Apache, nginx et lighttpd. Seules les lignes datées comptent quand il y en a.
- **Empreintes** (`ChecksumList`) : `SHA256SUMS`, `SHA512SUMS`, `SHA1SUMS`, `MD5SUMS`, `CHECKSUM` (forme BSD), fichier voisin (`.sha256`…). SHA-256 est lue d'abord, MD5 en dernier.
  `FileChecksum` déduit l'algorithme de la longueur.
- **Miroirs** (`FileDownloader.IsMirrored`) : `If-Range` n'est pas envoyé quand l'empreinte est connue, car chaque miroir a son `ETag`.
- **Ordre** : éditions de `order`, version préliminaire après la finale, numéro le plus récent, format, architecture.
- **Signatures** : non vérifiées. .NET ne lit pas OpenPGP et une bibliothèque serait nécessaire ; l'empreinte vient du site de l'éditeur, en https. Exceptions :
  Linux Mint et LMDE sont listés sur le miroir `mirrors.kernel.org`, celui que cite linuxmint.com.

### Essais réels (23 décembre 2026)

- Ubuntu : 46 versions, Ubuntu Core : 6, douze variantes : toutes les listes lues, sans erreur, taille et architecture connues.
- Reçus : `cdimage` (base 18.04.5 armhf), `old-releases` (netboot 24.10), `cloud-images` (26.04 minimal ; 16.04 powerpc interrompu à 76 Mo puis repris),
  `releases` (netboot 24.04.3 interrompu à 64 Mo puis repris). SHA-256 exact quand il est publié.
- NixOS : listes lues le 22 décembre 2026.
- Autres distributions : aucun site lu. Les formats viennent d'osinfo-db 20260710, de quickemu 4.9.9 et de la documentation ; les tests les vérifient sur des
  extraits écrits d'après eux.

| Type | Rôle |
|---|---|
| `LinuxDownloadService` | `Systems`, `FindSystem`, `GetVersionsAsync`, `GetFilesAsync`, `FindAsync`, `ResolveAsync`, `IsNamed` |
| `LinuxDownload` | Fichier : `Id`, `Version`, `Edition`, `Architecture`, `FileName`, `Address`, `Checksum`, `ShownSize`, `EndOfSupport`, `Matches(texte)` |
| `LinuxVersionList`, `LinuxFileList` | Résultat, `Default`, `Date` de lecture, `Errors` |
| `ImageLibrary.Add(LinuxDownload)` | Entrée de la bibliothèque ; `LibraryEntry.Linux` dit d'où elle vient |

## Limites

- Essais réels : listes lues, neuf téléchargements commencés puis arrêtés, une seule image reçue en entier (Windows 11 Entreprise 25H2, fr-FR). La page d'évaluation de Windows 10
  Entreprise n'a pas été lue.
- Si une page change au point de n'être plus comprise, l'import d'un catalogue pris sur la page Microsoft reste possible.
- Windows Server 2012 n'a plus de page d'évaluation (erreur 404) : seule une adresse personnelle ou un fichier local convient.
- L'index s'arrête, d'après ce qui en est publié, à fin 2023. Une version dont Microsoft a retiré le catalogue ou les fichiers n'est plus téléchargeable : sa ligne ouvre la page Microsoft.
- Les catalogues ne couvrent ni Windows Server ni les LTSC : seules des évaluations, ou une adresse personnelle.
- La taille et l'empreinte des évaluations autres qu'en-US ne sont pas connues d'avance.
- Les dates de `releases` pour Windows 11 21H2, 22H2 et 23H2 n'ont pas été vérifiées dans une source.
- La préparation est essayée avec un DISM simulé, et avec le vrai sur un petit `.esd` fait pour l'essai (mode `fenetre`, 1er janvier 2027) ; jamais avec un `.esd` de Microsoft.
- SHA-1 est la seule empreinte publiée pour les anciennes versions.
