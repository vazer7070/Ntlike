using System.Text;
using Ntlike.Core.Catalog;
using Ntlike.Core.Imaging;
using Ntlike.Core.Installed;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;
using PowerShellLiteral = Ntlike.Core.PostSetup.PowerShellLiteral;

namespace Ntlike.Core.SecureBoot;

/// <summary>Étape de Microsoft sur un ordinateur installé.</summary>
public enum SecureBootStep
{
    /// <summary>Certificats et gestionnaire de démarrage de 2023.</summary>
    Deploy,

    /// <summary>Révocation du PCA 2011 ; ne se défait pas.</summary>
    Revoke,

    /// <summary>Numéro de version minimal du gestionnaire de démarrage ; ne se défait pas.</summary>
    Svn,

    /// <summary>Annule ce que Windows n'a pas encore fait.</summary>
    Stop,
}

/// <summary>
/// Prépare les ordinateurs aux certificats de 2023 : un script autonome, lancé par la post-installation, par un snapin FOG ou sur cet ordinateur.
/// Il relit le micrologiciel avant et après chaque étape ; la tâche de Windows fait la modification.
/// </summary>
public static class SecureBootPreparation
{
    internal const string Folder = "SecureBoot";

    internal const string FileName = "SecureBoot.ps1";

    internal const string RelativePath = Folder + @"\" + FileName;

    private const string NewLine = "\r\n";

    /// <summary>Étapes demandées par un preset, dans l'ordre de Microsoft.</summary>
    public static IReadOnlyList<SecureBootStep> Steps(Preset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        if (preset is not { System: PresetSystem.Windows, SecureBoot: { } options })
        {
            return [];
        }

        var steps = new List<SecureBootStep>();
        if (options.Deploy2023)
        {
            steps.Add(SecureBootStep.Deploy);
        }

        if (options.Revoke2011)
        {
            steps.Add(SecureBootStep.Revoke);
        }

        if (options.ApplySvn)
        {
            steps.Add(SecureBootStep.Svn);
        }

        return steps;
    }

    public static string Label(SecureBootStep step) => step switch
    {
        SecureBootStep.Deploy => "Secure Boot, certificats 2023",
        SecureBootStep.Revoke => "Secure Boot, révocation 2011",
        SecureBootStep.Svn => "Secure Boot, SVN",
        _ => "Secure Boot, arrêt",
    };

    /// <summary>L'étape modifie le micrologiciel sans retour.</summary>
    public static bool IsIrreversible(SecureBootStep step) => step is SecureBootStep.Revoke or SecureBootStep.Svn;

    /// <summary>Script autonome : <c>-Action Deploy|Revoke|Svn|Stop</c>, <c>-Last</c> pour le dernier passage.</summary>
    public static string Script()
    {
        var s = new StringBuilder();
        void Line(string text = "") => s.Append(text).Append(NewLine);
        Line(PowerShellLiteral.Requirement);
        Line("# " + PowerShellLiteral.SingleLine(EmbeddedTemplates.ReadText("Common/GeneratedHeader.txt"), 300));
        Line("param([Parameter(Mandatory = $true)][ValidateSet('Deploy', 'Revoke', 'Svn', 'Stop')][string]$Action, [switch]$Last)");
        Line("$ErrorActionPreference = 'Stop'");
        Line("$ProgressPreference = 'SilentlyContinue'");
        Line("try { [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false) } catch { $null = $_ }");
        Line();
        s.Append(Functions());
        Line(ExecutionMark);
        Line("try { exit (Invoke-NtlikeSbPrepare -Action $Action -Last:$Last) }");
        Line("catch { [Console]::Error.WriteLine($_.Exception.Message); exit 1 }");
        return s.ToString();
    }

    private static string Functions() => string.Concat(new[] { ComputerSecureBoot.Script, EmbeddedTemplates.ReadText("SecureBoot/Prepare.ps1") }
        .Select(text => PowerShellLiteral.NormalizeNewLines(text.TrimStart('\uFEFF')).TrimEnd('\r', '\n') + NewLine + NewLine));

    internal const string ExecutionMark = "# ----- Exécution -----";

    /// <summary>
    /// Extraits de la post-installation, après la jonction au domaine. Une étape demande un redémarrage : elle a donc plusieurs passages, et seul le
    /// dernier est un échec si elle n'est pas terminée ; un passage refusé avant lui est reporté au suivant. À appeler avant le module
    /// Post-installation.
    /// </summary>
    internal static void Contribute(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Target is not { Kind: ImageTargetKind.Install })
        {
            return;
        }

        var order = int.MaxValue - 100;
        foreach (var step in Steps(context.Preset))
        {
            var passes = step == SecureBootStep.Deploy ? 3 : 2;
            for (var pass = 1; pass <= passes; pass++)
            {
                var last = pass == passes;
                context.Contributions.SetupCompleteHooks.Add(new PostSetupHook
                {
                    Label = Label(step) + (pass == 1 ? string.Empty : $" ({pass})"),
                    Order = order++,
                    RestartAfter = last ? RestartBehavior.AtEnd : RestartBehavior.WhenRequested,
                    PowerShell = "$ntlCode = Invoke-NtlikeProcess -FilePath (Get-NtlikePowerShellPath) -ArgumentList ('-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{0}\" -Action "
                        + step + (last ? " -Last" : string.Empty) + "' -f (Join-Path $NtlikeRoot " + PowerShellLiteral.Quote(RelativePath) + ")) -RetryExitCodes @() -TimeoutMinutes 10 -NoThrow" + NewLine
                        + "if (@(0, 3010) -notcontains $ntlCode) { Set-NtlikeStepStatus -Status '" + (last ? "Failed" : "Deferred")
                        + "' -Message $(if ($NtlikeProcessError) { $NtlikeProcessError } else { 'code {0}' -f $ntlCode }) }",
                });
            }
        }
    }

    /// <summary>Étapes sur l'ordinateur démarré.</summary>
    internal static IEnumerable<PlanStep> OnlineSteps(PlanContext context) =>
        Steps(context.Preset).Select(step => OnlineStep(context, step));

    /// <summary>Plan d'une seule étape sur cet ordinateur ; relancée, elle reprend où elle en est.</summary>
    public static BuildPlan Plan(InstalledWindows windows, SecureBootStep step, BuildRequest request, IToolLocator tools)
    {
        ArgumentNullException.ThrowIfNull(windows);
        ArgumentNullException.ThrowIfNull(tools);
        var preset = new Preset { Name = Label(step), SecureBoot = { Revoke2011 = step == SecureBootStep.Revoke, ApplySvn = step == SecureBootStep.Svn } };
        var context = InstalledPlanBuilder.CreateContext(preset, request, windows, Security.SecretResolver.Basic, tools, null);
        Warn(context);
        var plan = InstalledPlanBuilder.NewPlan(context, windows, Label(step));
        // Seule dans son plan, l'étape en donne l'issue : refusée, en échec, ou redémarrage nécessaire.
        InstalledPlanBuilder.Complete(context, plan, windows, [OnlineStep(context, step, FailurePolicy.Abort)], null, string.Empty, null);
        return plan;
    }

    private const int Refused = 10;

    /// <summary>
    /// Étape sur l'ordinateur démarré ; son script finit par 3010 quand un redémarrage est nécessaire, comme les autres étapes, et par
    /// <see cref="PowerShellAction.RefusalExitCode"/> quand il a refusé avant d'avoir rien modifié.
    /// </summary>
    internal static PlanStep OnlineStep(PlanContext context, SecureBootStep step, FailurePolicy onFailure = FailurePolicy.Continue) => new()
    {
        Id = context.StepId("installed-secureboot"),
        Title = Label(step),
        Phase = PlanPhase.Registry,
        OnFailure = onFailure,
        IsLongRunning = true,
        Actions =
        [
            new PowerShellAction("$ErrorActionPreference = 'Stop'" + NewLine + Functions()
                + "try { $NtlCode = Invoke-NtlikeSbPrepare -Action " + step + " }" + NewLine
                + "catch { if ($NtlSbTouched) { throw }; [Console]::Error.WriteLine($_.Exception.Message); exit " + PowerShellLiteral.Int(Refused) + " }" + NewLine
                + "if ($NtlCode -eq 3010) { exit 3010 }" + NewLine)
            {
                Description = Label(step),
                RefusalExitCode = Refused,
            },
        ],
    };

    /// <summary>Dit une fois ce qui ne se défait pas.</summary>
    internal static void Warn(PlanContext context)
    {
        var steps = Steps(context.Preset);
        if (steps.Contains(SecureBootStep.Revoke))
        {
            context.AddIssue(
                IssueSeverity.Warning,
                SecureBootIssues.Revocation,
                "Révoquer 2011 ne se défait pas : supports et serveurs PXE signés en 2011 ou trop anciens ne démarreront plus ces PC.",
                "secureBoot.revoke2011",
                "Réinstaller Windows n'y change rien ; désactiver Secure Boot permet encore de démarrer un ancien support. Un Windows à jour d'avril 2026 ou après refuse aussi les gestionnaires de démarrage de SVN inférieur à 5.0. Avant : clés BitLocker sauvegardées, support de récupération et chargeurs PXE de 2023 prêts.");
        }

        if (steps.Contains(SecureBootStep.Svn))
        {
            context.AddIssue(
                IssueSeverity.Warning,
                SecureBootIssues.MinimumVersion,
                "Le SVN ne se défait pas : les gestionnaires de démarrage plus anciens ne démarreront plus ces PC.",
                "secureBoot.applySvn",
                "Un support fait avant la dernière mise à jour de Windows peut être refusé : refaites ISO, clés et kits avec une image à jour.");
        }
    }
}
