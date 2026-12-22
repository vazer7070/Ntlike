using System.Collections.ObjectModel;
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

/// <summary>Filtre de la liste des fonctionnalités.</summary>
public enum FeatureFilter
{
    All,
    Changed,
    On,
    Off,
}

/// <summary>
/// Fonctionnalités facultatives de Windows : pour chacune, laisser, activer (<c>features.enableFeatures</c>) ou désactiver
/// (<c>components.disableFeatures</c>) ; dossier source et options.
/// </summary>
public sealed partial class FeaturesViewModel : PageViewModel
{
    /// <summary>Paquet de .NET Framework 3.5 dans <c>sources\sxs</c>.</summary>
    private const string NetFx3Package = "*netfx3*.cab";

    private readonly IDialogService _dialogs;
    private readonly IPlanInputs _inputs;
    private readonly ActivityLog _log;
    private readonly LatestTask _sourceCheck = new();
    private readonly Dictionary<string, FeatureItem> _parents = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<FeatureInfo>? _imageFeatures;
    private List<FeatureItem> _all = [];
    private IReadOnlyList<IssueLine> _sourceFindings = [];
    private string? _replacedPattern;
    private bool _isActive;

    public FeaturesViewModel(ProjectSession session, IDialogService dialogs, IMessenger messenger, IPlanInputs inputs, BusyService busy, ActivityLog log)
        : base(session)
    {
        _dialogs = dialogs;
        _inputs = inputs;
        _log = log;
        Image = new ImageReadingViewModel(
            session,
            messenger,
            busy,
            log,
            "des fonctionnalités",
            "Aucune édition montée : la liste vient du catalogue de NTLike. Montez une édition sur la page « Source » pour voir toutes les fonctionnalités de l'image et leur état.",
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
        EnableNames = new StringListEditorViewModel(() => session.Preset.Features.EnableFeatures, ListsEdited, ValidateName)
        {
            Hint = "Noms techniques exacts, sans joker. Exemple : TelnetClient.",
            EmptyText = "Aucune fonctionnalité à activer.",
        };
        DisablePatterns = new StringListEditorViewModel(() => session.Preset.Components.DisableFeatures, ListsEdited, ValidatePattern)
        {
            Hint = "Noms techniques ; * remplace une suite de caractères. Exemple : MicrosoftWindowsPowerShellV2*.",
            EmptyText = "Aucune fonctionnalité à désactiver.",
        };
        Load();
        session.PresetReplaced += (_, _) =>
        {
            Load();
            CheckSourceIfActive();
        };
        session.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(ProjectSession.PresetPath) or nameof(ProjectSession.MediaRoot):
                    Source.Reload();
                    CheckSourceIfActive();
                    break;
                case nameof(ProjectSession.SelectedEdition):
                    BuildItems();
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

    public override string? Subtitle => "Activez ou désactivez les fonctionnalités facultatives de Windows : .NET Framework 3.5, Hyper-V, WSL, SMB 1.0…";

    public override string Glyph => "\uE71D";

    public override NavGroup Group => NavGroup.Integrate;

    public override int Order => 30;

    /// <summary>Délai avant la vérification du dossier source pendant une saisie (nul dans les tests).</summary>
    internal TimeSpan CheckDelay { get; set; } = TimeSpan.FromMilliseconds(300);

    /// <summary>Fin de la vérification en cours.</summary>
    internal Task SourceCheck => _sourceCheck.Completion;

    /// <summary>Lecture de l'image montée.</summary>
    public ImageReadingViewModel Image { get; }

    /// <summary>Fonctionnalités affichées (après filtres).</summary>
    public ObservableCollection<FeatureItem> Features { get; } = new();

    [ObservableProperty]
    private FeatureItem? _selectedFeature;

    public IReadOnlyList<Choice<FeatureFilter>> Filters { get; } =
    [
        new(FeatureFilter.All, "Toutes"),
        new(FeatureFilter.Changed, "Modifiées par le preset"),
        new(FeatureFilter.On, "Activées dans Windows"),
        new(FeatureFilter.Off, "Désactivées dans Windows"),
    ];

    [ObservableProperty]
    private FeatureFilter _filter = FeatureFilter.All;

    [ObservableProperty]
    private string _searchText = string.Empty;

    /// <summary>Titre de la colonne d'état.</summary>
    public string StateHeader => _imageFeatures is null ? "État habituel" : "Dans l'image";

    /// <summary>Ce que fait le preset, en une phrase.</summary>
    [ObservableProperty]
    private string _summary = string.Empty;

    /// <summary>Remarque sur les motifs, ou null.</summary>
    [ObservableProperty]
    private string? _notice;

    /// <summary>Dossier des fichiers des fonctionnalités.</summary>
    public PathFieldViewModel Source { get; }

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
                    "Les fonctionnalités désactivées ne pourront plus être réactivées sur les postes sans une source d'installation. Retirer leurs fichiers ?",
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

    partial void OnFilterChanged(FeatureFilter value) => ApplyFilter();

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    private void Load()
    {
        _replacedPattern = null;
        Source.Reload();
        EnableNames.Reload();
        DisablePatterns.Reload();
        OnPropertyChanged(nameof(LimitAccess));
        OnPropertyChanged(nameof(RemoveFeaturePayload));
        BuildItems();
    }

    private void ShowImage(IReadOnlyList<FeatureInfo>? features)
    {
        if (features is null && _imageFeatures is null)
        {
            return;
        }

        _imageFeatures = features;
        OnPropertyChanged(nameof(StateHeader));
        BuildItems();
    }

    /// <summary>Recrée la liste (image montée ou catalogue, puis noms du preset qui n'y sont pas), en conservant la sélection.</summary>
    private void BuildItems()
    {
        var items = _imageFeatures is { } features
            ? features.Select(f => FeatureItem.FromImage(f, Choose)).ToList()
            : FeatureCatalog.Default.ForBuild(Build).Select(e => FeatureItem.FromCatalog(e, Choose)).ToList();
        foreach (var name in Options.EnableFeatures.Concat(Components.DisableFeatures)
                     .Where(n => !string.IsNullOrWhiteSpace(n) && !Wildcard.HasWildcards(n))
                     .Select(n => n.Trim())
                     .Distinct(StringComparer.OrdinalIgnoreCase)
                     .Where(n => !items.Any(i => i.IsNamed(n)))
                     .ToList())
        {
            items.Add(FeatureItem.Missing(name, _imageFeatures is not null, Choose));
        }

        // Les fonctionnalités décrites d'abord : ce sont les plus utilisées, et les autres n'ont qu'un nom technique.
        _all = items.OrderBy(i => i.Entry is null).ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        _parents.Clear();
        foreach (var item in _all.Where(i => i.Entry is not null))
        {
            foreach (var child in item.Entry!.Children)
            {
                _parents[child] = item;
            }
        }

        RefreshChoices();
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var terms = ChecklistViewModel.Fold(SearchText).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var visible = _all.Where(i => Filter switch
            {
                FeatureFilter.Changed => i.IsChanged,
                FeatureFilter.On => i.IsOn,
                FeatureFilter.Off => i.IsOff,
                _ => true,
            })
            .Where(i => terms.Length == 0 || terms.All(ChecklistViewModel.Fold(string.Join(' ', i.Name, string.Join(' ', i.Names), i.Description, i.Entry?.Category)).Contains))
            .ToList();
        var selected = SelectedFeature?.TechnicalName;
        if (!visible.SequenceEqual(Features))
        {
            Features.Clear();
            foreach (var item in visible)
            {
                Features.Add(item);
            }
        }

        SelectedFeature = visible.FirstOrDefault(i => i.TechnicalName.Equals(selected, StringComparison.OrdinalIgnoreCase)) ?? visible.FirstOrDefault();
    }

    /// <summary>Applique un choix de l'utilisateur au preset : une fonctionnalité n'est jamais à la fois activée et désactivée.</summary>
    private void Choose(FeatureItem item, FeatureChoice choice)
    {
        SelectedFeature = item;
        if (!Confirm(item, choice))
        {
            return;
        }

        IReadOnlyList<string> replaced = [];
        if (choice != FeatureChoice.Enable)
        {
            Options.EnableFeatures.RemoveAll(item.IsNamed);
        }
        else if (!Options.EnableFeatures.Any(item.IsNamed))
        {
            Options.EnableFeatures.Add(item.TechnicalName);
        }

        if (choice != FeatureChoice.Disable)
        {
            replaced = PatternEditing.Exclude(Components.DisableFeatures, item, _all, i => i.Names);
        }
        else if (item.FindPattern(Components.DisableFeatures) is null)
        {
            Components.DisableFeatures.AddRange(item.Names);
        }

        _replacedPattern = replaced.Count == 0 ? null : string.Join(", ", replaced);
        Session.MarkDirty();
        EnableNames.Reload();
        DisablePatterns.Reload();
        RefreshChoices();
        CheckSource(CheckDelay);
    }

    private bool Confirm(FeatureItem item, FeatureChoice choice)
    {
        if (!Session.Settings.ConfirmRiskyRemovals)
        {
            return true;
        }

        return choice switch
        {
            FeatureChoice.Disable when item.Risk >= RiskLevel.Risky => _dialogs.Confirm(
                "Désactiver une fonctionnalité",
                $"{item.Name}\n\n{item.Notes ?? item.Description}\n\nLa désactiver quand même ?",
                isDanger: true),
            FeatureChoice.Enable when item.IsObsolete => _dialogs.Confirm(
                "Activer une fonctionnalité obsolète",
                $"{item.Name}\n\nCette fonctionnalité est obsolète et affaiblit la sécurité des ordinateurs. L'activer quand même ?",
                isDanger: true),
            _ => true,
        };
    }

    /// <summary>Une des deux listes de noms a été modifiée directement.</summary>
    private void ListsEdited()
    {
        _replacedPattern = null;
        Session.MarkDirty();
        BuildItems();
        CheckSource(CheckDelay);
    }

    private void SourceEdited()
    {
        Session.MarkDirty();
        CheckSource(CheckDelay);
    }

    /// <summary>Relit les choix du preset et leurs conséquences.</summary>
    private void RefreshChoices()
    {
        foreach (var item in _all)
        {
            var isEnabled = Options.EnableFeatures.Any(item.IsNamed);
            var pattern = item.FindPattern(Components.DisableFeatures);
            item.ShowChoice((isEnabled, pattern) switch
            {
                (true, null) => FeatureChoice.Enable,
                (true, _) => null,
                (false, null) => FeatureChoice.Unchanged,
                _ => FeatureChoice.Disable,
            });
        }

        // Les remarques dépendent aussi des choix des autres lignes (fonctionnalité parente).
        foreach (var item in _all)
        {
            item.ShowIssues(Describe(item));
        }

        var on = _all.Count(i => i.Choice == FeatureChoice.Enable);
        var off = _all.Count(i => i.Choice == FeatureChoice.Disable);
        Summary = (on, off) switch
        {
            (0, 0) => "Le preset ne modifie aucune fonctionnalité.",
            _ => $"{IntegrationText.Count(on, "fonctionnalité")} à activer, {IntegrationText.Count(off, "fonctionnalité")} à désactiver.",
        };
        var unmatched = Components.DisableFeatures.Where(p => !string.IsNullOrWhiteSpace(p) && !_all.Any(i => i.FindPattern([p]) is not null)).ToList();
        Notice = _replacedPattern is not null ? $"Motif remplacé par les noms des autres fonctionnalités qu'il désignait : {_replacedPattern}."
            : unmatched.Count == 0 ? null
            : _imageFeatures is null ? $"Motifs sans correspondance dans le catalogue : {IntegrationText.Join(unmatched)}."
            : $"Motifs sans effet sur l'image montée : {IntegrationText.Join(unmatched)}.";
        ListIssues.Set(ValidateLists());
    }

    private IEnumerable<IssueLine> Describe(FeatureItem item)
    {
        var pattern = item.FindPattern(Components.DisableFeatures);
        var parent = item.Names.Select(n => _parents.GetValueOrDefault(n)).FirstOrDefault(p => p is not null && p != item);
        switch (item.Choice)
        {
            case null:
                yield return new IssueLine(IssueSeverity.Error, $"À la fois activée et désactivée (motif {pattern}) : choisissez l'une des deux actions.");
                break;
            case FeatureChoice.Enable:
                if (item.Entry is { } entry && !entry.AppliesToBuild(Build))
                {
                    yield return item.IsNamed("NetFx3")
                        ? new IssueLine(
                            IssueSeverity.Warning,
                            $"À partir de la build {ComponentPlanner.NetFx3LastFeatureBuild + 1}, .NET Framework 3.5 n'est plus une fonctionnalité facultative (à confirmer) : installez-le après le déploiement.")
                        : new IssueLine(IssueSeverity.Warning, $"Cette fonctionnalité n'existe pas dans la build {Build} : l'activation échouera.");
                }
                else if (item.IsMissing && _imageFeatures is not null)
                {
                    yield return new IssueLine(IssueSeverity.Warning, "Elle n'existe pas dans l'image montée : l'activation échouera. Vérifiez son nom et l'édition.");
                }

                if (_imageFeatures is not null && item.IsOn)
                {
                    yield return new IssueLine(IssueSeverity.Info, "Déjà activée dans l'image : rien ne changera.");
                }

                if (item.State == FeatureState.DisabledWithPayloadRemoved)
                {
                    yield return new IssueLine(IssueSeverity.Info, "Ses fichiers ne sont pas dans l'image : ils seront pris dans le dossier source (onglet « Source et options »).");
                }

                if (item.IsNamed("NetFx3"))
                {
                    foreach (var finding in _sourceFindings.Where(f => f.Severity >= IssueSeverity.Warning))
                    {
                        yield return finding;
                    }
                }

                if (parent?.Choice == FeatureChoice.Disable)
                {
                    yield return new IssueLine(IssueSeverity.Warning, $"Elle fait partie de « {parent.Name} », que le preset désactive : l'activer réactivera les deux.");
                }

                break;
            case FeatureChoice.Disable:
                if (Wildcard.HasWildcards(pattern!))
                {
                    yield return new IssueLine(IssueSeverity.Info, $"Désignée par le motif {pattern}.");
                }

                if (!item.CanDisable)
                {
                    yield return new IssueLine(IssueSeverity.Error, "Windows a besoin de ce composant : il ne peut pas être désactivé.");
                }

                if (_imageFeatures is not null && !item.IsOn)
                {
                    yield return new IssueLine(
                        IssueSeverity.Info,
                        item.IsMissing ? "Elle n'existe pas dans l'image montée : rien ne changera."
                        : item.State == FeatureState.Disabled && RemoveFeaturePayload ? "Déjà désactivée dans l'image : seuls ses fichiers seront retirés."
                        : "Déjà désactivée dans l'image : rien ne changera.");
                }

                break;
            default:
                if (parent?.Choice == FeatureChoice.Disable)
                {
                    yield return new IssueLine(IssueSeverity.Info, $"Désactivée avec « {parent.Name} », dont elle fait partie.");
                }

                break;
        }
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
                .Select(n => new IssueLine(IssueSeverity.Error, $"« {n.Trim()} » : les jokers ne sont pas acceptés pour une fonctionnalité à activer.")));
    }

    private static string? ValidateName(string value) =>
        Wildcard.HasWildcards(value) ? "Indiquez le nom exact : les jokers ne sont pas acceptés pour une activation."
        : value.Any(char.IsWhiteSpace) ? "Indiquez le nom technique, sans espace (ex. TelnetClient)."
        : null;

    private static string? ValidatePattern(string value) =>
        value.Any(char.IsWhiteSpace) ? "Indiquez le nom technique, sans espace (ex. TelnetClient)."
        : PatternEditing.FirstError(new Preset { Components = new ComponentOptions { DisableFeatures = { value } } }, "components.disableFeatures");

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
            ShowSourceFindings(SourceFinding(state, needsNetFx3) is { } finding ? [finding] : []);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            ShowSourceFindings([new IssueLine(IssueSeverity.Warning, $"Le dossier source n'a pas pu être vérifié : {ex.Message}")]);
            _log.Warning($"Vérification du dossier source des fonctionnalités impossible : {ex.Message}");
        }
    });

    private void ShowSourceFindings(IReadOnlyList<IssueLine> findings)
    {
        _sourceFindings = findings;
        SourceIssues.Set(findings);
        RefreshChoices();
    }

    private static IssueLine? SourceFinding(SourceFolderState state, bool needsNetFx3)
    {
        var severity = needsNetFx3 ? IssueSeverity.Error : IssueSeverity.Warning;
        return state switch
        {
            SourceFolderState.Empty when needsNetFx3 => new(severity, "Le dossier source est vide : .NET Framework 3.5 ne peut pas être activé sans ses fichiers."),
            SourceFolderState.Empty => new(IssueSeverity.Info, "Sans dossier source, seules les fonctionnalités dont les fichiers sont dans l'image peuvent être activées."),
            SourceFolderState.MediaNotOpen => new(IssueSeverity.Info, "Aucun support n'est ouvert : le dossier source sera vérifié plus tard."),
            SourceFolderState.NoMedia => new(
                severity,
                @"La source choisie est un fichier image seul, sans support : indiquez le dossier sources\sxs d'un support de la même version de Windows."),
            SourceFolderState.Missing => new(severity, "Dossier source introuvable sur cet ordinateur."),
            SourceFolderState.WithoutPackages => new(
                IssueSeverity.Warning,
                @"Le dossier source ne contient pas le paquet de .NET Framework 3.5 (microsoft-windows-netfx3-ondemand-package….cab) : choisissez le dossier sources\sxs d'un support de la même version de Windows."),
            _ => null,
        };
    }

    /// <summary>Valeurs par défaut du preset, pour les boutons « valeur habituelle ».</summary>
    private static class FeatureOptionsDefaults
    {
        public static string FeatureSource { get; } = new FeatureOptions().FeatureSource ?? string.Empty;
    }
}
