using System.Globalization;
using System.Text.RegularExpressions;
using Ntlike.Core.Components;
using Ntlike.Core.Languages.Files;
using Ntlike.Core.Languages.Sources;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.App.Services.Integrate;

/// <summary>Résultat de l'analyse des ajouts (capacités et applications).</summary>
/// <param name="Apps">Remarques par application, dans l'ordre du preset.</param>
/// <param name="Capabilities">Remarques par capacité demandée, dans l'ordre du preset.</param>
/// <param name="Source">État du dossier source des capacités.</param>
/// <param name="SuggestedSource">Sous-dossier à choisir à la place du dossier source, ou null.</param>
public sealed record AdditionsAnalysis(
    IReadOnlyList<IReadOnlyList<ValidationIssue>> Apps,
    IReadOnlyList<IReadOnlyList<ValidationIssue>> Capabilities,
    SourceFolderState Source,
    string? SuggestedSource)
{
    /// <summary>Fichiers des capacités : sources lues, supports à télécharger ou à fournir.</summary>
    public required LanguageAnalysis Files { get; init; }
}

/// <summary>
/// Vérification des capacités et des applications à ajouter. Les remarques sont celles du validateur et du planificateur qui
/// produiront le plan (<see cref="ComponentPlanner.EnableFeatures"/>, <see cref="ComponentPlanner.ProvisionApps"/>).
/// </summary>
public static partial class AdditionsAnalyzer
{
    /// <summary>Dossier des paquets sur le support « Languages and Optional Features » de Windows 11.</summary>
    internal const string SourceFolderName = "LanguagesAndOptionalFeatures";

    private const string AppsSection = "addAppx";
    private const string CapabilitiesSection = "addCapabilities";

    /// <summary>Sections du preset examinées : ajouts, et suppressions qui les contrediraient.</summary>
    public static AnalysisRequest CreateRequest(ProjectSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        var features = session.Preset.Features;
        return AnalysisRequest.FromSession(session, new Preset
        {
            Name = session.Preset.Name,
            Features = new FeatureOptions
            {
                AddCapabilities = features.AddCapabilities,
                CapabilitySource = features.CapabilitySource,
                LimitAccess = features.LimitAccess,
                AddAppx = features.AddAppx,
            },
            Components = new ComponentOptions { RemoveCapabilities = session.Preset.Components.RemoveCapabilities },
            Languages = new LanguageOptions { Sources = session.Preset.Languages.Sources, Download = session.Preset.Languages.Download },
        });
    }

    /// <param name="memory">Sources déjà employées, ou null.</param>
    public static AdditionsAnalysis Analyze(AnalysisRequest request, IPlanInputs inputs, LanguageSourceMemory? memory = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(inputs);
        var cached = new AnalysisInputs(inputs, cancellationToken);
        var context = AnalysisContext.Create(request, cached);
        context.BeginEdition(AnalysisContext.CreateTarget(context, request.Edition, ImageTargetKind.Install));
        _ = ComponentPlanner.EnableFeatures(context).Count();
        _ = ComponentPlanner.ProvisionApps(context).Count();
        context.EndEdition();
        var issues = ValidationIssues.Merge(PresetValidator.Validate(request.Preset, PresetValidationContexts.FromCatalogs(request.Edition)), context.Issues);
        var features = request.Preset.Features;
        var source = InspectSource(features.CapabilitySource, request, cached);
        return new AdditionsAnalysis(
            ByIndex(issues, AppsSection, features.AddAppx.Count),
            ByIndex(issues, CapabilitiesSection, features.AddCapabilities.Count),
            source,
            source == SourceFolderState.WithoutPackages ? SuggestSource(features.CapabilitySource!, request.Paths, cached) : null)
        {
            Files = LanguageAnalyzer.Analyze(request, inputs, memory, cancellationToken),
        };
    }

    /// <summary>Dossier de paquets, ou ISO reconnu à son contenu.</summary>
    private static SourceFolderState InspectSource(string? text, AnalysisRequest request, IPlanInputs inputs)
    {
        if (request.Paths.Resolve(IntegrationPaths.Clean(text)) is not { } path || !LanguageSource.IsImagePath(path))
        {
            return SourceFolder.Inspect(text, request.Paths, request.SourcePath is not null, inputs, "*.cab");
        }

        return !inputs.FileExists(path) ? SourceFolderState.Missing
            : LanguageSource.Read(inputs, path) is { HasFeatures: true } ? SourceFolderState.Ready
            : SourceFolderState.WithoutPackages;
    }

    /// <summary>La racine du support a été choisie au lieu de son dossier de paquets.</summary>
    private static string? SuggestSource(string text, IntegrationPaths paths, IPlanInputs inputs) =>
        paths.Resolve(text) is { } folder && inputs.DirectoryExists(WinPath.Combine(folder, SourceFolderName))
            ? WinPath.Combine(IntegrationPaths.Clean(text), SourceFolderName)
            : null;

    private static List<IReadOnlyList<ValidationIssue>> ByIndex(IReadOnlyList<ValidationIssue> issues, string section, int count)
    {
        var byIndex = issues.ToLookup(i => IndexIn(i.Path, section));
        return Enumerable.Range(0, count).Select(i => (IReadOnlyList<ValidationIssue>)byIndex[i].ToList()).ToList();
    }

    /// <summary>Index désigné par un chemin de propriété (<c>features.addAppx[2].licensePath</c>), ou null.</summary>
    private static int? IndexIn(string? path, string section) =>
        path is not null && ItemPath().Match(path) is { Success: true } match && match.Groups[1].Value == section
            ? int.Parse(match.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture)
            : null;

    [GeneratedRegex(@"^features\.(\w+)\[(\d{1,6})\]")]
    private static partial Regex ItemPath();
}
