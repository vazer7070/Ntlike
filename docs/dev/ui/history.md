# Interface — Annuler, chercher, favoris, modifications

| Où | Ce que c'est |
|---|---|
| Barre de titre | « Annuler » et « Rétablir » (`Ctrl+Z`, `Ctrl+Y`), recherche dans toutes les pages (`Ctrl+F`) |
| Menu « Preset » | « Modifications… » (`Ctrl+M`) |
| Longues listes | Étoile en première colonne ; filtres « Modifiés », « Favoris », « Différents de l'image » |

## Fichiers

| Emplacement | Contenu |
|---|---|
| `src/Ntlike.App/Services/History/` | `UndoService`, `AssistantLinkService`. |
| `src/Ntlike.App/Services/Favorites.cs` | Étoiles, gardées dans les réglages de l'utilisateur. |
| `src/Ntlike.App/ViewModels/Exchange/PresetChangesViewModel.cs` | Fenêtre « Modifications ». |
| `src/Ntlike.App/ViewModels/Shared/ListFilters.cs` | Filtres communs. |
| `src/Ntlike.Gui/Infrastructure/FavoriteColumn.cs`, `FieldLocator.cs` | Colonne des étoiles ; champ trouvé par son libellé. |

## Décisions

- « Annuler » ouvre la page de ce qui change, sauf si la page ouverte le montre déjà. Dans un champ de texte, `Ctrl+Z` annule d'abord la frappe.
- Une étoile suit l'élément et non l'image : la version d'un paquet n'en fait pas partie.
- « Différents de l'image » demande une image ouverte. Ce que l'image ne montre pas n'y est pas compté.
- « Modifications » compare avec un preset neuf, ou avec le fichier enregistré. Un preset neuf n'est pas vide partout : le fuseau horaire revient à celui
  d'un preset neuf. Chaque « Annuler » s'écrit aussitôt et se défait lui-même.
- « Annuler toute la page » ne prend que les lignes que la recherche montre.

## Limites

- La recherche donne le focus au champ quand la page le montre sous le nom de `PresetNames.txt`, ou sous un texte qui en a tous les mots : 987 réglages
  sur 1 221, mesurés par `SearchTests` avec un preset rempli. Les autres (listes, champs cachés par un autre choix) ouvrent seulement leur page.
