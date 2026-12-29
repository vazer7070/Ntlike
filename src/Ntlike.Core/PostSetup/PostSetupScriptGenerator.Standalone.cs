using System.Security.Cryptography;
using System.Text;
using Ntlike.Core.Presets;

namespace Ntlike.Core.PostSetup;

/// <summary>Script d'un paquet qui installe un seul logiciel (snapin FOG).</summary>
internal static partial class PostSetupScriptGenerator
{
    private static readonly Lazy<string> SnapinLibrary = new(() => LoadTemplate("Snapin"));

    /// <summary>
    /// Script du paquet : il installe le logiciel de <paramref name="model"/> (<see cref="PostSetupAnalyzer.AnalyzeStandalone"/>)
    /// avec les fichiers placés à côté de lui. Aucune date n'y figure : il ne change qu'avec le preset.
    /// </summary>
    /// <param name="model">Le logiciel.</param>
    /// <param name="report">Écrit aussi ce que le logiciel est devenu, pour le rapport de la correction d'un Windows installé.</param>
    internal static string StandaloneScript(PostSetupModel model, bool report = false)
    {
        ArgumentNullException.ThrowIfNull(model);
        var software = model.Software.Single();
        model.BuildStamp = string.Empty;
        model.BuildStamp = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(StandaloneText(model, software, report))))[..8];
        return StandaloneText(model, software, report);
    }

    private static string StandaloneText(PostSetupModel model, PlannedSoftware software, bool report)
    {
        var name = PowerShellLiteral.Quote("Snapin-" + software.Key);
        var sb = new StringBuilder();
        AppendHeader(sb, model, "Snapin FOG : installe un logiciel sous le compte SYSTEM, avec les fichiers de ce paquet.");
        AppendConfiguration(sb, model, "System", "Snapin-" + software.Key, PostSetupPaths.FirstLogonMarkerOnTarget, "$PSScriptRoot");
        AppendSoftwareTable(sb, model.Software);
        AppendLibrary(sb);
        sb.Append(SnapinLibrary.Value);

        sb.Append("# ----- Exécution -----").Append(NewLine);
        sb.Append("$script:NtlikeExitCode = 3").Append(NewLine);
        sb.Append("try { [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false) } catch { }").Append(NewLine);
        sb.Append("Start-NtlikeSession -Name ").Append(name).Append(" -FallbackLogDirectories @((Join-Path $env:SystemRoot 'Logs\\NTLike'), (Join-Path $env:TEMP 'NTLike'))").Append(NewLine);
        sb.Append("try {").Append(NewLine);
        if (software.Execution.SecretFile is not null)
        {
            sb.Append(Indent).Append("Protect-NtlikeSecrets").Append(NewLine);
        }

        AppendStep(
            sb,
            "Logiciel : " + software.DisplayName,
            continueOnError: false,
            "Install-NtlikeSoftware -Item $script:NtlikeSoftware[" + PowerShellLiteral.Quote(software.Key) + "]");
        sb.Append(Indent).Append("$script:NtlikeExitCode = Get-NtlikeSnapinExitCode -SessionCode (Complete-NtlikeSession)")
            .Append(software.Execution.RestartAfter == RestartBehavior.Always ? " -RestartAlways" : string.Empty).Append(NewLine);
        AppendFatalHandler(sb);
        sb.Append("finally {").Append(NewLine);
        if (report)
        {
            sb.Append(Indent).Append("Write-NtlikeSoftwareReport -Name ").Append(PowerShellLiteral.Quote(software.DisplayName)).Append(NewLine);
        }

        sb.Append(Indent).Append("Remove-NtlikeSecrets").Append(NewLine);
        sb.Append('}').Append(NewLine).Append(NewLine);
        sb.Append("exit $script:NtlikeExitCode").Append(NewLine);
        return sb.ToString();
    }
}
