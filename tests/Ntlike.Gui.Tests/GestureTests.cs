using System.Text.RegularExpressions;
using System.Xml.Linq;
using Ntlike.Gui.Tests.Infrastructure;

namespace Ntlike.Gui.Tests;

/// <summary>Chaque bouton et chaque en-tête de colonne, actionné dans la vraie fenêtre par le parcours de <see cref="WindowWalk"/>.</summary>
public partial class GestureTests
{
    private const string Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    /// <summary>Refus attendus : commande, début du message, raison. Le bouton marche, c'est l'exemple qui n'a pas de quoi répondre.</summary>
    private static readonly (string Command, string Message, string Reason)[] KnownRefusals =
    [
        ("UseCommand", "Source introuvable", "l'image proposée n'existe pas dans les fichiers simulés"),
        ("UseThisComputerCommand", "Cet ordinateur n'a pas de proxy", "la doublure n'en a pas"),
        ("Wds", "Aucune réponse de WDS", "la doublure ne répond qu'aux lectures de son scénario"),
        ("Wds", "Image Windows à importer introuvable", "rien n'est construit"),
        ("", "Place insuffisante", "disque de la machine d'essai"),
        ("EditTextCommand", "lib : pas un fichier", "la dernière ligne est un lien vers un dossier"),
        ("Fog", "FOG refuse ces identifiants", "le preset de l'exemple n'a pas le jeton du serveur simulé"),
        ("ReadFleetCommand", "FOG refuse ces identifiants", "le preset de l'exemple n'a pas le jeton du serveur simulé"),
        ("SaveCommand", "Indiquez au moins une adresse MAC", "poste nouveau, encore vide"),
        ("SaveCommand", "Le nom de l'entrée ne peut pas être vide", "entrée nouvelle, encore vide"),
        ("ConnectCommand", "la variable d'environnement", "secret des modèles, à définir sur le poste"),
        ("BuildCommand", "la variable d'environnement", "secret des modèles, à définir sur le poste"),
        ("SendCommand", "Indiquez le serveur, ou l'adresse web", "preset sans serveur"),
        ("SendCommand", "Aucun modèle à envoyer", "preset sans modèle"),
        ("SendCommand", "en échec", "le serveur simulé ne range aucun fichier"),
        ("ComputeHashCommand", "Choisissez d'abord le fichier", "preset sans programme"),
        ("OpenFolderCommand", "Dossier absent", "rien n'est construit"),
        ("PrepareCommand", "DISM ne peut pas lire le fichier téléchargé", "fichier simulé"),
        ("DownloadView | ResumeCommand", "DISM ne peut pas lire le fichier téléchargé", "fichier simulé"),
        ("DownloadMissingCommand", "n'est pas un ISO lisible", "fichier simulé"),
        ("LanguageFilesView | ResumeCommand", "n'est pas un ISO lisible", "fichier simulé"),
        ("PxeLinuxView", "pas l'ISO d'un système Linux", "le fichier choisi est vide"),
        ("BuildQueueView", "Source introuvable", "l'image de l'exemple n'existe pas dans les fichiers simulés"),
        ("NetworkKitBuildView", "source introuvable", "l'image de l'exemple n'existe pas dans les fichiers simulés"),
        ("FogHostTaskView", "postes sur 5 en échec", "des postes de l'exemple n'ont pas d'image"),
        ("SendCommand", "dossier de pilotes introuvable", "dossier d'exemple, absent du disque"),
        ("ComputeHashCommand", "Fichier introuvable", "programme d'exemple, absent du disque"),
        ("ImportFromImageCommand", "Fichier introuvable", "l'image de l'exemple n'est pas sur le disque"),
        ("AddCommand", "Le paquet ne contient aucun pilote", "fichier simulé"),
        ("DriverPacksView", "Archive .zip illisible", "fichier simulé"),
        ("", "Le fichier a changé sur le serveur", "serveur simulé, d'une autre taille"),
        ("PxeView", "Nom introuvable", "le réseau simulé n'a aucun serveur"),
        ("ResumeCommand", "Ce plan est un aperçu", "plan d'exemple, sans secret"),
        ("Installed", "Langue du support", "support d'une autre langue que ce Windows"),
        ("RunCommand", "Image introuvable", "aucune image n'est construite"),
        ("LoadCommand", "Chemin incomplet", "le parcours a rempli le champ d'un mot"),
        ("RunCommand", "ne se démarre pas dans une machine virtuelle", "fichier simulé"),
        ("AskCommand", "Demande refusée", "le serveur simulé ne connaît pas l'ordinateur"),
        ("EmbedCommand", "Fichier introuvable", "script d'exemple, absent du disque"),
        ("FolderCommand", "Choix", "le dossier choisi n'est pas dans les fichiers simulés"),
        ("LoadCommand", "Choix", "le dossier choisi n'est pas dans les fichiers simulés"),
        ("ImportUpdateFolderCommand", "Aucune mise à jour", "le dossier choisi est vide"),
        ("DraftCommand", "Donnez un install.wim", "aucune image n'est désignée"),
        ("NetworkKitMenuPane", "Choisissez un fichier de", "le fichier choisi n'est pas dans le partage"),
        ("ActionCommand", "Lecture impossible", "le programme de l'exemple n'existe pas"),
        ("ShowActivityCommand", "aucun pilote (.inf)", "le téléchargement que la ligne montre finit pendant le clic : son paquet simulé est vide"),
        ("", "choix.", "le parcours a choisi un fichier vide : NTLike le nomme et dit pourquoi il ne le lit pas"),
    ];

    /// <summary>Utilisables un instant seulement.</summary>
    private static readonly string[] KnownMissed =
    [
        // La ligne d'un travail en cours : celui des doublures finit aussitôt. MainWindowTests l'essaie.
        "MainWindow | ShowActivityCommand",

        // Entrée déjà actionnée sous BuildQueueView, revue alors que la ligne de son menu a disparu.
        "? | clic Construire malgré les erreurs",
    ];

    private const string SameAnswer = "les doublures répondent deux fois la même chose";
    private const string AlreadySo = "la ligne choisie est déjà dans cet état";
    private const string AlreadyShown = "la page demandée est déjà affichée";
    private const string Instant = "le travail des doublures est fini aussitôt : rien à arrêter";
    private const string Unused = "aucune page ne montre cette vue";
    private const string SeveralLines = "PostSetupListTests les actionne : ils demandent plusieurs lignes choisies, et le parcours n'en choisit qu'une";
    private const string FakeWork = "le travail de l'exemple est une doublure";

    /// <summary>Boutons dont l'effet ne se voit pas ici : vue et commande, puis raison.</summary>
    private static readonly Dictionary<string, string> KnownWithoutEffect = new(StringComparer.Ordinal)
    {
        ["ComponentsView | KeepCommand"] = AlreadySo,
        ["DriverPackSearchView | AddCommand"] = "le pack choisi est déjà dans la liste",
        ["InstalledUpgradeView | CheckCommand"] = SameAnswer,
        ["AdditionsView | RefreshCommand"] = SameAnswer,
        ["ApplyView | RefreshCommand"] = "seule la place libre du disque change, quand un autre programme écrit",
        ["CapabilityAdditionsView | RefreshCommand"] = SameAnswer,
        ["ComposeView | CheckAllCommand"] = SameAnswer,
        ["FogHostSyncView | CheckCommand"] = SameAnswer,
        ["InstalledUpdatesView | ReadKeepCommand"] = SameAnswer,
        ["InstalledUpgradeView | ReadResultCommand"] = SameAnswer,
        ["DownloadView | RefreshCommand"] = SameAnswer,
        ["DriverHardwareView | RefreshCommand"] = SameAnswer,
        ["DriverPackSearchView | RefreshCommand"] = SameAnswer,
        ["DriversView | RefreshCommand"] = SameAnswer,
        ["FeaturesView | RefreshCommand"] = SameAnswer,
        ["FileExplorerView | ReloadCommand"] = SameAnswer,
        ["FogMenuView | RefreshCommand"] = SameAnswer,
        ["FogTasksView | RefreshCommand"] = SameAnswer,
        ["InstalledUpdatesView | ReadHistoryCommand"] = SameAnswer,
        ["InstalledUpgradeView | ScanCommand"] = SameAnswer,
        ["LanguagesView | RefreshCommand"] = SameAnswer,
        ["LinuxHostView | CheckCommand"] = SameAnswer,
        ["MediaExplorerView | ReloadCommand"] = SameAnswer,
        ["NetworkKitDriversPane | RefreshCommand"] = SameAnswer,
        ["NetworkKitMenuPane | ReloadMenuCommand"] = SameAnswer,
        ["OnlineUpdatesView | MoreCommand"] = SameAnswer,
        ["OnlineUpdatesView | RefreshCommand"] = SameAnswer,
        ["OnlineUpdatesView | SearchCommand"] = SameAnswer,
        ["PxeView | RefreshCardsCommand"] = SameAnswer,
        ["RegistryView | RefreshCommand"] = SameAnswer,
        ["RegistryView | RefreshFilesCommand"] = SameAnswer,
        ["TrialView | RefreshHostCommand"] = SameAnswer,
        ["UpdatesView | RefreshCommand"] = SameAnswer,
        ["UsbKeyDialog | RefreshCommand"] = SameAnswer,
        ["WorkspaceView | RefreshLeftoversCommand"] = SameAnswer,
        ["WorkspaceView | RefreshToolsCommand"] = SameAnswer,
        ["CapabilityAdditionsView | ResetCommand"] = AlreadySo,
        ["DriverRemovalView | ResetCommand"] = AlreadySo,
        ["ComponentsView | RestoreCommand"] = AlreadySo,
        ["FeaturesView | ResetCommand"] = AlreadySo,
        ["FileExplorerView | RestoreCommand"] = AlreadySo,
        ["LinuxInstalledView | RestoreCommand"] = AlreadySo,
        ["LinuxMediaExplorerView | RestoreCommand"] = AlreadySo,
        ["MediaExplorerView | RestoreCommand"] = AlreadySo,
        ["LinuxServicesView | ResetCommand"] = AlreadySo,
        ["LinuxSettingsView | ResetCommand"] = AlreadySo,
        ["TasksView | RestoreCommand"] = AlreadySo,
        ["RegistryView | GoCommand"] = AlreadyShown,
        ["MainWindow | ShowSourceCommand"] = AlreadyShown,
        ["MainWindow | ShowWorkspaceCommand"] = AlreadyShown,
        ["BuildQueueView | StopCommand"] = FakeWork,
        ["ConversionDialog | CancelCommand"] = FakeWork,
        ["ConversionDialog | ShowResultCommand"] = FakeWork,
        ["ConversionDialog | StartCommand"] = FakeWork,
        ["DifferencesView | RevertCommand"] = FakeWork,
        ["OnlineUpdatesView | PauseCommand"] = FakeWork,
        ["UsbKeyDialog | CancelCommand"] = FakeWork,
        ["UsbKeyDialog | CreateCommand"] = FakeWork,
    };

    /// <summary>Commandes qu'aucun scénario ne rend utilisables, avec la raison.</summary>
    private static readonly Dictionary<string, string> KnownNeverEnabled = new(StringComparer.Ordinal)
    {
        ["ComposeView | CancelCheckCommand"] = Instant,
        ["CommandsView | StopCommand"] = Instant,
        ["DownloadView | CancelCommand"] = Instant,
        ["DriverContentsView | AnalyzeCancelCommand"] = Instant,
        ["DriversView | ExportHostDriversCancelCommand"] = Instant,
        ["FileExplorerView | ExtractCancelCommand"] = Instant,
        ["InstalledView | CancelRunCommand"] = Instant,
        ["LinuxExplorerView | ExtractCancelCommand"] = Instant,
        ["LinuxSoftwareView | CancelHashCommand"] = Instant,
        ["OfflineJoinView | StopCommand"] = Instant,
        ["SoftwareView | CancelHashCommand"] = Instant,
        ["SoftwareView | CancelScanCommand"] = Instant,
        ["ApplyView | ForgetPromptedSecretsCommand"] = "aucune doublure ne demande de mot de passe pendant une construction",
        ["ApplyView | ShowArtifactCommand"] = "aucun fichier n'est construit",
        ["FogReportDetailView | OpenImageReportCommand"] = "le rapport de l'exemple n'a pas celui de son image",
        ["FogReportsView | BrowseFolderCommand"] = "les rapports de l'exemple viennent de FOG, pas d'un dossier",
        ["InstalledView | RestartCommand"] = "redémarre l'ordinateur",
        ["LinuxHostView | RestartCommand"] = "redémarre l'ordinateur",
        ["LinuxServicesView | DisableStartersCommand"] = "les services de l'exemple n'ont pas de déclencheur",
        ["PresetImportView | ReadWifiKeysCommand"] = "l'import de l'exemple a déjà ses clés",
        ["MainWindow | ShowActivityCommand"] = "la ligne ne dure que le temps d'un téléchargement ; MainWindowTests essaie la commande",
        ["SoftwareItemView | CopyProductCodeCommand"] = "il faut un vrai .msi",
        ["SoftwareItemView | DetectProductCommand"] = "il faut un vrai .msi",
        ["ChecklistView | CheckVisibleCommand"] = Unused,
        ["ChecklistView | ClearFiltersCommand"] = Unused,
        ["ChecklistView | UncheckVisibleCommand"] = Unused,
    };

    /// <summary>Contrôles qu'aucun scénario ne montre : vue, type et propriété, puis raison.</summary>
    private static readonly Dictionary<string, string> KnownUnreached = new(StringComparer.Ordinal)
    {
        ["BatchEditView | CheckBox | ContinueOnError"] = SeveralLines,
        ["BatchEditView | CheckBox | Enabled"] = SeveralLines,
        ["BatchEditView | ComboBox | StageIndex"] = SeveralLines,
        ["ChecklistView | CheckBox | HideUnavailable"] = Unused,
        ["ChecklistView | CheckBox | IsChecked"] = Unused,
        ["ChecklistView | CheckBox | ShowCheckedOnly"] = Unused,
        ["ChecklistView | ComboBox | SelectedCategory"] = Unused,
        ["ChecklistView | DataGrid | SelectedItem"] = Unused,
        ["ChecklistView | TextBox | SearchText"] = Unused,
        ["FogHostSyncView | CheckBox | IsChecked"] = "« Renommer », essayé avant, vide la liste des écarts",
        ["FogReportsView | KeyBinding | RefreshCommand"] = "Entrée fait ce que fait « Actualiser », et son champ ne se montre que pour les rapports d'un dossier",
    };

    [Fact]
    public void EveryButtonWorks()
    {
        var problems = WindowWalk.Everywhere.Buttons.Problems.Where(p => !IsKnownRefusal(p)).ToList();

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    private static bool IsKnownRefusal(string problem) =>
        !problem.Contains("exception : ", StringComparison.Ordinal)
        && KnownRefusals.Any(k => problem.Contains(k.Command, StringComparison.Ordinal) && problem.Contains(k.Message, StringComparison.Ordinal));

    [Fact]
    public void EveryButtonHasAnEffect()
    {
        var useless = WindowWalk.Everywhere.Buttons.WithoutEffect.Where(b => !KnownWithoutEffect.ContainsKey(string.Join(" | ", b.Key.Split(" | ")[1..3]))).Select(b => $"{b.Key} [{b.Value}]").ToList();

        Assert.True(useless.Count == 0, string.Join(Environment.NewLine, useless));
    }

    /// <summary>
    /// Un bouton que rien ne rend utilisable ne servira jamais : il faut un scénario qui le montre, ou une raison. Seul le passage complet
    /// (<c>NTLIKE_GUI_WALK=tout</c>) peut le dire.
    /// </summary>
    [Fact]
    public void EveryButtonCanBeUsed()
    {
        var buttons = WindowWalk.Everywhere.Buttons;
        var unused = Written()
            .Where(b => !buttons.Commands.Any(c => c.Value && c.Key.Command == b.Command && (b.IsShared || c.Key.View == b.View)))
            .Select(b => $"{b.View} | {b.Command}{(buttons.Commands.Keys.Any(c => c.Command == b.Command && (b.IsShared || c.View == b.View)) ? " (toujours gris)" : " (jamais affiché)")}")
            .Where(b => !KnownNeverEnabled.ContainsKey(b[..b.IndexOf(" (", StringComparison.Ordinal)]))
            .Distinct().ToList();
        var lost = buttons.Missed.Where(b => !KnownMissed.Contains(string.Join(" | ", b.Split(" | ")[1..3]))).Select(b => "jamais essayé : " + b).ToList();

        Assert.True(!WindowWalk.IsComplete || unused.Count + lost.Count == 0, string.Join(Environment.NewLine, unused.Concat(lost)) + Environment.NewLine + "Toujours gris : " + string.Join(Environment.NewLine, buttons.NeverEnabled));
        Assert.True(WindowWalk.IsPartial || buttons.Pressed > (WindowWalk.IsComplete ? 800 : 400), $"{buttons.Pressed} boutons seulement.");
    }

    /// <summary>
    /// Champs, cases, listes et raccourcis écrits dans les vues : le passage complet les atteint tous, ou dit pourquoi. Sans cela, un contrôle
    /// qu'aucun scénario ne montre ne serait jamais essayé, et rien ne le dirait.
    /// </summary>
    [Fact]
    public void EveryControlIsReached()
    {
        var walk = WindowWalk.Everywhere;
        var written = WrittenControls();
        var unreached = written.Where(c => !WindowWalk.Reached.Any(r => c.IsShared ? r[r.IndexOf(" | ", StringComparison.Ordinal)..] == c.Name[c.Name.IndexOf(" | ", StringComparison.Ordinal)..] : r == c.Name))
            .Select(c => c.Name).ToList();

        Assert.True(written.Count > 700, $"{written.Count} contrôles lus.");
        Assert.True(!WindowWalk.IsComplete || unreached.All(KnownUnreached.ContainsKey), string.Join(Environment.NewLine, unreached.Where(u => !KnownUnreached.ContainsKey(u))));
        Assert.NotNull(walk);
    }

    [Fact]
    public void EveryColumnSortsByWhatItShows()
    {
        var sorts = WindowWalk.Everywhere.Sorts;

        Assert.True(sorts.Problems.Count == 0, string.Join(Environment.NewLine, sorts.Problems.Concat(sorts.Undecided.Select(u => "sans deux valeurs : " + u))));
        Assert.True(WindowWalk.IsPartial || sorts.Sorted.Count > (WindowWalk.IsComplete ? 180 : 100), $"{sorts.Sorted.Count} colonnes seulement.");
    }

    /// <summary>Raccourcis des listes et des champs, sans, avec une et avec deux lignes choisies.</summary>
    [Fact]
    public void EveryShortcutWorks_AndLeavesTheFieldsAlone()
    {
        var keys = WindowWalk.Everywhere.Keys;
        var problems = keys.Problems.Where(p => !IsKnownRefusal(p)).ToList();
        var never = keys.Shortcuts.Where(s => !s.Value).Select(s => "jamais possible : " + s.Key);

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems.Concat(never)));
        Assert.True(WindowWalk.IsPartial || (keys.Shortcuts.Count(s => s.Value) > 60 && keys.Stops > 500), $"{keys.Shortcuts.Count(s => s.Value)} raccourcis, {keys.Stops} arrêts, {keys.Fields.Count} champs.");
    }

    [Fact]
    public void EveryDoubleClickWorks()
    {
        var clicks = WindowWalk.Everywhere.Keys.DoubleClicks;

        Assert.All(clicks, c => Assert.True(c.Value, $"{c.Key} : le double clic ne change rien"));
        Assert.True(WindowWalk.IsPartial || clicks.Count >= 3, string.Join(Environment.NewLine, clicks.Keys));

        // Deux pages partagent une vue : une ligne dans l'une suffit.
        var empty = WindowWalk.Everywhere.Keys.WithoutRow.Where(l => !clicks.Keys.Any(c => ListOf(c) == ListOf(l))).ToList();
        Assert.True(!WindowWalk.IsComplete || empty.Count == 0, "sans ligne : " + string.Join(", ", empty));

        static string ListOf(string key) => key[key.IndexOf(" | ", StringComparison.Ordinal)..];
    }

    /// <summary>Fenêtres secondaires : leurs champs, leurs choix, leurs boutons, Entrée et Échap.</summary>
    [Fact]
    public void EveryDialogAnswersToItsControls()
    {
        var dialogs = WindowWalk.Everywhere.Dialogs;

        Assert.True(dialogs.Problems.Count == 0, string.Join(Environment.NewLine, dialogs.Problems));
        Assert.True(WindowWalk.IsPartial || dialogs.Opened > 40, $"{dialogs.Opened} ouvertures seulement.");
    }

    /// <summary>Cases de tableau, lignes cochées ensemble, listes qui servent de menu, arborescences, dates, onglets intérieurs, Entrée dans un champ.</summary>
    [Fact]
    public void EveryListGestureWorks()
    {
        var lists = WindowWalk.Everywhere.Lists;
        var tried = string.Join(", ", lists.Kinds.Select(k => $"{k.Value} {k.Key}"));

        Assert.True(lists.Problems.Count == 0, string.Join(Environment.NewLine, lists.Problems));
        Assert.True(WindowWalk.IsPartial || lists.Kinds.Count == ListAudit.KindCount, tried);
    }

    [Fact]
    public void EveryDropReachesThePage()
    {
        var drops = WindowWalk.Everywhere.Drops;
        var tried = string.Join(Environment.NewLine, drops.Targets.Select(t => $"{t.Key} : {string.Join(", ", t.Value)}"));

        Assert.True(drops.Problems.Count == 0, string.Join(Environment.NewLine, drops.Problems) + Environment.NewLine + tried);
        Assert.True(WindowWalk.IsPartial || drops.Targets.Count >= 15, tried);
    }

    /// <summary>Boutons et entrées de menu écrits dans les vues : vue et commande.</summary>
    private static List<(string View, string Command, bool IsShared)> Written()
    {
        var assembly = typeof(GestureTests).Assembly;
        var buttons = new List<(string, string, bool)>();
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.StartsWith("vue/", StringComparison.Ordinal)))
        {
            using var stream = assembly.GetManifestResourceStream(name)!;
            var root = XDocument.Load(stream).Root!;
            foreach (var element in root.Descendants().Where(e => e.Name.NamespaceName == Presentation && e.Name.LocalName is "Button" or "RepeatButton" or "MenuItem"))
            {
                if (BindingPath().Match((string?)element.Attribute("Command") ?? string.Empty) is { Success: true } path)
                {
                    buttons.Add((Path.GetFileNameWithoutExtension(name[4..]), path.Groups[1].Value[(path.Groups[1].Value.LastIndexOf('.') + 1)..], root.Name.LocalName == "ResourceDictionary"));
                }
            }
        }

        return buttons.Distinct().ToList();
    }

    /// <summary>Contrôles à saisir ou à choisir et raccourcis écrits dans les vues, nommés comme <see cref="WindowWalk.Reached"/>.</summary>
    private static List<(string Name, bool IsShared)> WrittenControls()
    {
        var assembly = typeof(GestureTests).Assembly;
        var controls = new List<(string, bool)>();
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.StartsWith("vue/", StringComparison.Ordinal)))
        {
            using var stream = assembly.GetManifestResourceStream(name)!;
            var root = XDocument.Load(stream).Root!;
            foreach (var element in root.Descendants().Where(e => e.Name.NamespaceName == Presentation))
            {
                var bindings = (element.Name.LocalName switch
                {
                    "TextBox" when (string?)element.Attribute("IsReadOnly") != "True" => ["Text"],
                    "ComboBox" => ["SelectedItem", "SelectedValue", "SelectedIndex", "Text"],
                    "ListBox" or "DataGrid" or "TabControl" => ["SelectedItem", "SelectedValue", "SelectedIndex"],
                    "CheckBox" or "RadioButton" or "ToggleButton" => ["IsChecked"],
                    "PasswordBox" => ["PasswordBoxAssistant.BoundPassword"],
                    "Expander" => ["IsExpanded"],
                    "DatePicker" => ["SelectedDate"],
                    "KeyBinding" when element.Parent?.Parent != root => ["Command"],
                    _ => Array.Empty<string>(),
                }).Select(p => element.Attributes().FirstOrDefault(a => a.Name.LocalName == p)?.Value).OfType<string>().ToList();
                if (bindings.Count == 0 && element.Name.LocalName == "ComboBox" && (string?)element.Attribute("ItemsSource") is { } items)
                {
                    bindings.Add(items);
                }

                foreach (var path in bindings.Where(b => !b.Contains("ElementName", StringComparison.Ordinal) && !b.Contains("Mode=OneWay", StringComparison.Ordinal)).Select(b => BindingPath().Match(b)).Where(m => m.Success).Select(m => m.Groups[1].Value))
                {
                    controls.Add(($"{Path.GetFileNameWithoutExtension(name[4..])} | {element.Name.LocalName} | {path[(path.LastIndexOf('.') + 1)..]}", root.Name.LocalName == "ResourceDictionary"));
                }
            }
        }

        return controls.Distinct().ToList();
    }

    [GeneratedRegex(@"\{Binding\s+(?:Path=)?([\w.]+)")]
    private static partial Regex BindingPath();
}
