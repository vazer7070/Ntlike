# Accueil, Source, Espace de travail

## Décisions

- Une page ouvre une image par le message `OpenSourceRequest(chemin)` ; elle n'écrit pas `Session.SourcePath` elle-même.
- Un travail long mené par une autre page (téléchargement) apparaît dans la barre d'état s'il est enregistré comme
  `IBackgroundActivity`. Un clic ouvre la page `PageTypeName`.
- Le nom de version (« Windows 11 25H2 ») vient de `WindowsReleases`. Une build inconnue s'affiche telle quelle.
- Seul ce que Windows ne peut pas faire est une erreur. Un espace de travail à la racine d'un disque ou dans un dossier
  système est un avertissement.
- Une image montée en lecture seule est démontée sans question. En lecture-écriture, l'abandon des modifications est confirmé.
- L'export d'une image montée n'est confirmé que si la place risque de manquer.
- La relance en administrateur (`ElevatedRestart`) rouvre le preset enregistré, pas la source choisie.

## Styles partagés ajoutés

`NoticeTemplate`, `OperationTemplate`, `ValidationIssueTemplate`, `IconButton` (`Themes/Controls.xaml`) et le convertisseur
`SeverityToGlyph`.
