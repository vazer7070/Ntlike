using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Installed;

/// <summary>État de la tâche qui refait les retraits sur cet ordinateur.</summary>
public sealed record KeepState
{
    public bool Registered { get; init; }

    /// <summary>Preset du script en place.</summary>
    public string Preset { get; init; } = string.Empty;

    /// <summary>Version de Windows à la dernière exécution (« 26200.6584 »).</summary>
    public string Version { get; init; } = string.Empty;

    public DateTimeOffset? Written { get; init; }

    /// <summary>Retraits refaits la dernière fois.</summary>
    public int Removed { get; init; }

    public int Failed { get; init; }

    /// <summary>Journal, ou vide.</summary>
    public string Log { get; init; } = string.Empty;
}

/// <summary>Met en place, ou retire, la tâche qui refait les retraits d'un preset après une mise à jour de Windows.</summary>
public static class InstalledKeep
{
    private const string ScriptName = "ntlike-retraits.ps1";

    public static BuildPlan Plan(InstalledWindows windows, Preset preset, bool remove, BuildRequest request, IToolLocator tools, IPlanInputs? inputs = null)
    {
        ArgumentNullException.ThrowIfNull(windows);
        ArgumentNullException.ThrowIfNull(preset);
        ArgumentNullException.ThrowIfNull(tools);
        var context = InstalledPlanBuilder.CreateContext(preset, request, windows, Security.SecretResolver.Basic, tools, inputs);
        var reference = InstalledReference.Of(context);
        if (!windows.Online)
        {
            context.AddIssue(IssueSeverity.Error, InstalledIssueCodes.OnlineOnly, "La tâche se met en place sur un Windows démarré.");
        }
        else if (!remove && !reference.RemovesAnything)
        {
            context.AddIssue(IssueSeverity.Error, InstalledIssueCodes.NothingToRemoveAgain, "Ce preset ne retire rien : la tâche n'aurait rien à refaire.");
        }

        var plan = InstalledPlanBuilder.NewPlan(context, windows, remove ? "Arrêt des retraits refaits" : "Retraits refaits");
        var script = WinPath.Combine(context.Layout.TempDirectory, "Installed", ScriptName);
        var title = remove ? "Retire la tâche des retraits" : "Retraits après une mise à jour";
        var step = new PlanStep
        {
            Id = context.StepId("keep"),
            Title = title,
            Phase = PlanPhase.Settings,
            Actions =
            [
                new RunProcessAction(context.Tools.PowerShellPath, $"-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File {CommandLine.QuoteAlways(script)} -Action {(remove ? "Unregister" : "Register")} -Report")
                {
                    Description = remove ? $"Supprime {InstalledScript.TaskFullName}" : $"Crée {InstalledScript.TaskFullName}, au démarrage et après chaque mise à jour",
                },
            ],
        };
        InstalledPlanBuilder.Complete(context, plan, windows, [step], script, "Écrit le script des retraits", InstalledScript.Generate(context, reference));
        return plan;
    }
}
