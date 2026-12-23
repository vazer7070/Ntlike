using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Ntlike.App.Services;
using Ntlike.App.Services.Deploy;
using Ntlike.App.Services.Source;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;

namespace Ntlike.App.Tests.Services.Deploy;

public sealed class WdsServerClientTests
{
    private const string Cmdlets = """
        function Get-ItemProperty { param($LiteralPath, $ErrorAction)
            if ($LiteralPath -like '*CurrentVersion') { [pscustomobject]@{ ProductName = 'Windows Server 2022'; CurrentBuildNumber = '20348'; UBR = 4529 } }
            elseif ($LiteralPath -like '*WDSTFTP') { [pscustomobject]@{ RootFolder = 'D:\RemoteInstall' } }
            elseif ($LiteralPath -like '*WDSPXE') { [pscustomobject]@{ UseDHCPPorts = 1 } }
            elseif ($LiteralPath -like '*Unattend') { [pscustomobject]@{ AllowHandsFreeFunctionality = 1 } } }
        function Get-Service { param($Name, $ErrorAction) [pscustomobject]@{ Status = 'Running'; StartType = 'Automatic' } }
        function Get-WdsInstallImageGroup { [pscustomobject]@{ Name = 'Élèves' } }
        function Get-WdsInstallImage { param($ImageGroup) [pscustomobject]@{ ImageName = 'Windows 11'; FileName = 'install.wim'; Version = [version]'10.0.26100.1'; Enabled = $true } }
        function Get-WdsBootImage { [pscustomobject]@{ ImageName = 'WinPE'; FileName = 'boot.wim'; Architecture = 'X64'; Enabled = $false } }

        """;

    [Fact]
    public void TheStatusScriptAnswersInAnyLanguage()
    {
        if (Run(Cmdlets + WdsServerClient.StatusScript(null)) is not { } json)
        {
            return;
        }

        var status = WdsServerStatus.Parse(json);
        Assert.True(status is { Installed: true, IsRunning: true, ModuleAvailable: true, RootFolder: @"D:\RemoteInstall", HandsFree: WdsHandsFree.Allowed, BlocksDhcpServer: true });
        Assert.Equal("20348.4529", status.Build);
        Assert.Equal(["Élèves"], status.Groups);
        Assert.Equal(new WdsServerImage("Élèves", "Windows 11", "install.wim", null, "10.0.26100.1", true), Assert.Single(status.InstallImages));
        Assert.Equal(new WdsServerImage(null, "WinPE", "boot.wim", "x64", null, false), Assert.Single(status.BootImages));
    }

    [Fact]
    public void AServerWithoutTheRoleIsReadToo()
    {
        const string Empty = """
            function Get-ItemProperty { param($LiteralPath, $ErrorAction) if ($LiteralPath -like '*CurrentVersion') { [pscustomobject]@{ ProductName = 'Windows 11'; CurrentBuildNumber = '26100'; UBR = 1 } } }
            function Get-Service { param($Name, $ErrorAction) }
            function Get-Command { param($Name, $ErrorAction) }

            """;
        if (Run(Empty + WdsServerClient.StatusScript(null)) is not { } json)
        {
            return;
        }

        var status = WdsServerStatus.Parse(json);
        Assert.True(status is { Installed: false, IsRunning: false, ModuleAvailable: false, RootFolder: null, HandsFree: WdsHandsFree.NotSet, HasDhcpServer: false, BlocksDhcpServer: false, InstallImages.Count: 0 });
    }

    /// <summary>Les guillemets d'une ligne d'arguments arrivent intacts au programme, qui s'arrête au premier échec.</summary>
    [Fact]
    public void CommandLinesReachTheProgramUntouched()
    {
        // Programme factice écrit en sh.
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var root = Directory.CreateTempSubdirectory("ntlike-wds");
        try
        {
            var program = Path.Combine(root.CreateSubdirectory("System32").FullName, "wdsutil.exe");
            File.WriteAllText(program, "#!/bin/sh\nfor a in \"$@\"; do printf '<%s>' \"$a\"; done\n[ \"$1\" = /Fail ] && { echo refus >&2; exit 5; }\nexit 0\n");
            File.SetUnixFileMode(program, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            var script = WdsServerClient.CommandScript(null, ["/Add-ImageGroup \"/ImageGroup:L'été à 100 %\"", "/Fail", "/Never"]);
            if (Run($"$env:SystemRoot = '{root.FullName}'\n" + script) is not { } json)
            {
                return;
            }

            using var reply = System.Text.Json.JsonDocument.Parse(json);
            Assert.Equal(5, reply.RootElement.GetProperty("code").GetInt32());
            Assert.Equal("</Add-ImageGroup></ImageGroup:L'été à 100 %></Fail>refus\n", reply.RootElement.GetProperty("output").GetString());
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void ARemoteServerIsReachedThroughInvokeCommand()
    {
        var script = WdsServerClient.CommandScript("srv'1", ["/Start-Server"]);
        Assert.Contains("Invoke-Command -ComputerName 'srv''1' -ScriptBlock $work", script, StringComparison.Ordinal);
        const string Remote = "function Invoke-Command { param($ComputerName, $ScriptBlock, $ArgumentList) throw \"$ComputerName injoignable\" }\n";
        AssertReply("srv'1 injoignable", Remote + script);
    }

    [Fact]
    public void NTLikeNeverAllowsTheHandsFreeMode()
    {
        var script = WdsServerClient.BlockScript(null);
        Assert.Contains("'AllowHandsFreeFunctionality' -Value 0", script, StringComparison.Ordinal);
        Assert.DoesNotContain("-Value 1", script, StringComparison.Ordinal);
        const string Commands = "function Test-Path { $true }\nfunction Set-ItemProperty { }\nfunction Restart-Service { }\n";
        AssertReply("\"code\":0", Commands + script);
    }

    [Theory]
    [InlineData("0", true, @"D:\\RemoteInstall", false)]
    [InlineData("1", false, @"D:\\RemoteInstall", false)]
    [InlineData("1", true, null, false)]
    [InlineData(null, true, @"D:\\RemoteInstall", true)]
    public void TheDhcpServerIsBlockedOnlyByAReadyServerOnItsPort(string? ports, bool dhcp, string? folder, bool blocked)
    {
        static string Text(string? value) => value is null ? "null" : $"\"{value}\"";
        var status = WdsServerStatus.Parse($$"""{"installed":true,"rootFolder":{{Text(folder)}},"dhcpServer":{{(dhcp ? "true" : "false")}},"useDhcpPorts":{{Text(ports)}}}""");
        Assert.Equal(blocked, status.BlocksDhcpServer);
    }

    /// <summary>WDS lâche le port avant que le serveur DHCP le reprenne ; un service arrêté le reste.</summary>
    [Fact]
    public void TheTwoServicesRestartInOrder()
    {
        const string Services = """
            $restarted = New-Object System.Collections.ArrayList
            function Get-Service { param($Name) [pscustomobject]@{ Status = $(if ($Name -eq $stopped) { 'Stopped' } else { 'Running' }) } }
            function Restart-Service { param($Name, [switch]$Force) $null = $restarted.Add($Name) }
            function ConvertTo-Json { param([Parameter(ValueFromPipeline = $true)]$InputObject, [switch]$Compress) '{"code":0,"output":"' + ($restarted -join ' ') + '"}' }

            """;
        AssertReply("\"WDSServer DHCPServer\"", "$stopped = ''\n" + Services + WdsServerClient.RestartScript(null));
        AssertReply("\"DHCPServer\"", "$stopped = 'WDSServer'\n" + Services + WdsServerClient.RestartScript(null));
    }

    [Fact]
    public void TheRoleScriptReportsARestart()
    {
        const string Feature = "function Install-WindowsFeature { param($Name, [switch]$IncludeManagementTools) [pscustomobject]@{ Success = $true; ExitCode = 'SuccessRestartRequired'; RestartNeeded = 'Yes' } }\n";
        AssertReply("\"restart\":true", Feature + WdsServerClient.RoleScript(null));

        // Commande absente, simulée : sur un vrai Windows Server, elle installerait le rôle.
        AssertReply("Windows Server", "function Get-Command { }\n" + WdsServerClient.RoleScript(null));
    }

    [Fact]
    public async Task RepliesBecomeResultsOrFrenchErrors()
    {
        var reply = "{\"code\":0,\"output\":\" Terminé \"}";
        var runner = new FakeProcessRunner().When(_ => true, _ => new ProcessResult(0, "bruit\r\n" + WdsServerClient.Marker + Convert.ToBase64String(Encoding.UTF8.GetBytes(reply)) + "\r\n", "erreur", TimeSpan.Zero));
        var client = new WdsServerClient(runner, DefaultToolLocator.Instance, new Host(true));
        Assert.Equal("Terminé", await client.RunAsync(" srv ", ["/Get-Server"]));
        Assert.Contains("-ComputerName 'srv'", runner.Requests.Single().Arguments, StringComparison.Ordinal);

        reply = "{\"code\":5,\"output\":\"Accès refusé\"}";
        var failure = await Assert.ThrowsAsync<SourceOperationException>(() => client.RunAsync(null, ["/Get-Server"]));
        Assert.Equal(("wdsutil a échoué (code 5).", "Accès refusé"), (failure.Message, failure.Explanation));

        reply = "{\"failure\":\"WinRM\"}";
        failure = await Assert.ThrowsAsync<SourceOperationException>(() => client.ReadStatusAsync("srv"));
        Assert.Equal(("Commande WDS impossible sur srv.", "WinRM"), (failure.Message, failure.Explanation));

        reply = string.Empty;
        failure = await Assert.ThrowsAsync<SourceOperationException>(() => client.ReadStatusAsync(null));
        Assert.Equal("erreur", failure.Explanation);

        await Assert.ThrowsAsync<SourceOperationException>(() => new WdsServerClient(runner, DefaultToolLocator.Instance, new Host(false)).ReadStatusAsync(null));
    }

    [Fact]
    public async Task TheServicesRestartOnlyOnceThePortIsFree()
    {
        var code = 0;
        var runner = new FakeProcessRunner().When(
            _ => true,
            _ => new ProcessResult(0, WdsServerClient.Marker + Convert.ToBase64String(Encoding.UTF8.GetBytes($$"""{"code":{{code}},"output":""}""")), string.Empty, TimeSpan.Zero));
        var client = new WdsServerClient(runner, DefaultToolLocator.Instance, new Host(true));
        await client.ShareDhcpPortAsync(null);
        Assert.Equal(2, runner.Requests.Count);

        code = 5;
        await Assert.ThrowsAsync<SourceOperationException>(() => client.ShareDhcpPortAsync(null));
        Assert.Equal(3, runner.Requests.Count);
    }

    private static void AssertReply(string expected, string script)
    {
        if (Run(script) is { } json)
        {
            Assert.Contains(expected, json.Replace("\\u0027", "'", StringComparison.Ordinal), StringComparison.Ordinal);
        }
    }

    /// <summary>JSON rendu par un script, ou null sans pwsh. Une commande qui changerait l'ordinateur échoue si le test ne la remplace pas.</summary>
    private static string? Run(string script)
    {
        var guards = string.Concat(new[] { "Install-WindowsFeature", "Set-ItemProperty", "New-Item", "Restart-Service" }.Select(c => $"function {c} {{ throw 'commande réelle' }}\n"));
        if (RunPowerShell(guards + script) is not { } output)
        {
            return null;
        }

        var line = output.Split('\n').Last(l => l.StartsWith(WdsServerClient.Marker, StringComparison.Ordinal));
        return Encoding.UTF8.GetString(Convert.FromBase64String(line[WdsServerClient.Marker.Length..].Trim()));
    }

    /// <summary>Exécute un script par pwsh ; null s'il est absent, sauf si NTLIKE_REQUIRE_PWSH=1.</summary>
    private static string? RunPowerShell(string script)
    {
        var program = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator)
            .SelectMany(d => new[] { Path.Combine(d, "pwsh"), Path.Combine(d, "pwsh.exe") })
            .FirstOrDefault(File.Exists);
        if (program is null)
        {
            Assert.True(Environment.GetEnvironmentVariable("NTLIKE_REQUIRE_PWSH") != "1", "pwsh est introuvable.");
            return null;
        }

        var start = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-Command", script })
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)!;
        var errors = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.True(output.Contains(WdsServerClient.Marker, StringComparison.Ordinal), output + errors.Result);
        return output;
    }

    private sealed class Host(bool isWindows) : IHostEnvironment
    {
        public bool IsWindows => isWindows;

        public bool IsElevated => true;

        public string OsDescription => "Test";

        public Architecture OsArchitecture => Architecture.X64;
    }
}
