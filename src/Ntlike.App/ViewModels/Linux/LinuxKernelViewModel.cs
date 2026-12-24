using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Desktop;
using Ntlike.App.Services.Linux;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.Linux.Files;
using Ntlike.App.ViewModels.Linux.Rows;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Kernel;
using Ntlike.Core.Linux.Scripts;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.App.ViewModels.Linux;

/// <summary>Noyau de l'image, avec sa case « Retirer ».</summary>
public sealed class LinuxKernelRow(LinuxKernelViewModel page, string version) : ObservableObject
{
    public string Version { get; } = version;

    public bool IsRemoved
    {
        get => page.IsRemoved(Version);
        set => page.SetRemoved(Version, value);
    }

    internal void Refresh() => OnPropertyChanged(nameof(IsRemoved));
}

/// <summary>Noyaux, modules, pilotes et microprogrammes (<c>linux.kernel</c>).</summary>
public sealed partial class LinuxKernelViewModel : LinuxSectionViewModel<LinuxKernelInventory>
{
    private const string PackageFilter = "Paquets (*.deb;*.rpm;*.pkg.tar.*)|*.deb;*.rpm;*.pkg.tar.*|" + AdditionServices.AllFiles;
    private const string DriverFilter = "Pilotes (*.deb;*.rpm;*.ko;*.tar.*;*.tgz;*.zip)|*.deb;*.rpm;*.ko;*.ko.*;*.pkg.tar.*;*.tar.*;*.tgz;*.zip|" + AdditionServices.AllFiles;

    private IReadOnlyList<Choice<string>> _modules = [];

    /// <summary>Noyaux de l'image ouverte.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasKernels))]
    private IReadOnlyList<LinuxKernelRow> _kernels = [];

    public LinuxKernelViewModel(AdditionServices services, LinuxContents contents, IPlanInputs inputs, ActivityLog log)
        : base(services, contents, inputs, log, "linux.kernel")
    {
        Install = Fields.Names("install", new RowNames("Noyaux à ajouter", () => Kernel.Install, OnChanged)
        {
            Placeholder = "linux-image-generic-hwe-24.04",
            Actions = [Fields.BrowseFiles("Noyaux à ajouter", PackageFilter, () => Install!)],
        }, LinuxKernelModule.IsFile);
        Remove = Fields.Names("remove", new RowNames("Noyaux à retirer", () => Kernel.Remove, OnChanged) { Placeholder = "*-generic" });
        Headers = Fields.Check("headers", "En-têtes de chaque noyau", () => Kernel.Headers, v => Kernel.Headers = v, "Pour construire des modules sur le poste");
        Firmware = Fields.Names("firmware", new RowNames("Fichiers ou dossiers", () => Kernel.Firmware, OnChanged)
        {
            Placeholder = @"{preset}\firmware",
            Actions = [Fields.BrowseFiles("Microprogrammes", AdditionServices.AllFiles, () => Firmware!), Fields.BrowseFolder("Dossier de microprogrammes", () => Firmware!)],
        }, f => f.Length > 0);
        LoadModules = Fields.Names("loadModules", Modules("Chargés au démarrage", () => Kernel.LoadModules));
        InitramfsModules = Fields.Names("initramfsModules", Modules("Chargés dès l'initramfs", () => Kernel.InitramfsModules));
        BlockModules = Fields.Names("blockModules", Modules("Jamais chargés", () => Kernel.BlockModules));
        Parameters = Fields.Names("parameters", new RowNames("À ajouter", () => Kernel.Parameters, OnChanged)
        {
            Placeholder = "console=ttyS0,115200",
            Split = SplitParameters,
            Choices = CommonParameters,
        });
        RemoveParameters = Fields.Names("removeParameters", new RowNames("À retirer", () => Kernel.RemoveParameters, OnChanged) { Placeholder = "splash", Split = SplitParameters });
        RecommendedDrivers = Fields.Check(
            "recommendedDrivers", "Pilotes recommandés pour chaque poste", () => Kernel.RecommendedDrivers, v => Kernel.RecommendedDrivers = v, "Installés au premier démarrage ; Ubuntu et ses dérivées");
        KeyFile = Fields.File("signing.keyFile", "Clé privée", () => Kernel.Signing.KeyFile, v => Kernel.Signing.KeyFile = v, "Clés (*.key;*.pem;*.priv)|*.key;*.pem;*.priv|" + AdditionServices.AllFiles, @"{preset}\MOK.priv");
        CertificateFile = Fields.File(
            "signing.certificateFile", "Certificat", () => Kernel.Signing.CertificateFile, v => Kernel.Signing.CertificateFile = v, "Certificats (*.der;*.cer;*.crt;*.pem)|*.der;*.cer;*.crt;*.pem|" + AdditionServices.AllFiles, @"{preset}\MOK.der");
        EnrollmentPassword = Fields.Secret(
            "signing.enrollmentPassword", "Mot de passe d'inscription sur le poste", () => Kernel.Signing.EnrollmentPassword, v => Kernel.Signing.EnrollmentPassword = v);
        Drivers = new AdditionListViewModel("Pilotes", "Aucun pilote", DriverSource.For(services), OnChanged)
        {
            CanDisable = false,
            ExtraHeader = "Initramfs",
            Actions = [new("Fichiers…", new RelayCommand(AddDriverFiles)), new("Dossier…", new RelayCommand(AddDriverFolder)), new("Paquet", new RelayCommand(() => Drivers!.Add([new LinuxDriver()])))],
            AddPaths = paths => Drivers!.Add(paths.Select(p => new LinuxDriver { Path = services.Paths.ToPortablePath(p) })),
        };
        Options = new AdditionListViewModel("Options", "Aucune option", OptionSource.For(services), OnChanged)
        {
            CanDisable = false,
            NameHeader = "Module",
            KindHeader = "Options",
            Actions = [new("Ajouter", new RelayCommand(() => Options!.Add([new LinuxModuleOption()])))],
        };
        Lists = [Drivers, Options];
        Load();
    }

    public override string Title => "Noyau et pilotes";

    public override string Glyph => "\uE950";

    public override NavGroup Group => NavGroup.Integrate;

    public override int Order => 20;

    public override PageSystems Systems => PageSystems.Linux;

    public bool HasKernels => Kernels.Count > 0;

    public RowNames Install { get; }

    public RowNames Remove { get; }

    public RowCheck Headers { get; }

    public AdditionListViewModel Drivers { get; }

    public RowCheck RecommendedDrivers { get; }

    public RowNames Firmware { get; }

    public RowNames LoadModules { get; }

    public RowNames InitramfsModules { get; }

    public RowNames BlockModules { get; }

    public AdditionListViewModel Options { get; }

    public RowNames Parameters { get; }

    public RowNames RemoveParameters { get; }

    public TextFieldViewModel KeyFile { get; }

    public TextFieldViewModel CertificateFile { get; }

    public RowSecret EnrollmentPassword { get; }

    protected override IReadOnlyList<AdditionListViewModel> Lists { get; }

    private LinuxKernelOptions Kernel => Session.Preset.Linux.Kernel;

    private static IReadOnlyList<Choice<string>> CommonParameters { get; } =
    [
        new("console=ttyS0,115200", "console=ttyS0,115200", "Console série"),
        new("nomodeset", "nomodeset", "Affichage de base, sans pilote graphique"),
        new("pcie_aspm=off", "pcie_aspm=off", "Sans économie d'énergie PCI Express"),
        new("intel_iommu=on", "intel_iommu=on", "IOMMU Intel"),
        new("iommu=pt", "iommu=pt", "IOMMU réservé aux machines virtuelles"),
        new("mitigations=off", "mitigations=off", "Sans protections contre Spectre et Meltdown"),
        new("ipv6.disable=1", "ipv6.disable=1", "Sans IPv6"),
        new("net.ifnames=0", "net.ifnames=0", "Cartes réseau nommées eth0, eth1…"),
        new("systemd.unit=multi-user.target", "systemd.unit=multi-user.target", "Sans bureau"),
        new("fsck.mode=force", "fsck.mode=force", "Disques vérifiés à chaque démarrage"),
    ];

    private static RowSource<LinuxDriver> DriverSource { get; } = new(
        "kernel.drivers", l => l.Kernel.Drivers, d => d.Path.Length > 0 ? LinuxFileText.HostName(d.Path) : d.Package, d => d.Path.Length > 0 ? "Fichier" : "Paquet", d => d.InInitramfs ? "Oui" : string.Empty,
        (row, driver) =>
        {
            TextFieldViewModel? package = null;
            row.HostFile(
                "path", "Fichier de l'ordinateur", () => driver.Path,
                v =>
                {
                    driver.Path = v ?? string.Empty;
                    package!.IsVisible = IsPackageShown(driver);
                },
                DriverFilter, folders: true, placeholder: @"{preset}\r8125-9.014.01.tar.bz2");
            package = row.Text("package", "Paquet des dépôts", () => driver.Package, v => driver.Package = v, "nvidia-driver-580");
            package.IsVisible = IsPackageShown(driver);
            row.Check("Chargé dès l'initramfs", () => driver.InInitramfs, v => driver.InInitramfs = v, "Contrôleur de disque, carte réseau d'un démarrage PXE");
        });

    /// <summary>Sans effet à côté d'un fichier, un paquet du preset reste visible.</summary>
    private static bool IsPackageShown(LinuxDriver driver) => driver.Path.Length == 0 || !string.IsNullOrEmpty(driver.Package);

    private RowSource<LinuxModuleOption> OptionSource => new(
        "kernel.moduleOptions", l => l.Kernel.ModuleOptions, o => o.Module, o => o.Options, null,
        (row, option) =>
        {
            row.Suggest("module", "Module", () => option.Module, v => option.Module = v ?? string.Empty, "iwlwifi").Choices = _modules;
            row.Text("options", "Options", () => option.Options, v => option.Options = v ?? string.Empty, "power_save=0");
        });

    /// <summary>Vrai si une ligne de la liste retire ce noyau.</summary>
    internal bool IsRemoved(string version) => Kernel.Remove.Exists(p => Matches(p, version));

    /// <summary>Retire un noyau, ou le garde : un motif qui le désignait est remplacé par les autres versions qu'il désignait.</summary>
    internal void SetRemoved(string version, bool removed)
    {
        if (IsRemoved(version) == removed)
        {
            return;
        }

        if (removed)
        {
            Remove.Add([version]);
            return;
        }

        var others = Kernels.Select(k => k.Version).Where(v => v != version && IsRemoved(v)).ToList();
        Kernel.Remove.RemoveAll(p => Matches(p, version));
        Kernel.Remove.AddRange(others.Where(v => !IsRemoved(v)));
        Remove.Load();
        OnChanged();
    }

    protected override void Load()
    {
        base.Load();
        RefreshKernels();
    }

    protected override void OnChanged()
    {
        base.OnChanged();
        RefreshKernels();
    }

    private protected override LinuxKernelInventory Read(ILinuxRoot root, CancellationToken cancellationToken) => LinuxKernelInventory.Read(root, cancellationToken);

    private protected override void Show(LinuxKernelInventory? inventory)
    {
        _modules = Values(inventory?.Modules);
        Kernels = (inventory?.Versions ?? []).Select(v => new LinuxKernelRow(this, v)).ToList();
        Remove.Choices = Values(inventory?.Versions);
        RemoveParameters.Choices = Values(inventory?.Parameters);
        foreach (var names in new[] { LoadModules, InitramfsModules, BlockModules })
        {
            names.Choices = _modules;
        }

        Suggest(Options, 0, _modules);
    }

    private static IReadOnlyList<Choice<string>> Values(IReadOnlyList<string>? values) => (values ?? []).Select(v => new Choice<string>(v, v)).ToList();

    private static IEnumerable<string> SplitParameters(string text) => LinuxArguments.Split(text) ?? [text];

    /// <summary>Une version, ou un paquet qui la porte (<c>linux-image-6.17.0-8-generic</c>).</summary>
    private static bool Matches(string pattern, string version) =>
        Wildcard.IsMatch(version, pattern) || Wildcard.IsMatch("linux-image-" + version, pattern);

    private RowNames Modules(string label, Func<List<string>> list) => new(label, list, OnChanged)
    {
        Placeholder = "nvme",
        Split = text => text.Split([' ', ',', ';', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries),
    };

    private void RefreshKernels()
    {
        foreach (var kernel in Kernels)
        {
            kernel.Refresh();
        }
    }

    private void AddDriverFiles() => Drivers.Add(Services.OpenFiles("Pilotes à ajouter", DriverFilter).Select(f => new LinuxDriver { Path = f }));

    private void AddDriverFolder()
    {
        if (Services.OpenFolder("Dossier de sources du pilote") is { } folder)
        {
            Drivers.Add([new LinuxDriver { Path = folder }]);
        }
    }
}
