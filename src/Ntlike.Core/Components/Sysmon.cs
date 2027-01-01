using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Components;

/// <summary>
/// Sysmon, fonctionnalité de Windows 11 et de Windows Server 2025 : activée dans l'image, elle n'enregistre rien avant <c>sysmon -i [fichier]</c>,
/// lancé au premier démarrage. Le Sysmon de Sysinternals ne peut pas vivre à côté.
/// </summary>
internal static class Sysmon
{
    public const string FeatureName = "Sysmon";

    private static readonly string[] StandalonePackages = ["Microsoft.Sysinternals.Sysmon", "sysmon"];

    /// <summary>Le logiciel est le Sysmon de Sysinternals.</summary>
    public static bool IsStandalone(SoftwareItem item) =>
        "sysmon".Equals(item.CatalogId?.Trim(), StringComparison.OrdinalIgnoreCase)
        || (item.Kind is SoftwareKind.Winget or SoftwareKind.Chocolatey && StandalonePackages.Contains(item.PackageId?.Trim(), StringComparer.OrdinalIgnoreCase));

    /// <summary>Configuration copiée dans l'image, et extrait qui démarre la surveillance.</summary>
    public static IEnumerable<PlanStep> Start(PlanContext context)
    {
        if (context.Preset.Features?.StartSysmon != true)
        {
            yield break;
        }

        var configuration = Configuration(context);
        var relative = WinPath.Combine(PayloadConventions.SoftwareFolder, FeatureName, "sysmon.xml");
        context.Contributions.SetupCompleteHooks.Add(new PostSetupHook
        {
            Label = "Sysmon",
            Stage = PostSetupHookStage.Final,
            Order = 7,
            PowerShell = PlanningSupport.Script(
            [
                "$ntlSysmon = Join-Path $env:SystemRoot 'System32\\Sysmon.exe'",
                "if (-not (Test-Path -LiteralPath $ntlSysmon)) {",
                "    $ntlCommand = @(Get-Command -Name 'sysmon.exe' -CommandType Application -ErrorAction SilentlyContinue)",
                "    if ($ntlCommand.Count -eq 0) { throw 'sysmon.exe est absent : ce Windows n''a pas la fonctionnalité Sysmon.' }",
                "    $ntlSysmon = $ntlCommand[0].Path",
                "}",
                "$ntlServices = @(Get-Service -Name 'sysmon*' -ErrorAction SilentlyContinue)",
                "if ($ntlServices.Count -eq 0) {",
                "    " + Run("-i", configuration is null ? null : relative),
                "}",
                // Image capturée où il était déjà installé.
                "else {",
                "    foreach ($ntlService in $ntlServices) { if ([string]$ntlService.Status -ne 'Running') { Start-Service -Name $ntlService.Name -ErrorAction Stop } }",
                .. configuration is null ? Array.Empty<string>() : ["    " + Run("-c", relative)],
                "}",
            ]),
        });
        if (configuration is not null)
        {
            yield return new PlanStep
            {
                Id = context.StepId("sysmon-configuration"),
                Title = "Configuration de Sysmon",
                Phase = PlanPhase.Files,
                TargetLabel = context.RequireTarget().Label,
                Actions = [new CopyAction(configuration, context.InImage(PayloadConventions.InImage(relative))) { Recurse = false, Description = $"Copie {WinPath.GetFileName(configuration)}" }],
            };
        }
    }

    private static string Run(string verb, string? file) =>
        "$null = Invoke-NtlikeProcess -FilePath $ntlSysmon -ArgumentList "
        + (file is null ? $"'{verb}'" : $"('{verb} \"' + (Join-Path $NtlikeRoot {PlanningSupport.PowerShellLiteral(file)}) + '\"')")
        + " -TimeoutMinutes 10";

    /// <summary>Fichier de configuration du preset, ou null ; un fichier introuvable est signalé.</summary>
    public static string? Configuration(PlanContext context)
    {
        var path = PlanningSupport.ExpandPath(context, context.Preset.Features?.SysmonConfiguration, out var mediaUnavailable);
        if (mediaUnavailable || (path is not null && PlanningSupport.CanVerify(context, path) && !context.Inputs.FileExists(path)))
        {
            PlanningSupport.AddIssueOnce(
                context,
                IssueSeverity.Error,
                ComponentIssueCodes.SysmonConfigurationMissing,
                $"Configuration de Sysmon introuvable : {PlanningSupport.QuotePath(path ?? context.Preset.Features!.SysmonConfiguration!)}.",
                "features.sysmonConfiguration",
                mediaUnavailable ? PlanningSupport.NoMedia : null);
        }

        return path;
    }
}
