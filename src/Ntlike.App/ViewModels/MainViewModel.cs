using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Ntlike.App.Messages;
using Ntlike.App.Services;
using Ntlike.App.Services.Exchange;
using Ntlike.App.Services.Finish;
using Ntlike.App.Services.History;
using Ntlike.App.Services.Linux;
using Ntlike.App.Services.Registry;
using Ntlike.App.Services.Search;
using Ntlike.App.Services.Source;
using Ntlike.App.ViewModels.Exchange;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Import;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels;

/// <summary>Groupe de pages affiché dans la barre latérale.</summary>
public sealed class NavGroupViewModel
{
    public NavGroupViewModel(NavGroup group, IEnumerable<PageViewModel> pages)
    {
        Group = group;
        Pages = new ObservableCollection<PageViewModel>(pages);
    }

    public NavGroup Group { get; }

    public string Title => TitleOf(Group);

    /// <summary>Titre français d'un groupe de navigation.</summary>
    public static string TitleOf(NavGroup group) => group switch
    {
        NavGroup.Source => "Source",
        NavGroup.Remove => "Alléger",
        NavGroup.Integrate => "Intégrer",
        NavGroup.Configure => "Configurer",
        NavGroup.Deploy => "Déployer",
        NavGroup.Finish => "Finaliser",
        _ => group.ToString(),
    };

    public ObservableCollection<PageViewModel> Pages { get; }
}

/// <summary>Fenêtre principale : navigation, gestion du preset, barre d'état et journal.</summary>
public sealed partial class MainViewModel : ObservableObject
{
    public const string PresetFilter = PresetDocumentService.FileFilter;

    /// <summary>Page qui détaille les problèmes du preset.</summary>
    private const string IssuesPage = "ApplyViewModel";

    private const string SourcePage = "SourceViewModel";
    private const string WorkspacePage = "WorkspaceViewModel";

    private readonly PresetDocumentService _presets;
    private readonly ImageBrowseService _browse;
    private readonly IHostEnvironment _host;
    private readonly IDialogService _dialogs;
    private readonly IClipboardService _clipboard;
    private readonly LinuxContents _linux;
    private readonly AutosaveService _autosave;

    /// <summary>Fichier à importer reçu au démarrage, attendu jusqu'à ce que la fenêtre soit prête.</summary>
    private string? _startupImport;

    /// <summary>Vérification dont l'utilisateur a fermé l'avis : il ne revient que si le résultat change.</summary>
    private PresetHealth? _dismissedHealth;

    public MainViewModel(
        IEnumerable<PageViewModel> pages,
        ProjectSession session,
        ActivityLog log,
        BusyService busy,
        PresetDocumentService presets,
        ImageBrowseService browse,
        IHostEnvironment host,
        IDialogService dialogs,
        IClipboardService clipboard,
        IMessenger messenger,
        IEnumerable<IBackgroundActivity> activities,
        LinuxContents linux,
        PresetExchangeViewModel exchange,
        AutosaveService autosave,
        UndoService undo,
        SearchViewModel search)
    {
        Session = session;
        Log = log;
        Busy = busy;
        _presets = presets;
        _browse = browse;
        _host = host;
        _dialogs = dialogs;
        _clipboard = clipboard;
        _linux = linux;
        _autosave = autosave;
        Exchange = exchange;
        Undo = undo;
        Search = search;
        Activities = activities.ToList();

        var ordered = pages.OrderBy(p => p.Group).ThenBy(p => p.Order).ThenBy(p => p.Title, StringComparer.CurrentCulture).ToList();
        Pages = new ObservableCollection<PageViewModel>(ordered);
        Groups = new ObservableCollection<NavGroupViewModel>(
            ordered.GroupBy(p => p.Group).OrderBy(g => g.Key).Select(g => new NavGroupViewModel(g.Key, g)));
        VisiblePages = new ObservableCollection<PageViewModel>(ordered.Where(p => p.IsFor(session.Preset.System)));
        _selectedPage = VisiblePages.FirstOrDefault();

        Session.PropertyChanged += OnSessionPropertyChanged;
        Session.Editions.CollectionChanged += (_, _) => RefreshSource();
        Session.SelectedIndexes.CollectionChanged += (_, _) => RefreshSource();
        _linux.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(LinuxContents.Targets))
            {
                RefreshSource();
            }
        };
        _presets.PropertiesChanged += (_, _) => RefreshPreset();
        _presets.HealthChanged += (_, _) => ShowHealth();
        _browse.LeftoversChanged += (_, _) => ShowLeftovers();
        Undo.Restored += (_, e) => ShowRestored(e.Edit.Paths);
        Search.SetPages(VisiblePages);
        Search.Chosen += (_, entry) => ShowFound(entry);
        Exchange.SettingRequested += (_, setting) => ShowSetting(setting);

        messenger.Register<MainViewModel, OpenPresetRequest>(this, static (r, m) =>
        {
            if (r.ConfirmDiscard())
            {
                r.OpenPresetFile(m.Path);
            }
        });
        messenger.Register<MainViewModel, NavigateToPageRequest>(this, static (r, m) =>
        {
            var page = r.VisiblePages.FirstOrDefault(p => p.GetType() == m.PageType);
            if (page is not null)
            {
                r.SelectedPage = page;
            }
        });
        messenger.Register<MainViewModel, NavigateToPageNamedRequest>(this, static (r, m) => r.GoTo(m.PageTypeName));
        messenger.Register<MainViewModel, OpenSourceRequest>(this, static (r, m) => r.OpenSourceFile(m.Path));
        messenger.Register<MainViewModel, ImportFileRequest>(this, static (r, m) => _ = r.Exchange.ImportAsync(m.Path));
    }

    public ProjectSession Session { get; }

    public ActivityLog Log { get; }

    public BusyService Busy { get; }

    /// <summary>Import, comparaison, versions et copie anonyme du preset.</summary>
    public PresetExchangeViewModel Exchange { get; }

    /// <summary>« Annuler » et « Rétablir ».</summary>
    public UndoService Undo { get; }

    /// <summary>Recherche dans toutes les pages.</summary>
    public SearchViewModel Search { get; }

    /// <summary>La vue de la page choisie doit montrer le champ dont voici le libellé, et lui donner le focus.</summary>
    public event EventHandler<string>? FieldRequested;

    public ObservableCollection<PageViewModel> Pages { get; }

    /// <summary>Pages du système des images du preset, montrées dans la barre latérale.</summary>
    public ObservableCollection<PageViewModel> VisiblePages { get; }

    public ObservableCollection<NavGroupViewModel> Groups { get; }

    /// <summary>Activités montrées dans la barre d'état tant qu'elles sont actives (téléchargements…).</summary>
    public IReadOnlyList<IBackgroundActivity> Activities { get; }

    [ObservableProperty]
    private PageViewModel? _selectedPage;

    [ObservableProperty]
    private bool _isLogVisible;

    /// <summary>Avis affiché sous la barre d'outils : résumé de la vérification du preset ; null s'il n'y a rien à signaler.</summary>
    [ObservableProperty]
    private string? _noticeText;

    /// <summary>Problèmes résumés par l'avis, pour son infobulle ; null si l'avis dit déjà tout.</summary>
    [ObservableProperty]
    private string? _noticeDetails;

    [ObservableProperty]
    private IssueSeverity _noticeSeverity;

    /// <summary>Montages laissés par une session précédente dans l'espace de travail ; null s'il n'y en a pas.</summary>
    [ObservableProperty]
    private string? _leftoversText;

    public string WindowTitle =>
        $"NTLike — {Session.Preset.Name}{(Session.IsDirty ? " *" : string.Empty)}" +
        (Session.PresetPath is null ? string.Empty : $" ({Path.GetFileName(Session.PresetPath)})");

    /// <summary>Nom du preset, actualisé quand ses propriétés changent.</summary>
    public string PresetName => Session.Preset.Name;

    /// <summary>Fichier du preset, pour l'infobulle du nom.</summary>
    public string PresetToolTip => Session.PresetPath ?? "Non enregistré";

    /// <summary>Windows installé ouvert, sinon source et éditions à traiter, pour la barre d'état.</summary>
    public string SourceText
    {
        get
        {
            if (Session.Mounted?.Installed is { } windows)
            {
                return $"{(windows.Computer.Length == 0 ? windows.Root : windows.Computer)} — {EditionChoices.ProductName(windows.EditionId, windows.Build)}";
            }

            if (Session.SourcePath is not { Length: > 0 } source)
            {
                return "Aucune source";
            }

            var name = WinPath.GetFileName(source) is { Length: > 0 } fileName ? fileName : source;
            var editions = EditionsToProcess();
            return editions.Count switch
            {
                0 => name,
                1 => $"{name} — {editions[0]}",
                _ => $"{name} — {editions.Count} {(Session.LinuxImage is null ? "éditions" : "systèmes")}",
            };
        }
    }

    /// <summary>Chemin complet et noms des éditions, pour l'infobulle de la barre d'état.</summary>
    public string SourceToolTip
    {
        get
        {
            if (Session.Mounted?.Installed is { } windows)
            {
                return $"{EditionChoices.ProductName(windows.EditionId, windows.Build)} {windows.Release} ({windows.Version})\n{windows.Root}";
            }

            if (Session.SourcePath is not { Length: > 0 } source)
            {
                return "Choisir une image";
            }

            var editions = EditionsToProcess();
            return editions.Count == 0 ? source : $"{source}\n{string.Join(", ", editions)}";
        }
    }

    /// <summary>Vrai si la page qui détaille les problèmes du preset existe.</summary>
    public bool CanShowIssues => Pages.Any(p => p.GetType().Name == IssuesPage);

    /// <summary>
    /// Active la première page, retrouve les activités inachevées, puis cherche en arrière-plan les montages laissés par une session interrompue (sous Windows, avec
    /// les droits d'administrateur).
    /// </summary>
    public async Task InitializeAsync()
    {
        _autosave.Start();
        if (SelectedPage is not null)
        {
            SelectedPage.IsShown = true;
            await SelectedPage.OnActivatedAsync().ConfigureAwait(true);
        }

        foreach (var activity in Activities)
        {
            try
            {
                await activity.RestoreAsync().ConfigureAwait(true);
            }
            catch (Exception ex) when (SourceErrors.IsExpected(ex))
            {
                Log.Warning($"Reprise impossible : {SourceErrors.DescribeForLog(ex)}");
            }
        }

        if (_startupImport is { } import)
        {
            _startupImport = null;
            await Exchange.ImportAsync(import).ConfigureAwait(true);
        }

        if (HostRequirements.ExplainMissing(_host) is not null)
        {
            return;
        }

        try
        {
            await _browse.FindLeftoversAsync().ConfigureAwait(true);
        }
        catch (Exception ex) when (SourceErrors.IsExpected(ex))
        {
            Log.Warning($"Recherche des montages laissés de côté impossible : {SourceErrors.DescribeForLog(ex)}");
        }
    }

    async partial void OnSelectedPageChanged(PageViewModel? oldValue, PageViewModel? newValue)
    {
        if (oldValue is not null)
        {
            oldValue.IsShown = false;
            oldValue.OnDeactivated();
        }

        if (NoticeText is not null)
        {
            // Le preset a pu être corrigé (ou abîmé) sur la page quittée : l'avis reste exact.
            _presets.CheckHealth();
        }

        if (newValue is not null)
        {
            try
            {
                newValue.IsShown = true;
                await newValue.OnActivatedAsync().ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                Log.Error($"{newValue.Title} : {ex.Message}");
            }
        }
    }

    [RelayCommand]
    private void NewPreset() => _presets.CreateEmpty();

    /// <summary>Nouveau preset à partir d'un modèle livré avec NTLike.</summary>
    [RelayCommand]
    private void NewPresetFromTemplate() => _presets.CreateFromTemplate();

    [RelayCommand]
    private void OpenPreset() => _presets.Open();

    /// <summary>Ouvre un preset (utilisé aussi pour la liste des presets récents et la ligne de commande).</summary>
    public void OpenPresetFile(string path) => _presets.Open(path);

    /// <summary>Ouvre une image sur la page « Source ».</summary>
    private void OpenSourceFile(string path)
    {
        if (Pages.OfType<SourceViewModel>().FirstOrDefault() is { } page)
        {
            SelectedPage = page;
            page.OpenPathCommand.Execute(path);
        }
    }

    /// <summary>
    /// Ouvre le preset ou l'image passé sur la ligne de commande : premier argument qui n'est pas une option. Un fichier absent ou
    /// illisible est signalé comme d'habitude.
    /// </summary>
    public void OpenStartupFile(IEnumerable<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        if (arguments.FirstOrDefault(a => !string.IsNullOrWhiteSpace(a) && !a.StartsWith('-')) is not { } path)
        {
            return;
        }

        try
        {
            path = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            // Chemin mal formé : l'ouverture l'expliquera.
        }

        if (SourceClassifier.IsImport(path))
        {
            _startupImport = path;
        }
        else if (SourceClassifier.IsPreset(path))
        {
            OpenPresetFile(path);
        }
        else
        {
            OpenSourceFile(path);
        }
    }

    /// <summary>Fichiers déposés sur la fenêtre : un preset s'ouvre, une image devient la source, le reste s'importe.</summary>
    public async Task DropAsync(IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        foreach (var path in paths)
        {
            switch (Path.GetExtension(path).ToLowerInvariant())
            {
                case ".iso" or ".wim" or ".esd" or ".swm" or ".ffu" or ".vhd" or ".vhdx" or ".img" or ".qcow2":
                    OpenSourceFile(path);
                    break;
                case ".json" when paths.Count == 1 && !SourceClassifier.IsImport(path):
                    if (ConfirmDiscard())
                    {
                        OpenPresetFile(path);
                    }

                    break;
                default:
                    await Exchange.ImportAsync(path).ConfigureAwait(true);
                    break;
            }
        }
    }

    [RelayCommand]
    private void SavePreset() => _presets.Save();

    [RelayCommand]
    private void SavePresetAs() => _presets.SaveAs();

    /// <summary>Nom, description et auteur du preset.</summary>
    [RelayCommand]
    private void EditPresetProperties() => _presets.EditProperties();

    [RelayCommand]
    private void ShowIssues()
    {
        NoticeText = null;
        GoTo(IssuesPage);
    }

    [RelayCommand]
    private void CloseNotice()
    {
        _dismissedHealth = _presets.Health;
        NoticeText = null;
    }

    [RelayCommand]
    private void ShowSource() => GoTo(SourcePage);

    [RelayCommand]
    private void ShowWorkspace() => GoTo(WorkspacePage);

    /// <summary>Ouvre la page d'une activité de la barre d'état.</summary>
    [RelayCommand]
    private void ShowActivity(IBackgroundActivity? activity)
    {
        if (activity is not null)
        {
            GoTo(activity.PageTypeName);
        }
    }

    [RelayCommand]
    private void ToggleLog() => IsLogVisible = !IsLogVisible;

    [RelayCommand]
    private void ClearLog() => Log.Clear();

    [RelayCommand]
    private void CopyLog() => _clipboard.SetText(Log.ToText());

    /// <summary>Retourne faux si l'utilisateur refuse d'abandonner des modifications non enregistrées.</summary>
    public bool ConfirmDiscard() => _presets.ConfirmDiscard();

    /// <summary>Retourne faux si l'utilisateur renonce à quitter.</summary>
    public bool ConfirmClose() =>
        (!Busy.IsWorking || _dialogs.Confirm("Opération en cours", "Quitter pendant une opération ?\nUne image peut rester montée.", isDanger: true))
        && ConfirmDiscard();

    /// <summary>Abandonne ce que lit la page affichée, avant le nettoyage de la fermeture.</summary>
    public void LeavePage() => SelectedPage?.OnDeactivated();

    private void GoTo(string pageTypeName)
    {
        if (VisiblePages.FirstOrDefault(p => string.Equals(p.GetType().Name, pageTypeName, StringComparison.Ordinal)) is { } page)
        {
            SelectedPage = page;
        }
    }

    private void ShowFound(SearchEntry entry)
    {
        GoTo(entry.PageTypeName);
        if (entry is { Item: { } item, Path: { } path })
        {
            SelectedPage?.ShowItem(path, item);
        }
        else if (entry.Label is { } label)
        {
            FieldRequested?.Invoke(this, label);
        }
    }

    /// <summary>Montre l'élément dans la liste de sa page, sinon le champ du réglage.</summary>
    private void ShowSetting(PresetDifference setting)
    {
        if (IssuePages.FromPath(setting.Path) is { } page)
        {
            GoTo(page.PageTypeName);
            var list = setting.Path.IndexOf('[', StringComparison.Ordinal);
            if (list < 0 || setting.Item?.Split(" > ")[0] is not { } item || SelectedPage?.ShowItem(setting.Path[..list], item) != true)
            {
                FieldRequested?.Invoke(this, PresetNames.Of(setting.Path));
            }
        }
    }

    /// <summary>Montre ce qui vient d'être annulé ou rétabli : la page reste celle qui est ouverte si elle le montre.</summary>
    private void ShowRestored(IReadOnlyList<string> paths)
    {
        var pages = paths.Select(p => IssuePages.FromPath(p)?.PageTypeName).OfType<string>().ToList();
        if (pages.Count > 0 && SelectedPage is { } current && !pages.Contains(current.GetType().Name))
        {
            GoTo(pages[0]);
        }
        else if (NoticeText is not null)
        {
            _presets.CheckHealth();
        }
    }

    /// <summary>Noms des éditions qui seront traitées : celles cochées, sinon celle sélectionnée.</summary>
    private List<string> EditionsToProcess()
    {
        if (Session.LinuxImage is { Variants.Count: > 0 })
        {
            return _linux.Targets.Select(t => t.Name).ToList();
        }

        if (Session.SelectedIndexes.Count > 0)
        {
            return Session.SelectedIndexes
                .Select(index => Session.Editions.FirstOrDefault(e => e.Index == index)?.Name is { Length: > 0 } name ? name : $"index {index}")
                .ToList();
        }

        return Session.SelectedEdition is { } edition ? [edition.Name] : [];
    }

    private void ShowHealth()
    {
        var health = _presets.Health;
        if (health is not { HasIssues: true })
        {
            _dismissedHealth = null;
            NoticeText = null;
            return;
        }

        if (health != _dismissedHealth)
        {
            var isSingle = health.Errors + health.Warnings == 1;
            NoticeSeverity = health.Errors > 0 ? IssueSeverity.Error : IssueSeverity.Warning;
            NoticeDetails = isSingle ? null : health.Details;
            NoticeText = isSingle ? health.Details : $"Preset : {health.Text}";
        }
    }

    private void ShowLeftovers()
    {
        // Les images montées ailleurs appartiennent à d'autres outils : seule la page « Espace de travail » les montre.
        var count = _browse.Leftovers?.Count(m => m.IsInWorkspace) ?? 0;
        LeftoversText = count switch
        {
            0 => null,
            1 => "1 ancien montage",
            _ => $"{count} anciens montages",
        };
    }

    private void OnSessionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ProjectSession.IsDirty):
                OnPropertyChanged(nameof(WindowTitle));
                break;
            case nameof(ProjectSession.PresetPath):
            case nameof(ProjectSession.Preset):
                RefreshPreset();
                break;
            case nameof(ProjectSession.SourcePath):
            case nameof(ProjectSession.SelectedEdition):
            case nameof(ProjectSession.Mounted):
                RefreshSource();
                break;
        }
    }

    /// <summary>Montre les pages du système du preset. Une page commune reste choisie ; sinon la première prend sa place.</summary>
    private void ShowPagesOfSystem()
    {
        var wanted = Pages.Where(p => p.IsFor(Session.Preset.System)).ToList();
        if (SelectedPage is null || !wanted.Contains(SelectedPage))
        {
            // Avant de retirer la page de la liste : la barre latérale écrirait null dans SelectedPage.
            SelectedPage = wanted.FirstOrDefault(VisiblePages.Contains) ?? wanted.FirstOrDefault();
        }

        foreach (var page in VisiblePages.Except(wanted).ToList())
        {
            VisiblePages.Remove(page);
        }

        for (var i = 0; i < wanted.Count; i++)
        {
            if (i >= VisiblePages.Count || VisiblePages[i] != wanted[i])
            {
                VisiblePages.Insert(i, wanted[i]);
            }
        }

        Search.SetPages(VisiblePages);
    }

    private void RefreshPreset()
    {
        ShowPagesOfSystem();
        OnPropertyChanged(nameof(PresetName));
        OnPropertyChanged(nameof(PresetToolTip));
        OnPropertyChanged(nameof(WindowTitle));
    }

    private void RefreshSource()
    {
        OnPropertyChanged(nameof(SourceText));
        OnPropertyChanged(nameof(SourceToolTip));
    }
}
