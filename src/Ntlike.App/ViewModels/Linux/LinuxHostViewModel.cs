using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Linux;
using Ntlike.App.Services.Source;
using Ntlike.App.ViewModels.Deploy;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Downloads;
using Ntlike.Core.Execution;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Linux;

/// <summary>Bloc « Linux » de la page « Espace de travail » : système des constructions Linux, son état et ses réglages.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Linux.LinuxHostView</c>.</remarks>
public sealed partial class LinuxHostViewModel : ObservableObject
{
    private const string AllFiles = "Tous les fichiers (*.*)|*.*";
    private const string DistributionFiles = "Distribution (*.tar;*.tar.gz;*.tar.xz)|*.tar;*.tar.gz;*.tar.xz|" + AllFiles;

    private readonly ProjectSession _session;
    private readonly ILinuxHostManager _manager;
    private readonly LinuxHostSelector _hosts;
    private readonly ILinuxHostKeyReader _keys;
    private readonly IDialogService _dialogs;
    private readonly IHostEnvironment _host;
    private readonly IProcessRunner _processes;
    private readonly IAppSettingsStore _store;
    private readonly ActivityLog _log;
    private bool _checked;

    /// <summary>État lu, ou null tant qu'il ne l'a pas été avec ces réglages.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus), nameof(Severity), nameof(StateText), nameof(StateDetail), nameof(SystemText), nameof(CacheText))]
    [NotifyPropertyChangedFor(nameof(CanInstall), nameof(InstallText), nameof(CanRepair), nameof(CanRestart), nameof(CanRemove), nameof(HasCache))]
    [NotifyPropertyChangedFor(nameof(CanExport), nameof(CanTrust), nameof(CanInstallFile))]
    private LinuxHostStatus? _status;

    /// <summary>Raison pour laquelle la dernière saisie n'a pas été retenue.</summary>
    [ObservableProperty]
    private string? _inputError;

    public LinuxHostViewModel(
        ProjectSession session,
        ILinuxHostManager manager,
        LinuxHostSelector hosts,
        ILinuxHostKeyReader keys,
        PageOperation operation,
        IDialogService dialogs,
        IHostEnvironment host,
        IProcessRunner processes,
        IAppSettingsStore store,
        IEnumerable<ISecretProtector> protectors,
        ActivityLog log)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _manager = manager ?? throw new ArgumentNullException(nameof(manager));
        _hosts = hosts ?? throw new ArgumentNullException(nameof(hosts));
        _keys = keys ?? throw new ArgumentNullException(nameof(keys));
        Operation = operation ?? throw new ArgumentNullException(nameof(operation));
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _processes = processes ?? throw new ArgumentNullException(nameof(processes));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        Password = new FogSecretFieldViewModel("Mot de passe", protectors, () => Ssh.Password, v => Ssh.Password = v, Changed);
        KeyPassphrase = new FogSecretFieldViewModel("Phrase de la clé", protectors, () => Ssh.KeyPassphrase, v => Ssh.KeyPassphrase = v, Changed);
        Kinds =
        [
            new(LinuxHostKind.Auto, "Automatique"),
            .. host.IsWindows || Settings.Host == LinuxHostKind.Wsl ? [new Choice<LinuxHostKind>(LinuxHostKind.Wsl, "WSL 2")] : Array.Empty<Choice<LinuxHostKind>>(),
            .. !host.IsWindows || Settings.Host == LinuxHostKind.Local ? [new Choice<LinuxHostKind>(LinuxHostKind.Local, "Cet ordinateur")] : Array.Empty<Choice<LinuxHostKind>>(),
            new(LinuxHostKind.Ssh, "Machine SSH"),
        ];
        operation.IdleChanged += (_, _) => NotifyCommands();
    }

    private LinuxHostSettings Settings => _session.Settings.Linux;

    private LinuxSshSettings Ssh => Settings.Ssh;

    /// <summary>Opération en cours : installation, réparation, export…</summary>
    public PageOperation Operation { get; }

    /// <summary>Faux pendant une opération, ici ou ailleurs : la session en cours emploie ces réglages.</summary>
    public bool CanEdit => Operation.IsIdle;

    // ----- Choix du système -----

    public IReadOnlyList<Choice<LinuxHostKind>> Kinds { get; }

    public LinuxHostKind Kind
    {
        get => Settings.Host;
        set
        {
            if (value != Settings.Host)
            {
                Settings.Host = value;
                Changed();
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsSsh));
                OnPropertyChanged(nameof(IsWsl));
            }
        }
    }

    /// <summary>Une machine SSH sert, ou peut servir au choix automatique.</summary>
    public bool IsSsh => Kind == LinuxHostKind.Ssh || (Kind == LinuxHostKind.Auto && _host.IsWindows && Ssh.IsConfigured);

    /// <summary>Les réglages de la distribution servent.</summary>
    public bool IsWsl => Kind == LinuxHostKind.Wsl || (Kind == LinuxHostKind.Auto && _host.IsWindows);

    // ----- Machine SSH -----

    public string? SshHost
    {
        get => Ssh.Host;
        set
        {
            if (string.Equals(value?.Trim() ?? string.Empty, Ssh.Host ?? string.Empty, StringComparison.Ordinal))
            {
                return;
            }

            if (Optional(value) is not { } address)
            {
                Ssh.Host = null;
                Ssh.HostKeyFingerprint = null;
            }
            else if (Ssh.WithAddress(address) is { } changed)
            {
                Settings.Ssh = changed;
            }
            else
            {
                Refuse("Adresse incorrecte : [compte@]machine[:port].", nameof(SshHost));
                return;
            }

            Changed();
            OnPropertyChanged();
            OnPropertyChanged(nameof(SshPort));
            OnPropertyChanged(nameof(SshUserName));
            OnPropertyChanged(nameof(SshFingerprint));
        }
    }

    public string SshPort
    {
        get => Ssh.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        set
        {
            if (!int.TryParse(value, out var port) || port is < 1 or > 65535)
            {
                Refuse("Port attendu : 1 à 65535.", nameof(SshPort));
            }
            else
            {
                Change(Ssh.Port, port, v => Ssh.Port = v, nameof(SshPort));
            }
        }
    }

    public string SshUserName
    {
        get => Ssh.UserName;
        set => Change(Ssh.UserName, Optional(value) ?? "root", v => Ssh.UserName = v, nameof(SshUserName));
    }

    /// <summary>Mot de passe du compte et de sudo ; sans lui ni clé, il est demandé.</summary>
    public FogSecretFieldViewModel Password { get; }

    public string? SshKeyFile
    {
        get => Ssh.KeyFile;
        set
        {
            Change(Ssh.KeyFile, Optional(value), v => Ssh.KeyFile = v, nameof(SshKeyFile));
            OnPropertyChanged(nameof(HasKeyFile));
        }
    }

    public bool HasKeyFile => !string.IsNullOrWhiteSpace(Ssh.KeyFile);

    public FogSecretFieldViewModel KeyPassphrase { get; }

    /// <summary>Empreinte acceptée.</summary>
    public string? SshFingerprint
    {
        get => Ssh.HostKeyFingerprint;
        set
        {
            var text = Optional(value);
            if (text is not null && LinuxSshSettings.NormalizeFingerprint(text) is null)
            {
                Refuse("Empreinte attendue : SHA256:…", nameof(SshFingerprint));
            }
            else
            {
                Change(Ssh.HostKeyFingerprint, LinuxSshSettings.NormalizeFingerprint(text), v => Ssh.HostKeyFingerprint = v, nameof(SshFingerprint));
            }
        }
    }

    // ----- Autres réglages -----

    public string WorkDirectory
    {
        get => Settings.WorkDirectory;
        set
        {
            var text = Optional(value) ?? new LinuxHostSettings().WorkDirectory;
            if (LinuxHostSettings.CheckWorkDirectory(text) is { } problem)
            {
                Refuse(problem, nameof(WorkDirectory));
            }
            else
            {
                Change(Settings.WorkDirectory, text, v => Settings.WorkDirectory = v, nameof(WorkDirectory));
            }
        }
    }

    /// <summary>Gigaoctets ; 0 : aucune limite.</summary>
    public string CacheLimit
    {
        get => Settings.CacheLimit.ToString(System.Globalization.CultureInfo.InvariantCulture);
        set
        {
            if (!int.TryParse(value, out var limit) || limit < 0)
            {
                Refuse("Taille attendue en gigaoctets ; 0 : aucune limite.", nameof(CacheLimit));
            }
            else if (limit != Settings.CacheLimit)
            {
                Settings.CacheLimit = limit;
                InputError = null;
                Save();
                OnPropertyChanged();
            }
        }
    }

    public string? WslDirectory
    {
        get => Settings.WslDirectory;
        set => Change(Settings.WslDirectory, Optional(value), v => Settings.WslDirectory = v, nameof(WslDirectory));
    }

    public string WslDirectoryPlaceholder => new LinuxHostSettings().WslDirectoryOrDefault;

    public string? Mirror
    {
        get => Settings.Mirror;
        set
        {
            var text = Optional(value);
            if (text is not null && !LinuxHostSettings.IsMirror(text))
            {
                Refuse("Adresse http ou https attendue.", nameof(Mirror));
            }
            else
            {
                Change(Settings.Mirror, text, v => Settings.Mirror = v, nameof(Mirror));
            }
        }
    }

    /// <summary>Les réglages servent à une image Linux ; pour les autres, ils attendent la première vérification.</summary>
    public bool ShowSettings => _session.Preset.System == PresetSystem.Linux || _checked;

    // ----- État -----

    public bool HasStatus => Status is not null;

    public IssueSeverity Severity => Status switch
    {
        null or { IsReady: true } => IssueSeverity.Info,
        { State: LinuxHostState.RestartPending or LinuxHostState.DistributionOutdated or LinuxHostState.SshKeyUnknown or LinuxHostState.SshNotConfigured } => IssueSeverity.Warning,
        _ => IssueSeverity.Error,
    };

    public string StateText => Status is not { } status ? string.Empty : status.Kind == LinuxHostKind.Wsl && !status.IsReady ? status.Message : $"{status.Name} : {status.Message}";

    /// <summary>Raison technique, clé présentée ou programmes absents.</summary>
    public string? StateDetail => Status switch
    {
        { HostKey: { } key } => key,
        { MissingPrograms.Count: > 0 } missing => string.Join(", ", missing.MissingPrograms),
        { Detail: { } detail } => detail,
        _ => null,
    };

    /// <summary>« Ubuntu 26.04.1 LTS, WSL 2.6.3.0 ».</summary>
    public string? SystemText => Status is { } status && Join(status.System, status.WslVersion is { } version ? "WSL " + version : null) is { Length: > 0 } text ? text : null;

    /// <summary>« Cache : 3,0 Go, 200 Go libres ».</summary>
    public string? CacheText => Join(
        HasCache ? $"Cache : {DownloadText.Size(UsedSpace)}" : null,
        Status?.FreeSpace is { } free ? $"{DownloadText.Size(free)} libres" : null) is { Length: > 0 } text ? text : null;

    public bool HasCache => UsedSpace > 0;

    /// <summary>Cache et restes des constructions interrompues.</summary>
    private long UsedSpace => (Status?.CacheSize ?? 0) + (Status?.LeftoverSize ?? 0);

    public bool CanInstall => Status is { Action: LinuxHostAction.Install } status && (status.State != LinuxHostState.ToolsMissing || status.CanInstallTools);

    public string InstallText => Status?.State == LinuxHostState.DistributionOutdated ? "Mettre à jour" : "Installer";

    /// <summary>La distribution, ou les programmes de l'autre machine, peuvent être refaits.</summary>
    public bool CanRepair => Status is { State: LinuxHostState.Ready or LinuxHostState.DistributionBroken or LinuxHostState.DistributionOutdated or LinuxHostState.Failed };

    public bool CanRemove => CanRepair && Status!.Kind == LinuxHostKind.Wsl;

    public bool CanRestart => Status is { Action: LinuxHostAction.Restart };

    public bool CanTrust => Status is { Action: LinuxHostAction.TrustKey, HostKey: not null };

    /// <summary>Installation sans Internet, d'une distribution exportée.</summary>
    public bool CanInstallFile => Status is { State: LinuxHostState.WslMissing or LinuxHostState.PlatformOff or LinuxHostState.DistributionMissing or LinuxHostState.DistributionBroken };

    public bool CanExport => Status is { Kind: LinuxHostKind.Wsl, IsReady: true };

    /// <summary>Page affichée : l'état est lu si l'image est une image Linux et si rien n'est à demander.</summary>
    public async Task OnActivatedAsync()
    {
        OnPropertyChanged(string.Empty);
        Password.Reload();
        KeyPassphrase.Reload();
        if (Status is null && Operation.IsIdle && _session.Preset.System == PresetSystem.Linux && !AsksPassword)
        {
            await CheckAsync().ConfigureAwait(true);
        }
    }

    /// <summary>La lecture de l'état ouvrirait une saisie de mot de passe.</summary>
    private bool AsksPassword => _hosts.Kind == LinuxHostKind.Ssh && Ssh.IsConfigured && Ssh.HostKeyFingerprint is not null
        && (HasKeyFile ? Ssh.KeyPassphrase?.Storage == SecretStorage.Prompt : Ssh.Password is null or { IsEmpty: true } or { Storage: SecretStorage.Prompt });

    // ----- Commandes -----

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private async Task CheckAsync()
    {
        _checked = true;
        OnPropertyChanged(nameof(ShowSettings));
        var (done, status) = await RunAsync("Lecture de l'état…", "Système Linux", (_, token) => _manager.StatusAsync(token)).ConfigureAwait(true);
        if (done)
        {
            Status = status;
        }
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private Task InstallAsync() => InstallAsync(new LinuxInstallFiles());

    /// <summary>Installe à partir d'une distribution enregistrée, sans Internet.</summary>
    [RelayCommand(CanExecute = nameof(CanEdit))]
    private async Task InstallFromFileAsync()
    {
        if (_dialogs.OpenFile("Distribution à installer", DistributionFiles) is not { } distribution)
        {
            return;
        }

        string? package = null;
        if (Status?.State == LinuxHostState.WslMissing && (package = _dialogs.OpenFile("Paquet WSL", "Paquet WSL (*.msi)|*.msi")) is null)
        {
            return;
        }

        var files = new LinuxInstallFiles { Distribution = distribution, WslPackage = package };
        await (CanRepair ? RepairAsync(files) : InstallAsync(files)).ConfigureAwait(true);
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private Task RepairAsync() => RepairAsync(new LinuxInstallFiles());

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private async Task RemoveAsync()
    {
        if (!_dialogs.Confirm("Retirer la distribution", "Retirer la distribution NTLike, son disque et son cache ?", isDanger: true))
        {
            return;
        }

        var (done, _) = await RunAsync("Retrait de la distribution…", "Retirer la distribution", async (progress, token) =>
        {
            await _manager.RemoveAsync(progress, token).ConfigureAwait(false);
            return true;
        }).ConfigureAwait(true);
        if (done)
        {
            _log.Success("Distribution NTLike retirée.");
        }

        await ReadAgainAsync().ConfigureAwait(true);
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private async Task CleanAsync()
    {
        var (done, freed) = await RunAsync("Nettoyage…", "Vider le cache", (_, token) => _manager.CleanAsync(token)).ConfigureAwait(true);
        if (done)
        {
            _log.Success($"Cache Linux vidé : {DownloadText.Size(freed)} libérés.");
        }

        await ReadAgainAsync().ConfigureAwait(true);
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private async Task ExportAsync()
    {
        if (_dialogs.SaveFile("Enregistrer la distribution", DistributionFiles, "ntlike-linux.tar.gz") is not { } file)
        {
            return;
        }

        var (done, _) = await RunAsync("Export de la distribution…", "Enregistrer la distribution", async (progress, token) =>
        {
            await _manager.ExportAsync(file, progress, token).ConfigureAwait(false);
            return true;
        }).ConfigureAwait(true);
        if (done)
        {
            _log.Success($"Distribution enregistrée : {file}");
            await ReadAgainAsync().ConfigureAwait(true);
        }
    }

    /// <summary>Lit la clé de la machine et la retient après accord.</summary>
    [RelayCommand(CanExecute = nameof(CanEdit))]
    private async Task AcceptKeyAsync()
    {
        if (!Ssh.IsConfigured)
        {
            InputError = "Indiquez la machine.";
            return;
        }

        var ssh = Ssh;
        var (done, key) = await RunAsync("Lecture de la clé…", "Clé SSH", (_, token) => _keys.ReadAsync(ssh, token)).ConfigureAwait(true);
        if (done && _dialogs.Confirm("Clé SSH", $"Accepter cette clé pour {Ssh.Host} ?\n{key}"))
        {
            SshFingerprint = key;
            if (!AsksPassword)
            {
                await CheckAsync().ConfigureAwait(true);
            }
        }
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private void BrowseKey()
    {
        if (_dialogs.OpenFile("Clé privée", AllFiles) is { } path)
        {
            SshKeyFile = path;
        }
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private void BrowseWslDirectory()
    {
        if (_dialogs.OpenFolder("Disque de la distribution", Settings.WslDirectoryOrDefault) is { } folder)
        {
            WslDirectory = folder;
        }
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private async Task RestartAsync()
    {
        if (_dialogs.Confirm("Redémarrer Windows", "Redémarrer Windows maintenant ? Le travail non enregistré des autres programmes sera perdu.", isDanger: true))
        {
            await RunAsync("Redémarrage…", "Redémarrer Windows", async (_, token) =>
            {
                var result = await _processes.RunAsync(new ProcessRequest("shutdown.exe", "/r /t 0"), cancellationToken: token).ConfigureAwait(false);
                if (result.ExitCode != 0)
                {
                    throw new SourceOperationException("Windows refuse de redémarrer.", result.StandardError.Trim());
                }

                return true;
            }).ConfigureAwait(true);
        }
    }

    private async Task InstallAsync(LinuxInstallFiles files)
    {
        if (Status is { State: LinuxHostState.ToolsMissing } status
            && !_dialogs.Confirm("Installer les programmes", $"Installer sur {status.Name} : {string.Join(", ", LinuxTools.PackagesOf(status.MissingPrograms))} ?"))
        {
            return;
        }

        await ChangeAsync("Installation…", "Installer le système Linux", (progress, token) => _manager.InstallAsync(files, progress, token)).ConfigureAwait(true);
    }

    private async Task RepairAsync(LinuxInstallFiles files)
    {
        if (Status is { Kind: LinuxHostKind.Wsl } && !_dialogs.Confirm("Réparer", "Refaire la distribution NTLike ? Son cache sera perdu."))
        {
            return;
        }

        await ChangeAsync("Réparation…", "Réparer le système Linux", (progress, token) => _manager.RepairAsync(files, progress, token)).ConfigureAwait(true);
    }

    private async Task ChangeAsync(string message, string title, Func<IProgress<LinuxHostProgress>, CancellationToken, Task<LinuxHostStatus>> change)
    {
        var (done, status) = await RunAsync(message, title, change).ConfigureAwait(true);
        if (!done)
        {
            await ReadAgainAsync().ConfigureAwait(true);
            return;
        }

        Status = status;
        if (CanRestart)
        {
            await RestartAsync().ConfigureAwait(true);
        }
        else if (Status is { IsReady: true })
        {
            _log.Success("Système Linux prêt.");
        }
    }

    /// <summary>Relit l'état après une opération, sans ouvrir une seconde boîte d'erreur.</summary>
    private async Task ReadAgainAsync()
    {
        var (_, status) = await RunAsync("Lecture de l'état…", "Système Linux", async (_, token) =>
        {
            try
            {
                return await _manager.StatusAsync(token).ConfigureAwait(false);
            }
            catch (LinuxHostException)
            {
                return null;
            }
        }).ConfigureAwait(true);
        Status = status;
    }

    /// <summary>Travail sur un autre fil : l'ouverture d'une liaison ou de WSL peut bloquer.</summary>
    private async Task<(bool Done, T? Value)> RunAsync<T>(string message, string title, Func<IProgress<LinuxHostProgress>, CancellationToken, Task<T>> operation)
    {
        T? value = default;
        var done = await Operation.RunAsync(message, title, async (progress, token) =>
        {
            var steps = new ImmediateProgress<LinuxHostProgress>(p => progress.Report(new SourceProgress(p.Text, p.Percent)));
            value = await Task.Run(() => operation(steps, token), token).ConfigureAwait(true);
        }).ConfigureAwait(true);
        return (done, value);
    }

    // ----- Écriture des réglages -----

    private void Change<T>(T current, T value, Action<T> write, string property)
    {
        if (EqualityComparer<T>.Default.Equals(current, value))
        {
            return;
        }

        write(value);
        Changed();
        OnPropertyChanged(property);
    }

    /// <summary>La saisie n'est pas retenue ; le champ reprend sa valeur.</summary>
    private void Refuse(string problem, string property)
    {
        InputError = problem;
        OnPropertyChanged(property);
    }

    private void Changed()
    {
        InputError = null;
        Status = null;
        Save();
    }

    private void Save()
    {
        try
        {
            _store.Save(_session.Settings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Warning($"Réglages de NTLike non enregistrés : {ex.Message}");
        }
    }

    private void NotifyCommands()
    {
        OnPropertyChanged(nameof(CanEdit));
        CheckCommand.NotifyCanExecuteChanged();
        InstallCommand.NotifyCanExecuteChanged();
        InstallFromFileCommand.NotifyCanExecuteChanged();
        RepairCommand.NotifyCanExecuteChanged();
        RemoveCommand.NotifyCanExecuteChanged();
        CleanCommand.NotifyCanExecuteChanged();
        ExportCommand.NotifyCanExecuteChanged();
        AcceptKeyCommand.NotifyCanExecuteChanged();
        BrowseKeyCommand.NotifyCanExecuteChanged();
        BrowseWslDirectoryCommand.NotifyCanExecuteChanged();
        RestartCommand.NotifyCanExecuteChanged();
    }

    private static string? Optional(string? value) => value?.Trim() is { Length: > 0 } text ? text : null;

    private static string Join(params string?[] parts) => string.Join(", ", parts.Where(p => !string.IsNullOrEmpty(p)));
}
