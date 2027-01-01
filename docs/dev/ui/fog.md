# Interface — FOG et PXE

`FogViewModel` (Déploiement / 10) et `PxeViewModel` (Déploiement / 20). Sections de la page « FOG » : `ViewModels/Deploy/Fog*ViewModel.cs`, une vue
chacune dans `Views/Deploy/`. Services : `src/Ntlike.App/Services/Deploy/`. Les règles métier sont dans `docs/dev/modules/f-deployment.md`.

## Décisions

- **Connexion** (`FogConnection`) : partagée par les deux pages, ouverte à la demande. Changer l'adresse, un identifiant ou de preset la ferme. Le compte
  de l'interface web ne sert qu'à la publication ; son refus laisse l'API utilisable.
- **Certificat refusé** : « Accepter » lit l'autorité publiée par le serveur et l'épingle dans `caFingerprint`. La clé SSH s'accepte de la même façon (`FogSshAccessViewModel` : serveur, et nœud de stockage de **Capture**).
- **Secrets** (`FogSecretFieldViewModel`) : chiffrés si Windows le permet, sinon demandés à la construction. En clair seulement par choix.
- **Champs à liste** : les listes du serveur sont des suggestions ; un numéro ou un nom absent de la liste est accepté.
- **Opérations** (`FogOperation`) : une à la fois par section, annulable, erreur en une ligne et détail à la demande (`FogErrors`).
- **Modifier un poste** : seul ce qui a changé est envoyé. Les listes sont relues si le poste cite une image, un snapin ou un groupe
  inconnu ; un snapin qui le reste est montré par son numéro et gardé. « Relire les postes » relit aussi les listes.
- **Postes en lot** : seuls les champs remplis sont écrits. Le refus d'un poste n'arrête pas les autres.
- **Appliquer aux postes** (`FogHostSyncViewModel`) : panneau de **Postes**, vérifié dès l'ouverture avec une copie du preset. Changer une case
  efface le résultat : on ne corrige que ce qui a été montré. Un hôte conforme n'est listé que s'il a une remarque.
- **Docks** : la liste « Adresses ignorées » de **Inscription** est `unattend.computerNameIgnoredAddresses`, la même que celle de la page
  « Fichier de réponses ». Dans la fiche d'un hôte, elle montre les adresses que FOG ignore ; en lot, elle ne fait qu'ajouter.
- **Extension d'inscription** : publiée par l'accès SSH de **Pilotes**. L'aperçu de la publication ouvre donc une session SSH. Sans elle,
  « Enregistrer l'installateur… » écrit les fichiers à lancer sur le serveur, sans connexion ni construction.
- **Disque d'un poste** : la colonne applique la règle du preset, ou ce que l'hôte a déjà, à l'inventaire de FOG. Celui-ci ne garde qu'un disque par
  poste, sans sa taille : le modèle est montré, et l'infobulle dit ce qui se passe s'il y en a plusieurs. « À demander » seulement quand FOS posera la question.
- **Rapports** (`FogReportsViewModel`) : lus dans FOG ou dans un dossier, à l'ouverture de l'onglet puis à la demande. Ceux qui demandent une action
  viennent en premier ; « En attente seulement » choisit ceux à qui en demander un nouveau. Le détail s'ouvre à la place de la liste ; « Rapport de l'image » n'est là que si la construction est dans cet espace de travail.
  Sans adresse de FOG, le dossier du preset est choisi d'office.
- **Tâches** : relues seulement quand la section est affichée ; la ligne garde sa case et sa sélection.
- **Tâche de groupe** : FOG répond 500 si un poste du groupe est sans image, et un multicast envoie à tous l'image au plus petit numéro. La section
  nomme le poste en cause et la question indique l'image envoyée.
- **Pilotes** : `FogDriversViewModel.AddModel(modèle, dossier)` ajoute ou complète une ligne. « Pack… » ouvre `IDriverPackPicker` ; le pack est téléchargé à l'envoi ou à la construction, et un dossier saisi passe avant lui. « Envoyer maintenant » n'a pas besoin d'image ouverte.
- **Parc** (section « Pilotes ») : compare les hôtes de FOG aux dossiers de pilotes ; un modèle est complet, incomplet, sans dossier, ou à vérifier
  faute de relevé de matériel. Calcul de `FogFleet`, le même que `fog models`.
- **PXE** : les fichiers sont calculés à chaque modification ; « Générer » les écrit. Un nom de serveur n'est résolu qu'à ce moment-là.
- **Diagnostic par une carte** (`PxeCardNetwork`) : la demande DHCP part de l'adresse de la carte ; les transferts suivent les routes du système.

## Tests

- `FakeFogSite` est un serveur FOG 1.8 en mémoire derrière le vrai client ; `FakePxeNetwork` répond au DHCP, au TFTP et aux noms.
- `FogPresetEditingTests` et `PxeViewModelTests` échouent si une propriété de `deployment.fog` ou `deployment.pxe` ne se modifie dans aucune page.
- Scénarios d'affichage : `fog`, `fog-poste`, `fog-lot`, `fog-import`, `fog-tache`, `fog-identite`, `fog-rapports`, `fog-rapport`, `fog-erreur`, `parc`, `pxe`.

## Limites

- Essayé sur un serveur FOG 1.8.1 : connexion, publication, postes, importation, tâches, multicast, planification et menu.
- Jamais essayé en réel : SSH, commutateurs Hyper-V, diagnostic par une carte sous Windows, réveil et extinction d'un poste.
- Une session multicast annulée ne figure pas dans l'historique de FOG.
