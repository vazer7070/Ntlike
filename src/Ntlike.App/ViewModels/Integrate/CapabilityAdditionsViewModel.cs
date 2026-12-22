using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Ntlike.App.Services;
using Ntlike.App.Services.Integrate;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Imaging;
using Ntlike.Core.Presets;
using Ntlike.Core.Unattend;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Integrate;

/// <summary>
/// Capacités (fonctionnalités à la demande) à ajouter : liste à cocher (capacités de l'image montée, ou suggestions), identités
/// libres et dossier source.
/// </summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Integrate.CapabilityAdditionsView</c>.</remarks>
public sealed partial class CapabilityAdditionsViewModel : ObservableObject
{
    private const string FallbackLanguage = "fr-FR";

    /// <summary>Code du validateur : capacité à la fois ajoutée et supprimée.</summary>
    private const string ConflictCode = "NTL-COMP-111";

    private readonly ProjectSession _session;
    private readonly Action _changed;
    private readonly DeferredAction _refresh;
    private IReadOnlyList<CapabilityInfo>? _imageCapabilities;
    private IReadOnlyList<(string Entry, ValidationIssue Issue)> _analysisIssues = [];
    private string? _chosenLanguage;

    /// <param name="changed">Appelé après chaque modification du preset.</param>
    public CapabilityAdditionsViewModel(ProjectSession session, IDialogService dialogs, IMessenger messenger, BusyService busy, ActivityLog log, Action changed)
    {
        _session = session;
        _changed = changed;
        _refresh = new DeferredAction(RefreshChecks);
        Image = new ImageReadingViewModel(
            session,
            messenger,
            busy,
            log,
            "des capacités",
            "Aucune édition montée : voici les capacités les plus demandées. Montez une édition sur la page « Source » pour voir toutes celles que cette version de Windows accepte.",
            async (image, refresh, cancellationToken) =>
            {
                var capabilities = await session.Contents.GetCapabilitiesAsync(image, refresh, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                Show(capabilities.Where(c => !string.IsNullOrWhiteSpace(c.Name)).ToList());
            },
            () => Show(null));
        Checklist = new ChecklistViewModel
        {
            DetailHeader = "Identité",
            EmptyText = "Aucune capacité à ajouter à cette image.",
        };
        Checklist.ItemChanged += OnItemChanged;
        Identities = new StringListEditorViewModel(() => Options.AddCapabilities, OnIdentitiesChanged, CapabilityNames.Validate)
        {
            Hint = "Autre capacité : identité exacte, comme OpenSSH.Server~~~~0.0.1.0 ou Language.Basic~~~de-DE~0.0.1.0.",
            EmptyText = "Aucune capacité à ajouter.",
        };
        Source = new PathFieldViewModel(
            () => Options.CapabilitySource,
            value => Options.CapabilitySource = value,
            changed,
            dialogs,
            () => IntegrationPaths.FromSession(session))
        {
            Label = "Dossier source des capacités",
            Placeholder = $@"ex. E:\{AdditionsAnalyzer.SourceFolderName}",
            AllowFolder = true,
        };
        Reload();
    }

    /// <summary>Lecture de l'image montée.</summary>
    public ImageReadingViewModel Image { get; }

    /// <summary>Capacités absentes de l'image (ou suggestions) ; cochées = à ajouter.</summary>
    public ChecklistViewModel Checklist { get; }

    /// <summary>Identités à ajouter (contenu du preset).</summary>
    public StringListEditorViewModel Identities { get; }

    /// <summary>Remarques sur les capacités demandées.</summary>
    public IssueListViewModel Issues { get; } = new();

    public PathFieldViewModel Source { get; }

    public IssueListViewModel SourceIssues { get; } = new();

    /// <summary>Le dossier indiqué contient le dossier attendu : chemin à choisir, ou null.</summary>
    [ObservableProperty]
    private string? _suggestedSource;

    /// <summary>Langues proposées pour les composants linguistiques.</summary>
    [ObservableProperty]
    private IReadOnlyList<Choice<string>> _languages = [];

    /// <summary>Langue des composants linguistiques affichés : celle de l'édition tant que l'utilisateur n'en choisit pas une autre.</summary>
    public string Language
    {
        get => _chosenLanguage ?? DefaultLanguage;
        set
        {
            // Une liste déroulante propose null quand ses éléments changent.
            if (!string.IsNullOrWhiteSpace(value) && value != Language)
            {
                _chosenLanguage = value;
                OnPropertyChanged();
                BuildItems();
            }
        }
    }

    /// <summary>N'utilise pas Windows Update pour obtenir les fichiers (réglage commun aux fonctionnalités).</summary>
    public bool LimitAccess
    {
        get => Options.LimitAccess;
        set
        {
            if (Options.LimitAccess != value)
            {
                Options.LimitAccess = value;
                OnPropertyChanged();
                _changed();
            }
        }
    }

    private FeatureOptions Options => _session.Preset.Features;

    private WimImageInfo? Edition => _session.Mounted?.Info ?? _session.SelectedEdition;

    private string DefaultLanguage =>
        new[] { Edition?.DefaultLanguage, Edition?.Languages.FirstOrDefault(), _session.Preset.Unattend.UILanguage }
            .FirstOrDefault(l => !string.IsNullOrWhiteSpace(l))?.Trim() ?? FallbackLanguage;

    /// <summary>Relit le preset et l'édition choisie.</summary>
    internal void Reload()
    {
        _analysisIssues = [];
        SuggestedSource = null;
        SourceIssues.Set([]);
        Source.Reload();
        OnPropertyChanged(nameof(LimitAccess));
        BuildItems();
    }

    /// <summary>Affiche le résultat de l'analyse (remarques du moteur, dossier source).</summary>
    internal void ApplyAnalysis(AdditionsAnalysis analysis)
    {
        _analysisIssues = Options.AddCapabilities.Zip(analysis.Capabilities).SelectMany(x => x.Second.Select(issue => (x.First ?? string.Empty, issue))).ToList();
        SuggestedSource = analysis.SuggestedSource;
        SourceIssues.Set(SourceFinding(analysis) is { } finding ? [finding] : []);
        RefreshChecks();
    }

    /// <summary>Choisit le dossier des paquets à la place de la racine du support.</summary>
    [RelayCommand]
    private void UseSuggestedSource()
    {
        if (SuggestedSource is { } folder)
        {
            Source.Text = folder;
        }
    }

    private void Show(IReadOnlyList<CapabilityInfo>? capabilities)
    {
        if (capabilities is null && _imageCapabilities is null)
        {
            return;
        }

        _imageCapabilities = capabilities;
        BuildItems();
    }

    /// <summary>Capacités demandées par le preset, telles que la construction les comprendra.</summary>
    private HashSet<string> Requested() =>
        Options.AddCapabilities.Select(CapabilityNames.Complete).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Recrée la liste : capacités que l'image n'a pas (ou suggestions), dans la langue choisie, puis autres capacités demandées.</summary>
    private void BuildItems()
    {
        BuildLanguages();
        var requested = Requested();
        var items = _imageCapabilities is { } capabilities
            ? capabilities
                .Where(c => requested.Contains(c.Name.Trim()) || (!IsInstalled(c.State) && IsShown(c.Name)))
                .Select(c => CreateItem(c.Name.Trim(), CapabilityNames.Describe(c.Name)))
                .ToList()
            : CapabilityNames.Suggest(Edition, Language).Select(s => CreateItem(s.Identity, s.Description)).ToList();
        items.AddRange(requested.Where(r => !items.Any(i => i.Id.Equals(r, StringComparison.OrdinalIgnoreCase))).Select(r => CreateItem(r, CapabilityNames.Describe(r))).ToList());
        Checklist.SetItems(items
            .DistinctBy(i => i.Id, StringComparer.OrdinalIgnoreCase)
            .OrderBy(i => i.Category, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase));
        RefreshChecks();
    }

    private void BuildLanguages()
    {
        // Une image connaît toutes les langues de sa version de Windows ; à défaut, celles des supports d'installation.
        var listed = (_imageCapabilities ?? []).Select(c => CapabilityIdentity.Parse(c.Name)).Where(i => i.IsLanguageFeature).Select(i => i.Language).ToList();
        var choices = (listed.Count > 0 ? listed : LocaleCatalog.DisplayLanguages.Select(l => l.Tag))
            .Append(Language)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(tag => new Choice<string>(tag, LocaleCatalog.Find(tag) is { } locale ? $"{locale.Name} – {locale.Tag}" : tag))
            .OrderBy(c => c.Label, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        if (!choices.SequenceEqual(Languages))
        {
            Languages = choices;
        }

        OnPropertyChanged(nameof(Language));
    }

    private bool IsShown(string identity) =>
        CapabilityIdentity.Parse(identity) is var parsed && (!parsed.IsLanguageFeature || parsed.Language.Equals(Language, StringComparison.OrdinalIgnoreCase));

    private static bool IsInstalled(InstallState state) => state is InstallState.Installed or InstallState.InstallPending or InstallState.PartiallyInstalled;

    private static ChecklistItem CreateItem(string identity, CapabilityDescription? description)
    {
        var parsed = CapabilityIdentity.Parse(identity);
        var name = description?.Name ?? parsed.Name;
        return new ChecklistItem(identity, parsed.IsLanguageFeature ? $"{name} ({parsed.Language})" : name)
        {
            Category = description?.Category ?? CapabilityNames.Other,
            Description = description?.Description,
            Notes = description?.Notes,
            Detail = identity,
        };
    }

    private void OnItemChanged(object? sender, ChecklistItemChangedEventArgs e)
    {
        var requested = Options.AddCapabilities;
        if (!e.IsChecked)
        {
            requested.RemoveAll(entry => e.Item.Id.Equals(CapabilityNames.Complete(entry), StringComparison.OrdinalIgnoreCase));
        }
        else if (!Requested().Contains(e.Item.Id))
        {
            requested.Add(e.Item.Id);
        }

        _changed();
        _refresh.Request();
    }

    /// <summary>La liste des identités a été modifiée directement : de nouvelles lignes peuvent apparaître.</summary>
    private void OnIdentitiesChanged()
    {
        _changed();
        BuildItems();
    }

    private void RefreshChecks()
    {
        if (!Identities.Items.SequenceEqual(Options.AddCapabilities))
        {
            Identities.Reload();
        }

        var requested = Requested();
        Checklist.SetChecked(item => requested.Contains(item.Id));
        var conflicts = AnalysisIssues().Where(i => i.Issue.Code == ConflictCode).Select(i => CapabilityNames.Complete(i.Entry)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var item in Checklist.AllItems)
        {
            item.StatusNote = !item.IsChecked ? null
                : conflicts.Contains(item.Id) ? "Aussi supprimée par le preset"
                : FindInImage(item.Id) is { } known && IsInstalled(known.State) ? "Déjà dans l'image : rien ne changera"
                : IsUnknownToImage(item.Id) ? "Inconnue de l'image montée"
                : MissingDependencies(item.Id, requested) is { Count: > 0 } missing ? $"Nécessite aussi : {string.Join(", ", missing.Select(DisplayName))}"
                : null;
        }

        Issues.Set(Describe(requested));
    }

    private IEnumerable<IssueLine> Describe(HashSet<string> requested)
    {
        foreach (var (_, issue) in AnalysisIssues())
        {
            yield return IssueLine.From(issue);
        }

        foreach (var identity in requested)
        {
            if (IsUnknownToImage(identity))
            {
                yield return new IssueLine(IssueSeverity.Warning, $"{identity} n'est pas proposée par l'image montée : l'ajout risque d'échouer. Vérifiez l'identité et l'édition.");
            }

            if (MissingDependencies(identity, requested) is { Count: > 0 } missing)
            {
                yield return new IssueLine(
                    IssueSeverity.Warning,
                    $"{DisplayName(identity)} dépend de {string.Join(" et de ", missing.Select(DisplayName))}, que l'image n'a pas : ajoutez aussi {(missing.Count > 1 ? "ces capacités" : "cette capacité")}.");
            }
        }

        if (_imageCapabilities is null && IsHomeEdition && requested.Any(CapabilityNames.IsRemoteAdministration))
        {
            yield return new IssueLine(IssueSeverity.Warning, $"Les outils d'administration à distance n'existent pas pour l'édition choisie ({Edition!.Name}).");
        }
    }

    private bool IsHomeEdition => Edition?.EditionId?.StartsWith("Core", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>Remarques de la dernière analyse sur les entrées qui sont toujours dans le preset.</summary>
    private IEnumerable<(string Entry, ValidationIssue Issue)> AnalysisIssues() =>
        _analysisIssues.Where(i => Options.AddCapabilities.Any(entry => (entry ?? string.Empty) == i.Entry));

    private CapabilityInfo? FindInImage(string identity) =>
        _imageCapabilities?.FirstOrDefault(c => c.Name.Trim().Equals(identity, StringComparison.OrdinalIgnoreCase));

    private bool IsUnknownToImage(string identity) => _imageCapabilities is not null && FindInImage(identity) is null;

    /// <summary>Composants de langue nécessaires, ni demandés ni présents dans l'image. Vide si l'on ne sait pas.</summary>
    private List<string> MissingDependencies(string identity, HashSet<string> requested) =>
        CapabilityNames.Dependencies(identity).Where(d => !requested.Contains(d) && !IsPresent(d)).ToList();

    /// <summary>L'image contient déjà ce composant de langue. Sans image montée, une édition est supposée complète dans ses langues.</summary>
    private bool IsPresent(string identity) => _imageCapabilities is not null
        ? FindInImage(identity) is { } known && IsInstalled(known.State)
        : Edition is not { Languages.Count: > 0 } edition || edition.Languages.Contains(CapabilityIdentity.Parse(identity).Language, StringComparer.OrdinalIgnoreCase);

    private static string DisplayName(string identity)
    {
        var parsed = CapabilityIdentity.Parse(identity);
        var name = CapabilityNames.Describe(identity)?.Name ?? parsed.Name;
        return parsed.IsLanguageFeature ? $"« {name} ({parsed.Language}) »" : $"« {name} »";
    }

    private IssueLine? SourceFinding(AdditionsAnalysis analysis)
    {
        var isNeeded = Options.AddCapabilities.Count > 0;
        return analysis.Source switch
        {
            SourceFolderState.Empty when isNeeded => new(
                IssueSeverity.Warning,
                "Sans dossier source, l'ajout échoue généralement (erreur 0x800F081F) : l'image ne contient pas les fichiers de ces capacités."),
            SourceFolderState.MediaNotOpen => new(IssueSeverity.Info, "Aucun support n'est ouvert : le dossier source sera vérifié plus tard."),
            SourceFolderState.NoMedia => new(IssueSeverity.Warning, "La source choisie est un fichier image seul, sans support : indiquez le chemin complet du dossier."),
            SourceFolderState.Missing => new(IssueSeverity.Warning, "Dossier source introuvable sur cet ordinateur."),
            SourceFolderState.WithoutPackages when analysis.SuggestedSource is not null => new(
                IssueSeverity.Warning,
                $"C'est la racine du support : les paquets sont dans son dossier {AdditionsAnalyzer.SourceFolderName}."),
            SourceFolderState.WithoutPackages => new(IssueSeverity.Warning, "Ce dossier ne contient aucun paquet de capacité (.cab)."),
            _ => null,
        };
    }
}
