# Conventions de l'interface (WPF + MVVM)

## Pages
- Une page = un ViewModel `Ntlike.App.ViewModels.Pages.XxxViewModel : PageViewModel` + une vue
  `src/Ntlike.Gui/Views/XxxView.xaml` (`UserControl`, classe `Ntlike.Gui.Views.XxxView`).
  Les pages sont découvertes par réflexion (`ServiceRegistration.DiscoverPageTypes`) et enregistrées en singletons ;
  la vue est trouvée par convention (`ViewLocator`). Aucun enregistrement manuel.
- Propriétés obligatoires : `Title` (barre latérale, unique), `Glyph` (Segoe Fluent Icons, ex. `"\uE74D"`),
  `Group` (`NavGroup`), `Order` ; `Subtitle` recommandé (une phrase).
- La fenêtre principale affiche le titre et le sous-titre : **la vue ne les répète pas**.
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
  ne bloquent pas le thread d'interface, et rapportent la progression via `BusyService.Report`.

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
  `DetailHeader` affiche une colonne « détail » (nom complet du paquet, état...). La vue doit recevoir une hauteur bornée.
- `ImageTargetsViewModel(() => item.Targets, v => item.Targets = v, Session.MarkDirty)` : cases Installation / WinRE /
  WinPE / Programme d'installation pour les éléments ciblant des images (mises à jour, pilotes...).
- `Choice<T>` et `Choices.ForEnum<T>(libellé, exclusions...)` : listes déroulantes à libellés français
  (`DisplayMemberPath="Label" SelectedValuePath="Value"`).
- `ImageStatusViewModel(Session, messenger) { NotMountedText = "…" }` : bandeau « édition montée / aucune édition montée »
  avec bouton vers la page Source, pour les pages qui lisent le contenu de l'image.
- `Ntlike.Gui.Infrastructure.BindingProxy` : liaisons depuis les colonnes de `DataGrid` (hors arbre visuel).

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
- Texte sur fond sombre (journal, sortie d'exécution) : `Style="{StaticResource ConsoleList}"`, pinceaux `Console*Brush` et
  `SeverityToBrush` avec `ConverterParameter=Console`. Les autres pinceaux sont illisibles sur ce fond.
  Styles nommés : `PageTitleText`, `PageSubtitleText`, `SectionTitleText`, `LabelText`, `CaptionText`, `MonoText`,
  `IconText`, `WarningText`, `ErrorText`, `CardBorder`, `InfoBanner`, `WarningBanner`, `Badge`, `PrimaryButton`,
  `SecondaryButton` (défaut), `DangerButton`, `LinkButton`, `ToolbarButton`, `MultilineTextBox`, `CodeTextBox`,
  `NavList`, `NavItem` ; modèle `RiskBadgeTemplate` (DataContext = `RiskLevel`).
- Convertisseurs : `BoolToVisibility`, `InverseBool`, `NullToVisibility`, `IsNull`, `EnumToBool` (boutons radio,
  `ConverterParameter=NomDeValeur`), `BytesToSize`, `RiskToBrush`, `RiskToLabel`, `SeverityToBrush`, `NavGroupTitle`,
  `CountToVisibility` ; `ConverterParameter=Invert` inverse les convertisseurs de visibilité.
- Mots de passe : `PasswordBox` + `infra:PasswordBoxAssistant.BoundPassword` (`xmlns:infra="clr-namespace:Ntlike.Gui.Infrastructure"`),
  converti aussitôt en `SecretValue` dans le ViewModel (proposer le stockage DPAPI par défaut).
- Liaisons vers la fenêtre (commandes globales) : `RelativeSource={RelativeSource AncestorType=Window}` ;
  depuis un modèle d'élément vers la page : `RelativeSource={RelativeSource AncestorType=UserControl}`.
- Les tests `XamlStaticTests` vérifient : XML bien formé, code-behind présent, clés de ressources existantes,
  chemins de liaison racine résolus sur le ViewModel par réflexion, une vue par page. Les liaisons dans les modèles,
  styles, colonnes de grille et celles avec `RelativeSource`/`ElementName`/`Source` ne sont pas vérifiées : relire.
- Pas de logique dans le code-behind au-delà de l'interface pure (focus, défilement, glisser-déposer).

## Textes
- Français, phrases courtes, vocabulaire de Windows (« fonctionnalités », « capacités », « paquets », « pilotes »,
  « fichier de réponses », « jonction au domaine »). Expliquer les risques (pastille de risque + infobulle).
- Toute suppression risquée demande confirmation (`IDialogService.Confirm(…, isDanger: true)`) si
  `AppSettings.ConfirmRiskyRemovals`.

## Tests de l'interface
- `TestHost` (conteneur configuré comme l'application) + doublures : `FakeDialogService`, `FakeClipboard`,
  `FakeDismService` (éditions, contenu de l'image, montages, erreurs injectables `FailNext`, `Delay`),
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
- À la taille minimale (1000 × 620), aucun texte ni contrôle ne doit être coupé ou hors de portée. Un élément accessible par
  défilement est accepté, un texte coupé volontairement (`TextTrimming`) aussi.
- Mode « captures » : `Ntlike.Gui.Tests.exe --snapshots DOSSIER [--pages Source,Apply] [--scenarios vide,image]
  [--sizes 1320x860,1000x620]` écrit un PNG par page (plus la page entière si elle défile) et `rapport.txt`.
  La CI Windows publie les captures dans l'artefact `gui-snapshots`.
- Une page qui a besoin d'autres données pour être remplie : ajouter ses scénarios dans
  `tests/Ntlike.Gui.Tests/Scenarios/<Domaine>Scenarios.cs` (classe `IGuiScenarioSource`, découverte par réflexion).
