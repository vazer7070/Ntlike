using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Ntlike.App.Messages;
using Ntlike.App.Services;
using Ntlike.App.Services.Integrate;
using Ntlike.App.ViewModels.Integrate;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Catalog;
using Ntlike.Core.Components;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Pages;

/// <summary>
/// Fonctionnalités facultatives de Windows (image montée ou catalogue) : à activer (<c>features.enableFeatures</c>), à désactiver
/// (<c>components.disableFeatures</c>) ; dossier source et options.
/// </summary>
public sealed partial class FeaturesViewModel : PageViewModel
{
    /// <summary>Paquet de .NET Framework 3.5 dans <c>sources\sxs</c>.</summary>
    private const string NetFx3Package = "*netfx3*.cab";

    /// <summary>Première build sans la fonctionnalité .NET Framework 3.5.</summary>
    private const int NetFx3InstallerBuild = 28000;

    private const string SysmonFeature = "Sysmon";

    private readonly IDialogService _dialogs;
    private readonly IPlanInputs _inputs;
    private readonly ActivityLog _log;
    private readonly LatestTask _sourceCheck = new();
    private readonly Dictionary<string, ContentRow> _parents = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<FeatureInfo>? _imageFeatures;
    private IReadOnlyList<IssueLine> _sourceFindings = [];
    private bool _isActive;

    public FeaturesViewModel(ProjectSession session, IDialogService dialogs, IMessenger messenger, IPlanInputs inputs, BusyService busy, ActivityLog log)
        : base(session)
    {
        _dialogs = dialogs;
        _inputs = inputs;
        _log = log;
        List = new ContentListViewModel(Apply, "Toutes les catégories")
        {
            Filters = ListFilters.With(
            [
                new(ContentFilter.All, "Toutes"),
                new(ContentFilter.Present, "Activées"),
                new(ContentFilter.Absent, "Désactivées"),
                new(ContentFilter.Attention, "À vérifier"),
            ], ContentFilter.Changed, ContentFilter.Favorites, ContentFilter.Different, isFeminine: true),
            Favorites = session.Favorites["features"],
            EmptyText = "Aucune fonctionnalité",
        };
        Image = new ImageReadingViewModel(
            session,
            messenger,
            busy,
            log,
            "des fonctionnalités",
            async (image, refresh, cancellationToken) =>
            {
                var features = await session.Contents.GetFeaturesAsync(image, refresh, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                ShowImage(features.Where(f => !string.IsNullOrWhiteSpace(f.Name)).ToList());
            },
            () => ShowImage(null));
        Source = new PathFieldViewModel(
            () => session.Preset.Features.FeatureSource,
            value => session.Preset.Features.FeatureSource = value,
            SourceEdited,
            dialogs,
            () => IntegrationPaths.FromSession(session))
        {
            Label = "Dossier source",
            Placeholder = FeatureOptionsDefaults.FeatureSource,
            AllowFolder = true,
        };
        Source.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PathFieldViewModel.Text))
            {
                OnPropertyChanged(nameof(UsesDefaultSource));
            }
        };
        NetFx3Installer = new PathFieldViewModel(
            () => session.Preset.Features.NetFx3Installer,
            value => session.Preset.Features.NetFx3Installer = value,
            session.MarkDirty,
            dialogs,
            () => IntegrationPaths.FromSession(session))
        {
            Label = "Programme .NET Framework 3.5",
            FileFilter = "Programmes (*.exe)|*.exe|Tous les fichiers (*.*)|*.*",
        };
        SysmonConfiguration = new PathFieldViewModel(
            () => session.Preset.Features.SysmonConfiguration,
            value => session.Preset.Features.SysmonConfiguration = value,
            session.MarkDirty,
            dialogs,
            () => IntegrationPaths.FromSession(session))
        {
            Label = "Configuration de Sysmon",
            Placeholder = "Configuration d'origine",
            FileFilter = "Fichiers XML (*.xml)|*.xml|Tous les fichiers (*.*)|*.*",
        };
        EnableNames = new StringListEditorViewModel(() => session.Preset.Features.EnableFeatures, ListsEdited, ValidateName)
        {
            EmptyText = "Aucun nom",
        };
        DisablePatterns = new StringListEditorViewModel(() => session.Preset.Components.DisableFeatures, ListsEdited, PatternEditing.Validate)
        {
            EmptyText = "Aucun motif",
        };
        Load();
        ReloadWithPreset(() =>
        {
            Load();
            CheckSourceIfActive();
        });
        session.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(ProjectSession.PresetPath) or nameof(ProjectSession.MediaRoot):
                    Source.Reload();
                    CheckSourceIfActive();
                    break;
                case nameof(ProjectSession.SelectedEdition):
                    BuildRows();
                    break;
                case nameof(ProjectSession.Mounted) when _isActive:
                    Image.LoadAsync();
                    break;
            }
        };
        messenger.Register<FeaturesViewModel, ImageContentsChanged>(this, static (page, _) =>
        {
            if (page._isActive)
            {
                page.Image.LoadAsync();
            }
        });
    }

    public override string Title => "Fonctionnalités";

    public override string Glyph => "\uE71D";

    public override NavGroup Group => NavGroup.Integrate;

    public override int Order => 30;

    /// <summary>Délai avant la vérification du dossier source pendant une saisie (nul dans les tests).</summary>
    internal TimeSpan CheckDelay { get; set; } = TimeSpan.FromMilliseconds(300);

    /// <summary>Fin de la vérification en cours.</summary>
    internal Task SourceCheck => _sourceCheck.Completion;

    /// <summary>Lecture de l'image montée.</summary>
    public ImageReadingViewModel Image { get; }

    /// <summary>Fonctionnalités de l'image montée ou du catalogue, et noms du preset qui n'y sont pas.</summary>
    public ContentListViewModel List { get; }

    /// <summary>« 134 fonctionnalités, 2 à activer, 3 à désactiver ».</summary>
    [ObservableProperty]
    private string _summary = string.Empty;

    /// <summary>Motifs sans effet, ou null.</summary>
    [ObservableProperty]
    private string? _notice;

    /// <summary>Affiche le dossier source et les options.</summary>
    [ObservableProperty]
    private bool _showsOptions;

    /// <summary>Dossier des fichiers des fonctionnalités.</summary>
    public PathFieldViewModel Source { get; }

    /// <summary>Programme de Microsoft qui installe .NET Framework 3.5 au premier démarrage : Windows ne l'a plus depuis la build 28000.</summary>
    public PathFieldViewModel NetFx3Installer { get; }

    /// <summary>L'image demande ce programme, ou le preset le nomme.</summary>
    public bool ShowsNetFx3Installer => Build is >= NetFx3InstallerBuild || !string.IsNullOrWhiteSpace(Options.NetFx3Installer);

    /// <summary>Fichier XML de Sysmon.</summary>
    public PathFieldViewModel SysmonConfiguration { get; }

    /// <summary>Le preset active Sysmon, ou le règle déjà.</summary>
    public bool ShowsSysmon => Options.StartSysmon || !string.IsNullOrWhiteSpace(Options.SysmonConfiguration) || EnablesSysmon;

    private bool EnablesSysmon => Options.EnableFeatures.Any(n => SysmonFeature.Equals(n?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>Le dossier source est celui du support (<c>sources\sxs</c>).</summary>
    public bool UsesDefaultSource => WinPath.EqualsPath(IntegrationPaths.Clean(Source.Text), FeatureOptionsDefaults.FeatureSource);

    public IssueListViewModel SourceIssues { get; } = new();

    /// <summary>Noms à activer (contenu du preset).</summary>
    public StringListEditorViewModel EnableNames { get; }

    /// <summary>Noms et motifs à désactiver (contenu du preset).</summary>
    public StringListEditorViewModel DisablePatterns { get; }

    /// <summary>Erreurs des deux listes (validation du preset).</summary>
    public IssueListViewModel ListIssues { get; } = new();

    private FeatureOptions Options => Session.Preset.Features;

    private ComponentOptions Components => Session.Preset.Components;

    private int? Build => (Session.Mounted?.Info ?? Session.SelectedEdition)?.Build;

    public bool LimitAccess
    {
        get => Options.LimitAccess;
        set
        {
            if (Options.LimitAccess != value)
            {
                Options.LimitAccess = value;
                Session.MarkDirty();
                OnPropertyChanged();
            }
        }
    }

    /// <summary>Lance <c>sysmon -i</c> au premier démarrage.</summary>
    public bool StartSysmon
    {
        get => Options.StartSysmon;
        set
        {
            if (Options.StartSysmon != value)
            {
                Options.StartSysmon = value;
                Session.MarkDirty();
                OnPropertyChanged();
                OnPropertyChanged(nameof(ShowsSysmon));
            }
        }
    }

    /// <summary>Retire aussi les fichiers des fonctionnalités désactivées (<c>/Remove</c>).</summary>
    public bool RemoveFeaturePayload
    {
        get => Components.RemoveFeaturePayload;
        set
        {
            if (Components.RemoveFeaturePayload == value)
            {
                return;
            }

            if (value && Session.Settings.ConfirmRiskyRemovals && !_dialogs.Confirm(
                    "Retirer les fichiers des fonctionnalités",
                    "Les réactiver demandera une source d'installation. Continuer ?",
                    isDanger: true))
            {
                OnPropertyChanged();
                return;
            }

            Components.RemoveFeaturePayload = value;
            Session.MarkDirty();
            OnPropertyChanged();
            RefreshChoices();
        }
    }

    public override bool ShowItem(string path, string text) => List.Show(text);

    public override async Task OnActivatedAsync()
    {
        _isActive = true;
        Load();
        await Task.WhenAll(CheckSource(TimeSpan.Zero), Image.LoadAsync());
    }

    public override void OnDeactivated()
    {
        _isActive = false;
        _sourceCheck.Cancel();
        Image.Cancel();
    }

    /// <summary>Reprend le dossier source habituel (<c>sources\sxs</c> du support).</summary>
    [RelayCommand]
    private void UseDefaultSource() => Source.Text = FeatureOptionsDefaults.FeatureSource;

    private void Load()
    {
        Source.Reload();
        NetFx3Installer.Reload();
        SysmonConfiguration.Reload();
        OnPropertyChanged(nameof(StartSysmon));
        EnableNames.Reload();
        DisablePatterns.Reload();
        OnPropertyChanged(nameof(LimitAccess));
        OnPropertyChanged(nameof(RemoveFeaturePayload));
        BuildRows();
    }

    private void ShowImage(IReadOnlyList<FeatureInfo>? features)
    {
        if (features is null && _imageFeatures is null)
        {
            return;
        }

        _imageFeatures = features;
        BuildRows();
    }

    /// <summary>Recrée la liste : image montée ou catalogue, puis noms du preset qui n'y sont pas.</summary>
    private void BuildRows()
    {
        OnPropertyChanged(nameof(ShowsNetFx3Installer));
        OnPropertyChanged(nameof(ShowsSysmon));
        var rows = _imageFeatures is { } features
            ? features.Select(f => CreateRow([f.Name], CatalogMatcher.FindEntry(f), f.State, StateLabel(f.State) ?? f.RawState ?? "Inconnu")).ToList()
            : FeatureCatalog.Default.ForBuild(Build).Select(e => CreateRow(e.NamePatterns, e, UsualState(e), StateLabel(UsualState(e)) ?? "Selon l'édition")).ToList();
        if (_imageFeatures is not null && CatalogMatcher.FindFeature(SysmonFeature) is { } sysmon && ComesWithUpdates(sysmon) && !rows.Any(r => IsNamed(r, SysmonFeature)))
        {
            rows.Add(CreateRow(sysmon.NamePatterns, sysmon, null, "Par les mises à jour"));
        }

        foreach (var name in Options.EnableFeatures.Concat(Components.DisableFeatures.Select(PatternEditing.Bare))
                     .Where(n => !string.IsNullOrWhiteSpace(n) && !Wildcard.HasWildcards(n))
                     .Select(n => n.Trim())
                     .Distinct(StringComparer.OrdinalIgnoreCase)
                     .Where(n => !rows.Any(r => IsNamed(r, n)))
                     .ToList())
        {
            rows.Add(CreateRow([name], CatalogMatcher.FindFeature(name), null, _imageFeatures is null ? "Non répertoriée" : "Absente"));
        }

        _parents.Clear();
        foreach (var row in rows)
        {
            foreach (var child in EntryOf(row)?.Children ?? [])
            {
                _parents[child] = row;
            }
        }

        // Les fonctionnalités décrites d'abord : ce sont les plus utilisées, et les autres n'ont qu'un nom technique.
        SetChoices(rows);
        List.SetRows(rows.OrderBy(r => EntryOf(r) is null).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase));
        RefreshSummary();
    }

    /// <summary>Windows n'a Sysmon qu'avec les mises à jour cumulatives de 2026 : celles du preset l'apportent avant son activation.</summary>
    private bool ComesWithUpdates(FeatureCatalogEntry? entry) =>
        entry is not null && entry.NamePatterns.Contains(SysmonFeature, StringComparer.OrdinalIgnoreCase) && entry.AppliesToBuild(Build)
        && (Session.Preset.Updates.Online.Enabled || Session.Preset.Updates.Packages.Any(p => p.Enabled));

    private static ContentRow CreateRow(IReadOnlyList<string> names, FeatureCatalogEntry? entry, FeatureState? state, string stateText) =>
        new(names, entry?.Name ?? names[0])
        {
            Caption = entry is null ? null : names[0],
            Group = entry?.Category ?? "Autres",
            State = stateText,
            IsPresent = state is FeatureState.Enabled or FeatureState.EnablePending,
            Description = string.Join(Environment.NewLine, new[] { entry?.Description, entry?.Notes }.OfType<string>()),
            Tag = new FeatureTag(entry, state),
        };

    /// <param name="State">État dans l'image, ou état habituel ; null s'il est inconnu.</param>
    private sealed record FeatureTag(FeatureCatalogEntry? Entry, FeatureState? State);

    private static FeatureCatalogEntry? EntryOf(ContentRow row) => ((FeatureTag)row.Tag!).Entry;

    private static FeatureState? StateOf(ContentRow row) => ((FeatureTag)row.Tag!).State;

    private static bool IsNamed(ContentRow row, string? name) => !string.IsNullOrWhiteSpace(name) && row.Names.Contains(name.Trim(), StringComparer.OrdinalIgnoreCase);

    private static FeatureState? UsualState(FeatureCatalogEntry entry) => entry.DefaultState switch
    {
        FeatureDefaultState.Enabled => FeatureState.Enabled,
        FeatureDefaultState.Disabled => FeatureState.Disabled,
        FeatureDefaultState.DisabledWithPayloadRemoved => FeatureState.DisabledWithPayloadRemoved,
        _ => null,
    };

    private static string? StateLabel(FeatureState? state) => state switch
    {
        FeatureState.Enabled => "Activée",
        FeatureState.Disabled => "Désactivée",
        FeatureState.DisabledWithPayloadRemoved => "Sans fichiers",
        FeatureState.EnablePending => "Activation en attente",
        FeatureState.DisablePending => "Désactivation en attente",
        _ => null,
    };

    /// <summary>Écrit un choix : une fonctionnalité n'est jamais à la fois activée et désactivée.</summary>
    private void Apply(IReadOnlyList<ContentRow> rows, RowAction action)
    {
        if (!Confirm(rows, action))
        {
            return;
        }

        foreach (var row in rows)
        {
            if (action != RowAction.Add)
            {
                Options.EnableFeatures.RemoveAll(n => IsNamed(row, n));
            }
            else if (!Options.EnableFeatures.Any(n => IsNamed(row, n)))
            {
                Options.EnableFeatures.Add(row.Id);
            }

            if (action != RowAction.Remove)
            {
                PatternEditing.Exclude(Components.DisableFeatures, row.Names, row.Names.Count);
            }
            else
            {
                PatternEditing.Include(Components.DisableFeatures, row.Names, List.AllRows.Select(r => r.Names), row.Names.Count);
            }
        }

        Session.MarkDirty();
        EnableNames.Reload();
        DisablePatterns.Reload();
        ShowsOptions |= EnablesSysmon && !Options.StartSysmon && rows.Any(r => IsNamed(r, SysmonFeature));
        OnPropertyChanged(nameof(ShowsSysmon));
        RefreshChoices();
        CheckSource(CheckDelay);
    }

    private bool Confirm(IReadOnlyList<ContentRow> rows, RowAction action)
    {
        var risky = !Session.Settings.ConfirmRiskyRemovals ? []
            : rows.Where(r => action switch
                {
                    RowAction.Remove => r.IsRemoved != true && EntryOf(r) is { } entry && (entry.Risk >= RiskLevel.Risky || entry.Protected),
                    RowAction.Add => r.IsAdded != true && IsObsolete(r),
                    _ => false,
                })
                .Select(r => r.Name)
                .ToList();
        return risky.Count == 0
            || _dialogs.Confirm(
                action == RowAction.Remove ? "Désactiver des fonctionnalités" : "Activer des fonctionnalités",
                $"{IntegrationText.Join(risky)}\n\n{(action == RowAction.Remove ? "Windows ou des logiciels peuvent en avoir besoin." : "Fonctionnalité obsolète et peu sûre.")} Continuer ?",
                isDanger: true);
    }

    /// <summary>L'activer affaiblit la sécurité de l'image.</summary>
    private static bool IsObsolete(ContentRow row) => EntryOf(row)?.Tags.Contains("obsolete", StringComparer.OrdinalIgnoreCase) == true;

    /// <summary>Une des deux listes de noms a été modifiée directement.</summary>
    private void ListsEdited()
    {
        Session.MarkDirty();
        BuildRows();
        CheckSource(CheckDelay);
    }

    private void SourceEdited()
    {
        Session.MarkDirty();
        CheckSource(CheckDelay);
    }

    /// <summary>Relit les choix du preset.</summary>
    private void RefreshChoices()
    {
        SetChoices(List.AllRows);
        List.Refresh();
        RefreshSummary();
    }

    private void SetChoices(IReadOnlyList<ContentRow> rows)
    {
        foreach (var row in rows)
        {
            var isEnabled = Options.EnableFeatures.Any(n => IsNamed(row, n));
            var hit = PatternEditing.Find(Components.DisableFeatures, row.Names);
            (row.Choice, row.ChoiceText) = (isEnabled, hit.State) switch
            {
                (true, PatternState.Matched) => (RowChoice.Conflict, "Activée et désactivée"),
                (true, _) => (RowChoice.Added, "À activer"),
                (false, PatternState.Matched) => (RowChoice.Removed, "À désactiver"),
                (false, PatternState.Kept) => (RowChoice.Kept, "Conservée"),
                _ => (RowChoice.None, (string?)null),
            };
            row.ChoiceDetail = hit.Pattern;
        }

        // Une fonctionnalité dépend aussi du choix fait pour celle qui la contient.
        foreach (var row in rows)
        {
            var parent = row.Names.Select(n => _parents.GetValueOrDefault(n)).FirstOrDefault(p => p is { Choice: RowChoice.Removed } && p != row);
            if (row.Choice == RowChoice.None && parent is not null)
            {
                row.ChoiceText = $"Avec {parent.Name}";
            }

            row.Warning = Describe(row, parent);
        }
    }

    private void RefreshSummary()
    {
        var rows = List.AllRows;
        var (on, off) = (rows.Count(r => r.IsAdded == true), rows.Count(r => r.IsRemoved == true));
        Summary = IntegrationText.Count(rows.Count, "fonctionnalité")
            + (on > 0 ? $", {on} à activer" : string.Empty)
            + (off > 0 ? $", {off} à désactiver" : string.Empty);
        Notice = PatternEditing.Unmatched(Components.DisableFeatures, rows.Select(r => r.Names).ToList()) is { Count: > 0 } unmatched
            ? $"Sans effet : {IntegrationText.Join(unmatched)}"
            : null;
        ListIssues.Set(ValidateLists());
    }

    /// <summary>Problème ou risque du choix, ou null.</summary>
    private string? Describe(ContentRow row, ContentRow? disabledParent)
    {
        var entry = EntryOf(row);
        return row.Choice switch
        {
            RowChoice.Conflict => "À la fois activée et désactivée : décochez l'une des deux cases.",
            RowChoice.Added when _imageFeatures is null && entry is not null && !entry.AppliesToBuild(Build) => $"N'existe pas dans la build {Build}.",
            RowChoice.Added when _imageFeatures is not null && StateOf(row) is null && !ComesWithUpdates(entry) => "Absente de l'image : l'activation échouera.",
            RowChoice.Added when IsNamed(row, "NetFx3") && _sourceFindings.FirstOrDefault(f => f.Severity >= IssueSeverity.Warning) is { } finding => finding.Message,
            RowChoice.Added when disabledParent is not null => $"« {disabledParent.Name} », qui la contient, est désactivée.",
            RowChoice.Added when IsObsolete(row) => "Obsolète et peu sûre.",
            RowChoice.Removed when entry is { Protected: true } or { CanDisable: false } => "Windows a besoin de cette fonctionnalité.",
            RowChoice.Removed when entry?.Risk >= RiskLevel.Risky => "Windows ou des logiciels peuvent en avoir besoin.",
            _ => null,
        };
    }

    /// <summary>Validation du moteur, limitée aux deux listes de noms.</summary>
    private IEnumerable<IssueLine> ValidateLists()
    {
        var preset = new Preset
        {
            Features = new FeatureOptions { EnableFeatures = Options.EnableFeatures },
            Components = new ComponentOptions { DisableFeatures = Components.DisableFeatures },
        };
        return PresetValidator.Validate(preset, PresetValidationContexts.FromCatalogs(Session.SelectedEdition))
            .Where(i => i.Path?.StartsWith("features.enableFeatures", StringComparison.Ordinal) == true || i.Path?.StartsWith("components.disableFeatures", StringComparison.Ordinal) == true)
            .Select(IssueLine.From)
            .Concat(Options.EnableFeatures.Where(n => !string.IsNullOrWhiteSpace(n) && Wildcard.HasWildcards(n))
                .Select(n => new IssueLine(IssueSeverity.Error, $"« {n.Trim()} » : nom exact attendu pour une activation.")));
    }

    private static string? ValidateName(string value) =>
        Wildcard.HasWildcards(value) ? "nom exact attendu, sans joker." : PatternEditing.Validate(value);

    private void CheckSourceIfActive()
    {
        if (_isActive)
        {
            CheckSource(TimeSpan.Zero);
        }
    }

    /// <summary>Vérifie le dossier source en arrière-plan (il peut être sur le réseau).</summary>
    private Task CheckSource(TimeSpan delay) => _sourceCheck.Start(async cancellationToken =>
    {
        try
        {
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, cancellationToken);
            }

            if (Source.Error is not null)
            {
                ShowSourceFindings([]);
                return;
            }

            var (text, paths, hasSource) = (Options.FeatureSource, IntegrationPaths.FromSession(Session), Session.SourcePath is not null);
            var needsNetFx3 = ComponentPlanner.EnablesNetFx3(Session.Preset);
            var state = await Task.Run(() => SourceFolder.Inspect(text, paths, hasSource, _inputs, needsNetFx3 ? NetFx3Package : null), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            ShowSourceFindings(SourceFinding(state, needsNetFx3, Options.EnableFeatures.Count > 0) is { } finding ? [finding] : []);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            ShowSourceFindings([new IssueLine(IssueSeverity.Warning, $"Dossier source non vérifié : {ex.Message}")]);
            _log.Warning($"Vérification du dossier source des fonctionnalités impossible : {ex.Message}");
        }
    });

    private void ShowSourceFindings(IReadOnlyList<IssueLine> findings)
    {
        _sourceFindings = findings;
        SourceIssues.Set(findings);
        ShowsOptions |= SourceIssues.Highest >= IssueSeverity.Warning;
        RefreshChoices();
    }

    private static IssueLine? SourceFinding(SourceFolderState state, bool needsNetFx3, bool isUsed)
    {
        var severity = needsNetFx3 ? IssueSeverity.Error : isUsed ? IssueSeverity.Warning : IssueSeverity.Info;
        return state switch
        {
            SourceFolderState.Empty when needsNetFx3 => new(severity, "Dossier source nécessaire à .NET Framework 3.5."),
            SourceFolderState.NoMedia => new(severity, "La source n'est pas un support complet : indiquez le dossier sources\\sxs."),
            SourceFolderState.Missing => new(severity, "Dossier source introuvable."),
            SourceFolderState.WithoutPackages => new(IssueSeverity.Warning, "Paquet de .NET Framework 3.5 absent du dossier source."),
            _ => null,
        };
    }

    /// <summary>Valeurs par défaut du preset, pour les boutons « valeur habituelle ».</summary>
    private static class FeatureOptionsDefaults
    {
        public static string FeatureSource { get; } = new FeatureOptions().FeatureSource ?? string.Empty;
    }
}
