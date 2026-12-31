# Module M : mises à jour et pilotes en ligne

Trouver dans le catalogue Microsoft Update les mises à jour d'une image, les télécharger, les ajouter au preset ou à chaque construction. Le code
est dans `src/Ntlike.Core/Downloads/Updates/`, les tests dans `tests/Ntlike.Core.Tests/Downloads/Updates/`.

| Fichier | Rôle |
|---|---|
| `CatalogUpdate.cs` | Modèles, `IUpdateCatalog`, `UpdateCatalogException` (message affichable et adresse à ouvrir) |
| `CatalogPageParser.cs`, `UpdateCatalogClient.cs` | Recherche, pages, fichiers, cache |
| `UpdateTitle.cs` | Type, KB, build, version, architecture et titre court d'après un titre anglais |
| `UpdateAdvisor.cs` | Ce qu'il faut à une image, et ce qu'elle contient déjà |
| `PresetUpdateFiles.cs` | Fichiers des paquets du preset, pour ne pas chercher ce qui y est déjà |
| `UpdateStore.cs` | Dossier des fichiers : `Updates\Windows11-25H2-x64\KB…` (`Windows11-26100-x64` si la version n'est pas certaine ; un ancien dossier `Windows11-24H2-x64` sert encore), liste `ntlike-updates.json` |
| `OnlineUpdateResolver.cs` | `updates.online` : copie du preset complétée avant la planification |
| `DriverCabinet.cs` | Extraction d'un pilote `.cab` (`expand -F:*`) |

## Catalogue

Le catalogue n'a pas d'interface documentée : NTLike lit ses pages publiques, une demande à la fois, sans session ni jeton.

- **Forme des pages** : lecture tolérante (identifiants de lignes et de cellules, adresses des fichiers). Une page sans résultat reconnu et sans la phrase « aucun
  résultat » est une erreur `NotUnderstood` avec l'adresse, jamais une liste vide.
- **Fichiers** : seulement en https ou http depuis `microsoft.com` et `windowsupdate.com`, avec l'empreinte SHA-256 publiée, sinon SHA-1 (publiée ou dans le nom).
- **Cache** : `%LOCALAPPDATA%\NTLike\Catalogues\MicrosoftUpdate` ; 6 h pour une recherche, 3 jours pour les fichiers. Une réponse plus ancienne sert quand le
  catalogue est injoignable (`CatalogRead.CacheOnly`).
- **Réponses gardées avec les fichiers** : `ntlike-catalogue.json`, à côté de `ntlike-updates.json`, garde la dernière réponse par type (mise à jour trouvée ou
  absence, date, image qui la contenait déjà ; pour la pile de maintenance, révision à partir de laquelle une image l'a déjà). Un dossier préparé suffit donc sans réseau ni cache.

## Versions réunies dans une source

- `UpdateGroup` réunit les éditions servies par les mêmes mises à jour (24H2 et 25H2, par exemple) et de même architecture. Chaque groupe a sa
  recherche, sa révision la plus ancienne et ses messages, qui nomment les index (`NTL-UPD-027`).
- Les paquets d'un groupe portent ses éditions (`UpdatePackage.Editions`) quand il y en a plusieurs ; `UpdateScheduler` les filtre.
- `UpdateGroup.ServesMedia` désigne le groupe qui met à jour boot.wim et le programme d'installation : la build la plus récente parmi les
  éditions de l'architecture de la première.
- Une édition de version inconnue suit les autres avec un avertissement (`NTL-UPD-026`) ; une édition d'une autre architecture reste à part.
- Support terminé (`WindowsSupport`) : la recherche s'arrête à la dernière mise à jour qui s'intègre, et `NTL-UPD-033` le dit avant tout téléchargement.

## Conseils

- Recherches à la manière de Microsoft (`-Dynamic Cumulative Update for Windows 11 version 24H2 for x64`), puis filtre sur le titre analysé : type, version,
  architecture, préversion.
- Versions activées par un petit paquet (25H2 et 26H2 sur 24H2, 22H2 sur 2004…) : la mise à jour de la base sert si le catalogue ne nomme pas la version.
- Le fichier d'une image ne dit souvent que le build de la base : 19041 pour 2004 à 22H2, 26100 pour 24H2 à 26H2, 22621, 18362. L'ISO d'évaluation de
  Windows 11 25H2, elle, dit 26200 : la version est alors certaine. Sinon `WindowsReleases.Of` rend une étendue (`Candidates`) ; la version la plus récente
  est cherchée d'abord, et le support est celui qui finit le plus tard. `WimImageInfo.InstalledBuild` dit la version exacte : registre de l'image montée
  (`ImageVersionReader`), ou description d'une image téléchargée (`ImageLibrary.BuildOf`). La révision écrite dans le fichier ne permet pas de trancher : elle
  est parfois celle d'une autre version. Le dossier des mises à jour porte ce nom ; un dossier déjà rempli sous un autre nom de la même base sert encore
  (`UpdateTarget.OtherFolderNames`).
- **Édition montée en lecture seule** (`updates list --mount`, `ImageUpdateReader`) : les paquets CBS à l'état 112 jugent chaque type, WinRE et boot.wim compris.
- **Déjà dans l'image** exige une révision suffisante pour la cumulative, une pile couverte par une cumulative connue ou une identité CBS installée de la bonne architecture.
- **Présence à vérifier** conserve la proposition si la seule indication est la date de création de l'image. Le plan la signale par `NTL-UPD-031` et la CLI par `needsVerification`.
  La réponse du catalogue est réutilisable hors ligne. Le verdict est recalculé pour l'édition courante, y compris avec les anciens dossiers.
- **Pile de maintenance** : seulement avant Windows 11 et Server 2022. **Points de contrôle** : livrés avec la cumulative, type `checkpoint`.
- **Images** : `UpdateAdvisor.Targets` se limite aux images que le preset traite (WinRE, `boot.wim`).

## Construction

`IOnlineUpdateResolver.ResolveAsync` rend `Preset` (copie), `Issues` (à insérer dans le plan) et `WrapInputs` (fichiers à venir vus par le plan).

| Mode | Réseau | Utilisé par |
|---|---|---|
| `Offline` | non | aperçu de l'interface, `validate` |
| `Resume` | non | reprise (`build --start-at`) |
| `Search` | recherche | `plan`, `build --what-if`, `export-script` hors de Windows |
| `Download` | recherche et téléchargement | « Appliquer », `build`, `export-script` sous Windows |

- Catalogue injoignable : la dernière réponse, du cache ou du dossier, sert quel que soit son âge ; un avertissement donne sa date (`NTL-UPD-024`). Ce que l'image
  a déjà, ou que le catalogue n'a pas, ne manque donc pas. Sans réponse, les derniers fichiers du dossier de la version servent (`NTL-UPD-024`) ; sans aucun
  fichier, une seule erreur (`NTL-UPD-025`), et la construction peut continuer sans eux.
- Un paquet local ne couvre que ses destinations. Comme dans le plan, seules deux architectures connues et différentes l'écartent.
  `PresetUpdateFiles` lit les dossiers selon `recurse` ; un dossier illisible ici est jugé sur son nom. Pour une cumulative, un fichier doit porter
  le numéro KB de la cible, ou n'en porter aucun et être le seul .msu de son dossier `KB…`. Un point de contrôle ne suffit pas.
  Les fichiers .NET groupés peuvent porter d'autres numéros.
- Un paquet automatique dont le nom ne dit pas le type, mais dont le catalogue connaît la KB, reçoit ce type dans la copie du preset : un .cab du
  programme d'installation va alors dans le support. Non reconnu comme tel, il ne remplace pas la mise à jour en ligne.
- Le plan déduplique chaque chemin par destination, y compris si un dossier et un fichier explicite se recoupent.
- `updates get <source> --output C:\NTLike\Updates` prépare le même dossier pour un poste sans réseau.
- Contenu des fichiers : relu en entier (empreinte) par `Download` et `Resume`, avant l'usage. `Offline` et `Search` se contentent de la taille et de la date
  notées dans `ntlike-updates.json` au dernier contrôle ; si elles ont changé (dossier copié), le fichier est relu une fois par processus, avec son avancement.
- Une reprise dont un fichier manque ou a changé porte l'erreur `NTL-UPD-025` : elle ne télécharge rien et ne prend pas une autre mise à jour.
- Le dossier `Updates` de l'espace de travail est rempli avant la planification : ses fichiers sont vérifiés et utilisés sur place.

## Vérifié, non vérifié

- Vérifié par les tests, sur des pages d'exemple : recherche, pages suivantes, fichiers, erreurs, reprise, empreinte fausse, annulation.
- **Jamais essayé sur le vrai catalogue** : identifiants des éléments HTML, numérotation des pages, champ `sha256`, recherche par identifiant (GUID), tri par date.
  Un écart se traduit par une erreur avec l'adresse, à corriger dans `CatalogPageParser`.
- Les titres viennent de la documentation de Microsoft : la forme simplifiée affichée par Windows Update ne s'applique pas au catalogue.

## Limites

- Les dossiers `KB…` remplacés ne sont supprimés que par `ntlike updates cache --clear` ou « Vider » : un preset peut encore les citer.
- L'interface lit l'inventaire CBS de l'édition déjà montée. Sans montage, ni `--mount` dans la CLI, la présence est déduite de la révision et des dates.
