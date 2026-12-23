using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Ntlike.App.Messages;
using Ntlike.App.Services;
using Ntlike.App.Services.Desktop;
using Ntlike.App.Services.Finish;
using Ntlike.App.Services.Registry;
using Ntlike.App.Services.Usb;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.Linux.Install;
using Ntlike.App.ViewModels.Linux.Rows;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Execution;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Output;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Media;
using Ntlike.Core.Planning;

namespace Ntlike.App.ViewModels.Linux;

/// <summary>Format d'un résultat, coché ou non.</summary>
public sealed class LinuxFormatCheck(string label, Func<bool> read, Action<bool> write) : ObservableObject
{
    public string Label { get; } = label;

    public bool IsChecked
    {
        get => read();
        set
        {
            if (read() != value)
            {
                write(value);
            }
        }
    }

    internal void Reload() => OnPropertyChanged(nameof(IsChecked));
}

/// <summary>ISO, disques, archives et contenu produits (<c>linux.output</c>).</summary>
public sealed partial class LinuxOutputViewModel : AdditionPageViewModel
{
    private readonly LinuxFieldSet _fields;
    private readonly BuildService _build;
    private readonly IDialogService _dialogs;
    private readonly IShellService _shell;
    private readonly IFileSystem _files;
    private readonly IFreeSpaceProbe _space;
    private readonly IMessenger _messenger;
    private readonly IUsbKeyDialog _usbKey;

    public LinuxOutputViewModel(
        AdditionServices services, IPlanInputs inputs, BuildService build, IDialogService dialogs, IShellService shell, IFileSystem files, IFreeSpaceProbe space, IMessenger messenger, IUsbKeyDialog? usbKey = null)
        : base(services.Session)
    {
        (_build, _dialogs, _shell, _files, _space, _messenger, _usbKey) = (build, dialogs, shell, files, space, messenger, usbKey ?? new NoUsbKeyDialog());
        _fields = new LinuxFieldSet(services, inputs, "linux", OnChanged);

        HasIso = _fields.Check("output.iso.enabled", "ISO", () => Output.Iso.Enabled, v => Output.Iso.Enabled = v);
        IsoPath = _fields.Output("output.iso.path", "Fichier", () => Output.Iso.Path, v => Output.Iso.Path = v, "Image ISO (*.iso)|*.iso", () => IsoOutputPath.DefaultFileName(Session.Preset.Name), Sample(".iso"));
        IsoLabel = _fields.Text("output.iso.label", "Étiquette", () => Output.Iso.Label, v => Output.Iso.Label = v, "Inchangée");
        CheckIso = _fields.Check("output.iso.check", "Contrôler l'ISO avant de la livrer", () => Output.Iso.Check, v => Output.Iso.Check = v);
        Compact = _fields.Check("output.compact", "Alléger les couches partagées", () => Output.Compact, v => Output.Compact = v, "Image plus petite, construction plus longue");
        Compression = Choice(
            "output.compression", "Compression", () => Output.Compression, v => Output.Compression = v,
            (LinuxCompression.Same, "Celle de l'image"), (LinuxCompression.Xz, "xz (la plus petite)"), (LinuxCompression.Zstd, "zstd"), (LinuxCompression.Gzip, "gzip"));

        HasDisk = _fields.Check("output.disk.enabled", "Disque prêt à démarrer", () => Disk.Enabled, v => Disk.Enabled = v);
        DiskFormats = Formats(
            () => Disk.Formats, () => Disk.Enabled = false, f => (Disk.Format, Disk.MoreFormats) = (f[0], f[1..]),
            (LinuxDiskFormat.Qcow2, "qcow2"), (LinuxDiskFormat.Vhdx, "VHDX"), (LinuxDiskFormat.Vhd, "VHD"), (LinuxDiskFormat.VhdFixed, "VHD fixe"), (LinuxDiskFormat.Vmdk, "VMDK"),
            (LinuxDiskFormat.Vdi, "VDI"), (LinuxDiskFormat.Raw, "Brut"));
        DiskPath = File(services, "output.disk.path", () => Disk.Path, v => Disk.Path = v, "Disque", () => LinuxOutputModule.ExtensionOf(Disk.Format), () => false);
        DiskSize = _fields.Number("output.disk.gigabytes", "Taille, en Go", () => Disk.Gigabytes, v => Disk.Gigabytes = v, 1, "Selon le contenu");
        DiskBoot = Choice(
            "output.disk.boot", "Démarrage", () => Disk.Boot, v => Disk.Boot = v, (LinuxDiskBoot.Both, "BIOS et UEFI"), (LinuxDiskBoot.Uefi, "UEFI"), (LinuxDiskBoot.Bios, "BIOS"));
        DiskPartitions = Choice(
            "output.disk.partitions", "Partitions", () => Disk.Partitions, v => Disk.Partitions = v, (LinuxDiskPartitions.Simple, "Simples"), (LinuxDiskPartitions.Install, "Celles de la page « Installation »"));
        DiskFileSystem = Choice("output.disk.fileSystem", "Système de fichiers", () => Disk.FileSystem, v => Disk.FileSystem = v, ("ext4", "ext4"), ("xfs", "xfs"), ("btrfs", "btrfs"));
        DiskSwap = _fields.Number("output.disk.swapMegabytes", "Partition d'échange, en Mo", () => Disk.SwapMegabytes is 0 ? null : Disk.SwapMegabytes, v => Disk.SwapMegabytes = v ?? 0, 0, "Aucune");
        DiskGrow = _fields.Check("output.disk.grow", "Suivre la taille du disque au démarrage", () => Disk.Grow, v => Disk.Grow = v);
        DiskRebuild = _fields.Check("output.disk.rebuild", "Refaire les partitions", () => Disk.Rebuild, v => Disk.Rebuild = v);
        Passphrase = _fields.Secret("image.passphrase", "Phrase de passe du disque ouvert", () => Session.Preset.Linux.Image.Passphrase, v => Session.Preset.Linux.Image.Passphrase = v);

        HasArchive = _fields.Check("output.archive.enabled", "Archive du système", () => Archive.Enabled, v => Archive.Enabled = v);
        ArchiveFormats = Formats(
            () => Archive.Formats, () => Archive.Enabled = false, f => (Archive.Format, Archive.MoreFormats) = (f[0], f[1..]),
            (LinuxArchiveFormat.TarGz, "tar.gz"), (LinuxArchiveFormat.TarXz, "tar.xz"), (LinuxArchiveFormat.TarZst, "tar.zst"), (LinuxArchiveFormat.Tar, "tar"), (LinuxArchiveFormat.Wsl, "WSL"),
            (LinuxArchiveFormat.SquashFs, "squashfs"), (LinuxArchiveFormat.Folder, "Dossier"));
        ArchivePath = File(
            services, "output.archive.path", () => Archive.Path, v => Archive.Path = v, "Archive", () => LinuxOutputModule.ExtensionOf(Archive.Format), () => Archive.Formats is [LinuxArchiveFormat.Folder]);
        WslName = _fields.Text("output.archive.wsl.name", "Nom de la distribution", () => Wsl.Name, v => Wsl.Name = v, "Celui de l'image");
        WslUser = _fields.Text("output.archive.wsl.user", "Compte ouvert", () => Wsl.User, v => Wsl.User = v, "Le premier du système");
        WslIcon = _fields.File("output.archive.wsl.icon", "Icône", () => Wsl.Icon, v => Wsl.Icon = v, "Icône (*.ico)|*.ico|" + AdditionServices.AllFiles, "Celle de l'image");
        WslSystemd = Choice("output.archive.wsl.systemd", "systemd", () => Wsl.Systemd, v => Wsl.Systemd = v, ((bool?)null, "Choix de l'image"), (true, "Oui"), (false, "Non"));
        WslAskAccount = _fields.Check("output.archive.wsl.askAccount", "Sans compte, en créer un au premier lancement", () => Wsl.AskAccount, v => Wsl.AskAccount = v);

        HasContent = _fields.Check("output.content.enabled", "Contenu de l'ISO", () => Content.Enabled, v => Content.Enabled = v);
        ContentFormat = Choice(
            "output.content.format", "Format", () => Content.Format, v => Content.Format = v,
            (LinuxContentFormat.Folder, "Dossier"), (LinuxContentFormat.TarGz, "tar.gz"), (LinuxContentFormat.TarZst, "tar.zst"), (LinuxContentFormat.Zip, "zip"));
        ContentPath = _fields.Output(
            "output.content.path", "Destination", () => Content.Path, v => Content.Path = v, "Archive (*.*)|*.*", () => Name("-contenu"), Sample("-contenu"), () => Content.Format == LinuxContentFormat.Folder);
        ContentSplit = _fields.Number("output.content.splitMegabytes", "Découper au-delà de, en Mo", () => Content.SplitMegabytes is 0 ? null : Content.SplitMegabytes, v => Content.SplitMegabytes = v ?? 0, 0, "Jamais");
        ContentNetwork = _fields.Check("output.content.networkOnly", "Seulement le démarrage par le réseau", () => Content.NetworkOnly, v => Content.NetworkOnly = v, "Noyau, initramfs et systèmes");

        Variants = _fields.Names("output.variants", new RowNames("Systèmes", () => Output.Variants, OnChanged) { Placeholder = "Tous" });
        Generalize = _fields.Check(
            "output.generalize", "Préparer comme un modèle", () => Output.Generalize, v => Output.Generalize = v, "Retire l'identifiant, les clés SSH, les baux, les journaux et les historiques");
        Load();
    }

    public override string Title => "Sortie";

    public override string Glyph => "\uEDE1";

    public override NavGroup Group => NavGroup.Finish;

    public override int Order => 30;

    public override PageSystems Systems => PageSystems.Linux;

    public RowCheck HasIso { get; }

    public TextFieldViewModel IsoPath { get; }

    public TextFieldViewModel IsoLabel { get; }

    public RowCheck CheckIso { get; }

    public RowCheck Compact { get; }

    public InstallChoice Compression { get; }

    public RowCheck HasDisk { get; }

    public IReadOnlyList<LinuxFormatCheck> DiskFormats { get; }

    public TextFieldViewModel DiskPath { get; }

    public TextFieldViewModel DiskSize { get; }

    public InstallChoice DiskBoot { get; }

    public InstallChoice DiskPartitions { get; }

    public InstallChoice DiskFileSystem { get; }

    public TextFieldViewModel DiskSwap { get; }

    public RowCheck DiskGrow { get; }

    public RowCheck DiskRebuild { get; }

    public RowSecret Passphrase { get; }

    public RowCheck HasArchive { get; }

    public IReadOnlyList<LinuxFormatCheck> ArchiveFormats { get; }

    public TextFieldViewModel ArchivePath { get; }

    public TextFieldViewModel WslName { get; }

    public TextFieldViewModel WslUser { get; }

    public TextFieldViewModel WslIcon { get; }

    public InstallChoice WslSystemd { get; }

    public RowCheck WslAskAccount { get; }

    public RowCheck HasContent { get; }

    public InstallChoice ContentFormat { get; }

    public TextFieldViewModel ContentPath { get; }

    public TextFieldViewModel ContentSplit { get; }

    public RowCheck ContentNetwork { get; }

    public RowNames Variants { get; }

    public RowCheck Generalize { get; }

    /// <summary>L'image ouverte est un disque.</summary>
    public bool IsDiskImage => Session.LinuxImage is { Kind: LinuxImageKind.Disk };

    /// <summary>Les partitions du disque sont à choisir : il n'est pas la copie de celui qui est ouvert.</summary>
    public bool IsNewDisk => !IsDiskImage || Disk.Rebuild;

    /// <summary>Les partitions simples laissent le système de fichiers et l'échange à cette page.</summary>
    public bool IsSimple => IsNewDisk && Disk.Partitions == LinuxDiskPartitions.Simple;

    /// <summary>Une ISO, ou son contenu, peut être produite : ni un disque ni un système seul n'en ont.</summary>
    public bool HasIsoSource => Session.LinuxImage is not { Kind: LinuxImageKind.Disk or LinuxImageKind.RootFileSystem };

    /// <summary>La compression se choisit avec l'ISO.</summary>
    private bool HasIsoCompression => HasIsoSource && Output.Iso.Enabled;

    /// <summary>La compression se choisit avec l'archive : la carte de l'ISO ne la montre pas, et un squashfs est fait, demandé ou refait à partir du sien.</summary>
    public bool HasArchiveCompression => !HasIsoCompression && (Archive.Enabled ? Archive.Formats.Contains(LinuxArchiveFormat.SquashFs)
        : !Disk.Enabled && Session.LinuxImage is { Kind: LinuxImageKind.RootFileSystem } image && image.Layers.FirstOrDefault()?.Format is not (LinuxLayerFormat.Archive or LinuxLayerFormat.Directory));

    public bool HasPassphrase => IsDiskImage || Session.Preset.Linux.Image.Passphrase is { IsEmpty: false };

    public bool IsWsl => Archive.Enabled && Archive.Formats.Contains(LinuxArchiveFormat.Wsl);

    /// <summary>Un disque ou une archive est fait : ses systèmes et sa préparation se choisissent.</summary>
    public bool HasSystems => Disk.Enabled || Archive.Enabled || Session.LinuxImage is { Kind: LinuxImageKind.Disk or LinuxImageKind.RootFileSystem } || Session.Preset.Deployment.Fog.Enabled;

    public string OutputDirectory => _build.Layout.OutputDirectory;

    public string? FreeSpaceText => _space.GetFreeBytes(_build.Layout.Root) is { } free ? $"{FinishText.Gigabytes(free)} libres" : null;

    internal override Task Inspection => Task.WhenAll(base.Inspection, _fields.Checking);

    protected override IReadOnlyList<AdditionListViewModel> Lists => [];

    private LinuxOutputOptions Output => Session.Preset.Linux.Output;

    private LinuxDiskOutput Disk => Output.Disk;

    private LinuxArchiveOutput Archive => Output.Archive;

    private LinuxWslOutput Wsl => Archive.Wsl;

    private LinuxContentOutput Content => Output.Content;

    public override async Task OnActivatedAsync()
    {
        await base.OnActivatedAsync();
        await Inspection;
    }

    public override void OnDeactivated()
    {
        base.OnDeactivated();
        _fields.Cancel();
    }

    protected override void Load()
    {
        base.Load();
        _fields.Load();
        Variants.Choices = Session.LinuxImage?.Variants.Select(v => new Choice<string>(v.Id, v.Name ?? v.Id, v.Id)).ToList() ?? [];
        Refresh();
        if (IsActive)
        {
            _ = _fields.CheckAsync(TimeSpan.Zero);
        }
    }

    protected override void OnChanged()
    {
        base.OnChanged();
        Refresh();
        _ = _fields.CheckAsync(EditDelay);
    }

    protected override void OnSessionChanged()
    {
        base.OnSessionChanged();
        if (IsActive)
        {
            Load();
        }
    }

    private InstallChoice Choice<T>(string property, string label, Func<T> read, Action<T> write, params (T Value, string Label)[] choices)
    {
        var choice = InstallChoice.Of(label, read, write, OnChanged, choices);
        _fields.Track(property, issue => choice.Issue = issue, choice.Reload);
        return choice;
    }

    /// <summary>Formats d'un résultat : le premier coché est <c>format</c>, les autres <c>moreFormats</c>. Sans aucun, le résultat n'est plus demandé.</summary>
    private List<LinuxFormatCheck> Formats<T>(Func<IReadOnlyList<T>> read, Action clear, Action<List<T>> write, params (T Value, string Label)[] choices) =>
        [.. choices.Select(choice => new LinuxFormatCheck(choice.Label, () => read().Contains(choice.Value), isChecked =>
        {
            var formats = read().Where(f => !Equals(f, choice.Value)).ToList();
            if (isChecked)
            {
                formats.Add(choice.Value);
            }

            if (formats.Count > 0)
            {
                write(formats);
            }
            else
            {
                clear();
            }

            OnChanged();
        }))];

    /// <summary>Fichier produit, dont « Parcourir… » propose le nom et l'extension du premier format.</summary>
    private TextFieldViewModel File(AdditionServices services, string property, Func<string?> read, Action<string?> write, string kind, Func<string> extension, Func<bool> isFolder)
    {
        TextFieldViewModel? field = null;
        field = _fields.Track(property, new TextFieldViewModel("Fichier", read, TextFieldViewModel.Free(text => write(PresetPathResolver.Clean(text))), OnChanged)
        {
            Placeholder = Sample(string.Empty),
            ActionText = "Parcourir…",
            ActionCommand = new RelayCommand(() =>
            {
                if (isFolder())
                {
                    field!.Text = services.OpenFolder("Fichier") ?? field.Text;
                }
                else if (_dialogs.SaveFile("Fichier", $"{kind} (*{extension()})|*{extension()}", Name(extension()), services.Paths.PresetDirectory) is { Length: > 0 } file)
                {
                    field!.Text = services.Paths.ToPortablePath(file);
                }
            }),
        });
        return field;
    }

    private string Name(string suffix) => Path.ChangeExtension(IsoOutputPath.DefaultFileName(Session.Preset.Name), null) + suffix;

    private static string Sample(string suffix) => @"{output}\image" + suffix;

    private void Refresh()
    {
        foreach (var format in DiskFormats.Concat(ArchiveFormats))
        {
            format.Reload();
        }

        HasDisk.Reload();
        HasArchive.Reload();
        foreach (var name in new[]
        {
            nameof(IsDiskImage), nameof(IsNewDisk), nameof(IsSimple), nameof(HasPassphrase), nameof(HasIsoSource), nameof(IsWsl), nameof(HasArchiveCompression), nameof(HasSystems), nameof(OutputDirectory), nameof(FreeSpaceText),
        })
        {
            OnPropertyChanged(name);
        }
    }

    [RelayCommand]
    private void OpenOutputDirectory()
    {
        try
        {
            _files.CreateDirectory(OutputDirectory);
            _shell.OpenFolder(OutputDirectory);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            _dialogs.ShowError("Dossier de sortie", ex.Message);
        }
    }

    [RelayCommand]
    private void ChangeOutputDirectory() => _messenger.Send(new NavigateToPageNamedRequest("WorkspaceViewModel"));

    /// <summary>Clé USB à partir de l'ISO construite ou d'une autre.</summary>
    [RelayCommand]
    private void CreateUsbKey()
    {
        var context = _build.CreateContext() ?? _build.CreateContext(new BuildRequest { SourcePath = _build.Layout.MediaDirectory, WorkspaceRoot = _build.Layout.Root });
        var source = LinuxRootOutputs.KeySources(new LinuxPlanContext(context, Session.LinuxImage ?? new LinuxImageInfo { Kind = LinuxImageKind.Casper })).FirstOrDefault(_files.FileExists);
        _usbKey.Show(source, source is null ? null : Output.Iso.Label ?? Session.LinuxImage?.Label);
    }
}
