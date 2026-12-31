using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ntlike.Core.Catalog;
using Ntlike.Core.Components;
using Ntlike.Core.Components.System;
using Ntlike.Core.Deployment.Reports;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;
using PowerShellLiteral = Ntlike.Core.PostSetup.PowerShellLiteral;

namespace Ntlike.Core.Installed;

/// <summary>
/// Script autonome (Windows PowerShell 4.0 et suivants) d'un preset pour un Windows installé : il compare, corrige, et tient la tâche qui refait les
/// retraits. NTLike, la tâche planifiée et le snapin FOG lancent le même texte ; il ne dépend que du preset et n'a aucun secret.
/// </summary>
/// <remarks>
/// Les retraits de fichiers, de tâches, de services et d'applications système sont ceux d'une image (<c>Templates/Components</c>) : une
/// comparaison y remplace <c>Invoke-NtlRemoval</c>, et note ce qui serait retiré.
/// </remarks>
public static class InstalledScript
{
    /// <summary>Script et état de la tâche, dans la charge utile.</summary>
    public const string Folder = "Installed";

    public const string FileName = "Installed.ps1";

    /// <summary>Tâche qui refait les retraits.</summary>
    public const string TaskFullName = @"\NTLike\Keep";

    public const string RelativePath = Folder + @"\" + FileName;

    private const string NewLine = "\r\n";

    internal const string ExecutionMark = "# ----- Exécution -----";

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>L'image porte le script : son rapport compare, ou la tâche refait les retraits.</summary>
    internal static bool IsRequested(Preset preset) => ImageRemovesAgain(preset) || (ComputerReportScript.IsRequested(preset) && preset.PostSetup.Report.Compare);

    /// <summary>Le preset demande que ses retraits soient refaits, et il en a.</summary>
    internal static bool RemovesAgain(Preset preset) =>
        preset is { System: PresetSystem.Windows, Components.RemoveAgain: true } && InstalledReference.Of(InstalledPlanBuilder.CreateContext(preset, new BuildRequest(), null, Security.SecretResolver.Basic, null, null)).RemovesAnything;

    /// <summary>L'image porte la tâche : <see cref="ForImage"/> a des retraits à refaire.</summary>
    internal static bool ImageRemovesAgain(Preset preset) => RemovesAgain(InstalledLanguages.ForImage(preset));

    /// <summary>Script porté par une image : ce que le preset règle ailleurs dans l'image n'y est pas une différence.</summary>
    internal static string ForImage(Preset preset, IPlanInputs? inputs = null) => Generate(PresetOfImage(preset), inputs);

    /// <summary>Ce qu'un ordinateur installé depuis l'image du preset doit avoir.</summary>
    internal static Preset PresetOfImage(Preset preset) => InstalledEdition.ForImage(InstalledLanguages.ForImage(preset));

    /// <summary>Script d'un preset, pour tout ordinateur dont la version est celle de <paramref name="windows"/> (null : inconnue).</summary>
    public static string Generate(Preset preset, IPlanInputs? inputs = null, InstalledWindows? windows = null)
    {
        ArgumentNullException.ThrowIfNull(preset);
        var context = InstalledPlanBuilder.CreateContext(preset, new BuildRequest(), windows, Security.SecretResolver.Basic, null, inputs);
        return Generate(context, InstalledReference.Of(context));
    }

    internal static string Generate(PlanContext context, InstalledReference reference)
    {
        var preset = context.Preset;
        var software = Software(preset);
        var s = new StringBuilder();
        void Line(string text = "") => s.Append(text).Append(NewLine);
        Line(PowerShellLiteral.Requirement);
        Line("# " + PowerShellLiteral.SingleLine(EmbeddedTemplates.ReadText("Common/GeneratedHeader.txt"), 300));
        Line($"# Windows installé et preset {PowerShellLiteral.SingleLine(reference.Preset, 100)}. Sans argument : compare, sans rien modifier.");
        Line("# Windows PowerShell 4.0 et suivants ; fichier UTF-8 avec BOM. Codes : 0 conforme ou fait, 3010 redémarrage, 7 fait en partie, 9 occupé, 10 différences.");
        Line();
        Line("param(");
        Line("    [ValidateSet('Check', 'Apply', 'Again', 'Register', 'Unregister', 'System')][string]$Action = 'Check',");
        Line("    [string]$Section,");
        Line("    [string]$Computer,");
        Line("    [string]$Mount,");
        Line("    [string]$Output,");
        Line("    [string]$SecretFile,");
        Line("    [string]$Marker,");
        Line("    [switch]$Users,");
        Line("    [switch]$IfUpdated,");
        Line("    [switch]$Report");
        Line(")");
        Line();
        Line("$ErrorActionPreference = 'Stop'");
        Line("$ProgressPreference = 'SilentlyContinue'");
        Line("try { [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false) } catch { $null = $_ }");
        Line("if ($Report) { $NtlReport = $true }");
        Line();
        Line("# ----- Configuration générée -----");
        Line("$NtlScript = $PSCommandPath");
        Line("$NtlHome = Join-Path " + PayloadConventions.RootPowerShellExpression + " " + PowerShellLiteral.Quote(Folder));
        Line(LogsLine(preset, "NtlLogs"));
        Line("$NtlMutex = 'Global\\NTLike-Installed'");
        Line("$NtlRemovals = @('apps', 'capabilities', 'features', 'languages', 'packages', 'paths', 'tasks', 'services', 'drivers')");
        Line("$NtlHost = @{ Mount = ($env:SystemDrive + '\\'); Online = $true; Software = 'SOFTWARE'; System = 'SYSTEM'; User = ''; Users = [bool]$Users }");
        Line("if ($Mount) { $NtlHost = @{ Mount = $Mount; Online = $false; Software = 'NTLIKE_SOFTWARE'; System = 'NTLIKE_SYSTEM'; User = ''; Users = $false } }");
        Line("$NtlSecrets = @{}");
        Line("if ($SecretFile) {");
        Line("    # Lu par .NET : Windows peut écrire dans un journal les paramètres d'une commande.");
        Line("    foreach ($NtlLine in [System.IO.File]::ReadAllLines($SecretFile)) { $NtlAt = $NtlLine.IndexOf('='); if ($NtlAt -gt 0) { $NtlSecrets[$NtlLine.Substring(0, $NtlAt)] = $NtlLine.Substring($NtlAt + 1) } }");
        Line("    [System.IO.File]::Delete($SecretFile)");
        Line("    $NtlLine = $null");
        Line("}");
        Line("$NtlReference = ConvertFrom-Json -InputObject @'");
        Line(Compact(reference));
        Line("'@");
        Line("$NtlSoftware = @(");
        foreach (var item in software)
        {
            Line("    @{ Name = " + PowerShellLiteral.Quote(PowerShellLiteral.SingleLine(item.Name, 120))
                + "; Chocolatey = " + PowerShellLiteral.Quote(item.Kind == SoftwareKind.Chocolatey ? PowerShellLiteral.SingleLine(item.PackageId, 200) : null)
                + "; Conditions = " + PostSetupScriptGenerator.Conditions(item.Conditions)
                + "; Detection = " + PostSetupScriptGenerator.Detection(item.Detection) + " }");
        }

        Line(")");
        Line();
        Text(RemovalPatterns.PowerShellFunctions);
        Text(SystemScripts.Template("Common.ps1"));
        Text(Template("Library"));
        Text(Template("System"));
        Text(Template("Languages"));
        Text(Template("Edition"));
        Function("Invoke-NtlSystemApps", "SystemApps.ps1", "patterns", "protected", "software", "mount");
        Function("Invoke-NtlPaths", "Paths.ps1", "patterns", "protected", "services", "system", "mount");
        Function("Invoke-NtlTasks", "Tasks.ps1", "patterns", "protected", "software", "mount");
        Function("Invoke-NtlServices", "Services.ps1", "patterns", "protected", "system");
        if (software.Count > 0)
        {
            Line("$script:NtlikeUtf8Bom = New-Object System.Text.UTF8Encoding($true)");
            Line("function Get-NtlikePowerShellPath { return (Join-Path $env:SystemRoot 'System32\\WindowsPowerShell\\v1.0\\powershell.exe') }");
            Text(EmbeddedTemplates.ReadText("PostSetup/Conditions.ps1"));
        }

        Text(Template("Main"));
        Line(ExecutionMark);
        Line("exit (Invoke-NtlMain)");
        return s.ToString();

        void Text(string text)
        {
            s.Append(PowerShellLiteral.NormalizeNewLines(text.TrimStart('\uFEFF')).TrimEnd('\r', '\n')).Append(NewLine).Append(NewLine);
        }

        void Function(string name, string template, params string[] parameters)
        {
            Line("function " + name + " {");
            Line("    param(" + string.Join(", ", parameters.Select(p => "$" + p)) + ")");
            Text(SystemScripts.Template(template));
            Line("}");
            Line();
        }
    }

    /// <summary>Logiciels que le preset installe pour l'ordinateur.</summary>
    internal static IReadOnlyList<SoftwareItem> Software(Preset preset) =>
        [.. (preset.PostSetup?.Software ?? []).Where(i => i is { Enabled: true } && !string.IsNullOrWhiteSpace(i.Name) && IsProgram(i))];

    /// <summary>Un script ou un fichier .reg sans détection ne laisse rien à reconnaître.</summary>
    internal static bool IsProgram(SoftwareItem item) => item.Detection is not null || item.Kind is not (SoftwareKind.PowerShell or SoftwareKind.Command or SoftwareKind.Registry);

    /// <summary>Dossier des journaux du preset, dans une variable.</summary>
    internal static string LogsLine(Preset preset, string variable) =>
        $"${variable} = [Environment]::ExpandEnvironmentVariables({PowerShellLiteral.Quote(PostSetupAnalyzer.NormalizeLogDirectory(preset.PostSetup?.LogDirectory) ?? PostSetupPaths.DefaultLogDirectory)})";

    internal static string Template(string name) => EmbeddedTemplates.ReadText($"Installed/{name}.ps1");

    /// <summary>Sur une ligne : une chaîne littérale de PowerShell ne se ferme qu'en début de ligne.</summary>
    private static string Compact(InstalledReference reference) => JsonSerializer.Serialize(reference, Json);
}
