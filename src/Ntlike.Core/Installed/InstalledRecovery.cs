using Ntlike.Core.Components;
using Ntlike.Core.Dism;
using Ntlike.Core.Drivers;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Reports;
using Ntlike.Core.Updates;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;
using PowerShellLiteral = Ntlike.Core.PostSetup.PowerShellLiteral;

namespace Ntlike.Core.Installed;

/// <summary>
/// Mise à jour Safe OS et pilotes de l'environnement de récupération (WinRE) de l'ordinateur démarré : ce que
/// <see cref="BootImageOptions.ServiceWinRE"/> demande pour une image.
/// </summary>
/// <remarks>
/// Suite de commandes de Microsoft (« Add an update package to Windows RE ») : <c>reagentc /mountre</c>, DISM, <c>reagentc /unmountre
/// /commit</c>, puis <c>/disable</c> et <c>/enable</c> si le disque est chiffré. Tout est dans une étape : son échec ou son annulation
/// abandonne le montage, et WinRE reste celui d'avant.
/// </remarks>
internal static class InstalledRecovery
{
    /// <summary>Place libre que Microsoft demande sur la partition de récupération pour mettre WinRE à jour.</summary>
    internal const int NeededBytes = 250 * 1024 * 1024;

    /// <summary>Le preset traite WinRE, et ce Windows est démarré : reagentc ne monte pas le WinRE d'un autre.</summary>
    internal static bool IsRequested(Preset preset, InstalledWindows windows) => preset.BootImage is { ServiceWinRE: true } && windows.Online;

    /// <summary>L'étape, ou rien si aucune mise à jour ni aucun pilote du preset ne va dans WinRE.</summary>
    /// <param name="context">Plan en cours ; il reçoit les remarques sur les fichiers.</param>
    /// <param name="preset">Preset complet.</param>
    /// <param name="windows">Windows à modifier.</param>
    internal static IReadOnlyList<PlanStep> Steps(PlanContext context, Preset preset, InstalledWindows windows)
    {
        if (!IsRequested(preset, windows))
        {
            return [];
        }

        var drivers = preset.Drivers ?? new DriverOptions();
        var copy = InstalledPlanBuilder.CreateContext(
            new Preset
            {
                Name = preset.Name,
                Updates = new UpdateOptions { Packages = preset.Updates.Packages, AutoOrder = preset.Updates.AutoOrder },
                Drivers = new DriverOptions
                {
                    Sources = drivers.Sources,
                    Hardware = drivers.Hardware,
                    SkipDuplicates = drivers.SkipDuplicates,
                    ForceUnsigned = drivers.ForceUnsigned,
                    SkipArchitectureMismatch = drivers.SkipArchitectureMismatch,
                },
            },
            context.Request,
            windows,
            context.Secrets,
            context.Tools,
            context.Inputs);
        var mount = context.Layout.MountDirectoryFor(ImageTargetKind.WinRE);
        copy.Target = new ImageTarget
        {
            Kind = ImageTargetKind.WinRE,
            ImageFile = "Winre.wim",
            Index = 1,
            Name = "Windows RE",
            Info = windows.ToImageInfo(),
            Architecture = windows.Architecture,
            Build = windows.Build,
            MountDirectory = mount,
        };
        List<PlanStep> content = [.. UpdatePlanner.IntegrateUpdates(copy), .. DriverPlanner.AddDrivers(copy)];
        PlanningSupport.AddIssuesOnce(context, copy.Issues);
        if (content.Count == 0)
        {
            context.AddIssue(IssueSeverity.Info, InstalledIssueCodes.NothingForRecovery, "Ni mise à jour Safe OS ni pilote pour WinRE : il n'est pas modifié.", "bootImage.serviceWinRE");
            return [];
        }

        return
        [
            new PlanStep
            {
                Id = context.StepId("installed-winre"),
                Title = "Environnement de récupération (WinRE)",
                Phase = PlanPhase.Updates,
                OnFailure = FailurePolicy.Continue,
                IsLongRunning = true,
                Report = [.. content.SelectMany(s => s.Report), new ReportEntry(ReportSections.Updates, ReportStatus.Changed, "WinRE de l'ordinateur")],
                Actions =
                [
                    new CreateDirectoryAction(mount) { Description = "Dossier de montage" },
                    Script("open", mount, "Vérifie la place de la partition de récupération, puis monte WinRE (reagentc /mountre)"),
                    .. content.SelectMany(s => s.Actions),
                    DismCommand.Create(
                        context,
                        DismArgs.CleanupImage(DismImageRef.Offline(mount), resetBase: true),
                        "Nettoie le magasin de composants de WinRE (/StartComponentCleanup /ResetBase)",
                        servicing: true) with { AllowFailure = true },
                    Script("close", mount, "Enregistre WinRE (reagentc /unmountre /commit), puis le réactive si le disque est chiffré"),
                ],
                Finally = [Script("leave", mount, "Abandonne WinRE s'il est resté monté (reagentc /unmountre /discard)")],
            },
        ];
    }

    internal static PowerShellAction Script(string stage, string mount, string description) => new(
        $"$NtlStage = '{stage}'\r\n$NtlMount = {PowerShellLiteral.Quote(mount)}\r\n$NtlNeeded = {InstalledHost.Literal(NeededBytes)}\r\n"
            + PowerShellLiteral.NormalizeNewLines(InstalledScript.Template("Recovery").TrimStart('\uFEFF')))
    {
        Description = description,
    };
}
