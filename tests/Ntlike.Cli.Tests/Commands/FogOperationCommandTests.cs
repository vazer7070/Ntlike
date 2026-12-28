using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.Cli.Commands.Deploy;
using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.Cli.Tests.Commands;

/// <summary>Opérations d'un preset relancées sans construction : publication, capture, pilotes. Ce sont les commandes des scripts exportés.</summary>
public sealed class FogOperationCommandTests : IDisposable
{
    private readonly CliTestHost _host = new();
    private readonly TemporaryDirectory _directory = new();
    private readonly FakeFogServer _server = new();
    private readonly FakeFogShells _shells = new();

    public FogOperationCommandTests() => Register(_host);

    public void Dispose()
    {
        _host.Dispose();
        _directory.Dispose();
        _server.Dispose();
    }

    // ----- fog publish -----

    [Fact]
    public void Publish_CreatesTheImage()
    {
        _server.On("GET image", """{"data":[]}""").On("POST image", """{"id":7,"name":"Poste avec secrets"}""", HttpStatusCode.Created);

        var result = _host.Run("fog", "publish", PresetFile(), "--yes", "--workspace", _directory.Path);

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.StartsWith("Image « Poste avec secrets » : créée", result.Output, StringComparison.Ordinal);
        Assert.Single(_server.Calls, c => c == "POST image");
        Assert.DoesNotContain(TestPresets.FogToken, result.All);
    }

    [Fact]
    public void Publish_WhatIfOnlyCompares()
    {
        _server.On("GET image", """{"data":[]}""");

        var text = _host.Run("fog", "publish", PresetFile(), "--what-if");
        var json = _host.Run("fog", "publish", PresetFile(), "--what-if", "--json");

        Assert.Equal(ExitCodes.Success, text.ExitCode);
        Assert.Contains("à créer", text.Output);
        using var document = JsonDocument.Parse(json.Output);
        Assert.True(document.RootElement.GetProperty("preview").GetBoolean());
        Assert.True(document.RootElement.GetProperty("hasChanges").GetBoolean());
        var item = Assert.Single(document.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal("image", item.GetProperty("kind").GetString());
        Assert.Equal("created", item.GetProperty("outcome").GetString());
        Assert.All(_server.Requests, r => Assert.Equal("GET", r.Method));
    }

    [Fact]
    public void Publish_FailureOfAnItemFailsTheCommand()
    {
        _server.On("GET image", """{"data":[]}""").Fails("POST image", HttpStatusCode.Forbidden, "auth.forbidden", "image.create");
        var result = _host.Run("fog", "publish", PresetFile(), "--yes");
        Assert.Equal(ExitCodes.CompletedWithErrors, result.ExitCode);
        Assert.Contains("échec", result.Output);
    }

    [Fact]
    public void Publish_FailureOfThePreviewFailsTheCommandWithTheSameCode()
    {
        _server.Fails("GET image", HttpStatusCode.Forbidden, "auth.forbidden", "image.view");
        _host.Interactive = true;

        Assert.Equal(ExitCodes.CompletedWithErrors, _host.Run("fog", "publish", PresetFile()).ExitCode);
        Assert.Equal(ExitCodes.CompletedWithErrors, _host.Run("fog", "publish", PresetFile(), "--what-if").ExitCode);
    }

    [Theory]
    [InlineData("PC-**-**", 1, "un seul bloc d'étoiles")]
    [InlineData("UC{MAC:12}", 1, "FOG attend MAC seul")]
    [InlineData("PC-***", -1, "Premier numéro négatif")]
    public void Publish_RefusedRegistrationSaysWhy(string mask, int next, string reason)
    {
        var preset = FogPreset();
        (preset.Deployment.Fog.Registration.Enabled, preset.Deployment.Fog.Registration.NameMask, preset.Deployment.Fog.Registration.NextNumber) = (true, mask, next);
        var file = _directory.Save(preset, "inscription.ntlike.json");
        _host.Interactive = true;

        foreach (var result in new[] { _host.Run("fog", "publish", file, "--yes"), _host.Run("fog", "publish", file, "--what-if"), _host.Run("fog", "publish", file) })
        {
            Assert.Equal(ExitCodes.CompletedWithErrors, result.ExitCode);
            Assert.Contains("Inscription « ntlike » : échec", result.Output, StringComparison.Ordinal);
            Assert.Contains(reason, result.Output, StringComparison.Ordinal);
        }

        Assert.All(_server.Requests, r => Assert.Equal("GET", r.Method));
    }

    [Fact]
    public void Publish_RefusedOrMissingTokenStopsBeforeTheFirstItem()
    {
        _server.On("GET image", """{"data":[]}""").Fails("GET whoami", HttpStatusCode.Unauthorized, "auth.token_invalid", "jeton");

        var refused = _host.Run("fog", "publish", PresetFile(), "--yes");
        var missing = _host.Run("fog", "publish", PresetFile(), "--yes", "--token-env", "NTL_JETON_ABSENT");

        Assert.Equal(ExitCodes.RemoteServiceFailed, refused.ExitCode);
        Assert.Equal(ExitCodes.ValidationFailed, missing.ExitCode);
        Assert.Contains("NTL_JETON_ABSENT", missing.Errors);
        Assert.DoesNotContain("GET image", _server.Calls);
    }

    [Fact]
    public void Publish_ShowsTheDifferencesBeforeTheQuestion()
    {
        _server.On("GET image", """{"data":[]}""").On("POST image", """{"id":7,"name":"x"}""", HttpStatusCode.Created);

        var refused = _host.Run("fog", "publish", PresetFile());
        _host.Interactive = true;
        _host.Input.Add("n");
        var declined = _host.Run("fog", "publish", PresetFile());

        Assert.Equal(ExitCodes.InvalidArguments, refused.ExitCode);
        Assert.Contains("--what-if", refused.Errors);
        Assert.Equal(ExitCodes.Cancelled, declined.ExitCode);
        Assert.Contains("à créer", declined.Output);
        Assert.DoesNotContain("POST image", _server.Calls);
    }

    [Fact]
    public void Publish_APasswordAloneIsStillSent()
    {
        _server.On("GET setting", """
            {"data":[{"id":1,"name":"FOG_AD_DEFAULT_DOMAINNAME","value":"corp.test"},{"id":2,"name":"FOG_AD_DEFAULT_OU","value":""},
            {"id":3,"name":"FOG_AD_DEFAULT_USER","value":"jonction"},{"id":4,"name":"FOG_AD_DEFAULT_PASSWORD","value":"********"}]}
            """).On("PUT setting/4", "{}");
        var preset = FogPreset();
        preset.Domain = new DomainJoinOptions { Domain = "corp.test", Username = "jonction", Password = SecretValue.FromPlain("mdp-jonction") };
        preset.Deployment.Fog.Publish.CreateImage = false;
        preset.Deployment.Fog.Publish.UploadSnapins = false;
        preset.Deployment.Fog.Publish.ActiveDirectoryDefaults = true;
        _host.Interactive = true;
        _host.Input.Add("o");

        var result = _host.Run("fog", "publish", _directory.Save(preset));

        Assert.True(result.ExitCode == ExitCodes.Success, result.All);
        Assert.Contains("Réglages Active Directory : mis à jour (mot de passe envoyé)", result.Output);
        Assert.Single(_server.Calls, c => c == "PUT setting/4");
        Assert.DoesNotContain("mdp-jonction", result.All);
    }

    // ----- fog drivers, fog ssh-key -----

    [Fact]
    public void Drivers_UnknownServerKeyIsShownAndRefused()
    {
        var result = _host.Run("fog", "drivers", DriversPreset(), "--yes", "--workspace", _directory.Path);

        Assert.Equal(ExitCodes.InvalidArguments, result.ExitCode);
        Assert.Contains($"--host-key {FakeFogShells.HostKey}", result.Errors);
        Assert.Null(_shells.Connected);
        Assert.Equal(("fog.exemple.local", 22), _shells.Asked);
    }

    [Fact]
    public void Drivers_AreSentOnceTheKeyIsAccepted()
    {
        var result = _host.Run("fog", "drivers", DriversPreset(), "--yes", "--workspace", _directory.Path, "--host-key", FakeFogShells.HostKey);

        Assert.True(result.ExitCode == ExitCodes.Success, result.All);
        Assert.Equal(FakeFogShells.HostKey, _shells.Connected!.HostKeyFingerprint);
        Assert.Contains(_shells.Files, f => f.EndsWith("/carte.inf", StringComparison.Ordinal));
        Assert.Contains("fichiers envoyés", result.Output);
        Assert.DoesNotContain("motdepasse-ssh", result.All);
    }

    [Fact]
    public void Drivers_InteractiveConsoleAsksForTheKeyThenForTheTransfer()
    {
        _host.Interactive = true;
        _host.Input.AddRange(["o", "o"]);
        var accepted = _host.Run("fog", "drivers", DriversPreset());
        _host.Input[0] = "n";
        var refused = _host.Run("fog", "drivers", DriversPreset());

        Assert.True(accepted.ExitCode == ExitCodes.Success, accepted.All);
        Assert.Contains(FakeFogShells.HostKey, accepted.Output);
        Assert.Equal(ExitCodes.Cancelled, refused.ExitCode);
    }

    [Fact]
    public void Drivers_WhatIfAndEmptyPreset()
    {
        var simulated = _host.Run("fog", "drivers", DriversPreset(), "--what-if");
        var nothing = _host.Run("fog", "drivers", _directory.Save(FogPreset(), "vide.ntlike.json"), "--what-if");

        Assert.Equal(ExitCodes.Success, simulated.ExitCode);
        Assert.Contains("Latitude 5440", simulated.Output);
        Assert.Null(_shells.Asked);
        Assert.Equal(ExitCodes.ValidationFailed, nothing.ExitCode);
    }

    [Theory]
    [InlineData("fog.exemple.local", "fog.exemple.local", 22)]
    [InlineData("fog.exemple.local:2222", "fog.exemple.local", 2222)]
    [InlineData("https://fog.exemple.local/fog", "fog.exemple.local", 22)]
    [InlineData(null, "fog.exemple.local", 22)]
    public void SshKey_PrintsTheFingerprint(string? target, string host, int port)
    {
        var result = _host.Run("fog", "ssh-key", target ?? DriversPreset());
        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Equal(FakeFogShells.HostKey, result.Output.Trim());
        Assert.Equal((host, port), _shells.Asked);
    }

    // ----- fog capture -----

    [Fact]
    public void Capture_WhatIfListsTheThreeSteps()
    {
        var result = _host.Run("fog", "capture", PresetFile(), "--what-if", "--workspace", _directory.Path);
        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains("(3/3) Capture par FOG", result.Output);
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public void Capture_ResumesWithTheMachineOfTheScript()
    {
        using var host = CliTestHost.Windows();
        Register(host);
        PrepareMachine();
        host.Runner.Handler = request => FakeProcessRunner.Ok(request.Arguments.Contains("-Action State", StringComparison.Ordinal) ? "00155DAABBCC Off" : string.Empty);
        _server
            .On("GET system/info", """{"version":"1.8.1"}""").On("GET whoami", """{"name":"ntlike"}""")
            .On("GET image", """{"data":[]}""").On("POST image", """{"id":7,"name":"Poste avec secrets"}""", HttpStatusCode.Created).On("GET image/7", """{"id":7,"name":"Poste avec secrets","isEnabled":true}""")
            .On("GET macaddressassociation", """{"data":[]}""").On("GET host", """{"data":[]}""").On("POST host", """{"id":5,"name":"NTLIKE-CAPTURE"}""", HttpStatusCode.Created)
            .On("GET host/5", """{"id":5,"name":"NTLIKE-CAPTURE","description":"Machine de capture NTLike","imageID":7}""").On("GET task/current", """{"data":[]}""")
            .On("POST host/5/task", """{"tasks":[{"id":9}]}""", HttpStatusCode.Created).On("GET task/9", """{"id":9,"hostID":5,"stateID":4,"typeID":2}""").On("DELETE host/5", "{}");

        var result = host.Run("fog", "capture", PresetFile(), "--yes", "--workspace", _directory.Path);

        Assert.True(result.ExitCode == ExitCodes.Success, result.All);
        Assert.Contains("capturée.", result.Output);
        Assert.DoesNotContain(host.Runner.Requests, r => r.Arguments.Contains("-Action Create", StringComparison.Ordinal));
        Assert.Contains("DELETE host/5", _server.Calls);
    }

    [Fact]
    public void Capture_ANewerImageRecreatesTheMachine()
    {
        PrepareMachine();
        var image = _directory.Write(Path.Combine("Media", "sources", "install.wim"), "image");
        File.SetLastWriteTimeUtc(image, DateTime.UtcNow.AddHours(1));

        var newer = _host.Run("fog", "capture", PresetFile(), "--what-if", "--workspace", _directory.Path);
        File.SetLastWriteTimeUtc(image, DateTime.UtcNow.AddHours(-1));
        var ready = _host.Run("fog", "capture", PresetFile(), "--what-if", "--workspace", _directory.Path);
        var asked = _host.Run("fog", "capture", PresetFile(), "--what-if", "--workspace", _directory.Path, "--recreate");

        Assert.Contains("(3/3)", newer.Output);
        Assert.Contains("(1/1)", ready.Output);
        Assert.Contains("(3/3)", asked.Output);
    }

    [Fact]
    public void Capture_NeedsWindows()
    {
        var result = _host.Run("fog", "capture", PresetFile(), "--yes");
        Assert.Equal(ExitCodes.WindowsRequired, result.ExitCode);
    }

    [Fact]
    public void Capture_LinuxImageIsSentWithoutAMachine()
    {
        var folder = _directory.Path;
        _directory.Write(Path.Combine("Output", "FOG", "Images", "Postes-Linux", "d1.partitions"), "label: gpt");
        _directory.Write(Path.Combine("Output", "FOG", "Images", "Postes-Linux", "ntlike.size"), "5:7:");
        _server
            .On("GET system/info", """{"version":"1.8.1"}""").On("GET whoami", """{"name":"ntlike"}""")
            .On("GET image", """{"data":[]}""").On("POST image", """{"id":7,"name":"Postes Linux"}""", HttpStatusCode.Created).On("PUT image/7", """{"id":7,"name":"Postes Linux"}""")
            .On("GET storagenode", """{"data":[{"id":1,"name":"DefaultMember","path":"/images","isMaster":"1","isEnabled":"1"}]}""");

        var result = _host.Run("fog", "capture", LinuxPreset(), "--yes", "--workspace", folder, "--host-key", FakeFogShells.HostKey);

        Assert.True(result.ExitCode == ExitCodes.Success, result.All);
        Assert.Contains(_shells.Files, f => f.EndsWith("/d1.partitions", StringComparison.Ordinal));
        Assert.Contains("POST image", _server.Calls);
        Assert.DoesNotContain("motdepasse-ssh", result.All);
    }

    [Fact]
    public void Capture_WindowsImageWithoutAMachine()
    {
        var preset = FogPreset();
        var fog = preset.Deployment.Fog;
        fog.Capture.Method = FogCaptureMethod.Direct;
        (fog.Ssh.UserName, fog.Ssh.Password) = ("fog", SecretValue.FromPlain("motdepasse-ssh"));
        var file = _directory.Save(preset, "direct.ntlike.json");

        Assert.Contains("(2/2)", Run().Output);
        Assert.Contains("(1/1) Image FOG de NTLIKE-CAPTURE.vhdx", Run("--no-send").Output);

        // Image déjà faite, plus récente que son disque : il ne reste que l'envoi.
        _directory.Write(Path.Combine("Output", "FOG", "Images", "Poste-avec-secrets", "d1.mbr"), "mbr");
        Assert.Contains("(1/1)", Run().Output);
        Assert.Contains("(2/2)", Run("--recreate").Output);

        CliResult Run(params string[] more) => _host.Run(["fog", "capture", file, "--what-if", "--workspace", _directory.Path, "--host-key", FakeFogShells.HostKey, .. more]);
    }

    [Fact]
    public void HostName_InstallsTheScript()
    {
        var result = _host.Run("fog", "hostname", LinuxPreset(), "--yes", "--workspace", _directory.Path, "--host-key", FakeFogShells.HostKey);

        Assert.True(result.ExitCode == ExitCodes.Success, result.All);
        Assert.Contains(".ntlike-fog/hostname/ntlike.hostname", _shells.Files);
    }

    private string LinuxPreset()
    {
        var preset = new Preset { Name = "Postes Linux", System = PresetSystem.Linux };
        var fog = preset.Deployment.Fog;
        (fog.Enabled, fog.ServerUrl, fog.ApiToken) = (true, "https://fog.exemple.local/fog", SecretValue.FromPlain("jeton-du-preset"));
        fog.InstallClient = false;
        (fog.Ssh.UserName, fog.Ssh.Password) = ("fogadmin", SecretValue.FromPlain("motdepasse-ssh"));
        return _directory.Save(preset, "linux.ntlike.json");
    }

    private void Register(CliTestHost host)
    {
        host.Services.AddSingleton<IFogClientFactory>(_server);
        host.Services.AddSingleton<IFogShells>(_shells);
    }

    private void PrepareMachine()
    {
        _directory.Write(Path.Combine("Capture", "machine.ps1"), "machine");
        _directory.Write(Path.Combine("Capture", "NTLIKE-CAPTURE.vhdx"), "disque");
    }

    private string PresetFile() => _directory.Save(FogPreset());

    private static Preset FogPreset()
    {
        var preset = TestPresets.WithSecrets();
        preset.Deployment.Fog.Enabled = true;
        preset.Deployment.Fog.ServerUrl = FakeFogServer.Url;
        preset.Deployment.Fog.ApiToken = SecretValue.FromPlain(TestPresets.FogToken);
        return preset;
    }

    private string DriversPreset()
    {
        _directory.Write(Path.Combine("pilotes", "carte.inf"), "[Version]\nSignature=\"$WINDOWS NT$\"\nClass=Net\nProvider=%P%\n[Manufacturer]\n%P%=M,NTamd64\n[M.NTamd64]\n[Strings]\nP=\"X\"\n");
        var preset = FogPreset();
        var fog = preset.Deployment.Fog;
        fog.ModelDrivers.Models.Add(new FogModelDrivers { Model = "Latitude 5440", Path = @"{preset}\pilotes" });
        fog.Ssh.UserName = "fog";
        fog.Ssh.Password = SecretValue.FromPlain("motdepasse-ssh");
        return _directory.Save(preset, "pilotes.ntlike.json");
    }
}
