# Module J — Inventaire d'une image

Ce module lit le contenu réel d'une image montée (services, tâches, applications système, paquets, pilotes, fichiers,
registre) directement dans ses fichiers et ses ruches. Lecture seule : ni DISM, ni `reg load`, ni droit d'administrateur
pour les ruches ; il fonctionne aussi sous Linux, sur un dossier qui contient les fichiers d'une image.

## Fichiers

| Emplacement (`src/Ntlike.Core/Inventory/`) | Contenu |
|---|---|
| `IImageInventory.cs`, `ImageInventoryModels.cs` | Contrat et modèles. |
| `OfflineImageInventory.cs` | Implémentation. |
| `Hives/**` | Lecteur de ruches (format REGF) et de leurs journaux de transactions. |
| `ImageHives.cs` | Ruches d'une image, clés désignées « en ligne », jeu de contrôle courant, liens du registre. |
| `ImageFileTree.cs` | Fichiers de l'image : casse indifférente, liens jamais suivis, chemins qui sortent de l'image refusés. |
| `IndirectStringResolver.cs`, `PeStringTable.cs` | Textes désignés par une ressource (`@x.dll,-100`, `@x.inf,%nom%`). |
| `ScheduledTaskReader.cs`, `SystemAppReader.cs`, `DriverStoreReader.cs` | Tâches, applications système, pilotes. |
| `ImageDependencyFacts.cs`, `DependencyFactsReader.cs` | Faits dont `DependencyGraph` tire les liens. |

Tests : `tests/Ntlike.Core.Tests/Inventory/**` (`HiveBuilder` et `PeBuilder` écrivent les fichiers lus).

## API

`IImageInventory` prend la racine de l'image (dossier de montage) à chaque appel ; les ruches et fichiers sont refermés avant
le retour, rien ne gêne le démontage. L'instance peut être partagée. Une lecture des ruches attend la fin de la commande DISM qui lit ou démonte la même
image (`ImageTurn`) ; une lecture des fichiers n'attend pas.

| Membre | Source |
|---|---|
| `GetServicesAsync` | `Services` du jeu de contrôle courant ; pilotes compris (`IsDriver`). Une clé sans `Type` n'est pas un service. |
| `GetTasksAsync` | `Schedule\TaskCache` et `Windows\System32\Tasks`. |
| `GetSystemAppsAsync` | `Windows\SystemApps`, dossiers voisins et `InboxApplications`. |
| `GetPackagesAsync` | `Component Based Servicing\Packages` ; `IsInstalled` : état 112 ; `Kb` : article du manifeste `servicing\Packages\*.mum`, pour les seuls paquets de mise à jour. |
| `GetDriversAsync` | Base `DriverDatabase` des ruches `DRIVERS` et `SYSTEM` (Windows 11 la partage : les pilotes de démarrage sont dans `SYSTEM`), complétée par les INF de `DriverStore\FileRepository`. |
| `ListFolderAsync`, `MeasureAsync` | Fichiers de l'image, chemins relatifs à la racine. |
| `ReadRegistryKeyAsync` | Clé « en ligne » : `HKLM`, `HKCR`, `HKU\.DEFAULT`, `HKCU` (utilisateur par défaut). |
| `ReadDependenciesAsync` | `DependOnService` et `DependOnGroup`, programmes des services et des tâches (classes COM suivies), `AppxManifest.xml` de `WindowsApps` et `SystemApps`, `servicing\Packages\*.mum`. |
| `ResolveTextAsync` | Texte d'une ressource, dans la langue de l'image. |
| `GetHivesAsync` | Ruches présentes, taille et état. |

`GetServicesAsync` et `GetPackagesAsync` lèvent `FileNotFoundException` si leur ruche manque ; les autres listes sont vides.

`RegistryHive.Open(chemin)` lit une ruche isolée : `OpenKey`, `RegistryHiveKey.EnumerateSubKeys`, `GetValue`, `GetString`,
`GetNumber`.

## Ruches

- Listes `lf`, `lh`, `li`, `ri`, grandes valeurs (`db`), valeurs courtes, noms compressés ou UTF-16.
- Une ruche non fermée est complétée **en mémoire** par ses journaux (`.LOG`, `.LOG1`, `.LOG2`, entrées `HvLE` vérifiées par
  leur empreinte) : `State` vaut `Recovered`, ou `Dirty` si aucun journal ne convient. Le fichier n'est jamais modifié.
- Une cellule abîmée est ignorée et comptée (`DamagedCells`). Tailles, profondeurs et boucles sont bornées : une ruche
  hostile ne bloque pas la lecture.
- Une ruche chargée par `reg load` est verrouillée : l'ouverture échoue avec `IOException`.

## Textes

Le satellite `.mui` est cherché dans les langues de l'interface de l'image, puis en anglais ; le fichier lui-même vient ensuite.
`ResolveTextAsync` rend null si la ressource est introuvable ; un texte ordinaire est rendu tel quel.

## Tâches planifiées

Dans une image Windows 11 25H2, `System32\Tasks` ne contient que des dossiers : les définitions XML y sont créées au premier
démarrage. Les tâches viennent alors du registre :

- `Actions` : commandes et classes COM décodées ;
- `Triggers` : seul l'état actif ou non est décodé (bit `0x400000` à la position 40) ;
- `Boot`, `Logon`, `Maintenance` : déclenchement au démarrage, à l'ouverture de session, pendant la maintenance.

`HasDefinitionFile` distingue les deux cas.

## Vérification sur une image réelle

`RegistryHiveTests.RealHives_GiveTheServicesSeenByWindows` compare services, types et modes à la liste donnée par Windows,
si la variable `NTLIKE_REAL_HIVES` désigne un dossier qui contient `ruche-SYSTEM` et `services.txt` ; ignoré sinon. Résultat
sur Windows 11 25H2 : listes identiques, aucune cellule abîmée.

## Limites

- `ImageCbsPackageInfo.IsPermanent` indique une sous-clé `Owners` ; dans l'image examinée, tous les paquets en ont une.
- `MeasureAsync` compte un fichier à plusieurs noms (liens physiques de `WinSxS`) pour chaque nom.
- Un manifeste `.mum` ou `AppxManifest.xml` illisible est ignoré ; `UnreadPackages` et `UnreadApps` les comptent. Aucun schéma public ne décrit
  `.mum` : les éléments sont cherchés par leur nom, sans tenir compte de l'espace de noms.
- Les horaires des tâches connues du seul registre ne sont pas décodés.
- Les noms `ms-resource:` des applications système ne sont pas lus dans `resources.pri` : une table donne les plus courants.
