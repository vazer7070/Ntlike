using System.Text;
using Ntlike.Core.Catalog;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Domain;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.SecureBoot;
using Ntlike.Core.Unattend;
using PowerShellLiteral = Ntlike.Core.PostSetup.PowerShellLiteral;

namespace Ntlike.Core.Deployment.Reports;

/// <summary>
/// Script <c>Report.ps1</c> : le rapport de l'ordinateur, écrit et envoyé par le compte SYSTEM. Il ne dépend que du preset ; le même texte
/// est dans l'image et dans le snapin FOG. Il porte ce que le preset attend (nom, domaine, logiciels, client FOG) et aucun secret.
/// </summary>
internal static class ComputerReportScript
{
    /// <summary>Dossier du script et de son état, relatif à la charge utile : réservé en écriture aux administrateurs, comme tout <c>C:\Windows</c>.</summary>
    public const string Folder = "Report";

    public const string FileName = "Report.ps1";

    /// <summary>Tâche planifiée qui refait le rapport tant qu'une étape attend.</summary>
    public const string TaskFullName = @"\NTLike\Report";

    /// <summary>Rapport complet, dans le dossier des journaux.</summary>
    public const string OutputFileName = "Report.json";

    private const string NewLine = "\r\n";

    private static readonly Lazy<string> Library = new(() => Load("Report"));

    private static readonly Lazy<string> CallLibrary = new(() => Load("ReportCall"));

    public static string RelativePath => Folder + @"\" + FileName;

    /// <summary>Fonctions des scripts de post-installation qui lancent le rapport.</summary>
    public static string Call => CallLibrary.Value;

    public static bool IsRequested(Preset preset) => preset is { System: PresetSystem.Windows, PostSetup.Report.Enabled: true };

    /// <summary>Script du preset.</summary>
    public static string Generate(Preset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        var options = preset.PostSetup.Report;
        var join = DomainPlanner.EffectiveJoin(preset.Unattend, preset.Domain);
        var joins = join.Mode is DomainJoinMode.Unattend or DomainJoinMode.OfflineBlob or DomainJoinMode.PostSetup or DomainJoinMode.FogClient;
        var rule = RenamesByRule(preset, join.Mode) ? ComputerNameRule.FromPreset(preset) : null;
        var fog = preset.Deployment.Fog;
        var name = PowerShellLiteral.SingleLine(string.IsNullOrWhiteSpace(preset.Name) ? "NTLike" : preset.Name, 100);

        var s = new StringBuilder();
        void Line(string text = "") => s.Append(text).Append(NewLine);
        Line(PowerShellLiteral.Requirement);
        Line("# " + PowerShellLiteral.SingleLine(EmbeddedTemplates.ReadText("Common/GeneratedHeader.txt"), 300));
        Line($"# Rapport de l'ordinateur (preset {name}). Sans argument : refait le rapport et affiche son verdict.");
        Line("# Windows PowerShell 4.0 et suivants ; fichier UTF-8 avec BOM.");
        Line();
        Line("param([ValidateSet('Request', 'PostSetup', 'Task', 'Snapin', 'Register', 'Prepare')][string]$Trigger = 'Request')");
        Line();
        Line("$ErrorActionPreference = 'Stop'");
        Line("$ProgressPreference = 'SilentlyContinue'");
        Line();
        Line("# ----- Configuration générée -----");
        Line("$ReportRoot = " + PayloadConventions.RootPowerShellExpression);
        Line("$ReportLogs = [Environment]::ExpandEnvironmentVariables(" + PowerShellLiteral.Quote(PostSetupAnalyzer.NormalizeLogDirectory(preset.PostSetup.LogDirectory) ?? PostSetupPaths.DefaultLogDirectory) + ")");
        Line("$ReportFirstLogon = [Environment]::ExpandEnvironmentVariables(" + PowerShellLiteral.Quote(PostSetupPaths.FirstLogonMarkerOnTarget) + ")");
        Line("$ReportHome = Join-Path $ReportRoot " + PowerShellLiteral.Quote(Folder));
        Line("$ReportScript = Join-Path $ReportHome " + PowerShellLiteral.Quote(FileName));
        Line("$ReportMutexPrefixes = @('Global\\', 'Local\\')");
        Line("$ReportOptions = @{");
        void Option(string key, string value) => Line($"    {key} = {value}");
        Option("Preset", PowerShellLiteral.Quote(name));
        Option("Folder", PowerShellLiteral.Quote(NormalizeFolder(options.Folder) ?? string.Empty));
        Option("EveryStartup", PowerShellLiteral.Bool(options.EveryStartup));
        Option("Compare", PowerShellLiteral.Bool(options.Compare));
        Option("IgnoredDevices", PowerShellLiteral.StringArray(Patterns(options)));
        Option("Software", PowerShellLiteral.StringArray(Software(preset, PostSetupPhase.SetupComplete)));
        Option("LogonSoftware", PowerShellLiteral.StringArray(Software(preset, PostSetupPhase.FirstLogon)));
        Option("UserSoftware", PowerShellLiteral.StringArray(Software(preset, PostSetupPhase.EveryUserFirstLogon)));
        Option("FirstLogon", PowerShellLiteral.Bool(HasFirstLogon(preset)));
        Option("Name", PowerShellLiteral.Quote(FixedName(preset) ?? string.Empty));
        Option("AsksName", PowerShellLiteral.Bool(AsksName(preset, join.Mode)));
        Option("NameRule", rule is null ? "$null" : "{ " + ComputerNamePatternScript.Invocation(rule) + " }");
        Option("Domain", PowerShellLiteral.Quote(joins ? join.Domain?.Trim() ?? string.Empty : string.Empty));
        Option("Unit", PowerShellLiteral.Quote(joins ? join.OrganizationalUnit?.Trim() ?? string.Empty : string.Empty));
        Option("FogJoins", PowerShellLiteral.Bool(join.Mode == DomainJoinMode.FogClient));
        Option("FogClient", PowerShellLiteral.Bool(fog is { Enabled: true, InstallClient: true } && (Has(fog.ClientMsiPath) || Has(fog.ClientDownloadUrl))));
        Line("}");
        Line();
        if (AsksName(preset, join.Mode))
        {
            Line(PowerShellLiteral.NormalizeNewLines(ComputerNamePrompt.AnswerFunction));
            Line();
        }

        s.Append(Library.Value);
        s.Append(PowerShellLiteral.NormalizeNewLines(ComputerSecureBoot.Script)).Append(NewLine);
        if (rule is not null)
        {
            Line(PowerShellLiteral.NormalizeNewLines(ComputerNamePatternScript.Definition));
            Line();
        }

        Line("# ----- Exécution -----");
        Line("exit (Start-Report -Trigger $Trigger)");
        return s.ToString();
    }

    /// <summary>Nom fixe du preset ; null s'il n'en donne pas.</summary>
    internal static string? FixedName(Preset preset) =>
        preset.Unattend is { Enabled: true, ComputerNameMode: ComputerNameMode.Fixed } unattend && !Has(unattend.CustomAnswerFile) && ComputerNameOption.Check(unattend) is null
            ? unattend.ComputerName?.Trim()
            : null;

    /// <summary>L'ordinateur doit porter le nom saisi pendant l'installation ; le client FOG et un compte créé d'avance donnent le leur.</summary>
    internal static bool AsksName(Preset preset, DomainJoinMode mode) =>
        ComputerNamePrompt.IsAsked(preset.Unattend) && mode is not (DomainJoinMode.FogClient or DomainJoinMode.OfflineBlob);

    /// <summary>La post-installation applique le modèle de nom ; les autres jonctions donnent leur propre nom.</summary>
    internal static bool RenamesByRule(Preset preset, DomainJoinMode mode) =>
        mode is DomainJoinMode.None or DomainJoinMode.Workgroup or DomainJoinMode.PostSetup && ComputerNameRule.FromPreset(preset) is not null;

    /// <summary>Noms, dans les journaux, des logiciels que l'image installe pendant une phase.</summary>
    internal static IReadOnlyList<string> Software(Preset preset, PostSetupPhase phase) =>
        [.. preset.PostSetup.Software.Where(s => s is { Enabled: true, Snapin: not SoftwareSnapin.Only } && s.Phase == phase)
            .Select(s => PowerShellLiteral.SingleLine(s.Name, 120)).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>Chemin réseau du dossier, sans barre finale ; null s'il n'en est pas un.</summary>
    internal static string? NormalizeFolder(string? folder)
    {
        var path = folder?.Trim().Replace('/', '\\').TrimEnd('\\') ?? string.Empty;
        return path.StartsWith(@"\\", StringComparison.Ordinal) && path[2..].Split('\\') is { Length: >= 2 } parts
            && parts.All(p => p.Length > 0 && p.IndexOfAny(['"', '<', '>', '|', '*', '?', ':']) < 0) && !path.Any(char.IsControl)
                ? path
                : null;
    }

    private static IEnumerable<string> Patterns(ComputerReportOptions options) =>
        (options.IgnoredDevices ?? []).Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim().Replace("[", "`[", StringComparison.Ordinal).Replace("]", "`]", StringComparison.Ordinal));

    /// <summary>
    /// Le rapport attend la première session. Ses commandes ne comptent que dans un fichier de réponses intégré : dans les autres cas, rien ne dit ici
    /// que FirstLogon.ps1 les lance.
    /// </summary>
    private static bool HasFirstLogon(Preset preset) =>
        preset.PostSetup.Software.Any(s => s is { Enabled: true, Phase: PostSetupPhase.FirstLogon, Snapin: not SoftwareSnapin.Only })
        || preset.PostSetup.Scripts.Any(s => s is { Enabled: true, Phase: PostSetupPhase.FirstLogon })
        || (preset.Unattend is { Enabled: true, EmbedInImage: true } unattend && !Has(unattend.CustomAnswerFile) && UnattendCommandList.FirstLogon(unattend).Count > 0);

    private static bool Has(string? text) => !string.IsNullOrWhiteSpace(text);

    private static string Load(string name) =>
        PowerShellLiteral.NormalizeNewLines(EmbeddedTemplates.ReadText($"PostSetup/{name}.ps1").TrimStart('\uFEFF')).TrimEnd('\r', '\n') + NewLine + NewLine;
}
