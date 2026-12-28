using Ntlike.Core.Catalog;
using Ntlike.Core.Components;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Updates;

/// <summary>Nettoyage définitif du magasin de composants, confié au poste installé.</summary>
internal static class FirstStartUpdates
{
    internal const string Label = "Nettoyage du magasin de composants en arrière-plan";

    /// <summary>
    /// Ajoute l'extrait qui enregistre la tâche. Elle attend dix minutes après l'ouverture de session, reprend à chaque démarrage et se
    /// supprime une fois le nettoyage fait. À appeler avant le module Post-installation.
    /// </summary>
    public static void Contribute(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context is not { Target.Kind: ImageTargetKind.Install, Preset.Updates.ResetBaseAtFirstStart: true })
        {
            return;
        }

        context.Contributions.SetupCompleteHooks.Add(new PostSetupHook
        {
            Label = Label,
            Order = int.MaxValue,
            PowerShell = PlanningSupport.Script(
            [
                "$ntlScript = @'",
                .. Script().Split('\n'),
                "'@",
                "$ntlScript = $ntlScript.Replace('@LOG@', (Join-Path $NtlikeLogDir 'ResetBase.log').Replace(\"'\", \"''\"))",
                "$ntlCommand = [Convert]::ToBase64String([System.Text.Encoding]::Unicode.GetBytes($ntlScript))",
                "$ntlAction = New-ScheduledTaskAction -Execute (Join-Path $env:SystemRoot 'System32\\WindowsPowerShell\\v1.0\\powershell.exe') -Argument ('-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -EncodedCommand ' + $ntlCommand)",
                "$ntlLogOn = New-ScheduledTaskTrigger -AtLogOn",
                "$ntlLogOn.Delay = 'PT10M'",
                "$ntlStartup = New-ScheduledTaskTrigger -AtStartup",
                "$ntlStartup.Delay = 'PT15M'",
                "$ntlPrincipal = New-ScheduledTaskPrincipal -UserId 'S-1-5-18' -LogonType ServiceAccount -RunLevel Highest",
                "$ntlSettings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -MultipleInstances IgnoreNew -ExecutionTimeLimit (New-TimeSpan -Hours 6)",
                "$null = Register-ScheduledTask -TaskPath '\\NTLike\\' -TaskName 'ResetBase' -Action $ntlAction -Trigger @($ntlLogOn, $ntlStartup) -Principal $ntlPrincipal -Settings $ntlSettings -Force -ErrorAction Stop",
            ]),
        });
    }

    internal static string Script() =>
        EmbeddedTemplates.ReadText("Updates/ResetBase.ps1").Replace("\r\n", "\n", StringComparison.Ordinal).TrimStart('\uFEFF').TrimEnd();
}
