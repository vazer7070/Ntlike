using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Ntlike.App.Messages;
using Ntlike.App.Services;
using Ntlike.App.Services.Finish;
using Ntlike.App.Services.Usb;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Dism;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Media;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Pages;

/// <summary>Ligne du tableau des éditions : une édition de la source, ou un renommage du preset pour une édition absente.</summary>
public sealed partial class EditionRow : ObservableObject
{
    private readonly OutputViewModel _owner;

    internal EditionRow(OutputViewModel owner, int index, WimImageInfo? info, bool isMissing)
    {
        _owner = owner;
        Index = index;
        CurrentName = info?.Name is { Length: > 0 } name ? name : $"Édition {index}";
        CurrentDescription = info?.Description is { Length: > 0 } description
            && !string.Equals(description, CurrentName, StringComparison.CurrentCultureIgnoreCase)
                ? description
                : null;
        DescriptionPlaceholder = info?.Description is { Length: > 0 } known ? known : "Inchangée";
        IsMissing = isMissing;
        CanRemove = info is null;
    }

    /// <summary>Numéro de l'édition dans la source.</summary>
    public int Index { get; }

    public string CurrentName { get; }

    /// <summary>Description actuelle, si elle diffère du nom.</summary>
    public string? CurrentDescription { get; }

    public string DescriptionPlaceholder { get; }

    /// <summary>La source est connue et n'a pas cette édition : le renommage sera ignoré.</summary>
    public bool IsMissing { get; }

    /// <summary>La ligne n'existe que par le renommage du preset : elle peut être retirée.</summary>
    public bool CanRemove { get; }

    /// <summary>Nouveau nom ; vide = inchangé.</summary>
    public string? NewName
    {
        get => _owner.FindRename(Index)?.Name;
        set
        {
            if (value != NewName)
            {
                _owner.SetRename(Index, value, NewDescription);
                OnPropertyChanged();
            }
        }
    }

    /// <summary>Nouvelle description ; vide = inchangée.</summary>
    public string? NewDescription
    {
        get => _owner.FindRename(Index)?.Description;
        set
        {
            if (value != NewDescription)
            {
                _owner.SetRename(Index, NewName, value);
                OnPropertyChanged();
            }
        }
    }

    /// <summary>L'édition est retirée de l'image finale.</summary>
    [ObservableProperty]
    private bool _isRemoved;

    /// <summary>Ce que devient l'édition dans l'image finale (« N° 5 », « Devient le n° 1 », « Supprimée »).</summary>
    [ObservableProperty]
    private string _resultText = string.Empty;
}

/// <summary>
/// Sortie : renommage et tri des éditions, reconstruction, compression et découpage de l'image, ISO et disque virtuel. Les
/// combinaisons impossibles sont signalées pendant la saisie par les règles du moteur (<see cref="OutputAnalyzer"/>).
/// </summary>
public sealed partial class OutputViewModel : PageViewModel
{
    private const string IsoFilter = "Image ISO (*.iso)|*.iso";
    private const string DiskFilter = "Disque virtuel (*.vhdx)|*.vhdx";
    private const string FirstEdition = "Première";

    /// <summary>Taille maximale d'un disque VHDX : 64 To.</summary>
    private const int MaximumDiskGb = 65536;

    private readonly BuildService _build;
    private readonly OutputAnalyzer _analyzer;
    private readonly PlanRunService _runs;
    private readonly ExecutionPreconditions _preconditions;
    private readonly IDialogService _dialogs;
    private readonly IShellService _shell;
    private readonly IFileSystem _files;
    private readonly IFreeSpaceProbe _space;
    private readonly BusyService _busy;
    private readonly ActivityLog _log;
    private readonly IMessenger _messenger;
    private readonly IUsbKeyDialog _usbKey;
    private OutputAnalysis _analysis;
    private string _splitSizeText = string.Empty;
    private string _diskSizeText = string.Empty;
    private string _diskEditionText = string.Empty;
    private bool _isReloading;

    public OutputViewModel(
        ProjectSession session,
        BuildService build,
        OutputAnalyzer analyzer,
        PlanRunService runs,
        ExecutionPreconditions preconditions,
        IDialogService dialogs,
        IShellService shell,
        IFileSystem files,
        IFreeSpaceProbe space,
        BusyService busy,
        ActivityLog log,
        IMessenger messenger,
        IUsbKeyDialog? usbKey = null)
        : base(session)
    {
        _build = build;
        _analyzer = analyzer;
        _runs = runs;
        _preconditions = preconditions;
        _dialogs = dialogs;
        _shell = shell;
        _files = files;
        _space = space;
        _busy = busy;
        _log = log;
        _messenger = messenger;
        _usbKey = usbKey ?? new NoUsbKeyDialog();
        _analysis = analyzer.Analyze();
        session.PresetReplaced += (_, _) => Reload();
        session.Editions.CollectionChanged += OnSourceChanged;
        session.SelectedIndexes.CollectionChanged += OnSourceChanged;
        session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(ProjectSession.SourcePath) or nameof(ProjectSession.SelectedEdition))
            {
                Reload();
            }
        };
        runs.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PlanRunService.IsRunning))
            {
                CreateIsoFromFolderCommand.NotifyCanExecuteChanged();
            }
        };
        Reload();
    }

    public override string Title => "Sortie";

    public override string Glyph => "\uEDE1";

    public override NavGroup Group => NavGroup.Finish;

    public override int Order => 30;

    private OutputOptions Options => Session.Preset.Output;

    // ---------------------------------------------------------------------------------------------------------------
    // Éditions
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>Éditions de la source, puis renommages du preset pour des éditions absentes.</summary>
    public ObservableCollection<EditionRow> Editions { get; } = new();

    /// <summary>Les éditions de la source ont été lues.</summary>
    public bool HasSourceEditions => Session.Editions.Count > 0;

    /// <summary>Supprime de l'image finale les éditions non traitées.</summary>
    public bool RemoveOtherEditions
    {
        get => Options.RemoveOtherEditions;
        set => Change(Options.RemoveOtherEditions != value, () => Options.RemoveOtherEditions = value, nameof(RemoveOtherEditions));
    }

    /// <summary>Numéro de l'édition à renommer, quand les éditions de la source ne sont pas connues.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddRenameCommand))]
    private string _newRenameIndex = string.Empty;

    public IReadOnlyList<ValidationIssue> EditionIssues { get; private set; } = [];

    // ---------------------------------------------------------------------------------------------------------------
    // Image d'installation
    // ---------------------------------------------------------------------------------------------------------------

    public bool RebuildImage
    {
        get => Options.RebuildImage;
        set => Change(Options.RebuildImage != value, () => Options.RebuildImage = value, nameof(RebuildImage));
    }

    public IReadOnlyList<Choice<CompressionKind>> Compressions { get; } =
    [
        new(CompressionKind.Maximum, "Maximale (WIM)"),
        new(CompressionKind.Fast, "Rapide (WIM)"),
        new(CompressionKind.None, "Aucune (WIM)"),
        new(CompressionKind.Recovery, "Récupération (ESD)", "Le fichier le plus petit et le plus long à produire."),
    ];

    public CompressionKind Compression
    {
        get => Options.Compression;
        set => Change(Options.Compression != value, () => Options.Compression = value, nameof(Compression));
    }

    public bool SplitImage
    {
        get => Options.SplitImage;
        set => Change(Options.SplitImage != value, () => Options.SplitImage = value, nameof(SplitImage));
    }

    /// <summary>Taille des fichiers .swm en Mo ; un texte qui n'est pas un nombre n'est pas écrit dans le preset.</summary>
    public string SplitSizeText
    {
        get => _splitSizeText;
        set
        {
            if (!SetProperty(ref _splitSizeText, value ?? string.Empty))
            {
                return;
            }

            if (TryParseNumber(_splitSizeText, out var size))
            {
                Change(Options.SplitSizeMb != size, () => Options.SplitSizeMb = size);
            }

            OnPropertyChanged(nameof(HasInvalidSplitSize));
        }
    }

    public bool HasInvalidSplitSize => !TryParseNumber(_splitSizeText, out _);

    public IReadOnlyList<ValidationIssue> ImageIssues { get; private set; } = [];

    /// <summary>Fichier final, ou null sans source.</summary>
    public string? FinalImagePath => _analysis.FinalImage?.Path;

    /// <summary>L'image choisie seule est modifiée sur place.</summary>
    public bool ReplacesSource =>
        _analysis is { IsImageFileSource: true, FinalImage: { } final } && WinPath.EqualsPath(final.WorkingImagePath, Session.SourcePath);

    // ---------------------------------------------------------------------------------------------------------------
    // ISO
    // ---------------------------------------------------------------------------------------------------------------

    public bool CreateIso
    {
        get => Options.CreateIso;
        set => Change(Options.CreateIso != value, () => Options.CreateIso = value, nameof(CreateIso));
    }

    public string? IsoPath
    {
        get => Options.IsoPath;
        set
        {
            var path = string.IsNullOrWhiteSpace(value) ? null : value;
            Change(Options.IsoPath != path, () => Options.IsoPath = path, nameof(IsoPath));
        }
    }

    /// <summary>Chemin par défaut, affiché quand le champ est vide.</summary>
    public string DefaultIsoPath => @"{output}\" + IsoOutputPath.DefaultFileName(Session.Preset.Name);

    /// <summary>Fichier que créera l'exécution, jetons remplacés ; null si le chemin n'est pas utilisable.</summary>
    public string? ResolvedIsoPath => _analysis.Iso.Path;

    /// <summary>Raison pour laquelle le chemin n'est pas utilisable, si le moteur ne la signale pas déjà.</summary>
    public string? IsoPathError =>
        _analysis.Iso.Error is { } error && IsoPathIssues.All(i => i.Severity != IssueSeverity.Error)
            ? $"Chemin non valide : {error}."
            : null;

    public IReadOnlyList<ValidationIssue> IsoPathIssues { get; private set; } = [];

    public string IsoLabel
    {
        get => Options.IsoLabel ?? string.Empty;
        set => Change(Options.IsoLabel != value, () => Options.IsoLabel = value ?? string.Empty, nameof(IsoLabel));
    }

    /// <summary>
    /// Étiquette refusée, quand l'exécution ne crée pas d'ISO : le validateur ne la contrôle pas, mais elle sert aussi à l'ISO
    /// créée à partir d'un dossier.
    /// </summary>
    public string? IsoLabelError => CreateIso ? null : IsoVolumeLabel.Validate(IsoLabel);

    public IReadOnlyList<ValidationIssue> IsoLabelIssues { get; private set; } = [];

    /// <summary>Étiquette réellement écrite, si elle diffère du texte saisi (caractères remplacés, limite d'IMAPI2).</summary>
    public string? EffectiveIsoLabel
    {
        get
        {
            var label = IsoVolumeLabel.Sanitize(IsoLabel.Trim());
            var written = HasOscdimg ? label : IsoVolumeLabel.ForImapi(label);
            return string.Equals(written, IsoLabel, StringComparison.Ordinal) ? null : written;
        }
    }

    public IReadOnlyList<Choice<IsoBootMode>> IsoBootModes { get; } =
    [
        new(IsoBootMode.BiosAndUefi, "BIOS et UEFI"),
        new(IsoBootMode.UefiOnly, "UEFI seulement"),
    ];

    public IsoBootMode IsoBootMode
    {
        get => Options.IsoBootMode;
        set => Change(Options.IsoBootMode != value, () => Options.IsoBootMode = value, nameof(IsoBootMode));
    }

    public IReadOnlyList<Choice<IsoBootCertificate>> IsoBootCertificates { get; } =
    [
        new(
            IsoBootCertificate.Auto,
            "Automatique",
            "Certificat 2023 si boot.wim fournit ses fichiers, sinon 2011"),
        new(
            IsoBootCertificate.Pca2011,
            "Windows Production PCA 2011",
            "Refusé par un ordinateur où ce certificat est révoqué"),
        new(
            IsoBootCertificate.UefiCa2023,
            "Windows UEFI CA 2023",
            "Refusé par un ordinateur dont le micrologiciel ne le connaît pas"),
        new(
            IsoBootCertificate.Both,
            "2023, avec 2011 pour une clé",
            @"L'ISO démarre avec 2023 ; sur une clé, le micrologiciel peut ouvrir efi\boot2011"),
    ];

    public IsoBootCertificate IsoBootCertificate
    {
        get => Options.IsoBootCertificate;
        set => Change(Options.IsoBootCertificate != value, () => Options.IsoBootCertificate = value, nameof(IsoBootCertificate));
    }

    public bool IsoNoPrompt
    {
        get => Options.IsoNoPrompt;
        set => Change(Options.IsoNoPrompt != value, () => Options.IsoNoPrompt = value, nameof(IsoNoPrompt));
    }

    public IReadOnlyList<ValidationIssue> IsoIssues { get; private set; } = [];

    private bool HasOscdimg => !string.IsNullOrWhiteSpace(_build.Tools.OscdimgPath);

    // ---------------------------------------------------------------------------------------------------------------
    // Disque virtuel
    // ---------------------------------------------------------------------------------------------------------------

    private VirtualDiskOptions Disk => Options.VirtualDisk;

    public bool CreateDisk
    {
        get => Disk.Enabled;
        set => Change(Disk.Enabled != value, () => Disk.Enabled = value, nameof(CreateDisk));
    }

    public string? DiskPath
    {
        get => Disk.Path;
        set
        {
            var path = string.IsNullOrWhiteSpace(value) ? null : value;
            Change(Disk.Path != path, () => Disk.Path = path, nameof(DiskPath));
        }
    }

    /// <summary>Chemin par défaut, affiché quand le champ est vide.</summary>
    public string DefaultDiskPath => @"{output}\" + DefaultDiskFileName;

    private string DefaultDiskFileName => IsoOutputPath.SanitizeFileName(Session.Preset.Name) + ".vhdx";

    /// <summary>Taille en Go ; un texte qui n'est pas une taille possible n'est pas écrit dans le preset.</summary>
    public string DiskSizeText
    {
        get => _diskSizeText;
        set
        {
            if (!SetProperty(ref _diskSizeText, value ?? string.Empty))
            {
                return;
            }

            if (TryParseDiskSize(_diskSizeText, out var size))
            {
                Change(Disk.SizeGb != size, () => Disk.SizeGb = size);
            }

            OnPropertyChanged(nameof(HasInvalidDiskSize));
        }
    }

    public bool HasInvalidDiskSize => !TryParseDiskSize(_diskSizeText, out _);

    public bool IsDiskFixedSize
    {
        get => Disk.FixedSize;
        set => Change(Disk.FixedSize != value, () => Disk.FixedSize = value, nameof(IsDiskFixedSize));
    }

    public bool DiskRecoveryPartition
    {
        get => Disk.RecoveryPartition;
        set => Change(Disk.RecoveryPartition != value, () => Disk.RecoveryPartition = value, nameof(DiskRecoveryPartition));
    }

    /// <summary>Éditions proposées : la première, puis celles de l'image finale (« 2 · Windows 11 Professionnel »).</summary>
    public ObservableCollection<string> DiskEditions { get; } = new();

    /// <summary>Édition installée sur le disque : son numéro dans l'image finale, ou la première.</summary>
    public string DiskEditionText
    {
        get => _diskEditionText;
        set
        {
            // Pendant la mise à jour de la liste, une liste déroulante modifiable efface son texte.
            if (_isReloading || !SetProperty(ref _diskEditionText, value ?? string.Empty))
            {
                return;
            }

            if (TryParseEdition(_diskEditionText, out var index))
            {
                Change(Disk.EditionIndex != index, () => Disk.EditionIndex = index);
            }

            OnPropertyChanged(nameof(HasInvalidDiskEdition));
        }
    }

    public bool HasInvalidDiskEdition => !TryParseEdition(_diskEditionText, out _);

    public IReadOnlyList<ValidationIssue> DiskIssues { get; private set; } = [];

    // ---------------------------------------------------------------------------------------------------------------
    // Dossier de sortie
    // ---------------------------------------------------------------------------------------------------------------

    public string OutputDirectory => _build.Layout.OutputDirectory;

    /// <summary>Espace libre du volume, ou null s'il n'est pas connu.</summary>
    public string? FreeSpaceText => _space.GetFreeBytes(_build.Layout.Root) is { } free ? $"{FinishText.Gigabytes(free)} libres" : null;

    public override Task OnActivatedAsync()
    {
        // Le nom du preset, l'espace de travail, la source ou les options WDS ont pu changer sur les autres pages.
        Reload();
        return Task.CompletedTask;
    }

    internal EditionRename? FindRename(int index) => Options.Renames.LastOrDefault(r => r is not null && r.Index == index);

    /// <summary>Écrit le renommage d'une édition ; sans nom ni description, il est retiré du preset.</summary>
    internal void SetRename(int index, string? name, string? description)
    {
        name = string.IsNullOrWhiteSpace(name) ? null : name;
        description = string.IsNullOrWhiteSpace(description) ? null : description;
        Change(
            true,
            () =>
            {
                var renames = Options.Renames;
                if (name is null && description is null)
                {
                    renames.RemoveAll(r => r is not null && r.Index == index);
                    return;
                }

                var rename = FindRename(index);
                if (rename is null)
                {
                    rename = new EditionRename { Index = index };
                    renames.Add(rename);
                    renames.Sort((a, b) => (a?.Index ?? 0).CompareTo(b?.Index ?? 0));
                }

                rename.Name = name;
                rename.Description = description;

                // Un seul renommage par édition : le dernier est celui que le moteur applique.
                renames.RemoveAll(r => r is not null && r.Index == index && !ReferenceEquals(r, rename));
            });
    }

    private bool CanAddRename => TryParseNumber(NewRenameIndex, out var index) && index >= 1 && Editions.All(e => e.Index != index);

    /// <summary>Ajoute une ligne pour renommer une édition par son numéro, sans connaître la source.</summary>
    [RelayCommand(CanExecute = nameof(CanAddRename))]
    private void AddRename()
    {
        if (TryParseNumber(NewRenameIndex, out var index))
        {
            var position = Editions.TakeWhile(e => e.Index < index).Count();
            Editions.Insert(position, new EditionRow(this, index, null, isMissing: false));
            NewRenameIndex = string.Empty;
        }
    }

    [RelayCommand]
    private void RemoveRename(EditionRow? row)
    {
        if (row is not null)
        {
            SetRename(row.Index, null, null);
            Editions.Remove(row);
            AddRenameCommand.NotifyCanExecuteChanged();
        }
    }

    [RelayCommand]
    private void BrowseIsoPath()
    {
        var name = _analysis.Iso.Path is { } current ? WinPath.GetFileName(current) : IsoOutputPath.DefaultFileName(Session.Preset.Name);
        IsoPath = ChooseOutput("Fichier ISO", IsoFilter, name) ?? IsoPath;
    }

    [RelayCommand]
    private void BrowseDiskPath() => DiskPath = ChooseOutput("Disque virtuel", DiskFilter, DefaultDiskFileName) ?? DiskPath;

    /// <summary>Fichier à créer ; dans le dossier de sortie, le jeton garde le preset utilisable avec un autre espace de travail.</summary>
    private string? ChooseOutput(string title, string filter, string name)
    {
        if (_dialogs.SaveFile(title, filter, name, OutputDirectory) is not { Length: > 0 } path)
        {
            return null;
        }

        return WinPath.IsUnder(path, OutputDirectory) && !WinPath.EqualsPath(path, OutputDirectory)
            ? "{output}" + WinPath.Normalize(path)[WinPath.TrimTrailingSeparator(OutputDirectory).Length..]
            : path;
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
    private void GoTo(string? pageTypeName)
    {
        if (!string.IsNullOrEmpty(pageTypeName))
        {
            _messenger.Send(new NavigateToPageNamedRequest(pageTypeName));
        }
    }

    /// <summary>Clé USB à partir du support de l'espace de travail, d'un autre dossier ou d'une ISO.</summary>
    [RelayCommand]
    private void CreateUsbKey() => _usbKey.Show(null);

    private bool CanCreateIsoFromFolder => !_runs.IsRunning;

    /// <summary>
    /// Crée une ISO à partir d'un dossier de support déjà prêt, avec les options ISO du preset ; le suivi s'affiche sur la
    /// page « Appliquer ».
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanCreateIsoFromFolder))]
    private async Task CreateIsoFromFolderAsync()
    {
        const string title = "Créer une ISO";
        try
        {
            if (_preconditions.CheckHost().FirstOrDefault(p => p.Status == PreconditionStatus.Missing) is { } missing)
            {
                _dialogs.ShowWarning(title, missing.Text);
                return;
            }

            var folder = _dialogs.OpenFolder("Support Windows à mettre en ISO", _build.Layout.MediaDirectory);
            if (string.IsNullOrWhiteSpace(folder))
            {
                return;
            }

            var isoPath = _dialogs.SaveFile("Fichier ISO", IsoFilter, IsoOutputPath.DefaultFileName(Session.Preset.Name), OutputDirectory);
            if (string.IsNullOrWhiteSpace(isoPath))
            {
                return;
            }

            BuildPlan plan;
            using (_busy.Begin("Préparation de l'ISO…"))
            {
                plan = await _build.CreateIsoPlanAsync(folder, isoPath);
            }

            if (plan.HasErrors && plan.Steps.Count == 0)
            {
                _dialogs.ShowError(title, "ISO impossible à créer.\n" + Bullets(plan.Issues.Where(i => i.Severity == IssueSeverity.Error)));
                return;
            }

            var problems = plan.Issues.Where(i => i.Severity >= IssueSeverity.Warning).OrderByDescending(i => i.Severity).ToList();
            if (problems.Count > 0 && !_dialogs.Confirm(title, "Créer l'ISO quand même ?\n" + Bullets(problems)))
            {
                return;
            }

            _messenger.Send(new NavigateToPageNamedRequest("ApplyViewModel"));
            await _runs.RunAsync(plan, new PlanRunOptions { Artifacts = [new RunArtifact("ISO", isoPath)], AllowPlanWithErrors = plan.HasErrors });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.Error($"Création de l'ISO : {ex.Message}");
            _dialogs.ShowError(title, ex.Message);
        }
    }

    private static string Bullets(IEnumerable<ValidationIssue> issues) =>
        string.Join("\n", issues.Take(4).Select(i => "• " + i.Message));

    private static bool TryParseNumber(string? text, out int value) =>
        int.TryParse(text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out value);

    private static bool TryParseDiskSize(string? text, out int value) => TryParseNumber(text, out value) && value is >= 1 and <= MaximumDiskGb;

    /// <summary>« 2 », « 2 · Windows 11 Professionnel », ou rien pour la première édition (<paramref name="index"/> null).</summary>
    private static bool TryParseEdition(string text, out int? index)
    {
        index = null;
        text = text.Trim();
        if (text.Length == 0 || string.Equals(text, FirstEdition, StringComparison.CurrentCultureIgnoreCase))
        {
            return true;
        }

        if (!TryParseNumber(text.Split('·')[0], out var number) || number < 1)
        {
            return false;
        }

        index = number;
        return true;
    }

    private string DescribeDiskEdition() => Disk.EditionIndex is { } index
        ? DiskEditions.FirstOrDefault(e => TryParseEdition(e, out var known) && known == index) ?? DescribeEdition(index, null)
        : FirstEdition;

    private static string DescribeEdition(int index, string? name) =>
        string.IsNullOrWhiteSpace(name) ? index.ToString(CultureInfo.InvariantCulture) : $"{index} · {name}";

    private void OnSourceChanged(object? sender, NotifyCollectionChangedEventArgs e) => Reload();

    /// <summary>Écrit le preset, le marque modifié et met à jour ce qui en dépend, sans toucher au champ en cours de saisie.</summary>
    private void Change(bool isDifferent, Action write, params string[] properties)
    {
        if (!isDifferent || _isReloading)
        {
            return;
        }

        write();
        Session.MarkDirty();
        Analyze();
        foreach (var property in properties)
        {
            OnPropertyChanged(property);
        }

        OnAnalysisChanged();
    }

    private void Reload()
    {
        // Pendant la recréation des lignes, une liaison peut renvoyer son ancienne valeur : elle ne doit pas être écrite.
        _isReloading = true;
        try
        {
            _splitSizeText = Options.SplitSizeMb.ToString(CultureInfo.InvariantCulture);
            _diskSizeText = Disk.SizeGb.ToString(CultureInfo.InvariantCulture);
            var known = Session.Editions.OrderBy(e => e.Index).ToList();
            var others = Options.Renames.Where(r => r is not null && known.All(k => k.Index != r.Index)).Select(r => r.Index).Distinct().Order();
            Editions.Clear();
            foreach (var edition in known)
            {
                Editions.Add(new EditionRow(this, edition.Index, edition, isMissing: false));
            }

            foreach (var other in others)
            {
                Editions.Add(new EditionRow(this, other, null, isMissing: known.Count > 0));
            }

            _diskEditionText = string.Empty;
            Analyze();
            _diskEditionText = DescribeDiskEdition();
        }
        finally
        {
            _isReloading = false;
        }

        OnPropertyChanged(string.Empty);
        AddRenameCommand.NotifyCanExecuteChanged();
    }

    private void Analyze()
    {
        _analysis = _analyzer.Analyze();
        var sections = _analysis.Issues.Where(i => i.Severity >= IssueSeverity.Warning).ToLookup(SectionOf);
        EditionIssues = sections[Section.Editions].ToList();
        ImageIssues = sections[Section.Image].ToList();
        IsoPathIssues = sections[Section.IsoPath].ToList();
        IsoLabelIssues = sections[Section.IsoLabel].ToList();
        IsoIssues = sections[Section.Iso].ToList();
        DiskIssues = sections[Section.Disk].ToList();

        var final = _analysis.FinalImage;
        foreach (var row in Editions)
        {
            var finalIndex = final?.FinalIndexOf(row.Index);
            row.IsRemoved = final is not null && !row.IsMissing && finalIndex is null;
            row.ResultText = row.IsMissing
                ? "Absente de la source"
                : final is null
                    ? string.Empty
                    : finalIndex is null
                        ? "Supprimée"
                        : $"N° {finalIndex}";
        }

        ShowDiskEditions(final);
    }

    private void ShowDiskEditions(FinalInstallImage? final)
    {
        var editions = (final?.Editions ?? []).OrderBy(e => e.FinalIndex).Select(e => DescribeEdition(e.FinalIndex, FindRename(e.SourceIndex)?.Name ?? NameOf(e.SourceIndex)));
        List<string> choices = [FirstEdition, .. editions];
        if (choices.SequenceEqual(DiskEditions))
        {
            return;
        }

        var wasReloading = _isReloading;
        _isReloading = true;
        DiskEditions.Clear();
        choices.ForEach(DiskEditions.Add);
        _isReloading = wasReloading;
        if (!wasReloading && !HasInvalidDiskEdition)
        {
            _diskEditionText = DescribeDiskEdition();
        }

        OnPropertyChanged(nameof(DiskEditionText));

        string? NameOf(int index) => Session.Editions.FirstOrDefault(e => e.Index == index)?.Name;
    }

    private enum Section
    {
        Editions,
        Image,
        IsoPath,
        IsoLabel,
        Iso,
        Disk,
    }

    private static Section SectionOf(ValidationIssue issue)
    {
        var path = issue.Path ?? string.Empty;
        if (StartsWith("output.renames") || StartsWith("output.removeOther"))
        {
            return Section.Editions;
        }

        if (StartsWith("output.virtualDisk") || issue.Code.StartsWith("NTL-VHD-", StringComparison.Ordinal))
        {
            return Section.Disk;
        }

        if (StartsWith("output.isoPath"))
        {
            return Section.IsoPath;
        }

        if (StartsWith("output.isoLabel"))
        {
            return Section.IsoLabel;
        }

        return StartsWith("output.iso") || StartsWith("output.createIso") || issue.Code.StartsWith("NTL-ISO-", StringComparison.Ordinal)
            ? Section.Iso
            : Section.Image;

        bool StartsWith(string prefix) => path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private void OnAnalysisChanged()
    {
        OnPropertyChanged(nameof(EditionIssues));
        OnPropertyChanged(nameof(ImageIssues));
        OnPropertyChanged(nameof(IsoIssues));
        OnPropertyChanged(nameof(DiskIssues));
        OnPropertyChanged(nameof(FinalImagePath));
        OnPropertyChanged(nameof(ReplacesSource));
        OnPropertyChanged(nameof(ResolvedIsoPath));
        OnPropertyChanged(nameof(IsoPathError));
        OnPropertyChanged(nameof(IsoPathIssues));
        OnPropertyChanged(nameof(IsoLabelError));
        OnPropertyChanged(nameof(IsoLabelIssues));
        OnPropertyChanged(nameof(EffectiveIsoLabel));
    }
}
