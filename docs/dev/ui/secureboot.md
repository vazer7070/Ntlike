# Secure Boot

- **Supports** : une ligne par fichier de démarrage, une colonne par sorte de PC. Les sources s'ajoutent ; « Après construction » est la prévision du preset
  (`BootForecast`) pour la source du projet, une fois lue, et suit ses changements. Les certificats du site et la base `dbx` sont dans `AppSettings`, pas dans le preset.
- **Ordinateurs** : les trois étapes de `secureBoot`, ce qui serait refusé une fois 2011 révoqué, les modèles du parc lus dans les rapports, le chargeur conseillé.
- « Cet ordinateur » ouvre l'onglet « Secure Boot » de « Windows installé » (`InstalledContext.ShowTab`), le seul endroit qui affiche et change ce PC.
- `IBootAudits` (`Services/SecureBoot/`) sépare la page des lectures ; `FakeBootAudits` dans les tests.
- Le chargeur se choisit aussi dans « Sortie » (certificat de l'ISO), « Clé USB » et « Kit réseau ».
- La colonne « Secure Boot » des rapports disparaît dans une fenêtre étroite ; les détails la donnent toujours.
- Scénarios d'affichage : `secureboot-supports`, `secureboot-ordinateurs`, `installe-secureboot`.
