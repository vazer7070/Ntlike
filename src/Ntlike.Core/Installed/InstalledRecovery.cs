using Ntlike.Core.Catalog;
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
/// abandonne le montage, et WinRE reste celui d'avant. Il le reste aussi quand il avait déjà tout.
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
                Report = [.. content.SelectMany(s => s.Report)],
                Actions =
                [
                    new CreateDirectoryAction(mount) { Description = "Dossier de montage" },
                    Script("open", mount, "Vérifie la place de la partition de récupération, puis monte WinRE (reagentc /mountre)"),
                    .. content.SelectMany(s => s.Actions),
                    Close(context.Tools, context.Layout, mount),
                ],
                Finally = [Script("leave", mount, "Abandonne WinRE s'il est resté monté (reagentc /unmountre /discard)")],
            },
        ];
    }

    /// <summary>Enregistre WinRE si quelque chose y a été ajouté, et le dit au rapport ; sinon l'abandonne.</summary>
    internal static PowerShellAction Close(IToolLocator tools, WorkspaceLayout layout, string mount)
    {
        (string Name, string Value)[] variables =
        [
            ("NtlDism", tools.DismPath),
            ("NtlDismLog", layout.DismLogFile),
            ("NtlCleanup", DismArgs.CleanupImage(DismImageRef.Offline(mount), resetBase: true) + " " + CommandLine.Option("ScratchDir", layout.ScratchDirectory)),
            ("NtlChanged", new ReportEntry(ReportSections.Updates, ReportStatus.Changed, "WinRE de l'ordinateur").ToLine()),
        ];
        var script = Script("close", mount, "Nettoie et enregistre WinRE s'il a changé (reagentc /unmountre /commit), puis le réactive si le disque est chiffré");
        return script with
        {
            Script = string.Concat(variables.Select(v => $"${v.Name} = {PowerShellLiteral.Quote(v.Value)}\r\n"))
                + PowerShellLiteral.NormalizeNewLines(EmbeddedTemplates.ReadText("Dism/Common.ps1").TrimStart('\uFEFF')) + "\r\n" + script.Script,
            OutputKind = ProcessOutputKind.Dism,
        };
    }

    internal static PowerShellAction Script(string stage, string mount, string description) => new(
        $"$NtlStage = '{stage}'\r\n$NtlMount = {PowerShellLiteral.Quote(mount)}\r\n$NtlNeeded = {InstalledHost.Literal(NeededBytes)}\r\n"
            + PowerShellLiteral.NormalizeNewLines(InstalledScript.Template("Recovery").TrimStart('\uFEFF')))
    {
        Description = description,
    };
}
