using Microsoft.Extensions.DependencyInjection;
using Ntlike.Cli.Commands.Build;
using Ntlike.Cli.Planning;
using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Security;

namespace Ntlike.Cli.Tests.Commands;

public sealed class BuildCommandTests : IDisposable
{
    private const string Media = @"D:\Support";

    private readonly CliTestHost _host = CliTestHost.Windows();
    private readonly TemporaryDirectory _directory = new();
    private readonly string _log;

    public BuildCommandTests()
    {
        _log = _directory.File("build.log");
        _host.Dism.Images = [TestPresets.Edition()];
        _host.Files.Add(Media + @"\sources\install.wim").Add(Media + @"\sources\boot.wim").Add(Media + @"\setup.exe");
        _host.Runner.Handler = _ => FakeProcessRunner.Ok();
    }

    public void Dispose()
    {
        _host.Dispose();
        _directory.Dispose();
    }

    [Fact]
    public void Build_ExecutesThePlanAndPrintsTheSummary()
    {
        var result = Build(TestPresets.Simple(), "--yes");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains("Construction terminée", result.Output);
        Assert.Contains("Résultat", result.Output);
        Assert.Contains("réussie", result.Output);
        Assert.Contains("6 — Windows 11 Pro", result.Output);
        Assert.Contains("Fichiers produits", result.Output);
        Assert.Contains(_host.Runner.Requests, r => r.Arguments.Contains("/Mount-Image", StringComparison.Ordinal));
        Assert.Contains(_host.Runner.Requests, r => r.Arguments.Contains("/Commit-Image", StringComparison.Ordinal));
        Assert.Contains(_host.Runner.Requests, r => r.Arguments.Contains("/Unmount-Image", StringComparison.Ordinal));
        Assert.True(File.Exists(_log));

        // Le service DISM de l'exécution écrit dans l'espace de travail.
        var options = Assert.Single(_host.Dism.CreatedWith);
        Assert.StartsWith(@"C:\NTLike\", options.LogPath);
        Assert.StartsWith(@"C:\NTLike\", options.ScratchDirectory);
    }

    [Fact]
    public void WithoutYes_ANonInteractiveConsoleIsRefusedBeforeAnything()
    {
        var result = Build(TestPresets.Simple());

        Assert.Equal(ExitCodes.InvalidArguments, result.ExitCode);
        Assert.Contains("n'est pas interactive", result.Errors);
        Assert.Contains("--yes", result.Errors);
        Assert.Empty(_host.Runner.Requests);
        Assert.Empty(_host.Dism.Calls);
        Assert.False(File.Exists(_log));
    }

    [Theory]
    [InlineData("n", ExitCodes.Cancelled)]
    [InlineData("", ExitCodes.Cancelled)]
    [InlineData("o", ExitCodes.Success)]
    public void Confirmation_DefaultsToNo(string answer, int expected)
    {
        _host.Interactive = true;
        _host.Input.Add(answer);

        var result = Build(TestPresets.Simple());

        Assert.Equal(expected, result.ExitCode);
        Assert.Contains("Exécuter ces", result.Output);
        Assert.Equal(expected == ExitCodes.Success, _host.Runner.Requests.Count > 0);
        if (expected == ExitCodes.Cancelled)
        {
            Assert.Contains("rien n'a été exécuté", result.Errors);
        }
    }

    [Fact]
    public void OtherSystems_AndUsersWithoutElevation_AreRefused()
    {
        using var linux = new CliTestHost();
        using var user = CliTestHost.Windows(elevated: false);
        var preset = _directory.Save(TestPresets.Simple());

        var onLinux = linux.Run("build", preset, "--source", Media, "--yes");
        var asUser = user.Run("build", preset, "--source", Media, "--yes");

        Assert.Equal(ExitCodes.WindowsRequired, onLinux.ExitCode);
        Assert.Contains("--what-if", onLinux.Errors);
        Assert.Contains("export-script", onLinux.Errors);
        Assert.Equal(ExitCodes.NotElevated, asUser.ExitCode);
        Assert.Contains("droits d'administrateur", asUser.Errors);
        Assert.Empty(linux.Runner.Requests);
        Assert.Empty(user.Runner.Requests);
    }

    [Fact]
    public void WhatIf_SimulatesOnAnySystemWithoutExecutingAnything()
    {
        using var host = new CliTestHost();
        var preset = _directory.Save(TestPresets.WithSecrets());

        var result = host.Run("build", preset, "--source", @"D:\ISO\Win11.iso", "--what-if");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains("simulation (rien n'est exécuté)", result.Output);
        Assert.Contains("Simulation terminée", result.Output);
        Assert.Contains("→ ", result.Output);
        Assert.Empty(host.Runner.Requests);
        Assert.Empty(host.Files.Files);
        Assert.Empty(host.Files.Directories);
        Assert.All(TestPresets.Secrets, secret => Assert.DoesNotContain(secret, result.All));
    }

    [Fact]
    public void PlanErrors_PreventTheExecution()
    {
        var result = Build(TestPresets.Invalid(), "--yes");

        Assert.Equal(ExitCodes.ValidationFailed, result.ExitCode);
        Assert.Contains("NTL-POST-001", result.Output);
        Assert.Contains("rien n'a été exécuté", result.Errors);
        Assert.Empty(_host.Runner.Requests);
    }

    [Fact]
    public void Strict_RefusesWarnings()
    {
        var result = Build(TestPresets.WithSecrets(), "--yes", "--strict");

        Assert.Equal(ExitCodes.ValidationFailed, result.ExitCode);
        Assert.Contains("--strict", result.Errors);
        Assert.Empty(_host.Runner.Requests);
    }

    [Fact]
    public void FailedStep_GivesExitCode4TheRollbackAndTheResumeCommand()
    {
        _host.Runner.Handler = r => r.Arguments.Contains("/Enable-Feature", StringComparison.Ordinal)
            ? new ProcessResult(5, "Error: 5\nAccès refusé.", string.Empty, TimeSpan.FromSeconds(1))
            : FakeProcessRunner.Ok();
        var preset = TestPresets.Simple();
        preset.Features.EnableFeatures.Add("NetFx3");

        var result = Build(preset, "--yes");

        Assert.Equal(ExitCodes.ExecutionFailed, result.ExitCode);
        Assert.Contains("Construction interrompue", result.Output);
        Assert.Contains("en échec", result.Output);
        Assert.Contains("NTL-EXEC-004", result.Output);
        Assert.Contains("Reprise :", result.Output);
        Assert.Contains("--resume", result.Output);
        Assert.Contains(_host.Runner.Requests, r => r.Arguments.Contains("/Discard", StringComparison.Ordinal));
    }

    [Fact]
    public void AnotherBuild_IsRefusedWithOneLineAndExitCode9()
    {
        _host.Files.Locked = true;
        _host.Services.AddSingleton(sp => new PlanRunner(
            sp.GetRequiredService<IHostEnvironment>(),
            sp.GetRequiredService<IProcessRunner>(),
            sp.GetRequiredService<IFileSystem>(),
            sp.GetRequiredService<IDismServiceFactory>(),
            sp.GetRequiredService<IToolLocator>(),
            sp.GetRequiredService<IRegistryEditor>(),
            sp) { LockFile = @"C:\construction.lock" });

        var result = Build(TestPresets.Simple(), "--yes");

        Assert.Equal(ExitCodes.Busy, result.ExitCode);
        Assert.StartsWith("Erreur : ", result.Errors);
        Assert.Single(result.Errors.Trim().Split('\n'));
        Assert.Empty(_host.Runner.Requests);
    }

    [Fact]
    public void AllowErrors_BuildsAPlanWithErrors()
    {
        var refused = Build(TestPresets.Invalid(), "--yes");
        var allowed = Build(TestPresets.Invalid(), "--yes", "--allow-errors");

        Assert.Equal(ExitCodes.ValidationFailed, refused.ExitCode);
        Assert.NotEqual(ExitCodes.ValidationFailed, allowed.ExitCode);
        Assert.NotEmpty(_host.Runner.Requests);
    }

    [Fact]
    public void Processors_AreLimitedForEveryProgram()
    {
        Assert.Equal(ExitCodes.Success, Build(TestPresets.Simple(), "--yes", "--processors", "2").ExitCode);

        Assert.Contains(_host.Runner.Requests, r => r.Processors == 2 && r.Arguments.Contains("/Export-Image", StringComparison.Ordinal));
        Assert.NotEqual(ExitCodes.Success, Build(TestPresets.Simple(), "--yes", "--processors", "0").ExitCode);
    }

    [Fact]
    public void ContinueOnError_GivesExitCode7()
    {
        _host.Runner.Handler = r => r.Arguments.Contains("/Export-Image", StringComparison.Ordinal)
            ? new ProcessResult(5, "Error: 5", string.Empty, TimeSpan.FromSeconds(1))
            : FakeProcessRunner.Ok();

        var result = Build(TestPresets.Simple(), "--yes", "--continue-on-error");

        Assert.Equal(ExitCodes.CompletedWithErrors, result.ExitCode);
        Assert.Contains("terminée avec des étapes en échec", result.Output);
    }

    [Fact]
    public async Task Cancellation_RollsBackAndGivesExitCode130()
    {
        using var cancellation = new CancellationTokenSource();
        _host.Runner.Handler = r =>
        {
            if (r.Arguments.Contains("/Mount-Image", StringComparison.Ordinal))
            {
                cancellation.Cancel();
            }

            return FakeProcessRunner.Ok();
        };

        var preset = _directory.Save(TestPresets.Simple());
        var result = await _host.RunAsync(cancellation.Token, "build", preset, "--source", Media, "--index", "6", "--yes", "--log", _log);

        Assert.Equal(ExitCodes.Cancelled, result.ExitCode);
        Assert.Contains("Construction annulée", result.Output);
        Assert.Contains(_host.Runner.Requests, r => r.Arguments.Contains("/Unmount-Image", StringComparison.Ordinal) && r.Arguments.Contains("/Discard", StringComparison.Ordinal));
    }

    [Fact]
    public void UnknownResumeStep_IsAUsageError()
    {
        var result = Build(TestPresets.Simple(), "--yes", "--start-at", "etape:inconnue");

        Assert.Equal(ExitCodes.InvalidArguments, result.ExitCode);
        Assert.Contains("etape:inconnue", result.Output);
        Assert.Empty(_host.Runner.Requests);
    }

    [Fact]
    public void ResumeInOpenScopes_RequiresStartAt()
    {
        var result = Build(TestPresets.Simple(), "--yes", "--resume-in-open-scopes");

        Assert.Equal(ExitCodes.InvalidArguments, result.ExitCode);
        Assert.Contains("--start-at", result.Errors);
    }

    [Fact]
    public void Secrets_AreResolvedButNeverPrintedNorLogged()
    {
        _host.Interactive = true;
        var preset = TestPresets.WithSecrets();
        preset.Unattend.AdministratorPassword = SecretValue.PromptAtBuild();
        _host.Input.Add("Administrateur!44");

        var result = Build(preset, "--yes", "--verbose");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains(TestPresets.Encoded(TestPresets.JoinPassword), string.Concat(_host.Files.Files.Values));
        var log = File.ReadAllText(_log);
        foreach (var secret in TestPresets.Secrets.Append("Administrateur!44"))
        {
            Assert.DoesNotContain(secret, result.All);
            Assert.DoesNotContain(secret, log);
            Assert.DoesNotContain(TestPresets.Encoded(secret), result.All + log);
        }
    }

    /// <summary>Le script exporté donne les secrets à saisir par l'environnement d'un seul appel.</summary>
    [Fact]
    public void PromptedSecret_IsReadFromItsVariable()
    {
        var preset = TestPresets.WithSecrets();
        preset.Domain!.Password = SecretValue.PromptAtBuild();
        _host.Host.Variables["NTLIKE_SECRET_DOMAIN_PASSWORD"] = "Par-Variable!45";

        var result = Build(preset, "--yes", "--verbose");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains(TestPresets.Encoded("Par-Variable!45"), string.Concat(_host.Files.Files.Values));
        Assert.All(["Par-Variable!45", TestPresets.Encoded("Par-Variable!45")], s => Assert.DoesNotContain(s, result.All + File.ReadAllText(_log)));
    }

    [Fact]
    public void PromptedSecret_IsRefusedInNonInteractiveMode()
    {
        var preset = TestPresets.WithSecrets();
        preset.Unattend.AdministratorPassword = SecretValue.PromptAtBuild();

        var result = Build(preset, "--yes");

        Assert.Equal(ExitCodes.ValidationFailed, result.ExitCode);
        Assert.Contains("NTL-SECRET-001", result.Output);
        Assert.Contains("interactive", result.Output);
        Assert.Empty(_host.Runner.Requests);
    }

    [Fact]
    public void UnreadableSource_StopsTheBuild()
    {
        _host.Dism.Failure = new DismException("Fichier endommagé.", 13, "0x8007000D", string.Empty);

        var result = Build(TestPresets.Simple(), "--yes");

        Assert.Equal(ExitCodes.ExecutionFailed, result.ExitCode);
        Assert.Contains("0x8007000D", result.Errors);
        Assert.Empty(_host.Runner.Requests);
    }

    [Fact]
    public void Verbose_ShowsTheActions()
    {
        var quiet = Build(TestPresets.Simple(), "--yes");
        var verbose = Build(TestPresets.Simple(), "--yes", "--verbose");

        Assert.DoesNotContain("  → ", quiet.Output);
        Assert.Contains("  → ", verbose.Output);
    }

    [Fact]
    public void ResumeCommand_ReplacesThePreviousResumePoint()
    {
        Assert.Equal(
            "ntlike build \"mon preset.ntlike.json\" --yes --start-at install#6:unmount:009",
            BuildCommand.ResumeCommand(
                ["build", "mon preset.ntlike.json", "--start-at", "global:x:001", "--resume-in-open-scopes", "--yes"],
                "install#6:unmount:009"));
        Assert.Equal("ntlike build p.json --start-at b", BuildCommand.ResumeCommand(["build", "--start-at=a", "p.json"], "b"));
    }

    private CliResult Build(Preset preset, params string[] options) =>
        _host.Run(["build", _directory.Save(preset), "--source", Media, "--index", "6", "--log", _log, .. options]);
}
