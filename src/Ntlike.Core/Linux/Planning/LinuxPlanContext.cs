using System.Globalization;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Planning;

namespace Ntlike.Core.Linux.Planning;

/// <summary>Contexte d'un plan Linux : le contexte commun (preset, espace de travail, secrets, problèmes) et l'image choisie.</summary>
public sealed class LinuxPlanContext(PlanContext common, LinuxImageInfo image)
{
    private int _scripts;

    /// <summary>Contexte commun ; <c>FogPublishPlanner</c> et <c>PxePlanner</c> l'emploient tel quel. <c>Target</c> y reste null.</summary>
    public PlanContext Common { get; } = common;

    public LinuxOptions Options => Common.Preset.Linux;

    public LinuxImageInfo Image { get; } = image;

    /// <summary>Script exécuté dans l'image ou le système qui construit, numéroté dans l'ordre du plan.</summary>
    public LinuxScript Script(LinuxStep step, LinuxPlace place) => new()
    {
        Name = $"{(++_scripts).ToString("D3", CultureInfo.InvariantCulture)}-{step.Name}",
        Place = place,
        Body = step.Body,
        Arguments = step.Arguments,
        Inputs = step.Inputs,
        Secrets = step.Secrets,
    };

    /// <summary>Script du système qui construit : montage, paquetage, ISO.</summary>
    public LinuxScript HostScript(string name, string body, IReadOnlyDictionary<string, string>? hostPaths = null) => new()
    {
        Name = $"{(++_scripts).ToString("D3", CultureInfo.InvariantCulture)}-{name}",
        Place = LinuxPlace.Host,
        Body = body,
        HostPaths = hostPaths ?? new Dictionary<string, string>(),
    };
}
