# Module V : conversion d'images et constructions à la suite

Fichiers d'image traités sans preset, plusieurs sources dans un support, liste de constructions. Le code est dans `src/Ntlike.Core/Conversion/`, les scripts
dans `src/Ntlike.Core/Templates/Conversion/`, l'interface dans `{Services,ViewModels}/Conversion` et `Views/Conversion`, les commandes dans
`src/Ntlike.Cli/Commands/{Conversion,Queue}/`.

## Une demande, un plan

| Type | Rôle |
|---|---|
| `ConversionSourceReader.Read(chemin)` | Lit ISO, dossier de support, WIM, ESD, SWM (n'importe quelle partie), VHD et VHDX, sans DISM ni droits d'administrateur |
| `ConversionRequest` | Sources, éditions du résultat dans l'ordre (`ConversionEdition(Source, Index)` et ses nouveaux textes), résultat, format, options |
| `ConversionPlanner.BuildPlan` | Plan ordinaire : exécuté par `IPlanExecutor`, exporté par `PowerShellScriptExporter` |
| `ConversionNames` | Extension et résultat, nom proposé, noms rendus uniques |
| `LinuxConversion` | Une image Linux : un preset sans changement, construit par le moteur Linux ; un disque est copié octet pour octet (`ntl_image_copy`), sans être ouvert |

- Convertir, changer des éditions et réunir des sources sont la même demande. Une source et toutes ses éditions : conversion. Destination égale à la source :
  changement sur place. Plusieurs sources : réunion.
- Dans un texte de `ConversionEdition`, null garde la valeur de la source et une chaîne vide la retire.
- `ConversionPlanner.IsConversion` reconnaît le plan dans le suivi commun.

## Étapes

| Étape | Script | Rôle |
|---|---|---|
| `convert:sources` | `OpenSources.ps1` | Monte en lecture seule, retrouve l'image lue (identifiant et nombre d'éditions), lit l'état de sysprep d'un disque ; ouvre la portée |
| `convert:media` | `CopyMedia.ps1` | Copie le support choisi sans son image, puis `ei.cfg` et `PID.txt` ; sur place, ils prennent leur place avec l'image, dans `convert:finish` |
| `convert:copy`, `convert:edition-N`, `convert:capture-N` | `CopyImage.ps1`, `Export.ps1`, `Capture.ps1` | Copie telle quelle, `/Export-Image` ou `/Capture-Image` |
| `convert:information` | `Information.ps1` | Noms, descriptions et identifiants, dans le XML de l'image |
| `convert:split` | `Split.ps1` | `/Split-Image` |
| `convert:verify` | `Verify.ps1` | Relit nombre, noms, numéros, architecture, build, tailles, puis la table d'intégrité |
| `convert:disk` | celui du disque virtuel d'une construction | VHDX qui démarre |
| `convert:finish` | `Replace.ps1` ou `ReplaceFolder.ps1` | Ferme les sources et met le résultat à sa place |

- **Disque hors connexion** : Windows y laisse un disque attaché selon sa stratégie, ou si un disque de même identifiant est déjà là. `OpenSources.ps1` le
  met en ligne ; si Windows refuse, l'erreur le dit.
- **Rien d'incomplet ne reste** : le résultat naît dans `<destination>.ntlike`, sur le même volume, et prend sa place par un changement de nom. Ce qu'il remplace
  attend à côté, dans `<destination>.ntlike-ancien`, avec la liste de ce qui bouge (`ntlike-liste.json`, écrite avant le premier déplacement) et une marque
  quand tout est en place (`ntlike-complet`) : l'annulation, un échec ou la conversion suivante y retrouvent l'original (`Aside.ps1`, `Recover.ps1`), toujours
  avant d'effacer le dossier de travail. L'effacement de l'ancien n'est plus qu'un avertissement s'il échoue. Un ISO et un disque remplacent l'ancien d'un
  seul geste. Ce qu'une conversion tuée a laissé monté est fermé au début de la suivante.
- **Jeu découpé** : seules les parties nommées d'après le résultat sont remplacées ; une copie du jeu, qui a le même identifiant, reste. Les parties d'une
  autre image au même nom arrêtent le plan sans `--force`, et sont nommées dans la confirmation (`FindForeignParts`). DISM refuse (code 87) de
  découper une image qui tient dans une partie : elle est cette partie, copiée ou renommée.
- **Une image n'est jamais modifiée sur place** : supprimer une édition est exporter les autres, dans l'ordre voulu.
- **Deux noms** : une image traduite a un nom (`NAME`), celui des scripts, et un nom montré (`DISPLAYNAME`), celui de DISM. `ConversionImage.Info` garde le
  premier ; `ConversionImage.AsShown()` rend l'édition comme DISM (`Name` montré, `ImageName` écrit) aux essais, à la file et à `compose`.
- **Noms** : l'édition dont le nom est déjà pris reçoit un nom provisoire, puis le bon. Avec un nom provisoire (`/DestinationName`), DISM efface le nom montré
  (`DISPLAYNAME`) : il est réécrit aussi. DISM ne sait changer ni le nom montré, ni la description montrée, ni l'identifiant : `WimContainer.cs` réécrit le XML
  à la fin du fichier provisoire. Il est compilé par `Add-Type`, donc en C# 5.
- **Table d'intégrité** : DISM l'écrit quand il exporte ou découpe. `WimContainer.AddIntegrity` l'ajoute à une image seulement copiée qui n'en a pas
  (celles de Microsoft, le plus souvent), par blocs de 10 Mio ; `CheckIntegrity` relit tout le résultat, image gardée d'un support comprise. Changer un
  nom garde la table : elle ne couvre pas le XML.
- **Édition qui démarre** (`boot.wim`, `Winre.wim`) : une copie garde l'en-tête, donc la marque. L'édition qui démarrait dans sa source
  (`ConversionSource.BootIndex`) est exportée avec `/Bootable`, une seule fois. Un ESD ne démarre pas : jamais de `/Bootable` avec `recovery`. Un jeu
  découpé perd la marque, et l'image rassemblée ne la retrouve pas ; la relecture (`Verify.ps1`) ne la contrôle pas.
- **Source changée** depuis la lecture : refusée avant toute écriture.
- **Lettre d'un disque virtuel** : Windows la donne un instant après le montage, et refuse une demande faite entre-temps. `OpenSources.ps1` la redemande
  pendant cinq secondes ; sans lettre, l'erreur dit pourquoi.
- **Copie plutôt qu'export** quand rien ne change ; un WIM se découpe sans copie intermédiaire. Un ESD repasse par la compression `recovery`.
- **Place** : `DiskSpaceNeed` de chaque étape, contrôlé comme pour une construction. Aucune durée n'est annoncée : elle dépend de la machine.

## Support réuni

- `boot.wim` et `sources` viennent du support dont `sources\setup.exe` a la plus haute version (`ChooseMedia`), ou de celui qui est choisi.
- `ei.cfg` : `EditionID` est vidé, comme sur un support en volume ; `PID.txt` est retiré. Un support réuni sans `ei.cfg` en reçoit un, sans `EditionID` :
  sans lui, Setup prend d'abord la clé du micrologiciel (KB 2796988). Pas encore essayé sur un PC qui a une telle clé. Un fichier de réponses l'emporte
  sur les deux : il est copié tel quel et signalé (`NTL-IMG-104`).
- Un Setup x86 installe x86 et x64 ; un Setup x64 n'installe pas x86 (`NTL-IMG-101`).
- Microsoft décrit plusieurs éditions et plusieurs architectures dans une image, pas plusieurs versions : rien trouvé, d'où `NTL-IMG-106`. WDS importe
  chaque édition d'un WIM comme une image à part ; FOG prend une édition par le kit de capture.

## Liste de constructions (`BuildQueue`)

- Un fichier JSON par utilisateur, `%APPDATA%\NTLike\constructions.json`, commun à la fenêtre et à `ntlike queue`. `.verrou` protège une écriture ;
  `.encours` réserve l'exécution à un seul programme.
- Chaque construction a son espace de travail : `<espace>\Liste\<preset>`. Elle a donc son montage, son journal et son rapport. Un espace dont le dossier
  `Output` contient déjà un fichier n'est pas repris, même si sa construction n'est plus dans la liste.
- Les éditions sont retenues par nom et identifiant : `FindIndexes` les retrouve si la source a été renumérotée.
- `BuildQueue.FindShared` trouve les fichiers que plusieurs constructions écriraient, image Linux comprise : elle est lue pour connaître ses résultats.
- Une construction laissée en cours par un programme tué est montrée annulée (`LoadCurrent`) et notée ainsi au lancement suivant ; son journal interrompu est
  abandonné avant de recommencer.

## Codes

`NTL-IMG-001` à `110`, dans `docs/presets.md`, section « Conversion d'images ».

## Essais

- `ConversionTestKit` : images réelles de `TestData/Conversion` (faites par wimtools, sur la machine de développement seulement) et un faux DISM, plus strict que le
  vrai : ajout à la fin, nom déjà pris, ESD, découpage. Les scripts exportés s'exécutent avec `pwsh`.
- Deux DISM signés par Microsoft, 10.0.15063 et 10.0.26100 (celui du kit de déploiement, de la famille de la machine d'essai), lancés sous Wine le 31 décembre 2026
  sur de petites images, font de même : `/Export-Image` accepte deux fois la même édition et un nom déjà pris, garde tailles et nombres de fichiers, retire le nom montré avec
  `/DestinationName`, garde la marque de démarrage même sans `/Bootable`, ESD compris, et accepte `recovery` pour un `.wim` ; `/Split-Image` donne le même identifiant à
  toutes les parties, y écrit toutes les éditions, retire la marque de démarrage et refuse (code 87, 6.3.9600 aussi) une image qui tient dans une partie ;
  `/Get-ImageInfo` lit la première partie seule, et un WIM entier nommé `.swm`. `/CheckIntegrity` refuse un fichier
  dont un octet a changé (code 112). `/List-Image` ne fait que lire l'image ; `Get-WindowsImageContent` l'ouvre en écriture et échoue sur une ISO.
- `tests/EndToEnd/Test-Convert.ps1`, mode `convertir` de l'essai complet : tout avec le vrai DISM. Variante **leger** réussie le 1er janvier 2027
  sur Windows Server 2025 (107 contrôles, 12 min, avec le `boot.wim` de Windows 11 25H2) ; **complet** jamais lancée : ESD, image d'installation entière, disque virtuel,
  capture, ISO en résultat. Ses lectures qui se passent de DISM
  (en-tête d'un fichier WIM, `ei.cfg`, programmes lancés par une conversion) sont dans `TestConvertTests`.

## Limites

- Une image .wim ou .esd seule est modifiée sur place par une construction : deux constructions de la liste sur le même fichier s'enchaînent.
- Un disque chiffré par BitLocker ou un disque vide est refusé : son Windows ne se lit pas.
- Une source n'est pas gardée ouverte : un ISO déjà monté par l'utilisateur sert tel quel et reste monté.

## Sources

- Windows Setup Supported Platforms and Cross-Platform Deployments ; Create a WIM for multiple architecture types using DISM ; Append, apply, and export volume images
  with a WIM file ; Windows Setup Edition Configuration and Product ID Files (learn.microsoft.com).
