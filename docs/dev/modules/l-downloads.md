# Module L : téléchargement des images Windows

Obtenir une image de Windows 10, 11 ou Server chez Microsoft, la vérifier, la préparer et la ranger. Le code est dans
`src/Ntlike.Core/Downloads/` (sans interface, multiplateforme), les adresses dans `src/Ntlike.Core/Catalog/Data/downloads.json`,
les tests dans `tests/Ntlike.Core.Tests/Downloads/`. La page est décrite dans `docs/dev/ui/downloads.md`.

## Sources

Seulement des serveurs de Microsoft, ou l'adresse donnée par l'utilisateur. Aucun miroir. NTLike s'annonce `NTLike/<version>`.

| Source | Contenu | Vérification |
|---|---|---|
| Catalogues de l'outil de création de support (`catalogs`) | `products.xml` dans un CAB : fichiers `.esd`, toutes les langues, éditions grand public et entreprise | Catalogue lu en https ; SHA-1, ou SHA-256 dans les récents |
| Centre d'évaluation (`isoImages`) | ISO de Windows Entreprise, LTSC, IoT LTSC, Server 2008 R2 à 2025, Hyper-V Server 2019 ; durée d'évaluation indiquée | SHA-256 pour les fichiers en-US recensés |
| Adresse de l'utilisateur | https, http, chemin réseau ou local | SHA-256 facultatif ; http sans empreinte seulement si `AllowInsecure` |
| Pages publiques (`pages`) | Ouvertes dans le navigateur, jamais automatisées | — |

- **Windows 11 24H2** : `fwlink 2156292`, qui ne suit plus les versions. **Windows 10 22H2** : `fwlink 841361`.
- **Windows 11 25H2 et 26H2** : leur catalogue se prend sur la page officielle et s'importe ; il reste ensuite disponible.
- **Version** : lue dans le nom du fichier (`26300.1234.…`) par `WindowsReleases` ; un build inconnu est montré par son numéro.
- **http** : les `.esd` sont servis en http. C'est accepté parce que l'empreinte vient du catalogue, lu en https. Un catalogue qui désigne un hôte
  hors de `microsoft.com` et `windowsupdate.com` perd ces fichiers.
- **Chiffrement** : un fichier chiffré (élément `Key`, ou en-tête reconnu après réception) est marqué inutilisable. Rien n'est déchiffré.
- **Cache** : `%LOCALAPPDATA%\NTLike\Catalogues`. Un catalogue courant est relu après un jour, un catalogue daté sur demande. Un catalogue injoignable garde sa
  dernière copie ; sans copie, sa version est listée comme indisponible et les autres restent utilisables.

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
var catalogs = new DownloadCatalogService(http, processRunner, DownloadCatalogService.DefaultCacheFolder);

// list
var catalog = await catalogs.LoadAsync(WindowsFamily.Windows11, refresh: false, cancellationToken);
var images = catalog.Find(new DownloadQuery
{
    Version = "24H2",
    Language = "fr-FR",
    Architecture = ImageArchitectures.Parse("x64"),
    EditionFamily = DownloadEditionFamily.Consumer,
});

// get, ou url avec library.Add(adresse, sha256, allowInsecure)
var library = new ImageLibrary(folder);
var downloader = new ImageDownloader(new FileDownloader(http), new MediaPreparer(dism));
var item = await downloader.RunAsync(library, library.Add(images[0]), options: null, progress, cancellationToken);
// item.State : Ready (item.Path sert de source) ou ToPrepare (droits manquants)
```

| Type | Rôle |
|---|---|
| `DownloadCatalogService` | `LoadAsync(famille, refresh, jeton)`, `ImportAsync(fichier ou adresse, jeton)`, `PageOf(famille)`, `LooksLikeCatalog(texte)` |
| `DownloadCatalog` | `Images` (la plus récente d'abord), `Versions`, `Catalogs` (état et erreur de chacun), `Find(DownloadQuery)` |
| `DownloadableImage` | `Id` stable, `Name`, `Version`, `Build`, `Language`, `Architecture`, `EditionFamily`, `EditionText`, `Size`, `IsDownloadable`, `IsEncrypted`, `PageAddress` |
| `ImageLibrary` | `Add(image)`, `Add(adresse, sha256, allowInsecure)`, `List()`, `Find(nom)`, `Describe(entrée)`, `Delete(image)` |
| `ImageDownloader` | `RunAsync` : télécharge, vérifie, prépare, range ; relancer reprend |
| `ImageDownloaderOptions` | `Prepare`, `KeepEsd`, `PreparationBlocker` |
| `DownloadProgress` | `Stage` (`Download`, `Verify`, `Prepare`), `Percent` de l'étape, `Bytes`, `Total`, `BytesPerSecond`, `Remaining`, `Notice` |
| `DownloadText` | `Size`, `Rate`, `Amount`, `Duration` en français |
| `FileDownloader` | Transfert seul : `DownloadAsync(DownloadRequest)`, `Check(DownloadRequest)` (raison d'un refus) |
| `DownloadException` | `Kind`, `CanRetry`, message d'une phrase prêt à afficher |

- `OperationCanceledException` = pause ; la même commande reprend. `DownloadException` = échec.
- Une image sans `Address` s'obtient sur `PageAddress`, puis par `Add(adresse)`.
- `progress` reçoit au plus cinq rapports par seconde, depuis un autre fil.

## Limites

- Aucun essai contre les serveurs de Microsoft : les adresses viennent de pages de Microsoft et de dockur/windows.
- La préparation est testée avec un DISM simulé.
- SHA-1 est la seule empreinte publiée pour les anciennes versions.
