using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services.Desktop;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;

namespace Ntlike.App.ViewModels.Pages;

/// <summary>Réseau et sécurité : cartes, proxy, lecteurs réseau, certificats, Wi-Fi, pare-feu, hosts, variables, imprimantes et stratégies de groupe.</summary>
public sealed partial class NetworkViewModel : AdditionPageViewModel
{
    private const long MaxTextSize = 4 * 1024 * 1024;

    private readonly AdditionServices _services;

    [ObservableProperty]
    private int _selectedTab;

    public NetworkViewModel(AdditionServices services, ILocalNetwork computer)
        : base(services.Session)
    {
        _services = services;
        Adapters = new AdditionListViewModel(
            "Cartes", "Adresse automatique", AdditionSource.Of(() => Additions.NetworkAdapters, i => new NetworkAdapterViewModel(i, services)), () => OnChanged(Adapters!))
        {
            NameHeader = "Carte",
            KindHeader = "Adresse",
            ExtraHeader = "Postes",
            Actions =
            [
                new("Ajouter", new RelayCommand(() => Adapters!.Add([new NetworkAdapterAddition()]))),
                new("Cet ordinateur", new RelayCommand(() => AddFromComputer(Adapters!, computer.ReadCards(), "Aucune carte connectée sur cet ordinateur."))),
                new("Importer…", ImportAdaptersCommand, "Fichier .csv, une ligne par poste : poste ou mac ; adresse ; masque ; passerelle ; dns"),
            ],
            AddPaths = paths => ImportingAdapters = ImportAdaptersAsync(paths),
            Templates = NetworkAdapterViewModel.Templates,
            TemplatesText = "Modèles",
        };
        Proxy = new ProxyViewModel(services, computer);
        Attach(Proxy);
        Drives = new AdditionListViewModel(
            "Lecteurs", "Aucun lecteur réseau", AdditionSource.Of(() => Additions.NetworkDrives, i => new NetworkDriveViewModel(i, services)), () => OnChanged(Drives!))
        {
            NameHeader = "Lettre",
            KindHeader = "Dossier",
            ExtraHeader = "Compte",
            Actions =
            [
                new("Ajouter", new RelayCommand(() => Drives!.Add([new NetworkDriveAddition()]))),
                new("Cet ordinateur", new RelayCommand(() => AddFromComputer(Drives!, computer.ReadDrives(), "Aucun lecteur réseau sur cet ordinateur."))),
            ],
            Templates = NetworkDriveViewModel.Templates,
            TemplatesText = "Modèles",
        };
        Certificates = new AdditionListViewModel(
            "Certificats", "Aucun certificat", AdditionSource.Of(() => Additions.Certificates, i => new CertificateViewModel(i, services)), OnChanged)
        {
            KindHeader = "Magasin",
            ExtraHeader = "Expire",
            Actions = [new("Ajouter", new RelayCommand(() => Certificates!.Add([new CertificateAddition()]))), new("Fichiers…", AddCertificatesCommand)],
            AddPaths = paths => AddingCertificates = AddCertificateFilesAsync(Portable(paths)),
        };
        Wifi = new AdditionListViewModel(
            "Wi-Fi", "Aucun réseau Wi-Fi", AdditionSource.Of(() => Additions.WifiProfiles, i => new WifiProfileViewModel(i, services)), OnChanged)
        {
            NameHeader = "Réseau",
            KindHeader = "Sécurité",
            Actions = [new("Ajouter", new RelayCommand(() => Wifi!.Add([new WifiProfileAddition()]))), new("Fichiers XML…", AddWifiFilesCommand, "Profils de « netsh wlan export profile key=clear »")],
            AddPaths = AddWifiProfiles,
        };
        Firewall = new AdditionListViewModel(
            "Pare-feu", "Aucune règle", AdditionSource.Of(() => Additions.FirewallRules, i => new FirewallRuleViewModel(i, services)), OnChanged)
        {
            KindHeader = "Règle",
            ExtraHeader = "Protocole",
            Actions = [new("Ajouter", new RelayCommand(() => Firewall!.Add([new FirewallRuleAddition()])))],
            Templates = FirewallRuleViewModel.Templates,
            TemplatesText = "Règle courante…",
        };
        Hosts = new AdditionListViewModel(
            "Hosts", "Aucune ligne", AdditionSource.Of(() => Additions.Hosts, i => new HostsEntryViewModel(i, services)), OnChanged)
        {
            NameHeader = "Adresse",
            KindHeader = "Noms",
            Actions = [new("Ajouter", new RelayCommand(() => Hosts!.Add([new HostsEntry()]))), new("Importer…", ImportHostsCommand, "Fichier hosts")],
            AddPaths = paths => ImportingHosts = ImportHostsAsync(paths),
        };
        Variables = new AdditionListViewModel(
            "Variables", "Aucune variable", AdditionSource.Of(() => Additions.EnvironmentVariables, i => new EnvironmentVariableViewModel(i, services)), OnChanged)
        {
            KindHeader = "Action",
            ExtraHeader = "Valeur",
            Actions = [new("Ajouter", new RelayCommand(() => Variables!.Add([new EnvironmentVariableAddition()])))],
        };
        Printers = new AdditionListViewModel(
            "Imprimantes", "Aucune imprimante", AdditionSource.Of(() => Additions.Printers, i => new PrinterViewModel(i, services)), OnChanged)
        {
            KindHeader = "Adresse",
            ExtraHeader = "Pilote",
            Actions = [new("Ajouter", new RelayCommand(() => Printers!.Add([new PrinterAddition()]))), new("Pilote…", AddPrinterDriverCommand, "Imprimante d'après son fichier .inf")],
            AddPaths = paths => Printers!.Add(Portable(paths).Select(p => new PrinterAddition { DriverInf = p })),
        };
        Policies = new AdditionListViewModel(
            "Stratégies", "Aucune stratégie", AdditionSource.Of(() => Additions.Policies, i => new GroupPolicyViewModel(i, services)), OnChanged)
        {
            KindHeader = "Partie",
            ExtraHeader = "Contenu",
            Actions = [new("Ajouter", new RelayCommand(() => Policies!.Add([new GroupPolicyAddition()]))), new("Fichiers .pol…", AddPolicyFilesCommand), new("Dossier…", AddPolicyFolderCommand, "Sauvegarde de GPO ou dossier GroupPolicy")],
            AddPaths = AddPolicies,
        };
        Lists = [Adapters, Drives, Certificates, Wifi, Firewall, Hosts, Variables, Printers, Policies];
        Load();
    }

    public override string Title => "Réseau et sécurité";

    public override string Glyph => "\uE774";

    public override NavGroup Group => NavGroup.Configure;

    public override int Order => 60;

    public AdditionListViewModel Adapters { get; }

    public ProxyViewModel Proxy { get; }

    public AdditionListViewModel Drives { get; }

    public AdditionListViewModel Certificates { get; }

    public AdditionListViewModel Wifi { get; }

    public AdditionListViewModel Firewall { get; }

    public AdditionListViewModel Hosts { get; }

    public AdditionListViewModel Variables { get; }

    public AdditionListViewModel Printers { get; }

    public AdditionListViewModel Policies { get; }

    /// <summary>Fin de l'ajout de certificats déposés.</summary>
    internal Task AddingCertificates { get; private set; } = Task.CompletedTask;

    /// <summary>Fin de l'import d'un tableau de cartes déposé.</summary>
    internal Task ImportingAdapters { get; private set; } = Task.CompletedTask;

    /// <summary>Fin de l'import d'un fichier hosts déposé.</summary>
    internal Task ImportingHosts { get; private set; } = Task.CompletedTask;

    protected override IReadOnlyList<AdditionListViewModel> Lists { get; }

    protected override IReadOnlyList<InspectedViewModel> Singles => [Proxy];

    protected override void Load()
    {
        base.Load();
        Proxy.Load();
    }

    private AdditionOptions Additions => Session.Preset.Additions;

    /// <summary>Ajoute les réglages de l'ordinateur qui exécute NTLike.</summary>
    private void AddFromComputer(AdditionListViewModel list, IReadOnlyList<object> found, string nothing)
    {
        if (found.Count == 0)
        {
            _services.Dialogs.ShowError(Title, nothing);
            return;
        }

        list.Add(found);
    }

    private IReadOnlyList<string> Portable(IReadOnlyList<string> paths) => paths.Select(_services.Paths.ToPortablePath).ToList();

    [RelayCommand]
    private Task AddCertificates() => AddCertificateFilesAsync(_services.OpenFiles("Certificats", CertificateViewModel.Filter));

    /// <summary>Ajoute des certificats, puis leur propose le magasin qui convient à leur contenu.</summary>
    private async Task AddCertificateFilesAsync(IReadOnlyList<string> files)
    {
        var rows = Certificates.Add(files.Select(f => new CertificateAddition
        {
            Path = f,
            Store = CertificateFacts.IsPfx(f) ? CertificateStoreKind.Personal : CertificateStoreKind.Root,
        })).Cast<CertificateViewModel>().ToList();
        foreach (var row in rows)
        {
            await row.Inspection;

            // Magasin déjà choisi à la main entre-temps, ou fichier illisible : rien à proposer.
            if (row is { HasCertificates: true, Store: CertificateStoreKind.Root })
            {
                row.Store = CertificateFacts.SuggestStore(row.File.Text, row.Certificates);
            }
        }
    }

    [RelayCommand]
    private void AddWifiFiles() => Wifi.Add(_services.OpenFiles("Profils Wi-Fi", WifiProfileViewModel.Filter).Select(f => new WifiProfileAddition { ProfileFile = f }));

    private void AddWifiProfiles(IReadOnlyList<string> paths) => Wifi.Add(Portable(paths).Select(p => new WifiProfileAddition { ProfileFile = p }));

    [RelayCommand]
    private async Task ImportAdapters()
    {
        if (_services.Dialogs.OpenFile("Tableau des cartes", "Tableaux (*.csv;*.txt)|*.csv;*.txt|" + AdditionServices.AllFiles, _services.Paths.PresetDirectory) is { } file)
        {
            await ImportAdaptersAsync([file]);
        }
    }

    private Task ImportAdaptersAsync(IReadOnlyList<string> files) =>
        ImportAsync(files, Adapters, NetworkTable.Parse, "Première ligne attendue : poste ou mac, adresse, masque, passerelle, dns.");

    [RelayCommand]
    private async Task ImportHosts()
    {
        if (_services.Dialogs.OpenFile("Fichier hosts", AdditionServices.AllFiles, _services.Paths.PresetDirectory) is { } file)
        {
            await ImportHostsAsync([file]);
        }
    }

    private Task ImportHostsAsync(IReadOnlyList<string> files) =>
        ImportAsync(files, Hosts, HostsText.Parse, "Aucune ligne « adresse nom » dans ce fichier.");

    /// <summary>Ajoute à une liste les lignes de fichiers texte.</summary>
    private async Task ImportAsync(IReadOnlyList<string> files, AdditionListViewModel list, Func<string, IReadOnlyList<object>> parse, string nothing)
    {
        foreach (var file in files)
        {
            var content = await _services.Inspector.ReadAsync(file, MaxTextSize, CancellationToken.None);
            var entries = content is null ? [] : parse(PlanInputText.Decode(content));
            if (entries.Count == 0)
            {
                _services.Dialogs.ShowError(Title, content is null ? "Lecture impossible." : nothing);
                continue;
            }

            list.Add(entries);
        }
    }

    [RelayCommand]
    private void AddPrinterDriver()
    {
        if (_services.OpenFile("Pilote d'imprimante", PrinterViewModel.Filter) is { } file)
        {
            Printers.Add([new PrinterAddition { DriverInf = file }]);
        }
    }

    [RelayCommand]
    private void AddPolicyFiles() => Policies.Add(_services.OpenFiles("Stratégies", GroupPolicyViewModel.Filter).Select(CreatePolicy));

    [RelayCommand]
    private void AddPolicyFolder()
    {
        if (_services.OpenFolder("Dossier GroupPolicy ou sauvegarde de GPO") is { } folder)
        {
            Policies.Add([CreatePolicy(folder)]);
        }
    }

    private void AddPolicies(IReadOnlyList<string> paths) => Policies.Add(Portable(paths).Select(CreatePolicy));

    /// <summary>Un fichier rangé dans un dossier <c>User</c> concerne l'utilisateur.</summary>
    private static GroupPolicyAddition CreatePolicy(string path) => new()
    {
        Path = path,
        Scope = path.EndsWith(@"\User\Registry.pol", StringComparison.OrdinalIgnoreCase) ? GroupPolicyScope.User : GroupPolicyScope.Computer,
    };
}
