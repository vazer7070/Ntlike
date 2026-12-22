using System.Text;
using System.Text.Json;
using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.Cli.Tests.Commands;

public sealed class PlanCommandTests : IDisposable
{
    private const string Source = @"D:\ISO\Win11.iso";

    private readonly CliTestHost _host = new();
    private readonly TemporaryDirectory _directory = new();

    public void Dispose()
    {
        _host.Dispose();
        _directory.Dispose();
    }

    [Fact]
    public void Plan_RendersThePlanOfThePresetOnStandardOutput()
    {
        var preset = _directory.Save(TestPresets.Simple());

        var result = _host.Run("plan", preset, "--source", Source, "--index", "6");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.StartsWith("Plan : NTLike — Poste de test", result.Output);
        Assert.Contains("Montage de install.wim #6", result.Output);
        Assert.DoesNotContain("[Erreur]", result.Output);

        // Les remarques accompagnent le plan sur la sortie d'erreur : la sortie standard reste exploitable.
        Assert.Contains("Éditions de la source non lues", result.Errors);
        Assert.DoesNotContain("Éditions de la source non lues", result.Output);
    }

    [Fact]
    public void Plan_IsIdenticalToTheCoreRenderer()
    {
        var path = _directory.Save(TestPresets.Simple());
        var request = new BuildRequest
        {
            SourcePath = Source,
            Indexes = [6],
            PresetDirectory = _directory.Path,
            Timestamp = FakeHostEnvironment.DefaultNow,
        };
        var plan = new PlanBuilder().Build(PresetSerializer.LoadFile(path).Preset, request, new SecretResolver([]), PresetValidationContexts.FromCatalogs(request));

        var result = _host.Run("plan", path, "--source", Source, "--index", "6");

        Assert.Equal(Normalize(PlanTextRenderer.Render(plan, includeCommands: false)), Normalize(result.Output));
    }

    [Fact]
    public void Commands_DetailsTheActions()
    {
        var preset = _directory.Save(TestPresets.Simple());

        var brief = _host.Run("plan", preset, "--source", Source);
        var full = _host.Run("plan", preset, "--source", Source, "--commands");

        Assert.Contains("/Cleanup-Mountpoints", full.Output);
        Assert.Contains("/Mount-Image", full.Output);
        Assert.DoesNotContain("/Mount-Image", brief.Output);
        Assert.True(full.Output.Length > brief.Output.Length);
    }

    [Fact]
    public void Json_HasStablePropertyNamesAndNothingElseOnStandardOutput()
    {
        var preset = _directory.Save(TestPresets.Simple());

        var result = _host.Run("plan", preset, "--source", Source, "--index", "6", "--json");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        using var document = JsonDocument.Parse(result.Output);
        var root = document.RootElement;
        Assert.Equal("NTLike — Poste de test", root.GetProperty("title").GetString());
        Assert.Equal("Poste de test", root.GetProperty("preset").GetString());
        Assert.Equal(preset, root.GetProperty("presetFile").GetString());
        Assert.Equal(Source, root.GetProperty("source").GetString());
        Assert.Equal(@"C:\NTLike", root.GetProperty("workspace").GetString());
        Assert.False(root.GetProperty("hasErrors").GetBoolean());
        Assert.Equal(0, root.GetProperty("issueCounts").GetProperty("errors").GetInt32());
        Assert.NotEmpty(root.GetProperty("notes").EnumerateArray());
        var steps = root.GetProperty("steps").EnumerateArray().ToList();
        Assert.Equal(root.GetProperty("stepCount").GetInt32(), steps.Count);
        var mount = steps.Single(s => s.GetProperty("id").GetString()!.Contains(":mount:", StringComparison.Ordinal));
        Assert.Equal("mount", mount.GetProperty("phase").GetString());
        Assert.Equal("install#6", mount.GetProperty("opensScope").GetString());
        Assert.NotEmpty(mount.GetProperty("rollback").EnumerateArray());
        var actions = mount.GetProperty("actions").EnumerateArray().ToList();
        Assert.Contains(actions, a => a.GetProperty("kind").GetString() == "runProcess");
        Assert.All(actions, a => Assert.False(a.TryGetProperty("details", out _)));
    }

    [Fact]
    public void Json_WithCommands_ContainsTheDetailsOfTheActions()
    {
        var preset = _directory.Save(TestPresets.Simple());

        var result = _host.Run("plan", preset, "--source", Source, "--json", "-c");

        using var document = JsonDocument.Parse(result.Output);
        var details = document.RootElement.GetProperty("steps").EnumerateArray()
            .SelectMany(s => s.GetProperty("actions").EnumerateArray())
            .Where(a => a.TryGetProperty("details", out _))
            .SelectMany(a => a.GetProperty("details").EnumerateArray())
            .Select(d => d.GetString()!)
            .ToList();
        Assert.Contains(details, d => d.Contains("/Mount-Image", StringComparison.Ordinal));
    }

    [Fact]
    public void Secrets_AreNeitherReadNorPrinted()
    {
        var preset = TestPresets.WithSecrets();
        preset.Unattend.AdministratorPassword = SecretValue.PromptAtBuild();
        var path = _directory.Save(preset);

        foreach (var arguments in new[] { new[] { "--commands" }, ["--commands", "--json"] })
        {
            var result = _host.Run(["plan", path, "--source", Source, .. arguments]);

            Assert.Equal(ExitCodes.Success, result.ExitCode);
            Assert.All(TestPresets.Secrets, secret => Assert.DoesNotContain(secret, result.All));
        }
    }

    [Fact]
    public void ResolveSecrets_ReportsAMissingSecretWithoutPrintingTheOthers()
    {
        var preset = TestPresets.WithSecrets();
        preset.Unattend.AdministratorPassword = SecretValue.FromEnvironment("NTLIKE_TEST_VARIABLE_ABSENTE");
        var path = _directory.Save(preset);

        var result = _host.Run("plan", path, "--source", Source, "--resolve-secrets", "--commands");

        Assert.Equal(ExitCodes.ValidationFailed, result.ExitCode);
        Assert.Contains("NTL-SECRET-001", result.Output);
        Assert.Contains("NTLIKE_TEST_VARIABLE_ABSENTE", result.Output);
        Assert.All(TestPresets.Secrets, secret => Assert.DoesNotContain(secret, result.All));
    }

    [Fact]
    public void Errors_GiveExitCode3AndTheirCodes()
    {
        var preset = _directory.Save(TestPresets.Invalid());

        var text = _host.Run("plan", preset, "--source", Source);
        var json = _host.Run("plan", preset, "--source", Source, "--json");

        Assert.Equal(ExitCodes.ValidationFailed, text.ExitCode);
        Assert.Contains("NTL-POST-001", text.Output);
        Assert.Contains("ne peut pas être exécuté en l'état", text.Errors);
        Assert.Equal(ExitCodes.ValidationFailed, json.ExitCode);
        using var document = JsonDocument.Parse(json.Output);
        Assert.True(document.RootElement.GetProperty("hasErrors").GetBoolean());
        Assert.Contains(document.RootElement.GetProperty("issues").EnumerateArray(), i =>
            i.GetProperty("severity").GetString() == "error" && i.GetProperty("code").GetString() == "NTL-POST-001");
    }

    [Fact]
    public void Strict_TurnsWarningsIntoExitCode3()
    {
        var preset = TestPresets.Simple();
        preset.Registry.Tweaks.Add("privacy.disable-telemetry");
        var path = _directory.Save(preset);

        Assert.Equal(ExitCodes.Success, _host.Run("plan", path, "--source", Source).ExitCode);
        Assert.Equal(ExitCodes.ValidationFailed, _host.Run("plan", path, "--source", Source, "--strict").ExitCode);
    }

    [Fact]
    public void Output_WritesTheFileInsteadOfPrinting()
    {
        var preset = _directory.Save(TestPresets.Simple());
        var text = _directory.File(Path.Combine("sortie", "plan.txt"));
        var json = _directory.File("plan.json");

        var textResult = _host.Run("plan", preset, "--source", Source, "-o", text);
        var jsonResult = _host.Run("plan", preset, "--source", Source, "--json", "-o", json);

        Assert.Equal(string.Empty, textResult.Output);
        Assert.Contains("plan.txt", textResult.Errors);
        Assert.StartsWith("Plan : NTLike", File.ReadAllText(text));
        Assert.Equal([0xEF, 0xBB, 0xBF], File.ReadAllBytes(text)[..3]);
        Assert.Equal(string.Empty, jsonResult.Output);
        Assert.Equal((byte)'{', File.ReadAllBytes(json)[0]);
        using var document = JsonDocument.Parse(File.ReadAllText(json, Encoding.UTF8));
        Assert.Equal("Poste de test", document.RootElement.GetProperty("preset").GetString());
    }

    [Fact]
    public void Windows_ReadsTheEditionsOfTheSource()
    {
        using var host = CliTestHost.Windows();
        host.Dism.Images = [TestPresets.Edition(), TestPresets.Edition(3, "Windows 11 Éducation", "Education")];
        host.Files.Add(@"D:\Support\sources\install.wim");
        host.Files.Add(@"D:\Support\sources\boot.wim");
        host.Files.CreateDirectory(@"D:\Support");
        var preset = _directory.Save(TestPresets.Simple());

        var result = host.Run("plan", preset, "--source", @"D:\Support", "--index", "6", "--json");

        Assert.Equal([@"GetImageInfo D:\Support\sources\install.wim", @"GetImageInfo D:\Support\sources\install.wim #6"], host.Dism.Calls);
        using var document = JsonDocument.Parse(result.Output);
        var editions = document.RootElement.GetProperty("editions").EnumerateArray().ToList();
        Assert.Equal(["Windows 11 Pro", "Windows 11 Éducation"], editions.Select(e => e.GetProperty("name").GetString()!));
        Assert.Equal("amd64", editions[0].GetProperty("architecture").GetString());
        Assert.Equal(26100, editions[0].GetProperty("build").GetInt32());

        // L'édition 3, non demandée, n'est pas détaillée.
        Assert.False(editions[1].TryGetProperty("build", out _));
    }

    [Fact]
    public void Windows_ExplainsWhyTheEditionsAreNotRead()
    {
        using var user = CliTestHost.Windows(elevated: false);
        using var admin = CliTestHost.Windows();
        var preset = _directory.Save(TestPresets.Simple());

        Assert.Contains("droits d'administrateur", user.Run("plan", preset, "--source", Source).Errors);
        Assert.Contains("ISO introuvable", admin.Run("plan", preset, "--source", Source).Errors);
        Assert.Contains("--no-source-info", admin.Run("plan", preset, "--source", Source, "--no-source-info").Errors);
        Assert.Empty(user.Dism.Calls);
        Assert.Empty(admin.Dism.Calls);
    }

    [NonWindowsFact]
    public void UnreachableWindowsPaths_AreReportedInsteadOfBeingDeclaredMissing()
    {
        var preset = TestPresets.Simple();
        preset.Drivers.Sources.Add(new DriverSource { Path = @"D:\Pilotes\Dell" });
        var path = _directory.Save(preset);

        var result = _host.Run("plan", path, "--source", Source);

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains(@"Chemins Windows inaccessibles depuis ce système, non vérifiés : D:\Pilotes\Dell", result.Errors);
        Assert.DoesNotContain("introuvable : D:", result.Output);
    }

    [Fact]
    public void PresetDirectory_ReplacesTheLocalDirectoryInThePlan()
    {
        var preset = TestPresets.Simple();
        preset.PostSetup.Software.Add(new SoftwareItem { Name = "Outil", Kind = SoftwareKind.Msi, Source = @"{preset}\Logiciels\outil.msi" });
        var path = _directory.Save(preset);
        _directory.Write(Path.Combine("Logiciels", "outil.msi"), "msi");

        var result = _host.Run("plan", path, "--source", Source, "--preset-dir", @"E:\Presets", "--json");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        using var document = JsonDocument.Parse(result.Output);
        var copies = document.RootElement.GetProperty("steps").EnumerateArray()
            .SelectMany(s => s.GetProperty("actions").EnumerateArray())
            .Where(a => a.GetProperty("kind").GetString() == "copy")
            .Select(a => a.GetProperty("source").GetString()!)
            .ToList();
        Assert.Contains(@"E:\Presets\Logiciels\outil.msi", copies);
        Assert.All(copies, c => Assert.DoesNotContain(Path.GetFileName(_directory.Path), c));
    }

    [Fact]
    public void InvalidArguments_GiveExitCode2()
    {
        var preset = _directory.Save(TestPresets.Simple());

        AssertUsageError(_host.Run("plan", preset), "--source est obligatoire");
        AssertUsageError(_host.Run("plan", preset, "--source", Source, "--index", "0"), "commencent à 1");
        AssertUsageError(_host.Run("plan", preset, "--source", Source, "--index", "six"), "six");
        AssertUsageError(_host.Run("plan", _directory.File("absent.ntlike.json"), "--source", Source), "introuvable");
        AssertUsageError(_host.Run("plan", preset, "--source", Source, "--inconnue"), "inconnue");
    }

    [Fact]
    public void MalformedPreset_GivesExitCode3AndItsPosition()
    {
        var path = _directory.Write("casse.ntlike.json", "{ \"schemaVersion\": 1, \"name\": }");

        var result = _host.Run("plan", path, "--source", Source);

        Assert.Equal(ExitCodes.ValidationFailed, result.ExitCode);
        Assert.Contains("ligne 1", result.Errors);
        Assert.Equal(string.Empty, result.Output);
    }

    private static void AssertUsageError(CliResult result, string message)
    {
        Assert.Equal(ExitCodes.InvalidArguments, result.ExitCode);
        Assert.Contains(message, result.Errors);
        Assert.Equal(string.Empty, result.Output);
    }

    private static string Normalize(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd();
}
