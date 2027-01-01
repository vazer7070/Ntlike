using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Ntlike.App.Messages;
using Ntlike.App.Services;
using Ntlike.App.Services.Deploy;
using Ntlike.App.Services.Finish;
using Ntlike.App.Services.Registry;
using Ntlike.App.Services.SecureBoot;
using Ntlike.App.Services.Source;
using Ntlike.App.ViewModels.Installed;
using Ntlike.App.ViewModels.SecureBoot;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Deployment;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Deployment.Reports;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.SecureBoot;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Pages;

/// <summary>Secure Boot : ce que chaque support démarre et sur quels PC, puis les certificats des ordinateurs installés.</summary>
public sealed partial class SecureBootViewModel : PageViewModel
{
    private const string ForecastTitle = "Après construction";

    private readonly IBootAudits _audits;
    private readonly PresetSectionValidator _validator;
    private readonly FogConnection _fog;
    private readonly BuildService _build;
    private readonly InstalledContext _installed;
    private readonly IFileSystem _files;
    private readonly IDialogService _dialogs;
    private readonly IMessenger _messenger;
    private readonly IAppSettingsStore _settings;
    private readonly List<BootAudit> _read = [];
    private readonly List<string> _tried = [];

    [ObservableProperty]
    private int _selectedTab;

    /// <summary>Fichier, dossier, clé ou serveur à lire.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckCommand))]
    private string _source = string.Empty;

    [ObservableProperty]
    private IReadOnlyList<string> _sources = [];

    /// <summary>Ce qui n'a pas pu être lu ou prévu, une ligne chacun.</summary>
    [ObservableProperty]
    private IReadOnlyList<string> _problems = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FleetText))]
    [NotifyPropertyChangedFor(nameof(FleetModels))]
    [NotifyPropertyChangedFor(nameof(LoaderText))]
    [NotifyCanExecuteChangedFor(nameof(UseLoaderCommand))]
    private SecureBootFleet? _fleet;

    [ObservableProperty]
    private IReadOnlyList<ValidationIssue> _issues = [];

    /// <summary>Premiers chargeurs lus ou prévus qu'un PC refuse une fois 2011 révoqué.</summary>
    [ObservableProperty]
    private IReadOnlyList<string> _notReady = [];

    public SecureBootViewModel(
        ProjectSession session,
        IBootAudits audits,
        PresetSectionValidator validator,
        FogConnection fog,
        BuildService build,
        InstalledContext installed,
        IFileSystem files,
        PageOperation operation,
        IDialogService dialogs,
        IMessenger messenger,
        IAppSettingsStore settings)
        : base(session)
    {
        _audits = audits ?? throw new ArgumentNullException(nameof(audits));
        _validator = validator;
        _fog = fog;
        _build = build;
        _installed = installed;
        _files = files;
        _dialogs = dialogs;
        _messenger = messenger;
        _settings = settings;
        Operation = operation;
        Certificates = new PathListEditorViewModel(() => Session.Settings.SecureBootCertificates, SaveSettings, dialogs)
        {
            Header = "Certificats du site",
            FileFilter = "Certificats (*.cer;*.crt;*.pem;*.der;*.esl;*.auth)|*.cer;*.crt;*.pem;*.der;*.esl;*.auth",
            AllowFolders = false,
        };
        operation.IdleChanged += (_, _) => NotifyCommands();
        fog.Changed += (_, _) => ReadFleetCommand.NotifyCanExecuteChanged();
        ReloadWithPreset(Reload);
        Reload();
    }

    public override string Title => "Secure Boot";

    public override string Glyph => "\uE72E";

    public override NavGroup Group => NavGroup.Deploy;

    public override int Order => 50;

    public override PageSystems Systems => PageSystems.All;

    public PageOperation Operation { get; }

    public PathListEditorViewModel Certificates { get; }

    /// <summary>Lignes affichées, groupées par source ; la prévision d'abord.</summary>
    public ObservableCollection<BootAuditRowViewModel> Rows { get; } = [];

    public bool IsWindows => Session.Preset.System == PresetSystem.Windows;

    public string Revocations
    {
        get => Session.Settings.SecureBootRevocations ?? string.Empty;
        set
        {
            var path = value.Trim().Trim('"');
            if (path != Revocations)
            {
                Session.Settings.SecureBootRevocations = path.Length == 0 ? null : path;
                SaveSettings();
                OnPropertyChanged();
            }
        }
    }

    public bool Deploy2023
    {
        get => Session.Preset.SecureBoot.Deploy2023;
        set => Change(Deploy2023, value, v => Session.Preset.SecureBoot.Deploy2023 = v, nameof(Deploy2023));
    }

    public bool Revoke2011
    {
        get => Session.Preset.SecureBoot.Revoke2011;
        set => Change(Revoke2011, value, v => Session.Preset.SecureBoot.Revoke2011 = v, nameof(Revoke2011));
    }

    public bool ApplySvn
    {
        get => Session.Preset.SecureBoot.ApplySvn;
        set => Change(ApplySvn, value, v => Session.Preset.SecureBoot.ApplySvn = v, nameof(ApplySvn));
    }

    /// <summary>« 3 modèles sur 5 ne font confiance qu'à 2011 ».</summary>
    public string? FleetText => Fleet switch
    {
        null => null,
        { Models: 0 } => "Aucun rapport avec les certificats",
        { } fleet => fleet.Text,
    };

    /// <summary>Modèles concernés, une ligne par famille.</summary>
    public string? FleetModels => Fleet is not { } fleet ? null : string.Join('\n', new[]
    {
        fleet.Only2011.Count == 0 ? null : "2011 seul : " + string.Join(", ", fleet.Only2011),
        fleet.Refuses2011.Count == 0 ? null : "2011 refusé : " + string.Join(", ", fleet.Refuses2011),
    }.OfType<string>()) is { Length: > 0 } text ? text : null;

    /// <summary>« Chargeur conseillé : 2023 ».</summary>
    public string? LoaderText => Fleet?.Loader switch
    {
        null => null,
        IsoBootCertificate.Pca2011 => "Chargeur conseillé : 2011",
        IsoBootCertificate.Both => "Chargeur conseillé : 2023, et 2011 sur une clé",
        _ => "Chargeur conseillé : 2023",
    };

    private bool CanCheck => Operation.IsIdle && !string.IsNullOrWhiteSpace(Source);

    private bool CanClear => Operation.IsIdle && _read.Count > 0;

    private string? ReportFolder => Session.Preset.PostSetup.Report.Folder?.Trim() is { Length: > 0 } folder ? folder : null;

    private bool CanReadFleet => Operation.IsIdle && (_fog.IsConnected || ReportFolder is not null);

    private bool CanUseLoader => IsWindows && Fleet?.Loader is not null;

    public override Task OnActivatedAsync()
    {
        FindSources();
        Certificates.Reload();
        Show();
        ReadFleetCommand.NotifyCanExecuteChanged();
        return Task.CompletedTask;
    }

    [RelayCommand(CanExecute = nameof(CanCheck))]
    private async Task CheckAsync()
    {
        var source = Source.Trim().Trim('"');
        BootAudit? audit = null;
        if (!await Operation.RunAsync("Lecture de " + source, "Secure Boot", async (_, token) =>
                audit = await _audits.ReadAsync(source, [.. Session.Settings.SecureBootCertificates], Session.Settings.SecureBootRevocations, token).ConfigureAwait(true)).ConfigureAwait(true)
            || audit is null)
        {
            return;
        }

        _read.RemoveAll(a => a.Source.Equals(audit.Source, StringComparison.OrdinalIgnoreCase));
        _read.Add(audit);
        if (!_tried.Contains(source, StringComparer.OrdinalIgnoreCase))
        {
            _tried.Add(source);
        }

        FindSources();
        Show();
    }

    [RelayCommand(CanExecute = nameof(CanClear))]
    private void Clear()
    {
        _read.Clear();
        Show();
    }

    [RelayCommand]
    private void BrowseFile()
    {
        if (_dialogs.OpenFile("Fichier à contrôler", "Images et chargeurs (*.iso;*.wim;*.efi;*.img)|*.iso;*.wim;*.efi;*.img|Tous (*.*)|*.*") is { } path)
        {
            Source = path;
        }
    }

    [RelayCommand]
    private void BrowseFolder()
    {
        if (_dialogs.OpenFolder("Clé ou dossier à contrôler") is { } path)
        {
            Source = path;
        }
    }

    [RelayCommand]
    private void BrowseRevocations()
    {
        if (_dialogs.OpenFile("Révocations", "Base dbx (*.bin;*.esl;*.auth)|*.bin;*.esl;*.auth|Tous (*.*)|*.*") is { } path)
        {
            Revocations = path;
        }
    }

    /// <summary>Lit les rapports du parc : FOG s'il est connecté, sinon le dossier du preset.</summary>
    [RelayCommand(CanExecute = nameof(CanReadFleet))]
    private async Task ReadFleetAsync()
    {
        var (client, folder) = (_fog.IsConnected ? _fog.Client : null, ReportFolder);
        IReadOnlyList<ComputerReportEntry> entries = [];
        if (await Operation.RunAsync("Lecture des rapports", "Rapports", async (_, token) =>
                entries = client is not null
                    ? await ReadFogAsync(client, token).ConfigureAwait(true)
                    : (await Task.Run(() => FolderReports.Read(folder!, preset: null, cancellationToken: token), token).ConfigureAwait(true)).Entries).ConfigureAwait(true))
        {
            Fleet = SecureBootFleet.Of(entries);
        }
    }

    /// <summary>Un serveur qui refuse ou ne répond plus est une erreur montrée, comme sur la page FOG.</summary>
    private static async Task<IReadOnlyList<ComputerReportEntry>> ReadFogAsync(FogApiClient client, CancellationToken token)
    {
        try
        {
            return await Task.Run(() => FogReportSource.ReadAsync(client, preset: null, cancellationToken: token), token).ConfigureAwait(true);
        }
        catch (Exception ex) when (FogErrors.IsExpected(ex) && !token.IsCancellationRequested)
        {
            var error = FogErrors.Describe(ex);
            throw new SourceOperationException(error.Message, error.Detail, ex);
        }
    }

    /// <summary>Prend le chargeur conseillé pour l'ISO et le kit réseau.</summary>
    [RelayCommand(CanExecute = nameof(CanUseLoader))]
    private void UseLoader()
    {
        var loader = Fleet!.Loader!.Value;
        Session.Preset.Output.IsoBootCertificate = loader;
        Session.Preset.Deployment.Network.BootCertificate = loader;
        Session.MarkDirty();
        Show();
    }

    /// <summary>Page « Windows installé », onglet « Secure Boot ».</summary>
    [RelayCommand]
    private void ShowThisComputer()
    {
        _messenger.Send(new NavigateToPageNamedRequest(nameof(InstalledViewModel)));
        _installed.ShowTab(InstalledViewModel.SecureBootTab);
    }

    /// <summary>Écrit le script des étapes, à lancer sans NTLike.</summary>
    [RelayCommand]
    private void SaveScript()
    {
        if (_dialogs.SaveFile("Script Secure Boot", "Script PowerShell (*.ps1)|*.ps1", "SecureBoot.ps1") is not { } path)
        {
            return;
        }

        try
        {
            _files.WriteAllText(path, SecureBootPreparation.Script(), TextFileEncoding.Utf8Bom);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _dialogs.ShowError("Script Secure Boot", ex.Message);
        }
    }

    private void Reload()
    {
        FindSources();
        if (Source.Length == 0 || !Sources.Contains(Source, StringComparer.OrdinalIgnoreCase))
        {
            Source = Sources.FirstOrDefault() ?? string.Empty;
        }

        Certificates.Reload();
        Show();
        OnPropertyChanged(nameof(IsWindows));
        OnPropertyChanged(nameof(Deploy2023));
        OnPropertyChanged(nameof(Revoke2011));
        OnPropertyChanged(nameof(ApplySvn));
        NotifyCommands();
    }

    /// <summary>Source du projet, support et ISO produits, kit réseau, serveur PXE et ce qui a déjà été lu.</summary>
    private void FindSources()
    {
        var preset = Session.Preset;
        var layout = _build.Layout;
        var folders = new[] { layout.MediaDirectory, DeploymentLayout.NetworkKitMediaDirectory(layout) }.Where(d => _files.DirectoryExists(WinPath.Combine(d, "sources")));
        var server = preset.Deployment.Pxe.ServerAddress?.Trim();
        var text = Source;
        Sources = [.. new[] { Session.SourcePath, preset.Output.IsoPath is { } iso && !iso.Contains('{', StringComparison.Ordinal) ? iso : null }
            .Concat(folders)
            .Append(string.IsNullOrEmpty(server) ? null : "tftp://" + server)
            .Concat(_tried)
            .OfType<string>()
            .Where(s => s.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)];
        Source = text.Length > 0 ? text : Sources.FirstOrDefault() ?? string.Empty;
    }

    private void Show()
    {
        List<(string Title, BootAudit Audit)> audits = [];
        if (IsWindows && _read.Find(a => IsProjectSource(a) && HasWindowsImages(a)) is { } windows && BootForecast.Of(Session.Preset, windows) is { } forecast)
        {
            audits.Add((ForecastTitle, forecast));
        }

        audits.AddRange(_read.Select(a => (a.Source, a)));
        Rows.Clear();
        foreach (var row in audits.SelectMany(a => a.Audit.Rows.Select(r => new BootAuditRowViewModel(a.Title, r))))
        {
            Rows.Add(row);
        }

        Problems =
        [
            .. audits.SelectMany(a => a.Audit.Problems.Select(p => a.Title + " : " + p)),
            .. _read.Where(a => a.Rows.Count == 0).Select(a => a.Source + " : aucun fichier de démarrage UEFI"),
        ];
        NotReady = [.. audits.SelectMany(a => a.Audit.Blocked(a.Audit.Families[2]).Select(r => string.Join(" · ", new[] { a.Title, r.Place, r.Names }.Where(t => t.Length > 0))))];
        Issues = IsWindows ? _validator.ValidateCodes("NTL-SB-") : [];
        ClearCommand.NotifyCanExecuteChanged();
    }

    private bool IsProjectSource(BootAudit audit) => audit.Source.Equals(Session.SourcePath?.Trim().Trim('"'), StringComparison.OrdinalIgnoreCase);

    private static bool HasWindowsImages(BootAudit audit) =>
        audit.Rows.Any(r => r.Place.StartsWith("boot.wim", StringComparison.OrdinalIgnoreCase) || r.Place.StartsWith("install.", StringComparison.OrdinalIgnoreCase));

    private void Change(bool current, bool value, Action<bool> write, string property)
    {
        if (current == value)
        {
            return;
        }

        write(value);
        Session.MarkDirty();
        OnPropertyChanged(property);
        Show();
    }

    private void SaveSettings() => _settings.Save(Session.Settings);

    private void NotifyCommands()
    {
        CheckCommand.NotifyCanExecuteChanged();
        ClearCommand.NotifyCanExecuteChanged();
        ReadFleetCommand.NotifyCanExecuteChanged();
        UseLoaderCommand.NotifyCanExecuteChanged();
    }
}
