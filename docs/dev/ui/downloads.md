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
- **Empreinte absente** : signalée dans le journal seulement. Si la reprise en demande une (`DownloadQueue.ChecksumNeeded`), l'adresse revient dans son champ, sauf
  saisie en cours ; redonnée avec une empreinte, elle remplace le téléchargement en échec.
- **Réglages** : `AppSettings.ImagesFolder` (null = `Images` dans l'espace de travail), `AppSettings.KeepDownloadedEsd`.

## Linux

- **Une seule liste « Système »** (`SystemChoices`) : Windows, puis les distributions (`ILinuxCatalogs`). `IsLinux` échange les listes ; les choix faits de
  l'autre côté restent.
- **Choix** (`LinuxDownloadChoiceViewModel`) : version, architecture, édition, fichier. L'architecture et l'édition voulues reviennent dès qu'une version les a.
  La liste d'une version est lue quand elle est choisie ; une réponse en retard ne remplace jamais le choix en cours.
- **Éditeur sans liste** (`HasLists` faux) : les listes disparaissent, le bouton ouvre la page officielle.
- **Fichier choisi** : taille exacte et empreinte lues au moment de « Télécharger » (`ResolveAsync`), pas avant.
- **« Ouvrir après le téléchargement »** (`AppSettings.OpenDownloadedImage`) vaut pour toutes les images, adresse personnelle comprise ;
  `DownloadQueue.ImageReady` déclenche `OpenSourceRequest`.
- **Clé USB** : proposée pour un ISO Linux (copie brute), pas pour un disque, une archive ou un `.squashfs`. **ISO** ne sert qu'à un dossier de support de Windows.

## Tests

- `UiLoop` reproduit le fil de l'interface WPF ; `DownloadBench` simule le serveur et DISM, avec une vraie bibliothèque dans un dossier temporaire.
- `TestHost` enregistre `FakeDownloadCatalogs` et `FakeLinuxCatalogs` : aucun test n'accède au réseau.
- Scénarios d'affichage : `telechargements`, `images-presentes`, `telechargement-indisponible`, `version-ancienne-absente`, `evaluations`,
  `telechargement-linux`, `telechargement-linux-sans-empreinte`, `telechargement-linux-page`.

## Limites

- Changer de dossier laisse les téléchargements en cours dans l'ancien.
- La langue d'une adresse personnelle n'est pas connue : la page « Source » la lit à l'ouverture.
