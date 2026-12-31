using System.Text;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Deployment;

/// <summary>
/// Outils simulés d'une installation par défaut de l'ADK et de son module WinPE ; djoin.exe et icacls.exe sont donnés par leur
/// nom, sauf chemin choisi par le test.
/// </summary>
internal sealed class FakeAdkTools : IToolLocator
{
    public const string AdkRoot = @"C:\Program Files (x86)\Windows Kits\10\Assessment and Deployment Kit";

    public const string WinPERoot = AdkRoot + @"\Windows Preinstallation Environment";

    public const string OscdimgExe = AdkRoot + @"\Deployment Tools\amd64\Oscdimg\oscdimg.exe";

    public static FakeAdkTools Full { get; } = new();

    public static FakeAdkTools WithoutOscdimg { get; } = new() { OscdimgPath = null };

    public string DismPath => "dism.exe";

    public string RegPath => "reg.exe";

    public string PowerShellPath => "powershell.exe";

    public string? OscdimgPath { get; init; } = OscdimgExe;

    public string? WinPEAddonPath { get; init; } = WinPERoot;

    public string DjoinPath { get; init; } = "djoin.exe";

    public string IcaclsPath { get; init; } = "icacls.exe";
}

/// <summary>Aides communes aux tests du module Déploiement.</summary>
internal static class Deploy
{
    public const string Output = @"C:\NTLike\Output";

    /// <summary>Preset de test (nom fixe), configuré par <paramref name="configure"/>.</summary>
    public static Preset Preset(Action<Preset>? configure = null)
    {
        var preset = new Preset { Name = "Poste NTLike" };
        configure?.Invoke(preset);
        return preset;
    }

    /// <summary>Contexte des étapes globales de fin de plan (aucune image montée).</summary>
    public static PlanContext Global(
        Preset preset,
        BuildRequest? request = null,
        IToolLocator? tools = null,
        IPlanInputs? inputs = null,
        ISecretResolver? secrets = null) =>
        TestContexts.Create(preset, request, kind: null, tools: tools, inputs: inputs, secrets: secrets);

    /// <summary>Codes des problèmes consignés (filtrés par gravité si demandé).</summary>
    public static IReadOnlyList<string> Codes(this PlanContext context, IssueSeverity? severity = null) =>
        context.Issues.Where(i => severity is null || i.Severity == severity).Select(i => i.Code).ToList();

    /// <summary>Fichier écrit sous <c>C:\NTLike\Output</c>.</summary>
    public static WriteTextFileAction OutputFile(this IEnumerable<PlanStep> steps, string relativePath) =>
        steps.WrittenFile(Output + "\\" + relativePath);

    /// <summary>Indique si un fichier est écrit au chemin donné, relatif à <c>C:\NTLike\Output</c>.</summary>
    public static bool WritesOutputFile(this IEnumerable<PlanStep> steps, string relativePath) =>
        steps.ActionsOf<WriteTextFileAction>().Any(a => string.Equals(a.Path, Output + "\\" + relativePath, StringComparison.OrdinalIgnoreCase));

    /// <summary>Étapes dont l'identifiant contient le nom court donné (<c>scope:nom:NNN</c>).</summary>
    public static IReadOnlyList<PlanStep> Named(this IEnumerable<PlanStep> steps, string name) =>
        steps.Where(s => s.Id.Split(':')[1] == name).ToList();

    /// <summary>Noms courts des étapes, dans l'ordre.</summary>
    public static IReadOnlyList<string> Names(this IEnumerable<PlanStep> steps) => steps.Select(s => s.Id.Split(':')[1]).ToList();

    /// <summary>
    /// Vérifie plusieurs scripts Windows PowerShell 5.1 avec un seul processus <c>pwsh</c> : chaque script devient le
    /// corps d'une fonction (les blocs <c>[CmdletBinding()] param()</c> y sont valides).
    /// </summary>
    public static void AssertPowerShell51(params (string Name, string Script)[] scripts) => ScriptChecks.AssertPowerShell51(Together(scripts));

    /// <summary>De même pour des extraits exécutés par un Windows installé, qui n'a pas toujours mieux que PowerShell 4.0.</summary>
    public static void AssertPowerShell40(params (string Name, string Script)[] scripts) => ScriptChecks.AssertPowerShell40(Together(scripts));

    private static string Together((string Name, string Script)[] scripts)
    {
        var builder = new StringBuilder();
        for (var i = 0; i < scripts.Length; i++)
        {
            var (name, script) = scripts[i];
            Assert.DoesNotContain("@@", script);
            builder.Append("# ===== ").Append(name).Append(" =====\n");
            builder.Append("function Test-NtlikeGenerated").Append(i).Append(" {\n");
            builder.Append(script.ReplaceLineEndings("\n")).Append("\n}\n\n");
        }

        return builder.ToString();
    }

    /// <summary>Fins de ligne CRLF uniquement.</summary>
    public static void AssertCrlf(string content)
    {
        for (var i = 0; i < content.Length; i++)
        {
            if (content[i] == '\n')
            {
                Assert.True(i > 0 && content[i - 1] == '\r', $"LF sans CR à la position {i}.");
            }
        }
    }

    /// <summary>Fins de ligne LF uniquement.</summary>
    public static void AssertLf(string content) => Assert.DoesNotContain('\r', content);
}
