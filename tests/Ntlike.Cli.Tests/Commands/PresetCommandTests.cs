using System.Text;
using System.Text.Json;
using Ntlike.Cli.Commands.Presets;
using Ntlike.Cli.Reports;
using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Security;
using Spectre.Console.Testing;

namespace Ntlike.Cli.Tests.Commands;

public sealed class PresetCommandTests : IDisposable
{
    private readonly CliTestHost _host = new();
    private readonly TemporaryDirectory _directory = new();

    public void Dispose()
    {
        _host.Dispose();
        _directory.Dispose();
    }

    [Fact]
    public void New_WithoutOutput_WritesOnlyThePreset()
    {
        var result = _host.Run("preset", "new", "--name", "Poste allégé", "--author", "Service informatique", "--description", "Essai");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Equal(string.Empty, result.Errors);
        var preset = PresetSerializer.Load(result.Output).Preset;
        Assert.Equal("Poste allégé", preset.Name);
        Assert.Equal("Service informatique", preset.Author);
        Assert.Equal("Essai", preset.Description);
        Assert.Equal(_host.Host.Now, preset.CreatedAt);
        Assert.Equal(PresetSerializer.Save(preset), result.Output);
    }

    [Fact]
    public void New_AddsTheExtensionAndNamesThePresetAfterTheFile()
    {
        var result = _host.Run("preset", "new", "-o", _directory.File("poste-atelier"));

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        var path = _directory.File("poste-atelier.ntlike.json");
        Assert.Contains(path, result.Output);
        Assert.Equal("poste-atelier", PresetSerializer.LoadFile(path).Preset.Name);
        Assert.NotEqual(0xEF, File.ReadAllBytes(path)[0]);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void New_RefusesToReplaceAFileWithoutForce()
    {
        var path = _directory.Write("poste.ntlike.json", "contenu");

        var refused = _host.Run("preset", "new", "-o", path);
        var forced = _host.Run("preset", "new", "-o", path, "--force");

        Assert.Equal(ExitCodes.InvalidArguments, refused.ExitCode);
        Assert.Contains("--force", refused.Errors);
        Assert.Equal(ExitCodes.Success, forced.ExitCode);
        Assert.Equal("poste", PresetSerializer.LoadFile(path).Preset.Name);
    }

    [Fact]
    public void New_FromEveryTemplate_GivesAValidPresetAndListsItsSecrets()
    {
        foreach (var template in PresetTemplates.List())
        {
            var path = _directory.File(template.Id);
            var result = _host.Run("preset", "new", "--template", template.Id.ToUpperInvariant(), "-o", path);

            Assert.Equal(ExitCodes.Success, result.ExitCode);
            var loaded = PresetSerializer.LoadFile(path + ".ntlike.json");
            Assert.Empty(loaded.Issues);
            Assert.Equal(template.Name, loaded.Preset.Name);
            Assert.Equal(_host.Host.Now, loaded.Preset.CreatedAt);
            foreach (var secret in PresetSecrets.Find(loaded.Preset))
            {
                Assert.Contains(secret.Path, result.Output);
            }
        }
    }

    [Fact]
    public void New_RefusesInconsistentArguments()
    {
        var unknown = _host.Run("preset", "new", "--template", "windows-98");
        var emptyName = _host.Run("preset", "new", "--name", " ");
        var force = _host.Run("preset", "new", "--force");

        Assert.All([unknown, emptyName, force], r => Assert.Equal(ExitCodes.InvalidArguments, r.ExitCode));
        Assert.Contains("windows11-pro-allege", unknown.Errors);
        Assert.Contains("--name", emptyName.Errors);
        Assert.Contains("-o|--output", force.Errors);
    }

    [Fact]
    public void Templates_ListsEveryTemplate()
    {
        var text = _host.Run("preset", "templates");
        var json = _host.Run("preset", "templates", "--json");

        Assert.Equal(ExitCodes.Success, text.ExitCode);
        Assert.All(PresetTemplates.List(), t => Assert.Contains(t.Id, text.Output));
        using var document = JsonDocument.Parse(json.Output);
        Assert.Equal(PresetTemplates.List().Select(t => t.Id), document.RootElement.EnumerateArray().Select(e => e.GetProperty("id").GetString()));
    }

    [Fact]
    public void Show_SummarizesThePresetWithoutSecrets()
    {
        var preset = TestPresets.WithSecrets();
        preset.Registry.Tweaks.Add("privacy.disable-telemetry");
        preset.Components.RemoveAppx.Add("Microsoft.BingWeather*");
        preset.Services.Changes.Add(new ServiceChange { Name = "DiagTrack" });
        preset.PostSetup.Scripts.Add(new ScriptItem { Name = "Script", Content = "net user x " + TestPresets.AccountPassword });
        preset.Unattend.FirstLogonCommands.Add(new UnattendCommand { CommandLine = "net use Z: " + TestPresets.JoinPassword, Description = "Lecteur Z avec " + TestPresets.JoinPassword });
        var path = _directory.Save(preset);

        var text = _host.Run("preset", "show", path);
        var json = _host.Run("preset", "show", path, "--json");

        Assert.Equal(ExitCodes.Success, text.ExitCode);
        Assert.Contains("privacy.disable-telemetry — Réduire les données de diagnostic (télémétrie)", text.Output);
        Assert.Contains("Microsoft.BingWeather* — Météo", text.Output);
        Assert.Contains("DiagTrack : désactivé", text.Output);
        Assert.Contains("domain.password", text.Output);
        Assert.Contains("Lecteur Z avec ********", text.Output);
        foreach (var secret in TestPresets.Secrets)
        {
            Assert.DoesNotContain(secret, text.All);
            Assert.DoesNotContain(secret, json.All);
        }

        using var document = JsonDocument.Parse(json.Output);
        var root = document.RootElement;
        Assert.Equal(preset.Name, root.GetProperty("name").GetString());
        Assert.Contains(root.GetProperty("sections").EnumerateArray(), s => s.GetProperty("id").GetString() == "components");
        Assert.Contains(root.GetProperty("secrets").EnumerateArray(), s => s.GetProperty("path").GetString() == "domain.password" && s.GetProperty("storage").GetString() == "plain");
    }

    [Fact]
    public void Show_ReportsAnEmptyPresetAndLoadingWarnings()
    {
        var path = _directory.Write("vide.ntlike.json", """{ "schemaVersion": 1, "name": "Vide", "computerName": "PC", "output": { "rebuildImage": false } }""");

        var result = _host.Run("preset", "show", path);

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains("ne change rien", result.Output);
        Assert.Contains("NTL-PRESET-010", result.Errors);
    }

    [Fact]
    public void Show_UnreadablePresetAndMissingFile()
    {
        var broken = _host.Run("preset", "show", _directory.Write("casse.ntlike.json", "{ \"name\": "));
        var missing = _host.Run("preset", "show", _directory.File("absent.ntlike.json"));

        Assert.Equal(ExitCodes.ValidationFailed, broken.ExitCode);
        Assert.Contains("NTL-PRESET-", broken.Errors);
        Assert.Equal(ExitCodes.InvalidArguments, missing.ExitCode);
        Assert.Contains("ntlike preset new", missing.Errors);
    }

    [Fact]
    public void Summary_HidesTheDataMarkedSensitive()
    {
        var preset = new Preset { Name = "Registre" };
        preset.Registry.Operations.Add(new RegistryOperation { Key = @"HKLM\SOFTWARE\Acme", Name = "Valeur", Type = RegistryValueType.String, Data = "SECRETXYZ", Sensitive = true });
        var path = _directory.Save(preset);

        var text = _host.Run("preset", "show", path);
        var json = _host.Run("preset", "show", path, "--json");

        Assert.Contains(@"HKLM\SOFTWARE\Acme\Valeur = ******** (String)", text.Output);
        Assert.DoesNotContain("SECRETXYZ", text.All + json.All);
    }

    [Fact]
    public void Summary_CoversEverySectionOfTheModel()
    {
        var preset = CompletePreset();
        preset.Components.RemoveSystemApps.Add("MicrosoftEdge");
        preset.Components.RemoveTasks.Add(@"\Microsoft\Windows\Defrag\ScheduledDefrag");
        preset.Additions.EnvironmentVariables.Add(new EnvironmentVariableAddition { Name = "JETON_API", Value = "valeur-cachée" });
        preset.Commands.Add(new BuildCommandItem { Name = "Nettoyer", Content = "valeur-cachée" });
        preset.PostSetup.Software.Add(new SoftwareItem { Name = "Outil FOG", PackageId = "outil", Kind = SoftwareKind.Winget, Phase = PostSetupPhase.FirstLogon, Snapin = SoftwareSnapin.Only });
        preset.Media.RemovePaths.Add("support");
        preset.Output.VirtualDisk.Enabled = true;
        preset.Build.ResumePoint = ResumePointKind.Commit;
        preset.Deployment.Fog.Registration.Enabled = true;
        preset.Deployment.Pxe.Enabled = true;

        var sections = PresetSummary.Describe(preset);

        Assert.Equal(
            ["components", "features", "updates", "drivers", "registry", "services", "settings", "additions", "commands", "unattend", "domain", "postSetup", "bootImage", "media", "output", "build", "deployment.fog", "deployment.wds", "deployment.network", "deployment.pxe"],
            sections.Select(s => s.Id));
        var text = string.Join("\n", sections.SelectMany(s => s.Groups).SelectMany(g => g.Items.Prepend(g.Title)));
        Assert.Contains("disque 0", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("boot.wim installation", text);
        Assert.Contains(@"HKLM\SOFTWARE\Test\MotDePasse_Password = ********", text);
        Assert.Contains(@"HKLM\SOFTWARE\Test\Texte = valeur (String)", text);
        Assert.All(["MicrosoftEdge", @"\Microsoft\Windows\Defrag\ScheduledDefrag", "JETON_API", "Nettoyer — avant le démontage", "Disque virtuel", "PC-{SYSSERIAL}", "(snapin FOG seulement)"], s => Assert.Contains(s, text));
        Assert.DoesNotContain("AAAAA-BBBBB", text);
        Assert.DoesNotContain("valeur-cachée", text);
        Assert.DoesNotContain("\n\n", text);
    }

    [Fact]
    public void Upgrade_LeavesACurrentPresetUntouched()
    {
        var content = "{\n  // commentaire à conserver\n  \"schemaVersion\": 1,\n  \"name\": \"Actuel\"\n}\n";
        var path = _directory.Write("actuel.ntlike.json", content);

        var result = _host.Run("preset", "upgrade", path);

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains("Rien à faire", result.Output);
        Assert.Equal(content, File.ReadAllText(path));
        Assert.Single(Directory.GetFiles(_directory.Path));
    }

    [Fact]
    public void Upgrade_ToAnotherFile_WritesTheCanonicalForm()
    {
        var source = _directory.Write("ancien.ntlike.json", """{ "name": "Ancien", "inconnue": 1 }""");
        var target = _directory.File("nouveau.ntlike.json");

        var result = _host.Run("preset", "upgrade", source, "-o", target);
        var refused = _host.Run("preset", "upgrade", source, "-o", target);

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains("NTL-PRESET-010", result.Errors);
        Assert.Contains("non repris", result.Errors);
        var loaded = PresetSerializer.LoadFile(target);
        Assert.Empty(loaded.Issues);
        Assert.Equal(PresetSerializer.Save(loaded.Preset), File.ReadAllText(target));
        Assert.Equal(ExitCodes.InvalidArguments, refused.ExitCode);
    }

    /// <summary>La version 1 n'a pas de migration : la conversion sur place est éprouvée directement.</summary>
    [Fact]
    public void Upgrade_InPlace_KeepsNumberedBackups()
    {
        var path = _directory.Write("ancien.ntlike.json", "original");
        using var output = new TestConsole();
        using var errors = new TestConsole();
        var command = new PresetUpgradeCommand(output, new ErrorConsole(errors));

        Assert.Equal(ExitCodes.Success, command.UpgradeInPlace(path, new Preset { Name = "Converti" }, sourceVersion: 1, migrated: true));
        File.WriteAllText(path, "second original");
        Assert.Equal(ExitCodes.Success, command.UpgradeInPlace(path, new Preset { Name = "Converti" }, sourceVersion: 1, migrated: true));

        Assert.Equal("Converti", PresetSerializer.LoadFile(path).Preset.Name);
        Assert.Equal("original", File.ReadAllText(path + ".bak"));
        Assert.Equal("second original", File.ReadAllText(path + ".2.bak"));
        Assert.Contains("Original conservé", output.Output);
    }

    [NonWindowsFact]
    public void Upgrade_KeepsAPresetWithPlainSecretsPrivate()
    {
#pragma warning disable CA1416 // Test ignoré sous Windows.
        const UnixFileMode ownerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        var preset = TestPresets.WithSecrets();
        var source = _directory.Save(preset);
        var copy = _directory.File("copie.ntlike.json");
        File.SetUnixFileMode(source, ownerOnly | UnixFileMode.GroupRead);
        using var output = new TestConsole();
        using var errors = new TestConsole();

        Assert.Equal(ExitCodes.Success, _host.Run("preset", "upgrade", source, "-o", copy).ExitCode);
        new PresetUpgradeCommand(output, new ErrorConsole(errors)).UpgradeInPlace(source, new Preset { Name = "Converti" }, sourceVersion: 1, migrated: true);

        Assert.Equal(ownerOnly, File.GetUnixFileMode(copy));
        Assert.Equal(ownerOnly | UnixFileMode.GroupRead, File.GetUnixFileMode(source));
        Assert.Equal(ownerOnly | UnixFileMode.GroupRead, File.GetUnixFileMode(source + ".bak"));
#pragma warning restore CA1416
    }

    [Fact]
    public void Upgrade_RefusesAPresetFromANewerVersion()
    {
        var result = _host.Run("preset", "upgrade", _directory.Write("futur.ntlike.json", """{ "schemaVersion": 99, "name": "Futur" }"""));

        Assert.Equal(ExitCodes.ValidationFailed, result.ExitCode);
        Assert.Contains("99", result.Errors);
    }

    [Fact]
    public void Schema_IsTheGeneratedSchema()
    {
        var path = _directory.File("schema/presets.schema.json");

        var text = _host.Run("preset", "schema");
        var file = _host.Run("preset", "schema", "-o", path);

        Assert.Equal(PresetSchema.Generate(), text.Output);
        Assert.Equal(ExitCodes.Success, file.ExitCode);
        Assert.Equal(Encoding.UTF8.GetBytes(PresetSchema.Generate()), File.ReadAllBytes(path));
        Assert.Empty(file.Errors);
    }

    /// <summary>Preset dont toutes les sections changent quelque chose.</summary>
    private static Preset CompletePreset()
    {
        var preset = new Preset { Name = "Complet" };
        preset.Components.RemovePaths.Add(@"Windows\System32\OneDriveSetup.exe");
        preset.Features.EnableFeatures.Add("NetFx3");
        preset.Updates.Packages.Add(new UpdatePackage { Path = @"D:\MAJ\kb.msu" });
        preset.Updates.StartComponentCleanup = true;
        preset.Drivers.Sources.Add(new DriverSource { Path = @"D:\Pilotes", Targets = ImageTargets.Install | ImageTargets.BootSetup, Label = "Stockage" });
        preset.Registry.Operations.Add(new RegistryOperation { Key = @"HKLM\SOFTWARE\Test", Name = "MotDePasse_Password", Type = RegistryValueType.String, Data = "valeur-secrete" });
        preset.Registry.Operations.Add(new RegistryOperation { Key = @"HKLM\SOFTWARE\Test", Name = "Texte", Type = RegistryValueType.String, Data = "valeur" });
        preset.Services.Changes.Add(new ServiceChange { Name = "Service inconnu", StartMode = ServiceStartMode.Manual });
        preset.Settings.Oem = new OemInformation { Manufacturer = "Contoso" };
        preset.Unattend.Enabled = true;
        preset.Unattend.ProductKey = "AAAAA-BBBBB-CCCCC-DDDDD-EEEEE";
        preset.Unattend.DiskLayout = DiskLayoutKind.UefiGpt;
        preset.Domain.Mode = DomainJoinMode.OfflineBlob;
        preset.Domain.OfflineBlobFile = @"D:\blob.txt";
        preset.PostSetup.Software.Add(new SoftwareItem { Name = "7-Zip", Kind = SoftwareKind.Winget, PackageId = "7zip.7zip" });
        preset.BootImage.Enabled = true;
        preset.BootImage.ServiceWinRE = true;
        preset.Output.CreateIso = true;
        preset.Deployment.Fog.Enabled = true;
        preset.Deployment.Fog.ApiToken = SecretValue.PromptAtBuild();
        preset.Deployment.Wds.Enabled = true;
        preset.Deployment.Network.Enabled = true;
        return preset;
    }
}
