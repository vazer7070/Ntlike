# Module W : image à jour en une étape

Une composition décrit une image une fois (système, version, éditions, langues, mises à jour, preset, résultat) ; la même demande la construit, puis la
refait quand son éditeur publie quelque chose. Code : `src/Ntlike.Core/Compose/`, commandes `src/Ntlike.Cli/Commands/Compose/`, onglet « Image à jour »
de la page « Télécharger » (`docs/dev/ui/downloads.md`). Tests : `tests/Ntlike.Core.Tests/Compose/`, `ComposeCommandTests`, `ComposeViewModelTests`,
`CompositionsTests`, `tests/EndToEnd/Test-Compose.ps1`.

## Chemin d'une demande (`Composer.BuildAsync`)

1. **Contrôles** : définition, preset, ordinateur capable de construire, essai possible s'il est obligatoire. Rien n'est encore lu ailleurs.
2. **Regard** (`LookAsync`) : catalogues de l'éditeur et du catalogue Microsoft Update, contenu de l'image gardée. Il rend raisons, fichiers à recevoir,
   place et durée. `--if-newer` s'arrête ici quand rien n'a changé.
3. **Mots de passe à saisir** : demandés avant le téléchargement, par un plan d'essai. Pas pour Linux, dont le plan demande l'image.
4. **Téléchargement** par `ImageDownloader`, avec sa reprise.
5. **Plan** : `CompositionPlanner.Adapt` complète une copie du preset ; `PlanBuilder` ou `LinuxPlanBuilder` fait le reste ; `Complete` ajoute copie,
   contrôle, essai, puis mise en place.
6. **Exécution** par `PlanExecutor`, avec le journal et la reprise de toutes les constructions (`BuildJournals`, `BuildResume`).

Un seul avancement : `Meter` donne au téléchargement et à chaque étape sa part du temps, et ne recule pas.

## L'image précédente reste en place

- Tout s'écrit dans `<résultat>.nouveau`, à côté du résultat, donc sur le même volume : le remplacement n'est qu'un renommage.
- L'ISO (`output.createIso`) et le disque virtuel d'un preset s'y écrivent aussi, quel que soit le résultat ; `compose:place` les met à la place que
  dit le preset (`Staging.Places`), ou à côté de l'image sans chemin.
- `compose:check` lit le journal (étapes, mises à jour), puis relit la nouvelle image (`CompositionExpectation`). Une autre édition que celles
  demandées, une autre architecture, un build d'avant l'image de départ ou d'avant la mise à jour cumulative choisie (`ChosenLevel` : build écrit,
  ou titre que le catalogue donne au numéro KB), une langue demandée qu'aucune édition n'a, un résultat sans image d'installation lisible arrêtent
  tout ; les autres défauts trouvés sont des avertissements. Une langue n'est absente que si aucune édition ne l'a (`LacksLanguage` : une édition
  par langue avec `languages.layout`). La langue par défaut d'un téléchargement, que personne n'a demandée, ne donne qu'un avertissement. Une
  édition que le preset change (`settings.edition`) n'est pas comparée.
- L'échec d'une étape que le plan tolère (`FailurePolicy.Continue`, donnée par `CheckCompositionAction.Tolerated`) n'arrête rien : avertissement du
  rapport, gardé dans `CompositionState.Warnings`, et la demande répond « construite ».
- Une mise à jour absente n'arrête que si la composition l'a choisie (`CheckCompositionAction.Updates`) : un paquet du preset « non applicable », un
  composant (Defender, winget) refusé restent des lignes du rapport.
- `compose:trial` l'essaie. Un essai en échec, ou impossible alors qu'il est obligatoire, arrête avant toute publication. Un essai « à regarder »
  publie l'image : avertissement, ligne d'information du rapport, `CompositionState.Trial = Review`.
- La publication (FOG, WDS) vient ensuite, et `compose:place` en dernier de ce qui est à NTLike ; une commande de l'utilisateur en échec après elle n'y change rien.
- Une publication en échec (serveur éteint, partage plein) arrête `compose:place` : l'image d'avant reste, `Pending` aussi, et la demande suivante
  refait cette publication seule (raison « Publication à refaire. »), puis met l'image en place.
- Scripts WDS : la nouvelle image entre d'abord sous un autre nom ; l'ancienne n'est retirée qu'ensuite. WDS refuse deux fichiers du même nom.
- Une image `.wim`, `.esd` ou `.swm` du disque est copiée ou convertie dans `Temp\composition\<nom>.wim` (`BuildRequest.WorkingImagePath`, étapes
  `install.copy` et `install.convert`) : le fichier de départ n'est jamais écrit et garde ses éditions, où qu'il soit, et rien n'est écrit dans
  `Output` sous son nom. Seul un résultat qui prendrait la place du fichier de départ est refusé (`NTL-CMP-012`, `ReplacesSource`).
  `Temp\composition` est supprimé en dernier (`compose:release`), après les commandes de l'utilisateur, sauf si un script d'import WDS le nomme.
- Une image seule ne donne ni dossier ni ISO (`NTL-CMP-012`, dès `PrepareAsync` : `compose check` et la page le disent) : elle n'a ni programme
  d'installation ni boot.wim.
- L'emplacement n'est pas dans l'empreinte : `CompositionCheck` compare celui d'aujourd'hui à `state.Path` (`CompositionPlanner.IsAt`, extension
  mise à part) et donne « Nouvel emplacement » comme raison de construire. L'image est refaite là, pas copiée : l'état ne connaît pas les
  autres fichiers (rapport, ISO ou disque du preset, fichiers Linux).
- Un fichier qui n'est plus celui de NTLike (taille ou date changée) est comparé à ce qui est demandé (`CompositionCheck.IsAnother` : éditions,
  langues) : l'image d'une autre composition au même emplacement n'est jamais dite à jour. `NTL-CMP-106` nomme cette autre composition. Quand
  cette autre a construit là (`CompositionCheckOptions.IsShared`), le fichier n'est pas celui de la composition même avec ses éditions et ses langues.
- Un fichier de définition illisible n'est pas omis : `CompositionStore.ListUnreadable` et `FindUnreadable` le rendent avec l'erreur de lecture.
  `compose list` et la page l'affichent, `show`, `check`, `set` et `build` disent « Composition illisible », `build --all` finit par un code non
  nul. Ni `compose set` ni la page (« Une définition illisible porte ce nom. ») ne le remplacent par une composition neuve ; `compose delete`
  l'oublie (`CompositionStore.Delete(UnreadComposition)`).
- Le build que le preset fige vaut pour une composition aux dernières mises à jour (`CompositionPlanner.WithPresetBuild`, appliqué dès
  `PrepareAsync` : image de départ, recherche, empreinte) ; une composition qui choisit garde son choix. `NTL-CMP-107` dit lequel est retenu,
  en avertissement quand l'image gardée est au-delà du build figé. Gardée par une version qui écartait ce build, l'image est refaite avec la
  raison « Build figé par le preset » (`CompositionCheckOptions.FrozenBuild` : l'empreinte gardée est celle de la composition telle qu'écrite).
  `updates.online.enabled` et `bootImage.*` du preset restent remplacés par la composition.
- Le résultat WIM est un seul fichier : `Adapt` ôte le découpage du preset (`output.splitImage`), qui reste pour un dossier ou une ISO.
- Un dossier produit remplace tout ce que contient sa place : `OccupiedFolder` refuse un dossier qui n'est pas l'image gardée, ou qui a changé depuis.
- Le rapport porte le nom de la composition (`BuildContents.ReportName`) : deux compositions qui partagent un preset gardent chacune le leur.

## À jour ou non

Jamais une date. Une image est à refaire si :

- sa définition ou le contenu du preset a changé (`Composition.Fingerprint` ; ni le nom, ni l'essai, ni l'emplacement) ;
- l'image de départ publiée n'est plus la même (`CompositionBase.Id`). Avec un build choisi, par son numéro ou par un numéro KB (`ChosenLevel`), un
  support refait au-delà de ce build n'en est pas une, et la construction part du support le plus récent qui ne le dépasse pas : celui du
  catalogue, sinon celui qui est encore dans la bibliothèque (`Images`). `NTL-UPD-039` ne reste que s'il n'y en a plus ;
- une mise à jour publiée n'est pas dans l'image. `ImageUpdateReader` lit ses paquets ; une ISO qui n'est plus lisible donne `NTL-CMP-102` et sa liste de
  construction compte. La cumulative se lit dans l'image ; une autre, qui n'y laisse pas toujours de trace, ne compte que si la prochaine
  construction l'ajouterait (`Wanted`) : ni le programme d'installation d'un fichier .wim, ni un paquet que le preset donne déjà ;
- Linux : un paquet installé a une version plus récente dans ses dépôts. Ceux que leur dépôt retenait déjà à la construction ne comptent pas ;
- le fichier gardé est absent ou n'est plus celui de NTLike (`FileStamp`).

Un catalogue muet est une erreur (`Unreachable`, code 8), jamais « rien de nouveau ». Celui qui répond ne pas avoir le build ou le numéro KB
choisi refuse la composition (`NTL-CMP-006`, code 3) : attendre n'y changerait rien.

## Reprise

`CompositionState.Pending` désigne la construction arrêtée. Elle continue si la définition, l'image de départ et les mises à jour cherchées sont les mêmes ;
sinon elle est abandonnée et tout recommence. Arrêtée au contrôle, elle est refaite en entier. Renommer la composition la fait aussi recommencer : son
emplacement est dans les premières étapes. Une autre construction interrompue dans l'espace de travail refuse la demande (`NTL-EXEC-009`).

Image à jour avec `--if-newer` : la construction arrêtée de cette composition (refaite sans besoin, puis coupée ou en échec) est abandonnée, son
dossier `.nouveau` supprimé et `Pending` effacé (`LeaveStoppedAsync`). Elle ne refuse plus les autres compositions la nuit suivante.

Le journal porte le nom de la composition (`BuildJournal.Composition`) : « Reprendre » de la page « Appliquer » et `ntlike build --resume` la
rendent à `Composer.BuildAsync`. Refait depuis le preset seul, le plan n'aurait ni les mises à jour, ni le contrôle, ni l'essai. Le journal d'une
version qui ne l'écrivait pas revient à la composition dont `Pending.BuildId` est le sien (`CompositionStore.OwnerOf`).

## Durée annoncée

Celle de la dernière construction de la composition, sinon de la dernière réussie de l'espace de travail (`IsMeasured`), sinon une estimation par étape.

## Fichiers

`<espace>\Compositions\<nom>.composition.json` (définition, modifiable à la main) et `<nom>.etat.json` (image gardée). `CompositionStore` seul les écrit.
Ils ne contiennent aucun secret : un preset est désigné par son chemin.

## Étendre

- Un choix de plus : propriété de `Composition`, `Validate`, `Adapt`, option de `ComposeDefinitionSettings`, champ de l'onglet. Il entre de lui-même dans l'empreinte.
- `ComposeServices` réunit ce dont `Composer` a besoin ; `Composers.Create` (ligne de commande) et `Compositions` (application) le remplissent.
- Codes : `ComposeIssueCodes`, `NTL-CMP-001…` et `101…`.

## Sources

Seules les adresses publiées par Microsoft et par les distributions servent : catalogues de l'outil de création de support, pages d'évaluation, catalogue Microsoft Update.
L'ordre d'intégration est celui de « Update Windows installation media with Dynamic Update » (learn.microsoft.com). Rien n'assemble de fichiers UUP.
