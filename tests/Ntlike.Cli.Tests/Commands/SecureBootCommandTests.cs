using System.Text;
using System.Text.Json;
using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Presets;
using Ntlike.Core.SecureBoot;
using Ntlike.Tests.Shared;

namespace Ntlike.Cli.Tests.Commands;

/// <summary>Commandes <c>ntlike secureboot</c>.</summary>
public sealed class SecureBootCommandTests : IDisposable
{
    private readonly CliTestHost _host = CliTestHost.Windows();
    private readonly TemporaryDirectory _folder = new();
    private readonly TestBootAuthority _site = new("Site Contoso");

    public SecureBootCommandTests()
    {
        Directory.CreateDirectory(_folder.File("cle"));
        Directory.CreateDirectory(Path.Combine(_folder.File("cle"), "sources"));
        var boot = Directory.CreateDirectory(Path.Combine(_folder.File("cle"), "efi", "boot")).FullName;
        File.WriteAllBytes(Path.Combine(boot, "bootx64.efi"), new TestBootFile().SecurityVersion(7, 0).SignedBy(_site).ToArray());
        File.WriteAllBytes(_folder.File("site.cer"), _site.Certificate.RawData);
    }

    private string Media => _folder.File("cle");

    public void Dispose()
    {
        _host.Dispose();
        _folder.Dispose();
    }

    [Fact]
    public void Check_SaysWhoSigned_AndWhichComputersStart()
    {
        var unknown = _host.Run("secureboot", "check", Media, "--json");
        Assert.Equal(ExitCodes.Success, unknown.ExitCode);
        var file = JsonDocument.Parse(unknown.Output).RootElement[0].GetProperty("files")[0];
        Assert.Equal(("efi/boot", "efi/boot/bootx64.efi", "7.0", true), (file.GetProperty("place").GetString(), file.GetProperty("file").GetString(), file.GetProperty("svn").GetString(), file.GetProperty("isEntry").GetBoolean()));
        Assert.Equal([false, false, false], Starts(file));

        // Le certificat du site est accepté par les PC qui l'ont.
        var trusted = _host.Run("secureboot", "check", Media, "--cert", _folder.File("site.cer"), "--json");
        Assert.Equal([true, true, true], Starts(JsonDocument.Parse(trusted.Output).RootElement[0].GetProperty("files")[0]));

        static bool[] Starts(JsonElement file) => [.. new[] { "2011", "2023", "revoked" }.Select(n => file.GetProperty("pc").GetProperty(n).GetProperty("starts").GetBoolean())];
    }

    [Fact]
    public void Check_Require_FailsOnlyWhenTheseComputersRefuse()
    {
        Assert.Equal(ExitCodes.ChecksFailed, _host.Run("secureboot", "check", Media, "--require", "revoked").ExitCode);
        Assert.Equal(ExitCodes.Success, _host.Run("secureboot", "check", Media, "--require", "revoked", "--cert", _folder.File("site.cer")).ExitCode);

        // Un dossier d'iPXE non signé, un fichier désigné et un dossier vide ne sont pas de bonnes sources.
        var network = Directory.CreateDirectory(_folder.File("tftp")).FullName;
        Assert.Equal(ExitCodes.ChecksFailed, _host.Run("secureboot", "check", network, "--require", "revoked").ExitCode);
        File.WriteAllBytes(Path.Combine(network, "snponly.efi"), new TestBootFile().Sbat(("ipxe", 1)).ToArray());
        Assert.Equal(ExitCodes.ChecksFailed, _host.Run("secureboot", "check", network, "--require", "revoked").ExitCode);
        Assert.Equal(ExitCodes.ChecksFailed, _host.Run("secureboot", "check", Path.Combine(network, "snponly.efi"), "--require", "2023").ExitCode);
        Assert.Equal(ExitCodes.Success, _host.Run("secureboot", "check", network).ExitCode);

        var wrong = _host.Run("secureboot", "check", Media, "--require", "2020");
        Assert.NotEqual(ExitCodes.Success, wrong.ExitCode);
        Assert.Contains("PC inconnu : 2020", wrong.All, StringComparison.Ordinal);
        Assert.NotEqual(ExitCodes.Success, _host.Run("secureboot", "check", _folder.File("absent.iso")).ExitCode);
    }

    [Fact]
    public void Check_Preset_AddsTheForecast()
    {
        var preset = new Preset { Name = "Poste" };
        preset.Output.CreateIso = true;
        var audits = JsonDocument.Parse(_host.Run("secureboot", "check", Media, "--preset", _folder.Write("poste.ntlike.json", PresetSerializer.Save(preset)), "--json").Output).RootElement;

        Assert.Equal(2, audits.GetArrayLength());
        Assert.Equal("Prévision : " + Media, audits[1].GetProperty("source").GetString());
    }

    [Fact]
    public void Loader_ReplacesTheFilesOfTheMedia()
    {
        File.Copy(Path.Combine(AppContext.BaseDirectory, "TestData", "SecureBoot", "boot.wim"), Path.Combine(Media, "sources", "boot.wim"));

        var changed = _host.Run("secureboot", "loader", Media, "--use", "both");

        Assert.Equal(ExitCodes.Success, changed.ExitCode);
        Assert.Contains(@"efi\boot2011\bootx64.efi", changed.Output, StringComparison.Ordinal);
        Assert.Equal("chargeur-2023", File.ReadAllText(Path.Combine(Media, "efi", "boot", "bootx64.efi")));
        Assert.Contains("Rien à changer.", _host.Run("secureboot", "loader", Media, "--use", "both").Output, StringComparison.Ordinal);
        Assert.Contains("--use est obligatoire", _host.Run("secureboot", "loader", Media).All, StringComparison.Ordinal);
        Assert.Contains("Chargeur inconnu : « 2020 »", _host.Run("secureboot", "loader", Media, "--use", "2020").All, StringComparison.Ordinal);
    }

    [Fact]
    public void Host_ShowsTheCertificatesOfThisComputer()
    {
        Answer("""{"state":{"enabled":true,"read":true,"trusted":[{"name":"Windows UEFI CA 2023","id":"076F1FEA90AC2915"}],"revoked":[{"name":"Microsoft Windows Production PCA 2011","id":"E8E95F0733A55E8B"}],"status":"Updated"}}""");
        Assert.Contains("actif, 2011 révoqué", _host.Run("secureboot", "host").Output, StringComparison.Ordinal);
        Assert.Equal("Updated", JsonDocument.Parse(_host.Run("secureboot", "host", "--json").Output).RootElement.GetProperty("status").GetString());

        Answer("""{"state":null}""");
        Assert.Contains("pas de Secure Boot", _host.Run("secureboot", "host").All, StringComparison.Ordinal);
    }

    [Fact]
    public void Prepare_ShowsTheStep_WithoutDoingIt()
    {
        var revoke = _host.Run("secureboot", "prepare", "revoke", "--what-if");

        Assert.Equal(ExitCodes.Success, revoke.ExitCode);
        Assert.Contains(SecureBootPreparation.Label(SecureBootStep.Revoke), revoke.Output, StringComparison.Ordinal);
        Assert.Empty(_host.Runner.Requests);
        Assert.Contains("Étape inconnue : tout", _host.Run("secureboot", "prepare", "tout").All, StringComparison.Ordinal);
        Assert.Contains("retirez --target", _host.Run("secureboot", "prepare", "deploy", "--target", @"E:\").All, StringComparison.Ordinal);
    }

    [Fact]
    public void Prepare_EndsWithTheCodeOfWhatHappened()
    {
        Assert.Equal((ExitCodes.Success, ExitCodes.RestartRequired), (End(0), End(3010)));

        // Refusée avant d'avoir rien changé, comme les autres vérifications ; puis demandée, mais que Windows ne finira pas.
        Assert.Equal((ExitCodes.ChecksFailed, ExitCodes.ExecutionFailed), (End(10), End(1)));

        int End(int code)
        {
            _host.Runner.Handler = r => r.Arguments.Contains("secureboot", StringComparison.OrdinalIgnoreCase) ? FakeProcessRunner.Ok("Refusé.", code) : FakeProcessRunner.Ok();
            return _host.Run("secureboot", "prepare", "revoke", "--yes").ExitCode;
        }
    }

    private void Answer(string json) => _host.Runner.Handler = _ => FakeProcessRunner.Ok("##ntlike result " + Convert.ToBase64String(Encoding.UTF8.GetBytes(json)) + "\n");
}
