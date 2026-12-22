using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Ntlike.App.Messages;
using Ntlike.App.Services;
using Ntlike.App.Services.Finish;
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

    /// <summary>L'édition fait partie de celles que le plan modifie.</summary>
    [ObservableProperty]
    private bool _isProcessed;

    /// <summary>L'édition est retirée de l'image finale.</summary>
    [ObservableProperty]
    private bool _isRemoved;

    /// <summary>Ce que devient l'édition dans l'image finale (« N° 5 », « Devient le n° 1 », « Supprimée »).</summary>
    [ObservableProperty]
    private string _resultText = string.Empty;
}

/// <summary>
/// Sortie : renommage et tri des éditions, reconstruction, compression et découpage de l'image, création de l'ISO. Les
/// combinaisons impossibles sont signalées pendant la saisie par les règles du moteur (<see cref="OutputAnalyzer"/>).
/// </summary>
public sealed partial class OutputViewModel : PageViewModel
{
    private const string IsoFilter = "Image ISO (*.iso)|*.iso";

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
    private OutputAnalysis _analysis;
    private string _splitSizeText = string.Empty;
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
        IMessenger messenger)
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

    public override string? Subtitle => "Choisissez ce que l'exécution produit : éditions gardées, format de l'image et ISO.";

    public override string Glyph => "\uEDE1";

    public override NavGroup Group => NavGroup.Finish;

    public override int Order => 20;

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

    /// <summary>Conséquence de l'option sur les éditions de la source et leur numéro.</summary>
    public string EditionsNote
    {
        get
        {
            if (_analysis.FinalImage is not { } final)
            {
                return RemoveOtherEditions
                    ? "Les éditions gardées sont renumérotées à partir de 1."
                    : "Toutes les éditions de la source restent dans l'image finale.";
            }

            var renumbered = final.Editions.Where(e => e.SourceIndex != e.FinalIndex).ToList();
            if (renumbered.Count > 0)
            {
                var changes = string.Join(", ", renumbered.Select(e => $"{e.SourceIndex} devient {e.FinalIndex}"));
                return $"Les éditions gardées changent de numéro : {changes}. Le fichier de réponses de NTLike en tient compte ; corrigez vous-même les numéros saisis ailleurs (kit réseau, WDS, scripts).";
            }

            if (!RemoveOtherEditions)
            {
                return "Toutes les éditions de la source restent dans l'image finale, avec le même numéro.";
            }

            return Session.Editions.All(e => _analysis.ProcessedEditions.Contains(e.Index))
                ? "Toutes les éditions de la source sont traitées : aucune ne sera supprimée."
                : "Les éditions gardées conservent leur numéro.";
        }
    }

    public bool HasRenames => Options.Renames.Any(r => r is not null && (!string.IsNullOrWhiteSpace(r.Name) || !string.IsNullOrWhiteSpace(r.Description)));

    /// <summary>Limite du renommage : une étape facultative écrit la description et le nom affiché.</summary>
    public string RenameNote => _analysis.IsExported
        ? "La description et le nom affiché par le programme d'installation sont écrits par une étape facultative. Si elle échoue, seul le nom interne change et un avertissement est noté."
        : "Le nom et la description sont écrits par une étape facultative. Si elle échoue, les éditions gardent leurs noms et un avertissement est noté.";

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
        new(CompressionKind.Maximum, "Maximale (WIM), recommandée", "Le bon choix dans presque tous les cas : ISO, clé USB, WDS, kit réseau."),
        new(CompressionKind.Fast, "Rapide (WIM)", "Export plus court, fichier plus gros. Pratique pour des essais."),
        new(CompressionKind.None, "Aucune (WIM)", "Export le plus court, fichier très gros. À réserver aux essais."),
        new(CompressionKind.Recovery, "Récupération (ESD)", "Fichier install.esd, le plus petit, mais très long à produire. Il ne peut plus être monté, ni importé dans WDS."),
    ];

    public CompressionKind Compression
    {
        get => Options.Compression;
        set => Change(Options.Compression != value, () => Options.Compression = value, nameof(Compression));
    }

    public string? CompressionDescription => Compressions.FirstOrDefault(c => c.Value == Compression)?.Description;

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

    public string FinalImageNote
    {
        get
        {
            if (_analysis.FinalImage is not { } final)
            {
                return "Choisissez une source pour connaître le fichier obtenu.";
            }

            if (final.Format == InstallImageFormat.Swm)
            {
                var stem = WinPath.GetFileNameWithoutExtension(final.Path);
                return $"Première partie ; les suivantes s'appellent {stem}2.swm, {stem}3.swm…";
            }

            return _analysis.IsImageFileSource && WinPath.EqualsPath(final.WorkingImagePath, Session.SourcePath)
                ? "Le fichier source est modifié sur place : gardez-en une copie."
                : "La source n'est pas modifiée.";
        }
    }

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
        new(IsoBootMode.BiosAndUefi, "BIOS et UEFI, recommandé", "L'ISO démarre sur tous les ordinateurs, anciens et récents."),
        new(IsoBootMode.UefiOnly, "UEFI seulement", "L'ISO ne démarre pas en mode BIOS. Pour des ordinateurs récents ou des machines virtuelles de génération 2."),
    ];

    public IsoBootMode IsoBootMode
    {
        get => Options.IsoBootMode;
        set => Change(Options.IsoBootMode != value, () => Options.IsoBootMode = value, nameof(IsoBootMode));
    }

    public string? IsoBootModeDescription => IsoBootModes.FirstOrDefault(c => c.Value == IsoBootMode)?.Description;

    public IReadOnlyList<Choice<IsoBootCertificate>> IsoBootCertificates { get; } =
    [
        new(
            IsoBootCertificate.Auto,
            "Automatique, recommandé",
            "Certificat 2023 si boot.wim fournit les fichiers correspondants (mises à jour d'avril 2024 ou plus récentes), sinon certificat 2011. " +
            "Avec le démarrage sécurisé, une ISO 2023 ne démarre que sur un ordinateur dont le micrologiciel connaît ce certificat."),
        new(
            IsoBootCertificate.Pca2011,
            "Windows Production PCA 2011",
            "Fichiers d'origine du support. À choisir si le micrologiciel de vos ordinateurs n'a pas reçu le certificat 2023. " +
            "Un ordinateur où le certificat 2011 est révoqué refusera cette ISO."),
        new(
            IsoBootCertificate.UefiCa2023,
            "Windows UEFI CA 2023",
            "Impose le certificat 2023. À choisir pour des ordinateurs où le certificat 2011 est révoqué."),
    ];

    public IsoBootCertificate IsoBootCertificate
    {
        get => Options.IsoBootCertificate;
        set => Change(Options.IsoBootCertificate != value, () => Options.IsoBootCertificate = value, nameof(IsoBootCertificate));
    }

    public string? IsoBootCertificateDescription => IsoBootCertificates.FirstOrDefault(c => c.Value == IsoBootCertificate)?.Description;

    public bool IsoNoPrompt
    {
        get => Options.IsoNoPrompt;
        set => Change(Options.IsoNoPrompt != value, () => Options.IsoNoPrompt = value, nameof(IsoNoPrompt));
    }

    public IReadOnlyList<ValidationIssue> IsoIssues { get; private set; } = [];

    private bool HasOscdimg => !string.IsNullOrWhiteSpace(_build.Tools.OscdimgPath);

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
        if (_dialogs.SaveFile("Fichier ISO à créer", IsoFilter, name, OutputDirectory) is { Length: > 0 } path)
        {
            // Le jeton garde le preset utilisable avec un autre espace de travail.
            IsoPath = WinPath.IsUnder(path, OutputDirectory) && !WinPath.EqualsPath(path, OutputDirectory)
                ? "{output}" + WinPath.Normalize(path)[WinPath.TrimTrailingSeparator(OutputDirectory).Length..]
                : path;
        }
    }

    [RelayCommand]
    private void OpenOutputDirectory()
    {
        if (!_files.DirectoryExists(OutputDirectory))
        {
            _dialogs.ShowInfo("Dossier de sortie", $"Ce dossier sera créé à la première exécution :\n{OutputDirectory}");
            return;
        }

        try
        {
            _shell.OpenFolder(OutputDirectory);
        }
        catch (InvalidOperationException ex)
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

            var folder = _dialogs.OpenFolder("Dossier de support Windows (il contient le dossier « sources »)", _build.Layout.MediaDirectory);
            if (string.IsNullOrWhiteSpace(folder))
            {
                return;
            }

            var isoPath = _dialogs.SaveFile("Fichier ISO à créer", IsoFilter, IsoOutputPath.DefaultFileName(Session.Preset.Name), OutputDirectory);
            if (string.IsNullOrWhiteSpace(isoPath))
            {
                return;
            }

            BuildPlan plan;
            using (_busy.Begin("Préparation de l'ISO…"))
            {
                plan = await _build.CreateIsoPlanAsync(folder, isoPath);
            }

            if (plan.HasErrors)
            {
                _dialogs.ShowError(title, "Cette ISO ne peut pas être créée :\n\n" + Bullets(plan.Issues.Where(i => i.Severity == IssueSeverity.Error)));
                return;
            }

            var warnings = plan.Issues.Where(i => i.Severity == IssueSeverity.Warning).ToList();
            var message = $"Créer {isoPath}\nà partir de {folder} ?\n\nLe dossier est complété sur place si des fichiers de démarrage 2023 y manquent."
                + (warnings.Count == 0 ? string.Empty : "\n\nÀ savoir :\n" + Bullets(warnings));
            if (!_dialogs.Confirm(title, message))
            {
                return;
            }

            _messenger.Send(new NavigateToPageNamedRequest("ApplyViewModel"));
            await _runs.RunAsync(plan, new PlanRunOptions { Artifacts = [new RunArtifact("ISO", isoPath)] });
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
            var known = Session.Editions.OrderBy(e => e.Index).ToList();
            var others = Options.Renames.Where(r => r is not null && known.All(k => k.Index != r.Index)).Select(r => r.Index).Distinct().Order();
            Editions.Clear();
            foreach (var edition in known)
            {
                Editions.Add(new EditionRow(this, edition.Index, edition, isMissing: false));
            }

            foreach (var index in others)
            {
                Editions.Add(new EditionRow(this, index, null, isMissing: known.Count > 0));
            }

            Analyze();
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
        var visible = _analysis.Issues.Where(IsShown).ToList();
        var sections = visible.ToLookup(SectionOf);
        EditionIssues = sections[Section.Editions].ToList();
        ImageIssues = sections[Section.Image].ToList();
        IsoPathIssues = sections[Section.IsoPath].ToList();
        IsoLabelIssues = sections[Section.IsoLabel].ToList();
        IsoIssues = sections[Section.Iso].ToList();

        var final = _analysis.FinalImage;
        foreach (var row in Editions)
        {
            row.IsProcessed = _analysis.ProcessedEditions.Contains(row.Index);
            var finalIndex = final?.FinalIndexOf(row.Index);
            row.IsRemoved = final is not null && !row.IsMissing && finalIndex is null;
            row.ResultText = row.IsMissing
                ? "Absente de la source"
                : final is null
                    ? string.Empty
                    : finalIndex is null
                        ? "Supprimée"
                        : finalIndex == row.Index ? $"N° {row.Index}" : $"Devient le n° {finalIndex}";
        }
    }

    /// <summary>
    /// Les informations simples sont déjà données par les textes de la page (renumérotation, format, certificat) : seuls les
    /// avertissements et les erreurs sont listés, ainsi que l'adaptation du démarrage à ARM64.
    /// </summary>
    private static bool IsShown(ValidationIssue issue) =>
        issue.Severity >= IssueSeverity.Warning || issue.Code == MediaIssues.Arm64UefiOnly;

    private enum Section
    {
        Editions,
        Image,
        IsoPath,
        IsoLabel,
        Iso,
    }

    private static Section SectionOf(ValidationIssue issue)
    {
        var path = issue.Path ?? string.Empty;
        if (StartsWith("output.renames") || StartsWith("output.removeOther"))
        {
            return Section.Editions;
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
        OnPropertyChanged(nameof(EditionsNote));
        OnPropertyChanged(nameof(HasRenames));
        OnPropertyChanged(nameof(RenameNote));
        OnPropertyChanged(nameof(EditionIssues));
        OnPropertyChanged(nameof(ImageIssues));
        OnPropertyChanged(nameof(IsoIssues));
        OnPropertyChanged(nameof(CompressionDescription));
        OnPropertyChanged(nameof(FinalImagePath));
        OnPropertyChanged(nameof(FinalImageNote));
        OnPropertyChanged(nameof(ResolvedIsoPath));
        OnPropertyChanged(nameof(IsoPathError));
        OnPropertyChanged(nameof(IsoPathIssues));
        OnPropertyChanged(nameof(IsoLabelError));
        OnPropertyChanged(nameof(IsoLabelIssues));
        OnPropertyChanged(nameof(EffectiveIsoLabel));
        OnPropertyChanged(nameof(IsoBootModeDescription));
        OnPropertyChanged(nameof(IsoBootCertificateDescription));
    }
}
