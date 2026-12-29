using Ntlike.Core.Dism;
using Ntlike.Core.Imaging;
using Ntlike.Core.Languages.Files;
using Ntlike.Core.Languages.Planning;
using Ntlike.Core.Languages.Sources;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.App.Services.Integrate;

/// <summary>Fichiers des langues et des fonctionnalités, et remarques du moteur.</summary>
/// <param name="Needs">Sources lues, supports à télécharger ou à fournir.</param>
/// <param name="Issues">Remarques sur la section « langues ».</param>
/// <param name="Known">Sources déjà employées, absentes du preset, qui conviennent à l'image.</param>
/// <param name="Edition">Édition examinée, ou null.</param>
public sealed record LanguageAnalysis(LanguageNeeds Needs, IReadOnlyList<ValidationIssue> Issues, IReadOnlyList<string> Known, WimImageInfo? Edition);

/// <summary>Lit les sources de langues et interroge le moteur, hors du fil de l'interface.</summary>
public static class LanguageAnalyzer
{
    private const string CodePrefix = "NTL-LANG-";

    /// <summary>Sections du preset qui décident des langues.</summary>
    public static AnalysisRequest CreateRequest(ProjectSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        var preset = session.Preset;
        return AnalysisRequest.FromSession(session, new Preset
        {
            Name = preset.Name,
            Languages = preset.Languages,
            BootImage = preset.BootImage,
            Settings = new SystemSettingsOptions { AllIntl = preset.Settings.AllIntl, UILanguage = preset.Settings.UILanguage },
            Unattend = new UnattendOptions { Enabled = preset.Unattend.Enabled, UILanguage = preset.Unattend.UILanguage },
            Features = new FeatureOptions { CapabilitySource = preset.Features.CapabilitySource },
        });
    }

    /// <param name="memory">Sources déjà employées ; celles du preset y sont ajoutées. Null = ne pas les consulter.</param>
    public static LanguageAnalysis Analyze(AnalysisRequest request, IPlanInputs inputs, LanguageSourceMemory? memory, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(inputs);
        var cached = new AnalysisInputs(inputs, cancellationToken);
        var needs = LanguageNeeds.Of(request.Preset, AnalysisContext.Create(request, cached).Request, cached);
        var issues = ValidationIssues.Merge(PresetValidator.Validate(request.Preset, PresetValidationContexts.FromCatalogs(request.Edition)), needs.Issues)
            .Where(i => i.Code?.StartsWith(CodePrefix, StringComparison.Ordinal) == true)
            .ToList();
        return new LanguageAnalysis(needs, issues, memory is null ? [] : Recall(needs, memory, request.Edition, cached), request.Edition);
    }

    private static List<string> Recall(LanguageNeeds needs, LanguageSourceMemory memory, WimImageInfo? edition, IPlanInputs inputs)
    {
        foreach (var source in needs.Sources.Where(s => s.Option is not null && s.Content is { IsUseful: true }))
        {
            memory.Remember(source.Path);
        }

        return needs.Downloads.Count + needs.ToProvide.Count == 0 ? [] :
        [
            .. memory.Read()
                .Where(path => !needs.Sources.Any(s => WinPath.EqualsPath(s.Path, path)))
                .Where(path => LanguageSource.Read(inputs, path) is { IsUseful: true } source
                    && (source.Build is not { } build || edition?.Build is not { } own || DismCompatibility.ServicingBaseBuild(build) == DismCompatibility.ServicingBaseBuild(own))
                    && (edition is null ? true : edition.IsServer ? source.ClientPacks.Count == 0 : source.ServerPacks.Count == 0)),
        ];
    }
}
