using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Registry;
using Ntlike.Core.Reports;
using static Ntlike.Core.Tests.Execution.TestPlans;

namespace Ntlike.Core.Tests.Execution;

/// <summary>Actions de l'exécuteur : processus, scripts, fichiers, registre, actions DISM dynamiques.</summary>
public sealed class PlanExecutorActionTests
{
    private const string Mount = @"C:\NTLike\Mount\Install";
    private const string Tail = @" /English /LogPath:""C:\NTLike\Logs\dism.log"" /ScratchDir:""C:\NTLike\Scratch""";

    private readonly FakeProcessRunner _runner = new();
    private readonly InMemoryFileSystem _files = new();
    private readonly FakeDismService _dism = new();
    private readonly RecordingObserver _observer = new();
    private readonly List<TimeSpan> _delays = new();

    private PlanExecutor CreateExecutor(IRegistryEditor? registry = null, IToolLocator? tools = null) =>
        new(_runner, _files, _dism, tools, registry)
        {
            DelayAsync = (delay, _) =>
            {
                _delays.Add(delay);
                return Task.CompletedTask;
            },
        };

    private Task<ExecutionResult> Execute(params PlanAction[] actions) => Execute(null, actions);

    private Task<ExecutionResult> Execute(IRegistryEditor? registry, params PlanAction[] actions) =>
        CreateExecutor(registry).ExecuteAsync(Plan(Step("step", actions)), new ExecutionOptions(), _observer);

    [Fact]
    public async Task Retries_until_success_with_the_configured_delay()
    {
        _runner.On("flaky", FakeProcessRunner.Exit(1), FakeProcessRunner.Exit(2), FakeProcessRunner.Ok());

        var result = await Execute(new RunProcessAction("tool.exe", "flaky") { Retries = 3, RetryDelaySeconds = 7 });

        Assert.True(result.Success);
        Assert.Equal(3, _runner.Requests.Count);
        Assert.Equal([TimeSpan.FromSeconds(7), TimeSpan.FromSeconds(7)], _delays);
    }

    [Fact]
    public async Task Exhausted_retries_fail_with_the_attempt_count()
    {
        _runner.On("flaky", FakeProcessRunner.Exit(1));

        var result = await Execute(new RunProcessAction("tool.exe", "flaky") { Retries = 2, Description = "Outil capricieux" });

        Assert.Equal(3, _runner.Requests.Count);
        var step = Assert.Single(result.Steps);
        Assert.Equal(StepOutcome.Failed, step.Outcome);
        Assert.Equal("Outil capricieux : code de sortie 1 (après 3 tentatives)", step.Error);
    }

    [Theory]
    [InlineData(3010)]
    [InlineData(1641)]
    public async Task Success_exit_codes_and_reboot_required(int code)
    {
        _runner.On("pending", FakeProcessRunner.Exit(code));
        _runner.On("custom", FakeProcessRunner.Exit(1));

        var result = await Execute(
            new RunProcessAction("dism.exe", "pending") { SuccessExitCodes = [0, code] },
            new RunProcessAction("robocopy.exe", "custom") { SuccessExitCodes = [0, 1, 2, 3] });

        Assert.True(result.Success);
        Assert.True(result.RebootRequired);
    }

    private const string AddedDrivers = """
        Searching for driver packages to install...
        Found 3 driver package(s) to install.
        Installing 1 of 3 - D:\p\a\a.inf: The driver package was successfully installed.
        Installing 2 of 3 - D:\p\b\b.inf: Error - An error occurred. The driver package could not be installed.
        Installing 3 of 3 - D:\p\c\c.inf: The driver package was successfully installed.

        Error: 50
        """;

    private static RunProcessAction AddDriver(string path) => new("dism.exe", "/Add-Driver " + path) { OutputKind = ProcessOutputKind.Dism, Description = "Ajoute " + path };

    [Fact]
    public async Task Refused_driver_is_named_and_does_not_stop_the_build()
    {
        _runner.On("/Add-Driver", FakeProcessRunner.Exit(50, AddedDrivers));

        var result = await Execute(AddDriver(@"D:\p"));

        var step = Assert.Single(result.Steps);
        Assert.Equal(StepOutcome.SucceededWithWarnings, step.Outcome);
        Assert.Contains(@"D:\p\b\b.inf", Assert.Single(step.Warnings), StringComparison.Ordinal);
        Assert.Equal(
            [("a.inf", ReportStatus.Added), ("c.inf", ReportStatus.Added), ("b.inf", ReportStatus.Refused)],
            step.Report.Select(e => (e.Name, e.Status)));
        Assert.Contains("could not be installed", step.Report[2].Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Refused_drivers_never_stop_the_build_even_when_none_is_accepted()
    {
        _runner.On("a.inf", FakeProcessRunner.Exit(50, @"Installing 1 of 1 - D:\a.inf: Error - An error occurred."));
        _runner.On("b.inf", FakeProcessRunner.Exit(50, @"Installing 1 of 1 - D:\b.inf: Error - An error occurred."));

        var step = Assert.Single((await Execute(AddDriver(@"D:\a.inf"), AddDriver(@"D:\b.inf"))).Steps);

        Assert.Equal(StepOutcome.SucceededWithWarnings, step.Outcome);
        Assert.Equal([@"Pilote refusé par DISM : D:\a.inf", @"Pilote refusé par DISM : D:\b.inf"], step.Warnings);
        Assert.Equal([ReportStatus.Refused, ReportStatus.Refused], step.Report.Select(e => e.Status));
    }

    [Fact]
    public async Task Interrupted_driver_command_is_a_failure()
    {
        _runner.On("/Add-Driver", FakeProcessRunner.Exit(2, """
            Installing 1 of 3 - D:\p\a\a.inf: The driver package was successfully installed.
            Installing 2 of 3 - D:\p\b\b.inf: Error - An error occurred.
            """));

        Assert.Equal(StepOutcome.Failed, Assert.Single((await Execute(AddDriver(@"D:\p"))).Steps).Outcome);
    }

    [Fact]
    public async Task Exit_code_3010_is_a_failure_unless_listed()
    {
        _runner.On("pending", FakeProcessRunner.Exit(3010));

        var result = await Execute(new RunProcessAction("dism.exe", "pending"));

        Assert.False(result.Success);
        Assert.False(result.RebootRequired);
    }

    [Fact]
    public async Task Timeout_is_passed_to_the_runner_and_reported()
    {
        _runner.On("slow", FakeProcessRunner.Exit(-1) with { TimedOut = true });

        var result = await Execute(new RunProcessAction("tool.exe", "slow") { TimeoutSeconds = 30, WorkingDirectory = @"C:\NTLike\Temp" });

        var request = Assert.Single(_runner.Requests);
        Assert.Equal(TimeSpan.FromSeconds(30), request.Timeout);
        Assert.Equal(@"C:\NTLike\Temp", request.WorkingDirectory);
        Assert.Contains("délai maximal dépassé (30 s)", Assert.Single(result.Steps).Error);
    }

    [Fact]
    public async Task Allowed_failure_becomes_a_warning()
    {
        _runner.On("optional", FakeProcessRunner.Exit(4));

        var result = await Execute(new RunProcessAction("tool.exe", "optional") { AllowFailure = true }, Run("next"));

        Assert.True(result.Success);
        var step = Assert.Single(result.Steps);
        Assert.Equal(StepOutcome.SucceededWithWarnings, step.Outcome);
        Assert.Contains("échec toléré", Assert.Single(step.Warnings));
        Assert.Equal(2, _runner.Requests.Count);
    }

    [Fact]
    public async Task Missing_program_fails_the_step_with_its_message()
    {
        _runner.OnAsync(r => r.FileName == "absent.exe", (_, _, _) => throw new InvalidOperationException("Impossible de démarrer « absent.exe »"));

        var result = await Execute(new RunProcessAction("absent.exe", ""));

        Assert.Contains("Impossible de démarrer « absent.exe »", Assert.Single(result.Steps).Error);
    }

    [Fact]
    public async Task Dism_output_reports_progress_and_error_code()
    {
        _runner.On("/Add-Package", FakeProcessRunner.Exit(
            unchecked((int)0x800F081F),
            "Deployment Image Servicing and Management tool\n[==========                 18.0%                          ]\n[===========================100.0%==========================]\nError: 0x800f0950\nThe source files could not be found."));

        var result = await Execute(new RunProcessAction("dism.exe", "/Add-Package") { OutputKind = ProcessOutputKind.Dism });

        Assert.Equal([18.0, 100.0], _observer.ProgressValues);
        Assert.DoesNotContain(_observer.Outputs, o => o.Contains('%', StringComparison.Ordinal));
        var error = Assert.Single(result.Steps).Error;
        Assert.Contains("0x800F081F (-2146498529)", error);
        Assert.Contains("erreur DISM 0x800f0950", error);
        Assert.Contains("The source files could not be found.", error);
    }

    [Fact]
    public async Task PowerShell_action_can_declare_dism_output()
    {
        const string output = "Traitement de KB1.msu\n[==========                 18.0%                          ]\n[===========================100.0%==========================]\nError: 0x800f0950\nThe source files could not be found.";
        _runner.On("-File", FakeProcessRunner.Exit(1, output));

        var dism = await Execute(new PowerShellAction("& dism.exe /Add-Package") { Description = "Intégrer les mises à jour", OutputKind = ProcessOutputKind.Dism });

        Assert.Equal([18.0, 100.0], _observer.ProgressValues);
        Assert.DoesNotContain(_observer.Outputs, o => o.Contains("100.0%", StringComparison.Ordinal));
        Assert.Contains("Traitement de KB1.msu", _observer.Outputs);
        Assert.Equal(
            "Intégrer les mises à jour : code de sortie 1 (erreur DISM 0x800f0950) ; dernières lignes : Traitement de KB1.msu | Error: 0x800f0950 | The source files could not be found.",
            Assert.Single(dism.Steps).Error);

        _observer.ProgressValues.Clear();
        var plain = await Execute(new PowerShellAction("& dism.exe /Add-Package"));

        Assert.Empty(_observer.ProgressValues);
        Assert.Contains(_observer.Outputs, o => o.Contains("100.0%", StringComparison.Ordinal));
        Assert.DoesNotContain("erreur DISM", Assert.Single(plain.Steps).Error);
    }

    [Fact]
    public async Task PowerShell_action_runs_a_temporary_utf8_bom_script()
    {
        PlanExecutorTestsHelpers.KeepWrittenScripts(_runner, _files, out var scripts);
        var tools = new TestTools { PowerShellPath = @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe" };
        var plan = Plan(Step("install#1:post setup", new PowerShellAction("Write-Output 'é'") { TimeoutSeconds = 60 }, new PowerShellAction("exit 0")));

        var result = await CreateExecutor(tools: tools).ExecuteAsync(plan);

        Assert.True(result.Success);
        Assert.Equal(
            [
                @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File ""C:\NTLike\Temp\Scripts\install_1_post_setup.ps1""",
                @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File ""C:\NTLike\Temp\Scripts\install_1_post_setup-2.ps1""",
            ],
            _runner.CommandLines);
        Assert.Equal(TimeSpan.FromSeconds(60), _runner.Requests[0].Timeout);
        Assert.Equal(new MemoryFile(ScriptWarnings.Wrap("Write-Output 'é'"), TextFileEncoding.Utf8Bom), scripts[@"C:\NTLike\Temp\Scripts\install_1_post_setup.ps1"]);
        Assert.False(_files.FileExists(@"C:\NTLike\Temp\Scripts\install_1_post_setup.ps1"));
    }

    [Fact]
    public async Task PowerShell_warning_lines_become_step_warnings()
    {
        _runner.On("-File", FakeProcessRunner.Exit(0, "3 éléments retirés.\nAVERTISSEMENT : Le service Contoso dépend de Spooler."));

        var result = await Execute(new PowerShellAction("exit 0"));

        Assert.True(result.Success);
        Assert.Equal(["Le service Contoso dépend de Spooler."], Assert.Single(result.Steps).Warnings);
        Assert.Contains("3 éléments retirés.", _observer.Outputs);
        Assert.DoesNotContain(_observer.Outputs, o => o.Contains("Contoso", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Failed_PowerShell_script_is_kept_for_diagnosis()
    {
        _runner.On("-File", FakeProcessRunner.Exit(1, error: "Erreur du script"));

        var result = await Execute(new PowerShellAction("throw 'x'"));

        Assert.Contains("Erreur du script", Assert.Single(result.Steps).Error);
        Assert.True(_files.FileExists(@"C:\NTLike\Temp\Scripts\step.ps1"));
    }

    [Fact]
    public async Task Text_files_are_written_with_their_exact_encoding_and_parents()
    {
        _files.AddFile(@"C:\NTLike\Media\keep.txt", "ancien");

        var result = await Execute(
            new WriteTextFileAction(@"C:\NTLike\Media\sources\$OEM$\$$\Setup\Scripts\SetupComplete.cmd", "@echo off\r\n") { Encoding = TextFileEncoding.Ascii },
            new WriteTextFileAction(@"C:\NTLike\Media\autounattend.xml", "<?xml version=\"1.0\"?>") { Encoding = TextFileEncoding.Utf8Bom },
            new WriteTextFileAction(@"C:\NTLike\Media\keep.txt", "nouveau") { Overwrite = false });

        Assert.True(result.Success);
        Assert.Equal(new MemoryFile("@echo off\r\n", TextFileEncoding.Ascii), _files.Files[@"C:\NTLike\Media\sources\$OEM$\$$\Setup\Scripts\SetupComplete.cmd"]);
        Assert.Equal(TextFileEncoding.Utf8Bom, _files.Files[@"C:\NTLike\Media\autounattend.xml"].Encoding);
        Assert.Equal("ancien", _files.Files[@"C:\NTLike\Media\keep.txt"].Content);
        Assert.True(_files.DirectoryExists(@"C:\NTLike\Media\sources\$OEM$\$$\Setup\Scripts"));
    }

    [Fact]
    public async Task Non_ascii_content_for_an_ascii_file_fails_without_leaking_sensitive_text()
    {
        var plain = await Execute(new WriteTextFileAction(@"C:\NTLike\a.cmd", "echo é") { Encoding = TextFileEncoding.Ascii });
        Assert.Contains("non ASCII", Assert.Single(plain.Steps).Error);

        var sensitive = await Execute(new WriteTextFileAction(@"C:\NTLike\b.txt", "mot-dé-passe") { Encoding = TextFileEncoding.Ascii, Sensitive = true });
        var error = Assert.Single(sensitive.Steps).Error ?? string.Empty;
        Assert.Contains("contenu sensible n'est pas représentable en ASCII", error);
        Assert.DoesNotContain("« é »", error);
        Assert.DoesNotContain("index", error);
    }

    [Fact]
    public async Task Copy_create_and_delete_use_the_file_system()
    {
        _files.AddFile(@"C:\Payload\drivers\net.inf", "x").AddFile(@"C:\Payload\readme.txt", "y").AddDirectory(@"C:\NTLike\Temp\old");

        var result = await Execute(
            new CreateDirectoryAction(@"C:\NTLike\Output"),
            new CopyAction(@"C:\Payload", @"C:\NTLike\Media\Payload"),
            new CopyAction(@"C:\Payload\readme.txt", @"C:\NTLike\Output\docs\readme.txt"),
            new DeletePathAction(@"C:\NTLike\Temp\old"),
            new DeletePathAction(@"C:\NTLike\Temp\missing"));

        Assert.True(result.Success);
        Assert.True(_files.DirectoryExists(@"C:\NTLike\Output"));
        Assert.True(_files.FileExists(@"C:\NTLike\Media\Payload\drivers\net.inf"));
        Assert.True(_files.FileExists(@"C:\NTLike\Output\docs\readme.txt"));
        Assert.False(_files.DirectoryExists(@"C:\NTLike\Temp\old"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task File_copied_to_an_existing_folder_keeps_its_name(bool overwrite)
    {
        _files.AddFile(@"C:\Payload\a.jpg", "neuf").AddFile(@"C:\NTLike\Mount\Web\a.jpg", "ancien");

        var result = await Execute(
            new CopyAction(@"C:\Payload\a.jpg", @"C:\NTLike\Mount\Web") { IntoExistingFolder = true, Overwrite = overwrite },
            new CopyAction(@"C:\Payload\a.jpg", @"C:\NTLike\Mount\Autre") { IntoExistingFolder = true });

        Assert.True(result.Success, result.Error);
        Assert.Equal(overwrite ? "neuf" : "ancien", _files.Files[@"C:\NTLike\Mount\Web\a.jpg"].Content);
        Assert.Equal("neuf", _files.Files[@"C:\NTLike\Mount\Autre"].Content);
    }

    [Fact]
    public async Task Sensitive_copy_is_copied_unchanged_and_flagged_in_the_log()
    {
        using var directory = new TempDirectory("ntlike-log-");
        var logFile = directory.Combine("execution.log");
        _files.AddFile(@"C:\Secrets\unattend.xml", "<Password>Secr3t</Password>").AddFile(@"C:\Payload\readme.txt", "y");
        var plan = Plan(Step(
            "copy",
            new CopyAction(@"C:\Secrets\unattend.xml", @"C:\NTLike\Media\unattend.xml") { Sensitive = true },
            new CopyAction(@"C:\Payload\readme.txt", @"C:\NTLike\Media\readme.txt")));

        var result = await CreateExecutor().ExecuteAsync(plan, new ExecutionOptions { LogFile = logFile }, _observer);

        Assert.True(result.Success);
        Assert.Equal("<Password>Secr3t</Password>", _files.Files[@"C:\NTLike\Media\unattend.xml"].Content);
        var log = await File.ReadAllLinesAsync(logFile);
        Assert.Contains(log, l => l.EndsWith(@"Copié : C:\Secrets\unattend.xml → C:\NTLike\Media\unattend.xml (contenu sensible non journalisé)", StringComparison.Ordinal));
        Assert.Contains(log, l => l.EndsWith(@"Copié : C:\Payload\readme.txt → C:\NTLike\Media\readme.txt", StringComparison.Ordinal));
        Assert.DoesNotContain(log.Concat(_observer.Outputs), l => l.Contains("Secr3t", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Missing_copy_source_and_required_delete_target_fail()
    {
        var copy = await Execute(new CopyAction(@"C:\Absent", @"C:\NTLike\Media\x"));
        Assert.Contains("source introuvable (C:\\Absent)", Assert.Single(copy.Steps).Error);

        var delete = await Execute(new DeletePathAction(@"C:\Absent") { IgnoreMissing = false });
        Assert.Contains("chemin introuvable (C:\\Absent)", Assert.Single(delete.Steps).Error);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_refused_deletion_stops_the_step_unless_it_is_tolerated(bool tolerated)
    {
        _files.AddFile(@"C:\NTLike\Temp\plein\a.txt");

        var result = await Execute(
            new DeletePathAction(@"C:\NTLike\Temp\plein") { Recurse = false, AllowFailure = tolerated },
            new CreateDirectoryAction(@"C:\NTLike\Output"));

        var step = Assert.Single(result.Steps);
        Assert.Equal((tolerated, tolerated ? StepOutcome.SucceededWithWarnings : StepOutcome.Failed), (result.Success, step.Outcome));
        Assert.Equal(tolerated, _files.DirectoryExists(@"C:\NTLike\Output"));
        Assert.Equal(tolerated ? 1 : 0, _observer.Warnings.Count(w => w.StartsWith(@"C:\NTLike\Temp\plein n'a pas pu être supprimé", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task TakeOwnership_runs_takeown_and_icacls_with_the_localized_answer()
    {
        _files.AddDirectory(@"C:\NTLike\Mount\Install\Windows\SystemApps\Edge");
        _files.AddFile(@"C:\NTLike\Mount\Install\Windows\notepad.exe");
        _runner.On("choice", FakeProcessRunner.Exit(255, "[O,N]?"));
        _runner.On("takeown.exe", FakeProcessRunner.Exit(1, error: "ERREUR : accès refusé."));

        var result = await Execute(
            new DeletePathAction(@"C:\NTLike\Mount\Install\Windows\SystemApps\Edge") { TakeOwnership = true },
            new DeletePathAction(@"C:\NTLike\Mount\Install\Windows\notepad.exe") { TakeOwnership = true });

        Assert.Equal(
            [
                @"cmd.exe /d /c ""choice <nul 2>nul""",
                @"takeown.exe /F ""C:\NTLike\Mount\Install\Windows\SystemApps\Edge"" /A /R /D O",
                @"icacls.exe ""C:\NTLike\Mount\Install\Windows\SystemApps\Edge"" /grant *S-1-5-32-544:F /T /C /Q",
                @"takeown.exe /F ""C:\NTLike\Mount\Install\Windows\notepad.exe"" /A",
                @"icacls.exe ""C:\NTLike\Mount\Install\Windows\notepad.exe"" /grant *S-1-5-32-544:F /C /Q",
            ],
            _runner.CommandLines);
        Assert.False(_files.DirectoryExists(@"C:\NTLike\Mount\Install\Windows\SystemApps\Edge"));
        Assert.False(_files.FileExists(@"C:\NTLike\Mount\Install\Windows\notepad.exe"));
        var step = Assert.Single(result.Steps);
        Assert.Equal(StepOutcome.SucceededWithWarnings, step.Outcome);
        Assert.Equal(2, step.Warnings.Count);
    }

    [Fact]
    public async Task Messages_reach_the_observer()
    {
        var result = await Execute(new MessageAction("Information utile"), new MessageAction("Point d'attention") { Level = MessageLevel.Warning });

        Assert.Contains("Information utile", _observer.Outputs);
        Assert.Equal(["Point d'attention"], _observer.Warnings);
        Assert.Equal(StepOutcome.SucceededWithWarnings, Assert.Single(result.Steps).Outcome);
    }

    [Fact]
    public async Task Registry_tokens_are_resolved_from_the_offline_select_key()
    {
        var registry = new InMemoryRegistryEditor();
        registry.Set(@"HKLM\NTLIKE_SYSTEM\Select", "Current", RegistryValueType.DWord, "2");
        registry.Set(@"HKLM\NTLIKE_SYSTEM\ControlSet002\Services\DiagTrack", "Start", RegistryValueType.DWord, "2");
        var action = new ApplyRegistryAction(
        [
            RegistryOperation.SetDword(@"HKLM\NTLIKE_SYSTEM\{ControlSet}\Services\DiagTrack", "Start", 4),
            new RegistryOperation
            {
                Key = @"HKLM\NTLIKE_SYSTEM\{ControlSet}\Services\AbsentService",
                Name = "Start",
                Data = "4",
                OnlyIfKeyExists = true,
            },
            RegistryOperation.SetDword(@"HKLM\NTLIKE_SOFTWARE\Policies\Microsoft\Windows\DataCollection", "AllowTelemetry", 0),
        ]);

        var result = await Execute(registry, action);

        Assert.True(result.Success);
        Assert.Equal(
            [@"HKLM\NTLIKE_SYSTEM\ControlSet002\Services\DiagTrack", @"HKLM\NTLIKE_SOFTWARE\Policies\Microsoft\Windows\DataCollection"],
            registry.Applied.Select(o => o.Key));
        Assert.Equal("4", registry.ReadDword(@"HKLM\NTLIKE_SYSTEM\ControlSet002\Services\DiagTrack", "Start")?.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.False(registry.KeyExists(@"HKLM\NTLIKE_SYSTEM\ControlSet002\Services\AbsentService"));
    }

    [Fact]
    public async Task Registry_defaults_to_control_set_001()
    {
        var registry = new InMemoryRegistryEditor();

        await Execute(registry, new ApplyRegistryAction([RegistryOperation.SetDword(@"HKLM\NTLIKE_SYSTEM\{ControlSet}\Control\Test", "Value", 1)]));

        Assert.Equal(@"HKLM\NTLIKE_SYSTEM\ControlSet001\Control\Test", Assert.Single(registry.Applied).Key);
    }

    [Fact]
    public async Task Registry_without_editor_fails_the_step()
    {
        var result = await Execute(new ApplyRegistryAction([RegistryOperation.SetDword(@"HKLM\NTLIKE_SOFTWARE\X", "Y", 1)]));

        Assert.Contains("aucun éditeur de registre natif", Assert.Single(result.Steps).Error);
    }

    [Fact]
    public async Task Registry_verification_warnings_are_reported()
    {
        var registry = new WarningRegistryEditor();

        var result = await Execute(registry, new ApplyRegistryAction([RegistryOperation.SetDword(@"HKLM\NTLIKE_SOFTWARE\X", "Y", 1)]) { Verify = false });

        Assert.False(registry.LastVerify);
        Assert.Equal(["Valeur relue différente"], Assert.Single(result.Steps).Warnings);
    }

    [Fact]
    public async Task Cbs_packages_are_unhidden_with_one_summary_line()
    {
        var registry = CbsHive();

        var result = await Execute(registry, new UnhidePackagesAction(@"HKLM\NTLIKE_SOFTWARE") { Description = "Démasquer les paquets" });

        Assert.True(result.Success);
        Assert.Empty(result.Warnings);
        Assert.Equal(["Paquets CBS examinés : 2 ; Visibility passée à 1 : 2 ; sous-clés Owners supprimées : 1."], _observer.Outputs);
        Assert.Equal(1u, registry.ReadDword(CbsPackages.PackagesKey(@"HKLM\NTLIKE_SOFTWARE") + @"\Paquet-A~x~amd64~~10.0.1.1", "Visibility"));
        Assert.False(registry.KeyExists(CbsPackages.PackagesKey(@"HKLM\NTLIKE_SOFTWARE") + @"\Paquet-B~x~amd64~~10.0.1.1\Owners"));
        Assert.Empty(_runner.Requests);
    }

    [Fact]
    public async Task Cbs_packages_that_cannot_be_changed_are_summarized_in_one_warning()
    {
        var failures = Enumerable.Range(1, 5).Select(i => $"Paquet-{i} : accès refusé").ToList();
        var registry = new WarningRegistryEditor { Unhide = new CbsUnhideResult(9, 4, 2, failures) };

        var result = await Execute(registry, new UnhidePackagesAction(@"HKLM\NTLIKE_SOFTWARE"));

        Assert.True(result.Success);
        Assert.Equal(
            ["5 paquets CBS non modifiés : Paquet-1 : accès refusé ; Paquet-2 : accès refusé ; Paquet-3 : accès refusé ; … (liste complète dans le journal)."],
            Assert.Single(result.Steps).Warnings);
        Assert.Equal(@"HKLM\NTLIKE_SOFTWARE", registry.LastMountKey);
    }

    [Fact]
    public async Task Unhiding_nothing_fails_the_step()
    {
        var action = new UnhidePackagesAction(@"HKLM\NTLIKE_SOFTWARE");

        var none = await Execute(new WarningRegistryEditor { Unhide = new CbsUnhideResult(0, 0, 0, []) }, action);
        Assert.Contains("aucun paquet CBS trouvé", Assert.Single(none.Steps).Error);

        var refused = await Execute(new WarningRegistryEditor { Unhide = new CbsUnhideResult(1, 0, 0, ["Paquet-1 : accès refusé"]) }, action);
        Assert.Contains("aucun paquet CBS n'a pu être modifié (premier échec : Paquet-1 : accès refusé)", Assert.Single(refused.Steps).Error);

        var unloaded = await Execute(new InMemoryRegistryEditor(), action);
        Assert.Contains("Clé introuvable", Assert.Single(unloaded.Steps).Error);

        var hostRegistry = await Execute(CbsHive(), new UnhidePackagesAction(@"HKLM\SOFTWARE"));
        Assert.Contains("clé de montage « HKLM\\SOFTWARE » refusée", Assert.Single(hostRegistry.Steps).Error);

        var withoutEditor = await Execute(action);
        Assert.Contains("aucun éditeur de registre natif", Assert.Single(withoutEditor.Steps).Error);
    }

    [Fact]
    public async Task Appx_patterns_match_display_or_package_names()
    {
        _dism.Appx.AddRange(
        [
            new AppxPackageInfo { DisplayName = "Microsoft.BingNews", PackageName = "Microsoft.BingNews_4.1.0.0_neutral_~_8wekyb3d8bbwe" },
            new AppxPackageInfo { DisplayName = "Microsoft.WindowsCalculator", PackageName = "Microsoft.WindowsCalculator_11.0.0.0_neutral_~_8wekyb3d8bbwe" },
            new AppxPackageInfo { DisplayName = "Clipchamp.Clipchamp", PackageName = "Clipchamp.Clipchamp_2.2.8.0_neutral_~_yxz26nhyzhsrt" },
        ]);

        var result = await Execute(new RemoveProvisionedAppxAction(Mount, ["microsoft.bing*", " *_yxz26nhyzhsrt ", "Absent.*", ""]));

        Assert.True(result.Success);
        Assert.Equal([$"appx {Mount}"], _dism.Calls);
        Assert.Equal(
            [
                $@"dism.exe /Image:""{Mount}"" /Remove-ProvisionedAppxPackage /PackageName:""Microsoft.BingNews_4.1.0.0_neutral_~_8wekyb3d8bbwe""{Tail}",
                $@"dism.exe /Image:""{Mount}"" /Remove-ProvisionedAppxPackage /PackageName:""Clipchamp.Clipchamp_2.2.8.0_neutral_~_yxz26nhyzhsrt""{Tail}",
            ],
            _runner.CommandLines);
        Assert.Contains(_observer.Outputs, o => o == "Motifs sans correspondance : Absent.*.");
    }

    [Fact]
    public async Task Capabilities_match_identity_or_name_and_skip_absent_ones()
    {
        _dism.Capabilities.AddRange(
        [
            new CapabilityInfo { Name = "App.StepsRecorder~~~~0.0.1.0", State = InstallState.Installed },
            new CapabilityInfo { Name = "Browser.InternetExplorer~~~~0.0.11.0", State = InstallState.NotPresent },
            new CapabilityInfo { Name = "Media.WindowsMediaPlayer~~~~0.0.12.0", State = InstallState.Installed },
        ]);

        await Execute(new RemoveCapabilitiesAction(Mount, ["App.StepsRecorder", "Browser.*", "Media.WindowsMediaPlayer~~~~0.0.12.0"]));

        Assert.Equal(
            [
                $@"dism.exe /Image:""{Mount}"" /Remove-Capability /CapabilityName:""App.StepsRecorder~~~~0.0.1.0""{Tail}",
                $@"dism.exe /Image:""{Mount}"" /Remove-Capability /CapabilityName:""Media.WindowsMediaPlayer~~~~0.0.12.0""{Tail}",
            ],
            _runner.CommandLines);
    }

    [Fact]
    public async Task Features_are_disabled_only_when_enabled_unless_payload_removal()
    {
        _dism.Features.AddRange(
        [
            new FeatureInfo { Name = "WorkFolders-Client", State = FeatureState.Enabled },
            new FeatureInfo { Name = "SMB1Protocol", State = FeatureState.Disabled },
            new FeatureInfo { Name = "SMB1Protocol-Client", State = FeatureState.DisabledWithPayloadRemoved },
        ]);

        await Execute(new DisableFeaturesAction(Mount, ["WorkFolders-Client", "SMB1*"]));
        Assert.Equal([$@"dism.exe /Image:""{Mount}"" /Disable-Feature /FeatureName:""WorkFolders-Client""{Tail}"], _runner.CommandLines);

        _runner.Requests.Clear();
        await Execute(new DisableFeaturesAction(Mount, ["SMB1*"]) { RemovePayload = true });
        Assert.Equal([$@"dism.exe /Image:""{Mount}"" /Disable-Feature /FeatureName:""SMB1Protocol"" /Remove{Tail}"], _runner.CommandLines);
    }

    [Fact]
    public async Task Packages_match_identity()
    {
        _dism.Packages.AddRange(
        [
            new PackageInfo { Identity = "Microsoft-Windows-InternetExplorer-Optional-Package~31bf3856ad364e35~amd64~~10.0.26100.1", State = InstallState.Installed },
            new PackageInfo { Identity = "Microsoft-Windows-InternetExplorer-Optional-Package~31bf3856ad364e35~amd64~fr-FR~10.0.26100.1", State = InstallState.Superseded },
            new PackageInfo { Identity = "Microsoft-Windows-InternetExplorer-Old~31bf3856ad364e35~amd64~~10.0.1", State = InstallState.Removed },
        ]);

        await Execute(new RemovePackagesAction(Mount, ["Microsoft-Windows-InternetExplorer-*"]));

        Assert.Equal(2, _runner.Requests.Count);
        Assert.All(_runner.CommandLines, c => Assert.Contains("/Remove-Package /PackageName:\"Microsoft-Windows-InternetExplorer-Optional-Package", c));
    }

    [Fact]
    public async Task Drivers_match_published_or_original_names_and_skip_inbox()
    {
        _dism.Drivers.AddRange(
        [
            new DriverInfo { PublishedName = "oem3.inf", OriginalFileName = @"C:\Windows\System32\DriverStore\FileRepository\prnms009.inf_amd64_x\prnms009.inf" },
            new DriverInfo { PublishedName = "oem7.inf", OriginalFileName = "e1d68x64.inf" },
            new DriverInfo { PublishedName = "netrtl.inf", OriginalFileName = "netrtl.inf", Inbox = true },
        ]);

        await Execute(new RemoveDriversAction(Mount, ["prnms*.inf", "OEM7.INF", "netrtl.inf"]));

        Assert.Equal(
            [
                $@"dism.exe /Image:""{Mount}"" /Remove-Driver /Driver:""oem3.inf""{Tail}",
                $@"dism.exe /Image:""{Mount}"" /Remove-Driver /Driver:""oem7.inf""{Tail}",
            ],
            _runner.CommandLines);
        Assert.Equal([$"drivers {Mount}"], _dism.Calls);
    }

    [Fact]
    public async Task Removed_drivers_are_reported_one_by_one_with_their_image()
    {
        _dism.Drivers.AddRange([new DriverInfo { PublishedName = "oem3.inf", OriginalFileName = "prnms009.inf" }, new DriverInfo { PublishedName = "oem7.inf", OriginalFileName = "e1d68x64.inf" }]);

        var planned = new PlanStep { Id = "step", Title = "Étape", TargetLabel = "install.wim (6)", Actions = [new RemoveDriversAction(Mount, ["prnms*.inf", "oem7.inf", "absent.inf"])] };

        var step = Assert.Single((await CreateExecutor(null).ExecuteAsync(Plan(planned), new ExecutionOptions(), _observer)).Steps);

        Assert.Equal([ReportStatus.Removed, ReportStatus.Removed, ReportStatus.NotFound], step.Report.Select(e => e.Status).Order());
        Assert.All(step.Report, e => Assert.Equal((ReportSections.Drivers, "install.wim (6)"), (e.Section, e.Image)));
        Assert.Contains(step.Report, e => $"{e.Name} {e.Detail}".Contains("prnms009.inf", StringComparison.Ordinal));
    }

    [Fact]
    public async Task No_match_is_a_warning_and_runs_nothing()
    {
        _dism.Appx.Add(new AppxPackageInfo { DisplayName = "Microsoft.WindowsCalculator", PackageName = "Microsoft.WindowsCalculator_1_neutral_~_x" });

        var result = await Execute(new RemoveProvisionedAppxAction(Mount, ["*Xbox*"]));

        Assert.Empty(_runner.Requests);
        var step = Assert.Single(result.Steps);
        Assert.Equal(StepOutcome.SucceededWithWarnings, step.Outcome);
        Assert.Contains("Aucun élément ne correspond aux motifs « *Xbox* »", Assert.Single(step.Warnings));
    }

    [Fact]
    public async Task Protected_items_are_kept_and_named()
    {
        _dism.Appx.Add(new AppxPackageInfo { DisplayName = "Microsoft.WindowsStore", PackageName = "Microsoft.WindowsStore_1_neutral_~_x" });
        var action = new RemoveProvisionedAppxAction(Mount, ["*Store*", "!Microsoft.WindowsStore_*"]) { Protected = [new("le Store", "Microsoft.WindowsStore_*")] };

        var result = await Execute(action);

        Assert.Empty(_runner.Requests);
        Assert.Empty(Assert.Single(result.Steps).Warnings);
        Assert.Contains("Conservé pour le Store : Microsoft.WindowsStore.", _observer.Outputs);
    }

    [Fact]
    public async Task Second_pass_names_what_came_back_and_never_warns()
    {
        var action = new RemoveProvisionedAppxAction(Mount, ["*Xbox*", "Absent"]) { Returned = true };

        var nothing = await Execute(action);
        _dism.Appx.Add(new AppxPackageInfo { DisplayName = "Microsoft.XboxApp", PackageName = "Microsoft.XboxApp_1_neutral_~_x" });
        var found = await Execute(action);

        Assert.Empty(nothing.Steps.Concat(found.Steps).SelectMany(s => s.Warnings));
        Assert.Contains("Rien n'est revenu parmi les applications provisionnées.", _observer.Outputs);
        Assert.Contains("Revenus ou restés après les ajouts, retirés : Microsoft.XboxApp.", _observer.Outputs);
        Assert.Equal("Revenu ou resté après les ajouts", Assert.Single(found.Steps[0].Report).Detail);
        Assert.DoesNotContain(_observer.Outputs, o => o.StartsWith("Motifs sans", StringComparison.Ordinal));
        Assert.Single(_runner.Requests);
    }

    [Fact]
    public async Task Item_errors_continue_or_stop_according_to_the_action()
    {
        _dism.Capabilities.AddRange(
        [
            new CapabilityInfo { Name = "A~~~~1", State = InstallState.Installed },
            new CapabilityInfo { Name = "B~~~~1", State = InstallState.Installed },
        ]);
        _runner.On("A~~~~1", FakeProcessRunner.Exit(unchecked((int)0x800F0825), "Error: 5"));

        var tolerant = await Execute(new RemoveCapabilitiesAction(Mount, ["*"]));
        Assert.Equal(2, _runner.Requests.Count);
        Assert.Equal(StepOutcome.SucceededWithWarnings, Assert.Single(tolerant.Steps).Outcome);

        _runner.Requests.Clear();
        var strict = await Execute(new RemoveCapabilitiesAction(Mount, ["*"]) { ContinueOnItemError = false });
        Assert.Single(_runner.Requests);
        Assert.Contains("0x800F0825", Assert.Single(strict.Steps).Error);
    }

    /// <summary>Retirer une version d'un paquet peut retirer l'autre : dism.exe ne la trouve plus.</summary>
    [Theory]
    [InlineData(null, true, true)]
    [InlineData(InstallState.UninstallPending, true, true)]
    [InlineData(InstallState.Installed, true, false)]
    [InlineData(null, false, false)]
    public async Task Package_removed_with_another_one_is_not_a_failure(InstallState? after, bool firstIsRemoved, bool expected)
    {
        const string old = "Wallpaper~31bf3856ad364e35~amd64~~10.0.26100.1742";
        const string current = "Wallpaper~31bf3856ad364e35~amd64~~10.0.26100.6584";
        _dism.Packages.AddRange([new PackageInfo { Identity = old, State = InstallState.Staged }, new PackageInfo { Identity = current, State = InstallState.Installed }]);
        _runner.OnAsync(r => r.Arguments.Contains(old, StringComparison.Ordinal), (_, _, _) =>
        {
            _dism.Packages.Clear();
            if (after is { } state)
            {
                _dism.Packages.Add(new PackageInfo { Identity = current, State = state });
            }

            return Task.FromResult(firstIsRemoved ? FakeProcessRunner.Ok() : FakeProcessRunner.Exit(5));
        });
        _runner.On(current, FakeProcessRunner.Exit(unchecked((int)0x800F0805), "Error: 0x800f0805\nThe specified package is not valid Windows package."));

        var step = Assert.Single((await Execute(new RemovePackagesAction(Mount, ["Wallpaper~*"]))).Steps);

        Assert.Equal(expected ? StepOutcome.Succeeded : StepOutcome.SucceededWithWarnings, step.Outcome);
        Assert.Equal(expected, _observer.Outputs.Contains($"Déjà retiré avec un autre paquet : {current}."));
        Assert.Equal(expected, _observer.Outputs.Contains("2 éléments retirés."));
    }

    [Fact]
    public async Task Listing_failure_fails_the_step_with_the_dism_explanation()
    {
        _dism.Failure = new DismException("dism.exe a échoué", 2, "0x80070002", string.Empty, "Le fichier spécifié est introuvable.");

        var result = await Execute(new RemoveDriversAction(Mount, ["*"]));

        var error = Assert.Single(result.Steps).Error;
        Assert.Contains("Impossible de lister les pilotes de l'image", error);
        Assert.Contains("Le fichier spécifié est introuvable.", error);
    }

    [Fact]
    public async Task Listing_refused_by_a_windows_without_these_items_is_a_warning()
    {
        _dism.Failure = new DismException("dism.exe a échoué", 50, "0x80070032", string.Empty, "Demande non prise en charge.");

        var step = Assert.Single((await Execute(new RemoveProvisionedAppxAction(Mount, ["*Xbox*"]) { MayBeUnsupported = true })).Steps);

        Assert.Equal(StepOutcome.SucceededWithWarnings, step.Outcome);
        Assert.Contains(step.Warnings, w => w.Contains("Demande non prise en charge.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Dynamic_removal_uses_the_configured_dism_path()
    {
        _dism.Features.Add(new FeatureInfo { Name = "Printing-XPSServices-Features", State = FeatureState.Enabled });
        var tools = new TestTools { DismPath = @"C:\ADK\DISM\dism.exe" };

        await CreateExecutor(tools: tools).ExecuteAsync(Plan(Step("s", new DisableFeaturesAction(Mount, ["Printing-XPS*"]))));

        Assert.StartsWith(@"C:\ADK\DISM\dism.exe /Image:", Assert.Single(_runner.CommandLines));
    }

    private static InMemoryRegistryEditor CbsHive()
    {
        var registry = new InMemoryRegistryEditor();
        var packages = CbsPackages.PackagesKey(@"HKLM\NTLIKE_SOFTWARE");
        registry.Set(packages + @"\Paquet-A~x~amd64~~10.0.1.1", "Visibility", RegistryValueType.DWord, "2");
        registry.Set(packages + @"\Paquet-B~x~amd64~~10.0.1.1", "CurrentState", RegistryValueType.DWord, "112");
        registry.Set(packages + @"\Paquet-B~x~amd64~~10.0.1.1\Owners", "Autre", RegistryValueType.DWord, "1");
        return registry;
    }

    private sealed class WarningRegistryEditor : IRegistryEditor
    {
        public CbsUnhideResult? Unhide { get; init; }

        public string? LastMountKey { get; private set; }

        public CbsUnhideResult UnhidePackages(string softwareMountKey, CancellationToken cancellationToken = default)
        {
            LastMountKey = softwareMountKey;
            return Unhide ?? throw new NotSupportedException();
        }

        public bool LastVerify { get; private set; } = true;

        public bool IsAvailable => true;

        public bool KeyExists(string key) => true;

        public uint? ReadDword(string key, string name) => null;

        public string? ReadString(string key, string name) => null;

        public IReadOnlyList<string> Apply(IReadOnlyList<RegistryOperation> operations, bool verify)
        {
            LastVerify = verify;
            return ["Valeur relue différente"];
        }
    }
}

/// <summary>Outils configurables pour les tests.</summary>
public sealed class TestTools : IToolLocator
{
    public string DismPath { get; init; } = "dism.exe";

    public string RegPath { get; init; } = "reg.exe";

    public string PowerShellPath { get; init; } = "powershell.exe";

    public string IcaclsPath { get; init; } = "icacls.exe";

    public string? OscdimgPath { get; init; }

    public string? WinPEAddonPath { get; init; }
}

internal static class PlanExecutorTestsHelpers
{
    /// <summary>Conserve une copie des scripts écrits avant leur suppression.</summary>
    public static void KeepWrittenScripts(FakeProcessRunner runner, InMemoryFileSystem files, out Dictionary<string, MemoryFile> scripts)
    {
        var copies = new Dictionary<string, MemoryFile>(StringComparer.OrdinalIgnoreCase);
        scripts = copies;
        runner.OnAsync(r => r.Arguments.Contains("-File", StringComparison.Ordinal), (request, _, _) =>
        {
            var path = request.Arguments[(request.Arguments.IndexOf('"', StringComparison.Ordinal) + 1)..^1];
            copies[path] = files.Files[path];
            return Task.FromResult(FakeProcessRunner.Ok());
        });
    }
}
