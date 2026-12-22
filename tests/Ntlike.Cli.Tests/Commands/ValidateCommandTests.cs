using System.Text.Json;
using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.Cli.Tests.Commands;

public sealed class ValidateCommandTests : IDisposable
{
    private readonly CliTestHost _host = new();
    private readonly TemporaryDirectory _directory = new();

    public void Dispose()
    {
        _host.Dispose();
        _directory.Dispose();
    }

    [Fact]
    public void ValidPreset_GivesExitCode0()
    {
        var preset = _directory.Save(TestPresets.Simple());

        var result = _host.Run("validate", preset);

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains("Preset valide : Poste de test (aucun problème).", result.Output);
        Assert.Equal(string.Empty, result.Errors);
    }

    [Fact]
    public void Issues_AreGroupedBySeverityWithTheirCodes()
    {
        var preset = TestPresets.WithSecrets();
        preset.Output.IsoLabel = new string('X', 60);
        preset.Output.CreateIso = true;
        var path = _directory.Save(preset);

        var result = _host.Run("validate", path);

        Assert.Equal(ExitCodes.ValidationFailed, result.ExitCode);
        var errors = result.Output.IndexOf("Erreurs (1)", StringComparison.Ordinal);
        var warnings = result.Output.IndexOf("Avertissements (", StringComparison.Ordinal);
        var infos = result.Output.IndexOf("Informations (", StringComparison.Ordinal);
        Assert.True(errors >= 0 && errors < warnings && warnings < infos, result.Output);
        Assert.Contains("NTL-UNATT-135", result.Output);
        Assert.Contains("(output.isoLabel)", result.Output);
        Assert.Contains("Preset non valide", result.Output);
        Assert.All(TestPresets.Secrets, secret => Assert.DoesNotContain(secret, result.All));
    }

    [Fact]
    public void Detail_IsShownUnderTheMessageAndInTheJson()
    {
        var preset = TestPresets.Simple();
        preset.Deployment.Wds.Enabled = true;
        preset.Deployment.Wds.ImportInstallImage = true;
        preset.Deployment.Wds.AttachUnattend = true;
        preset.Unattend.Enabled = true;
        preset.Unattend.LocalAccounts.Add(new LocalAccount { Name = "admin", Password = SecretValue.FromPlain(TestPresets.AccountPassword) });
        var path = _directory.Save(preset);
        const string detail = "« attachUnattendSecrets » l'associe quand même";

        foreach (var command in new[] { "validate", "plan" })
        {
            var text = _host.Run(command, path, "--source", @"D:\ISO\Win11.iso").Output.Split('\n');
            var message = Array.FindIndex(text, l => l.Contains("NTL-WDS-005", StringComparison.Ordinal));
            Assert.True(message >= 0, string.Join('\n', text));
            Assert.Contains(detail, text[message + 1]);

            using var json = JsonDocument.Parse(_host.Run(command, path, "--source", @"D:\ISO\Win11.iso", "--json").Output);
            var issue = json.RootElement.GetProperty("issues").EnumerateArray().Single(i => i.GetProperty("code").GetString() == "NTL-WDS-005");
            Assert.Contains(detail, issue.GetProperty("detail").GetString());
        }
    }

    [Fact]
    public void Json_ContainsTheVerdictAndTheIssues()
    {
        var preset = _directory.Save(TestPresets.WithSecrets());

        var lenient = _host.Run("validate", preset, "--json");
        var strict = _host.Run("validate", preset, "--json", "--strict");

        Assert.Equal(ExitCodes.Success, lenient.ExitCode);
        Assert.Equal(ExitCodes.ValidationFailed, strict.ExitCode);
        using var document = JsonDocument.Parse(lenient.Output);
        var root = document.RootElement;
        Assert.True(root.GetProperty("valid").GetBoolean());
        Assert.Equal("Poste avec secrets", root.GetProperty("preset").GetString());
        Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
        Assert.False(root.GetProperty("migrated").GetBoolean());
        Assert.False(root.TryGetProperty("source", out _));
        Assert.Equal(0, root.GetProperty("issueCounts").GetProperty("errors").GetInt32());
        Assert.True(root.GetProperty("issueCounts").GetProperty("warnings").GetInt32() > 0);
        Assert.Contains(root.GetProperty("issues").EnumerateArray(), i => i.GetProperty("code").GetString() == "NTL-UNATT-135");
        Assert.All(TestPresets.Secrets, secret => Assert.DoesNotContain(secret, lenient.All));
        using var strictDocument = JsonDocument.Parse(strict.Output);
        Assert.False(strictDocument.RootElement.GetProperty("valid").GetBoolean());
    }

    [Fact]
    public void Source_AddsThePlanIssues()
    {
        var preset = _directory.Save(TestPresets.Invalid());

        var presetOnly = _host.Run("validate", preset);
        var withPlan = _host.Run("validate", preset, "--source", @"D:\ISO\Win11.iso", "--json");

        Assert.Equal(ExitCodes.Success, presetOnly.ExitCode);
        Assert.Equal(ExitCodes.ValidationFailed, withPlan.ExitCode);
        using var document = JsonDocument.Parse(withPlan.Output);
        Assert.Equal(@"D:\ISO\Win11.iso", document.RootElement.GetProperty("source").GetString());
        Assert.Contains(document.RootElement.GetProperty("issues").EnumerateArray(), i => i.GetProperty("code").GetString() == "NTL-POST-001");
        Assert.NotEmpty(document.RootElement.GetProperty("notes").EnumerateArray());
    }

    [Fact]
    public void UnknownProperties_AreReported()
    {
        var path = _directory.Write("poste.ntlike.json", """{ "schemaVersion": 1, "name": "Poste", "inconnue": true }""");

        var result = _host.Run("validate", path);

        Assert.Contains("NTL-PRESET-010", result.Output);
        Assert.Contains("inconnue", result.Output);
    }

    [Fact]
    public void MissingOrMalformedPreset_IsAnError()
    {
        var missing = _host.Run("validate", _directory.File("absent.ntlike.json"));
        var malformed = _host.Run("validate", _directory.Write("casse.ntlike.json", "{"));

        Assert.Equal(ExitCodes.InvalidArguments, missing.ExitCode);
        Assert.Contains("absent.ntlike.json", missing.Errors);
        Assert.Equal(ExitCodes.ValidationFailed, malformed.ExitCode);
        Assert.Contains("casse.ntlike.json", malformed.Errors);
    }
}
