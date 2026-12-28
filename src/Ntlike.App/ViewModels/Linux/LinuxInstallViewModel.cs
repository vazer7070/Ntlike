using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Desktop;
using Ntlike.App.Services.Linux;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.Linux.Install;
using Ntlike.App.ViewModels.Linux.Rows;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Install;
using Ntlike.Core.Planning;

namespace Ntlike.App.ViewModels.Linux;

/// <summary>Installation sans question (<c>linux.install</c>).</summary>
public sealed partial class LinuxInstallViewModel : AdditionPageViewModel
{
    private const string AnswerFilter = "Réponses (*.yaml;*.yml;*.cfg;*.ks;*.json;*.xml)|*.yaml;*.yml;*.cfg;*.ks;*.json;*.xml|" + AdditionServices.AllFiles;

    /// <summary>Rang de l'onglet « Aperçu ».</summary>
    private const int PreviewTab = 4;

    private readonly LinuxFieldSet _fields;

    [ObservableProperty]
    private int _selectedTab;

    /// <summary>Disques après l'installation.</summary>
    [ObservableProperty]
    private IReadOnlyList<LinuxDiskBarViewModel> _disks = [];

    public LinuxInstallViewModel(AdditionServices services, IPlanInputs inputs, LinuxAnswerPreviewViewModel preview)
        : base(services.Session)
    {
        Preview = preview;
        _fields = new LinuxFieldSet(services, inputs, "linux.install", OnChanged) { Checked = issues => Partitions!.Show(issues, "partitions") };

        IsEnabled = _fields.Check("enabled", "Joindre les réponses au support", () => Model.Enabled, v => Model.Enabled = v);
        Unattended = _fields.Check("unattended", "Sans confirmation", () => Model.Unattended, v => Model.Unattended = v, "Le disque est effacé dès le démarrage");
        KeepManual = _fields.Check("keepManual", "Garder l'installation manuelle", () => Model.KeepManual, v => Model.KeepManual = v, "Reste dans le menu de démarrage");

        Variant = _fields.Suggest("variant", "Variante", () => Model.Variant, v => Model.Variant = v, "Celle de l'image");
        End = Choose("end", "À la fin", () => Model.End, v => Model.End = v, (LinuxInstallEnd.Restart, "Redémarrer"), (LinuxInstallEnd.ShutDown, "Éteindre"), (LinuxInstallEnd.Wait, "Attendre une touche"));
        Updates = Choose("updates", "Mises à jour pendant l'installation", () => Model.Updates, v => Model.Updates = v, (null, "Choix de l'installeur"), (true, "Installées"), (false, "Aucune"));
        Offline = Choose("offline", "Paquets du réseau", () => Model.Offline, v => Model.Offline = v, (null, "Selon l'image"), (false, "Pris sur un miroir"), (true, "Aucun"));
        Mirror = _fields.Text("mirror", "Miroir", () => Model.Mirror, v => Model.Mirror = v, "http://miroir.contoso.com/ubuntu", "Vide : celui de la page Dépôts");
        Proxy = _fields.Text("proxy", "Proxy", () => Model.Proxy, v => Model.Proxy = v, "http://proxy.contoso.com:3128", "Vide : celui de la page Réseau et sécurité");
        ThirdParty = _fields.Check("thirdParty", "Pilotes propriétaires et codecs", () => Model.ThirdParty, v => Model.ThirdParty = v);
        Oem = _fields.Check("oem", "Compte créé au premier démarrage", () => Model.Oem, v => Model.Oem = v, "Par l'utilisateur du poste");
        Questions = _fields.Names("questions", new RowNames("Écrans gardés", () => Model.Questions, OnChanged) { Placeholder = "network", Split = LinuxText.Words, Choices = Screens });

        Layout = Choose(
            "layout", "Partitionnement", () => Model.Layout, v => Model.Layout = v,
            (LinuxDiskLayout.WholeDisk, "Tout le disque"), (LinuxDiskLayout.Lvm, "Tout le disque, avec LVM"), (LinuxDiskLayout.Custom, "Partitions choisies"), (LinuxDiskLayout.Ask, "Demander"));
        Disk = _fields.Suggest("disk", "Disque", () => Model.Disk, v => Model.Disk = v ?? "largest", "largest", "Règle, chemin, modèle ou numéro de série avec *");
        Disk.Choices = DiskRules;
        MoreDisks = _fields.Names("moreDisks", new RowNames("Autres disques", () => Model.MoreDisks, OnChanged) { Placeholder = "/dev/sdb", CanMove = true, Choices = DiskRules });
        Raid = Choose(
            "raid", "RAID", () => Model.Raid, v => Model.Raid = v,
            (LinuxRaid.None, "Aucun"), (LinuxRaid.Raid0, "RAID 0"), (LinuxRaid.Raid1, "RAID 1"), (LinuxRaid.Raid5, "RAID 5"), (LinuxRaid.Raid6, "RAID 6"), (LinuxRaid.Raid10, "RAID 10"));
        FileSystem = _fields.Suggest("fileSystem", "Système de fichiers", () => Model.FileSystem, v => Model.FileSystem = v ?? "ext4", "ext4");
        FileSystem.Choices = [.. FileSystems.Select(f => new Choice<string>(f, f))];
        Swap = Size("swapMegabytes", "Espace d'échange", () => Model.SwapMegabytes, v => Model.SwapMegabytes = v, "Choix de l'installeur", "En Mo ; 0 : aucun");
        VolumeGroup = _fields.Text("volumeGroup", "Groupe LVM", () => Model.VolumeGroup, v => Model.VolumeGroup = v, "Choix de l'installeur");
        KeepExisting = _fields.Check("keepExisting", "Garder ce que contient le disque", () => Model.KeepExisting, v => Model.KeepExisting = v, "Installation dans la plus grande place libre");
        Partitions = new LinuxPartitionsViewModel(() => Model.Partitions, OnChanged);

        DiskPassphrase = _fields.Secret("diskPassphrase", "Phrase de passe du disque", () => Model.DiskPassphrase, v => Model.DiskPassphrase = v);
        RecoveryPassphrase = _fields.Secret("recoveryPassphrase", "Phrase de secours", () => Model.RecoveryPassphrase, v => Model.RecoveryPassphrase = v);
        Tpm = _fields.Check("tpm", "Ouvrir avec le TPM", () => Model.Tpm, v => Model.Tpm = v, "La phrase de passe reste valable");
        EraseDisk = _fields.Check("eraseDisk", "Remplir de données aléatoires", () => Model.EraseDisk, v => Model.EraseDisk = v, "Des heures sur un grand disque");

        Firmware = Choose("firmware", "Micrologiciel", () => Model.Firmware, v => Model.Firmware = v, (LinuxFirmware.Automatic, "Selon le poste"), (LinuxFirmware.Uefi, "UEFI"), (LinuxFirmware.Bios, "BIOS"));
        Efi = Size("efiMegabytes", "Partition EFI", () => Model.EfiMegabytes, v => Model.EfiMegabytes = v, "512", "En Mo");
        Boot = Size("bootMegabytes", "Partition /boot", () => Model.BootMegabytes, v => Model.BootMegabytes = v, "Si nécessaire", "En Mo ; 0 : aucune");
        Bootloader = _fields.Suggest("bootloader", "Chargeur de démarrage", () => Model.Bootloader, v => Model.Bootloader = v, "Disque du système");
        Bootloader.Choices = [new("none", "Aucun"), new("/dev/sda", "/dev/sda"), new("/dev/nvme0n1", "/dev/nvme0n1")];
        RemovableBootloader = _fields.Check("removableBootloader", "Chemin de secours de l'UEFI", () => Model.RemovableBootloader, v => Model.RemovableBootloader = v, "Le disque démarre sur un autre poste");

        CommandsBefore = Commands("commandsBefore", "Avant le partitionnement", () => Model.CommandsBefore);
        CommandsAfter = Commands("commandsAfter", "À la fin, système dans /target", () => Model.CommandsAfter);
        RemoveFromMedia = _fields.Names("removeFromMedia", new RowNames("Paquets retirés du support Debian", () => Model.RemoveFromMedia, OnChanged) { Placeholder = "libreoffice-*", Split = LinuxText.Words });
        AnswerFile = _fields.File("answerFile", "Fichier de réponses complet", () => Model.AnswerFile, v => Model.AnswerFile = v, AnswerFilter, @"{preset}\autoinstall.yaml");
        Extra = new RowBlock(_fields.Track("extra", new TextFieldViewModel("Lignes ajoutées aux réponses", () => Model.Extra, LinuxText.Block(v => Model.Extra = v.Length == 0 ? null : v), OnChanged)));

        Profiles = new AdditionListViewModel("Autres installations", "Aucune autre installation", ProfileSource.For(services), OnChanged)
        {
            CanDisable = false,
            KindHeader = "Disque",
            ExtraHeader = "Variante",
            Actions = [new("Ajouter", new RelayCommand(() => Profiles!.Add([new LinuxInstallProfile()])))],
        };
        Lists = [Profiles];
        Load();
    }

    public override string Title => "Installation";

    public override string Glyph => "\uE8A5";

    public override NavGroup Group => NavGroup.Configure;

    public override int Order => 70;

    public override PageSystems Systems => PageSystems.Linux;

    /// <summary>Systèmes de fichiers proposés.</summary>
    public static IReadOnlyList<string> FileSystems { get; } = ["ext4", "xfs", "btrfs", "zfs"];

    public RowCheck IsEnabled { get; }

    public RowCheck Unattended { get; }

    public RowCheck KeepManual { get; }

    public RowSuggestion Variant { get; }

    public InstallChoice End { get; }

    public InstallChoice Updates { get; }

    public InstallChoice Offline { get; }

    public TextFieldViewModel Mirror { get; }

    public TextFieldViewModel Proxy { get; }

    public RowCheck ThirdParty { get; }

    public RowCheck Oem { get; }

    public RowNames Questions { get; }

    public InstallChoice Layout { get; }

    public RowSuggestion Disk { get; }

    public RowNames MoreDisks { get; }

    public InstallChoice Raid { get; }

    public RowSuggestion FileSystem { get; }

    public TextFieldViewModel Swap { get; }

    public TextFieldViewModel VolumeGroup { get; }

    public RowCheck KeepExisting { get; }

    public LinuxPartitionsViewModel Partitions { get; }

    /// <summary>Le tableau des partitions sert.</summary>
    public bool IsCustom => Model.Layout == LinuxDiskLayout.Custom;

    public RowSecret DiskPassphrase { get; }

    public RowSecret RecoveryPassphrase { get; }

    public RowCheck Tpm { get; }

    public RowCheck EraseDisk { get; }

    public InstallChoice Firmware { get; }

    public TextFieldViewModel Efi { get; }

    public TextFieldViewModel Boot { get; }

    public RowSuggestion Bootloader { get; }

    public RowCheck RemovableBootloader { get; }

    public RowBlock CommandsBefore { get; }

    public RowBlock CommandsAfter { get; }

    public RowNames RemoveFromMedia { get; }

    public TextFieldViewModel AnswerFile { get; }

    public RowBlock Extra { get; }

    public AdditionListViewModel Profiles { get; }

    public LinuxAnswerPreviewViewModel Preview { get; }

    internal override Task Inspection => Task.WhenAll(base.Inspection, _fields.Checking, Preview.Completion);

    protected override IReadOnlyList<AdditionListViewModel> Lists { get; }

    private static IReadOnlyList<Choice<string>> DiskRules { get; } =
        [.. LinuxDiskRule.Words.Select(w => new Choice<string>(w.Word, LinuxDiskBarViewModel.Describe(new LinuxDiskRule(w.Choice)), w.Word)), new("/dev/sda", "/dev/sda"), new("/dev/nvme0n1", "/dev/nvme0n1"), new("Samsung*", "Samsung*", "Modèle ou numéro de série")];

    private static IReadOnlyList<Choice<string>> Screens { get; } =
    [
        new("storage", "Disque", "storage"),
        new("identity", "Compte", "identity"),
        new("network", "Réseau", "network"),
        new("locale", "Langue", "locale"),
        new("keyboard", "Clavier", "keyboard"),
        new("timezone", "Fuseau horaire", "timezone"),
        new("proxy", "Proxy", "proxy"),
        new("source", "Variante", "source"),
        new("ssh", "Serveur SSH", "ssh"),
        new("netcfg/get_hostname", "Nom de l'ordinateur", "Installeur Debian"),
        new("*", "Tous", "*"),
    ];

    private LinuxInstallOptions Model => Session.Preset.Linux.Install;

    private RowSource<LinuxInstallProfile> ProfileSource => new(
        "install.profiles", l => l.Install.Profiles, p => p.Name, p => p.Disk is { } disk ? LinuxDiskBarViewModel.Describe(LinuxDiskRule.Parse(disk)) : "Le même", p => p.Variant ?? string.Empty,
        (row, profile) =>
        {
            LinuxPartitionsViewModel? partitions = null;
            row.Text("name", "Titre dans le menu", () => profile.Name, v => profile.Name = v ?? string.Empty, "Salle de cours");
            row.Text("hostName", "Nom de l'ordinateur", () => profile.HostName, v => profile.HostName = v, "Le même");
            row.Suggest("variant", "Variante", () => profile.Variant, v => profile.Variant = v, "La même").Choices = Variants();
            row.Suggest("disk", "Disque", () => profile.Disk, v => profile.Disk = v, "Le même").Choices = DiskRules;
            row.Add(InstallChoice.Of(
                "Partitionnement", () => profile.Layout, v =>
                {
                    profile.Layout = v;
                    partitions!.IsVisible = IsTableShown(profile);
                },
                row.NotifyEdited,
                (null, "Le même"), (LinuxDiskLayout.WholeDisk, "Tout le disque"), (LinuxDiskLayout.Lvm, "Tout le disque, avec LVM"), (LinuxDiskLayout.Custom, "Partitions choisies"), (LinuxDiskLayout.Ask, "Demander")));
            partitions = row.Add(new LinuxPartitionsViewModel(() => profile.Partitions, row.NotifyEdited) { IsVisible = IsTableShown(profile) });
            row.Suggest("fileSystem", "Système de fichiers", () => profile.FileSystem, v => profile.FileSystem = v, "Le même").Choices = FileSystem.Choices;
            row.Add(InstallChoice.Of(
                "À la fin", () => profile.End, v => profile.End = v, row.NotifyEdited, (null, "Pareil"), (LinuxInstallEnd.Restart, "Redémarrer"), (LinuxInstallEnd.ShutDown, "Éteindre"), (LinuxInstallEnd.Wait, "Attendre une touche")));
            row.HostFile("answerFile", "Fichier de réponses complet", () => profile.AnswerFile, v => profile.AnswerFile = v, AnswerFilter);
            row.Block("extra", "Lignes ajoutées aux réponses", () => profile.Extra ?? string.Empty, v => profile.Extra = v.Length == 0 ? null : v);
        });

    /// <summary>Une table remplie sert aussi quand le partitionnement est celui de l'installation principale.</summary>
    private static bool IsTableShown(LinuxInstallProfile profile) => profile.Layout == LinuxDiskLayout.Custom || profile.Partitions.Count > 0;

    public override async Task OnActivatedAsync()
    {
        await base.OnActivatedAsync();
        _ = _fields.CheckAsync(TimeSpan.Zero);
        Preview.Show(SelectedTab == PreviewTab);
        await Inspection;
    }

    public override void OnDeactivated()
    {
        base.OnDeactivated();
        _fields.Cancel();
        Preview.Show(false);
    }

    protected override void Load()
    {
        base.Load();
        _fields.Load();
        Partitions.Load();
        Show();
        if (IsActive)
        {
            _ = _fields.CheckAsync(TimeSpan.Zero);
            Preview.Refresh(TimeSpan.Zero);
        }
    }

    protected override void OnChanged()
    {
        base.OnChanged();
        Show();
        _ = _fields.CheckAsync(EditDelay);
        Preview.Refresh(EditDelay);
    }

    protected override void OnSessionChanged()
    {
        base.OnSessionChanged();
        Show();
        if (IsActive)
        {
            _ = _fields.CheckAsync(TimeSpan.Zero);
            Preview.Refresh(TimeSpan.Zero);
        }
    }

    partial void OnSelectedTabChanged(int value) => Preview.Show(IsActive && value == PreviewTab);

    private void Show()
    {
        Variant.Choices = Variants();
        Disks = LinuxDiskBarViewModel.Of(Model, Session.LinuxImage?.Installer ?? LinuxInstaller.None, Session.LinuxImage?.Distribution);
        OnPropertyChanged(nameof(IsCustom));
    }

    /// <summary>Variantes de l'image ; pour l'installeur Debian, ses groupes de paquets.</summary>
    private IReadOnlyList<Choice<string>> Variants() => Session.LinuxImage switch
    {
        { Variants.Count: > 0 } image => [.. image.Variants.Select(v => new Choice<string>(v.Id, v.Name ?? v.Id, v.Id))],
        { Installer: LinuxInstaller.DebianInstaller } =>
        [
            new("minimal", "Système de base seul", "minimal"),
            new("standard", "Utilitaires usuels", "standard"),
            new("standard, ssh-server", "Utilitaires usuels et serveur SSH", "standard, ssh-server"),
            new("gnome-desktop", "Bureau GNOME", "gnome-desktop"),
            new("kde-desktop", "Bureau KDE Plasma", "kde-desktop"),
            new("xfce-desktop", "Bureau Xfce", "xfce-desktop"),
        ],
        { Installer: LinuxInstaller.Ubiquity } => [new("minimal", "Installation minimale", "minimal")],
        _ => [],
    };

    private InstallChoice Choose<T>(string property, string label, Func<T> read, Action<T> write, params (T Value, string Label)[] choices)
    {
        var choice = InstallChoice.Of(label, read, write, OnChanged, choices);
        _fields.Track(property, issue => choice.Issue = issue, choice.Reload);
        return choice;
    }

    /// <summary>Taille en Mo ; « 2 Go » est accepté.</summary>
    private TextFieldViewModel Size(string property, string label, Func<int?> read, Action<int?> write, string placeholder, string toolTip) =>
        _fields.Track(property, new TextFieldViewModel(
            label + " (Mo)",
            () => read()?.ToString(System.Globalization.CultureInfo.InvariantCulture),
            text =>
            {
                if (text.Trim() == "0")
                {
                    write(0);
                    return null;
                }

                if (!LinuxPartitionViewModel.TryRead(text, out var size))
                {
                    return "Taille attendue : 512, 20 Go.";
                }

                write(size);
                return null;
            },
            OnChanged)
        {
            Placeholder = placeholder,
            ToolTip = toolTip,
        });

    private RowBlock Commands(string property, string label, Func<List<string>> list) => new(_fields.Track(
        property, new TextFieldViewModel(label, () => string.Join('\n', list()), TextFieldViewModel.Free(text => LinuxText.Replace(list(), LinuxText.Lines(text))), OnChanged)));
}
