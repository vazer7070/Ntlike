# Pages « Système », « Réglages » et « Services » d'une image Linux

`src/Ntlike.App/ViewModels/Linux/Linux{System,Settings,Services}ViewModel.cs` et `src/Ntlike.Gui/Views/Linux/`.

## Décisions

- Les trois pages dérivent de `AdditionPageViewModel` : comptes, groupes, valeurs, unités et tâches utilisent la liste commune des ajouts, et une ligne
  dérive de `LinuxElementViewModel<T>`.
- Le contenu de l'image se lit dans `LinuxContents` à l'ouverture de la page, jamais avant ; les réglages partagent la lecture des services. Une lecture impossible laisse
  le catalogue utilisable.
- Tout s'écrit aussitôt dans le preset. Un réglage garde sa place dans `apply` ; saisir une valeur l'applique. Un identifiant inconnu reste affiché pour pouvoir le retirer.
- Un réglage dont la valeur n'a pas de défaut attend la sienne : l'exemple affiché en gris n'est jamais écrit.
- « Copier dans Valeurs » remplace un réglage fait seulement de clés par `values` et `sysctl` (`LinuxSettingPreview.TryExpand`).
- Changer une unité atteinte par un motif remplace ce motif par les autres unités qu'il désigne (`LinuxUnitChoices`).
- Une unité désactivée que son socket ou sa minuterie démarre encore garde un avertissement, et « Déclencheurs » les désactive aussi. Rien n'est refusé.
- Les fuseaux horaires viennent d'une table (`LinuxTimeZones`) : la conversion de .NET demande ICU et rend des noms que Debian ne fournit plus.
- Les mots de passe passent par `SecretInputViewModel` ; un secret enregistré n'est jamais réaffiché.

## Limites

- L'état « Déjà appliqué » compare les fichiers de l'image ; un réglage que seule une commande applique reste sans état.
- Les variantes (celles du premier clavier choisi) et options de clavier proposées sont les plus courantes ; toute autre valeur de XKB se saisit.
