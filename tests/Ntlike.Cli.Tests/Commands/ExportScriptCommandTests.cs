using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.Cli.Commands.Build;
using Ntlike.Cli.Planning;
using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Utilities;

namespace Ntlike.Cli.Tests.Commands;

public sealed class ExportScriptCommandTests : IDisposable
{
    private const string Source = @"D:\ISO\Win11.iso";

    private readonly CliTestHost _host = new();
    private readonly TemporaryDirectory _directory = new();
    private readonly string _script;

    public ExportScriptCommandTests() => _script = _directory.File(Path.Combine("scripts", "construction.ps1"));

    public void Dispose()
    {
        _host.Dispose();
        _directory.Dispose();
    }

    [Fact]
    public void Export_WritesAUtf8ScriptWithBomAndPrintsTheNextSteps()
    {
        var result = Export(TestPresets.Simple());

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        var bytes = File.ReadAllBytes(_script);
        Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
        var script = Encoding.UTF8.GetString(bytes);
        Assert.Contains("#Requires -RunAsAdministrator", script);
        Assert.Contains("Poste de test", script);
        Assert.Contains("Script exporté", result.Output);
        Assert.Contains("construction.ps1", result.Output);
        Assert.Contains("powershell.exe -NoProfile -ExecutionPolicy Bypass -File", result.Output);
        Assert.Contains("-StartAtStep", result.Output);
        Assert.Contains("0 = succès ; 1 = arrêt ou annulation ; 2 = terminé avec des étapes en échec ; 3 = exécution refusée", result.Output);
        Assert.DoesNotContain("-SensitiveContentDirectory", result.Output);
    }

    [Fact]
    public void Secrets_StayOutOfTheScriptAndOfTheOutput()
    {
        var preset = TestPresets.WithSecrets();
        preset.Unattend.AdministratorPassword = SecretValue.PromptAtBuild();

        var result = Export(preset);

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains("Contenus sensibles demandés par le script", result.Output);
        Assert.Contains("-Sensitive1", result.Output);
        Assert.Contains("--sensitive-dir", result.Output);
        AssertNoSecret(result.All);
        AssertNoSecret(File.ReadAllText(_script));
        Assert.DoesNotContain(PlaceholderSecretResolver.Placeholder, File.ReadAllText(_script));
    }

    [Fact]
    public void SensitiveDirectory_ReceivesTheFilesOfTheScript()
    {
        var secrets = _directory.File("secrets");

        var result = Export(TestPresets.WithSecrets(), "--sensitive-dir", secrets);

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        var files = Directory.GetFiles(secrets);
        Assert.NotEmpty(files);
        Assert.Contains(files, f => File.ReadAllText(f).Contains(TestPresets.JoinPassword, StringComparison.Ordinal));
        Assert.Contains("mots de passe en clair", result.Output);
        Assert.Contains("-SensitiveContentDirectory", result.Output);
        AssertNoSecret(result.All);
        AssertNoSecret(File.ReadAllText(_script));
    }

    /// <summary>Le script est exécuté sur un autre ordinateur : la commande affichée ne contient aucun chemin de ce système.</summary>
    [Fact]
    public void NextSteps_DependOnTheComputerThatRunsTheScript()
    {
        var elsewhere = Export(TestPresets.WithSecrets(), "--sensitive-dir", _directory.File("secrets")).Output;
        Assert.Contains("1. Copier construction.ps1 et le dossier secrets dans un dossier", elsewhere);
        Assert.Contains("-File construction.ps1 -SensitiveContentDirectory secrets\n", elsewhere);

        using var windows = CliTestHost.Windows();
        var here = windows.Run("export-script", _directory.Save(TestPresets.Simple()), "--source", Source, "--no-source-info", "-o", _script).Output;
        Assert.DoesNotContain("Copier construction.ps1", here);
        Assert.Contains($"-File {CommandLine.Quote(_script)}\n", here);
    }

    [NonWindowsFact]
    public void FilesWithSecrets_AreReadableByTheirOwnerOnly()
    {
#pragma warning disable CA1416 // Test ignoré sous Windows.
        const UnixFileMode ownerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        var secrets = _directory.File("secrets");

        Export(TestPresets.WithSecrets());
        Assert.NotEqual(ownerOnly, File.GetUnixFileMode(_script));
        Export(TestPresets.WithSecrets(), "--sensitive-dir", secrets);
        Export(TestPresets.WithSecrets(), "--include-secrets");

        Assert.Equal(ownerOnly, File.GetUnixFileMode(_script));
        Assert.All(Directory.GetFiles(secrets), file => Assert.Equal(ownerOnly, File.GetUnixFileMode(file)));
        Assert.NotEmpty(Directory.GetFiles(secrets));
#pragma warning restore CA1416
    }

    [Fact]
    public void IncludeSecrets_WarnsAndKeepsTheOutputClean()
    {
        var result = Export(TestPresets.WithSecrets(), "--include-secrets");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains("le script contient des mots de passe", result.Output);
        Assert.DoesNotContain("Contenus sensibles demandés", result.Output);
        AssertNoSecret(result.All);
    }

    [Fact]
    public void PlanWithErrors_IsNotExportedUnlessAllowed()
    {
        var refused = Export(TestPresets.Invalid());
        Assert.Equal(ExitCodes.ValidationFailed, refused.ExitCode);
        Assert.Contains("script non exporté", refused.Errors);
        Assert.False(File.Exists(_script));

        var allowed = Export(TestPresets.Invalid(), "--allow-errors");
        Assert.Equal(ExitCodes.ValidationFailed, allowed.ExitCode);
        Assert.True(File.Exists(_script));
        Assert.Contains("AllowPlanErrors", File.ReadAllText(_script));
    }

    [Fact]
    public void Options_AreAppliedToTheScript()
    {
        Export(TestPresets.Simple(), "--no-admin-check", "--no-comments");
        var compact = File.ReadAllText(_script);
        Export(TestPresets.Simple());

        Assert.DoesNotContain("#Requires -RunAsAdministrator", compact);
        Assert.True(compact.Length < File.ReadAllText(_script).Length);
    }

    [Fact]
    public void Tools_OfThisComputerAreWrittenUnlessPortable()
    {
        using var host = CliTestHost.Windows();
        host.Services.AddSingleton<IToolLocator>(new AdkTools());
        var preset = _directory.Save(TestPresets.Simple());

        host.Run("export-script", preset, "--source", Source, "--no-source-info", "-o", _script);
        Assert.Contains(AdkTools.Dism, File.ReadAllText(_script));

        host.Run("export-script", preset, "--source", Source, "--no-source-info", "-o", _script, "--portable");
        Assert.DoesNotContain(AdkTools.Dism, File.ReadAllText(_script));
    }

    /// <summary>Hors Windows, un fichier du preset lu dans <c>/home/…</c> n'existe pas sur l'ordinateur de construction.</summary>
    [NonWindowsFact]
    public void PathsOfThisSystem_AreReportedWithTheOptionThatReplacesThem()
    {
        _directory.Write(Path.Combine("l'atelier", "outil.msi"), "contenu");
        var preset = TestPresets.Simple();
        preset.PostSetup.Software.Add(new SoftwareItem { Name = "Outil", Kind = SoftwareKind.Msi, Source = @"{preset}\l'atelier\outil.msi" });
        var file = _directory.Save(preset);

        var local = _host.Run("export-script", file, "--source", _directory.Write("Win11.iso", "ISO"), "-o", _script);
        var moved = _host.Run("export-script", file, "--source", Source, "--preset-dir", @"D:\Presets", "-o", _script);

        Assert.Equal(ExitCodes.Success, local.ExitCode);
        Assert.Contains($"{_directory.File("Win11.iso")} (--source), {_directory.Path} (--preset-dir)", local.Errors);
        Assert.Equal(ExitCodes.Success, moved.ExitCode);
        Assert.DoesNotContain("emplacements de ce système", moved.All);
        Assert.Contains(@"'D:\Presets\l''atelier\outil.msi'", File.ReadAllText(_script));
    }

    [Fact]
    public void LocalPaths_AreThoseThatTheScriptReallyUses()
    {
        var request = new BuildRequest
        {
            SourcePath = @"D:\ISO\Win11.iso",
            PresetDirectory = "/home/admin/l'atelier/",
            WorkspaceRoot = @"C:\NTLike",
            IsoOutputPath = @"{output}\poste.iso",
            ExistingMountDirectory = "/mnt/image",
        };

        Assert.Equal(["/home/admin/l'atelier/ (--preset-dir)"], ExportScriptCommand.FindLocalPaths(request, @"Copy-NtlItem -Source '\home\admin\l''atelier\outil.msi'"));
        Assert.Empty(ExportScriptCommand.FindLocalPaths(request, "Write-Output 'rien'"));
    }

    [Fact]
    public void InvalidOptions_GiveExitCode2()
    {
        var preset = _directory.Save(TestPresets.Simple());

        var noOutput = _host.Run("export-script", preset, "--source", Source);
        var wrongExtension = _host.Run("export-script", preset, "--source", Source, "-o", "script.txt");
        var exclusive = _host.Run("export-script", preset, "--source", Source, "-o", _script, "--include-secrets", "--sensitive-dir", "x");

        Assert.All([noOutput, wrongExtension, exclusive], r => Assert.Equal(ExitCodes.InvalidArguments, r.ExitCode));
        Assert.Contains("--output est obligatoire", noOutput.Errors);
        Assert.Contains(".ps1", wrongExtension.Errors);
        Assert.Contains("s'excluent", exclusive.Errors);
    }

    [Fact]
    public void SecretUsage_IsDetectedOutsideSensitiveFiles()
    {
        var plan = new BuildPlan { Layout = new WorkspaceLayout(@"C:\NTLike") };
        plan.Steps.Add(new PlanStep { Id = "a", Title = "A", Actions = { new WriteTextFileAction(@"C:\x", "secret") { Sensitive = true } } });
        plan.Steps.Add(new PlanStep { Id = "b", Title = "B", Actions = { new RunProcessAction("net.exe", "use secret") } });
        plan.Steps.Add(new PlanStep { Id = "c", Title = "C", Finally = { new PowerShellAction("'secret'") } });
        plan.Steps.Add(new PlanStep { Id = "d", Title = "D", OpensScope = new ScopeOpen("s", [new WriteTextFileAction(@"C:\y", "secret")]) });
        plan.Steps.Add(new PlanStep { Id = "e", Title = "E", Actions = { new MessageAction("rien") } });

        Assert.Equal(["b", "c", "d"], PlanSecretUsage.FindOutsideSensitiveFiles(plan, "secret"));
    }

    private static void AssertNoSecret(string text) => Assert.All(TestPresets.Secrets, secret =>
    {
        Assert.DoesNotContain(secret, text);
        Assert.DoesNotContain(Convert.ToBase64String(Encoding.UTF8.GetBytes(secret)), text);
    });

    private CliResult Export(Preset preset, params string[] options) =>
        _host.Run(["export-script", _directory.Save(preset), "--source", Source, "-o", _script, .. options]);

    /// <summary>Outils de l'ADK installés à leur emplacement habituel.</summary>
    private sealed class AdkTools : IToolLocator
    {
        public const string Dism = @"C:\ADK\DISM\dism.exe";

        public string DismPath => Dism;

        public string RegPath => "reg.exe";

        public string PowerShellPath => "powershell.exe";

        public string? OscdimgPath => @"C:\ADK\Oscdimg\oscdimg.exe";

        public string? WinPEAddonPath => null;
    }
}
