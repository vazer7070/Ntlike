# Page « Langues »

`LanguagesViewModel` (liste, choix), `LanguageFilesViewModel` (fichiers, partagé avec l'onglet « Capacités » de la page Ajouts), `LanguageAnalyzer`
(calcul hors du fil de l'interface), `LanguageServices`.

## Décisions

- **Une page à part**, pas un onglet de « Ajouts » : une langue s'ajoute, se retire et devient la langue par défaut, dans l'édition, WinRE et le
  programme d'installation. La liste est celle des autres pages (`ContentListViewModel`).
- **Les langues de l'édition viennent d'abord**, avec l'état lu dans l'image montée, sinon dans les informations du support. « Sans interface » : des
  composants seuls (saisie, OCR). Le détail des composants est dans l'infobulle.
- **Par défaut** : choisir une langue absente l'ajoute ; choisir celle de l'image n'écrit rien. Retirer la langue par défaut reste possible, avec un
  avertissement.
- **Colonne « Fichiers »** : nom de la source, « À télécharger », « Windows Update » ou « À fournir ». Rien pour ce qui est déjà dans l'image.
- **« Fichiers à fournir »** n'apparaît que si quelque chose manque : « Télécharger » (seulement si Microsoft publie l'adresse), « Fichier ISO… »,
  « Dossier… », et la source d'un preset précédent quand elle contient ce qui manque. Une source mémorisée n'est jamais employée sans ce clic.
- **« Télécharger ce qui manque à la construction »** ne masque pas ce qui n'a pas d'adresse publique.
- **Options** fermées par défaut : composants ajoutés avec la langue, WinRE, programme d'installation, une édition multilingue ou une par langue, repli,
  fuseau et clavier, langues inutilisées.
- **Capacités** : la liste réunit l'image, le catalogue de NTLike et celui de Microsoft (`FeatureOnDemandCatalog`), avec taille et origine. Les dépendances
  sont ajoutées par la construction : l'infobulle les nomme, aucun avertissement. « Tous les outils RSAT » n'apparaît que s'il en reste à ajouter.

## Limites

- L'analyse lit la liste des fichiers d'un ISO, pas chaque paquet : une langue incomplète dans un ISO modifié est vue par DISM.
- La liste des langues de WinRE et de boot.wim n'est pas affichée : `ntlike languages image` les lit une fois montés.
