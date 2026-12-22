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
/// Capacités (fonctionnalités à la demande) à ajouter : capacités de l'image montée ou du catalogue, identités libres et dossier
/// source.
/// </summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Integrate.CapabilityAdditionsView</c>.</remarks>
public sealed partial class CapabilityAdditionsViewModel : ObservableObject
{
    private const string FallbackLanguage = "fr-FR";

    /// <summary>Code du validateur : capacité à la fois ajoutée et supprimée.</summary>
    private const string ConflictCode = "NTL-COMP-111";

    private readonly ProjectSession _session;
    private readonly Action _changed;
    private IReadOnlyList<CapabilityInfo>? _imageCapabilities;
    private IReadOnlyList<(string Entry, ValidationIssue Issue)> _analysisIssues = [];
    private string? _chosenLanguage;

    /// <param name="changed">Appelé après chaque modification du preset.</param>
    public CapabilityAdditionsViewModel(ProjectSession session, IDialogService dialogs, IMessenger messenger, BusyService busy, ActivityLog log, Action changed)
    {
        _session = session;
        _changed = changed;
        Image = new ImageReadingViewModel(
            session,
            messenger,
            busy,
            log,
            "des capacités",
            async (image, refresh, cancellationToken) =>
            {
                var capabilities = await session.Contents.GetCapabilitiesAsync(image, refresh, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                Show(capabilities.Where(c => !string.IsNullOrWhiteSpace(c.Name)).ToList());
            },
            () => Show(null));
        List = new ContentListViewModel(Apply, "Toutes les catégories")
        {
            Filters =
            [
                new(ContentFilter.All, "Toutes"),
                new(ContentFilter.Added, "À ajouter"),
                new(ContentFilter.Present, "Présentes"),
                new(ContentFilter.Absent, "Absentes"),
                new(ContentFilter.Attention, "À vérifier"),
            ],
            EmptyText = "Aucune capacité",
        };
        Identities = new StringListEditorViewModel(() => Options.AddCapabilities, OnIdentitiesChanged, CapabilityNames.Validate) { EmptyText = "Aucune identité" };
        Source = new PathFieldViewModel(
            () => Options.CapabilitySource,
            value => Options.CapabilitySource = value,
            changed,
            dialogs,
            () => IntegrationPaths.FromSession(session))
        {
            Label = "Dossier source",
            Placeholder = $@"E:\{AdditionsAnalyzer.SourceFolderName}",
            AllowFolder = true,
        };
        Reload();
    }

    /// <summary>Lecture de l'image montée.</summary>
    public ImageReadingViewModel Image { get; }

    /// <summary>Capacités de l'image montée ou du catalogue, et identités du preset qui n'y sont pas.</summary>
    public ContentListViewModel List { get; }

    /// <summary>Identités à ajouter (contenu du preset).</summary>
    public StringListEditorViewModel Identities { get; }

    /// <summary>« 60 capacités, 2 à ajouter ».</summary>
    [ObservableProperty]
    private string _summary = string.Empty;

    /// <summary>Affiche les identités, le dossier source et les options.</summary>
    [ObservableProperty]
    private bool _showsOptions;

    public PathFieldViewModel Source { get; }

    public IssueListViewModel SourceIssues { get; } = new();

    /// <summary>Le dossier indiqué contient le dossier attendu : chemin à choisir, ou null.</summary>
    [ObservableProperty]
    private string? _suggestedSource;

    /// <summary>Langues proposées pour les composants linguistiques.</summary>
    [ObservableProperty]
    private IReadOnlyList<Choice<string>> _languages = [];

    /// <summary>
    /// Langue des composants linguistiques affichés (vide = toutes) : celle de l'édition tant que l'utilisateur n'en choisit pas une
    /// autre.
    /// </summary>
    public string Language
    {
        get => _chosenLanguage ?? DefaultLanguage;
        set
        {
            // Une liste déroulante propose null quand ses éléments changent.
            if (value is not null && value != Language)
            {
                _chosenLanguage = value;
                OnPropertyChanged();
                BuildRows();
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
        BuildRows();
    }

    /// <summary>Affiche le résultat de l'analyse (remarques du moteur, dossier source).</summary>
    internal void ApplyAnalysis(AdditionsAnalysis analysis)
    {
        _analysisIssues = Options.AddCapabilities.Zip(analysis.Capabilities).SelectMany(x => x.Second.Select(issue => (x.First ?? string.Empty, issue))).ToList();
        SuggestedSource = analysis.SuggestedSource;
        SourceIssues.Set(SourceFinding(analysis) is { } finding ? [finding] : []);
        ShowsOptions |= SourceIssues.Highest >= IssueSeverity.Warning;
        RefreshChoices();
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
        BuildRows();
    }

    /// <summary>Capacités demandées par le preset, telles que la construction les comprendra ; une entrée inutilisable reste telle quelle.</summary>
    private HashSet<string> Requested() =>
        Options.AddCapabilities.Where(e => !string.IsNullOrWhiteSpace(e)).Select(e => CapabilityNames.Complete(e) ?? e.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Recrée la liste : capacités de l'image (ou du catalogue) dans la langue choisie, puis autres capacités demandées.</summary>
    private void BuildRows()
    {
        BuildLanguages();
        var requested = Requested();
        var rows = _imageCapabilities is { } capabilities
            ? capabilities.Where(c => requested.Contains(c.Name.Trim()) || IsShown(c.Name)).Select(c => CreateRow(c.Name.Trim(), CapabilityNames.Describe(c.Name), c.State)).ToList()
            : (Language.Length > 0 ? [Language] : LocaleCatalog.DisplayLanguages.Select(l => l.Tag))
                .SelectMany(language => CapabilityNames.Suggest(Edition, language))
                .Select(s => CreateRow(s.Identity, s.Description, null))
                .ToList();
        rows.AddRange(requested.Where(r => !rows.Any(i => i.Id.Equals(r, StringComparison.OrdinalIgnoreCase))).Select(r => CreateRow(r, CapabilityNames.Describe(r), null)).ToList());
        rows = rows
            .DistinctBy(i => i.Id, StringComparer.OrdinalIgnoreCase)
            .OrderBy(i => i.Group, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        SetChoices(rows);
        List.SetRows(rows);
        ShowCounts();
    }

    private void BuildLanguages()
    {
        // Une image connaît toutes les langues de sa version de Windows ; à défaut, celles des supports d'installation.
        var listed = (_imageCapabilities ?? []).Select(c => CapabilityIdentity.Parse(c.Name)).Where(i => i.IsLanguageFeature).Select(i => i.Language).ToList();
        var choices = (listed.Count > 0 ? listed : LocaleCatalog.DisplayLanguages.Select(l => l.Tag))
            .Append(Language)
            .Where(tag => tag.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(tag => new Choice<string>(tag, LocaleCatalog.Find(tag) is { } locale ? $"{locale.Name} – {locale.Tag}" : tag))
            .OrderBy(c => c.Label, StringComparer.CurrentCultureIgnoreCase)
            .Prepend(new Choice<string>(string.Empty, "Toutes les langues"))
            .ToList();
        if (!choices.SequenceEqual(Languages))
        {
            Languages = choices;
        }

        OnPropertyChanged(nameof(Language));
    }

    private bool IsShown(string identity) =>
        CapabilityIdentity.Parse(identity) is var parsed && (Language.Length == 0 || !parsed.IsLanguageFeature || parsed.Language.Equals(Language, StringComparison.OrdinalIgnoreCase));

    private static bool IsInstalled(InstallState state) => state is InstallState.Installed or InstallState.InstallPending or InstallState.PartiallyInstalled;

    private ContentRow CreateRow(string identity, CapabilityDescription? description, InstallState? state)
    {
        var parsed = CapabilityIdentity.Parse(identity);
        var name = description?.Name ?? parsed.Name;
        return new ContentRow([identity, parsed.Name], parsed.IsLanguageFeature ? $"{name} ({parsed.Language})" : name)
        {
            Caption = identity,
            Group = description?.Category ?? CapabilityNames.Other,
            State = state is null ? (_imageCapabilities is null ? null : "Inconnue") : IsInstalled(state.Value) ? "Présente" : "Absente",
            IsPresent = state is { } known && IsInstalled(known),
            Description = string.Join(Environment.NewLine, new[] { description?.Description, description?.Notes }.OfType<string>()),
        };
    }

    private void Apply(IReadOnlyList<ContentRow> rows, RowAction action)
    {
        foreach (var row in rows)
        {
            if (action != RowAction.Add)
            {
                Options.AddCapabilities.RemoveAll(e => row.Id.Equals(CapabilityNames.Complete(e) ?? e?.Trim(), StringComparison.OrdinalIgnoreCase));
                continue;
            }

            if (!Requested().Contains(row.Id))
            {
                Options.AddCapabilities.Add(row.Id);
            }

            // Ajoutée ici : elle n'est plus à retirer.
            PatternEditing.Exclude(Removals, row.Names);
        }

        _changed();
        RefreshChoices();
    }

    private List<string> Removals => _session.Preset.Components.RemoveCapabilities;

    /// <summary>La liste des identités a été modifiée directement : de nouvelles lignes peuvent apparaître.</summary>
    private void OnIdentitiesChanged()
    {
        _changed();
        BuildRows();
    }

    private void RefreshChoices()
    {
        if (!Identities.Items.SequenceEqual(Options.AddCapabilities))
        {
            Identities.Reload();
        }

        SetChoices(List.AllRows);
        List.Refresh();
        ShowCounts();
    }

    private void ShowCounts()
    {
        var rows = List.AllRows;
        var added = rows.Count(r => r.IsAdded == true);
        Summary = IntegrationText.Count(rows.Count, "capacité") + (added > 0 ? $", {added} à ajouter" : string.Empty);
    }

    private void SetChoices(IReadOnlyList<ContentRow> rows)
    {
        var requested = Requested();
        var issues = AnalysisIssues().Where(i => i.Issue.Severity >= IssueSeverity.Warning && i.Issue.Code != ConflictCode)
            .ToLookup(i => CapabilityNames.Complete(i.Entry) ?? i.Entry.Trim(), i => IssueLine.From(i.Issue).Message, StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
        {
            var isAdded = requested.Contains(row.Id);
            var hit = PatternEditing.Find(Removals, row.Names);
            (row.Choice, row.ChoiceText) = (isAdded, hit.State == PatternState.Matched) switch
            {
                (true, true) => (RowChoice.Conflict, "Ajoutée et retirée"),
                (true, false) => (RowChoice.Added, "À ajouter"),
                (false, true) => (RowChoice.Removed, "À retirer"),
                _ => (RowChoice.None, (string?)null),
            };
            row.ChoiceDetail = hit.State == PatternState.Matched ? hit.Pattern : null;
            row.Warning = !isAdded ? null
                : row.Choice == RowChoice.Conflict ? $"Aussi retirée par le motif {hit.Pattern}."
                : issues[row.Id].FirstOrDefault() ?? Describe(row.Id, requested);
        }
    }

    /// <summary>Problème d'une capacité demandée, ou null.</summary>
    private string? Describe(string identity, HashSet<string> requested) =>
        CapabilityNames.Complete(identity) is null ? "Identité complète attendue (Nom~~~~0.0.1.0)."
        : IsUnknownToImage(identity) ? "Inconnue de l'image : l'ajout risque d'échouer."
        : MissingDependencies(identity, requested) is { Count: > 0 } missing ? $"Nécessite aussi {string.Join(" et ", missing.Select(DisplayName))}."
        : _imageCapabilities is null && IsHomeEdition && CapabilityNames.IsRemoteAdministration(identity) ? $"N'existe pas pour {Edition!.Name}."
        : null;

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
        var severity = isNeeded ? IssueSeverity.Warning : IssueSeverity.Info;
        return analysis.Source switch
        {
            SourceFolderState.Empty when isNeeded => new(IssueSeverity.Warning, "Sans dossier source, l'ajout échoue en général (0x800F081F)."),
            SourceFolderState.NoMedia => new(severity, "La source n'est pas un support complet : indiquez un autre dossier."),
            SourceFolderState.Missing => new(severity, "Dossier source introuvable."),
            SourceFolderState.WithoutPackages when analysis.SuggestedSource is not null => new(severity, $"Les paquets sont dans le dossier {AdditionsAnalyzer.SourceFolderName}."),
            SourceFolderState.WithoutPackages => new(severity, "Aucun paquet .cab dans ce dossier."),
            _ => null,
        };
    }
}
