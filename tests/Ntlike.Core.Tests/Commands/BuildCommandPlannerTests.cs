using Ntlike.Core.Commands;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Tests.Media;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Commands;

public class BuildCommandPlannerTests
{
    private const string Mount = @"C:\NTLike\Mount\Install";

    private static Preset With(params BuildCommandItem[] commands) => new() { Name = "Test", Commands = [.. commands] };

    [Fact]
    public void Inline_powershell_is_written_then_run_with_the_build_variables()
    {
        var preset = With(new BuildCommandItem { Name = "Réglage maison", Content = "Copy-Item 'é' '{mount}\\{index}'\nexit 5", SuccessExitCodes = [0, 5], TimeoutMinutes = 2 });
        var context = TestContexts.Create(preset, info: TestContexts.Windows11Pro(index: 6), index: 6);

        var step = Assert.Single(BuildCommandPlanner.At(context, BuildStage.BeforeUnmount));

        PlanAssert.WellFormed([step], context.Issues);
        Assert.Equal("Réglage maison", step.Title);
        Assert.Equal(PlanPhase.Commands, step.Phase);
        var file = Assert.IsType<WriteTextFileAction>(step.Actions[0]);
        Assert.Equal(TextFileEncoding.Utf8Bom, file.Encoding);
        Assert.Equal($"Copy-Item 'é' '{Mount}\\6'\r\nexit 5", file.Content);
        var run = Assert.IsType<PowerShellAction>(step.Actions[1]);
        ScriptChecks.AssertPowerShell51(run.Script);
        Assert.Equal(120, run.TimeoutSeconds);
        Assert.False(run.AllowFailure);
        Assert.Contains($"$NtlArguments = '-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{file.Path}\"'", run.Script);
        Assert.Contains("$NtlSuccessCodes = @(0, 5)", run.Script);
        Assert.Contains($"Name = 'NTLIKE_MOUNT'; Value = '{Mount}'", run.Script);
        Assert.Contains("Name = 'NTLIKE_EDITION_ID'; Value = 'Professional'", run.Script);
        Assert.Contains("Name = 'NTLIKE_INDEX'; Value = '6'", run.Script);
        Assert.Equal(file.Path, Assert.IsType<DeletePathAction>(Assert.Single(step.Finally)).Path);
        Assert.Empty(context.Issues);
    }

    [Fact]
    public void Inline_cmd_is_crlf_and_announces_utf8_only_when_needed()
    {
        var preset = With(
            new BuildCommandItem { Kind = BuildCommandKind.Cmd, Content = "echo a\necho %NTLIKE_STAGE%", Stage = BuildStage.AfterBuild, ContinueOnError = true },
            new BuildCommandItem { Kind = BuildCommandKind.Cmd, Content = "echo é", Stage = BuildStage.AfterBuild });
        var context = TestContexts.Create(preset, kind: null);

        var steps = BuildCommandPlanner.At(context, BuildStage.AfterBuild).ToList();

        PlanAssert.WellFormed(steps, context.Issues);
        Assert.Equal(["Commande 1", "Commande 2"], steps.Select(s => s.Title));
        var ascii = (WriteTextFileAction)steps[0].Actions[0];
        Assert.Equal((TextFileEncoding.Ascii, "echo a\r\necho %NTLIKE_STAGE%"), (ascii.Encoding, ascii.Content));
        Assert.Equal((TextFileEncoding.Utf8, "@chcp 65001 >nul\r\necho é"), (((WriteTextFileAction)steps[1].Actions[0]).Encoding, ((WriteTextFileAction)steps[1].Actions[0]).Content));
        var run = (PowerShellAction)steps[0].Actions[1];
        Assert.True(run.AllowFailure);
        Assert.Contains($"$NtlArguments = '/d /s /c \"\"{ascii.Path}\"\"'", run.Script);
        Assert.DoesNotContain("NTLIKE_MOUNT", run.Script);
    }

    [Fact]
    public void A_prepared_command_is_the_one_of_the_plan()
    {
        var item = new BuildCommandItem { Name = "A", Kind = BuildCommandKind.Cmd, Content = "echo {index}", Arguments = "{output}", SuccessExitCodes = [0, 7], TimeoutMinutes = 1 };
        var context = TestContexts.Create(With(new BuildCommandItem { Name = "Autre", Content = "1" }, item));

        var prepared = BuildCommandPlanner.Prepare(context, item)!;
        var step = BuildCommandPlanner.At(context, BuildStage.BeforeUnmount).Last();

        var file = Assert.IsType<WriteTextFileAction>(step.Actions[0]);
        Assert.Equal((file.Path, file.Content, file.Encoding), (prepared.Script!.Path, prepared.Script.Content, prepared.Script.Encoding));
        var call = Assert.Single(prepared.Calls);
        Assert.Equal(("cmd.exe", 60), (call.Program, prepared.TimeoutSeconds));
        Assert.Contains($"$NtlArguments = '{call.Arguments}'", ((PowerShellAction)step.Actions[1]).Script);
        Assert.Equal([0, 7], call.SuccessExitCodes);
        Assert.Equal(BuildCommandPlanner.Variables(context, item.Stage), prepared.Variables);

        Assert.Null(BuildCommandPlanner.Prepare(context, new BuildCommandItem { Name = "Vide" }));
        Assert.Contains(context.Issues, i => i.Code == CommandIssues.Empty);
    }

    [Fact]
    public void Every_listed_token_is_replaced()
    {
        foreach (var stage in Enum.GetValues<BuildStage>())
        {
            var mounted = stage is not (BuildStage.BeforeBuild or BuildStage.SourceReady or BuildStage.MediaReady or BuildStage.AfterBuild);
            var context = mounted ? TestContexts.Create(info: TestContexts.Windows11Pro()) : TestContexts.Create(kind: null);
            var tokens = BuildCommandPlanner.Tokens(stage);
            var prepared = BuildCommandPlanner.Prepare(context, new BuildCommandItem { Stage = stage, Content = string.Join('\n', tokens) })!;

            Assert.DoesNotContain("{", prepared.Script!.Content);
            Assert.Equal(mounted, tokens.Contains("{mount}"));
        }
    }

    /// <summary>La build de boot.wim n'est connue qu'une fois l'image montée : les commandes la lisent à ce moment.</summary>
    [Fact]
    public void An_unknown_build_is_read_from_the_mounted_image()
    {
        var context = TestContexts.Create(
            With(
                new BuildCommandItem { Name = "Script", Stage = BuildStage.WinPEMounted, Content = "if ({build} -ge 26100) { 'é' }" },
                new BuildCommandItem { Name = "DISM", Stage = BuildStage.WinPEMounted, Kind = BuildCommandKind.Dism, Content = "/Add-Package /PackagePath:D:\\{build}\\a.cab\n/Get-Packages" }),
            kind: ImageTargetKind.BootWinPE,
            build: null);

        var steps = BuildCommandPlanner.At(context, BuildStage.WinPEMounted).ToList();

        PlanAssert.WellFormed(steps, context.Issues);
        var file = steps[0].Actions.OfType<WriteTextFileAction>().Single();
        Assert.Contains("{build}", file.Content);
        var script = steps[0].Actions.OfType<PowerShellAction>().Single().Script;
        Assert.Contains($"$NtlImage = '{context.Target!.MountDirectory}'", script);
        Assert.Contains($"$NtlScript = '{file.Path}'", script);
        Assert.Contains(@"{build}\a.cab", Assert.IsType<PowerShellAction>(steps[1].Actions[0]).Script);
        Assert.IsType<RunProcessAction>(steps[1].Actions[1]);
    }

    [UnixPowerShellFact]
    public void The_launcher_writes_the_build_of_the_image()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var directory = Directory.CreateTempSubdirectory("ntlike-cmd-");
        try
        {
            var dism = Path.Combine(directory.FullName, "dism");
            File.WriteAllText(dism, "#!/bin/sh\necho 'Version: 10.0.26200.1'\necho 'Image Version: 10.0.26100.6584'\necho \"$2\" > \"$0.vu\"\n");
            File.SetUnixFileMode(dism, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            var output = Path.Combine(directory.FullName, "sortie.txt");
            var command = Path.Combine(directory.FullName, "commande.sh");
            File.WriteAllText(command, $"echo \"$NTLIKE_BUILD|{{Build}}|é|$1\" > '{output}'\n");

            var run = PwshRunner.Run(Ntlike.Core.Files.ImageScripts.Build(
                BuildCommandPlanner.RunTemplate,
                ("NtlName", "essai"),
                ("NtlVariables", Array.Empty<Ntlike.Core.Media.PsObject>()),
                ("NtlSystemHive", null),
                ("NtlImage", "/image montée"),
                ("NtlDism", dism),
                ("NtlScript", command),
                ("NtlProgram", "/bin/sh"),
                ("NtlArguments", $"\"{command}\" x{{build}}"),
                ("NtlWorkingDirectory", null),
                ("NtlSuccessCodes", new[] { 0 })));

            Assert.True(run.Succeeded, run.Output);
            Assert.Equal("26100|26100|é|x26100", File.ReadAllText(output).Trim());
            Assert.Equal("/Image:/image montée", File.ReadAllText(dism + ".vu").Trim());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void Existing_programs_run_with_their_arguments()
    {
        var preset = With(
            new BuildCommandItem { Name = "Outil", Kind = BuildCommandKind.Cmd, Path = @"D:\Outils\mon outil.exe", Arguments = "/image \"{mount}\"" },
            new BuildCommandItem { Name = "PATH", Kind = BuildCommandKind.Cmd, Path = "robocopy.exe", Arguments = "a b" });
        var context = TestContexts.Create(preset, inputs: new InMemoryPlanInputs().AddBytes(@"D:\Outils\mon outil.exe", [1]));

        var steps = BuildCommandPlanner.At(context, BuildStage.BeforeUnmount).ToList();

        Assert.Equal(2, steps.Count);
        var first = Assert.IsType<PowerShellAction>(Assert.Single(steps[0].Actions)).Script;
        Assert.Contains($"$NtlArguments = '/d /s /c \"\"D:\\Outils\\mon outil.exe\" /image \"{Mount}\"\"'", first);
        Assert.Contains(@"$NtlWorkingDirectory = 'D:\Outils'", first);
        Assert.Contains("$NtlArguments = '/d /s /c \"\"robocopy.exe\" a b\"'", ((PowerShellAction)steps[1].Actions[0]).Script);
        Assert.Empty(context.Issues);
    }

    [Fact]
    public void Dism_lines_target_the_mounted_image_unless_they_name_another_one()
    {
        const string Content = """
            # commentaire
            /Get-Packages
            dism.exe /Add-Package /PackagePath:"D:\a b.cab"

            /Image:"D:\Autre" /Get-Drivers
            /Export-Image /SourceImageFile:"{media}\sources\install.wim" /SourceIndex:1 /DestinationImageFile:D:\x.wim
            /Online /Get-Features
            """;
        var context = TestContexts.Create(With(new BuildCommandItem { Name = "DISM", Kind = BuildCommandKind.Dism, Content = Content, SuccessExitCodes = [0, 50] }));

        var step = Assert.Single(BuildCommandPlanner.At(context, BuildStage.BeforeUnmount));

        PlanAssert.WellFormed([step], context.Issues);
        var runs = step.Actions.Cast<RunProcessAction>().ToList();
        Assert.Equal(5, runs.Count);
        Assert.StartsWith($"/Image:\"{Mount}\" /Get-Packages /English", runs[0].Arguments);
        Assert.StartsWith($"/Image:\"{Mount}\" /Add-Package /PackagePath:\"D:\\a b.cab\" /English", runs[1].Arguments);
        Assert.StartsWith("/Image:\"D:\\Autre\" /Get-Drivers", runs[2].Arguments);
        Assert.StartsWith("/Export-Image /SourceImageFile:\"C:\\NTLike\\Media\\sources\\install.wim\"", runs[3].Arguments);
        Assert.StartsWith("/Online /Get-Features", runs[4].Arguments);
        Assert.Equal([0, 3010, 50], runs[0].SuccessExitCodes);
        Assert.All(runs, r => Assert.Equal(ProcessOutputKind.Dism, r.OutputKind));
    }

    [Fact]
    public void Problems_are_reported_once_and_the_command_is_not_planned()
    {
        var preset = With(
            new BuildCommandItem { Name = "Vide", Stage = BuildStage.AfterBuild },
            new BuildCommandItem { Name = "Montage", Stage = BuildStage.AfterBuild, Content = "dir {mount}" },
            new BuildCommandItem { Name = "Absent", Stage = BuildStage.AfterBuild, Path = @"D:\absent.ps1" },
            new BuildCommandItem { Name = "Absent du dossier du preset", Stage = BuildStage.AfterBuild, Path = "absent.ps1" },
            new BuildCommandItem { Name = "Créé pendant la construction", Stage = BuildStage.AfterBuild, Path = @"{temp}\a.ps1" },
            new BuildCommandItem { Name = "Désactivée", Stage = BuildStage.AfterBuild, Enabled = false });
        var request = TestContexts.IsoRequest(1);
        request.PresetDirectory = @"D:\Presets";
        var context = TestContexts.Create(preset, request, kind: null, inputs: new InMemoryPlanInputs());

        Assert.Equal("Créé pendant la construction", Assert.Single(BuildCommandPlanner.At(context, BuildStage.AfterBuild)).Title);
        Assert.Single(BuildCommandPlanner.At(context, BuildStage.AfterBuild));

        Assert.Equal(
            [(CommandIssues.Empty, "commands[0]"), (CommandIssues.NoMountedImage, "commands[1]"), (CommandIssues.ScriptMissing, "commands[2]"), (CommandIssues.ScriptMissing, "commands[3]")],
            context.Issues.Select(i => (i.Code, i.Path!)));
        Assert.All(context.Issues, i => Assert.Equal(IssueSeverity.Error, i.Severity));
    }

    [Fact]
    public void Commands_of_boot_images_warn_when_the_source_has_none()
    {
        var context = TestContexts.Create(With(new BuildCommandItem { Stage = BuildStage.WinPEMounted, Content = "x" }), TestContexts.WimRequest(), kind: null);

        Assert.Empty(BuildCommandPlanner.At(context, BuildStage.BeforeBuild));

        var issue = Assert.Single(context.Issues);
        Assert.Equal((IssueSeverity.Warning, CommandIssues.StageNotReached, "commands[0].stage"), (issue.Severity, issue.Code, issue.Path));
    }

    [Fact]
    public void Registry_commands_run_inside_loaded_hives_even_without_registry_changes()
    {
        var context = TestContexts.Create(With(new BuildCommandItem { Name = "Clés", Stage = BuildStage.RegistryLoaded, Content = "reg.exe add \"$env:NTLIKE_HIVE_SOFTWARE\\X\"" }));

        var step = Assert.Single(RegistryPlanner.ApplyRegistry(context));

        PlanAssert.WellFormed([step], context.Issues);
        Assert.Equal("Registre hors ligne : commandes libres", step.Title);
        Assert.Equal(
            ["SOFTWARE", "SYSTEM", "DEFAULT", "DEFAULTUSER"],
            step.Finally.OfType<RunProcessAction>().Select(r => r.Arguments.Split('"')[1][@"HKLM\NTLIKE_".Length..]).OrderBy(n => Array.IndexOf(["SOFTWARE", "SYSTEM", "DEFAULT", "DEFAULTUSER"], n)));
        var script = Assert.Single(step.Actions.OfType<PowerShellAction>()).Script;
        Assert.Contains(@"Name = 'NTLIKE_HIVE_DEFAULTUSER'; Value = 'HKLM\NTLIKE_DEFAULTUSER'", script);
        Assert.Contains(@"$NtlSystemHive = 'HKLM\NTLIKE_SYSTEM'", script);
        Assert.Empty(BuildCommandPlanner.At(context, BuildStage.RegistryLoaded));
    }

    [UnixPowerShellFact]
    public void The_launcher_passes_variables_and_arguments_and_checks_the_exit_code()
    {
        var directory = Directory.CreateTempSubdirectory("ntlike-cmd-");
        try
        {
            var output = Path.Combine(directory.FullName, "sortie.txt");
            var command = Path.Combine(directory.FullName, "commande.sh");
            File.WriteAllText(command, $"echo \"$NTLIKE_STAGE|$1|$2\" > '{output}'\nexit 5\n");
            string Script(params int[] codes) => Ntlike.Core.Files.ImageScripts.Build(
                BuildCommandPlanner.RunTemplate,
                ("NtlName", "essai"),
                ("NtlVariables", new[] { new Ntlike.Core.Media.PsObject(("Name", "NTLIKE_STAGE"), ("Value", "AfterBuild")) }),
                ("NtlSystemHive", null),
                ("NtlImage", null),
                ("NtlDism", null),
                ("NtlScript", null),
                ("NtlProgram", "/bin/sh"),
                ("NtlArguments", $"\"{command}\" \"a b\" c"),
                ("NtlWorkingDirectory", directory.FullName),
                ("NtlSuccessCodes", codes));

            var accepted = PwshRunner.Run(Script(0, 5));
            Assert.True(accepted.Succeeded, accepted.Output);
            Assert.Equal("AfterBuild|a b|c", File.ReadAllText(output).Trim());

            var refused = PwshRunner.Run(Script(0));
            Assert.False(refused.Succeeded);
            Assert.Contains("Code de sortie 5", refused.Output);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
