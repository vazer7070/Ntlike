using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ntlike.Core.Installed;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Reports;
using Ntlike.Core.Tests.Dism.Planning;

namespace Ntlike.Core.Tests.Installed;

/// <summary>
/// Ordinateur Windows simulé, qui garde son état d'une exécution à l'autre : le vrai script (<see cref="InstalledScript"/>) y tourne avec
/// <c>pwsh</c>. Registre, applications, capacités, fonctionnalités, tâches et pilotes sont des doublures ; les fichiers sont vrais.
/// </summary>
internal sealed class InstalledSandbox : IDisposable
{
    private const string FakeRegistry = """
        Add-Type -TypeDefinition @'
        using System;
        using System.Collections.Generic;
        using System.IO;
        using System.Linq;
        using System.Text;

        namespace Ntlike.Offline
        {
            public static class Registry
            {
                public static bool Online;
                private static readonly SortedDictionary<string, SortedDictionary<string, Data>> Keys = new SortedDictionary<string, SortedDictionary<string, Data>>(StringComparer.OrdinalIgnoreCase);

                public static void Load(string file)
                {
                    foreach (string line in File.ReadAllLines(file))
                    {
                        string[] f = line.Split('\t');
                        CreateKey(f[0]);
                        if (f.Length < 4) { continue; }
                        string text = f[3].Replace("\\n", "\n");
                        Keys[f[0]][f[1]] = f[2] == "d" ? new Data(4, BitConverter.GetBytes(int.Parse(text)))
                            : f[2] == "m" ? new Data(7, Encoding.Unicode.GetBytes(text.Replace("\n", "\0") + "\0\0"))
                            : f[2] == "s" ? new Data(1, Encoding.Unicode.GetBytes(text + "\0"))
                            : f[2] == "x" ? new Data(2, Encoding.Unicode.GetBytes(text + "\0"))
                            : new Data(f[2] == "b" ? 3 : int.Parse(f[2]), Convert.FromHexString(text));
                    }
                }

                private sealed class Data
                {
                    public readonly int Type;
                    public readonly byte[] Bytes;

                    public Data(int type, byte[] bytes) { Type = type; Bytes = bytes; }

                    public object Value
                    {
                        get
                        {
                            string text = Type == 1 || Type == 2 || Type == 7 ? Encoding.Unicode.GetString(Bytes) : null;
                            return Type == 4 ? (object)BitConverter.ToInt32(Bytes, 0) : Type == 7 ? text.Split(new char[] { '\0' }, StringSplitOptions.RemoveEmptyEntries) : text != null ? (object)text.TrimEnd('\0') : Bytes;
                        }
                    }
                }

                public static void Save(string file)
                {
                    List<string> lines = new List<string>();
                    foreach (var key in Keys)
                    {
                        lines.Add(key.Key);
                        foreach (var value in key.Value)
                        {
                            object v = value.Value.Value;
                            int type = value.Value.Type;
                            string kind = type == 1 ? "s" : type == 2 ? "x" : type == 3 ? "b" : type == 4 ? "d" : type == 7 ? "m" : type.ToString();
                            string text = v is string[] ? string.Join("\n", (string[])v) : v is byte[] ? Convert.ToHexString((byte[])v) : v.ToString();
                            lines.Add(key.Key + "\t" + value.Key + "\t" + kind + "\t" + text.Replace("\n", "\\n"));
                        }
                    }
                    File.WriteAllLines(file, lines);
                }

                public static bool Exists(string key) { return Keys.ContainsKey(Check(key)); }

                public static string[] SubKeys(string key)
                {
                    string prefix = Check(key) + "\\";
                    return Keys.Keys.Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && k.IndexOf('\\', prefix.Length) < 0).Select(k => k.Substring(prefix.Length)).ToArray();
                }

                public static string[] ValueNames(string key) { return Exists(key) ? Keys[key].Keys.ToArray() : new string[0]; }

                public static object Read(string key, string name)
                {
                    Data data;
                    return Exists(key) && Keys[key].TryGetValue(name, out data) ? data.Value : null;
                }

                public static byte[] ReadBytes(string key, string name, out int type)
                {
                    Data data;
                    type = 0;
                    if (!Exists(key) || !Keys[key].TryGetValue(name, out data)) { return null; }
                    type = data.Type;
                    return data.Bytes;
                }

                // Copie d'une ruche : une comparaison lit celle du profil par défaut.
                public static void Copy(string from, string to)
                {
                    CreateKey(to);
                    foreach (string key in Keys.Keys.Where(k => k.StartsWith(from + "\\", StringComparison.OrdinalIgnoreCase)).ToArray())
                    {
                        CreateKey(to + key.Substring(from.Length));
                        foreach (var value in Keys[key]) { Keys[to + key.Substring(from.Length)][value.Key] = value.Value; }
                    }
                }

                public static void CreateKey(string key)
                {
                    Check(key);
                    for (int i = key.IndexOf('\\'); ; i = key.IndexOf('\\', i + 1))
                    {
                        string part = i < 0 ? key : key.Substring(0, i);
                        if (!Keys.ContainsKey(part)) { Keys[part] = new SortedDictionary<string, Data>(StringComparer.OrdinalIgnoreCase); }
                        if (i < 0) { return; }
                    }
                }

                public static void Write(string key, string name, object value)
                {
                    CreateKey(key);
                    Keys[key][name] = value is int ? new Data(4, BitConverter.GetBytes((int)value)) : value is string[] ? new Data(7, Encoding.Unicode.GetBytes(string.Join("\0", (string[])value) + "\0\0")) : new Data(1, Encoding.Unicode.GetBytes((string)value + "\0"));
                }

                public static void WriteBytes(string key, string name, int type, byte[] data)
                {
                    CreateKey(key);
                    if (Keys[key].ContainsKey("REFUS")) { throw new InvalidOperationException("Accès refusé"); }
                    // UCPD : l'écriture semble réussir.
                    if (Keys[key].ContainsKey("MUET")) { return; }
                    Keys[key][name] = new Data(type, data);
                }

                public static bool DeleteValue(string key, string name) { return Exists(key) && Keys[key].Remove(name); }

                public static bool DeleteKey(string key)
                {
                    if (!Exists(key)) { return false; }
                    if (Keys[key].ContainsKey("REFUS")) { throw new InvalidOperationException("Accès refusé"); }
                    foreach (string k in Keys.Keys.Where(k => k.Equals(key, StringComparison.OrdinalIgnoreCase) || k.StartsWith(key + "\\", StringComparison.OrdinalIgnoreCase)).ToArray()) { Keys.Remove(k); }
                    return true;
                }

                private static string Check(string key)
                {
                    if (string.IsNullOrEmpty(key) || key.EndsWith("\\") || (!Online && !key.StartsWith("NTLIKE_", StringComparison.Ordinal))) { throw new ArgumentException(key); }
                    return key;
                }
            }
        }
        '@

        """;

    private const string Doubles = """
        $TestStatePath = Join-Path $TestRoot 'etat.json'
        $TestState = ConvertFrom-Json -InputObject ([System.IO.File]::ReadAllText($TestStatePath))
        function Write-TestCall { param([string]$Text) [System.IO.File]::AppendAllText((Join-Path $TestRoot 'appels.txt'), $Text + "`n") }
        function Get-AppxProvisionedPackage { param([switch]$Online, [string]$Path) foreach ($n in $TestState.provisioned) { [pscustomobject]@{ DisplayName = ($n -split '_')[0]; PackageName = $n } } }
        function Remove-AppxProvisionedPackage { param([switch]$Online, [string]$Path, [string]$PackageName) $TestState.provisioned = @($TestState.provisioned | Where-Object { $_ -ne $PackageName }); Write-TestCall ('déprovisionne ' + $PackageName) }
        function Get-AppxPackage { param([switch]$AllUsers) foreach ($a in $TestState.installed) { [pscustomobject]@{ Name = ($a.name -split '_')[0]; PackageFullName = $a.name; IsFramework = $false; IsResourcePackage = $false; SignatureKind = $a.kind; InstallLocation = $a.folder } } }
        function Remove-AppxPackage { param([string]$Package, [switch]$AllUsers)
            if (@($TestState.refused) -contains $Package) { throw 'refusé par Windows (0x80073CFA)' }
            $TestState.installed = @($TestState.installed | Where-Object { $_.name -ne $Package }); Write-TestCall ('désinstalle ' + $Package) }
        function Get-WindowsCapability { param([switch]$Online, [string]$Path, [switch]$LimitAccess) $TestState.capabilities }
        function Remove-WindowsCapability { param([switch]$Online, [string]$Path, [string]$Name) foreach ($c in $TestState.capabilities) { if ($c.Name -eq $Name) { $c.State = 'NotPresent' } }; return [pscustomobject]@{ RestartNeeded = $false } }
        function Add-WindowsCapability { param([switch]$Online, [string]$Path, [string]$Name, [string[]]$Source, [switch]$LimitAccess) foreach ($c in $TestState.capabilities) { if ($c.Name -eq $Name) { $c.State = 'Installed' } }; Write-TestCall (('ajoute ' + $Name + ' ' + ($Source -join '|') + $(if ($LimitAccess) { ' /LimitAccess' })) -replace [regex]::Escape($TestRoot), '') }
        function Get-DiskImage { param([string]$ImagePath) [pscustomobject]@{ Attached = $false } }
        function Mount-NtlDisc { param([string]$Path) [void]$script:NtlDiscs.Add($Path); return ($Path + '.contenu') }
        function Dismount-DiskImage { param([string]$ImagePath) Write-TestCall ('démonte ' + (Split-Path -Leaf $ImagePath)) }
        function Get-WindowsOptionalFeature { param([switch]$Online, [string]$Path) $TestState.features }
        function Disable-WindowsOptionalFeature { param([switch]$Online, [string]$Path, [string]$FeatureName, [switch]$Remove, [switch]$NoRestart) foreach ($f in $TestState.features) { if ($f.FeatureName -eq $FeatureName) { $f.State = 'Disabled' } }; return [pscustomobject]@{ RestartNeeded = $true } }
        function Enable-WindowsOptionalFeature { param([switch]$Online, [string]$Path, [string]$FeatureName, [switch]$All, [string]$Source, [switch]$LimitAccess, [switch]$NoRestart) foreach ($f in $TestState.features) { if ($f.FeatureName -eq $FeatureName) { $f.State = 'Enabled' } }; Write-TestCall ('active ' + $FeatureName + ' ' + $Source) }
        function Remove-WindowsPackage { param([switch]$Online, [string]$Path, [string]$PackageName, [switch]$NoRestart) [Ntlike.Offline.Registry]::Write($NtlHost.Software + '\Microsoft\Windows\CurrentVersion\Component Based Servicing\Packages\' + $PackageName, 'CurrentState', [int]0) }
        function Get-WindowsDriver { param([switch]$Online, [string]$Path) $TestState.drivers }
        function Get-CimInstance { [CmdletBinding()] param([string]$ClassName, [string]$Filter) $entry = $TestState.cim.PSObject.Properties[$ClassName]; if ($entry) { $entry.Value } }
        function Get-Service { [CmdletBinding()] param([string]$Name) if ([Ntlike.Offline.Registry]::Exists('SYSTEM\ControlSet001\Services\' + $Name)) { [pscustomobject]@{ Name = $Name } } }
        function Stop-Service { [CmdletBinding()] param([string]$Name, [switch]$Force) Write-TestCall ('arrête ' + $Name) }
        function Get-NtlScheduledTasks { $TestState.tasks }
        function New-Object {
            [CmdletBinding()] param([Parameter(Position = 0)][string]$TypeName, [Parameter(Position = 1)][object[]]$ArgumentList, [string]$ComObject)
            if (-not $ComObject) { if ($ArgumentList) { return , (Microsoft.PowerShell.Utility\New-Object -TypeName $TypeName -ArgumentList $ArgumentList) } return , (Microsoft.PowerShell.Utility\New-Object -TypeName $TypeName) }
            $scheduler = [pscustomobject]@{}
            $scheduler | Add-Member -MemberType ScriptMethod -Name Connect -Value { }
            $scheduler | Add-Member -MemberType ScriptMethod -Name GetFolder -Value { param($p) $f = [pscustomobject]@{ Path = $p }; $f | Add-Member -MemberType ScriptMethod -Name DeleteTask -Value { param($n, $z) Write-TestCall ('supprime la tâche ' + $this.Path + ' ' + $n) }; return $f }
            return $scheduler
        }
        function Invoke-NtlTool { param([string]$File, [string[]]$Arguments, [int[]]$Success = @(0))
            if ($Arguments[0] -eq 'load') { if (@($TestState.locked) -contains $Arguments[1]) { throw 'fichier verrouillé' }; $hive = $Arguments[1].Substring(5); [Ntlike.Offline.Registry]::CreateKey($hive); if ($hive -eq 'NTLIKE_INSTALLED_COPY') { [Ntlike.Offline.Registry]::Copy('NTLIKE_INSTALLED_USER', $hive) } }
            Write-TestCall (($File + ' ' + ($Arguments -join ' ')) -replace [regex]::Escape($TestRoot), '') }
        function Test-NtlikeDetection { param([hashtable]$Detection) return (@($TestState.detected) -contains ([string]$Detection.ProductCode + $Detection.Path)) }
        function Get-NtlikeUnmetCondition { param($Conditions) if (@($Conditions.Models) -contains 'Autre') { return 'modèle' } }
        function Register-NtlKeepTask { Write-TestCall 'enregistre la tâche' }
        function Unregister-NtlKeepTask { Write-TestCall 'retire la tâche' }
        function Test-NtlServicing { return $false }
        """;

    private readonly PowerShellHarness _ps = new();
    private readonly List<string> _registry = [];

    public InstalledSandbox()
    {
        Directory.CreateDirectory(Mount);
        Directory.CreateDirectory(_ps.PathOf("windows", "System32"));
        var sc = _ps.CreateFile("#!/bin/sh\necho \"sc $*\" >> \"$NTL_FAKE_DIR/appels.txt\"\n", "windows", "System32", "sc.exe");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(sc, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        Text(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "EditionID", "Professional");
        Text(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "DisplayVersion", "25H2");
        Text(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "CurrentBuildNumber", "26200");
        Number(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "UBR", 6584);
        Text(@"SYSTEM\CurrentControlSet\Control\ComputerName\ComputerName", "ComputerName", "PC-12");
    }

    /// <summary>Code 3010 ; Linux n'en garde que l'octet bas.</summary>
    public static int Restart => OperatingSystem.IsWindows() ? 3010 : 3010 & 0xFF;

    public static bool Available => PowerShellHarness.Available;

    /// <summary>Racine du volume simulé.</summary>
    public string Mount => _ps.PathOf("disque");

    public JsonObject State { get; } = new()
    {
        ["provisioned"] = new JsonArray(),
        ["installed"] = new JsonArray(),
        ["capabilities"] = new JsonArray(),
        ["features"] = new JsonArray(),
        ["drivers"] = new JsonArray(),
        ["tasks"] = new JsonArray(),
        ["detected"] = new JsonArray(),
        ["refused"] = new JsonArray(),
        ["locked"] = new JsonArray(),
        ["cim"] = new JsonObject(),
    };

    public string Calls => File.Exists(_ps.PathOf("appels.txt")) ? File.ReadAllText(_ps.PathOf("appels.txt")) : string.Empty;

    public IReadOnlyList<string> Registry => File.ReadAllLines(_ps.PathOf("registre.txt"));

    public string KeepState => File.ReadAllText(_ps.PathOf("tache", "state.json"));

    public string Log => File.ReadAllText(_ps.PathOf("journaux", "Installed.log"));

    public bool KeepExists => Directory.Exists(_ps.PathOf("tache"));

    public void Text(string key, string name, string value) => _registry.Add($"{key}\t{name}\ts\t{value}");

    public void Number(string key, string name, int value) => _registry.Add($"{key}\t{name}\td\t{value}");

    public void Key(string key) => _registry.Add(key);

    public void Add(string list, JsonNode? item) => State[list]!.AsArray().Add(item);

    /// <summary>Source de capacités ; un ISO monté montre le dossier de même nom, suivi de « .contenu ».</summary>
    public string CreateSource(string name, params string[] files)
    {
        var root = _ps.PathOf(name);
        var folder = root;
        if (name.EndsWith(".iso", StringComparison.Ordinal))
        {
            _ps.CreateFile("iso", name);
            folder += ".contenu";
        }

        foreach (var file in files)
        {
            var path = Path.Combine([folder, .. file.Split('\\')]);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "x");
        }

        return root;
    }

    public string CreateFile(string relativePath) => _ps.CreateFile("x", ["disque", .. relativePath.Split('\\')]);

    public bool Exists(string relativePath) => Path.Exists(Path.Combine([Mount, .. relativePath.Split('\\')]));

    /// <summary>Exécute le script du preset ; l'état simulé est gardé pour la suivante.</summary>
    public PowerShellRun Run(Preset preset, string action = "Check", string arguments = "", IPlanInputs? inputs = null)
    {
        var script = InstalledScript.Generate(preset, inputs, new InstalledWindows { Root = @"C:\", Online = true, Computer = "PC-12", Build = 26200, Revision = 6584, EditionId = "Professional" });
        return RunScript(script, action, arguments);
    }

    public PowerShellRun RunScript(string script, string action, string arguments)
    {
        var lines = script.Split("\r\n").ToList();
        Replace("$NtlMutex = ", $"'Global\\{Path.GetFileName(_ps.Root)}'");
        Replace("$NtlHome = ", $"'{_ps.PathOf("tache")}'");
        Replace("$NtlLogs = ", $"'{_ps.PathOf("journaux")}'");
        Replace("$NtlHost = ", lines.Single(l => l.StartsWith("$NtlHost = ", StringComparison.Ordinal))["$NtlHost = ".Length..].Replace("($env:SystemDrive + '\\')", $"'{Mount}'", StringComparison.Ordinal));
        lines.InsertRange(lines.IndexOf("$ErrorActionPreference = 'Stop'"), FakeRegistry.ReplaceLineEndings("\n").Split('\n').Append($"[Ntlike.Offline.Registry]::Online = $true; [Ntlike.Offline.Registry]::Load('{_ps.PathOf("registre.txt")}')"));
        var execution = lines.IndexOf(InstalledScript.ExecutionMark);
        lines.InsertRange(execution, [$"$TestRoot = '{_ps.Root}'", .. Doubles.ReplaceLineEndings("\n").Split('\n')]);
        var exit = lines.IndexOf("exit (Invoke-NtlMain)");
        lines[exit] = "$TestCode = Invoke-NtlMain; [Ntlike.Offline.Registry]::Online = $true; [Ntlike.Offline.Registry]::Save((Join-Path $TestRoot 'registre.txt')); [System.IO.File]::WriteAllText($TestStatePath, (ConvertTo-Json -InputObject $TestState -Depth 6)); exit $TestCode";
        if (_registry.Count > 0)
        {
            File.AppendAllLines(_ps.PathOf("registre.txt"), _registry);
            _registry.Clear();
        }

        File.WriteAllText(_ps.PathOf("etat.json"), State.ToJsonString());
        File.WriteAllText(_ps.PathOf("installe.ps1"), string.Join("\r\n", lines), new UTF8Encoding(true));
        var run = _ps.RunScript($"$env:SystemRoot = '{_ps.PathOf("windows")}'\n$env:ProgramData = '{_ps.PathOf("programdata")}'\n& '{_ps.PathOf("installe.ps1")}' -Action {action} {arguments}\nexit $LASTEXITCODE\n");
        var after = JsonNode.Parse(File.ReadAllText(_ps.PathOf("etat.json")))!.AsObject();
        foreach (var name in after.Select(p => p.Key).ToList())
        {
            var value = after[name];
            after.Remove(name);
            State[name] = value is null ? new JsonArray() : value is JsonArray or JsonObject ? value : new JsonArray(value);
        }

        return run;

        void Replace(string prefix, string value)
        {
            var index = Assert.Single(Enumerable.Range(0, lines.Count), i => lines[i].StartsWith(prefix, StringComparison.Ordinal));
            lines[index] = prefix + value;
        }
    }

    /// <summary>Compare le preset et relit le résultat ; le code 10 dit une différence ou une lecture incomplète.</summary>
    public InstalledComparison Compare(Preset preset, string arguments = "", IPlanInputs? inputs = null)
    {
        var path = _ps.PathOf("resultat.json");
        File.Delete(path);
        var run = Run(preset, "Check", $"-Output '{path}' {arguments}", inputs);
        Assert.True(File.Exists(path), run.Output + run.Error);
        var result = InstalledComparison.Parse(File.ReadAllText(path));
        Assert.NotNull(result);
        Assert.Equal(result.IsCompliant ? 0 : 10, run.ExitCode);
        return result;
    }

    public static IReadOnlyList<ReportEntry> ReportOf(PowerShellRun run) =>
        [.. run.Output.Split('\n').Where(l => l.StartsWith(ReportEntry.LinePrefix, StringComparison.Ordinal)).Select(l => ReportEntry.TryParse(l.TrimEnd('\r'))).OfType<ReportEntry>()];

    public string Write(string name, string content) => _ps.CreateFile(content, name);

    public void Dispose() => _ps.Dispose();
}
