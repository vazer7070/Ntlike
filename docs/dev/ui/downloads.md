# Interface — Télécharger

`DownloadViewModel` (Source / 15), vue `DownloadView`, services `src/Ntlike.App/Services/Downloads/`. Les règles métier sont dans
`docs/dev/modules/l-downloads.md`.

## Décisions

- **Choix** (`DownloadChoiceViewModel`) : les listes dépendent les unes des autres. Un choix de l'utilisateur est gardé et revient dès que la liste le
  contient de nouveau. Par défaut : version disponible la plus récente, langue de Windows (sinon la plus proche), x64.
- **« Versions plus anciennes… »**, dernière ligne de la liste, lit l'index puis rouvre la liste ; le choix ne change pas. Le catalogue d'une version est lu quand elle est choisie.
- **Évaluations** : lues dès qu'une version de Windows Server est choisie ; pour Windows 10 et 11, par « Évaluations… » dans la liste des éditions.
- **Lecture** : barre sur la ligne du libellé, le reste de la page est utilisable. Un nouveau choix annule la lecture précédente.
- **Image sans adresse** : le bouton principal ouvre la page Microsoft. Un catalogue manquant s'importe par « Importer un catalogue… » ou dans le champ d'adresse.
- **File** (`DownloadQueue`) : singleton, un téléchargement à la fois, indépendante de la page. La barre repart de zéro à chaque étape (téléchargement,
  vérification, préparation), nommée dessous.
- **Autres téléchargements** : `DownloadJob` (mise à jour, pilote…) passe par la même file avec `DownloadQueue.Add(DownloadJob)`, sans entrer dans la bibliothèque ;
  il n'est pas proposé de nouveau au démarrage suivant.
- **Pause** : possible sauf pendant la préparation, que DISM ne sait pas reprendre. « Annuler » supprime ce qui est reçu ; un `.esd` complet reste, « à préparer ».
- **Fermeture** : `AppLifetime` met en pause ; `RestoreAsync` retrouve les téléchargements à l'ouverture de la fenêtre et de la page.
- **Veille** : retardée par `SleepBlocker` tant qu'un téléchargement ou une préparation est en cours.
- **« Utiliser »** envoie `OpenSourceRequest` : la page « Source » ouvre l'image.
- **« Créer un ISO… »** passe par `BuildService.CreateIsoPlanAsync` et `PlanRunService`, avec les options ISO du preset.
- **Barre d'état** : `DownloadActivity` (`IBackgroundActivity`) montre le nom et le pourcentage de `IDownloadStatus` ; un clic ouvre la page.
- **Empreinte absente** : signalée dans le journal seulement.
- **Réglages** : `AppSettings.ImagesFolder` (null = `Images` dans l'espace de travail), `AppSettings.KeepDownloadedEsd`.

## Tests

- `UiLoop` reproduit le fil de l'interface WPF ; `DownloadBench` simule le serveur et DISM, avec une vraie bibliothèque dans un dossier temporaire.
- `TestHost` enregistre `FakeDownloadCatalogs` : aucun test n'accède au réseau.
- Scénarios d'affichage : `telechargements`, `images-presentes`, `telechargement-indisponible`, `version-ancienne-absente`, `evaluations`.

## Limites

- Changer de dossier laisse les téléchargements en cours dans l'ancien.
- La langue d'une adresse personnelle n'est pas connue : la page « Source » la lit à l'ouverture.
