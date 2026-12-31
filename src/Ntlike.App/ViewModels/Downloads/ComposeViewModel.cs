using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Ntlike.App.Messages;
using Ntlike.App.Services;
using Ntlike.App.Services.Downloads;
using Ntlike.App.Services.Source;
using Ntlike.App.ViewModels.Pages;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Compose;
using Ntlike.Core.Downloads;
using Ntlike.Core.Downloads.Linux;
using Ntlike.Core.Imaging;
using Ntlike.Core.Presets;
using Ntlike.Core.Serialization;
using Ntlike.Core.Unattend;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Downloads;

/// <summary>
/// Onglet « Image à jour » : une image décrite une fois (système, édition, langue, mises à jour, preset), construite en une étape, puis refaite
/// quand son éditeur publie quelque chose. Taille, place et durée sont dites avant.
/// </summary>
public sealed partial class ComposeViewModel : ObservableObject
{
    private const string PresetFilter = "Presets (*.json)|*.json|Tous les fichiers (*.*)|*.*";
    private const string ImageFilter = "Images ISO (*.iso)|*.iso|Tous les fichiers (*.*)|*.*";

    /// <summary>Version choisie à chaque mise à jour.</summary>
    private static readonly Choice<string?> Newest = new(null, "La plus récente");

    private readonly ICompositions _compositions;
    private readonly ILinuxCatalogs _linux;
    private readonly ProjectSession _session;
    private readonly IAppSettingsStore _settingsStore;
    private readonly BuildService _build;
    private readonly BusyService _busy;
    private readonly IDialogService _dialogs;
    private readonly IClipboardService _clipboard;
    private readonly IShellService _shell;
    private readonly IMessenger _messenger;
    private readonly ActivityLog _log;
    private readonly TypedTexts _typed = new();
    private readonly Dictionary<DownloadSystem, (IReadOnlyList<Choice<string?>> Versions, IReadOnlyList<string> Variants)> _known = [];
    private Composition _draft = new();
    private string? _editedName;
    private bool _isNamed;
    private CancellationTokenSource? _looking;
    private Task _reading = Task.CompletedTask;

    /// <summary>La description est affichée.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsListVisible))]
    private bool _isEditing;

    /// <summary>Lecture des versions en cours.</summary>
    [ObservableProperty]
    private bool _isLoadingVersions;

    /// <summary>Lecture des publications de toutes les compositions.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckAllCommand), nameof(UpdateAllCommand), nameof(UpdateCommand), nameof(RemoveCommand))]
    private bool _isLooking;

    /// <summary>Ce qui empêche d'enregistrer la description.</summary>
    [ObservableProperty]
    private string? _problem;

    public ComposeViewModel(
        ICompositions compositions,
        CompositionRunner runner,
        ILinuxCatalogs linux,
        ProjectSession session,
        IAppSettingsStore settingsStore,
        BuildService build,
        BusyService busy,
        IDialogService dialogs,
        IClipboardService clipboard,
        IShellService shell,
        IMessenger messenger,
        ActivityLog log)
    {
        (_compositions, Runner, _linux, _session, _settingsStore, _build, _busy, _dialogs, _clipboard, _shell, _messenger, _log) =
            (compositions, runner, linux, session, settingsStore, build, busy, dialogs, clipboard, shell, messenger, log);
        Systems =
        [
            new(new DownloadSystem(WindowsFamily.Windows11, null), "Windows 11"),
            new(new DownloadSystem(WindowsFamily.Windows10, null), "Windows 10"),
            new(new DownloadSystem(WindowsFamily.Server, null), "Windows Server"),
            .. linux.Systems.Where(s => s.IsListed).Select(s => new Choice<DownloadSystem>(new DownloadSystem(null, s), s.Name)),
        ];
        _draft = Blank();
        busy.PropertyChanged += OnBusyChanged;
        runner.PropertyChanged += OnRunnerChanged;
    }

    /// <summary>Catalogue déjà lu par les listes du téléchargement, sinon lu maintenant ; null s'il ne répond pas.</summary>
    public Func<WindowsFamily, Task<DownloadCatalog?>> ReadCatalog { get; set; } = _ => Task.FromResult<DownloadCatalog?>(null);

    /// <summary>Construction en cours.</summary>
    public CompositionRunner Runner { get; }

    public ObservableCollection<CompositionRowViewModel> Rows { get; } = [];

    public bool IsListVisible => Rows.Count > 0 || Unreadable is not null;

    /// <summary>Définitions qui ne se lisent plus (« Illisible : Parc ») : elles ne sont plus tenues à jour, et ne disparaissent pas sans un mot.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsListVisible))]
    private string? _unreadable;

    /// <summary>Une ligne par définition : son nom et l'erreur de lecture.</summary>
    [ObservableProperty]
    private string? _unreadableDetail;

    /// <summary>Plusieurs images à mettre à jour ensemble.</summary>
    public bool HasSeveral => Rows.Count > 1;

    // ----- Description -----

    public IReadOnlyList<Choice<DownloadSystem>> Systems { get; }

    public IReadOnlyList<Choice<ImageArchitecture>> Architectures { get; } =
        [.. new[] { ImageArchitecture.Amd64, ImageArchitecture.Arm64, ImageArchitecture.X86 }.Select(a => new Choice<ImageArchitecture>(a, SourceDiagnostics.ArchitectureText(a)))];

    public IReadOnlyList<Choice<string>> Languages { get; } =
        [.. LocaleCatalog.All.Where(l => l.IsDisplayLanguage).Select(l => new Choice<string>(l.Tag, l.Name)).OrderBy(l => l.Label, StringComparer.CurrentCultureIgnoreCase)];

    public IReadOnlyList<Choice<CompositionUpdates>> UpdateChoices { get; } = Choices.ForEnum<CompositionUpdates>(u => u switch
    {
        CompositionUpdates.AsPublished => "Aucune",
        CompositionUpdates.Build => "Jusqu'à un build",
        _ => "Les dernières",
    });

    public IReadOnlyList<Choice<CompositionResult>> Results { get; } = Choices.ForEnum<CompositionResult>(r => r switch
    {
        CompositionResult.Folder => "Dossier",
        CompositionResult.Wim => "WIM",
        _ => "ISO",
    });

    public IReadOnlyList<Choice<CompositionTrial>> Trials { get; } = Choices.ForEnum<CompositionTrial>(t => t switch
    {
        CompositionTrial.Required => "Obligatoire",
        CompositionTrial.WhenPossible => "Si possible",
        _ => "Aucun",
    });

    /// <summary>Versions publiées, après « La plus récente ».</summary>
    public IReadOnlyList<Choice<string?>> Versions { get; private set; } = [Newest];

    /// <summary>Éditions proposées dans le champ, qui accepte tout autre texte.</summary>
    public IReadOnlyList<string> EditionChoices => CompositionText.Editions(_draft.Family);

    /// <summary>Éditions d'une distribution.</summary>
    public IReadOnlyList<string> Variants { get; private set; } = [];

    public bool IsLinux => _draft.System == PresetSystem.Linux;

    /// <summary>Un build est à saisir.</summary>
    public bool HasBuild => !IsLinux && _draft.Updates == CompositionUpdates.Build;

    public Choice<DownloadSystem>? SelectedSystem
    {
        get => Systems.FirstOrDefault(s => IsLinux ? s.Value.Linux?.Id == _draft.Distribution : s.Value.Windows == _draft.Family);
        set
        {
            if (value is null || value == SelectedSystem)
            {
                return;
            }

            _draft = value.Value.Linux is { } linux
                ? _draft with { System = PresetSystem.Linux, Distribution = linux.Id, Variant = null, Version = null, Editions = [], Languages = [], Evaluation = false, Build = null, Updates = _draft.Updates == CompositionUpdates.Build ? CompositionUpdates.Latest : _draft.Updates }
                : _draft with { System = PresetSystem.Windows, Family = value.Value.Windows!.Value, Distribution = null, Variant = null, Version = null, Editions = [], Languages = _draft.Languages.Count == 0 ? [DefaultLanguage()] : _draft.Languages };
            Changed(string.Empty);
            _ = ReadVersionsAsync();
        }
    }

    public Choice<string?>? SelectedVersion
    {
        get => Versions.FirstOrDefault(v => v.Value == _draft.Version);
        set
        {
            if (value is not null && value.Value != _draft.Version)
            {
                Change(_draft with { Version = value.Value });
                if (IsLinux)
                {
                    _ = ReadVersionsAsync();
                }
            }
        }
    }

    public ImageArchitecture Architecture
    {
        get => _draft.Architecture;
        set => Change(_draft with { Architecture = value });
    }

    /// <summary>« Pro ; Éducation », un identifiant ou un index.</summary>
    public string Editions
    {
        get => _typed.Show(CompositionText.Editions(_draft.Editions));
        set
        {
            var editions = CompositionText.ParseEditions(value);
            _typed.Keep(value, CompositionText.Editions(editions));
            Change(_draft with { Editions = editions });
        }
    }

    /// <summary>Partie du nom ou de l'édition du fichier d'une distribution.</summary>
    public string Variant
    {
        get => _typed.Show(_draft.Variant) ?? string.Empty;
        set => Change(_draft with { Variant = _typed.Keep(value, Clean(value)) });
    }

    public string? Language
    {
        get => _draft.Language;
        set
        {
            if (value is not null)
            {
                Change(_draft with { Languages = [value, .. _draft.AddedLanguages.Where(l => !l.Equals(value, StringComparison.OrdinalIgnoreCase))] });
            }
        }
    }

    public string AddedLanguages
    {
        get => _typed.Show(CompositionText.Languages(_draft.AddedLanguages));
        set
        {
            IReadOnlyList<string> added = [.. CompositionText.ParseLanguages(value).Where(l => !l.Equals(_draft.Language, StringComparison.OrdinalIgnoreCase))];
            _typed.Keep(value, CompositionText.Languages(added));
            Change(_draft with { Languages = [.. new[] { _draft.Language }.OfType<string>(), .. added] });
        }
    }

    public CompositionUpdates Updates
    {
        get => _draft.Updates;
        set
        {
            Change(_draft with { Updates = value, Build = value == CompositionUpdates.Build ? _draft.Build : null });
            OnPropertyChanged(nameof(HasBuild));
            OnPropertyChanged(nameof(Build));
        }
    }

    public string Build
    {
        get => _typed.Show(_draft.Build) ?? string.Empty;
        set => Change(_draft with { Build = _typed.Keep(value, Clean(value)) });
    }

    public CompositionResult Result
    {
        get => _draft.Result;
        set => Change(_draft with { Result = value });
    }

    public CompositionTrial Trial
    {
        get => _draft.Trial;
        set => Change(_draft with { Trial = value });
    }

    public bool Evaluation
    {
        get => _draft.Evaluation;
        set => Change(_draft with { Evaluation = value });
    }

    public string Preset
    {
        get => _typed.Show(_draft.Preset) ?? string.Empty;
        set => Change(_draft with { Preset = _typed.Keep(value, CleanPath(value)) });
    }

    /// <summary>Image déjà sur le disque.</summary>
    public string Source
    {
        get => _typed.Show(_draft.Source) ?? string.Empty;
        set
        {
            // Une image du disque garde ses langues : celle qui est proposée d'office ne lui est pas ajoutée.
            var source = _typed.Keep(value, CleanPath(value));
            var languages = IsLinux ? _draft.Languages
                : source is not null && _draft.Source is null && _draft.Languages is [var only] && only == DefaultLanguage() ? []
                : source is null && _draft.Languages.Count == 0 ? [DefaultLanguage()]
                : _draft.Languages;
            Change(_draft with { Source = source, Languages = languages });
            OnPropertyChanged(nameof(Language));
        }
    }

    public string Output
    {
        get => _typed.Show(_draft.Output) ?? string.Empty;
        set => Change(_draft with { Output = _typed.Keep(value, CleanPath(value)) });
    }

    /// <summary>Nom, proposé d'après le reste tant qu'il n'est pas tapé.</summary>
    public string Name
    {
        get => _typed.Show(_draft.Name) ?? string.Empty;
        set
        {
            var name = Clean(value);
            _isNamed = name is not null;
            Change(_draft with { Name = _typed.Keep(value, name) ?? string.Empty });
        }
    }

    /// <summary>Nom utilisé si le champ est vide.</summary>
    public string SuggestedName => _draft.SuggestName();

    public string SaveText => _editedName is null ? "Ajouter" : "Enregistrer";

    /// <summary>La description peut être refermée.</summary>
    public bool CanClose => Rows.Count > 0;

    /// <summary>Ouvre l'image construite comme source du projet.</summary>
    public bool OpenWhenDone
    {
        get => _session.Settings.OpenComposedImage;
        set
        {
            if (value == _session.Settings.OpenComposedImage)
            {
                return;
            }

            _session.Settings.OpenComposedImage = value;
            OnPropertyChanged();
            try
            {
                _settingsStore.Save(_session.Settings);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.Warning($"Réglages de NTLike non enregistrés : {ex.Message}");
            }
        }
    }

    private bool IsIdle => !Runner.IsRunning && !_busy.IsBusy && !IsLooking;

    private bool CanCheck => !IsLooking && Rows.Count > 0;

    private bool CanUpdateAll => IsIdle && CanCheck;

    /// <summary>Relit les compositions ; ce qui a été lu chez l'éditeur reste affiché si l'image n'a pas changé.</summary>
    /// <remarks>Une lecture à la fois : une plus ancienne ne remplace pas la dernière.</remarks>
    public Task RefreshAsync() => _reading = ReadAsync(_reading);

    private async Task ReadAsync(Task previous)
    {
        await previous.ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing);
        var (kept, unread) = await Task.Run(() => (_compositions.List(), _compositions.ListUnreadable())).ConfigureAwait(true);
        (Unreadable, UnreadableDetail) = unread.Count == 0 ? (null, null) : ("Illisible : " + string.Join(", ", unread.Select(u => u.Name)), string.Join('\n', unread.Select(u => $"{u.Name} : {u.Reason}")));
        var known = Rows.ToDictionary(r => r.Title, StringComparer.Ordinal);
        Rows.Clear();
        foreach (var composition in kept)
        {
            Rows.Add(known.TryGetValue(composition.Composition.Name, out var row) && Same(row.Kept, composition) ? row : new CompositionRowViewModel(composition));
        }

        if (Rows.Count == 0)
        {
            IsEditing = true;
        }

        NotifyList();
    }

    /// <summary>Lit les versions publiées si une description est affichée.</summary>
    public Task EnsureVersionsAsync() => IsEditing ? ReadVersionsAsync() : Task.CompletedTask;

    // ----- Description : commandes -----

    [RelayCommand]
    private void New()
    {
        (_editedName, _isNamed, _draft) = (null, false, Blank());
        Open();
    }

    [RelayCommand]
    private void Edit(CompositionRowViewModel? row)
    {
        if (row is null)
        {
            return;
        }

        (_editedName, _draft) = (row.Title, row.Composition);
        _isNamed = _draft.Name != _draft.SuggestName();
        Open();
    }

    /// <summary>Referme la description sans la garder.</summary>
    [RelayCommand]
    private void Close()
    {
        (IsEditing, Problem) = (Rows.Count == 0, null);
        (_editedName, _isNamed, _draft) = (null, false, Blank());
        Changed(string.Empty);
    }

    /// <summary>Garde la description, puis lit ce que demande sa construction.</summary>
    [RelayCommand]
    private async Task SaveAsync()
    {
        var composition = _isNamed ? _draft : _draft with { Name = SuggestedName };
        if (composition.Validate().FirstOrDefault(i => i.Severity == IssueSeverity.Error) is { } issue)
        {
            Problem = issue.Message;
            return;
        }

        var isTaken = Rows.Any(r => r.Title != _editedName && r.Composition.FileName.Equals(composition.FileName, StringComparison.OrdinalIgnoreCase));
        if (isTaken)
        {
            Problem = "Une autre image porte ce nom.";
            return;
        }

        if (Runner.IsRunning && Runner.Name == _editedName)
        {
            Problem = "Cette image est en construction.";
            return;
        }

        // Gardée sous ce nom, la description remplacerait le fichier d'une définition illisible : une autre image serait construite à sa place.
        var unread = await Task.Run(_compositions.ListUnreadable).ConfigureAwait(true);
        if (unread.Any(u => Composition.FileNameOf(u.Name).Equals(composition.FileName, StringComparison.OrdinalIgnoreCase)))
        {
            Problem = "Une définition illisible porte ce nom.";
            return;
        }

        try
        {
            var previous = _editedName;
            await Task.Run(() => _compositions.Save(composition, previous)).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Problem = ex.Message;
            return;
        }

        IsEditing = false;
        (_editedName, _isNamed, _draft, Problem) = (null, false, Blank(), null);
        Changed(string.Empty);
        await RefreshAsync().ConfigureAwait(true);
        if (Rows.FirstOrDefault(r => r.Title == composition.Name) is { } row)
        {
            await LookAsync([row]).ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private void BrowsePreset() => Preset = _dialogs.OpenFile("Preset", PresetFilter, Preset.Length > 0 ? WinPath.GetDirectoryName(Preset) : null) ?? Preset;

    /// <summary>Prend le preset du projet, tel qu'il est enregistré.</summary>
    [RelayCommand]
    private void UseProjectPreset()
    {
        if (_session.PresetPath is { Length: > 0 } path)
        {
            Preset = path;
        }
        else
        {
            _dialogs.ShowWarning("Preset", "Enregistrez d'abord le preset du projet.");
        }
    }

    [RelayCommand]
    private void BrowseSource() => Source = _dialogs.OpenFile("Image de départ", ImageFilter) ?? Source;

    [RelayCommand]
    private void BrowseSourceFolder() => Source = _dialogs.OpenFolder("Image de départ") ?? Source;

    // ----- Images -----

    /// <summary>Lit les publications de chaque éditeur ; rien n'est téléchargé.</summary>
    [RelayCommand(CanExecute = nameof(CanCheck))]
    private Task CheckAllAsync() => LookAsync([.. Rows]);

    [RelayCommand]
    private void CancelCheck() => _looking?.Cancel();

    /// <summary>Refait toutes les images qui ne sont plus à jour, une par une.</summary>
    [RelayCommand(CanExecute = nameof(CanUpdateAll))]
    private async Task UpdateAllAsync()
    {
        const string title = "Tout mettre à jour";
        await LookAsync([.. Rows]).ConfigureAwait(true);
        var needed = Rows.Where(r => r.Look is { IsNeeded: true, HasErrors: false }).ToList();
        if (needed.Count == 0)
        {
            if (Rows.All(r => r.IsCurrent))
            {
                _dialogs.ShowInfo(title, "Toutes les images sont à jour.");
            }

            return;
        }

        var looks = needed.ConvertAll(r => r.Look!);
        var total = new CompositionLook
        {
            Items = [.. looks.SelectMany(l => l.Items)],
            DownloadBytes = looks.Sum(l => l.DownloadBytes),
            DiskBytes = looks.Max(l => l.DiskBytes),
            Duration = TimeSpan.FromSeconds(looks.Sum(l => l.Duration.TotalSeconds)),
        };
        if (!_dialogs.Confirm(title, $"{string.Join('\n', needed.Select(r => r.Title))}\n\n{CompositionText.Needs(total)}. Construire ?"))
        {
            return;
        }

        foreach (var name in needed.Select(r => r.Title).ToList())
        {
            if (Rows.FirstOrDefault(r => r.Title == name) is { } row && await BuildAsync(row, ifNewer: true, withoutTrial: false).ConfigureAwait(true) is { State: CompositionOutcomeState.Cancelled })
            {
                return;
            }
        }
    }

    /// <summary>Construit ou refait une image. Ce qu'elle demande est dit avant, et une image à jour n'est refaite que si on insiste.</summary>
    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task UpdateAsync(CompositionRowViewModel? row)
    {
        if (row is null)
        {
            return;
        }

        var (isRedone, isShown) = (row.IsCurrent, row.Needs is not null);
        if (row.Look is null || row.Error is not null)
        {
            await LookAsync([row]).ConfigureAwait(true);
        }

        if (row.Look is not { } look || (!look.IsNeeded && !look.HasErrors && !isRedone))
        {
            return;
        }

        var errors = look.Issues.Where(i => i.Severity == IssueSeverity.Error).ToList();
        var untried = errors.Find(i => i.Code == ComposeIssueCodes.CannotTry);
        if (untried is null ? errors.Count > 0 : errors.Count > 1 || !_dialogs.Confirm("Essai impossible", $"{untried.Detail}\nConstruire et publier sans essai ?", isDanger: true))
        {
            return;
        }

        if (isShown || _dialogs.Confirm(row.ActionText, $"{row.Title}\n{CompositionText.Needs(look)}. Construire ?"))
        {
            await BuildAsync(row, ifNewer: !isRedone, withoutTrial: untried is not null).ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private void CancelBuild() => Runner.Cancel();

    /// <summary>Ouvre l'image comme source du projet.</summary>
    [RelayCommand]
    private void Use(CompositionRowViewModel? row)
    {
        if (row?.Kept.State.Path is { } path)
        {
            _messenger.Send(new OpenSourceRequest(path));
        }
    }

    [RelayCommand]
    private void Show(CompositionRowViewModel? row)
    {
        if (row?.Kept.State.Path is { } path)
        {
            Guard("Afficher l'image", () => _shell.ShowInFolder(path));
        }
    }

    [RelayCommand]
    private void OpenReport(CompositionRowViewModel? row)
    {
        if (row is null)
        {
            return;
        }

        if (_compositions.ReportOf(row.Kept) is { } report)
        {
            Guard("Rapport", () => _shell.OpenFile(report));
        }
        else
        {
            _dialogs.ShowWarning("Rapport", "Le rapport de cette construction a été effacé.");
        }
    }

    /// <summary>Commande à donner au planificateur de tâches.</summary>
    [RelayCommand]
    private void CopyCommand(CompositionRowViewModel? row)
    {
        if (row is not null)
        {
            var root = _build.Layout.Root.TrimEnd('\\');
            var isDefault = root.Equals(new AppSettings().WorkspaceRoot, StringComparison.OrdinalIgnoreCase);
            _clipboard.SetText($"ntlike compose build {Quote(row.Title)} --if-newer{(isDefault ? string.Empty : " --workspace " + Quote(root))}");
        }

        static string Quote(string text) => $"\"{text}\"";
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task RemoveAsync(CompositionRowViewModel? row)
    {
        if (row is null || !_dialogs.Confirm("Retirer", $"Retirer « {row.Title} » de la liste ?" + (row.HasImage ? "\nSon image reste sur le disque." : string.Empty)))
        {
            return;
        }

        if (Guard("Retirer", () => _compositions.Delete(row.Title)))
        {
            await RefreshAsync().ConfigureAwait(true);
        }
    }

    private async Task LookAsync(IReadOnlyList<CompositionRowViewModel> rows)
    {
        if (IsLooking)
        {
            return;
        }

        var looking = _looking = new CancellationTokenSource();
        IsLooking = true;
        try
        {
            foreach (var row in rows)
            {
                row.IsLooking = true;
                try
                {
                    var look = await _compositions.LookAsync(row.Composition, looking.Token).ConfigureAwait(true);
                    (row.Look, row.Failure) = (look, null);
                }
                catch (Exception ex) when (ex is DownloadException or IOException or UnauthorizedAccessException || SourceErrors.IsExpected(ex))
                {
                    (row.Look, row.Failure) = (null, (ex.Message, null));
                }
                finally
                {
                    row.IsLooking = false;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Ce qui a été lu reste affiché.
        }
        finally
        {
            IsLooking = false;
        }
    }

    private async Task<CompositionOutcome> BuildAsync(CompositionRowViewModel row, bool ifNewer, bool withoutTrial)
    {
        row.Failure = null;
        var outcome = await Runner.BuildAsync(row.Composition, ifNewer, withoutTrial).ConfigureAwait(true);
        await RefreshAsync().ConfigureAwait(true);
        if (Rows.FirstOrDefault(r => r.Title == row.Title) is { } current)
        {
            var isDone = outcome.State is CompositionOutcomeState.Built or CompositionOutcomeState.NothingToDo;
            current.Look = isDone ? new CompositionLook() : null;
            current.Failure = isDone || outcome.State == CompositionOutcomeState.Cancelled ? null : (outcome.Error ?? "Construction en échec.", outcome.Detail);
            if (outcome.State == CompositionOutcomeState.Built && OpenWhenDone)
            {
                Use(current);
            }
        }

        return outcome;
    }

    /// <summary>Lit les versions du système décrit, et les éditions d'une distribution.</summary>
    private async Task ReadVersionsAsync()
    {
        if (SelectedSystem?.Value is not { } system)
        {
            return;
        }

        var version = _draft.Version;
        if (!_known.TryGetValue(system, out var known) || system.Linux is not null)
        {
            IsLoadingVersions = true;
            try
            {
                known = system.Linux is { } linux ? await ReadLinuxAsync(linux.Id, version).ConfigureAwait(true) : (await ReadWindowsAsync(system.Windows!.Value).ConfigureAwait(true), []);
                if (known.Versions.Count > 0)
                {
                    _known[system] = known;
                }
            }
            catch (Exception ex) when (ex is DownloadException || SourceErrors.IsExpected(ex))
            {
                // Sans les listes, « La plus récente » et la saisie restent ; la construction dira ce qui ne répond pas.
                _log.Warning($"{SelectedSystem?.Label} : {ex.Message}");
            }
            finally
            {
                IsLoadingVersions = false;
            }
        }

        if (SelectedSystem?.Value == system)
        {
            // Une version gardée que l'éditeur ne liste plus reste choisie.
            var missing = _draft.Version is { } chosen && known.Versions?.Any(v => v.Value == chosen) != true ? new[] { new Choice<string?>(chosen, chosen) } : [];
            Versions = [Newest, .. missing, .. known.Versions ?? []];
            Variants = known.Variants ?? [];
            OnPropertyChanged(nameof(Versions));
            OnPropertyChanged(nameof(SelectedVersion));
            OnPropertyChanged(nameof(Variants));
        }
    }

    private async Task<IReadOnlyList<Choice<string?>>> ReadWindowsAsync(WindowsFamily family) =>
        await ReadCatalog(family).ConfigureAwait(true) is { } catalog ? [.. catalog.Versions.Select(v => new Choice<string?>(v.Version, v.Version))] : [];

    private async Task<(IReadOnlyList<Choice<string?>> Versions, IReadOnlyList<string> Variants)> ReadLinuxAsync(string system, string? version)
    {
        var list = await _linux.GetVersionsAsync(system, refresh: false, CancellationToken.None).ConfigureAwait(true);
        var chosen = version ?? list.Default?.Version;
        var files = chosen is null ? null : await _linux.GetFilesAsync(system, chosen, refresh: false, CancellationToken.None).ConfigureAwait(true);
        return ([.. list.Versions.Select(v => new Choice<string?>(v.Version, v.Name))], [.. (files?.Files ?? []).Select(f => f.Edition).Distinct(StringComparer.Ordinal)]);
    }

    private void Open()
    {
        (IsEditing, Problem) = (true, null);
        Changed(string.Empty);
        _ = ReadVersionsAsync();
    }

    private Composition Blank() => new() { Languages = [DefaultLanguage()] };

    private string DefaultLanguage() => Languages.FirstOrDefault(l => l.Value.Equals(PreferredLanguage, StringComparison.OrdinalIgnoreCase))?.Value ?? "fr-FR";

    /// <summary>Langue proposée au départ : celle de Windows.</summary>
    public string PreferredLanguage { get; set; } = System.Globalization.CultureInfo.InstalledUICulture.Name;

    private void Change(Composition draft, [CallerMemberName] string property = "")
    {
        _draft = draft;
        Changed(property);
    }

    private void Changed(string property)
    {
        Problem = null;
        OnPropertyChanged(property);
        if (property.Length > 0)
        {
            OnPropertyChanged(nameof(SuggestedName));
        }
    }

    private void NotifyList()
    {
        OnPropertyChanged(nameof(IsListVisible));
        OnPropertyChanged(nameof(HasSeveral));
        OnPropertyChanged(nameof(CanClose));
        CheckAllCommand.NotifyCanExecuteChanged();
        UpdateAllCommand.NotifyCanExecuteChanged();
    }

    private void OnBusyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BusyService.IsBusy))
        {
            NotifyIdle();
        }
    }

    private void OnRunnerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CompositionRunner.IsRunning))
        {
            NotifyIdle();
        }
    }

    private void NotifyIdle()
    {
        UpdateCommand.NotifyCanExecuteChanged();
        UpdateAllCommand.NotifyCanExecuteChanged();
        RemoveCommand.NotifyCanExecuteChanged();
    }

    private bool Guard(string title, Action action)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception ex) when (SourceErrors.IsExpected(ex))
        {
            _dialogs.ShowWarning(title, ex.Message);
            return false;
        }
    }

    /// <summary>Leurs listes se comparent par leur contenu.</summary>
    private static bool Same(KeptComposition one, KeptComposition other) => NtlikeJson.Serialize(one, indented: false) == NtlikeJson.Serialize(other, indented: false);

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static string? CleanPath(string? text) => Clean(text)?.Trim('"') is { Length: > 0 } path ? path : null;
}
