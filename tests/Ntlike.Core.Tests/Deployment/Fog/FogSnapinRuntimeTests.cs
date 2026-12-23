using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Deployment.Fog.Publishing;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.Execution;
using Ntlike.Core.Tests.PostSetup;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.Deployment.Fog;

/// <summary>
/// Paquets de snapins réellement extraits puis exécutés, dans un dossier au nom difficile. Sous Windows : la commande exacte
/// donnée à FOG (cmd.exe, puis Windows PowerShell 5.1) ; ailleurs, le script du paquet avec <c>pwsh</c>.
/// </summary>
public sealed class FogSnapinRuntimeTests : IDisposable
{
    private const string Secret = "Pa55-Ntlike-Secret-7419";

    /// <summary>Lectures de Windows absentes ailleurs.</summary>
    private const string Doubles = """
        function Get-CimInstance { param([string]$ClassName) return New-Object psobject -Property @{ Name = 'x'; Manufacturer = 'Essai'; Model = 'Essai'; Version = 'x'; ChassisTypes = @(3) } }
        function Get-NtlikeRegistryValue { param([string]$Path, [string]$Name) return $null }
        """;

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task Software_IsInstalled_WithItsSecretArguments()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var witness = _temp.Combine("témoin.txt");
        var run = await RunAsync(new SoftwareItem
        {
            Name = "Réglages [atelier] : 100 %",
            Kind = SoftwareKind.PowerShell,
            Source = Script("installer.ps1", $"param([string]$Cle, [string]$Mode)\r\n[IO.File]::WriteAllText({PowerShellLiteral.Quote(witness)}, ($Cle.Length, $Mode, (Test-Path (Join-Path $PSScriptRoot 'compagnon.txt'))) -join '|')\r\n"),
            CopyWholeFolder = true,
            Arguments = "-Cle {secret} -Mode été",
            SecretArguments = SecretValue.FromPlain(Secret),
        });

        Assert.True(run.ExitCode == 0, run.Output);
        Assert.Equal(("Logiciel : Réglages [atelier] : 100 %", "Succeeded"), Assert.Single(run.Steps));
        Assert.Equal($"{Secret.Length}|été|True", File.ReadAllText(witness));
        Assert.False(Directory.Exists(Path.Combine(run.Folder, "Scripts", "Secrets")));
        Assert.DoesNotContain(Secret, run.Output, StringComparison.Ordinal);
        Assert.All(Directory.GetFiles(Logs, "*", SearchOption.AllDirectories), f => Assert.DoesNotContain(Secret, File.ReadAllText(f), StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(0, RestartBehavior.AtEnd, 0)]
    [InlineData(0, RestartBehavior.Always, 3010)]
    [InlineData(3010, RestartBehavior.AtEnd, 3010)]
    [InlineData(3010, RestartBehavior.WhenRequested, 3010)]
    [InlineData(5, RestartBehavior.Always, 5)]
    public async Task ExitCode_IsTheOneFogUnderstands(int installer, RestartBehavior restart, int expected)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var run = await RunAsync(new SoftwareItem { Name = "Outil", Kind = SoftwareKind.PowerShell, Source = Script("installer.ps1", $"exit {installer}\r\n"), RestartAfter = restart });

        // Un code de sortie Unix tient sur un octet.
        Assert.True(run.ExitCode == (OperatingSystem.IsWindows() ? expected : expected & 0xFF), $"{run.ExitCode}\n{run.Output}");
        Assert.Equal(installer == 5 ? "Failed" : "Succeeded", Assert.Single(run.Steps).Status);
    }

    [Fact]
    public async Task ComputerThatDoesNotMatch_IsLeftAlone()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var witness = _temp.Combine("temoin.txt");
        var item = new SoftwareItem
        {
            Name = "Outil",
            Kind = SoftwareKind.PowerShell,
            Source = Script("installer.ps1", $"[IO.File]::WriteAllText({PowerShellLiteral.Quote(witness)}, 'installé')\r\n"),
            Conditions = new DeploymentConditions { ComputerNames = ["AUCUN-POSTE-*"] },
            RestartAfter = RestartBehavior.Always,
        };

        var refused = await RunAsync(item);
        Assert.True(refused.ExitCode == 0, refused.Output);
        Assert.Equal("Skipped", Assert.Single(refused.Steps).Status);
        Assert.False(File.Exists(witness));

        // Déjà présent d'après sa détection : rien à faire non plus.
        item.Conditions = null;
        item.Detection = new SoftwareDetection { Kind = DetectionKind.Script, Script = "return $true" };
        var present = await RunAsync(item);
        Assert.True(present.ExitCode == 0, present.Output);
        Assert.Equal("Skipped", Assert.Single(present.Steps).Status);
        Assert.False(File.Exists(witness));
    }

    [Fact]
    public async Task Command_RunsInCmd()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var witness = _temp.Combine("témoin.txt");
        var run = await RunAsync(new SoftwareItem { Name = "Commande", Kind = SoftwareKind.Command, Arguments = $"echo %COMPUTERNAME%>\"{witness}\"" });

        Assert.True(run.ExitCode == 0, run.Output);
        Assert.Equal(Environment.MachineName, File.ReadAllText(witness).Trim(), ignoreCase: true);
    }

    private string Logs => Directory.CreateDirectory(_temp.Combine("journaux")).FullName;

    private async Task<SnapinRun> RunAsync(SoftwareItem item)
    {
        var preset = new Preset { Name = "Démo « Atelier » l’été" };
        preset.PostSetup.LogDirectory = OperatingSystem.IsWindows() ? Logs : preset.PostSetup.LogDirectory;
        preset.PostSetup.Software.Add(item);
        var package = Assert.Single(FogSnapinPackage.List(Deploy.Global(preset)));
        var zip = _temp.Combine(package.ZipFileName);
        var secret = package.SecretPurpose is null ? null : package.Planned.Execution.SecretText;
        await new FogSnapinPackAction(new FogSnapinPackJob(package, secret), zip).WriteAsync(Local, zip);

        // Le client de FOG extrait le paquet dans un dossier du nom du snapin, sous « C:\Program Files (x86)\FOG\tmp ».
        var folder = _temp.Combine("FOG (x86) é & co", "tmp", package.Name);
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }

        ZipFile.ExtractToDirectory(zip, folder);
        foreach (var result in Directory.GetFiles(Logs, "*.result.json"))
        {
            File.Delete(result);
        }

        var (code, output) = OperatingSystem.IsWindows() ? RunCommand(package.ToUpload(), folder) : RunScript(folder);
        using var document = JsonDocument.Parse(File.ReadAllText(Assert.Single(Directory.GetFiles(Logs, "*.result.json"))));
        var steps = document.RootElement.GetProperty("steps").EnumerateArray().Select(s => (s.GetProperty("name").GetString()!, s.GetProperty("status").GetString()!)).ToList();
        return new SnapinRun(code, output, folder, steps);
    }

    /// <summary>Chemin du plan (Windows) sur cet ordinateur.</summary>
    private static string Local(string path) => OperatingSystem.IsWindows() ? path : path.Replace('\\', '/');

    private static (int ExitCode, string Output) RunCommand(FogSnapinUpload upload, string folder)
    {
        var start = new ProcessStartInfo(upload.RunWith!, Environment.ExpandEnvironmentVariables(upload.RunWithArgs!.Replace("[FOG_SNAPIN_PATH]", folder, StringComparison.Ordinal)))
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = folder,
        };

        // Le client de FOG est un service : il n'hérite pas des modules de PowerShell 7.
        start.Environment.Remove("PSModulePath");
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        Assert.True(process.WaitForExit(120_000), "Exécution trop longue.");
        process.WaitForExit();
        return (process.ExitCode, output.Result + errors.Result);
    }

    private (int ExitCode, string Output) RunScript(string folder)
    {
        var script = Path.Combine(folder, FogSnapinPackage.ScriptFileName);
        File.WriteAllText(script, PostSetupSandbox.Redirect(File.ReadAllText(script), null, Logs, _temp.FullName, Doubles.ReplaceLineEndings("\r\n")), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        var temp = Directory.CreateDirectory(_temp.Combine("temp")).FullName;
        var run = PowerShellRunner.RunFile(script, new Dictionary<string, string>
        {
            ["TEMP"] = temp,
            ["TMP"] = temp,
            ["SystemRoot"] = Directory.CreateDirectory(_temp.Combine("windows")).FullName,
            ["ProgramData"] = Directory.CreateDirectory(_temp.Combine("programdata")).FullName,
        });
        return (run.ExitCode, run.StandardOutput + run.StandardError);
    }

    private string Script(string name, string content)
    {
        var folder = Directory.CreateDirectory(_temp.Combine("source")).FullName;
        File.WriteAllText(Path.Combine(folder, "compagnon.txt"), "x");
        var path = Path.Combine(folder, name);
        File.WriteAllText(path, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        return path;
    }

    private sealed record SnapinRun(int ExitCode, string Output, string Folder, List<(string Name, string Status)> Steps);
}
