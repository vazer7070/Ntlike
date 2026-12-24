using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Ntlike.Core.Deployment;
using Ntlike.Core.Execution;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Planning;
using Ntlike.Core.Security;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Linux.Execution;

/// <summary>
/// Exporte un plan Linux en script PowerShell pour Windows : il contient le script bash de <see cref="BashScriptExporter"/> et le lance
/// dans une distribution WSL. Mêmes secrets demandés, même dossier de secrets. Les opérations de NTLike (publication sur FOG…) sont lancées
/// par PowerShell, entre deux parties du script bash ou après lui : la distribution n'exécute pas les programmes de Windows.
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
    /// <param name="plan">Plan.</param>
    /// <param name="fileName">Nom du script, pour son aide.</param>
    /// <param name="secrets">Résolveur qui a fait ce plan ; null : les secrets du plan sont résolus.</param>
    public static string Export(BuildPlan plan, string fileName = "construction.ps1", DeferredSecretResolver? secrets = null)
    {
        var bash = BashScriptExporter.Write(plan, "construction.sh", secrets, isForWindows: true);
        var script = bash.Script.TrimEnd('\n');
        var guarded = script.Contains("\n'@", StringComparison.Ordinal);
        var values = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["TITLE"] = plan.Title.ReplaceLineEndings(" "),
            ["HEADER"] = ScriptText.GeneratedHeader(),
            ["FILE"] = CommandLine.Quote(fileName.ReplaceLineEndings(" ")),
            ["WORKSPACE"] = plan.Layout.Root.ReplaceLineEndings(" "),
            ["DISTRIBUTION"] = WslLinuxHost.DefaultDistribution,
            ["QUESTIONS"] = Items(bash.Questions.Select(q => $"@({Text(q.Name)}, {Text(q.Label)}, {Text(q.Kind)}, {Text(q.Variable)}, {(q.IsInBash ? "$true" : "$false")})")),
            ["PARTS"] = Items(Parts(plan.Steps.Count, bash.Operations)),
            ["COUNT"] = plan.Steps.Count.ToString("D3", CultureInfo.InvariantCulture),
            ["PRESET"] = Text(plan.PresetFile),
            ["ROOT"] = Text(plan.Layout.Root),
            ["SCRIPT"] = guarded ? script.Replace("\n'@", $"\n{Guard}'@", StringComparison.Ordinal) : script,
            ["RESTORE"] = guarded ? $".Replace(\"`n{Guard}'@\", \"`n'@\")" : string.Empty,
        };
        return Mark().Replace(LinuxShell.Template("export.ps1"), m => values[m.Groups[1].Value]);
    }

    /// <summary>
    /// Suite des parties : <c>'1-6'</c>, étapes du script bash ; <c>@(numéro, titre, facultative, commande, variables, confirmation)</c>, opération
    /// de NTLike. Une étape qui n'a que des opérations n'est pas dans une partie du script bash.
    /// </summary>
    private static IEnumerable<string> Parts(int count, IReadOnlyList<ExportedOperation> operations)
    {
        var first = 1;
        foreach (var step in operations.GroupBy(o => o.Step))
        {
            if (step.Key > first)
            {
                yield return Text(string.Create(CultureInfo.InvariantCulture, $"{first}-{step.Key - 1}"));
            }

            foreach (var operation in step)
            {
                yield return $"@({operation.Step.ToString(CultureInfo.InvariantCulture)}, {Text(operation.Title)}, {(operation.IsOptional ? "$true" : "$false")}, "
                    + $"@({string.Join(", ", operation.Words.Select(Text))}), "
                    + $"@({string.Join(", ", operation.Secrets.Select(s => Text(s.Variable + "=" + s.Question.Name)))}), {(operation.AsksConfirmation ? "$true" : "$false")})";
            }

            first = step.Key + 1;
        }

        if (first <= count || first == 1)
        {
            yield return Text(string.Create(CultureInfo.InvariantCulture, $"{first}-{Math.Max(first, count)}"));
        }
    }

    private static string Text(string? value) => PowerShellCode.Literal(value);

    /// <summary>Un élément par ligne ; la virgule garde une liste d'un seul élément.</summary>
    private static string Items(IEnumerable<string> items) => string.Concat(items.Select(i => "    ," + i + "\n")).TrimEnd('\n');

    /// <summary>Commande qui lance ce script.</summary>
    /// <param name="path">Fichier du script.</param>
    /// <param name="secrets">Dossier des secrets, ou null.</param>
    public static string Command(string path, string? secrets = null) =>
        "powershell.exe -NoProfile -ExecutionPolicy Bypass -File " + CommandLine.Quote(path) + (secrets is null ? string.Empty : " -Secrets " + CommandLine.Quote(secrets));

    [GeneratedRegex("@@([A-Z]+)@@")]
    private static partial Regex Mark();
}
