# Module N : packs de pilotes des constructeurs

Trouver le pack de pilotes d'un modèle chez Dell, HP ou Lenovo, le télécharger, l'extraire et l'ajouter à l'image, aux images de démarrage ou au serveur
FOG. Le code est dans `src/Ntlike.Core/Downloads/Drivers/`, les tests dans `tests/Ntlike.Core.Tests/Downloads/Drivers/`.

| Fichier | Rôle |
|---|---|
| `Catalog/Data/driver-catalogs.json` | Constructeurs : adresse et format du catalogue, domaines, autres noms, signataires, paramètres d'extraction, codes de sortie |
| `DriverPack.cs`, `DriverPackOs.cs` | Modèles ; système d'un pack (`11 24H2`, `PE 11`) lu dans les écritures des constructeurs |
| `DriverCatalogParser.cs`, `DriverPackCatalogClient.cs` | Lecture des trois formats, cache |
| `DriverPackFinder.cs`, `ComputerIdentity.cs` | Recherche par texte, nom ou identifiant ; choix de la version ; identité de cet ordinateur |
| `DriverPackStore.cs`, `ProgramSignature.cs` | Téléchargement, contrôle, extraction, dossier `Drivers\<constructeur>\<modèle>\<système>` |
| `DriverPackResolver.cs` | `drivers.packs` et `fog.modelDrivers.models[].pack` : copie du preset complétée avant la planification |

## Catalogues

| Constructeur | Adresse | Forme |
|---|---|---|
| Dell | `downloads.dell.com/catalog/DriverPackCatalog.cab` | `DriverPackManifest` ; chemins relatifs à `baseLocation` ; modèles par `systemID` |
| HP | `hpia.hpcloud.hp.com/downloads/driverpackcatalog/HPClientDriverPackCatalog.cab` | `SoftPaqList` et `ProductOSDriverPackList` reliés par `SoftPaqId` ; modèles par `SystemId` |
| Lenovo | `download.lenovo.com/cdrt/td/catalogv2.xml` | `ModelList/Model`, une balise `SCCM` par système ; modèles par type de machine |

- **Lecture tolérante** : éléments cherchés par nom sans espace de noms ni casse ; une entrée incomplète est écartée, les autres restent. Un fichier
  illisible ou sans aucun pack est une erreur de ce catalogue seulement, jamais une liste vide.
- **Adresses** : un pack hors des domaines du constructeur, ou autrement qu'en https, est écarté.
- **Cache** : `%LOCALAPPDATA%\NTLike\Catalogues\Pilotes`, un jour. Une copie plus ancienne sert quand le constructeur est injoignable.

## Choix

- **Modèle** : identifiants d'abord (SKU Dell, carte mère HP, quatre premiers caractères du type Lenovo), puis nom exact, puis nom qui contient tous les mots,
  entiers (`G1` ne donne pas `G10`) : ce nom approchant sert avec un avertissement (`NTL-DRV-031`). Plusieurs modèles pour un nom : erreur `NTL-DRV-030`,
  sauf s'ils partagent la même archive.
- **Système** : celui de l'image, sinon le plus proche avant (24H2 puis 23H2, Windows 11 puis 10), sinon le premier après ; un écart est dit (`NTL-DRV-026`).
  Plusieurs éditions : la plus ancienne. Windows Server reçoit les pilotes du Windows client de même génération.
- **Images de démarrage** : pack Windows PE du modèle, sinon celui du constructeur ; s'il n'en a pas, ou si le catalogue n'est pas lu alors que
  le pack Windows du modèle est là, `NTL-DRV-027`. `osVersion` impose un seul pack à toutes les images.

## Extraction

- `.cab` : `expand.exe`. `.zip` : sans programme. `.exe` : le programme du constructeur, **seulement** si l'empreinte est juste, la signature Authenticode valide
  (`Get-AuthenticodeSignature`) et l'organisation du certificat celle du constructeur. Le fichier reste ouvert en lecture du contrôle au lancement : il
  ne peut pas être remplacé entre les deux.
- Sans fenêtre, 30 minutes au plus ; le résultat doit contenir un `.inf`. L'archive est supprimée ensuite.
- Un `.exe` d'un autre constructeur n'est jamais lancé.
- Deux packs de mêmes constructeur, modèle et système : le second va dans `<système> (3f2a)`, suffixe tiré de son adresse. L'archive reçue porte toujours ce suffixe.
- Un dossier supprimé à la main rend son nom, même si sa note est restée. Un dossier présent, une note illisible ou une note qui désigne un dossier présent
  le gardent.

| Constructeur | Paramètres | Codes acceptés |
|---|---|---|
| Dell | `/s /e=<dossier>` | 0, 2 |
| HP | `/s /e /f <dossier>` | 0 |
| Lenovo | `/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /DIR=<dossier> /Extract="YES"` | 0 |

## Construction

`IDriverPackResolver.ResolveAsync` suit le même contrat que `IOnlineUpdateResolver` et ses modes ([module M](m-online-updates.md)).

- **Pack déjà extrait** : il sert sans lire le catalogue s'il est sûrement celui du modèle (identifiant, ou même nom sans identifiant contraire) et du système ;
  `latest` cherche plus récent à chaque fois. Une adresse sans empreinte accepte l'extraction la plus récente de cette adresse, sans changer sa note ;
  l'inverse, une empreinte demandée et une extraction qui n'en a pas, télécharge de nouveau.
- **Sinon le catalogue décide**. S'il ne donne rien, les packs extraits servent, même d'un nom approchant.
- **Catalogue injoignable** : sa dernière copie sert, avec sa date (`NTL-DRV-029`).
- « FOG, envoyer maintenant », `fog drivers` et `fog publish` ne prennent que les packs des modèles de FOG.

## Packs sur le disque

`DriverPackShelf.Read` donne les packs extraits d'un dossier : taille, révision, dernier emploi, remplacé ou non. Le dernier emploi est la date de
la note du pack, renouvelée à chaque construction ou recherche qui s'en sert. `Unused(packs, presets)` : ceux qu'aucun des presets donnés ne demande.
`Delete` refuse un dossier hors de la racine, puis supprime le pack et sa note. Page : « Par modèle » ; commandes : `drivers packs list`,
`delete`, `prune`.

## Interface

`DriverPackSearchViewModel` (recherche, système, « Ce PC », modèles de FOG, pack hors catalogue) sert à l'onglet « Par modèle » (`DriverPacksViewModel`) et à la
boîte « Pack de pilotes » (`IDriverPackPicker.PickAsync`), que la page FOG ouvre pour un modèle.

## Vérifié, non vérifié

- Vérifié par les tests, sur des catalogues d'exemple et un serveur local : lecture, champs absents, fichier abîmé, cache, choix, empreinte fausse, signature
  refusée, extraction simulée, délai dépassé, construction.
- **Taille** : celle du catalogue est montrée ; elle n'est contrôlée que sans SHA-256 ni SHA-1, car son unité n'est pas confirmée.
- **Jamais essayé avec les vrais fichiers** : aucun catalogue ni pack n'a été téléchargé.
- **Dell** : structure et extraction documentées par Dell ; non confirmés : valeurs d'`osCode`, `Cryptography/Hash`, `size`, `dateTime`, `dellVersion`, code 2,
  packs Windows PE sans modèle.
- **HP** : noms des éléments (`Url`, `SHA256`, `MD5`, `Size`, `SystemName`, `DateReleased`) et paramètres d'extraction connus par des tiers.
- **Lenovo** : `Types/Type` et `/Extract="YES"` non confirmés ; les autres paramètres sont ceux d'Inno Setup.
- **Certificats** : organisations des signataires (Dell, HP, Lenovo) non confirmées ; un écart refuse le pack, à corriger dans `driver-catalogs.json`.
- **Identité** : valeurs du registre (`HARDWARE\DESCRIPTION\System\BIOS`) jamais lues sur un vrai poste de ces constructeurs.

## Limites

- Les packs `.msi` ne sont pas pris en charge. Un `.exe` ne s'extrait que sous Windows.
- Dell ne donne pas la version de Windows : un pack « Windows 11 » vaut pour toutes ses versions.
- Un pack aux chemins de plus de 260 caractères dépend du programme du constructeur.
- Un pack remplacé par un plus récent reste dans `Drivers` jusqu'à sa suppression.
