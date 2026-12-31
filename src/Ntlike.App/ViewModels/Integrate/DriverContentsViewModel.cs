using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Integrate;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Drivers;
using Ntlike.Core.Drivers.Hardware;
using Ntlike.Core.Drivers.Signing;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Integrate;

/// <summary>Filtre de la liste des pilotes analysés.</summary>
public enum DriverFilter
{
    All,
    Integrated,
    Skipped,
    Attention,
}

/// <summary>Pilote lu dans une source.</summary>
/// <param name="Severity">Null si le pilote est utilisable sans remarque.</param>
/// <param name="IsSkipped">Le pilote ne sera pas intégré (autre architecture, sans usage, doublon).</param>
public sealed record DriverLine(
    string FileName,
    string? Folder,
    string Source,
    string ClassLabel,
    string? Provider,
    string? Version,
    string Signature,
    DateOnly? Date,
    string Architectures,
    string Status,
    IssueSeverity? Severity,
    bool IsSkipped,
    string ToolTip)
{
    /// <summary>Texte de recherche, sans casse ni accents.</summary>
    internal string SearchKey { get; init; } = string.Empty;

    /// <summary>Ordre de la colonne : les nombres comme des nombres.</summary>
    public NaturalText? VersionOrder => NaturalText.Of(Version);

    public string? StatusGlyph => Severity is { } severity ? IssueLine.GlyphFor(severity) : null;
}

/// <summary>
/// Contenu des sources de pilotes : lecture à la demande de leurs fichiers INF (classe, fournisseur, version, architectures)
/// et repérage de ceux qui ne conviennent pas à l'image.
/// </summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Integrate.DriverContentsView</c>.</remarks>
public sealed partial class DriverContentsViewModel : ObservableObject
{
    private readonly ProjectSession _session;
    private readonly IPlanInputs _inputs;
    private readonly IDialogService _dialogs;
    private readonly BusyService _busy;
    private readonly ActivityLog _log;
    private DriverAnalysis? _analysis;
    private List<DriverSourceRequest> _analyzedSources = [];
    private List<string> _analyzedHardware = [];
    private DriverPlatform? _analyzedPlatform;
    private HashSet<string> _limited = [];
    private int _measure;
    private List<DriverLine> _all = [];

    public DriverContentsViewModel(ProjectSession session, IPlanInputs inputs, IDialogService dialogs, BusyService busy, ActivityLog log)
    {
        _session = session;
        _inputs = inputs;
        _dialogs = dialogs;
        _busy = busy;
        _log = log;
    }

    /// <summary>Pilotes affichés (après filtres).</summary>
    public ObservableCollection<DriverLine> Drivers { get; } = new();

    /// <summary>Remarques sur l'ensemble des sources.</summary>
    public IssueListViewModel Issues { get; } = new();

    public IReadOnlyList<Choice<DriverFilter>> Filters { get; } =
    [
        new(DriverFilter.All, "Tous"),
        new(DriverFilter.Integrated, "À intégrer"),
        new(DriverFilter.Skipped, "Ignorés"),
        new(DriverFilter.Attention, "À vérifier"),
    ];

    [ObservableProperty]
    private DriverFilter _filter = DriverFilter.All;

    [ObservableProperty]
    private string _searchText = string.Empty;

    /// <summary>Une analyse a été faite.</summary>
    public bool HasAnalysis => _analysis is not null;

    /// <summary>Les sources ou l'édition ont changé depuis l'analyse affichée.</summary>
    [ObservableProperty]
    private bool _isStale;

    /// <summary>Résultat de l'analyse en une phrase.</summary>
    [ObservableProperty]
    private string _summary = string.Empty;

    /// <summary>Architecture de l'image à laquelle les pilotes sont comparés (x64 tant qu'aucune édition n'est choisie).</summary>
    internal static ImageArchitecture TargetArchitecture(ProjectSession session) =>
        session.SelectedEdition?.Architecture is { } architecture && architecture != ImageArchitecture.Unknown ? architecture : ImageArchitecture.Amd64;

    /// <summary>Oublie l'analyse (autre preset).</summary>
    internal void Reset()
    {
        AnalyzeCancelCommand.Execute(null);
        _analysis = null;
        _analyzedSources = [];
        _all = [];
        IsStale = false;
        Summary = string.Empty;
        Issues.Set([]);
        OnPropertyChanged(nameof(HasAnalysis));
        ApplyFilter();
        RefreshCommands();
    }

    /// <summary>Les sources ont pu changer : signale une analyse qui ne correspond plus au preset.</summary>
    internal void SourcesChanged()
    {
        var limited = SourcesForHardware();
        if (!limited.SetEquals(_limited))
        {
            ShowAnalysis();
        }

        var usesHardware = _analyzedSources.Exists(s => s.Path is { } path && limited.Contains(path));
        IsStale = HasAnalysis && (!Files(EnabledSources()).SequenceEqual(Files(_analyzedSources))
            || (usesHardware && !HardwarePaths().SequenceEqual(_analyzedHardware))
            || ((usesHardware || _session.Preset.Drivers.SkipDuplicates) && CurrentPlatform() != _analyzedPlatform));
        RefreshCommands();

        // Le libellé ne change pas les fichiers lus.
        static IEnumerable<DriverSourceRequest> Files(IEnumerable<DriverSourceRequest> sources) => sources.Select(s => s with { Name = string.Empty });
    }

    /// <summary>Un filtre a changé (architecture, matériel, doublons) : les pilotes sont réévalués sans relire les fichiers.</summary>
    internal void OptionsChanged()
    {
        ShowAnalysis();
        SourcesChanged();
    }

    private bool CanAnalyze => _session.Preset.Drivers.Sources.Any(s => s is { Enabled: true } && !string.IsNullOrWhiteSpace(s.Path));

    [RelayCommand(CanExecute = nameof(CanAnalyze), IncludeCancelCommand = true)]
    private async Task AnalyzeAsync(CancellationToken cancellationToken)
    {
        var sources = EnabledSources();
        var hardwarePaths = HardwarePaths();
        var platform = CurrentPlatform();
        var architecture = _session.SelectedEdition?.Architecture ?? ImageArchitecture.Unknown;
        using var operation = _busy.Begin("Recherche des pilotes…");
        try
        {
            var progress = new Progress<(int Done, int Total)>(p => _busy.Report(100.0 * p.Done / Math.Max(p.Total, 1), $"Lecture des pilotes : {p.Done} sur {p.Total}"));

            // L'annulation rend les fichiers déjà lus : elle n'est pas transmise à Task.Run, qui la transformerait en exception.
            var analysis = await Task.Run(
                () => DriverSourceAnalyzer.Analyze(sources, _inputs, progress, cancellationToken, platform: platform, hardware: ReadHardware(hardwarePaths)?.For(architecture)), CancellationToken.None);
            _analysis = analysis;
            _analyzedSources = sources;
            _analyzedHardware = hardwarePaths;
            _analyzedPlatform = platform;
            OnPropertyChanged(nameof(HasAnalysis));
            ShowAnalysis();
            SourcesChanged();
            _log.Info($"Analyse des pilotes : {IntegrationText.Count(analysis.Drivers.Count, "fichier INF lu", "fichiers INF lus")} dans {IntegrationText.Count(sources.Count, "source")}.");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.Warning($"Analyse des pilotes impossible : {ex.Message}");
            _dialogs.ShowError("Analyse des pilotes", ex.Message);
        }
    }

    private List<string> HardwarePaths()
    {
        var paths = IntegrationPaths.FromSession(_session);
        return [.. _session.Preset.Drivers.Hardware.Where(h => !string.IsNullOrWhiteSpace(h)).Select(h => paths.Resolve(h) ?? h)];
    }

    /// <summary>Une liste illisible est signalée dans l'onglet « Matériel » ; elle ne filtre rien ici.</summary>
    private HardwareList? ReadHardware(List<string> paths) => paths.Count > 0 && HardwareLibrary.Read(_inputs, paths) is { Problems.Count: 0 } library ? library.List : null;

    /// <summary>Sources, dans le preset actuel, limitées au matériel importé.</summary>
    private HashSet<string> SourcesForHardware()
    {
        var paths = IntegrationPaths.FromSession(_session);
        return _session.Preset.Drivers.Sources.Where(s => s is { Enabled: true, OnlyForHardware: true }).Select(s => paths.Resolve(s.Path)).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private DriverPlatform CurrentPlatform()
    {
        var edition = _session.SelectedEdition;
        return DriverPlatform.Of(TargetArchitecture(_session), edition?.Build is > 0 and var build ? build : null, edition?.IsServer == true);
    }

    private List<DriverSourceRequest> EnabledSources()
    {
        var paths = IntegrationPaths.FromSession(_session);
        return _session.Preset.Drivers.Sources.Where(s => s is { Enabled: true }).Select(s => DriverSourceRequest.From(s, paths)).ToList();
    }

    partial void OnFilterChanged(DriverFilter value) => ApplyFilter();

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    private void ShowAnalysis()
    {
        _limited = SourcesForHardware();
        if (_analysis is not { } analysis)
        {
            return;
        }

        var architecture = TargetArchitecture(_session);
        var skip = _session.Preset.Drivers.SkipArchitectureMismatch;
        var unused = analysis.Drivers.Where(d => d.IsUnused && d.Source.Path is { } path && _limited.Contains(path)).ToHashSet();
        var unusedPaths = unused.Select(d => d.Info.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Un doublon reste si celui qui devait le remplacer est lui-même laissé de côté.
        var duplicates = _session.Preset.Drivers.SkipDuplicates
            ? analysis.Drivers.Where(d => !unused.Contains(d) && d.Duplicate?.ReplacedBy is { } other && !unusedPaths.Contains(other.Path)).ToHashSet()
            : [];
        _all = analysis.Drivers.Select(d => CreateLine(d, architecture, skip, unused.Contains(d) ? DriverSkipReason.NotNeeded : duplicates.Contains(d) ? d.Duplicate!.Reason : null)).ToList();
        ApplyFilter();

        var skipped = _all.Count(l => l.IsSkipped);
        var attention = _all.Count(l => l.Severity >= IssueSeverity.Warning);
        Summary = _all.Count == 0
            ? "Aucun fichier .inf"
            : $"{IntegrationText.Count(_all.Count - skipped, "pilote")} à intégrer ({IntegrationText.Architecture(architecture)})"
                + (skipped > 0 ? $", {IntegrationText.Count(skipped, "ignoré")}" : string.Empty)
                + (attention > 0 ? $", {attention} à vérifier" : string.Empty);
        Issues.Set(GeneralIssues(analysis));
        Measuring = MeasureAsync(++_measure, [.. unused, .. duplicates], analysis);
    }

    /// <summary>Mesure en cours de ce que les filtres laissent de côté.</summary>
    internal Task Measuring { get; private set; } = Task.CompletedTask;

    private async Task MeasureAsync(int version, HashSet<AnalyzedDriver> skipped, DriverAnalysis analysis)
    {
        if (skipped.Count == 0)
        {
            return;
        }

        try
        {
            var size = await Task.Run(() => DriverSourceAnalyzer.SizeOf(_inputs, skipped, analysis.Drivers.Where(d => !skipped.Contains(d))));
            if (version == _measure && size > 0)
            {
                Summary += $", {IntegrationText.Size(size)} de moins";
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.Info($"Taille des pilotes laissés de côté inconnue : {ex.Message}");
        }
    }

    private static IEnumerable<IssueLine> GeneralIssues(DriverAnalysis analysis)
    {
        if (!analysis.IsComplete)
        {
            yield return new IssueLine(
                IssueSeverity.Warning,
                $"Analyse partielle : {analysis.Drivers.Count} fichiers lus sur {analysis.Total}.");
        }

        foreach (var group in analysis.Drivers.Where(d => (d.Source.Targets & ImageTargets.Boot) != ImageTargets.None).GroupBy(d => d.Source))
        {
            var useless = group.Count(d => d.Info.IsReadable && !DriverClassLabels.IsUsefulForBoot(d.Info.Class));
            if (useless > 0)
            {
                yield return new IssueLine(
                    IssueSeverity.Info,
                    $"« {group.Key.Name} » : {IntegrationText.Count(useless, "pilote inutile", "pilotes inutiles")} dans boot.wim.")
                {
                    Detail = "Windows PE et l'installation n'utilisent que les pilotes réseau, stockage, USB et système.",
                };
            }
        }
    }

    private static DriverLine CreateLine(AnalyzedDriver driver, ImageArchitecture architecture, bool skipMismatch, DriverSkipReason? skipped)
    {
        var info = driver.Info;
        var architectures = string.Join(", ", info.Architectures.Select(a => IntegrationText.Architecture(a)).OfType<string>());
        var supported = info.SupportsArchitecture(architecture);
        var signature = driver.Signature;
        var (status, severity) = info switch
        {
            { IsReadable: false } => ("Illisible", IssueSeverity.Warning),
            _ when supported == false && skipMismatch => ("Ignoré", IssueSeverity.Info),
            _ when supported == false => ($"Incompatible avec {IntegrationText.Architecture(architecture)}", IssueSeverity.Warning),
            _ when skipped is { } reason => (reason switch { DriverSkipReason.NotNeeded => "Sans usage", DriverSkipReason.Duplicate => "Doublon", _ => "Version dépassée" }, IssueSeverity.Info),
            _ when !signature.IsValid => (signature.Kind == DriverSignatureKind.Broken ? "Signature abîmée" : "Non signé", IssueSeverity.Warning),
            _ when supported is null => ("Architecture non déclarée", IssueSeverity.Info),
            _ => (string.Empty, (IssueSeverity?)null),
        };
        var classLabel = info.IsReadable ? DriverClassLabels.For(info.Class) : string.Empty;
        var line = new DriverLine(
            info.FileName,
            driver.Folder.Length > 0 ? driver.Folder : null,
            driver.Source.Name,
            classLabel,
            info.Provider,
            info.DriverVersion,
            info.IsReadable ? signature.Text : string.Empty,
            DriverSourceAnalyzer.ParseDate(info.DriverDate),
            architectures,
            status,
            severity,
            (supported == false && skipMismatch) || (info.IsReadable && skipped is not null),
            string.Join("\n", info.Problems.Select(IntegrationText.Capitalize).Prepend(info.Path).Concat(SkipLines(driver, skipped)).Concat(SignatureLines(signature))));
        return line with
        {
            SearchKey = ChecklistViewModel.Fold(string.Join(' ', line.FileName, line.Folder, line.Source, classLabel, info.Class, line.Provider, line.Version, architectures, status, line.Signature, signature.Signer)),
        };
    }

    private static IEnumerable<string> SkipLines(AnalyzedDriver driver, DriverSkipReason? reason) => reason switch
    {
        DriverSkipReason.NotNeeded => ["Aucun périphérique du matériel importé ne l'emploie."],
        not null when driver.Duplicate?.ReplacedBy is { } other => [$"Gardé : {other.Info.DriverVersion} dans « {other.Source} »."],
        _ => [],
    };

    /// <summary>Signataire, défaut de la signature et ce que Windows en fait.</summary>
    private static IEnumerable<string> SignatureLines(DriverSignature signature) =>
        new[] { signature.Signer is { } signer ? "Signé par " + signer : null, signature.Reason is { } reason ? IntegrationText.Capitalize(reason) : null, signature.IsTrusted == false ? "Chaîne de confiance refusée par Windows." : null, signature.SecureBootEffect }.OfType<string>();

    private void ApplyFilter()
    {
        var terms = ChecklistViewModel.Fold(SearchText).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var visible = _all.Where(l => Filter switch
            {
                DriverFilter.Integrated => !l.IsSkipped,
                DriverFilter.Skipped => l.IsSkipped,
                DriverFilter.Attention => l.Severity >= IssueSeverity.Warning,
                _ => true,
            })
            .Where(l => terms.All(t => l.SearchKey.Contains(t, StringComparison.Ordinal)))
            .ToList();
        if (visible.SequenceEqual(Drivers))
        {
            return;
        }

        Drivers.Clear();
        foreach (var line in visible)
        {
            Drivers.Add(line);
        }
    }

    private void RefreshCommands()
    {
        AnalyzeCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(HasSources));
    }

    /// <summary>Au moins une source activée : l'analyse est possible.</summary>
    public bool HasSources => CanAnalyze;
}
