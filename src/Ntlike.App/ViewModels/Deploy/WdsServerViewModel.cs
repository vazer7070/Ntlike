using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Deploy;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.Source;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Presets;

namespace Ntlike.App.ViewModels.Deploy;

/// <summary>État connu du serveur WDS.</summary>
public enum WdsServerState
{
    Unknown,
    Reading,
    Ready,

    /// <summary>Joignable, mais il ne sert pas d'images : rôle absent, non initialisé ou arrêté.</summary>
    Incomplete,
    Failed,
}

/// <summary>Image du serveur, dans une liste.</summary>
public sealed record WdsImageRow(WdsServerImage Image)
{
    public string Name => Image.Name;

    public string? Group => Image.Group;

    public string? FileName => Image.FileName;

    public string? Architecture => Image.Architecture;

    public string? Version => Image.Version;

    /// <summary>Ordre de la colonne : les nombres comme des nombres.</summary>
    public NaturalText? VersionOrder => NaturalText.Of(Version);

    public string StateText => Image.Enabled switch
    {
        true => "Active",
        false => "Désactivée",
        null => string.Empty,
    };

    /// <summary>Nom suivi du groupe, dans la liste des images à diffuser.</summary>
    public string Label => Image.Group is null ? Image.Name : $"{Image.Name} ({Image.Group})";

    public override string ToString() => Label;
}

/// <summary>Serveur WDS : état lu à la demande, images, réponse PXE, multidiffusion et commandes libres.</summary>
public sealed partial class WdsServerViewModel : WdsFormViewModel
{
    private const string TimeFormat = "yyyy-MM-dd HH:mm";

    private readonly IWdsServerClient _client;
    private readonly PageOperation _operation;
    private readonly IDialogService _dialogs;
    private readonly ActivityLog _log;
    private readonly LatestTask _reading = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StateText))]
    [NotifyPropertyChangedFor(nameof(IsReading))]
    private WdsServerState _state;

    /// <summary>Dernier état lu, ou null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    [NotifyPropertyChangedFor(nameof(StateText))]
    [NotifyPropertyChangedFor(nameof(SystemText))]
    [NotifyPropertyChangedFor(nameof(FolderText))]
    [NotifyPropertyChangedFor(nameof(HandsFreeText))]
    [NotifyPropertyChangedFor(nameof(IsRoleMissing))]
    [NotifyPropertyChangedFor(nameof(IsUninitialized))]
    [NotifyPropertyChangedFor(nameof(CanBlockHandsFree))]
    [NotifyPropertyChangedFor(nameof(IsDhcpBlocked))]
    private WdsServerStatus? _status;

    [ObservableProperty]
    private string? _error;

    [ObservableProperty]
    private string? _errorDetail;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(EnableInstallCommand), nameof(DisableInstallCommand), nameof(RemoveInstallCommand))]
    private WdsImageRow? _selectedInstall;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(EnableBootCommand), nameof(DisableBootCommand), nameof(RemoveBootCommand), nameof(SetDefaultBootCommand))]
    private WdsImageRow? _selectedBoot;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddGroupCommand))]
    private string _newGroup = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplyPxeCommand))]
    private WdsAnswerClients? _answerClients;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplyPxeCommand))]
    private WdsPxePrompt? _knownPrompt;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplyPxeCommand))]
    private WdsPxePrompt? _otherPrompt;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CreateTransmissionCommand), nameof(StartTransmissionCommand), nameof(RemoveTransmissionCommand))]
    private WdsImageRow? _multicastImage;

    [ObservableProperty]
    private string _multicastName = string.Empty;

    /// <summary>Heure de départ ; vide = premier poste.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MulticastError))]
    private string _multicastTime = string.Empty;

    /// <summary>Nombre de postes attendus ; vide = aucun.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MulticastError))]
    private string _multicastClients = string.Empty;

    /// <summary>Arguments de wdsutil saisis librement.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RunFreeCommand))]
    private string _freeCommand = string.Empty;

    /// <summary>Sortie de la dernière commande.</summary>
    [ObservableProperty]
    private string? _output;

    public WdsServerViewModel(ProjectSession session, IWdsServerClient client, PageOperation operation, IDialogService dialogs, ActivityLog log)
        : base(session)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _operation = operation ?? throw new ArgumentNullException(nameof(operation));
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        Server = Text("Serveur", "server", () => Wds.Server, v => Wds.Server = v, "Cet ordinateur");
        Server.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TextFieldViewModel.Text))
            {
                Forget();
            }
        };
        operation.IdleChanged += (_, _) => NotifyCommands();
    }

    public TextFieldViewModel Server { get; }

    public ObservableCollection<WdsImageRow> InstallImages { get; } = [];

    public ObservableCollection<WdsImageRow> BootImages { get; } = [];

    public IReadOnlyList<Choice<WdsAnswerClients?>> AnswerChoices { get; } =
    [
        new(null, "Inchangé"),
        new(WdsAnswerClients.All, "Tous les postes"),
        new(WdsAnswerClients.Known, "Postes connus"),
        new(WdsAnswerClients.None, "Aucun"),
    ];

    public IReadOnlyList<Choice<WdsPxePrompt?>> PromptChoices { get; } =
    [
        new(null, "Inchangé"),
        new(WdsPxePrompt.OptIn, "Démarrer avec F12"),
        new(WdsPxePrompt.NoPrompt, "Démarrer sans demander"),
        new(WdsPxePrompt.OptOut, "Démarrer sauf avec Échap"),
    ];

    /// <summary>Fin de la dernière lecture demandée.</summary>
    public Task Completion => _reading.Completion;

    public bool IsReading => State == WdsServerState.Reading;

    public bool HasStatus => Status is not null;

    public string StateText => State switch
    {
        WdsServerState.Reading => "Lecture…",
        WdsServerState.Ready => "En service",
        WdsServerState.Failed => "Échec",
        WdsServerState.Incomplete when Status is { Installed: false } => "Rôle absent",
        WdsServerState.Incomplete when Status is { RootFolder: null } => "Non initialisé",
        WdsServerState.Incomplete => "Arrêté",
        _ => "Non lu",
    };

    public string? SystemText => Status is { } status
        ? string.Join(", ", new[] { status.Computer, status.System, status.Build is null ? null : "build " + status.Build }.Where(t => !string.IsNullOrWhiteSpace(t)))
        : null;

    public string? FolderText => Status is null ? null : Status.RootFolder ?? "Aucun";

    public string? HandsFreeText => Status?.HandsFree switch
    {
        null => null,
        WdsHandsFree.NotSet => "Non défini",
        WdsHandsFree.Blocked => "Bloqué",
        WdsHandsFree.Allowed => "Autorisé (CVE-2026-0386)",
        _ => "Valeur inconnue",
    };

    public bool IsRoleMissing => Status is { Installed: false };

    public bool IsUninitialized => Status is { Installed: true, RootFolder: null };

    public bool CanBlockHandsFree => Status is { Installed: true, HandsFree: not WdsHandsFree.Blocked };

    /// <summary>Le serveur DHCP du même ordinateur ne répond plus : WDS occupe son port.</summary>
    public bool IsDhcpBlocked => Status is { BlocksDhcpServer: true };

    public string? MulticastError =>
        MulticastTime.Trim().Length > 0 && ParseTime() is null ? $"Heure attendue : {DateTime.Today.AddHours(20).ToString(TimeFormat, CultureInfo.InvariantCulture)}."
        : MulticastClients.Trim().Length > 0 && ParseClients() is null ? "Nombre de postes attendu."
        : null;

    private WdsOptions Wds => Session.Preset.Deployment.Wds;

    private string? ServerName => string.IsNullOrWhiteSpace(Wds.Server) ? null : Wds.Server.Trim();

    private string Where => ServerName ?? "cet ordinateur";

    /// <summary>Oublie ce qui a été lu : le serveur n'est plus le même.</summary>
    public override void Reload()
    {
        base.Reload();
        Forget();
    }

    /// <summary>Lit l'état du serveur ; une nouvelle demande remplace celle en cours.</summary>
    [RelayCommand]
    private Task ReadAsync() => _reading.Start(async token =>
    {
        State = WdsServerState.Reading;
        Error = ErrorDetail = null;
        try
        {
            var status = await _client.ReadStatusAsync(ServerName, token);
            token.ThrowIfCancellationRequested();
            Show(status);
        }
        catch (Exception ex) when (SourceErrors.IsExpected(ex))
        {
            token.ThrowIfCancellationRequested();
            Clear();
            State = WdsServerState.Failed;
            Error = ex.Message;
            ErrorDetail = (ex as SourceOperationException)?.Explanation;
            _log.Error($"WDS : {SourceErrors.DescribeForLog(ex)}");
        }
    });

    /// <summary>Affiche un état déjà lu.</summary>
    public void Show(WdsServerStatus status)
    {
        var (install, boot, multicast) = (SelectedInstall?.Image, SelectedBoot?.Image, MulticastImage?.Image);
        Clear();
        Status = status;
        Fill(InstallImages, status.InstallImages.Select(i => new WdsImageRow(i)));
        Fill(BootImages, status.BootImages.Select(i => new WdsImageRow(i)));
        SelectedInstall = Same(InstallImages, install);
        SelectedBoot = Same(BootImages, boot);
        MulticastImage = Same(InstallImages, multicast) ?? InstallImages.FirstOrDefault();
        Error = status.Error is null ? null : "Images illisibles.";
        ErrorDetail = status.Error;
        State = status is { Installed: true, IsRunning: true, RootFolder: not null } ? WdsServerState.Ready : WdsServerState.Incomplete;
        NotifyCommands();
    }

    private static WdsImageRow? Same(IEnumerable<WdsImageRow> rows, WdsServerImage? image) => image is null
        ? null
        : rows.FirstOrDefault(r => r.Image.Group == image.Group && r.Image.Name == image.Name && r.Image.FileName == image.FileName && r.Image.Architecture == image.Architecture);

    private static void Fill<T>(ObservableCollection<T> target, IEnumerable<T> items)
    {
        foreach (var item in items)
        {
            target.Add(item);
        }
    }

    private void Forget()
    {
        _reading.Cancel();
        Clear();
        State = WdsServerState.Unknown;
        Error = ErrorDetail = Output = null;
    }

    private void Clear()
    {
        Status = null;
        SelectedInstall = SelectedBoot = MulticastImage = null;
        InstallImages.Clear();
        BootImages.Clear();
        NotifyCommands();
    }

    // ----- Commandes -----

    private bool IsIdle() => _operation.IsIdle;

    private bool CanChangeInstall() => _operation.IsIdle && SelectedInstall is not null;

    private bool CanChangeBoot() => _operation.IsIdle && SelectedBoot is not null;

    private bool CanMulticast() => _operation.IsIdle && MulticastImage is not null;

    private bool CanAddGroup() => _operation.IsIdle && !string.IsNullOrWhiteSpace(NewGroup);

    private bool CanApplyPxe() => _operation.IsIdle && (AnswerClients is not null || KnownPrompt is not null || OtherPrompt is not null);

    private bool CanRunFree() => _operation.IsIdle && !string.IsNullOrWhiteSpace(FreeCommand);

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private Task StartServiceAsync() => UtilAsync("Démarrage de WDS…", WdsCommands.StartService);

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private Task StopServiceAsync() => Confirm("Arrêter WDS", $"Arrêter WDS sur {Where} ? Les postes ne pourront plus démarrer par PXE.")
        ? UtilAsync("Arrêt de WDS…", WdsCommands.StopService)
        : Task.CompletedTask;

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task InstallRoleAsync()
    {
        if (!Confirm("Rôle WDS", $"Installer le rôle WDS sur {Where} ?"))
        {
            return;
        }

        var restart = false;
        if (await RunAsync("Installation du rôle WDS…", async token => restart = await _client.InstallRoleAsync(ServerName, token)))
        {
            Output = restart ? "Rôle installé. Redémarrage nécessaire." : "Rôle installé.";
        }
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private Task InitializeAsync() => _dialogs.PromptText("Initialiser WDS", $"Dossier RemoteInstall sur {Where}", @"C:\RemoteInstall") is { } folder && folder.Trim().Length > 0
        ? RunAsync("Initialisation de WDS…", async token =>
        {
            Output = await _client.RunAsync(ServerName, [WdsCommands.Initialize(folder.Trim())], token);
            if (Status is { HasDhcpServer: true })
            {
                await _client.ShareDhcpPortAsync(ServerName, token);
            }
        })
        : Task.CompletedTask;

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private Task BlockHandsFreeAsync() => Confirm("Mode mains libres", $"Bloquer le mode mains libres sur {Where} ? WDS redémarre.")
        ? RunAsync("Blocage du mode mains libres…", token => _client.BlockHandsFreeAsync(ServerName, token))
        : Task.CompletedTask;

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private Task ShareDhcpPortAsync() => Confirm("Serveur DHCP", $"Rendre son port au serveur DHCP sur {Where} ? WDS et DHCP redémarrent.")
        ? RunAsync("Port du serveur DHCP…", token => _client.ShareDhcpPortAsync(ServerName, token))
        : Task.CompletedTask;

    [RelayCommand(CanExecute = nameof(CanAddGroup))]
    private async Task AddGroupAsync()
    {
        if (await UtilAsync("Création du groupe…", WdsCommands.AddGroup(NewGroup.Trim())))
        {
            NewGroup = string.Empty;
        }
    }

    [RelayCommand(CanExecute = nameof(CanChangeInstall))]
    private Task EnableInstallAsync() => EnableAsync(SelectedInstall!, true);

    [RelayCommand(CanExecute = nameof(CanChangeInstall))]
    private Task DisableInstallAsync() => EnableAsync(SelectedInstall!, false);

    [RelayCommand(CanExecute = nameof(CanChangeInstall))]
    private Task RemoveInstallAsync() => RemoveAsync(SelectedInstall!);

    [RelayCommand(CanExecute = nameof(CanChangeBoot))]
    private Task EnableBootAsync() => EnableAsync(SelectedBoot!, true);

    [RelayCommand(CanExecute = nameof(CanChangeBoot))]
    private Task DisableBootAsync() => EnableAsync(SelectedBoot!, false);

    [RelayCommand(CanExecute = nameof(CanChangeBoot))]
    private Task RemoveBootAsync() => RemoveAsync(SelectedBoot!);

    [RelayCommand(CanExecute = nameof(CanChangeBoot))]
    private Task SetDefaultBootAsync() => UtilAsync("Image de démarrage par défaut…", [.. WdsCommands.SetDefaultBoot(SelectedBoot!.Image, Wds.IncludeBiosClients)]);

    [RelayCommand(CanExecute = nameof(CanApplyPxe))]
    private Task ApplyPxeAsync()
    {
        var commands = new List<string>();
        if (AnswerClients is { } clients)
        {
            commands.Add(WdsCommands.AnswerClients(clients));
        }

        if (KnownPrompt is not null || OtherPrompt is not null)
        {
            commands.Add(WdsCommands.PxePrompt(KnownPrompt, OtherPrompt));
        }

        return UtilAsync("Réponse PXE…", [.. commands]);
    }

    [RelayCommand(CanExecute = nameof(CanMulticast))]
    private Task CreateTransmissionAsync()
    {
        if (MulticastError is not null)
        {
            return Task.CompletedTask;
        }

        var image = MulticastImage!.Image;
        var name = string.IsNullOrWhiteSpace(MulticastName) ? image.Name : MulticastName.Trim();
        return UtilAsync("Création de la multidiffusion…", WdsCommands.NewTransmission(image, name, ParseTime(), ParseClients()));
    }

    [RelayCommand(CanExecute = nameof(CanMulticast))]
    private Task StartTransmissionAsync() => UtilAsync("Démarrage de la multidiffusion…", WdsCommands.StartTransmission(MulticastImage!.Image));

    [RelayCommand(CanExecute = nameof(CanMulticast))]
    private Task RemoveTransmissionAsync() => Confirm("Multidiffusion", $"Retirer la multidiffusion de {MulticastImage!.Name} ? Les postes en cours sont déconnectés.")
        ? UtilAsync("Retrait de la multidiffusion…", WdsCommands.RemoveTransmission(MulticastImage!.Image))
        : Task.CompletedTask;

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private Task ListTransmissionsAsync() => UtilAsync("Lecture des multidiffusions…", WdsCommands.ListTransmissions, refresh: false);

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private Task ShowConfigurationAsync() => UtilAsync("Lecture de la configuration…", WdsCommands.ShowConfiguration, refresh: false);

    [RelayCommand(CanExecute = nameof(CanRunFree))]
    private Task RunFreeAsync()
    {
        var command = FreeCommand.Trim();
        if (command.StartsWith("wdsutil", StringComparison.OrdinalIgnoreCase) && command.IndexOf(' ', StringComparison.Ordinal) is > 0 and var space)
        {
            command = command[space..].TrimStart();
        }

        return Confirm("wdsutil", $"Lancer cette commande sur {Where} ?") ? UtilAsync("wdsutil…", command) : Task.CompletedTask;
    }

    [RelayCommand]
    private void CloseOutput() => Output = null;

    private Task EnableAsync(WdsImageRow row, bool enabled) =>
        UtilAsync(enabled ? "Activation de l'image…" : "Désactivation de l'image…", WdsCommands.Enable(row.Image, enabled));

    private Task RemoveAsync(WdsImageRow row) => _dialogs.Confirm("Supprimer l'image", $"Supprimer {row.Label} de WDS sur {Where} ?", isDanger: true)
        ? UtilAsync("Suppression de l'image…", WdsCommands.Remove(row.Image))
        : Task.CompletedTask;

    private bool Confirm(string title, string message) => _dialogs.Confirm(title, message);

    private Task<bool> UtilAsync(string message, string command, bool refresh = true) => UtilAsync(message, [command], refresh);

    private Task<bool> UtilAsync(string message, IReadOnlyList<string> commands, bool refresh = true) => RunAsync(
        message,
        async token =>
        {
            var text = await _client.RunAsync(ServerName, commands, token);
            Output = text.Length == 0 ? "Terminé." : text;
        },
        refresh);

    private async Task<bool> RunAsync(string message, Func<CancellationToken, Task> work, bool refresh = true)
    {
        Output = null;
        var completed = await _operation.RunAsync(message, "WDS", (_, token) => work(token), ex => Output = (ex as SourceOperationException)?.Explanation);
        if (completed && refresh)
        {
            var output = Output;
            await ReadAsync();
            Output = output;
        }

        return completed;
    }

    private DateTime? ParseTime() =>
        DateTime.TryParseExact(MulticastTime.Trim(), [TimeFormat, "dd/MM/yyyy HH:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) ? time : null;

    private int? ParseClients() =>
        int.TryParse(MulticastClients.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var count) && count > 0 ? count : null;

    private void NotifyCommands()
    {
        foreach (var command in new IRelayCommand[]
        {
            StartServiceCommand, StopServiceCommand, InstallRoleCommand, InitializeCommand, BlockHandsFreeCommand, ShareDhcpPortCommand, AddGroupCommand,
            EnableInstallCommand, DisableInstallCommand, RemoveInstallCommand, EnableBootCommand, DisableBootCommand, RemoveBootCommand,
            SetDefaultBootCommand, ApplyPxeCommand, CreateTransmissionCommand, StartTransmissionCommand, RemoveTransmissionCommand,
            ListTransmissionsCommand, ShowConfigurationCommand, RunFreeCommand,
        })
        {
            command.NotifyCanExecuteChanged();
        }
    }
}
