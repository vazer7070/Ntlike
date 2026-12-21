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
- Ne jamais utiliser `WeakReferenceMessenger.Default` directement : injecter `IMessenger`.
- Les opérations longues sont `async` (commandes `[RelayCommand]` asynchrones avec `CancellationToken` si annulables),
  ne bloquent pas le thread d'interface, et rapportent la progression via `BusyService.Report`.

## XAML
- Styles et ressources : `Themes/Colors.xaml`, `Themes/Controls.xaml`, `Themes/Converters.xaml`.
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
