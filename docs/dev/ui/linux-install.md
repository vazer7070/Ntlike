# Page « Installation » d'une image Linux

`src/Ntlike.App/ViewModels/Linux/LinuxInstallViewModel.cs`, `ViewModels/Linux/Install/` et `src/Ntlike.Gui/Views/Linux/Install/`.

## Décisions

- Les champs sont ceux des autres pages Linux (`LinuxFieldSet`) ; le tableau de partitions et la barre du disque sont les seules vues propres à la page.
- La barre montre le résultat de `LinuxStorage`, celui que les fichiers de réponses écrivent : partitions ajoutées par NTLike (BIOS, EFI, `/boot`) comprises, avec ce
  que l'installeur de l'image chiffre. Les largeurs suivent le logarithme des tailles, chaque partie garde de quoi afficher son nom.
- Le tableau n'apparaît qu'avec « Partitions choisies ».
- L'aperçu vient de `LinuxAnswerFiles`, comme `ntlike answer generate`, secrets masqués. Au-dessus du texte, le premier écart qui arrêterait
  l'installeur (`LinuxAnswerWriter.Validate`). « Enregistrer… » écrit le vrai fichier et demande les secrets.
- Sans image, l'aperçu demande seulement le format.
- « Autres installations » : un champ vide reprend celui de l'installation principale (« Le même »).

## Limites

- La barre d'un disque dont le contenu est gardé montre « Existant » sans détail : le disque du poste n'est pas connu.
- Une tâche de Debian se saisit dans « Variante », séparée par des virgules.
