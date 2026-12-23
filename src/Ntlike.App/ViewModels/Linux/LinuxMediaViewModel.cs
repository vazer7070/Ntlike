using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services.Desktop;
using Ntlike.App.Services.Linux;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.Linux.Files;
using Ntlike.App.ViewModels.Linux.Media;
using Ntlike.App.ViewModels.Linux.Rows;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Linux.Media;
using Ntlike.Core.Linux.Output;
using Ntlike.Core.Linux.Scripts;
using Ntlike.Core.Media;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.App.ViewModels.Linux;

/// <summary>Entrée du menu de démarrage de l'image, avec sa case « Retirer ».</summary>
public sealed class LinuxMenuEntryRow(LinuxMediaViewModel page, LinuxMenuEntry entry) : ObservableObject
{
    public string Title => entry.Title;

    /// <summary>Paramètres du noyau, tels que l'image les donne.</summary>
    public string Parameters { get; } = string.Join(' ', entry.Parameters.Concat(entry.InstalledParameters.Count > 0 ? ["---", .. entry.InstalledParameters] : []));

    public bool IsRemoved
    {
        get => page.IsRemoved(Title);
        set => page.SetRemoved(Title, value);
    }

    internal void Refresh() => OnPropertyChanged(nameof(IsRemoved));
}

/// <summary>Menu de démarrage, contenu du support, session live et ISO (<c>linux.media</c>, <c>linux.output.iso</c>).</summary>
public sealed partial class LinuxMediaViewModel : AdditionPageViewModel
{
    private const string PackageFilter = "Paquets (*.deb)|*.deb|" + AdditionServices.AllFiles;

    private readonly AdditionServices _services;
    private readonly LinuxFieldSet _fields;

    /// <summary>Onglet : 0 menu, 1 contenu, 2 ajouts, 3 retraits, 4 paquets, 5 session live, 6 initramfs, 7 ISO.</summary>
    [ObservableProperty]
    private int _selectedTab;

    /// <summary>Entrées du menu de l'image ouverte.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasEntries))]
    private IReadOnlyList<LinuxMenuEntryRow> _entries = [];

    public LinuxMediaViewModel(AdditionServices services, LinuxContents contents, IPlanInputs inputs, LinuxMediaRead read)
        : base(services.Session)
    {
        _services = services;
        _fields = new LinuxFieldSet(services, inputs, "linux", OnChanged);
        MenuTimeout = _fields.Number("media.menuTimeout", "Attente, en secondes", () => Media.MenuTimeout, v => Media.MenuTimeout = v, -1, "Inchangée", "0 démarre aussitôt, -1 attend un choix");
        MenuDefault = _fields.Suggest("media.menuDefault", "Entrée par défaut", () => Media.MenuDefault, v => Media.MenuDefault = v, "Inchangée", "Titre, ou numéro à partir de 1");
        RemoveEntries = _fields.Names("media.removeEntries", new RowNames("Entrées à retirer", () => Media.RemoveEntries, OnChanged) { Placeholder = "*safe graphics*" });
        KernelParameters = _fields.Names("media.kernelParameters", new RowNames("Paramètres du noyau à ajouter", () => Media.KernelParameters, OnChanged)
        {
            Placeholder = "nomodeset",
            Split = SplitParameters,
            Choices = CommonParameters,
        });
        RemoveKernelParameters = _fields.Names("media.removeKernelParameters", new RowNames("Paramètres du noyau à retirer", () => Media.RemoveKernelParameters, OnChanged)
        {
            Placeholder = "splash",
            Split = SplitParameters,
        });
        Copies = new AdditionListViewModel("Ajouts", "Aucun ajout", CopySource.For(services), OnChanged)
        {
            CanDisable = false,
            NameHeader = "Destination",
            KindHeader = "Source",
            Actions = [new("Fichiers…", new RelayCommand(() => AddFiles(Copies!))), new("Dossier…", new RelayCommand(() => AddFolder(Copies!))), new("Ajouter", new RelayCommand(() => Copies!.Add([new LinuxMediaCopy()])))],
            AddPaths = paths => Copies!.Add(paths.Select(p => NewCopy(services.Paths.ToPortablePath(p)))),
        };
        Removals = _fields.Names("media.remove", new RowNames("Chemins à retirer", () => Media.Remove, OnChanged) { Placeholder = "/pool/restricted, ou !/pool/main" });
        Packages = _fields.Names("media.packages", new RowNames("Paquets à joindre", () => Media.Packages, OnChanged)
        {
            Placeholder = "openssh-server",
            Split = text => text.Split(['\r', '\n', ';', ','], StringSplitOptions.RemoveEmptyEntries),
            Actions = [_fields.BrowseFiles("Paquets à joindre", PackageFilter, () => Packages!), _fields.BrowseFolder("Dossier de paquets", () => Packages!)],
        }, LinuxMediaModule.IsFile);
        EmbedPackages = _fields.Check("media.embedPackages", "Joindre ce que l'installation téléchargerait", () => Media.EmbedPackages, v => Media.EmbedPackages = v);
        StartCommands = _fields.Names("media.startCommands", new RowNames("Commandes au démarrage", () => Media.StartCommands, OnChanged) { Placeholder = "systemctl start ssh", CanMove = true });
        InstalledKernel = _fields.Check("media.installedKernel", "Démarrer avec le noyau ajouté", () => Media.InstalledKernel, v => Media.InstalledKernel = v);
        Whitelabel = _fields.File("media.whitelabel", "Présentation de l'installeur", () => Media.Whitelabel, v => Media.Whitelabel = v, "YAML (*.yaml;*.yml)|*.yaml;*.yml|" + AdditionServices.AllFiles, @"{preset}\whitelabel.yaml");
        WhitelabelFolder = new RowLink("Choisir un dossier…", new RelayCommand(() =>
        {
            if (services.OpenFolder("Présentation de l'installeur") is { } folder)
            {
                Whitelabel!.Text = folder;
            }
        }));
        InitrdFiles = new AdditionListViewModel("Initramfs", "Aucun fichier", InitrdSource.For(services), OnChanged)
        {
            CanDisable = false,
            NameHeader = "Destination",
            KindHeader = "Source",
            Actions = [new("Fichiers…", new RelayCommand(() => AddFiles(InitrdFiles!))), new("Dossier…", new RelayCommand(() => AddFolder(InitrdFiles!))), new("Ajouter", new RelayCommand(() => InitrdFiles!.Add([new LinuxMediaCopy()])))],
            AddPaths = paths => InitrdFiles!.Add(paths.Select(p => NewCopy(services.Paths.ToPortablePath(p)))),
        };
        IsoPath = _fields.Output("output.iso.path", "Fichier", () => Output.Iso.Path, v => Output.Iso.Path = v, "Image ISO (*.iso)|*.iso", () => IsoOutputPath.DefaultFileName(Session.Preset.Name));
        IsoLabel = _fields.Text("output.iso.label", "Étiquette", () => Output.Iso.Label, v => Output.Iso.Label = v, "Inchangée");
        CheckIso = _fields.Check("output.iso.check", "Contrôler l'ISO avant de la livrer", () => Output.Iso.Check, v => Output.Iso.Check = v);
        Compact = _fields.Check("output.compact", "Alléger les couches partagées", () => Output.Compact, v => Output.Compact = v, "Image plus petite, construction plus longue");
        CreateIso = _fields.Check("output.iso.enabled", "Créer l'ISO", () => Output.Iso.Enabled, v => Output.Iso.Enabled = v);
        Lists = [Copies, InitrdFiles];
        Explorer = new LinuxMediaExplorerViewModel(services, read, Copies, path => inputs.IsAvailable && inputs.FileExists(path), OnRemovalsChanged);
        contents.Invalidated += (_, _) => ShowSource();
        Load();
    }

    public override string Title => "Support";

    public override string Glyph => "\uE88E";

    public override NavGroup Group => NavGroup.Finish;

    public override int Order => 20;

    public override PageSystems Systems => PageSystems.Linux;

    public bool HasEntries => Entries.Count > 0;

    public TextFieldViewModel MenuTimeout { get; }

    public RowSuggestion MenuDefault { get; }

    public RowNames RemoveEntries { get; }

    public RowNames KernelParameters { get; }

    public RowNames RemoveKernelParameters { get; }

    public LinuxMediaExplorerViewModel Explorer { get; }

    public AdditionListViewModel Copies { get; }

    public RowNames Removals { get; }

    public string RemovalsHeader => Media.Remove.Count is > 0 and var count ? $"Retraits ({count})" : "Retraits";

    public RowNames Packages { get; }

    public RowCheck EmbedPackages { get; }

    /// <summary>Une image live porte déjà ses modifications : son installation ne télécharge rien pour elles.</summary>
    public bool HasEmbedding => Session.LinuxImage is not { HasRoot: true };

    public RowNames StartCommands { get; }

    public RowCheck InstalledKernel { get; }

    public TextFieldViewModel Whitelabel { get; }

    public RowLink WhitelabelFolder { get; }

    public AdditionListViewModel InitrdFiles { get; }

    public RowCheck CreateIso { get; }

    public TextFieldViewModel IsoPath { get; }

    public TextFieldViewModel IsoLabel { get; }

    public IReadOnlyList<Choice<LinuxCompression>> Compressions { get; } =
    [
        new(LinuxCompression.Same, "Celle de l'image"),
        new(LinuxCompression.Xz, "xz (la plus petite)"),
        new(LinuxCompression.Zstd, "zstd"),
        new(LinuxCompression.Gzip, "gzip"),
    ];

    /// <summary>Compression des systèmes refaits.</summary>
    public LinuxCompression Compression
    {
        get => Output.Compression;
        set
        {
            if (Output.Compression != value)
            {
                Output.Compression = value;
                OnPropertyChanged();
                OnChanged();
            }
        }
    }

    public RowCheck Compact { get; }

    public RowCheck CheckIso { get; }

    internal override Task Inspection => Task.WhenAll(base.Inspection, _fields.Checking, Explorer.Loading);

    protected override IReadOnlyList<AdditionListViewModel> Lists { get; }

    private static IReadOnlyList<Choice<string>> CommonParameters { get; } =
    [
        new("nomodeset", "nomodeset", "Affichage de base, sans pilote graphique"),
        new("toram", "toram", "Support copié en mémoire, puis libéré"),
        new("console=ttyS0,115200", "console=ttyS0,115200", "Console série"),
        new("fsck.mode=skip", "fsck.mode=skip", "Sans contrôle du support"),
        new("ip=dhcp", "ip=dhcp", "Réseau dès l'initramfs"),
        new("debian-installer/locale=fr_FR.UTF-8", "debian-installer/locale=fr_FR.UTF-8", "Session live en français"),
        new("keyboard-configuration/layoutcode=fr", "keyboard-configuration/layoutcode=fr", "Clavier français"),
    ];

    private static RowSource<LinuxMediaCopy> CopySource { get; } = Source("media.copy", l => l.Media.Copy, "Destination", "/outils/");

    private static RowSource<LinuxMediaCopy> InitrdSource { get; } = Source("media.initrdFiles", l => l.Media.InitrdFiles, "Destination dans l'initramfs", "/scripts/casper-bottom/99entreprise");

    private LinuxMediaOptions Media => Session.Preset.Linux.Media;

    private LinuxOutputOptions Output => Session.Preset.Linux.Output;

    public override async Task OnActivatedAsync()
    {
        ShowImage();
        var opening = Explorer.OpenAsync();
        await base.OnActivatedAsync();
        await opening;
        await Inspection;
    }

    public override void OnDeactivated()
    {
        base.OnDeactivated();
        _fields.Cancel();
        Explorer.Cancel();
    }

    /// <summary>Vrai si une ligne de la liste retire cette entrée.</summary>
    internal bool IsRemoved(string title) => Wildcard.IsMatchAny(title, Media.RemoveEntries);

    /// <summary>Retire une entrée, ou la garde : un motif qui la désignait est remplacé par les autres entrées qu'il désignait.</summary>
    internal void SetRemoved(string title, bool removed)
    {
        if (IsRemoved(title) == removed)
        {
            return;
        }

        if (removed)
        {
            RemoveEntries.Add([title]);
            return;
        }

        var others = Entries.Select(e => e.Title).Where(t => t != title && IsRemoved(t)).ToList();
        Media.RemoveEntries.RemoveAll(p => Wildcard.IsMatch(title, p));
        Media.RemoveEntries.AddRange(others.Where(t => !IsRemoved(t)));
        RemoveEntries.Load();
        OnChanged();
    }

    protected override void Load()
    {
        base.Load();
        _fields.Load();
        OnPropertyChanged(nameof(Compression));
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
        ShowSource();
    }

    private static IEnumerable<string> SplitParameters(string text) => LinuxArguments.Split(text) ?? [text];

    private static RowSource<LinuxMediaCopy> Source(string path, Func<Core.Linux.LinuxOptions, List<LinuxMediaCopy>> list, string destination, string example) => new(
        path, list, c => LinuxMediaModule.Destination(c), c => c.Source, null,
        (row, copy) =>
        {
            row.HostFile("source", "Fichier de l'ordinateur", () => copy.Source, v => copy.Source = v ?? string.Empty, AdditionServices.AllFiles, folders: true, placeholder: @"{preset}\outils");
            row.Text("path", destination, () => copy.Path, v => copy.Path = v ?? string.Empty, example, "Terminée par « / » : dossier qui reçoit le fichier");
        });

    private static LinuxMediaCopy NewCopy(string source) => new() { Source = source, Path = "/" + LinuxFileText.HostName(source) };

    private void AddFiles(AdditionListViewModel list) => list.Add(_services.OpenFiles("Fichiers à copier", AdditionServices.AllFiles).Select(NewCopy));

    private void AddFolder(AdditionListViewModel list)
    {
        if (_services.OpenFolder("Dossier à copier") is { } folder)
        {
            list.Add([NewCopy(folder)]);
        }
    }

    /// <summary>L'image ouverte a changé.</summary>
    private void ShowSource()
    {
        if (IsActive)
        {
            ShowImage();
            _ = Explorer.OpenAsync();
            _ = _fields.CheckAsync(TimeSpan.Zero);
        }
    }

    private void ShowImage()
    {
        OnPropertyChanged(nameof(HasEmbedding));
        var entries = Session.LinuxImage is { } image ? LinuxBootMenus.Read(image) : [];
        Entries = entries.Select(e => new LinuxMenuEntryRow(this, e)).ToList();
        MenuDefault.Choices = entries.Select(e => new Choice<string>(e.Title, e.Title, e.IsDefault ? "Celle de l'image" : null)).ToList();
        RemoveEntries.Choices = entries.Select(e => new Choice<string>(e.Title, e.Title)).ToList();
        RemoveKernelParameters.Choices = entries.SelectMany(e => e.Parameters.Concat(e.InstalledParameters)).Distinct(StringComparer.Ordinal).Select(p => new Choice<string>(p, p)).ToList();
    }

    private void OnRemovalsChanged()
    {
        Removals.Load();
        OnChanged();
    }

    private void Refresh()
    {
        OnPropertyChanged(nameof(RemovalsHeader));
        Explorer?.Refresh();
        foreach (var entry in Entries)
        {
            entry.Refresh();
        }
    }
}
