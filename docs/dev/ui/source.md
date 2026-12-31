# Accueil, Source, Espace de travail

## Décisions

- Une page ouvre une image par le message `OpenSourceRequest(chemin)` ; elle n'écrit pas `Session.SourcePath` elle-même.
- Un travail long mené par une autre page (téléchargement) apparaît dans la barre d'état s'il est enregistré comme
  `IBackgroundActivity`. Un clic ouvre la page `PageTypeName`.
- Le nom de version (« Windows 11 25H2 ») vient de `WindowsReleases.Of`. Le fichier ne dit que la base (« Windows 11 24H2 à 26H2 ») : la version exacte vient
  du registre une fois l'image montée, ou de la description d'une image téléchargée. Une build inconnue s'affiche telle quelle.
- Seul ce que Windows ne peut pas faire est une erreur. Un espace de travail à la racine d'un disque ou dans un dossier
  système est un avertissement.
- Une image montée en lecture seule est démontée sans question. En lecture-écriture, l'abandon des modifications est confirmé.
- L'export d'une image montée n'est confirmé que si la place risque de manquer.
- La relance en administrateur (`ElevatedRestart`) rouvre le preset enregistré, pas la source choisie.

## Éditions et conversion

- La fenêtre « Convertir » (`IConversionDialog.Show(ConversionStart)`) sert au bouton, aux menus d'une édition, au montage d'une ESD et à la page
  « Télécharger ». Elle passe par `PlanRunService` : la fermer n'arrête pas la conversion, qui reste sur « Appliquer ».
- Une conversion n'est pas un changement du preset : ni annuler, ni noms du preset, ni index de recherche. Une question avant de remplacer un fichier.
- Une image réécrite est relue par la page (`ImageReplacedMessage`). Les éditions gardées, retirées ou renommées par le preset la suivent : par leur
  ancien numéro quand NTLike vient de les changer, sinon par leur nom.

## Images Linux

- `LinuxSource.ReadAsync` reconnaît l'image (tout sauf `.wim`, `.esd` et `.swm`) sans rien changer ; `OpenAsync` en fait la source.
  Une image non reconnue suit le chemin de Windows. Les tests remplacent la lecture par un `LinuxImageRead`.
- `LinuxImageChoicesViewModel` (`ViewModels/Linux/Source`) montre l'image et écrit `linux.image`. Liste vide = tout ; `none` = aucune
  variante, la session live seule.
- `LinuxTargetPickerViewModel` choisit le système que les pages lisent (`LinuxContents.Target`) : à placer sur toute page qui lit
  l'image, avec `ViewLocator`. Il se cache s'il n'y a qu'un système.

## Styles partagés ajoutés

`NoticeTemplate`, `OperationTemplate`, `ValidationIssueTemplate`, `IconButton` (`Themes/Controls.xaml`) et le convertisseur
`SeverityToGlyph`.
