using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Ntlike.App.Messages;
using Ntlike.App.Services;
using Ntlike.App.Services.Integrate;
using Ntlike.App.ViewModels.Integrate;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Imaging;
using Ntlike.Core.Languages;
using Ntlike.Core.Languages.Files;
using Ntlike.Core.Languages.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Pages;

/// <summary>Composant ajouté avec chaque langue.</summary>
public sealed partial class LanguageFeatureItem(LanguageFeature feature, Func<LanguageFeature, bool> get, Action<LanguageFeature, bool> set) : ObservableObject
{
    public string Label { get; } = IntegrationText.Capitalize(LanguageCapability.LabelOf(feature));

    public bool IsChecked
    {
        get => get(feature);
        set
        {
            if (value != get(feature))
            {
                set(feature, value);
                OnPropertyChanged();
            }
        }
    }

    internal void Refresh() => OnPropertyChanged(nameof(IsChecked));
}

/// <summary>Langues de Windows : à ajouter, à retirer, par défaut, et leurs fichiers (<c>languages</c>).</summary>
public sealed partial class LanguagesViewModel : PageViewModel
{
    private readonly IPlanInputs _inputs;
    private readonly ActivityLog _log;
    private readonly LanguageSourceMemory _memory;
    private readonly LatestTask _analysis = new();
    private IReadOnlyList<ImageLanguage>? _imageLanguages;
    private LanguageAnalysis? _result;
    private bool _isActive;

    public LanguagesViewModel(
        ProjectSession session, LanguageFilesViewModel files, IMessenger messenger, IPlanInputs inputs, LanguageSourceMemory memory, BusyService busy, ActivityLog log)
        : base(session)
    {
        _inputs = inputs;
        _log = log;
        _memory = memory;
        Files = files;
        Files.Changed = Edited;
        List = new ContentListViewModel(Apply, "Toutes les langues")
        {
            Filters = ListFilters.With(
            [
                new(ContentFilter.All, "Toutes"),
                new(ContentFilter.Present, "Installées"),
                new(ContentFilter.Absent, "Absentes"),
                new(ContentFilter.Attention, "À vérifier"),
            ], ContentFilter.Changed, ContentFilter.Favorites, ContentFilter.Different, isFeminine: true),
            Favorites = session.Favorites["languages"],
            EmptyText = "Aucune langue",
        };
        Image = new ImageReadingViewModel(
            session,
            messenger,
            busy,
            log,
            "des langues",
            async (_, refresh, cancellationToken) =>
            {
                var packages = await session.Contents.GetCbsPackagesAsync(session.Mounted!, refresh, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                ShowImage(ImageLanguage.Of(packages));
            },
            () => ShowImage(null));
        Features = [.. LanguageCapability.Order.Append(LanguageFeature.Fonts).Select(f => new LanguageFeatureItem(f, x => Options.Features.Contains(x), SetFeature))];
        Load();
        session.PresetReplaced += (_, _) =>
        {
            Load();
            AnalyzeIfActive();
        };
        session.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(ProjectSession.SelectedEdition) or nameof(ProjectSession.PresetPath) or nameof(ProjectSession.MediaRoot):
                    BuildRows();
                    AnalyzeIfActive();
                    break;
                case nameof(ProjectSession.Mounted) when _isActive:
                    Image.LoadAsync();
                    break;
            }
        };
        messenger.Register<LanguagesViewModel, ImageContentsChanged>(this, static (page, _) =>
        {
            if (page._isActive)
            {
                page.Image.LoadAsync();
            }
        });
    }

    public override string Title => "Langues";

    public override string Glyph => "\uF2B7";

    public override NavGroup Group => NavGroup.Integrate;

    public override int Order => 35;

    /// <summary>Délai avant l'analyse pendant une saisie (nul dans les tests).</summary>
    internal TimeSpan AnalysisDelay { get; set; } = TimeSpan.FromMilliseconds(300);

    /// <summary>Fin de l'analyse en cours.</summary>
    internal Task Analysis => _analysis.Completion;

    /// <summary>Lecture de l'image montée (édition, WinRE ou boot.wim).</summary>
    public ImageReadingViewModel Image { get; }

    /// <summary>Langues de l'image, du catalogue et du preset.</summary>
    public ContentListViewModel List { get; }

    public LanguageFilesViewModel Files { get; }

    public IReadOnlyList<LanguageFeatureItem> Features { get; }

    /// <summary>Remarques qui ne portent pas sur une langue de la liste.</summary>
    public IssueListViewModel Issues { get; } = new();

    /// <summary>« 2 installées, 1 à ajouter ».</summary>
    [ObservableProperty]
    private string _summary = string.Empty;

    /// <summary>Affiche les options.</summary>
    [ObservableProperty]
    private bool _showsOptions;

    /// <summary>Langues proposées comme repli ; vide = celle de l'image.</summary>
    [ObservableProperty]
    private IReadOnlyList<Choice<string>> _fallbacks = [];

    public IReadOnlyList<Choice<LanguageLayout>> Layouts { get; } = Choices.ForEnum<LanguageLayout>(l => l switch
    {
        LanguageLayout.Multilingual => "Toutes les langues dans chaque édition",
        LanguageLayout.ImagePerLanguage => "Une édition par langue",
        _ => null,
    });

    public LanguageLayout Layout
    {
        get => Options.Layout;
        set => Write(Options.Layout, value, v => Options.Layout = v, nameof(Layout));
    }

    /// <summary>Langue de repli ; vide = celle de l'image.</summary>
    public string Fallback
    {
        get => Options.Fallback is { } tag && !string.IsNullOrWhiteSpace(tag) ? LanguageCatalog.Normalize(tag) : string.Empty;
        set
        {
            // Une liste déroulante propose null quand ses éléments changent.
            if (value is not null)
            {
                Write(Fallback, value, v => Options.Fallback = v.Length == 0 ? null : v, nameof(Fallback));
            }
        }
    }

    public bool RetailDefaults
    {
        get => Options.RetailDefaults;
        set => Write(Options.RetailDefaults, value, v => Options.RetailDefaults = v, nameof(RetailDefaults));
    }

    public bool Recovery
    {
        get => Options.Recovery;
        set => Write(Options.Recovery, value, v => Options.Recovery = v, nameof(Recovery));
    }

    public bool Setup
    {
        get => Options.Setup;
        set => Write(Options.Setup, value, v => Options.Setup = v, nameof(Setup));
    }

    public bool KeepUnused
    {
        get => Options.KeepUnused;
        set => Write(Options.KeepUnused, value, v => Options.KeepUnused = v, nameof(KeepUnused));
    }

    private LanguageOptions Options => Session.Preset.Languages;

    private WimImageInfo? Edition => Session.Mounted?.Info ?? Session.SelectedEdition;

    public override bool ShowItem(string path, string text) => List.Show(text);

    public override async Task OnActivatedAsync()
    {
        _isActive = true;
        Load();
        await Task.WhenAll(Analyze(TimeSpan.Zero), Image.LoadAsync());
    }

    public override void OnDeactivated()
    {
        _isActive = false;
        _analysis.Cancel();
        Image.Cancel();
        IsBusy = false;
    }

    private void Load()
    {
        Files.Reload();
        foreach (var name in new[] { nameof(Layout), nameof(Fallback), nameof(RetailDefaults), nameof(Recovery), nameof(Setup), nameof(KeepUnused) })
        {
            OnPropertyChanged(name);
        }

        foreach (var feature in Features)
        {
            feature.Refresh();
        }

        BuildRows();
    }

    private void Edited()
    {
        Session.MarkDirty();
        RefreshRows();
        if (_isActive)
        {
            Analyze(AnalysisDelay);
        }
    }

    private void AnalyzeIfActive()
    {
        if (_isActive)
        {
            Analyze(AnalysisDelay);
        }
    }

    private void Write<T>(T current, T value, Action<T> set, string property)
    {
        if (!EqualityComparer<T>.Default.Equals(current, value))
        {
            set(value);
            OnPropertyChanged(property);
            Edited();
        }
    }

    private void SetFeature(LanguageFeature feature, bool isWanted)
    {
        Options.Features.RemoveAll(f => f == feature);
        if (isWanted)
        {
            Options.Features.Add(feature);
            Options.Features.Sort();
        }

        Edited();
    }

    private void ShowImage(IReadOnlyList<ImageLanguage>? languages)
    {
        if (languages is not null || _imageLanguages is not null)
        {
            _imageLanguages = languages;
            BuildRows();
        }
    }

    /// <summary>Langues de l'image dont l'interface est installée ; vide si l'on ne sait pas.</summary>
    private IReadOnlyList<string> Installed =>
        _imageLanguages is { Count: > 0 } known ? [.. known.Where(l => l.HasInterface).Select(l => l.Tag)] : [.. (Edition?.Languages ?? []).Select(LanguageCatalog.Normalize)];

    private string? ImageDefault => string.IsNullOrWhiteSpace(Edition?.DefaultLanguage) ? null : LanguageCatalog.Normalize(Edition.DefaultLanguage);

    private static IEnumerable<string> Tags(IEnumerable<string?> values) => values.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => LanguageCatalog.Normalize(v!));

    /// <summary>Recrée la liste : langues de cette version de Windows, de l'image et du preset.</summary>
    private void BuildRows()
    {
        var installed = Installed;
        var parts = (_imageLanguages ?? []).ToDictionary(l => l.Tag, StringComparer.OrdinalIgnoreCase);
        var tags = LanguageCatalog.ForImage(Edition?.Build, Edition?.IsServer == true).Select(l => l.Tag)
            .Concat(installed)
            .Concat(parts.Keys)
            .Concat(Tags(Options.Add))
            .Concat(Tags(Options.Remove.Select(PatternEditing.Bare).Where(t => !Wildcard.HasWildcards(t))))
            .Concat(Tags([Options.Default]))
            .Distinct(StringComparer.OrdinalIgnoreCase);
        var rows = tags.Select(tag => CreateRow(tag, installed, parts.GetValueOrDefault(tag))).OrderByDescending(r => r.IsPresent).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        SetChoices(rows);
        List.SetRows(rows);
        ShowCounts();
    }

    private ContentRow CreateRow(string tag, IReadOnlyList<string> installed, ImageLanguage? known)
    {
        var language = LanguageCatalog.Find(tag);
        var isInstalled = installed.Contains(tag, StringComparer.OrdinalIgnoreCase);
        var bases = language is { Kind: LanguageKind.Interface, Bases.Count: > 0 } ? $"Au-dessus de : {string.Join(" ou ", language.Bases.Select(LanguageCatalog.NameOf))}" : null;
        return new ContentRow([tag], language?.Name ?? tag)
        {
            Caption = tag,
            Group = language?.Kind switch { LanguageKind.Pack => "Modules linguistiques", LanguageKind.Interface => "Modules d'interface", LanguageKind.Region => "Régions", _ => "Autres" },
            IsPresent = isInstalled || known is not null,
            State = isInstalled ? "Installée" : known is not null ? "Sans interface" : null,
            Description = known is { Features.Count: > 0 } ? string.Join(", ", known.Features.Select(LanguageCapability.LabelOf)) : bases,
            DefaultChosen = ChooseDefault,
        };
    }

    private void Apply(IReadOnlyList<ContentRow> rows, RowAction action)
    {
        foreach (var row in rows)
        {
            Options.Add.RemoveAll(t => row.Id.Equals(t?.Trim(), StringComparison.OrdinalIgnoreCase));
            switch (action)
            {
                case RowAction.Add:
                    // Une langue ajoutée échappe aux motifs de retrait : seul son nom y serait contraire.
                    Options.Remove.RemoveAll(p => row.Id.Equals(p?.Trim(), StringComparison.OrdinalIgnoreCase));
                    Options.Add.Add(row.Id);
                    break;
                case RowAction.Remove:
                    PatternEditing.Include(Options.Remove, row.Names, List.AllRows.Select(r => r.Names));
                    break;
                default:
                    PatternEditing.Exclude(Options.Remove, row.Names);
                    break;
            }
        }

        Edited();
    }

    /// <summary>Code d'une langue que la liste n'a pas : région (<c>fr-BE</c>) ou module absent du catalogue.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddOtherCommand))]
    private string _other = string.Empty;

    private bool CanAddOther => OtherTag().IsMatch(Other.Trim());

    /// <summary>Ajoute la langue écrite ; une région, sans interface propre, devient la langue par défaut.</summary>
    [RelayCommand(CanExecute = nameof(CanAddOther))]
    private void AddOther()
    {
        var tag = LanguageCatalog.Normalize(Other.Trim());
        Other = string.Empty;
        if (LanguageCatalog.Find(tag)?.Kind == LanguageKind.Region)
        {
            Options.Default = tag;
        }
        else if (!Tags(Options.Add).Contains(tag, StringComparer.OrdinalIgnoreCase))
        {
            Options.Add.Add(tag);
        }

        BuildRows();
        Edited();
    }

    [GeneratedRegex(@"\A[A-Za-z]{2,3}(-[A-Za-z]{4})?(-([A-Za-z]{2}|[0-9]{3}))?(-[A-Za-z0-9]{4,8})?\z", RegexOptions.CultureInvariant)]
    private static partial Regex OtherTag();

    /// <summary>Langue par défaut ; celle de l'image se choisit en n'écrivant rien. Une langue absente est aussi ajoutée.</summary>
    private void ChooseDefault(ContentRow row)
    {
        Options.Default = row.Id.Equals(ImageDefault, StringComparison.OrdinalIgnoreCase) && !Options.RetailDefaults ? null : row.Id;
        if (LanguageCatalog.Find(row.Id)?.Kind != LanguageKind.Region && Installed is { Count: > 0 } installed && !installed.Contains(row.Id, StringComparer.OrdinalIgnoreCase) && !Tags(Options.Add).Contains(row.Id, StringComparer.OrdinalIgnoreCase))
        {
            Options.Add.Add(row.Id);
        }

        Edited();
    }

    private void RefreshRows()
    {
        SetChoices(List.AllRows);
        List.Refresh();
        ShowCounts();
    }

    private void SetChoices(IReadOnlyList<ContentRow> rows)
    {
        var added = Tags(Options.Add).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var chosen = Tags([Options.Default]).FirstOrDefault() ?? ImageDefault;
        var issues = Remarks();
        foreach (var row in rows)
        {
            var isAdded = added.Contains(row.Id);
            var hit = PatternEditing.Find(Options.Remove, row.Names);
            var isRemoved = hit.State == PatternState.Matched && (row.IsPresent || hit.Pattern!.Equals(row.Id, StringComparison.OrdinalIgnoreCase));
            (row.Choice, row.ChoiceText) = (isAdded, isRemoved) switch
            {
                (true, _) => (RowChoice.Added, "À ajouter"),
                (false, true) => (RowChoice.Removed, "À retirer"),
                _ => (RowChoice.None, (string?)null),
            };
            row.ChoiceDetail = isRemoved ? hit.Pattern : null;
            row.ShowDefault(row.Id.Equals(chosen, StringComparison.OrdinalIgnoreCase));
            row.Origin = row.IsPresent || row.Choice == RowChoice.Removed || _result is not { } result || result.Needs.OriginOf(row.Id, result.Edition) is not { } origin || (result.Edition is null && origin.Kind == LanguageOriginKind.ToProvide)
                ? null
                : origin.Text;
            row.Warning = issues[row.Id].FirstOrDefault() is { } issue ? IssueLine.From(issue).Message
                : isRemoved && row.IsDefault && !isAdded ? "Langue par défaut retirée : choisissez-en une autre."
                : null;
        }
    }

    private void ShowCounts()
    {
        var added = Tags(Options.Add).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var present = List.AllRows.Count(r => r.State == "Installée");
        var removed = List.AllRows.Count(r => r.Choice == RowChoice.Removed);
        Summary = string.Join(", ", new[]
        {
            present > 0 ? IntegrationText.Count(present, "installée") : null,
            added.Count > 0 ? $"{added.Count} à ajouter" : null,
            removed > 0 ? $"{removed} à retirer" : null,
        }.OfType<string>());
        Choice<string>[] fallbacks =
        [
            new(string.Empty, "Celle de l'image"),
            .. Installed.Concat(added).Concat(Tags([Options.Fallback])).Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(t => new Choice<string>(t, LanguageCatalog.NameOf(t))).OrderBy(c => c.Label, StringComparer.CurrentCultureIgnoreCase),
        ];
        if (!fallbacks.SequenceEqual(Fallbacks))
        {
            Fallbacks = fallbacks;
            OnPropertyChanged(nameof(Fallback));
        }
    }

    /// <summary>Remarques de la dernière analyse, par langue ; celles des sources sont avec elles, les autres sous la liste.</summary>
    private ILookup<string, ValidationIssue> Remarks()
    {
        var issues = (_result?.Issues ?? []).Where(i => i.Severity >= IssueSeverity.Warning && i.Path?.StartsWith("languages.sources", StringComparison.Ordinal) != true).ToList();
        string? TagOf(ValidationIssue issue)
        {
            var path = issue.Path ?? string.Empty;
            foreach (var (prefix, list) in new[] { ("languages.add[", Options.Add), ("languages.remove[", Options.Remove) })
            {
                if (path.StartsWith(prefix, StringComparison.Ordinal) && int.TryParse(path[prefix.Length..^1], out var index) && index < list.Count)
                {
                    return Tags([PatternEditing.Bare(list[index])]).FirstOrDefault();
                }
            }

            return path == "languages.default" ? Tags([Options.Default]).FirstOrDefault() : null;
        }

        var placed = issues.Select(i => (Issue: i, Tag: TagOf(i))).ToList();
        Issues.Set(placed.Where(p => p.Tag is null || List.Find(p.Tag) is null).Select(p => IssueLine.From(p.Issue)));
        return placed.Where(p => p.Tag is not null).ToLookup(p => p.Tag!, p => p.Issue, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Lit les sources et vérifie le preset en arrière-plan.</summary>
    private Task Analyze(TimeSpan delay) => _analysis.Start(async cancellationToken =>
    {
        IsBusy = true;
        try
        {
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, cancellationToken);
            }

            var request = LanguageAnalyzer.CreateRequest(Session);
            var result = await Task.Run(() => LanguageAnalyzer.Analyze(request, _inputs, _memory, cancellationToken), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            _result = result;
            StatusMessage = null;
            Files.Apply(result);
            RefreshRows();
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            StatusMessage = $"Vérification impossible : {ex.Message}";
            _log.Warning(StatusMessage);
        }
        finally
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                IsBusy = false;
            }
        }
    });
}
