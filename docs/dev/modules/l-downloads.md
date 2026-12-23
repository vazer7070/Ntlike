# Module L : téléchargement des images Windows

Obtenir une image de Windows 10, 11 ou Server chez Microsoft, la vérifier, la préparer et la ranger. Le code est dans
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
- Reprise par `Range` et `If-Range`. Fichier changé ou serveur sans reprise : nouveau départ, signalé dans `Notice`.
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

L'avancement suit celui de DISM, pondéré par la taille des images. Annulation ou échec : le dossier de travail est supprimé, le `.esd` reste. Windows et les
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

## Limites

- Essais réels : listes lues, neuf téléchargements commencés puis arrêtés, une seule image reçue en entier (Windows 11 Entreprise 25H2, fr-FR). La page d'évaluation de Windows 10
  Entreprise n'a pas été lue.
- Si une page change au point de n'être plus comprise, l'import d'un catalogue pris sur la page Microsoft reste possible.
- Windows Server 2012 n'a plus de page d'évaluation (erreur 404) : seule une adresse personnelle ou un fichier local convient.
- L'index s'arrête, d'après ce qui en est publié, à fin 2023. Une version dont Microsoft a retiré le catalogue ou les fichiers n'est plus téléchargeable : sa ligne ouvre la page Microsoft.
- Les catalogues ne couvrent ni Windows Server ni les LTSC : seules des évaluations, ou une adresse personnelle.
- La taille et l'empreinte des évaluations autres qu'en-US ne sont pas connues d'avance.
- Les dates de `releases` pour Windows 11 21H2, 22H2 et 23H2 n'ont pas été vérifiées dans une source.
- La préparation est testée avec un DISM simulé.
- SHA-1 est la seule empreinte publiée pour les anciennes versions.
