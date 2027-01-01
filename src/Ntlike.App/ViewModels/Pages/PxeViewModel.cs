using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Deploy;
using Ntlike.App.Services.Finish;
using Ntlike.App.Services.Registry;
using Ntlike.App.ViewModels.Deploy;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Deployment;
using Ntlike.Core.Deployment.Pxe;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Pages;

/// <summary>
/// PXE : fichiers de démarrage de chaque type de poste, configurations DHCP, installation d'une image Linux, diagnostic du
/// démarrage réseau et fichiers du serveur FOG.
/// </summary>
public sealed partial class PxeViewModel : PageViewModel
{
    /// <summary>Attente d'un fichier du serveur FOG.</summary>
    private static readonly TimeSpan TransferTimeout = TimeSpan.FromSeconds(10);

    /// <summary>Onglet montré pour une image Linux seulement.</summary>
    private const int LinuxTab = 1;

    private readonly PresetSectionValidator _validator;
    private readonly IDialogService _dialogs;
    private readonly IClipboardService _clipboard;
    private readonly IShellService _shell;
    private readonly IFileSystem _files;
    private readonly IPxeProbeNetwork _network;
    private readonly PxeCards _cards;
    private readonly ActivityLog _log;
    private readonly IUiDispatcher _dispatcher;
    private readonly IReadOnlyList<PxeBootFileViewModel> _bootFiles;
    private readonly TypedTexts _typed = new();

    [ObservableProperty]
    private PxeFile? _selectedFile;

    /// <summary>Dossier où les configurations viennent d'être écrites.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGeneratedFolder))]
    [NotifyCanExecuteChangedFor(nameof(OpenGeneratedFolderCommand))]
    private string? _generatedFolder;

    /// <summary>Carte du diagnostic ; null = toutes.</summary>
    [ObservableProperty]
    private PxeCard? _selectedCard;

    [ObservableProperty]
    private int _selectedTab;

    public PxeViewModel(
        ProjectSession session,
        FogConnection connection,
        PresetSectionValidator validator,
        IDialogService dialogs,
        IClipboardService clipboard,
        IShellService shell,
        IFileSystem files,
        IPxeProbeNetwork network,
        PxeCards cards,
        ActivityLog log,
        IUiDispatcher dispatcher,
        FogContext context)
        : base(session)
    {
        Connection = connection ?? throw new ArgumentNullException(nameof(connection));
        _validator = validator ?? throw new ArgumentNullException(nameof(validator));
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        _clipboard = clipboard ?? throw new ArgumentNullException(nameof(clipboard));
        _shell = shell ?? throw new ArgumentNullException(nameof(shell));
        _files = files ?? throw new ArgumentNullException(nameof(files));
        _network = network ?? throw new ArgumentNullException(nameof(network));
        _cards = cards ?? throw new ArgumentNullException(nameof(cards));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));

        _bootFiles =
        [
            Boot("BIOS", PxeClientKind.Bios, PxeBootFiles.FogBios, () => Pxe.BiosBootFile, v => Pxe.BiosBootFile = v ?? string.Empty, string.Empty),
            Boot("UEFI x64", PxeClientKind.UefiX64, PxeBootFiles.FogUefiX64, () => Pxe.UefiX64BootFile, v => Pxe.UefiX64BootFile = v, string.Empty),
            Boot("UEFI 32 bits", PxeClientKind.UefiX86, PxeBootFiles.FogAlternatives(PxeClientKind.UefiX86)[0], () => Pxe.UefiX86BootFile, v => Pxe.UefiX86BootFile = v, null),
            Boot("UEFI ARM64", PxeClientKind.UefiArm64, PxeBootFiles.FogUefiArm64, () => Pxe.UefiArm64BootFile, v => Pxe.UefiArm64BootFile = v, string.Empty),
            Boot("iPXE", PxeClientKind.Ipxe, PxeBootFiles.FogIpxe, () => Pxe.IpxeBootFile, v => Pxe.IpxeBootFile = v ?? string.Empty, string.Empty),
        ];

        Generate = Operation(GenerateCommand);
        Probe = Operation(ProbeCommand);
        ServerFiles = Operation(ReadServerFilesCommand);
        Clients = [];
        Linux = new PxeLinuxViewModel(context);
        Linux.PresetChanged += (_, _) => Refresh();
        Wds = new PxeWdsViewModel(context);
        Wds.PresetChanged += (_, _) => Refresh();
        ReloadWithPreset(Reload);
        Connection.Changed += (_, _) => OnConnectionChanged();
        LoadClients();
        Refresh();

        PxeBootFileViewModel Boot(string label, PxeClientKind kind, string file, Func<string?> read, Action<string?> write, string? disabled) =>
            new(label, file, PxeBootFiles.FogAlternatives(kind), read, write, disabled, () => Changed());

        FogOperation Operation(IRelayCommand command)
        {
            var operation = new FogOperation(_log, _dispatcher);
            operation.RunningChanged += (_, _) => command.NotifyCanExecuteChanged();
            return operation;
        }
    }

    public override string Title => "PXE";

    public override string Glyph => "\uE839";

    public override NavGroup Group => NavGroup.Deploy;

    public override int Order => 20;

    public override PageSystems Systems => PageSystems.All;

    public FogConnection Connection { get; }

    /// <summary>Installation d'une image Linux par le réseau.</summary>
    public PxeLinuxViewModel Linux { get; }

    /// <summary>iPXE servi par WDS.</summary>
    public PxeWdsViewModel Wds { get; }

    public bool IsLinux => Linux.IsLinux;

    private PxeOptions Pxe => Session.Preset.Deployment.Pxe;

    private FogOptions Fog => Session.Preset.Deployment.Fog;

    public ObservableCollection<ValidationIssue> Issues { get; } = [];

    // ----- Configuration -----

    /// <summary>La construction écrit les configurations.</summary>
    public bool Enabled
    {
        get => Pxe.Enabled;
        set => Change(Pxe.Enabled, value, v => Pxe.Enabled = v, nameof(Enabled));
    }

    public bool WindowsDhcp
    {
        get => Has(DhcpServerKinds.Windows);
        set => Set(DhcpServerKinds.Windows, value, nameof(WindowsDhcp));
    }

    public bool DnsmasqProxy
    {
        get => Has(DhcpServerKinds.DnsmasqProxy);
        set => Set(DhcpServerKinds.DnsmasqProxy, value, nameof(DnsmasqProxy));
    }

    public bool IscDhcp
    {
        get => Has(DhcpServerKinds.Isc);
        set => Set(DhcpServerKinds.Isc, value, nameof(IscDhcp));
    }

    public bool KeaDhcp
    {
        get => Has(DhcpServerKinds.Kea);
        set => Set(DhcpServerKinds.Kea, value, nameof(KeaDhcp));
    }

    public bool WdsServer
    {
        get => Has(DhcpServerKinds.Wds);
        set => Set(DhcpServerKinds.Wds, value, nameof(WdsServer));
    }

    public string? ServerAddress
    {
        get => _typed.Show(Pxe.ServerAddress);
        set => Change(Pxe.ServerAddress, _typed.Keep(value, Optional(value)), v => Pxe.ServerAddress = v, nameof(ServerAddress));
    }

    /// <summary>Serveur retenu sans saisie : celui de FOG.</summary>
    public string ServerPlaceholder => PxeSettings.ServerOf(new PxeOptions(), Fog) ?? "Adresse du serveur TFTP";

    public string? Subnet
    {
        get => _typed.Show(Pxe.Subnet);
        set => Change(Pxe.Subnet, _typed.Keep(value, Optional(value)), v => Pxe.Subnet = v, nameof(Subnet));
    }

    public string SubnetMask
    {
        get => _typed.Show(Pxe.SubnetMask);
        set => Change(Pxe.SubnetMask, _typed.Keep(value, (value ?? string.Empty).Trim()), v => Pxe.SubnetMask = v, nameof(SubnetMask));
    }

    public string? RangeStart
    {
        get => _typed.Show(Pxe.RangeStart);
        set => Change(Pxe.RangeStart, _typed.Keep(value, Optional(value)), v => Pxe.RangeStart = v, nameof(RangeStart));
    }

    public string? RangeEnd
    {
        get => _typed.Show(Pxe.RangeEnd);
        set => Change(Pxe.RangeEnd, _typed.Keep(value, Optional(value)), v => Pxe.RangeEnd = v, nameof(RangeEnd));
    }

    public string? Gateway
    {
        get => _typed.Show(Pxe.Gateway);
        set => Change(Pxe.Gateway, _typed.Keep(value, Optional(value)), v => Pxe.Gateway = v, nameof(Gateway));
    }

    /// <summary>Adresses séparées par une virgule, un point-virgule ou une espace.</summary>
    public string DnsServers
    {
        get => _typed.Show(string.Join("; ", Pxe.DnsServers));
        set
        {
            var servers = (value ?? string.Empty).Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            _typed.Keep(value, string.Join("; ", servers));
            if (!servers.SequenceEqual(Pxe.DnsServers, StringComparer.Ordinal))
            {
                Pxe.DnsServers = servers;
                Changed(nameof(DnsServers));
            }
        }
    }

    public IReadOnlyList<PxeBootFileViewModel> BootFiles => _bootFiles;

    public string? HttpBootUrl
    {
        get => _typed.Show(Pxe.HttpBootUrl);
        set => Change(Pxe.HttpBootUrl, _typed.Keep(value, Optional(value)), v => Pxe.HttpBootUrl = v, nameof(HttpBootUrl));
    }

    // ----- Fichiers -----

    public FogOperation Generate { get; }

    /// <summary>Configurations d'après le preset, à jour après chaque modification.</summary>
    public ObservableCollection<PxeFile> GeneratedFiles { get; } = [];

    public bool HasFiles => GeneratedFiles.Count > 0;

    public bool HasGeneratedFolder => GeneratedFolder is not null;

    private bool CanGenerate => Generate.IsIdle && HasFiles;

    /// <summary>Écrit les configurations dans un dossier, sans construction. Un nom de serveur est résolu.</summary>
    [RelayCommand(CanExecute = nameof(CanGenerate))]
    private async Task GenerateAsync()
    {
        if (PxeSettings.FromPreset(Session.Preset) is not { } settings || _dialogs.OpenFolder("Dossier des configurations PXE", GeneratedFolder) is not { } folder)
        {
            return;
        }

        var servers = Pxe.DhcpServers;
        IReadOnlyList<PxeFile> written = [];
        IReadOnlyList<string> notes = [];
        var (unresolved, complete) = (false, false);
        var programs = Wds.ProgramSteps(settings, WinPath.Combine(folder, DeploymentLayout.PxeProgramsFolder));
        var done = await Generate.RunAsync("Configurations PXE", async (progress, token) => await Task.Run(
            async () =>
            {
                if (!settings.IsResolved)
                {
                    var address = (await _network.ResolveAsync(settings.Server, token).ConfigureAwait(false)).FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork);
                    unresolved = address is null;
                    settings = address is null ? settings : settings with { Server = address.ToString() };
                }

                written = PxePlanner.Files(settings, servers);
                _files.CreateDirectory(folder);
                foreach (var file in written)
                {
                    var encoding = file.Name.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase) ? TextFileEncoding.Utf8Bom : TextFileEncoding.Utf8;
                    _files.WriteAllText(WinPath.Combine(folder, file.Name), file.Content, encoding);
                }

                complete = true;
                notes = await Wds.RunAsync(programs, progress, token).ConfigureAwait(false);
            },
            token));
        if (!complete)
        {
            return;
        }

        GeneratedFolder = folder;
        ShowFiles(written);
        if (!done)
        {
            // Configurations écrites, mais programmes iPXE incomplets : l'erreur reste affichée.
            return;
        }

        _log.Success($"PXE : {FinishText.Count(written.Count, "configuration")} dans {folder}");
        if (notes.Count > 0)
        {
            Generate.Fail("PXE", new FogError(notes[0], notes.Count > 1 ? string.Join(Environment.NewLine, notes.Skip(1)) : null));
        }

        if (unresolved)
        {
            Generate.Fail("PXE", new FogError(
                $"Nom introuvable : {settings.Server}.",
                $"Remplacez {PxeSettings.ServerPlaceholder} par l'adresse IP du serveur dans les fichiers, ou indiquez-la ici."));
        }
        else
        {
            Generate.Result = $"{FinishText.Count(written.Count, "fichier écrit", "fichiers écrits")} dans {folder}";
        }
    }

    [RelayCommand(CanExecute = nameof(HasGeneratedFolder))]
    private void OpenGeneratedFolder()
    {
        try
        {
            _shell.OpenFolder(GeneratedFolder!);
        }
        catch (InvalidOperationException ex)
        {
            Generate.Fail("PXE", FogErrors.Describe(ex));
        }
    }

    [RelayCommand]
    private void CopyFile()
    {
        if (SelectedFile is { } file)
        {
            _clipboard.SetText(file.Content);
        }
    }

    // ----- Diagnostic -----

    public FogOperation Probe { get; }

    public ObservableCollection<PxeCard> Cards { get; } = [];

    public ObservableCollection<PxeProbeClientViewModel> Clients { get; }

    public ObservableCollection<PxeCheck> Checks { get; } = [];

    public bool HasChecks => Checks.Count > 0;

    private bool CanProbe => Probe.IsIdle && Clients.Any(c => c.IsSelected);

    /// <summary>Joue le démarrage réseau de chaque type de poste ; rien n'est modifié sur le réseau.</summary>
    [RelayCommand(CanExecute = nameof(CanProbe))]
    private async Task ProbeAsync()
    {
        Checks.Clear();
        OnPropertyChanged(nameof(HasChecks));
        CopyChecksCommand.NotifyCanExecuteChanged();
        var options = PxeProbeOptions.FromPreset(Session.Preset.Deployment) with { Clients = Clients.Where(c => c.IsSelected).Select(c => c.Client).ToList() };
        var network = _cards.Open(SelectedCard);
        PxeReport? report = null;
        var done = await Probe.RunAsync("Diagnostic PXE", async (progress, token) =>
        {
            var relay = new FogRelay<PxeCheck>(check =>
            {
                progress.Report(new FogProgress(check.Subject));
                _dispatcher.Post(() => Add(check));
            });
            report = await Task.Run(() => new PxeProbe(options, network).RunAsync(relay, token), token);
        });
        if (done && report is not null)
        {
            _log.Info($"Diagnostic PXE : {(report.Succeeded ? "aucun problème" : FinishText.Count(report.Checks.Count(c => c.Status == PxeCheckStatus.Error), "problème"))}.");
        }
    }

    [RelayCommand(CanExecute = nameof(HasChecks))]
    private void CopyChecks() => _clipboard.SetText(string.Join(Environment.NewLine, Checks.Select(c =>
        $"{StatusText(c.Status)}\t{c.Subject}\t{c.Message}{(c.Remedy is null ? string.Empty : "\t" + c.Remedy)}")));

    /// <summary>Relit les cartes réseau de cet ordinateur.</summary>
    [RelayCommand]
    private void RefreshCards()
    {
        var selected = SelectedCard;
        Cards.Clear();
        foreach (var card in _cards.List())
        {
            Cards.Add(card);
        }

        SelectedCard = Cards.FirstOrDefault(c => c == selected);
    }

    // ----- Fichiers du serveur FOG -----

    public FogOperation ServerFiles { get; }

    public ObservableCollection<PxeServerFile> ServerBootFiles { get; } = [];

    private bool CanReadServerFiles => ServerFiles.IsIdle && Connection.IsConnected;

    /// <summary>Lit en TFTP les fichiers que FOG publie pour chaque type de poste.</summary>
    [RelayCommand(CanExecute = nameof(CanReadServerFiles))]
    private async Task ReadServerFilesAsync()
    {
        ServerBootFiles.Clear();
        await ServerFiles.RunAsync("Fichiers de FOG", async (progress, token) =>
        {
            var server = Connection.Require().Server.Host;
            foreach (var (label, file) in new[]
            {
                ("Secure Boot x64", PxeBootFiles.FogUefiX64),
                ("Secure Boot ARM64", PxeBootFiles.FogUefiArm64),
                ("Secure Boot, chaîne du serveur", "secureboot-local/snponly-shimx64.efi"),
                ("UEFI x64", "snponly.efi"),
                ("BIOS", PxeBootFiles.FogBios),
                ("Script iPXE", PxeBootFiles.FogIpxe),
            })
            {
                progress.Report(new FogProgress(file));
                var result = await Task.Run(() => _network.ReadTftpAsync(server, file, TransferTimeout, token), token);
                ServerBootFiles.Add(new PxeServerFile(
                    label,
                    file,
                    result.Succeeded,
                    result.Succeeded ? "Présent" : result.TimedOut ? "Sans réponse" : "Absent",
                    result.Succeeded ? FinishText.Count((int)Math.Ceiling(result.Size / 1024.0), "Ko", "Ko") : result.Error));
                if (result.TimedOut)
                {
                    // Un serveur TFTP muet le reste : inutile d'attendre chaque fichier.
                    throw new InvalidOperationException($"Le serveur TFTP de {server} ne répond pas.");
                }
            }
        });
    }

    // ----- Page -----

    public override Task OnActivatedAsync()
    {
        // L'adresse de FOG a pu changer sur l'autre page.
        OnPropertyChanged(nameof(ServerPlaceholder));
        Linux.RefreshPlaceholders();
        Refresh();
        if (Cards.Count == 0)
        {
            RefreshCards();
        }

        return Task.CompletedTask;
    }

    private void Reload()
    {
        foreach (var file in _bootFiles)
        {
            file.Reload();
        }

        Linux.Reload();
        Wds.Reload();
        if (!IsLinux && SelectedTab == LinuxTab)
        {
            SelectedTab = 0;
        }

        LoadClients();
        GeneratedFolder = null;
        Generate.Clear();
        Checks.Clear();
        OnPropertyChanged(string.Empty);
        CopyChecksCommand.NotifyCanExecuteChanged();
        Refresh();
    }

    private void OnConnectionChanged()
    {
        if (!Connection.IsConnected)
        {
            ServerBootFiles.Clear();
            ServerFiles.CancelCommand.Execute(null);
        }

        ReadServerFilesCommand.NotifyCanExecuteChanged();
    }

    private void Add(PxeCheck check)
    {
        Checks.Add(check);
        OnPropertyChanged(nameof(HasChecks));
        CopyChecksCommand.NotifyCanExecuteChanged();
    }

    private void LoadClients()
    {
        var offered = PxeProbeOptions.FromPreset(Session.Preset.Deployment).Clients;
        Clients.Clear();
        foreach (var client in (PxeProbeClient[])[PxeProbeClient.UefiX64, PxeProbeClient.Bios, PxeProbeClient.Ipxe, PxeProbeClient.UefiArm64, PxeProbeClient.UefiX86, PxeProbeClient.HttpX64])
        {
            Clients.Add(new PxeProbeClientViewModel(client, offered.Contains(client), () => ProbeCommand.NotifyCanExecuteChanged()));
        }

        ProbeCommand.NotifyCanExecuteChanged();
    }

    private bool Has(DhcpServerKinds kind) => Pxe.DhcpServers.HasFlag(kind);

    private void Set(DhcpServerKinds kind, bool value, string property) =>
        Change(Pxe.DhcpServers, value ? Pxe.DhcpServers | kind : Pxe.DhcpServers & ~kind, v => Pxe.DhcpServers = v, property);

    private void Change<T>(T current, T value, Action<T> write, params string[] properties)
    {
        if (!EqualityComparer<T>.Default.Equals(current, value))
        {
            write(value);
            Changed(properties);
        }
    }

    private void Changed(params string[] properties)
    {
        Session.MarkDirty();
        foreach (var property in properties)
        {
            OnPropertyChanged(property);
        }

        Refresh();
    }

    /// <summary>Problèmes et configurations d'après le preset.</summary>
    private void Refresh()
    {
        var all = _validator.Validate("deployment.pxe");
        Linux.Show(all.Where(i => IsUnder(i, "linux")));
        Wds.ShowIssues(all.Where(i => IsUnder(i, "wds")));
        Wds.RefreshFromPage();
        var issues = all.Where(i => !IsUnder(i, "linux") && !IsUnder(i, "wds")).ToList();

        static bool IsUnder(ValidationIssue issue, string section) => issue.Path?.StartsWith("deployment.pxe." + section, StringComparison.Ordinal) == true;

        if (!issues.SequenceEqual(Issues))
        {
            Issues.Clear();
            foreach (var issue in issues)
            {
                Issues.Add(issue);
            }
        }

        Generate.Result = null;
        ShowFiles(PxeSettings.FromPreset(Session.Preset) is { } settings ? PxePlanner.Files(settings, Pxe.DhcpServers) : []);
    }

    private void ShowFiles(IReadOnlyList<PxeFile> files)
    {
        if (!files.SequenceEqual(GeneratedFiles))
        {
            var selected = SelectedFile?.Name;
            GeneratedFiles.Clear();
            foreach (var file in files)
            {
                GeneratedFiles.Add(file);
            }

            SelectedFile = GeneratedFiles.FirstOrDefault(f => f.Name == selected) ?? GeneratedFiles.FirstOrDefault();
        }

        OnPropertyChanged(nameof(HasFiles));
        GenerateCommand.NotifyCanExecuteChanged();
    }

    private static string? Optional(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static string StatusText(PxeCheckStatus status) => status switch
    {
        PxeCheckStatus.Error => "Erreur",
        PxeCheckStatus.Warning => "Avertissement",
        _ => "OK",
    };
}
