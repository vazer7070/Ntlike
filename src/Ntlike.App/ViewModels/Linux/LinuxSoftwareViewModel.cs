using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.Linux;
using Ntlike.App.Services.PostSetup;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Linux.FirstBoot;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Linux.Software;
using Ntlike.Core.Planning;
using Ntlike.Core.Security;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Linux;

/// <summary>Origine d'un logiciel ajouté par la barre de saisie.</summary>
public enum LinuxSoftwareOrigin
{
    /// <summary>Adresse https, ou chemin d'un fichier.</summary>
    Address,

    Flatpak,

    Snap,
}

/// <summary>Logiciels hors dépôts (<c>linux.software</c>) et premier démarrage (<c>linux.firstBoot</c>).</summary>
public sealed partial class LinuxSoftwareViewModel : PageViewModel, ILinuxSoftwareHost
{
    private readonly IDialogService _dialogs;
    private readonly BusyService _busy;
    private readonly InstallerAnalyzer _analyzer;
    private readonly IPlanInputs _inputs;
    private readonly IReadOnlyList<ISecretProtector> _protectors;
    private readonly LinuxSectionCheck _check;
    private bool _isActive;
    private CancellationTokenSource? _hash;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NewTextPlaceholder))]
    private LinuxSoftwareOrigin _origin;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddTextCommand))]
    private string _newText = string.Empty;

    /// <summary>Calcul d'empreinte en cours.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelHashCommand))]
    private bool _isHashing;

    public LinuxSoftwareViewModel(
        ProjectSession session,
        LinuxSectionChecker checker,
        InstallerAnalyzer analyzer,
        IDialogService dialogs,
        IPlanInputs inputs,
        BusyService busy,
        IEnumerable<ISecretProtector> protectors)
        : base(session)
    {
        _dialogs = dialogs;
        _busy = busy;
        _analyzer = analyzer;
        _inputs = inputs;
        _protectors = [.. protectors];
        _check = new LinuxSectionCheck(session, checker) { Checked = ShowIssues };
        List = new StagedListViewModel(
            "Aucun logiciel",
            () => Software.Where(s => s is not null).Select(s => new LinuxSoftwareItemViewModel(s, this)),
            items =>
            {
                Software.Clear();
                Software.AddRange(items.Select(i => (LinuxSoftwareItem)i.Model));
            },
            OnEdited);
        Catalog = new LinuxSoftwareCatalogViewModel(session, OnAddedFromCatalog);
        NetworkTimeout = _check.Track(
            "linux.firstBoot.networkTimeoutSeconds",
            new("Attente du réseau (secondes)", () => FirstBoot.NetworkTimeoutSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture), TextFieldViewModel.Number(v => FirstBoot.NetworkTimeoutSeconds = v), OnEdited));
        MaximumRestarts = _check.Track(
            "linux.firstBoot.maximumRestarts",
            new("Redémarrages au plus", () => FirstBoot.MaximumRestarts.ToString(System.Globalization.CultureInfo.InvariantCulture), TextFieldViewModel.Number(v => FirstBoot.MaximumRestarts = v), OnEdited));
        session.PresetReplaced += (_, _) => Reload();
        session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(ProjectSession.LinuxImage))
            {
                Catalog.Refresh();
                Check(EditDelay);
            }
            else if (e.PropertyName is nameof(ProjectSession.PresetPath))
            {
                Check(EditDelay);
            }
        };
        Load();
    }

    public override string Title => "Logiciels";

    public override string Glyph => "\uE7B8";

    public override NavGroup Group => NavGroup.Integrate;

    public override int Order => 50;

    public override PageSystems Systems => PageSystems.Linux;

    public StagedListViewModel List { get; }

    public LinuxSoftwareCatalogViewModel Catalog { get; }

    public IReadOnlyList<Choice<LinuxSoftwareOrigin>> Origins { get; } =
        Choices.ForEnum<LinuxSoftwareOrigin>(o => o == LinuxSoftwareOrigin.Address ? "Adresse ou fichier" : o.ToString());

    public string NewTextPlaceholder => Origin switch
    {
        LinuxSoftwareOrigin.Flatpak => "org.videolan.VLC ; org.gimp.GIMP",
        LinuxSoftwareOrigin.Snap => "code ; slack",
        _ => "https://exemple.fr/outil.deb",
    };

    public bool HoldLogin
    {
        get => FirstBoot.HoldLogin;
        set => Set(FirstBoot.HoldLogin, value, v => FirstBoot.HoldLogin = v);
    }

    public bool RestartWhenDone
    {
        get => FirstBoot.RestartWhenDone;
        set => Set(FirstBoot.RestartWhenDone, value, v => FirstBoot.RestartWhenDone = v);
    }

    public TextFieldViewModel NetworkTimeout { get; }

    public TextFieldViewModel MaximumRestarts { get; }

    /// <summary>Délai avant un contrôle pendant une saisie (nul dans les tests).</summary>
    internal TimeSpan EditDelay { get; set; } = TimeSpan.FromMilliseconds(300);

    /// <summary>Fin du contrôle en cours.</summary>
    internal Task Checking => _check.Completion;

    IReadOnlyList<ISecretProtector> ILinuxSoftwareHost.Protectors => _protectors;

    private List<LinuxSoftwareItem> Software => Session.Preset.Linux.Software.Items;

    private LinuxFirstBootOptions FirstBoot => Session.Preset.Linux.FirstBoot;

    private IntegrationPaths Paths => IntegrationPaths.FromSession(Session);

    private bool CanAddText => !string.IsNullOrWhiteSpace(NewText);

    public override Task OnActivatedAsync()
    {
        _isActive = true;
        Load();
        return Check(TimeSpan.Zero);
    }

    public override void OnDeactivated()
    {
        _isActive = false;
        _check.Cancel();
        _hash?.Cancel();
    }

    /// <summary>Ajoute des fichiers, et chaque logiciel trouvé dans des dossiers (boîte de dialogue, glisser-déposer).</summary>
    public async Task AddFilesAsync(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var files = new List<string>();
        var empty = false;
        try
        {
            foreach (var path in paths.Select(IntegrationPaths.Clean).Where(p => p.Length > 0))
            {
                var found = await Task.Run(() => _inputs.DirectoryExists(path) ? LinuxSoftwareFiles.Find(path, _inputs) : [path]);
                empty |= found.Count == 0;
                files.AddRange(found);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            _dialogs.ShowError(Title, $"Lecture impossible : {ex.Message}");
        }

        if (files.Count == 0 && empty)
        {
            _dialogs.ShowInfo(Title, "Aucun logiciel dans ce dossier.");
        }

        Add(files.Select(f => FromAddress(Paths.MakePortable(f))));
    }

    void ILinuxSoftwareHost.BrowseSource(LinuxSoftwareItemViewModel item)
    {
        var current = LinuxSoftwareFiles.IsFile((LinuxSoftwareItem)item.Model) ? Paths.Resolve(((LinuxSoftwareItem)item.Model).Source) : null;
        if (_dialogs.OpenFile("Choisir un logiciel", LinuxSoftwareFiles.Filter, current is null ? Paths.PresetDirectory : WinPath.GetDirectoryName(current)) is { Length: > 0 } path)
        {
            item.SetSourceFile(Paths.MakePortable(path));
        }
    }

    async Task ILinuxSoftwareHost.ComputeHashAsync(LinuxSoftwareItemViewModel item)
    {
        if (Paths.Resolve(((LinuxSoftwareItem)item.Model).Source) is not { } path)
        {
            return;
        }

        using var cancellation = new CancellationTokenSource();
        _hash = cancellation;
        IsHashing = true;
        try
        {
            using (_busy.Begin($"Empreinte de {WinPath.GetFileName(path)}…"))
            {
                item.Sha256.Text = await _analyzer.ComputeSha256Async(path, new ImmediateProgress(p => _busy.Report(p)), cancellation.Token);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // Demandé par l'utilisateur.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            _dialogs.ShowError(Title, $"Lecture impossible : {ex.Message}");
        }
        finally
        {
            _hash = null;
            IsHashing = false;
        }
    }

    [RelayCommand]
    private Task BrowseFilesAsync() => AddFilesAsync(_dialogs.OpenFiles("Ajouter des logiciels", LinuxSoftwareFiles.Filter, Paths.PresetDirectory));

    [RelayCommand]
    private async Task BrowseFolderAsync()
    {
        if (_dialogs.OpenFolder("Ajouter un dossier", Paths.PresetDirectory) is { Length: > 0 } folder)
        {
            await AddFilesAsync([folder]);
        }
    }

    /// <summary>Ajoute ce qui est saisi : plusieurs adresses ou identifiants sont séparés par des points-virgules.</summary>
    [RelayCommand(CanExecute = nameof(CanAddText))]
    private void AddText()
    {
        var parts = NewText.Split([';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        NewText = string.Empty;
        Add(parts.Select(p => Origin switch
        {
            LinuxSoftwareOrigin.Snap => new LinuxSoftwareItem { Name = p, Kind = LinuxSoftwareKind.Snap, Source = p, Moment = LinuxMoment.FirstBoot },
            LinuxSoftwareOrigin.Flatpak => new LinuxSoftwareItem { Name = p.Split(':', '.')[^1], Kind = LinuxSoftwareKind.Flatpak, Source = p.Contains(':', StringComparison.Ordinal) ? p : "flathub:" + p },
            _ => FromAddress(Paths.MakePortable(IntegrationPaths.Clean(p))),
        }));
    }

    [RelayCommand(CanExecute = nameof(IsHashing))]
    private void CancelHash() => _hash?.Cancel();

    private static LinuxSoftwareItem FromAddress(string source)
    {
        var kind = LinuxSoftwareFiles.KindOf(source);
        return new LinuxSoftwareItem
        {
            Name = LinuxSoftwareFiles.NameOf(source),
            Kind = kind,
            Source = source,

            // snapd n'existe que sur un système démarré.
            Moment = kind == LinuxSoftwareKind.Snap ? LinuxMoment.FirstBoot : LinuxMoment.Image,
        };
    }

    private void Add(IEnumerable<LinuxSoftwareItem> items) => List.Add([.. items.Select(i => new LinuxSoftwareItemViewModel(i, this))]);

    private void OnAddedFromCatalog()
    {
        List.Load();
        OnEdited();
    }

    private void Reload()
    {
        Load();
        Check(TimeSpan.Zero);
    }

    private void Load()
    {
        List.Load();
        Catalog.Refresh();
        NetworkTimeout.Reload();
        MaximumRestarts.Reload();
        OnPropertyChanged(nameof(HoldLogin));
        OnPropertyChanged(nameof(RestartWhenDone));
    }

    private void Set(bool current, bool value, Action<bool> write, [System.Runtime.CompilerServices.CallerMemberName] string? property = null)
    {
        if (current != value)
        {
            write(value);
            OnPropertyChanged(property);
            OnEdited();
        }
    }

    /// <summary>À appeler après chaque modification du preset.</summary>
    private void OnEdited()
    {
        Session.MarkDirty();
        Catalog.Refresh();
        Check(EditDelay);
    }

    private Task Check(TimeSpan delay) => _isActive ? _check.Start(delay) : Task.CompletedTask;

    private void ShowIssues(IReadOnlyList<ValidationIssue> issues) => List.SetIssues(issues.Select(Locate).OfType<LocatedIssue>());

    private LocatedIssue? Locate(ValidationIssue issue) =>
        ItemPath().Match(issue.Path!) is { Success: true } match && int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) is var index && index < Software.Count
            ? new LocatedIssue(Software[index], match.Groups[2].Value, issue)
            : null;

    [GeneratedRegex(@"^linux\.software\.items\[(\d+)\](?:\.(\w+))?")]
    private static partial Regex ItemPath();

    private sealed class ImmediateProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
