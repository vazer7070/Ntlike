using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;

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
        var files = LinuxFileScript.For(LinuxPayload.Files(steps.Select(s => context.Script(s))), Folder, "first-boot");
        return new LinuxStep
        {
            Name = "first-boot",
            Title = "Premier démarrage",
            Phase = PlanPhase.PostSetup,
            Stage = LinuxStage.Deployment,
            Lines = steps.Select(s => s.Title).ToList(),
            Body = files.Body + "\nntl_first_boot_enable",
            Inputs = files.Inputs,
            Secrets = files.Secrets,
        };
    }
}
