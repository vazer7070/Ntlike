# Conventions de l'interface (WPF + MVVM)

## Pages
- Une page = un ViewModel `Ntlike.App.ViewModels.Pages.XxxViewModel : PageViewModel` + une vue
  `src/Ntlike.Gui/Views/XxxView.xaml` (`UserControl`, classe `Ntlike.Gui.Views.XxxView`).
  Les pages sont découvertes par réflexion (`ServiceRegistration.DiscoverPageTypes`) et enregistrées en singletons ;
  la vue est trouvée par convention (`ViewLocator`). Aucun enregistrement manuel.
- Propriétés obligatoires : `Title` (barre latérale, unique), `Glyph` (Segoe Fluent Icons, ex. `"\uE74D"`),
  `Group` (`NavGroup`), `Order`.
- La fenêtre principale affiche le titre : **la vue ne le répète pas**.
- La fenêtre ne fait pas défiler le contenu : une page « formulaire » enveloppe son contenu dans un `ScrollViewer` ;
  une page « liste » donne une hauteur bornée à sa `DataGrid` (ligne `*`) pour garder la virtualisation.
- `OnActivatedAsync()` : rechargement depuis `Session.Preset` (et lecture de l'image montée si nécessaire, via
  `Session.Contents`, en cache). S'abonner à `Session.PresetReplaced` pour recharger quand un preset est ouvert.
- Toute modification de l'utilisateur écrit **immédiatement** dans `Session.Preset` puis appelle `Session.MarkDirty()`.

## Services disponibles (injection par constructeur)
- `ProjectSession` (preset, source, éditions, image montée, cache de contenu), `ActivityLog`, `BusyService`
  (`using (busy.Begin("Message…")) { … }`), `IDialogService`, `IClipboardService`, `IUiDispatcher`,
  `IAppSettingsStore`/`AppSettings`, `IMessenger` (messages `Ntlike.App.Messages`), `IDismService`,
  `IProcessRunner`, `IFileSystem`, `IToolLocator`, `IEnumerable<ISecretProtector>`.
- `IHostEnvironment` (Windows ? administrateur ? — vérifier avant toute opération DISM), `IShellService` (ouvrir un
  dossier, afficher un fichier dans l'Explorateur, ouvrir un lien http/https ; lève `InvalidOperationException` en français),
  `AppLifetime` (`AddCloseGuard` : demander avant de quitter, ex. image montée ; `AddShutdownTask` : nettoyage à la
  fermeture, ex. démonter les ISO — exécuté par la fenêtre principale), `BuildService` (requête, plan, exécution, export).
- Ne jamais utiliser `WeakReferenceMessenger.Default` directement : injecter `IMessenger`.
- Les opérations longues sont `async` (commandes `[RelayCommand]` asynchrones avec `CancellationToken` si annulables),
  ne bloquent pas le thread d'interface, et rapportent la progression via `BusyService.Report`. Une simple lecture s'annonce par
  `busy.Begin("Message…", isReading: true)` : quitter NTLike pendant ce temps ne demande rien.
- Une page quittée abandonne sa lecture. Les listes que DISM lit (`Session.Contents`) vont quand même à leur fin, et servent au retour : arrêter DISM au
  milieu empêcherait de démonter l'image.

## Briques partagées (`Ntlike.App.ViewModels.Shared`, vues `Ntlike.Gui.Views.Shared`)
Affichées par `<ContentControl Content="{Binding Xxx}" ContentTemplateSelector="{StaticResource ViewLocator}" />`.
Les réutiliser plutôt que de réécrire des listes équivalentes.
- `StringListEditorViewModel(() => Session.Preset.Components.RemoveAppx, Session.MarkDirty, StringListEditorViewModel.ValidatePattern)` :
  liste de chaînes du preset (motifs à jokers, noms de paquets...). Saisie de plusieurs valeurs séparées par « ; »,
  doublons ignorés (casse ignorée), `Header`/`Hint`/`EmptyText` facultatifs, `AddRange`/`RemoveValue`/`ReplaceAll`
  pour les boutons « Ajouter la sélection » des pages. Appeler `Reload()` sur `Session.PresetReplaced`.
- `PathListEditorViewModel(accesseur, Session.MarkDirty, dialogs)` : liste de chemins avec « Fichiers… »/« Dossier… »
  (`FileFilter`, `AllowFiles`, `AllowFolders`, `DialogTitle`), guillemets collés retirés, jetons `{media}`, `{preset}`... conservés.
- `ChecklistViewModel(items => dialogs.Confirm(...))` + `ChecklistItem` : liste à cocher filtrable (recherche sans casse
  ni accents, catégorie, « sélection uniquement », masquage des éléments indisponibles), confirmation des éléments
  dont `Risk >= ConfirmThreshold` (par défaut `Risky` ; ne passer le rappel que si `AppSettings.ConfirmRiskyRemovals`).
  Remplir avec `SetItems` puis `SetChecked` (aucun événement), écrire dans le preset dans `ItemChanged`.
  Par défaut, rien n'est demandé : un choix risqué porte sa pastille et sort en avertissement sur la page « Appliquer ».
  `DetailHeader` affiche une colonne « détail » (nom complet du paquet, état...). La vue doit recevoir une hauteur bornée.
- `ImageTargetsViewModel(() => item.Targets, v => item.Targets = v, Session.MarkDirty)` : cases Installation / WinRE /
  WinPE / Programme d'installation pour les éléments ciblant des images (mises à jour, pilotes...).
- `Choice<T>` et `Choices.ForEnum<T>(libellé, exclusions...)` : listes déroulantes à libellés français
  (`DisplayMemberPath="Label" SelectedValuePath="Value"`).
- `ImageStatusViewModel(Session, messenger)` : ligne « Aucune image montée » avec un lien vers la page Source, pour les pages
  qui lisent le contenu de l'image ; rien n'est affiché quand une image est montée.
- `TypedTexts` : WPF relit une propriété `UpdateSourceTrigger=PropertyChanged` après chaque frappe. Si l'accesseur nettoie la valeur
  (espaces retirés, liste séparée par « ; »), il rend `Show(valeur du preset)` et l'affecteur écrit `Keep(texte tapé, valeur)` :
  le champ garde ce qui est tapé tant que le preset garde la valeur qui en est tirée.
- `Ntlike.Gui.Infrastructure.BindingProxy` : liaisons depuis les colonnes de `DataGrid` (hors arbre visuel).

- `ListFilters.With(propres, Modified, Favorites, Different)` : les trois filtres de chaque longue liste, en dernier et avec les mêmes mots.
  « Modifiés » : ce que le preset change. « Différents de l'image » : ce que la construction changera vraiment ; sans image, rien.
- Étoiles : la page expose `Favorites => Session.Favorites["liste"]`, la ligne un identifiant stable d'une image à l'autre, et la grille porte
  `infra:FavoriteColumn.Path="FavoriteId" infra:FavoriteColumn.List="{Binding Favorites}"` : la colonne s'ajoute seule.

## Annuler, chercher, montrer un réglage
- **Annuler** : `UndoService` compare le preset entier après chaque `Session.MarkDirty()`. Une page n'a rien à déclarer : écrire dans le preset,
  puis appeler `MarkDirty()`. Une action nommée (import, assistant) passe un nom : `MarkDirty("Import : …")`. Dans un champ de texte, les
  frappes de suite sur le même réglage font une seule modification.
- Après « Annuler », `Session.PresetReplaced` est levé : une page qui recharge tout à cet événement est juste. Le preset est un autre objet : ne pas
  garder de référence vers une de ses parties, lire `Session.Preset` à chaque fois.
- `IUiDispatcher.PostLater` : après la frappe et les liaisons en cours ; c'est là que la modification est relevée.
- **Chercher** (`Ctrl+F`) : les pages, les réglages (`PresetNames`), les catalogues et le contenu de l'image sont trouvés sans rien déclarer. Une
  page à longue liste redéfinit `ShowItem(liste du preset, nom)` : onglet, filtres retirés, recherche remplie. Un champ est trouvé par son libellé
  (`FieldLocator`) : le même texte que `PresetNames.txt`, ou « Section : champ » si la section porte ce titre.
- **Modifications** (`Ctrl+M`) : `PresetComparison.Revert(avant, après, différences)` annule n'importe quelle différence ; une propriété ajoutée au preset
  y est sans rien écrire.

## Services et navigation propres à un domaine
- Les services d'un domaine (FOG, source, image montée...) s'enregistrent dans **leur propre fichier** :
  `[AppServiceModule] public static class FogServices { public static void Register(IServiceCollection services) { … } }`,
  découvert par `ServiceRegistration.AddNtlikeApp` (ne pas modifier `ServiceRegistration.cs` pour un domaine).
  Utiliser `TryAdd…` quand un service peut être remplacé par l'hôte ou les tests.
- Naviguer vers une page sans référencer son type : `messenger.Send(new NavigateToPageNamedRequest("SourceViewModel"))`.
- Nouveaux réglages : propriétés ajoutées en fin de `AppSettings`, avec valeur par défaut sûre et commentaire français.
- Nouveaux convertisseurs : fichier propre `Infrastructure/<Domaine>Converters.cs`, déclarés dans les ressources de la vue
  (`<UserControl.Resources>`), pas dans `Themes/Converters.xaml`.

## XAML
- Styles et ressources : `Themes/Colors.xaml`, `Themes/Converters.xaml`, `Themes/Inputs.xaml` (zones de texte, listes
  déroulantes, cases, boutons radio), `Themes/Containers.xaml` (défilement, onglets, sections repliables, listes,
  progression, infobulles), `Themes/Controls.xaml` (textes, cartes, boutons, tableaux, barre latérale).
  Les contrôles courants (`TextBox`, `PasswordBox`, `ComboBox`, `CheckBox`, `RadioButton`, `TabControl`, `Expander`, `GroupBox`,
  `ListBox`, `DataGrid`, `ProgressBar`, `ToolTip`, `ScrollBar`) ont déjà leur modèle : ne pas les redéfinir dans une vue.
- Texte d'exemple dans un champ vide : `infra:Placeholder.Text="ex. PC-%SERIAL%"` (ne remplace pas le libellé).
- Case en lecture seule dans un tableau : `DataGridCheckBoxColumn ElementStyle="{StaticResource GridCheckBox}"`.
- Case, bouton radio, liste ou champ modifiable d'une ligne de tableau : `UpdateSourceTrigger=PropertyChanged` obligatoire. Les liaisons
  d'une ligne attendent sinon la fin d'une édition qui n'a jamais lieu : le clic coche la case et rien n'est écrit.
- Texte sur fond sombre (journal, sortie d'exécution) : `Style="{StaticResource ConsoleList}"`, pinceaux `Console*Brush` et
  `SeverityToBrush` avec `ConverterParameter=Console`. Les autres pinceaux sont illisibles sur ce fond.
  Styles nommés : `PageTitleText`, `SectionTitleText`, `LabelText`, `CaptionText`, `MonoText`,
  `IconText`, `WarningText`, `ErrorText`, `CardBorder`, `InfoBanner`, `WarningBanner`, `Badge`, `PrimaryButton`,
  `SecondaryButton` (défaut), `DangerButton`, `LinkButton`, `ToolbarButton`, `MultilineTextBox`, `CodeTextBox`,
  `NavList`, `NavItem` ; modèle `RiskBadgeTemplate` (DataContext = `RiskLevel`).
- Convertisseurs : `BoolToVisibility`, `InverseBool`, `NullToVisibility`, `IsNull`, `EnumToBool` (boutons radio,
  `ConverterParameter=NomDeValeur`), `BytesToSize`, `RiskToBrush`, `RiskToLabel`, `SeverityToBrush`, `NavGroupTitle`,
  `CountToVisibility` ; `ConverterParameter=Invert` inverse les convertisseurs de visibilité.
- Champ écrit à la sortie (`LostFocus`) : `MainWindow` écrit celui qui a le focus avant tout raccourci, tout bouton et la fermeture.
- Styles des tableaux (`TrimmedCell`, `MonoCell`, `RowCheckBox`, `BusyLine`) : `Views/Shared/GridStyles.xaml`, repris par
  `RegistryStyles.xaml` et `RemoveStyles.xaml`.
- Mots de passe : `PasswordBox` + `infra:PasswordBoxAssistant.BoundPassword` (`xmlns:infra="clr-namespace:Ntlike.Gui.Infrastructure"`),
  converti aussitôt en `SecretValue` dans le ViewModel (proposer le stockage DPAPI par défaut).
- Liaisons vers la fenêtre (commandes globales) : `RelativeSource={RelativeSource AncestorType=Window}` ;
  depuis un modèle d'élément vers la page : `RelativeSource={RelativeSource AncestorType=UserControl}`.
- Les tests `XamlStaticTests` vérifient : XML bien formé, code-behind présent, clés de ressources existantes,
  chemins de liaison racine résolus sur le ViewModel par réflexion, une vue par page. Les liaisons dans les modèles,
  styles, colonnes de grille et celles avec `RelativeSource`/`ElementName`/`Source` ne sont pas vérifiées : relire.
- Pas de logique dans le code-behind au-delà de l'interface pure (focus, défilement, glisser-déposer).

## Textes : rien d'inutile
L'utilisateur est administrateur. L'interface montre des libellés et des commandes, pas des explications.
- **Une page = des libellés, des champs, des boutons.** Pas de sous-titre, d'introduction, de paragraphe, d'astuce, de note
  permanente ni de rappel de ce que fait la page. Une section a un titre de un à trois mots, seulement s'il y a plusieurs
  sections.
- Un libellé se comprend seul, sans phrase à côté. S'il ne suffit pas : infobulle d'**une** phrase (100 caractères au plus).
  Pas d'infobulle qui répète le libellé.
- Un exemple de valeur va dans le champ vide (`infra:Placeholder.Text="PC-{SERIAL:8}"`), pas à côté.
- Un message n'est visible que s'il demande une action : une ligne (120 caractères au plus), sous le champ concerné ou dans
  un seul bandeau ; le code et le détail (`ValidationIssue.Detail`) sont en infobulle. Un état normal ne s'annonce pas.
- Liste vide : deux ou trois mots (« Aucun pilote »), avec le bouton d'ajout.
- Bouton : un verbe, avec son complément s'il est ambigu (« Ajouter », « Retirer », « Importer un .reg »).
- `XamlTextTests` mesure les textes des vues (libellé 40 caractères, bouton 60, infobulle 100, aucun `InfoBanner`) ; les messages
  des ViewModels sont à relire.
- Boîte de confirmation : une question, et une phrase de conséquence si elle n'est pas évidente. Seulement avant une perte
  irréversible (disque, fichier, modifications d'une image montée) ou une action sur un serveur.
- Français, vocabulaire de Windows (« fonctionnalités », « capacités », « paquets », « pilotes », « fichier de réponses »,
  « jonction au domaine »).

## Liberté : rien n'est interdit
- Tout élément peut être retiré, ajouté ou remplacé, protégé ou non : aucune case grisée parce que le choix est risqué.
  Pastille de risque (`RiskBadgeTemplate`), conséquence en infobulle, avertissement sur la page « Appliquer ».
- Toute liste accepte une saisie libre (motif, nom, chemin) en plus du catalogue et du contenu de l'image montée.
- `AppSettings.ConfirmRiskyRemovals` (désactivé par défaut) rétablit une question avant un choix risqué.
- Seule une valeur que Windows ne peut pas accepter (chemin mal formé, nom invalide) est une erreur.

## Pages
| ViewModel | Titre | Groupe | Ordre | Sections du preset |
|---|---|---|---|---|
| `HomeViewModel` | Accueil | Source | 0 | — |
| `SourceViewModel` | Source | Source | 10 | — |
| `DownloadViewModel` | Télécharger | Source | 15 | — |
| `WorkspaceViewModel` | Espace de travail | Source | 20 | — |
| `InstalledViewModel` | Windows installé | Source | 25 | `deployment.upgrade` ; compare et applique tout le preset |
| `ComponentsViewModel` | Composants | Remove | 10 | `components` : ensembles, applications, applications système, capacités, paquets, `trimComponentStore` |
| `TasksViewModel` | Tâches planifiées | Remove | 20 | `components.removeTasks`, `components.disableTasks`, `components.enableTasks`, `additions.tasks` |
| `FilesViewModel` | Fichiers | Remove | 30 | `components.removePaths`, `settings.files`, `settings.oemFolder` |
| `UpdatesViewModel` | Mises à jour | Integrate | 10 | `updates` |
| `DriversViewModel` | Pilotes | Integrate | 20 | `drivers` |
| `FeaturesViewModel` | Fonctionnalités | Integrate | 30 | `features.enableFeatures`, `components.disableFeatures` |
| `LanguagesViewModel` | Langues | Integrate | 35 | `languages` |
| `AdditionsViewModel` | Ajouts | Integrate | 40 | `features.addCapabilities`, `features.addAppx` |
| `SoftwareViewModel` | Logiciels | Integrate | 50 | `postSetup.software` |
| `TweaksViewModel` | Réglages | Configure | 10 | `registry.tweaks` |
| `ServicesViewModel` | Services | Configure | 20 | `services`, `additions.services` |
| `RegistryViewModel` | Registre | Configure | 30 | `registry` |
| `SettingsViewModel` | Paramètres système | Configure | 40 | `settings`, `additions.power` |
| `DesktopViewModel` | Bureau | Configure | 50 | `settings.appearance`, `additions.shortcuts`, `additions.fonts` |
| `NetworkViewModel` | Réseau et sécurité | Configure | 60 | `additions` : cartes, proxy, lecteurs réseau, certificats, Wi-Fi, pare-feu, hosts, variables, imprimantes, stratégies |
| `UnattendViewModel` | Fichier de réponses | Configure | 70 | `unattend` |
| `DomainViewModel` | Domaine | Configure | 80 | `domain` |
| `PostSetupViewModel` | Post-installation | Configure | 90 | `postSetup` (scripts et options) |
| `CommandsViewModel` | Commandes | Configure | 100 | `commands` |
| `FogViewModel` | FOG | Deploy | 10 | `deployment.fog` |
| `PxeViewModel` | PXE | Deploy | 20 | `deployment.pxe` |
| `WdsViewModel` | WDS | Deploy | 30 | `deployment.wds` |
| `NetworkKitViewModel` | Kit réseau | Deploy | 40 | `deployment.network` |
| `SecureBootViewModel` | Secure Boot | Deploy | 50 | `secureBoot` |
| `BootImageViewModel` | Images de démarrage | Finish | 10 | `bootImage` |
| `MediaViewModel` | Support | Finish | 20 | `media` |
| `OutputViewModel` | Sortie | Finish | 30 | `output` |
| `ApplyViewModel` | Appliquer | Finish | 40 | — |
| `TrialViewModel` | Essai | Finish | 50 | `trial` |

## Tests de l'interface
- `TestHost` (conteneur configuré comme l'application) + doublures : `FakeDialogService`, `FakeClipboard`,
  `FakeDismService` (éditions, contenu de l'image, montages, erreurs injectables `FailNext`, `Delay`),
  `FakeImageInventory` (services, tâches, applications système, paquets, pilotes, fichiers et clés de registre de l'image),
  `FakeProcessRunner` (réponses par prédicat, demandes enregistrées), `FakeFileSystem` (chemins Windows en mémoire).
  Remplacer un service : `new TestHost(s => s.AddSingleton<IDismService>(dism))`.
- Les doublures propres à un domaine vont dans le dossier de tests du domaine (`tests/Ntlike.App.Tests/ViewModels/<Domaine>/`).

## Affichage réel des pages (`tests/Ntlike.Gui.Tests`)
- Chaque page est affichée dans la vraie `MainWindow`, avec les doublures ci-dessus : preset vierge, image Windows 11 montée
  (`SampleImage`), journal ouvert, puis chaque modèle livré. Le projet se compile partout, mais ses tests ne tournent que sous
  Windows (donc en CI).
- Chaque page est parcourue : premier `TabControl` onglet par onglet, sections repliées ouvertes, listes déroulantes dépliées,
  premier élément sélectionné dans les listes sans sélection.
- Le test échoue sur : vue absente, erreur de liaison (modèles, styles et colonnes compris), ressource introuvable, exception,
  erreur écrite au journal ou montrée dans une boîte de dialogue pendant le chargement.
- `TypingTests` tape « ab cd, e; f » dans chaque champ lié visible, caractère par caractère : le champ doit encore le montrer. Un
  champ qui n'accepte qu'un autre texte se déclare dans `OtherTexts`.
- Dans le même passage, `ChoiceAudit` actionne chaque case, bouton radio, liste, section repliée et mot de passe **par le contrôle**,
  comme un clic, puis compare ce qu'il montre avec ce que le programme a reçu. Un test qui écrit la propriété du ViewModel ne voit pas
  une liaison muette. Un refus voulu se déclare dans `IsRefusal`. Chaque choix d'une liste courte est fait tour à tour, et ce qu'il
  montre alors (champs, cases, sections) est essayé avant le suivant.
- `GestureTests` lit le résultat du même passage (`WindowWalk`), qui fait aussi chaque **geste** :
  - boutons, liens et entrées de menu (`ButtonAudit`) : ni erreur, ni travail sans fin, un effet visible. Un bouton gris alors que sa
    commande est possible échoue (`NotifyCanExecuteChanged` oublié), comme un bouton qu'aucun scénario ne rend utilisable. Les raisons
    admises sont dans `KnownWithoutEffect` et `KnownNeverEnabled`.
  - en-têtes de colonne (`SortAudit`) : l'ordre suit ce que la colonne montre. Une version, un nom numéroté ou un compte écrit en
    toutes lettres se trie par `NaturalText` ou par sa valeur, avec `SortMemberPath`.
  - raccourcis et Tab (`KeyAudit`), dépôts de fichiers (`DropAudit`), fenêtres secondaires (`DialogAudit`).
  - gestes propres aux listes (`ListAudit`) : case d'un tableau ouverte par F2 (les raccourcis de la liste ne touchent alors que le texte,
    Échap rend la case, Entrée l'écrit), lignes choisies cochées ensemble, liste qui sert de menu, arborescence, date, onglet intérieur,
    Entrée dans un champ.
  - `EveryControlIsReached` compare les contrôles liés écrits dans les vues avec ceux que le passage complet a essayés : un champ
    qu'aucun scénario ne montre échoue. Il faut un scénario, ou une raison dans `KnownUnreached`.
  - Un nouveau service qui touche l'ordinateur ou le réseau se remplace dans `GestureDoubles` : tous les boutons sont actionnés.
  - Le passage ordinaire ne joue que les scénarios de `WindowWalk.Usual`, qui montrent la plupart des contrôles en quelques minutes.
    Ceux de `Brief` y ajoutent la saisie, les choix et les listes des champs que les premiers n'ont pas.
    `NTLIKE_GUI_WALK=tout` les joue tous, avec chaque état des fenêtres secondaires (40 minutes sur quatre processeurs) : lui seul
    dit qu'un bouton n'est jamais utilisable. À lancer après l'ajout d'une page, d'un bouton ou d'un scénario. Le programme y garde
    moins de 1 Go, mais Wine ne rend pas la mémoire de ses polices : jusqu'à 10 Go, donc un seul passage complet à la fois.
  - `NTLIKE_GUI_WALK=saisie` joue tous les scénarios, sans les boutons ni les touches : 20 minutes, après l'ajout d'un champ ou d'une liste.
  - `NTLIKE_GUI_WALK=image,vide` limite le passage à ces scénarios, pour mettre au point un essai ; « dialogues » désigne les fenêtres
    secondaires. `NTLIKE_GUI_WALK_LOG=FICHIER` suit le passage et finit par les scénarios où chaque geste est possible (lignes « OU ») :
    de quoi refaire `Usual`.
- Un aperçu s'écrit un peu après la dernière frappe, sans que la page se dise occupée : `GuiSession` l'attend 120 ms au premier affichage
  de chaque état d'une page, puis 10 ms. Les captures l'attendent toujours. Seule la taille minimale cherche les éléments coupés.
- À la taille minimale (1000 × 620), aucun texte ni contrôle ne doit être coupé ou hors de portée. Un élément accessible par
  défilement est accepté, un texte coupé volontairement (`TextTrimming`) aussi.
- Mode « captures » : `Ntlike.Gui.Tests.exe --snapshots DOSSIER [--pages Source,Apply] [--scenarios vide,image]
  [--sizes 1320x860,1000x620]` écrit un PNG par page (plus la page entière si elle défile) et `rapport.txt`. Sans `--pages`,
  un scénario n'affiche que ses pages.
  La CI Windows publie les captures dans l'artefact `gui-snapshots`.
- Une page qui a besoin d'autres données pour être remplie : ajouter ses scénarios dans
  `tests/Ntlike.Gui.Tests/Scenarios/<Domaine>Scenarios.cs` (classe `IGuiScenarioSource`, découverte par réflexion), avec dans
  `Pages` les seules pages qu'ils changent : toutes les pages passent déjà par les scénarios `vide`, `image` et `modele-*`.
