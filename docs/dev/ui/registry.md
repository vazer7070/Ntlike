# Interface — Réglages, services, registre et paramètres système

| Page | Modèle de vue | Sections du preset | Rang |
|---|---|---|---|
| Réglages | `TweaksViewModel` | `registry.tweaks`, `registry.operations` (valeurs et annulations) | Configurer / 10 |
| Services | `ServicesViewModel` | `services.changes`, `services.remove`, `additions.services` | Configurer / 20 |
| Registre | `RegistryViewModel` | `registry.operations`, `registry.regFiles` | Configurer / 30 |
| Paramètres système | `SettingsViewModel` | `settings` (sauf `appearance`, `files` et `oemFolder`), `additions.power`, nom, propriétaire et organisation de `unattend` | Configurer / 40 |

`settings.files` et `settings.oemFolder` appartiennent à la page « Fichiers », `settings.appearance` à la page « Bureau ».

## Fichiers

| Emplacement | Contenu |
|---|---|
| `src/Ntlike.App/ViewModels/Pages/` | Les quatre pages, `RegFileRowViewModel`, `RegistryOperationViewModel`, `SettingPathViewModel`, `CheckedInput`. |
| `src/Ntlike.App/ViewModels/Registry/` | Lignes, volet de détail, explorateur du registre, champ à liste (`ChoiceFieldViewModel`). |
| `src/Ntlike.App/Services/Registry/` | Services communs, enregistrés par `RegistryServiceModule`. |
| `src/Ntlike.Gui/Views/` | Les quatre vues ; styles communs dans `Views/Registry/RegistryStyles.xaml`. |
| `tests/Ntlike.App.Tests/ViewModels/Registry/` | Tests. |
| `tests/Ntlike.Gui.Tests/Scenarios/RegistryScenarios.cs` | Scénarios `registre` et `registre-erreurs`. |

## Décisions

- **Les règles restent dans Ntlike.Core.** Les messages viennent de `PresetValidator` (`PresetSectionValidator`) et des
  planificateurs exécutés sur un preset isolé (`SystemSettingsInspector`).
- **Rien n'est interdit.** Un réglage hors limites, un service dangereux ou une valeur absente du catalogue porte un
  avertissement et reste modifiable. Un identifiant inconnu du preset est affiché et conservé.
- **Réglage annulé ou valeur changée.** Le preset n'a pas de propriété pour eux : ils deviennent des `registry.operations`
  reconnues par leur commentaire, `Annule : <nom> (<id>)` ou `Valeur : <nom> (<id>)`. Changer ce commentaire en fait des
  opérations ordinaires. Un réglage qui a aussi un script reste appliqué quand ses valeurs sont copiées dans « Registre ».
- **État dans l'image** : valeurs lues hors ligne par l'inventaire (`ImageRegistryReader`) et comparées à celles du réglage
  (`RegistryComparison`). Une ruche illisible laisse la colonne vide.
- **Suppression d'un service** : la case écrit le nom exact dans `services.remove`. Un service déjà visé par un motif est
  exclu par `!nom` quand on le décoche.
- **Protections et liens** : même volet que « Composants » (`DependencyPanelViewModel`, voir `remove.md`). Un service conservé pour une fonction
  protégée le dit dans « Choix ». Au niveau « Natif », colonne et bouton « Supprimer » disparaissent ; le mode de démarrage reste.
- **Explorateur** : une clé n'est lue que lorsqu'elle est dépliée. Il n'écrit jamais dans l'image ; ses commandes créent
  l'opération correspondante, ou montrent celle qui existe.
- **Donnée sensible** : masquée dans les tableaux dès que l'opération est `sensitive` ou que son nom évoque un secret.
- **Éditions possibles** : `dism /Get-TargetEditions` quand une image est montée, sinon le catalogue.
- **Écriture immédiate** sous une forme nettoyée ; une valeur vide est retirée. Un nombre de minutes invalide n'est pas écrit.
- **Lecture différée** : les fichiers et l'image sont lus à l'affichage de la page, en arrière-plan, et la lecture est annulée
  en la quittant.
- **Fenêtre étroite** : le détail d'un réglage passe sous la liste, et les colonnes secondaires disparaissent.

## Limites

- Un réglage irréversible (`Irreversible` : valeur d'origine inconnue) n'a pas de case « Désactiver ».
- `HKLM\SAM`, `HKLM\SECURITY` et les profils autres que le profil par défaut ne sont pas proposés par l'explorateur.
- Les sources en `{media}`, `{mount}` et `{temp}` ne sont vérifiées qu'à la construction.
- Pas de glisser-déposer de fichiers .reg : Windows le bloque depuis un Explorateur non administrateur.
