using System.Text;
using System.Text.RegularExpressions;
using Ntlike.Core.Deployment;
using Ntlike.Core.Execution;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Linux.Execution;

/// <summary>
/// Exporte un plan Linux en script PowerShell pour Windows : il contient le script bash de <see cref="BashScriptExporter"/> et le lance
/// dans une distribution WSL. Mêmes secrets demandés, même dossier de secrets.
/// </summary>
public static partial class WslScriptExporter
{
    public const string FileExtension = ".ps1";

    /// <summary>UTF-8 avec BOM, nécessaire à Windows PowerShell 5.1.</summary>
    public static Encoding FileEncoding { get; } = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);

    /// <summary>Marque placée devant une ligne qui fermerait le texte de PowerShell.</summary>
    private const string Guard = "#ntlike#";

    /// <exception cref="ArgumentException">Le plan n'est pas un plan Linux.</exception>
    /// <exception cref="NotSupportedException">Une action n'a pas d'équivalent en bash.</exception>
    public static string Export(BuildPlan plan, string fileName = "construction.ps1")
    {
        var script = new BashScriptExporter().Export(plan).TrimEnd('\n');
        var guarded = script.Contains("\n'@", StringComparison.Ordinal);
        var values = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["TITLE"] = plan.Title.ReplaceLineEndings(" "),
            ["HEADER"] = ScriptText.GeneratedHeader(),
            ["FILE"] = CommandLine.Quote(fileName.ReplaceLineEndings(" ")),
            ["WORKSPACE"] = plan.Layout.Root.ReplaceLineEndings(" "),
            ["DISTRIBUTION"] = WslLinuxHost.DefaultDistribution,
            ["SCRIPT"] = guarded ? script.Replace("\n'@", $"\n{Guard}'@", StringComparison.Ordinal) : script,
            ["RESTORE"] = guarded ? $".Replace(\"`n{Guard}'@\", \"`n'@\")" : string.Empty,
        };
        return Mark().Replace(LinuxShell.Template("export.ps1"), m => values[m.Groups[1].Value]);
    }

    /// <summary>Commande qui lance ce script.</summary>
    /// <param name="path">Fichier du script.</param>
    /// <param name="secrets">Dossier des secrets, ou null.</param>
    public static string Command(string path, string? secrets = null) =>
        "powershell.exe -NoProfile -ExecutionPolicy Bypass -File " + CommandLine.Quote(path) + (secrets is null ? string.Empty : " -Secrets " + CommandLine.Quote(secrets));

    [GeneratedRegex("@@([A-Z]+)@@")]
    private static partial Regex Mark();
}
