using System.Text;
using System.Text.Json;
using Ntlike.Cli.Commands.Deploy;
using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Execution;
using Ntlike.Tests.Shared;

namespace Ntlike.Cli.Tests.Commands;

public sealed class WdsStatusCommandTests : IDisposable
{
    private const string FullAnswer = """
        {"computer":"WDS01","system":"Windows Server 2025 Standard","build":"26100.4946","installed":true,"service":"Running","startType":"Automatic",
         "rootFolder":"E:\\RemoteInstall","handsFree":"1","dhcpServer":true,"useDhcpPorts":"1","module":true,
         "bootPrograms":[{"architecture":"x64uefi","program":"Boot\\NTLike\\snponly.efi","noPrompt":null}],"groups":["Postes","Salle d'été"],
         "installImages":[{"group":"Postes","name":"Windows 11 Pro","fileName":"install.wim","version":"10.0.26100","enabled":"True"}],
         "bootImages":[{"name":"Windows Setup (x64)","fileName":"boot.wim","architecture":"X64","version":"10.0.26100","enabled":"False"}],
         "error":null}
        """;

    private readonly CliTestHost _host = CliTestHost.Windows();

    public void Dispose() => _host.Dispose();

    [Fact]
    public void Status_ShowsTheServiceTheImagesAndTheRisk()
    {
        Answer(FullAnswer);

        var result = _host.Run("wds", "status");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains("WDS01", result.Output);
        Assert.Contains("Windows Server 2025 Standard, build 26100.4946", result.Output);
        Assert.Contains("démarré (démarrage automatique)", result.Output);
        Assert.Contains(@"E:\RemoteInstall", result.Output);
        Assert.Contains("Postes, Salle d'été", result.Output);
        Assert.Contains("Windows 11 Pro", result.Output);
        Assert.Contains("Windows Setup (x64)", result.Output);
        Assert.Contains("désactivée", result.Output);
        Assert.Contains("CVE-2026-0386", result.Output);
        Assert.Contains(@"x64uefi : Boot\NTLike\snponly.efi", result.Output);
        Assert.Contains("AllowHandsFreeFunctionality", result.Output);
        Assert.Contains("/UseDhcpPorts:No", result.Output);

        // Lecture seule, sur cet ordinateur.
        var script = PowerShellInline.DecodeScript(Assert.Single(_host.Runner.Requests))!;
        Assert.DoesNotContain("Invoke-Command", script);
        Assert.DoesNotContain("Set-", script);
    }

    [Fact]
    public void Json_HasStablePropertyNames()
    {
        Answer(FullAnswer);

        var result = _host.Run("wds", "status", "--json");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        using var document = JsonDocument.Parse(result.Output);
        var root = document.RootElement;
        Assert.Equal("WDS01", root.GetProperty("server").GetString());
        Assert.True(root.GetProperty("installed").GetBoolean());
        Assert.Equal("running", root.GetProperty("service").GetString());
        Assert.Equal("automatic", root.GetProperty("startType").GetString());
        Assert.Equal(@"E:\RemoteInstall", root.GetProperty("rootFolder").GetString());
        Assert.Equal("allowed", root.GetProperty("handsFree").GetString());
        Assert.True(root.GetProperty("dhcpBlocked").GetBoolean());
        Assert.True(root.GetProperty("moduleAvailable").GetBoolean());
        Assert.Equal(["Postes", "Salle d'été"], root.GetProperty("imageGroups").EnumerateArray().Select(g => g.GetString()!));
        Assert.Equal(@"Boot\NTLike\snponly.efi", Assert.Single(root.GetProperty("bootPrograms").EnumerateArray()).GetProperty("program").GetString());
        var install = Assert.Single(root.GetProperty("installImages").EnumerateArray());
        Assert.Equal("install.wim", install.GetProperty("fileName").GetString());
        Assert.True(install.GetProperty("enabled").GetBoolean());
        Assert.False(Assert.Single(root.GetProperty("bootImages").EnumerateArray()).GetProperty("enabled").GetBoolean());
        Assert.False(root.TryGetProperty("error", out _));
    }

    [Theory]
    [InlineData("null", "notSet", "mises à jour d'avril 2026")]
    [InlineData("\"0\"", "blocked", "bloqué (AllowHandsFreeFunctionality = 0)")]
    [InlineData("\"7\"", "unknown", "valeur inattendue")]
    public void HandsFreeMode_IsExplained(string value, string expected, string text)
    {
        Answer($$"""{"computer":"WDS01","installed":true,"service":"Stopped","startType":"Manual","handsFree":{{value}},"module":true}""");

        Assert.Contains($"\"handsFree\": \"{expected}\"", _host.Run("wds", "status", "--json").Output);
        var result = _host.Run("wds", "status");
        Assert.Contains(text, result.Output);
        Assert.Contains("arrêté (démarrage manuel)", result.Output);
        Assert.Contains("serveur non initialisé", result.Output);
        Assert.DoesNotContain("CVE-2026-0386", result.Output);
    }

    [Fact]
    public void MissingRole_IsNotAnError()
    {
        Answer("""{"computer":"PC-042","system":"Windows 11 Pro","build":"26100.4946","installed":false,"module":false,"groups":[],"installImages":[],"bootImages":[]}""");

        var text = _host.Run("wds", "status");
        var json = _host.Run("wds", "status", "--json");

        Assert.Equal(ExitCodes.Success, text.ExitCode);
        Assert.Contains("rôle non installé", text.Output);
        Assert.Equal(ExitCodes.Success, json.ExitCode);
        Assert.Contains("\"installed\": false", json.Output);
    }

    [Fact]
    public void ImagesThatCannotBeRead_AreAWarning()
    {
        using var user = CliTestHost.Windows(elevated: false);
        user.Runner.Handler = _ => FakeProcessRunner.Ok(Encode("""{"computer":"WDS01","installed":true,"service":"Running","module":true,"error":"Accès refusé."}"""));

        var local = user.Run("wds", "status");
        var remote = user.Run("wds", "status", "--server", "WDS01");

        Assert.Equal(ExitCodes.Success, local.ExitCode);
        Assert.Contains("images non lues : Accès refusé. (relancez en tant qu'administrateur)", local.Output);
        Assert.DoesNotContain("relancez", remote.Output);
    }

    [Fact]
    public void Server_IsQueriedRemotely()
    {
        Answer(FullAnswer);

        Assert.Equal(ExitCodes.Success, _host.Run("wds", "status", "--server", "wds'01").ExitCode);

        var script = PowerShellInline.DecodeScript(Assert.Single(_host.Runner.Requests))!;
        Assert.Contains("Invoke-Command -ComputerName 'wds''01' -ScriptBlock $query", script);
    }

    [Fact]
    public void Failures_GiveExitCode4()
    {
        _host.Runner.Handler = _ => new ProcessResult(1, string.Empty, "Le client WinRM ne peut pas traiter la demande.", TimeSpan.Zero);
        var refused = _host.Run("wds", "status", "--server", "absent");
        _host.Runner.Handler = _ => FakeProcessRunner.Ok("autre chose");
        var unreadable = _host.Run("wds", "status");
        _host.Runner.Handler = _ => FakeProcessRunner.Ok("NTLIKE-WDS=###");
        var damaged = _host.Run("wds", "status", "--json");

        Assert.Equal(ExitCodes.ExecutionFailed, refused.ExitCode);
        Assert.Contains("Interrogation de absent impossible : Le client WinRM", refused.Errors);
        Assert.Equal(ExitCodes.ExecutionFailed, unreadable.ExitCode);
        Assert.Contains("illisible", unreadable.Errors);
        Assert.Equal(ExitCodes.ExecutionFailed, damaged.ExitCode);
        Assert.Equal(string.Empty, damaged.Output);
    }

    [Fact]
    public void OtherSystems_AreRefused()
    {
        using var linux = new CliTestHost();

        var result = linux.Run("wds", "status");

        Assert.Equal(ExitCodes.WindowsRequired, result.ExitCode);
        Assert.Contains("ntlike wds scripts", result.Errors);
        Assert.Empty(linux.Runner.Requests);
        Assert.Equal(ExitCodes.InvalidArguments, _host.Run("wds", "status", "--server", " ").ExitCode);
    }

    [PowerShellFact]
    public async Task Script_ReadsAnInitializedServer()
    {
        const string stubs = """
            $env:COMPUTERNAME = 'WDS01'
            function Get-ItemProperty([string]$LiteralPath, $ErrorAction) {
                if ($LiteralPath -like '*Windows NT\CurrentVersion') { return [pscustomobject]@{ ProductName = 'Windows Server 2025 Standard'; CurrentBuildNumber = '26100'; UBR = 4946 } }
                if ($LiteralPath -like '*\WDSTFTP') { return [pscustomobject]@{ RootFolder = 'E:\RemoteInstall' } }
                if ($LiteralPath -like '*\Unattend') { return [pscustomobject]@{ AllowHandsFreeFunctionality = 0 } }
                if ($LiteralPath -like '*\WDSPXE') { return [pscustomobject]@{ UseDHCPPorts = 0 } }
            }
            function Get-Service([string]$Name, $ErrorAction) { [pscustomobject]@{ Status = 'Running'; StartType = 'Automatic' } }
            function Get-WdsInstallImageGroup { [pscustomobject]@{ Name = 'Postes' }; [pscustomobject]@{ ImageGroupName = 'Écoles' } }
            function Get-WdsInstallImage([string]$ImageGroup) {
                [pscustomobject]@{ ImageName = "Windows 11 ($ImageGroup)"; FileName = 'install.wim'; Version = '10.0.26100'; Enabled = $true }
            }
            function Get-WdsBootImage { [pscustomobject]@{ Name = 'Démarrage'; FileName = 'boot.wim'; Architecture = 'X64'; Enabled = $false } }
            function Invoke-Command([string]$ComputerName, [scriptblock]$ScriptBlock) { & $ScriptBlock }

            """;

        foreach (var server in new[] { null, "WDS01" })
        {
            var status = await RunScriptAsync(stubs, server);

            Assert.Equal("WDS01", status.Server);
            Assert.Equal("26100.4946", status.Build);
            Assert.True(status.Installed);
            Assert.Equal("running", status.Service);
            Assert.Equal("automatic", status.StartType);
            Assert.Equal(@"E:\RemoteInstall", status.RootFolder);
            Assert.Equal(WdsHandsFreeMode.Blocked, status.HandsFree);
            Assert.False(status.DhcpBlocked);
            Assert.True(status.ModuleAvailable);
            Assert.Equal(["Postes", "Écoles"], status.ImageGroups);
            Assert.Equal(["Windows 11 (Postes)", "Windows 11 (Écoles)"], status.InstallImages.Select(i => i.Name!));
            Assert.All(status.InstallImages, i => Assert.True(i.Enabled));
            Assert.Equal(new WdsBootImageJson("Démarrage", "boot.wim", "X64", null, false), Assert.Single(status.BootImages));
            Assert.Null(status.Error);
        }
    }

    [PowerShellFact]
    public async Task Script_ReportsAServerWithoutTheRoleAndRefusedImages()
    {
        const string workstation = """
            $env:COMPUTERNAME = 'PC-042'
            function Get-ItemProperty([string]$LiteralPath, $ErrorAction) {
                if ($LiteralPath -like '*Windows NT\CurrentVersion') { return [pscustomobject]@{ ProductName = 'Windows 11 Pro'; CurrentBuildNumber = '26100'; UBR = 1 } }
            }
            function Get-Service([string]$Name, $ErrorAction) { }

            """;

        // Le module WDS peut être installé sur l'ordinateur qui exécute les tests : son absence est simulée.
        const string withoutModule = workstation + """
            function Get-Command([string]$Name, $ErrorAction) { }

            """;
        const string refused = workstation + """
            function Get-WdsInstallImage { }
            function Get-WdsInstallImageGroup { throw 'Accès refusé.' }

            """;

        var missing = await RunScriptAsync(withoutModule, server: null);
        var denied = await RunScriptAsync(refused, server: null);

        Assert.False(missing.Installed);
        Assert.Null(missing.Service);
        Assert.Null(missing.RootFolder);
        Assert.Equal(WdsHandsFreeMode.NotSet, missing.HandsFree);
        Assert.False(missing.DhcpBlocked);
        Assert.False(missing.ModuleAvailable);
        Assert.Empty(missing.InstallImages);
        Assert.True(denied.ModuleAvailable);
        Assert.Equal("Accès refusé.", denied.Error);
    }

    private static async Task<WdsStatusJson> RunScriptAsync(string stubs, string? server)
    {
        var result = await new ProcessRunner().RunAsync(
            PowerShellInline.CreateRequest(PowerShellEngine.Product!, stubs + WdsStatusCommand.StatusScript(server)));
        Assert.True(result.ExitCode == 0, result.StandardError + result.StandardOutput);
        return WdsStatusCommand.Parse(result.StandardOutput.Split('\n').Select(l => l.TrimEnd('\r')));
    }

    private void Answer(string json) => _host.Runner.Handler = _ => FakeProcessRunner.Ok(Encode(json));

    private static string Encode(string json) => "NTLIKE-WDS=" + Convert.ToBase64String(Encoding.UTF8.GetBytes(json)) + "\r\n";
}
