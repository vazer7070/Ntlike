using System.Text;
using System.Text.Json;
using Ntlike.Core.Deployment.Reports;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.PostSetup;

namespace Ntlike.Core.Tests.Deployment.Reports;

/// <summary>
/// Ordinateur simulé pour <c>Report.ps1</c>, exécuté pour de vrai par <c>pwsh</c> : les réponses de Windows (Registre, CIM, canal sécurisé) sont
/// dans un fichier JSON, les tâches planifiées sont remplacées par un fichier témoin. Les fichiers d'état et les journaux sont ceux
/// qu'écrit la post-installation.
/// </summary>
internal sealed class ReportSandbox : IDisposable
{
    public const string Uuid = "4C4C4544-0051-3510-8052-B4C04F4A4E31";

    /// <summary>Doublures de Windows ; <c>$TestRoot</c> est le dossier de l'ordinateur simulé.</summary>
    internal const string Doubles = """
        $TestWindows = ConvertFrom-Json -InputObject ([System.IO.File]::ReadAllText((Join-Path $TestRoot 'windows.json')))
        function Get-ReportValue {
            param([string]$Key, [string]$Name)
            $entry = $TestWindows.registry.PSObject.Properties[($Key -replace '^.*\\', '') + '|' + $Name]
            if (-not $entry) { return $null }
            if ($entry.Value -is [datetime]) { return $entry.Value.ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ') } # PowerShell 7 convertit les dates JSON
            return $entry.Value
        }
        function Get-ReportCim {
            param([string]$Class, [string]$Filter, [string]$Namespace)
            $entry = $TestWindows.cim.PSObject.Properties[$Class]
            if (-not $entry) { return }
            foreach ($item in $entry.Value) {
                if ($item.PSObject.Properties['Name'] -and ($Filter -match "^Name = '(.+)'$") -and ($item.Name -ne $Matches[1])) { continue }
                $item
            }
        }
        function Test-ComputerSecureChannel { [CmdletBinding()] param() return [bool]$TestWindows.channel }
        function Register-ReportTask { [System.IO.File]::WriteAllText((Join-Path $TestRoot 'task'), 'x') }
        function Unregister-ReportTask { [System.IO.File]::Delete((Join-Path $TestRoot 'task')) }
        """;

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("ntlike-report-");

    private readonly string _doubles;

    public ReportSandbox(Preset preset, string doubles = "")
    {
        _doubles = doubles;
        Payload = Directory.CreateDirectory(Path.Combine(Root, "payload")).FullName;
        Logs = Directory.CreateDirectory(Path.Combine(Root, "logs")).FullName;
        Install(preset);
    }

    public string Root => _root.FullName;

    public string Payload { get; }

    public string Logs { get; }

    public Dictionary<string, object?> Registry { get; } = new()
    {
        ["CurrentVersion|EditionID"] = "Professional",
        ["CurrentVersion|DisplayVersion"] = "25H2",
        ["CurrentVersion|CurrentBuildNumber"] = "26200",
        ["CurrentVersion|UBR"] = 6584,
        ["CurrentVersion|InstallDate"] = 1798617600,
        ["Build|Id"] = "20261228-0900-ab12cd34",
        ["Build|Preset"] = "Postes",
        ["Build|Date"] = "2026-12-28T09:00:00Z",
        ["Build|Version"] = "1.0.0",
        ["ActiveComputerName|ComputerName"] = "PC-01",
        ["ComputerName|ComputerName"] = "PC-01",
        ["Control|PEFirmwareType"] = 2,
        ["State|UEFISecureBootEnabled"] = 1,
    };

    public Dictionary<string, object?[]> Cim { get; } = new()
    {
        ["Win32_OperatingSystem"] = [new { LastBootUpTime = DateTime.Now.AddMinutes(-10) }],
        ["Win32_ComputerSystem"] = [new { Manufacturer = "LENOVO", Model = "21CBCTO1WW", PartOfDomain = false, Domain = "WORKGROUP" }],
        ["Win32_BIOS"] = [new { SerialNumber = "PF3ABCDE" }],
        ["Win32_ComputerSystemProduct"] = [new { UUID = Uuid }],
        ["Win32_LogicalDisk"] = [new { Size = 256L << 30, FreeSpace = 180L << 30 }],
        ["Win32_NetworkAdapter"] = [new { MACAddress = "02:15:5D:00:00:21", PNPDeviceID = @"PCI\VEN_8086" }, new { MACAddress = "02:15:5D:00:00:22", PNPDeviceID = @"ROOT\VMS" }],
        ["Win32_NetworkAdapterConfiguration"] = [new { IPAddress = new[] { "192.0.2.21", "fe80::1" } }],
        ["Win32_Tpm"] = [new { SpecVersion = "2.0, 0, 1.59" }],
        ["Win32_EncryptableVolume"] = [new { ProtectionStatus = 0 }],
    };

    public bool Channel { get; set; } = true;

    public bool TaskRegistered => File.Exists(Path.Combine(Root, "task"));

    public string JournalText => File.ReadAllText(Path.Combine(Logs, "Report.log"));

    public string ReportPath => Path.Combine(Logs, ComputerReportScript.OutputFileName);

    public string ScriptPath => Path.Combine(Payload, "Report", "Report.ps1");

    /// <summary>Installe le script du preset.</summary>
    public void Install(Preset preset)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ScriptPath)!);
        File.WriteAllText(ScriptPath, Redirect(ComputerReportScript.Generate(preset), Payload, Logs, Root, Doubles + "\n" + _doubles), new UTF8Encoding(true));
    }

    /// <summary>Remplace un passage du script installé.</summary>
    public void Edit(string old, string replacement)
    {
        var text = File.ReadAllText(ScriptPath);
        Assert.Contains(old, text, StringComparison.Ordinal);
        File.WriteAllText(ScriptPath, text.Replace(old, replacement, StringComparison.Ordinal), new UTF8Encoding(true));
    }

    public ReportSandbox Done()
    {
        State("PostSetup.done", "x");
        return this;
    }

    public void State(string name, string? content)
    {
        var path = Path.Combine([Payload, "State", .. name.Split('\\')]);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (content is null)
        {
            File.Delete(path);
        }
        else
        {
            File.WriteAllText(path, content);
        }
    }

    /// <summary>Résultat d'une phase, tel que la post-installation l'écrit ; les logiciels reportés viennent après elle.</summary>
    public void Phase(string name, int exitCode, params (string Name, string Status, string Message, int Seconds)[] steps) =>
        File.WriteAllText(
            Path.Combine(Logs, name + ".result.json"),
            JsonSerializer.Serialize(new
            {
                script = name,
                preset = "Postes",
                started = DateTimeOffset.Now.AddMinutes(name == "Deferred" ? -2 : -8).ToString("yyyy-MM-ddTHH:mm:sszzz", System.Globalization.CultureInfo.InvariantCulture),
                ended = DateTimeOffset.Now.AddMinutes(name == "Deferred" ? -1 : -3).ToString("yyyy-MM-ddTHH:mm:sszzz", System.Globalization.CultureInfo.InvariantCulture),
                exitCode,
                aborted = false,
                restartPending = false,
                restarts = 1,
                steps = steps.Select(s => new { name = s.Name, status = s.Status, message = s.Message, seconds = s.Seconds }),
            }),
            new UTF8Encoding(true));

    public void Log(string name, params string[] lines) => File.WriteAllLines(Path.Combine(Logs, name + ".log"), lines);

    public PowerShellRun Run(string trigger = "PostSetup", string? script = null, IReadOnlyDictionary<string, string>? environment = null)
    {
        WriteWindows(Root);
        var variables = new Dictionary<string, string>(environment ?? new Dictionary<string, string>())
        {
            ["ProgramData"] = Directory.CreateDirectory(Path.Combine(Root, "programdata")).FullName,
            ["SystemDrive"] = "C:",
        };
        return PowerShellRunner.RunFile(script ?? ScriptPath, variables, trigger: trigger);
    }

    /// <summary>Écrit ce que répondent les doublures de Windows.</summary>
    public void WriteWindows(string root) =>
        File.WriteAllText(Path.Combine(root, "windows.json"), JsonSerializer.Serialize(new { registry = Registry, cim = Cim, channel = Channel }));

    /// <summary>Exécute le script et relit le rapport écrit.</summary>
    public ComputerReport Report(string trigger = "PostSetup")
    {
        var run = Run(trigger);
        Assert.True(run.ExitCode == 0, run.StandardOutput + run.StandardError + (File.Exists(Path.Combine(Logs, "Report.log")) ? JournalText : string.Empty));
        return ComputerReport.Parse(File.ReadAllText(ReportPath)) ?? throw new InvalidOperationException("Rapport illisible.");
    }

    public string Write(string name, string content)
    {
        var path = Path.Combine(Root, name);
        File.WriteAllText(path, content, new UTF8Encoding(true));
        return path;
    }

    public void Dispose() => _root.Delete(recursive: true);

    /// <summary>Redirige la racine, les journaux et le verrou du script vers un ordinateur simulé.</summary>
    internal static string Redirect(string script, string payload, string logs, string root, string doubles)
    {
        var lines = script.Split("\r\n").ToList();
        void Replace(string prefix, string value)
        {
            var index = Assert.Single(Enumerable.Range(0, lines.Count), i => lines[i].StartsWith(prefix, StringComparison.Ordinal));
            lines[index] = prefix + value;
        }

        var machine = Path.GetFileName(root);
        Replace("$ReportRoot = ", "'" + payload + "'");
        Replace("$ReportLogs = ", "'" + logs + "'");
        Replace("$ReportMutexPrefixes = ", $@"@('Global\{machine}-', 'Local\{machine}-')");
        var execution = lines.IndexOf("# ----- Exécution -----");
        Assert.True(execution > 0);
        lines.InsertRange(execution, ["$TestRoot = '" + root + "'", .. doubles.ReplaceLineEndings("\n").Split('\n')]);
        return string.Join("\r\n", lines);
    }
}
