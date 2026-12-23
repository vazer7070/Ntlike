using Ntlike.App.Services.Source;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.Core.Execution;
using Ntlike.Core.Utilities;

namespace Ntlike.App.Tests.ViewModels.Source;

/// <summary>
/// Exécute les scripts avec pwsh, exactement comme l'application (même ligne de commande), en remplaçant les commandes de
/// Windows par des fonctions. Sans pwsh sur la machine, ces tests s'arrêtent sans échec.
/// </summary>
public sealed class IsoScriptsTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("ntlike-iso-");

    /// <summary>Lecteur virtuel simulé : attaché ou non, avec ou sans lettre.</summary>
    private const string Stubs = """
        $script:stubAttached = $false
        function Get-DiskImage { param([string]$ImagePath) [pscustomobject]@{ ImagePath = $ImagePath; Attached = $script:stubAttached } }
        function Mount-DiskImage { param([string]$ImagePath, [switch]$PassThru) $script:stubAttached = $true; [Console]::Out.WriteLine('MOUNT ' + $ImagePath) }
        function Dismount-DiskImage { param([string]$ImagePath) $script:stubAttached = $false; [Console]::Out.WriteLine('DISMOUNT') }
        function Get-Volume { param([Parameter(ValueFromPipeline = $true)]$InputObject) process { if ($script:stubAttached) { [pscustomobject]@{ DriveLetter = $script:stubLetter; Path = '\\?\Volume{0}\'; FileSystemLabel = 'ÉTÉ_2026' } } } }
        function Start-Sleep { param([int]$Milliseconds) }
        $script:stubLetter = [char]'E'

        """;

    [Fact]
    public void MountsAnIsoWhoseNameNeedsEscaping() => UiThread.Run(async () =>
    {
        var iso = CreateIso("Win11 l'été d’ici & 100% $x.iso");

        var output = await RunAsync(Stubs + IsoScripts.Mount(iso));

        if (output is null)
        {
            return;
        }

        var result = IsoMountService.ParseResult(output);
        Assert.NotNull(result);
        Assert.True(result.IsSuccess, output);
        Assert.Equal(@"E:\", result.Root);
        Assert.Equal("ÉTÉ_2026", result.Label);
        Assert.False(result.AlreadyAttached);
        Assert.Contains("MOUNT ", output);
        Assert.DoesNotContain("DISMOUNT", output);
    });

    [Fact]
    public void ReusesAnAttachedIso() => UiThread.Run(async () =>
    {
        var output = await RunAsync(Stubs + "$script:stubAttached = $true\n" + IsoScripts.Mount(CreateIso("a.iso")));

        if (output is null)
        {
            return;
        }

        Assert.True(IsoMountService.ParseResult(output)?.AlreadyAttached);
        Assert.DoesNotContain("MOUNT ", output);
    });

    [Fact]
    public void ReportsAMissingFile() => UiThread.Run(async () =>
    {
        var output = await RunAsync(Stubs + IsoScripts.Mount(Path.Combine(_directory.FullName, "absent.iso")));

        if (output is null)
        {
            return;
        }

        var result = IsoMountService.ParseResult(output);
        Assert.False(result?.IsSuccess);
        Assert.Equal(IsoScripts.NotFound, result?.Message);
    });

    [Fact]
    public void ReportsTheWindowsErrorOfTheMount() => UiThread.Run(async () =>
    {
        const string Failure = "function Mount-DiskImage { param([string]$ImagePath, [switch]$PassThru) Write-Error -Message 'Accès refusé.' -ErrorId 'HRESULT 0x80070005' -ErrorAction Stop }\n";

        var output = await RunAsync(Stubs + Failure + IsoScripts.Mount(CreateIso("b.iso")));

        if (output is null)
        {
            return;
        }

        var result = IsoMountService.ParseResult(output);
        Assert.False(result?.IsSuccess);
        Assert.Contains("Accès refusé.", result?.Message);
        Assert.Contains("HRESULT 0x80070005", result?.ErrorId);
        Assert.DoesNotContain("DISMOUNT", output);
    });

    [Fact]
    public void EjectsTheIsoWhenItsVolumeNeverAppears() => UiThread.Run(async () =>
    {
        const string NoVolume = "function Get-Volume { param([Parameter(ValueFromPipeline = $true)]$InputObject) process { } }\n";

        var output = await RunAsync(Stubs + NoVolume + IsoScripts.Mount(CreateIso("c.iso")));

        if (output is null)
        {
            return;
        }

        Assert.Equal(IsoScripts.NoVolume, IsoMountService.ParseResult(output)?.Message);
        Assert.Contains("DISMOUNT", output);
    });

    [Fact]
    public void AssignsALetterWhenWindowsGivesNone() => UiThread.Run(async () =>
    {
        // Le script appelle %SystemRoot%\System32\mountvol.exe : remplacé ici par un script shell, donc hors Windows seulement.
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var system = Directory.CreateDirectory(Path.Combine(_directory.FullName, "System32"));
        var mountvol = Path.Combine(system.FullName, "mountvol.exe");
        File.WriteAllText(mountvol, $"#!/bin/sh\nprintf '%s\\n' \"$*\" >> \"{_directory.FullName}/calls.txt\"\n");
        File.SetUnixFileMode(mountvol, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var setup = $"$script:stubLetter = [char]0\n$env:SystemRoot = '{_directory.FullName}'\n";

        var output = await RunAsync(Stubs + setup + IsoScripts.Mount(CreateIso("d.iso")));

        if (output is null)
        {
            return;
        }

        var result = IsoMountService.ParseResult(output);
        Assert.True(result?.IsSuccess, output);
        Assert.Matches("^[A-Z]$", result!.AssignedLetter);
        Assert.Equal(result.AssignedLetter + @":\", result.Root);
        Assert.Equal(result.AssignedLetter + @": \\?\Volume{0}\", File.ReadAllText(Path.Combine(_directory.FullName, "calls.txt")).Trim());
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DismountEjectsOnlyOnRequest(bool eject) => UiThread.Run(async () =>
    {
        var output = await RunAsync(Stubs + "$script:stubAttached = $true\n" + IsoScripts.Dismount(CreateIso("e.iso"), null, eject));

        if (output is null)
        {
            return;
        }

        Assert.True(IsoMountService.ParseResult(output)?.IsSuccess);
        Assert.Equal(eject, output.Contains("DISMOUNT", StringComparison.Ordinal));
    });

    [Fact]
    public void ArgumentsAreASingleQuotedCommand()
    {
        var arguments = CommandLine.Split(IsoScripts.BuildArguments(IsoScripts.Mount(@"\\serveur\iso\Win 11.iso")));

        Assert.Equal("-Command", arguments[^2]);
        Assert.Contains(@"$iso = '\\serveur\iso\Win 11.iso'", arguments[^1]);
        Assert.DoesNotContain('"', arguments[^1]);
    }

    public void Dispose() => _directory.Delete(recursive: true);

    private string CreateIso(string name)
    {
        var path = Path.Combine(_directory.FullName, name);
        File.WriteAllText(path, string.Empty);
        return path;
    }

    private static async Task<string?> RunAsync(string script)
    {
        var name = OperatingSystem.IsWindows() ? "pwsh.exe" : "pwsh";
        var pwsh = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(d => Path.Combine(d, name))
            .FirstOrDefault(File.Exists);
        if (pwsh is null)
        {
            return null;
        }

        var result = await new ProcessRunner().RunAsync(new ProcessRequest(pwsh, IsoScripts.BuildArguments(script)) { Timeout = TimeSpan.FromMinutes(2) });
        Assert.False(result.TimedOut);
        return result.StandardOutput;
    }
}
