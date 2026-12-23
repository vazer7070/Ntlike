using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;

namespace Ntlike.Core.PostSetup;

/// <summary>Logiciel installé seul par un paquet qui contient ses fichiers (snapin FOG).</summary>
internal static partial class PostSetupAnalyzer
{
    /// <summary>
    /// Modèle d'un seul logiciel, installé une fois pour l'ordinateur par le compte SYSTEM, quelle que soit sa phase dans l'image.
    /// </summary>
    /// <param name="context">Contexte d'une étape globale.</param>
    /// <param name="item">Logiciel du preset, laissé tel quel.</param>
    /// <param name="index">Sa position dans <see cref="PostSetupOptions.Software"/>.</param>
    /// <param name="key">Nom court ASCII, unique parmi les paquets du preset.</param>
    /// <param name="issues">Reçoit les problèmes ; sans modèle, la première erreur en donne la raison.</param>
    /// <returns>Null si le logiciel est inutilisable.</returns>
    public static PostSetupModel? AnalyzeStandalone(PlanContext context, SoftwareItem item, int index, string key, List<ValidationIssue> issues)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(issues);
        var options = context.Preset.PostSetup ?? new PostSetupOptions();
        var sink = new IssueSink(issues);
        var model = new PostSetupModel
        {
            PresetName = string.IsNullOrWhiteSpace(context.Preset.Name) ? "NTLike" : context.Preset.Name.Trim(),
            Timestamp = context.Timestamp,
            LogDirectory = ResolveLogDirectory(options.LogDirectory, sink),
            WingetUseClientModule = options.WingetUseClientModule,
            ChocolateyBootstrapUrl = (options.ChocolateyBootstrapUrl ?? string.Empty).Trim(),
            HasCandidates = true,
        };

        var copy = item.Copy();
        copy.Phase = PostSetupPhase.SetupComplete;
        if (item is { Phase: PostSetupPhase.EveryUserFirstLogon, Snapin: not SoftwareSnapin.Only })
        {
            // Option sans effet dans cette phase.
            copy.RestartAfter = RestartBehavior.AtEnd;
        }

        if (AnalyzeSoftware(context, copy, index, index + 1, key, sink) is not { } software)
        {
            return null;
        }

        software.Standalone = true;
        model.Software.Add(software);
        CheckChocolateyAddress(model, sink);
        return model;
    }
}
