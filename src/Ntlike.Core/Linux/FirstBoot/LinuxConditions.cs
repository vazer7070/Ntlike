using Ntlike.Core.Imaging;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Linux.FirstBoot;

/// <summary><see cref="DeploymentConditions"/> d'une étape Linux, évaluées sur le poste par <c>ntl_unmet</c>.</summary>
public static class LinuxConditions
{
    /// <summary>Arguments de <c>ntl_unmet</c> : <c>CLÉ=MOTIF</c> ; vide sans condition.</summary>
    /// <remarks>« Édition » compare la distribution (<c>ubuntu</c>), sa version (<c>ubuntu-24.04</c>), sa variante (<c>workstation</c>) et son nom complet.</remarks>
    public static IReadOnlyList<string> Arguments(DeploymentConditions? conditions) => conditions is null
        ? []
        :
        [
            .. (conditions.Architectures ?? []).Where(a => a != ImageArchitecture.Unknown).Select(a => "architecture=" + a.ToString().ToLowerInvariant()),
            .. Texts("edition", conditions.Editions),
            .. Texts("manufacturer", conditions.Manufacturers),
            .. Texts("model", conditions.Models),
            .. (conditions.ComputerKinds ?? []).Select(k => "kind=" + k switch
            {
                ComputerKind.Laptop => "laptop",
                ComputerKind.VirtualMachine => "virtualMachine",
                _ => "desktop",
            }),
            .. Texts("name", conditions.ComputerNames),
        ];

    /// <summary>Signale ce qui n'a pas de sens sur Linux : les numéros de build.</summary>
    public static void Check(LinuxCheckContext context, DeploymentConditions? conditions, string path, string code)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (conditions is { MinimumBuild: not null } or { MaximumBuild: not null })
        {
            context.Warn(code, path + ".conditions", "Condition sur le numéro de build ignorée : propre à Windows.");
        }
    }

    private static IEnumerable<string> Texts(string key, List<string>? patterns) =>
        (patterns ?? []).Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => $"{key}={p.Trim()}");
}
