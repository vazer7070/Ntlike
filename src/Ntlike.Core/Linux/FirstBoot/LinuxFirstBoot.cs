using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Linux.FirstBoot;

/// <summary>
/// Étapes du premier démarrage : déposées dans l'image sous <see cref="Folder"/> avec une unité systemd, exécutées une fois sur chaque
/// poste, puis effacées.
/// </summary>
public static class LinuxFirstBoot
{
    /// <summary>Dossier des étapes sur le poste.</summary>
    public const string Folder = "/var/lib/ntlike";

    /// <summary>Étape de l'image qui dépose les étapes du premier démarrage.</summary>
    public static LinuxStep Embed(LinuxPlanContext context, IReadOnlyList<LinuxStep> steps)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(steps);
        if (steps.Where(Install.LinuxInstallPayload.HasClearSecret).Select(s => s.Title).Distinct().ToList() is { Count: > 0 } secrets)
        {
            context.Common.AddIssue(
                IssueSeverity.Warning, "NTL-LFBT-001", "Secrets lisibles dans l'image jusqu'au premier démarrage.",
                detail: "Effacés dès qu'ils ont servi : " + string.Join(", ", secrets));
        }

        var files = LinuxFileScript.For(LinuxPayload.Files(context, steps), Folder, "first-boot");
        return new LinuxStep
        {
            Name = "first-boot",
            Title = "Premier démarrage",
            Phase = PlanPhase.PostSetup,
            Stage = LinuxStage.Deployment,
            Lines = steps.Select(s => s.Title).ToList(),
            Body = $"rm -rf -- {Folder}\nmkdir -p -m 0700 -- {Folder}\n{files.Body}\nntl_first_boot_enable {(context.Options.FirstBoot.HoldLogin ? 1 : 0)}",
            Inputs = files.Inputs,
            Secrets = files.Secrets,
        };
    }
}
