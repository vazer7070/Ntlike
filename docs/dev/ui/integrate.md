# Pages « Intégrer »

Mises à jour, Pilotes, Fonctionnalités, Ajouts (`ViewModels/Pages`, `ViewModels/Integrate`, `Services/Integrate`, `Views/Integrate`).

## Décisions

- **Une seule liste pour l'image et le catalogue.** `ContentListViewModel` affiche les pilotes, les fonctionnalités et les capacités :
  recherche, filtre, groupes, sélection multiple. La page fournit les lignes (`ContentRow`), applique les choix au preset et recalcule
  leur état ; la liste ne connaît pas le preset. Un nom du preset absent de l'image et du catalogue a aussi sa ligne.
- **Le preset fait foi.** Une case demande une modification ; son état est toujours relu dans le preset. Si l'utilisateur refuse une
  confirmation, la case revient seule.
- **Rien n'est verrouillé.** Un élément protégé ou risqué porte un avertissement. La confirmation dépend du réglage
  `ConfirmRiskyRemovals`.
- **Motifs.** `PatternEditing` décoche un élément touché par un joker en ajoutant `!nom`, sans remplacer le joker. Cocher un élément
  conservé par un joker `!…` garde la protection des autres éléments. Une fonctionnalité à activer demande un nom exact : c'est une
  limite de DISM.
- **Protections et niveau.** Un pilote qu'ils gardent dit « Conservé pour … » ou « Exclu : … », n'est pas compté, et sa case annule la demande.
- **Chemins.** `PathEntryViewModel` accepte tout chemin écrit correctement, même absent de l'ordinateur ou avec un jeton
  (`{preset}`, `{media}`), et plusieurs lignes à la fois.
- **Ordre des mises à jour.** Déplacer un paquet passe à l'ordre de la liste (`autoOrder` = false). Cocher `resetBase` coche aussi le
  nettoyage, sans lequel il n'a pas d'effet.
- **Ajouter une capacité** l'excepte de `components.removeCapabilities` ; la page de retrait reste celle des composants. Tailles, origine des
  fichiers et sources : [page Langues](languages.md).
- **Messages du moteur.** `IssueLine` coupe une phrase trop longue et garde le texte entier dans l'infobulle. L'onglet « Ordre » ne montre que
  les avertissements et les erreurs.
- **En ligne** (`OnlineUpdatesViewModel`) : l'onglet cherche à sa première ouverture, pas avant. Les paquets sont ajoutés à la fin du
  téléchargement, avec leur type et les images traitées ; si un autre preset a été ouvert entre-temps, il ne reçoit rien et le journal donne le dossier.
  Un pilote réseau vise aussi les images de démarrage.
- **Composants** (`UpdateComponentsViewModel`) : tout est écrit dans `updates.defender`, `updates.components` et `updates.keepServicedImage`. La place
  occupée est lue hors du fil de l'interface, et n'apparaît que s'il y a quelque chose à vider.
- **Par modèle** (`DriverPacksViewModel`) : un pack coché entre tout de suite dans le preset (`drivers.packs`) ; s'il n'est pas encore téléchargé, la
  construction l'attend. Le système n'est écrit que s'il diffère de celui de l'image. La recherche est la même que dans la boîte « Pack de pilotes »,
  ouverte par la page FOG ([module N](../modules/n-driver-packs.md)).
- **Matériel** (`DriverHardwareViewModel`) : listes de `drivers.hardware`, relevé de cet ordinateur, une ligne par modèle et par image. Le calcul se
  refait en arrière-plan quand les listes, les sources, les packs ou l'image montée changent. « Chercher » interroge le catalogue Microsoft Update
  pour l'identifiant du périphérique, ou ouvre les packs du modèle.
- **Contenu** (`DriverContentsViewModel`) : une ligne par .inf des sources ; dit ce que `onlyForHardware` et `skipDuplicates` écartent, avec la
  place gagnée, et la signature. Les colonnes secondaires disparaissent quand la fenêtre est étroite.
- **Packs sur le disque** (`DriverShelfViewModel`) : « Inutilisés » se juge d'après le preset ouvert et les presets récents.
- **Pilotes de Windows** (`DriverRemovalViewModel`) : `RemovalOutcome` décide, comme sur les pages de retrait ; un pilote d'une fonction protégée
  dit « Conservé pour … ».

## Limites

- Sans image montée, les pilotes fournis avec Windows se choisissent par motif seulement : ils n'ont pas de catalogue.
- L'export des pilotes de ce PC (`dism /online /export-driver`) demande Windows et les droits d'administrateur. Les pilotes sont écrits
  dans un sous-dossier au nom de l'ordinateur.
- L'image montée ne dit pas si une capacité est disponible dans la source : la page vérifie seulement que des paquets s'y trouvent.
