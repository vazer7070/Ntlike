# Interface — Télécharger

`DownloadViewModel` (Source / 15), vue `DownloadView`, services `src/Ntlike.App/Services/Downloads/`. Les règles métier sont dans
`docs/dev/modules/l-downloads.md`.

## Décisions

- **Choix** (`DownloadChoiceViewModel`) : les listes dépendent les unes des autres. Un choix de l'utilisateur est gardé et revient dès que la liste le
  contient de nouveau. Par défaut : version disponible la plus récente, langue de Windows (sinon la plus proche), x64.
- **Image sans adresse** : le bouton principal ouvre la page Microsoft. Un catalogue manquant s'importe par « Importer un catalogue… » ou dans le champ d'adresse.
- **File** (`DownloadQueue`) : singleton, un téléchargement à la fois, indépendante de la page. La barre repart de zéro à chaque étape (téléchargement,
  vérification, préparation), nommée dessous.
- **Autres téléchargements** : `DownloadJob` (mise à jour, pilote…) passe par la même file avec `DownloadQueue.Add(DownloadJob)`, sans entrer dans la bibliothèque ;
  il n'est pas proposé de nouveau au démarrage suivant.
- **Pause** : possible sauf pendant la préparation, que DISM ne sait pas reprendre. « Annuler » supprime ce qui est reçu ; un `.esd` complet reste, « à préparer ».
- **Fermeture** : `AppLifetime` met en pause ; `RestoreAsync` propose de nouveau les téléchargements à l'ouverture de la page.
- **Veille** : retardée par `SleepBlocker` tant qu'un téléchargement ou une préparation est en cours.
- **« Utiliser »** ouvre l'image par `SourceInspector`, après avoir démonté l'image consultée, puis affiche la page « Source ».
- **« Créer un ISO… »** passe par `BuildService.CreateIsoPlanAsync` et `PlanRunService`, avec les options ISO du preset.
- **Barre d'état** : `IDownloadStatus` (`IsActive`, `Name`, `Percent`, `Text`, `PendingCount`) s'injecte dans la fenêtre principale.
- **Réglages** : `AppSettings.ImagesFolder` (null = `Images` dans l'espace de travail), `AppSettings.KeepDownloadedEsd`.

## Tests

- `UiLoop` reproduit le fil de l'interface WPF ; `DownloadBench` simule le serveur et DISM, avec une vraie bibliothèque dans un dossier temporaire.
- `TestHost` enregistre `FakeDownloadCatalogs` : aucun test n'accède au réseau.
- Scénarios d'affichage : `telechargements`, `images-presentes`, `telechargement-indisponible`.

## Limites

- Changer de dossier laisse les téléchargements en cours dans l'ancien.
- La langue d'une adresse personnelle n'est pas connue : la page « Source » la lit à l'ouverture.
