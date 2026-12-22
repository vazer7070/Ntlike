# Interface — Réglages, services, registre et paramètres système

Quatre pages du groupe « Configurer » écrivent les sections `registry`, `services` et `settings` du preset. Le reste de
l'interface suit `docs/dev/gui-conventions.md` ; les règles métier viennent des modules B
(`docs/dev/modules/b-registry-files.md`) et A (`docs/dev/modules/a-dism-images.md`).

| Page | Modèle de vue | Sections du preset | Rang |
|---|---|---|---|
| Réglages | `TweaksViewModel` | `registry.tweaks` | Configurer / 10 |
| Services | `ServicesViewModel` | `services.changes` | Configurer / 20 |
| Registre | `RegistryViewModel` | `registry.regFiles`, `registry.operations` | Configurer / 30 |
| Paramètres système | `SettingsViewModel` | `settings` | Configurer / 40 |

## Fichiers

| Emplacement | Contenu |
|---|---|
| `src/Ntlike.App/ViewModels/Pages/TweaksViewModel.cs` | Page « Réglages » et son volet de détail (`TweakDetails`). |
| `src/Ntlike.App/ViewModels/Pages/ServicesViewModel.cs`, `ServiceRowViewModel.cs` | Page « Services » et ses lignes. |
| `src/Ntlike.App/ViewModels/Pages/RegistryViewModel.cs`, `RegFileRowViewModel.cs`, `RegistryOperationViewModel.cs` | Page « Registre » : fichiers .reg et opérations personnalisées. |
| `src/Ntlike.App/ViewModels/Pages/SettingsViewModel.cs`, `InternationalFieldViewModel.cs`, `SettingPathViewModel.cs`, `FileCopyViewModel.cs`, `CheckedInput.cs` | Page « Paramètres système » et ses champs. |
| `src/Ntlike.App/Services/Registry/**` | Services communs aux quatre pages (voir plus bas), enregistrés par `RegistryServiceModule`. |
| `src/Ntlike.Gui/Views/{Tweaks,Services,Registry,Settings}View.xaml` | Vues. |
| `src/Ntlike.Gui/Infrastructure/RegistryConverters.cs` | Convertisseurs et comportements propres à ces vues. |
| `tests/Ntlike.App.Tests/ViewModels/Registry/**` | Tests des modèles de vue et des services. |
| `tests/Ntlike.Gui.Tests/Scenarios/RegistryScenarios.cs` | Scénarios d'affichage `registre` et `registre-erreurs`. |

## Page « Réglages »

- Liste du catalogue `TweakCatalog` (`ChecklistViewModel` partagé) : recherche dans les noms, descriptions, étiquettes, clés et
  noms de valeurs ; filtre par catégorie ; pastille de risque.
- **Édition visée** : celle qui est montée, sinon celle choisie dans la page « Source » (`TargetEdition`). Un réglage hors
  limites est grisé avec la raison (« Ne s'applique pas à l'édition visée (réservé à : Entreprise, Éducation) »). Sans
  édition, les limites sont affichées sous le nom, mais rien n'est grisé.
- **Détail** du réglage sélectionné : ce qui sera écrit exactement (clé, valeur, type, donnée et ruche de destination),
  variante de l'édition visée en premier puis les autres, partie reportée à la première ouverture de session
  (`HKCU\Software\Classes`), script exécuté sur le poste installé, limites, mises en garde (dont UCPD) et incompatibilités.
- **Incompatibilités** : cocher un réglage qui écrit la même valeur qu'un autre déjà coché propose de décocher l'autre ;
  un refus laisse le premier choix en place. Un preset qui contient déjà les deux est signalé sur chaque ligne.
- **« Cocher les réglages recommandés »** ne coche que ceux qui s'appliquent à l'édition visée et annonce ceux qui restent.
- Un réglage risqué demande confirmation si `AppSettings.ConfirmRiskyRemovals` ; une sélection en lot ne pose qu'une question.
- Un identifiant absent du catalogue n'est pas perdu : il apparaît dans la catégorie « Inconnus du catalogue ». Le décocher le
  retire du preset.

La liste partagée désactive la case d'un réglage qui ne s'applique pas, même s'il est coché (preset préparé pour une autre
édition). La case « Appliquer ce réglage » du détail reste utilisable dans ce cas, pour pouvoir le retirer.

## Page « Services »

- Tableau du catalogue `ServiceCatalog` : nom français et nom court, description, mode par défaut de Windows (poste ou serveur
  selon l'édition visée), mode conseillé, risque, et une liste déroulante « Inchangé / Automatique / Automatique (début
  différé) / Manuel / Désactivé ». Les pilotes proposent en plus « Démarrage (Boot) » et « Système (System) ».
- « Inchangé » retire la modification du preset. Si un preset modifie deux fois le même service, le dernier mode est affiché
  (c'est lui que la planification applique) et la première saisie supprime le doublon.
- **« Appliquer les modes conseillés »** ne touche que les services sans risque, non encore modifiés, et jamais ceux que le
  catalogue marque « sur demande » (`opt-in`).
- **« Ajouter un service… »** : service absent du catalogue, par son nom court. Un nom invalide ou déjà présent est expliqué.
  Ces lignes se retirent (« Retirer de la liste ») au lieu de revenir à « Inchangé ».
- Passer un service risqué ou dangereux en « Désactivé » ou « Manuel » demande confirmation, sauf si c'est déjà son mode par
  défaut.
- Le détail montre les valeurs écrites (`Start`, `DelayedAutostart`) et les avertissements de la validation, par exemple un
  service nécessaire au Bureau à distance que le preset active par ailleurs.

## Page « Registre »

### Fichiers .reg

- Ajout par saisie ou par la boîte de dialogue ; un fichier rangé à côté du preset est enregistré sous la forme
  `{preset}\regles.reg`, pour que le preset reste déplaçable.
- Chaque fichier est lu et vérifié comme à la planification : encodage (BOM, UTF-16, repli Windows-1252 comme regedit), syntaxe
  avec le numéro de ligne, puis traduction de chaque clé vers l'image. La ligne résume le résultat (« 4 opérations dans l'image,
  1 à la 1re ouverture de session »), le tableau montre la destination de chaque opération.
- Un fichier en `{mount}`, `{media}` ou `{temp}` n'existe que pendant la construction : il est signalé « non vérifiable
  maintenant » (avertissement) au lieu d'« introuvable ».
- **« Convertir en opérations… »** remplace le fichier par ses opérations, en tête de la liste personnalisée. Tous les fichiers
  étant appliqués avant les opérations, celles d'un fichier suivi par d'autres changent de rang : la confirmation le précise.
  C'est aussi le moyen d'écarter les clés refusées, puisqu'une seule suffit à bloquer la construction.

### Opérations personnalisées

- Tableau (clé, valeur, effet, destination) et formulaire de l'opération sélectionnée : action (définir une valeur, supprimer
  une valeur, créer ou supprimer une clé), type, clé, nom, donnée, « Seulement si la clé existe », commentaire.
- La donnée est vérifiée par `RegistryValueEncoder` selon son type, la clé par `OfflineRegistryTranslator` et par la validation
  du preset. Une forme copiée d'ailleurs est acceptée et nettoyée : `HKEY_LOCAL_MACHINE\…`, `HKLM:\…`, `dword:0000001f`,
  `hex:01,ff`.
- Le champ garde le texte tapé ; le preset reçoit la forme normalisée, que le champ prend quand on le quitte.
- Une donnée dont le nom évoque un secret (`DefaultPassword`…) est masquée dans les tableaux, comme dans l'aperçu du plan, et un
  avertissement rappelle qu'elle est enregistrée en clair dans le preset, puis dans l'image.
- **« Importer un .reg… »** ajoute les opérations d'un fichier. `ControlSet001` devient `CurrentControlSet` (le jeu actif de
  l'image) ; les clés refusées ou dont le nom contient « / » ne sont pas reprises, avec la raison.
- **« Exporter… »** écrit les opérations valides en UTF-16 avec BOM, comme regedit. Le format .reg ne sait pas exprimer
  « seulement si la clé existe » : un message le rappelle.

## Page « Paramètres système »

| Champ | Propriété | Contrôles |
|---|---|---|
| Tout en une fois | `settings.allIntl` | forme `fr-FR`, langue connue, langue installée dans l'édition visée |
| Langue d'interface | `settings.uiLanguage` | idem |
| Formats régionaux | `settings.userLocale` | forme, langue connue |
| Programmes non Unicode | `settings.systemLocale` | forme, langue connue |
| Clavier | `settings.inputLocale` | `040c:0000040c`, `fr-FR`, plusieurs valeurs séparées par « ; » |
| Fuseau horaire | `settings.timeZone` | identifiant Windows ; une ville ou un nom IANA propose la bonne valeur |
| Associations d'applications par défaut | `settings.defaultAppAssociations` | fichier lisible, format exporté par DISM, nombre d'associations |
| Disposition du menu Démarrer | `settings.startLayout` | fichier présent, `.json` (Windows 11) ou `.xml` (Windows 10) selon la build |
| Fabricant, modèle, téléphone, horaires, site | `settings.oem.*` | adresse http(s) complète |
| Logo | `settings.oem.logoPath` | fichier présent, vrai BMP, 120 × 120 pixels |
| Fichiers à copier | `settings.files[]` | source présente, destination valide et non critique |
| Dossier `$OEM$` | `settings.oemFolder` | dossier présent, seuls `$$` et `$1` sont fusionnés |

- Les listes déroulantes viennent de `LocaleCatalog` et `TimeZoneCatalog` (jamais de `TimeZoneInfo`, dont les identifiants
  changent d'un système à l'autre), valeurs courantes en tête. Une valeur absente du catalogue reste acceptée, avec un
  avertissement.
- À côté de chaque valeur, sa traduction : « Anglais (États-Unis), clavier Français (France) », « (UTC+01:00) Bruxelles,
  Copenhague, Madrid, Paris ».
- Une coche verte annonce l'effet dans l'image (« Copié vers Windows\Web\Wallpaper\fond.jpg ») : c'est la destination calculée
  par le planificateur, pas une reformulation de la saisie.
- **Fichiers à copier** : une destination terminée par « \ » est un dossier, sinon c'est le chemin complet. Une copie ajoutée
  reprend le dossier de la précédente. « Dans l'image… » n'est disponible que si une image est montée. Une copie décochée reste
  dans le preset (`enabled: false`), sans être contrôlée.
- `settings.oem` disparaît du preset quand tous ses champs sont vides.
- Un bandeau rappelle que le fichier de réponses, s'il est activé, remplace la langue, le clavier et le fuseau horaire pendant
  l'installation.
- Les erreurs qui bloqueraient la construction sont rappelées en haut de la page.

## Choix de conception

- **Les règles restent dans Ntlike.Core.** Les messages viennent de `PresetValidator` (`PresetSectionValidator`) et des
  planificateurs exécutés sur un preset isolé (`SystemSettingsInspector`). Quand les deux signalent la même règle, un seul message
  est affiché, le plus grave (`SystemSettingsInspector.Merge`).
- **Rien n'est lu tant que la page n'est pas affichée.** Les fichiers sont relus à chaque visite, en arrière-plan, et le contrôle
  est annulé en quittant la page. Chaque champ a son propre contrôle : un partage réseau lent n'en retarde pas un autre, et la
  saisie n'est contrôlée qu'après une pause de 400 ms.
- **Le preset est écrit à chaque modification**, sous une forme nettoyée (espaces, guillemets de « Copier en tant que chemin
  d'accès »), et une valeur vide est retirée au lieu d'être écrite.
- **Fenêtre étroite** : au-dessous de 900 pixels de large pour la page, le détail des pages « Réglages » et « Services » passe
  dans une section repliable sous la liste, et la description disparaît du tableau des services.
- **Typographie** : `FrenchSpacingConverter` remplace à l'affichage les espaces devant `:`, `;`, `?`, `!` et `»` par des espaces
  insécables. Le texte copié ou enregistré ne change pas.
- `ComboBoxWheel.PassThrough` évite de changer une valeur en faisant défiler la page, et `SelectionScroll.IsEnabled` garde visible
  la ligne sélectionnée par une commande (ajout, déplacement).

### Services (`src/Ntlike.App/Services/Registry`)

| Type | Rôle |
|---|---|
| `TargetEdition` | Édition visée (montée, sinon choisie), libellés des éditions et des plages de builds. |
| `PresetPathResolver` | Résout un chemin du preset comme la planification ; écrit `{preset}\…` pour un fichier choisi. |
| `PresetSectionValidator` | Messages de `PresetValidator` pour une partie du preset. |
| `RegistryOperationPreview` | Aperçu d'une opération : clé courte, effet, destination, refus éventuel. |
| `RegFileInspector`, `RegFileImport` | Lecture et contrôle d'un fichier .reg, puis reprise de ses opérations. |
| `SystemSettingsInspector` | Problèmes et effet d'un paramètre système, d'après les planificateurs. |
| `InternationalChoices` | Langues, claviers et fuseaux proposés, traductions, recherche d'une ville. |
| `CatalogText` | Retire des notes des catalogues les renvois internes à la recherche (« Réf. R01 »). |

## Limites

- Les modes de démarrage **actuels** des services de l'image montée ne sont pas lus : le module B n'offre pas de lecture sans
  risque d'une ruche hors ligne. Le tableau montre le mode par défaut documenté de Windows, ou « Inconnu ».
- Pas de glisser-déposer de fichiers .reg : NTLike s'exécute en administrateur, et Windows bloque le dépôt depuis un Explorateur
  qui ne l'est pas.
- Les copies de fichiers gardent leur ordre d'ajout, sans bouton pour les réordonner. Si deux copies visent le même fichier, la
  dernière l'emporte.
- La présence des sources `{media}`, `{mount}` et `{temp}` n'est vérifiée qu'à la construction.
- Une langue d'interface absente de l'image est un avertissement, pas une erreur : le module linguistique peut être ajouté par la
  page « Mises à jour » du même preset.

## Tests

- `tests/Ntlike.App.Tests/ViewModels/Registry` : chargement sans modification, écriture du preset, rechargement
  (`PresetReplaced`), applicabilité, incompatibilités, confirmations, vérification des fichiers (en mémoire, avec erreurs,
  annulation et lecture impossible), validation par type, import et export, paramètres internationaux, copies.
- Scénarios d'affichage : `registre` (preset rempli, avec de vrais fichiers dans le dossier temporaire) et `registre-erreurs`
  (valeurs invalides, fichiers absents). Les quatre pages sont aussi vérifiées dans `vide` et `image`.
