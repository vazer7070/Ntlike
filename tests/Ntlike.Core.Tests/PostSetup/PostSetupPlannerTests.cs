using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup;
using Ntlike.Core.PostSetup.Embedding;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Registry;
using Ntlike.Core.Tests.Deployment;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Validation;
using static Ntlike.Core.Tests.PostSetup.PostSetupTestHelpers;

namespace Ntlike.Core.Tests.PostSetup;

public class PostSetupPlannerTests
{
    private const string SoftwareRoot = Mount + @"\Windows\Setup\NTLike\Software";

    private const string ActiveSetupKey = @"HKLM\NTLIKE_SOFTWARE\Microsoft\Active Setup\Installed Components\{BDEBA491-91E6-530B-8A90-A8B08F6AD354}";

    private const string RunOnceKey = @"HKLM\NTLIKE_SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce";

    [Fact]
    public void Apply_EmptyPreset_ProducesNothing()
    {
        var context = Context(NewPreset());

        Assert.Empty(Apply(context));
        Assert.Empty(context.Issues);
        Assert.Empty(context.Contributions.FirstLogonCommands);
    }

    [Fact]
    public void Apply_CleanupDisabledWithAnswerFile_ProducesNothing()
    {
        var context = Context(NewPreset(p =>
        {
            p.Unattend.Enabled = true;
            p.PostSetup.CleanupAnswerFiles = false;
        }));

        Assert.Empty(Apply(context));
        Assert.Empty(context.Issues);
    }

    [Fact]
    public void Apply_AnswerFileOnly_SchedulesItsCleanup()
    {
        var context = Context(NewPreset(p => p.Unattend.Enabled = true));

        var steps = Apply(context);

        Assert.Equal(["postsetup.scripts", "postsetup.setupcomplete", "postsetup.launch"], steps.Select(s => s.Id.Split(':')[1]));
        Assert.Contains("$null = Remove-NtlikeAnswerFiles", steps.WrittenFile(Scripts + @"\PostSetup.ps1").Content);
        Assert.Contains("Remove-NtlikeAnswerFiles", steps.WrittenFile(Scripts + @"\Deferred.ps1").Content);
        Assert.DoesNotContain(context.Issues, i => i.Severity == IssueSeverity.Error);
    }

    [Theory]
    [InlineData(ImageTargetKind.BootWinPE)]
    [InlineData(ImageTargetKind.BootSetup)]
    [InlineData(ImageTargetKind.WinRE)]
    public void Apply_NonInstallTarget_ProducesNothing(ImageTargetKind kind)
    {
        var context = TestContexts.Create(NewPreset(p => p.PostSetup.Software.Add(Exe("7-Zip"))), kind: kind);

        Assert.Empty(PostSetupPlanner.Apply(context));
        Assert.Empty(context.Issues);
    }

    [Fact]
    public void Apply_WithoutTarget_ProducesNothing()
    {
        var context = TestContexts.Create(NewPreset(p => p.PostSetup.Software.Add(Exe("7-Zip"))), kind: null);

        Assert.Empty(PostSetupPlanner.Apply(context));
        Assert.Empty(context.Issues);
    }

    [Fact]
    public void Apply_LocalInstaller_IsCopiedIntoItsOwnFolder()
    {
        var context = Context(NewPreset(p => p.PostSetup.Software.Add(Exe("7-Zip", @"D:\Installers\7z2409-x64.exe"))));

        var copy = Apply(context).First();

        Assert.StartsWith("install#1:postsetup.copy:", copy.Id, StringComparison.Ordinal);
        Assert.Equal("Post-installation : copier « 7-Zip »", copy.Title);
        Assert.Equal(PlanPhase.PostSetup, copy.Phase);
        Assert.Equal(FailurePolicy.Continue, copy.OnFailure);
        Assert.False(copy.IsLongRunning);
        Assert.Collection(
            copy.Actions,
            a => Assert.Equal(SoftwareRoot + @"\01-7-zip", Assert.IsType<DeletePathAction>(a).Path),
            a => Assert.Equal(SoftwareRoot + @"\01-7-zip", Assert.IsType<CreateDirectoryAction>(a).Path),
            a =>
            {
                var action = Assert.IsType<CopyAction>(a);
                Assert.Equal(@"D:\Installers\7z2409-x64.exe", action.Source);
                Assert.Equal(SoftwareRoot + @"\01-7-zip\7z2409-x64.exe", action.Destination);
                Assert.False(action.Recurse);
            });
    }

    [Fact]
    public void Apply_CopyWholeFolder_CopiesTheInstallerFolder()
    {
        var item = Exe("Suite bureautique", @"D:\Installers\Office\setup.exe");
        item.CopyWholeFolder = true;
        item.ContinueOnError = false;
        var context = Context(NewPreset(p => p.PostSetup.Software.Add(item)));

        var copy = Apply(context).First();

        Assert.Equal(FailurePolicy.Abort, copy.OnFailure);
        Assert.True(copy.IsLongRunning);
        Assert.Equal(SoftwareRoot, Assert.IsType<CreateDirectoryAction>(copy.Actions[1]).Path);
        var action = Assert.IsType<CopyAction>(copy.Actions[2]);
        Assert.Equal(@"D:\Installers\Office", action.Source);
        Assert.Equal(SoftwareRoot + @"\01-suite-bureautique", action.Destination);
        Assert.True(action.Recurse);
        Assert.Contains("File = 'setup.exe'", PostSetupPlanner.Preview(context).FileContent("PostSetup.ps1"));
    }

    [Fact]
    public void Apply_ProducesStepsInOrderWithScopedIds()
    {
        var context = Context(FullPreset());
        AddHooks(context);

        var steps = Apply(context);

        PlanAssert.WellFormed(steps, context.Issues);
        Assert.Equal(
            ["postsetup.copy", "postsetup.scripts", "postsetup.secrets", "postsetup.setupcomplete", "postsetup.launch", "postsetup.registry"],
            steps.Select(s => s.Id.Split(':')[1]));
        Assert.All(steps, s =>
        {
            Assert.StartsWith("install#1:", s.Id, StringComparison.Ordinal);
            Assert.Equal(PlanPhase.PostSetup, s.Phase);
            Assert.Equal(context.RequireTarget().Label, s.TargetLabel);
            Assert.StartsWith("Post-installation : ", s.Title, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void Apply_WritesScriptsWithTheirEncodings()
    {
        var context = Context(FullPreset());
        AddHooks(context);

        var steps = Apply(context);

        Assert.Equal(TextFileEncoding.Ascii, steps.WrittenFile(SetupCompletePath).Encoding);
        foreach (var name in new[] { "PostSetup.ps1", "Deferred.ps1", "FirstLogon.ps1", "UserFirstLogon.ps1" })
        {
            var file = steps.WrittenFile(Scripts + @"\" + name);
            Assert.Equal(TextFileEncoding.Utf8Bom, file.Encoding);
            Assert.False(file.Sensitive);
            Assert.True(file.Overwrite);
        }

        Assert.Equal(TextFileEncoding.Ascii, steps.WrittenFile(Scripts + @"\Custom\02-nettoyage.cmd").Encoding);
        Assert.All(steps.ActionsOf<WriteTextFileAction>(), f => Assert.StartsWith(Mount + @"\Windows\Setup\", f.Path, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Apply_PreviousScriptsAreRemovedBeforeWriting()
    {
        var context = Context(FullPreset());

        var scripts = Apply(context).Single(s => s.Id.Contains(":postsetup.scripts:", StringComparison.Ordinal));

        var deleted = scripts.Actions.OfType<DeletePathAction>().Select(a => a.Path).ToList();
        Assert.Equal(
            [
                Scripts + @"\Custom", Scripts + @"\Secrets", Scripts + @"\LogonSecrets", Scripts + @"\UserHooks", Scripts + @"\FirstLogonCommands.txt",
                Mount + @"\Windows\Setup\NTLike\State", Mount + @"\ProgramData\NTLike\State", Mount + @"\Windows\Setup\NTLike\Report",
                Mount + @"\Windows\Setup\NTLike\Installed", Mount + @"\Windows\Setup\NTLike\SecureBoot",
            ],
            deleted);
        Assert.True(scripts.Actions.FindIndex(a => a is WriteTextFileAction) > scripts.Actions.FindLastIndex(a => a is DeletePathAction));
    }

    [Fact]
    public void Apply_SecretScriptAndHook_AreSensitiveAndOnlyInRestrictedFiles()
    {
        var context = Context(NewPreset(p =>
        {
            p.PostSetup.Scripts.Add(new ScriptItem { Name = "Licence", Content = "Set-Licence -Cle '" + Secret + "'", ContainsSecret = true });
        }));
        context.Contributions.SetupCompleteHooks.Add(Hook("Jonction au domaine", "Join-Test -Password '" + Secret + "'", PostSetupHookStage.AfterSoftware, secret: true));

        var steps = Apply(context);

        var secretFiles = steps.ActionsOf<WriteTextFileAction>().Where(f => f.Content.Contains(Secret, StringComparison.Ordinal)).ToList();
        Assert.Equal(2, secretFiles.Count);
        Assert.All(secretFiles, f =>
        {
            Assert.True(f.Sensitive);
            Assert.StartsWith(Scripts + @"\Secrets\", f.Path, StringComparison.Ordinal);
        });
        Assert.Contains(secretFiles, f => f.Path == Scripts + @"\Secrets\01-licence.ps1");
        Assert.Contains(secretFiles, f => f.Path == Scripts + @"\Secrets\Hook-01-jonction-au-domaine.ps1");
        Assert.All(steps.ActionsOf<WriteTextFileAction>().Where(f => !f.Sensitive), f => Assert.DoesNotContain(Secret, f.Content, StringComparison.Ordinal));
        Assert.All(steps.SelectMany(s => s.Actions.Concat(s.Finally)).Select(a => a.Description ?? string.Empty), d => Assert.DoesNotContain(Secret, d, StringComparison.Ordinal));
        Assert.All(context.Issues, i => Assert.DoesNotContain(Secret, i.Message, StringComparison.Ordinal));

        var secrets = steps.Single(s => s.Id.Contains(":postsetup.secrets:", StringComparison.Ordinal));
        Assert.Equal(Scripts + @"\Secrets", Assert.IsType<CreateDirectoryAction>(secrets.Actions[0]).Path);
        var icacls = Assert.IsType<RunProcessAction>(secrets.Actions[1]);
        Assert.Equal("icacls.exe", icacls.FileName);
        Assert.Equal("\"" + Scripts + "\\Secrets\" /inheritance:r /grant:r \"*S-1-5-18:(OI)(CI)F\" \"*S-1-5-32-544:(OI)(CI)F\"", icacls.Arguments);
        Assert.True(icacls.AllowFailure);

        var postSetup = steps.WrittenFile(Scripts + @"\PostSetup.ps1").Content;
        Assert.Contains("-ContinueOnError $true -Sensitive -ScriptBlock { Invoke-NtlikeScriptItem -Item $script:NtlikeScripts['01-licence'] }", postSetup);
        Assert.Contains("-Sensitive -RemoveScriptFile -ScriptFile (Join-Path $NtlikeRoot 'Scripts\\Secrets\\Hook-01-jonction-au-domaine.ps1')", postSetup);
        Assert.Contains("    if ($owner -and (-not $script:NtlikeRestartPending)) { Remove-NtlikeSecrets }\r\n    Exit-NtlikeMutex -Mutex $mutex\r\n}", postSetup);
    }

    [Fact]
    public void Apply_SecretArguments_AreOnlyInRestrictedFilesOfTheirPhase()
    {
        var context = Context(NewPreset(p =>
        {
            p.PostSetup.Software.Add(new SoftwareItem { Name = "Antivirus", Kind = SoftwareKind.Exe, Source = @"D:\Installers\av.exe", Arguments = "/S", SecretArguments = SecretValue.FromPlain(Secret) });
            p.PostSetup.Scripts.Add(new ScriptItem { Name = "Compte", Content = "Write-Output 'x'", Phase = PostSetupPhase.FirstLogon, SecretArguments = SecretValue.FromPlain(Secret) });
        }));

        var steps = Apply(context);

        PlanAssert.WellFormed(steps);
        var files = steps.ActionsOf<WriteTextFileAction>().Where(f => f.Content.Contains(Secret, StringComparison.Ordinal)).ToList();
        Assert.Equal([Scripts + @"\Secrets\Software-01-antivirus.txt", Scripts + @"\LogonSecrets\Script-01-compte.txt"], files.Select(f => f.Path));
        Assert.All(files, f => Assert.True(f.Sensitive));
        var restricted = steps.ActionsOf<RunProcessAction>().Where(a => a.FileName == "icacls.exe").Select(a => a.Arguments).ToList();
        Assert.Contains(restricted, a => a.Contains(Scripts + "\\Secrets\"", StringComparison.Ordinal));
        Assert.Contains(restricted, a => a.Contains(Scripts + "\\LogonSecrets\"", StringComparison.Ordinal));
        Assert.DoesNotContain(steps.SelectMany(s => s.Actions).OfType<RunProcessAction>(), a => a.Arguments.Contains(Secret, StringComparison.Ordinal));
    }

    [Fact]
    public void Apply_EmbeddedSoftware_IsDownloadedThenCopiedAndTheComputerNeedsNoNetwork()
    {
        var context = Context(NewPreset(p =>
        {
            p.PostSetup.Software.Add(new SoftwareItem { Name = "Agent", Kind = SoftwareKind.Msi, Source = "https://download.example.org/agent.msi?jeton=1", Embed = true, ContinueOnError = false });
            p.PostSetup.Software.Add(new SoftwareItem { Name = "7-Zip", Kind = SoftwareKind.Winget, PackageId = "7zip.7zip", Version = "24.08", Embed = true });
            p.PostSetup.Software.Add(new SoftwareItem { Name = "Git", Kind = SoftwareKind.Chocolatey, PackageId = "git", Embed = true });
        }));

        var steps = Apply(context);

        PlanAssert.WellFormed(steps);
        var downloads = steps.Where(s => s.Actions.OfType<DownloadSoftwareAction>().Any()).ToList();
        Assert.Equal([FailurePolicy.Abort, FailurePolicy.Continue], downloads.Select(s => s.OnFailure));
        Assert.All(downloads, s =>
        {
            var download = Assert.Single(s.Actions.OfType<DownloadSoftwareAction>()).Download;
            var copy = Assert.Single(s.Actions.OfType<CopyAction>());
            Assert.Equal(download.Directory, copy.Source);
            Assert.True(s.Actions.IndexOf(copy) > s.Actions.FindIndex(a => a is DownloadSoftwareAction));
        });
        var actions = steps.ActionsOf<DownloadSoftwareAction>().ToList();
        Assert.Equal("Récupérer « Agent »", actions[0].Summary);
        Assert.DoesNotContain(actions, a => (a.Summary + string.Concat(a.Details) + a.Command).Contains("jeton", StringComparison.Ordinal));
        Assert.StartsWith("software download --item 2 --dir \"", actions[1].Command + " " + actions[1].CommandOptions, StringComparison.Ordinal);
        Assert.Equal(actions.Select(a => a.Download.Directory), SoftwareDownloads.Find(context).Select(d => d.Directory));

        var script = steps.WrittenFile(Scripts + @"\PostSetup.ps1").Content;
        var agent = script[script.IndexOf("$script:NtlikeSoftware['01-agent']", StringComparison.Ordinal)..script.IndexOf("$script:NtlikeSoftware['02-7-zip']", StringComparison.Ordinal)];
        Assert.Contains("Embedded = $true", agent);
        Assert.Contains("NeedsNetwork = $false", agent);
        var git = script[script.IndexOf("$script:NtlikeSoftware['03-git']", StringComparison.Ordinal)..];
        Assert.Contains("Embedded = $false", git[..git.IndexOf('}', StringComparison.Ordinal)]);
    }

    [Fact]
    public void Apply_UsesTheIcaclsOfTheToolLocator()
    {
        const string icaclsPath = @"C:\Windows\Sysnative\icacls.exe";
        var context = TestContexts.Create(NewPreset(), tools: new FakeAdkTools { IcaclsPath = icaclsPath });
        context.Contributions.SetupCompleteHooks.Add(Hook("Jonction au domaine", "Join-Test", PostSetupHookStage.AfterSoftware, secret: true));

        var run = Assert.Single(Apply(context).ActionsOf<RunProcessAction>(), a => a.Arguments.Contains("/inheritance:r", StringComparison.Ordinal));

        Assert.Equal(icaclsPath, run.FileName);
    }

    [Fact]
    public void Apply_UserSecretHook_StaysReadableAndIsNotRemoved()
    {
        var context = Context(NewPreset());
        context.Contributions.UserFirstLogonHooks.Add(Hook("Lecteur réseau", "Connect-Test -Password '" + Secret + "'", secret: true));

        var steps = Apply(context);

        var hookFile = steps.WrittenFile(Scripts + @"\UserHooks\Hook-01-lecteur-reseau.ps1");
        Assert.True(hookFile.Sensitive);
        Assert.DoesNotContain(steps.Actions(), a => a is RunProcessAction { FileName: "icacls.exe" });
        var user = steps.WrittenFile(Scripts + @"\UserFirstLogon.ps1").Content;
        Assert.Contains("-Sensitive -ScriptFile (Join-Path $NtlikeRoot 'Scripts\\UserHooks\\Hook-01-lecteur-reseau.ps1')", user);
        Assert.DoesNotContain("-RemoveScriptFile", Body(user));
        Assert.Contains(context.Issues, i => i.Code == PostSetupIssueCodes.SecretForEveryUser);
    }

    [Fact]
    public void Apply_EveryUserPhase_RegistersActiveSetupInOfflineSoftwareHive()
    {
        var context = Context(NewPreset(p => p.PostSetup.Scripts.Add(new ScriptItem
        {
            Name = "Préférences",
            Content = "Set-ItemProperty -Path 'HKCU:\\Software\\Test' -Name A -Value 1",
            Phase = PostSetupPhase.EveryUserFirstLogon,
        })));

        var steps = Apply(context);

        var registry = steps.Single(s => s.Id.Contains(":postsetup.registry:", StringComparison.Ordinal));
        Assert.Equal("Post-installation : enregistrer Active Setup", registry.Title);
        var load = Assert.IsType<RunProcessAction>(registry.Actions[0]);
        Assert.Equal("reg.exe load \"HKLM\\NTLIKE_SOFTWARE\" \"" + Mount + "\\Windows\\System32\\config\\SOFTWARE\"", load.FileName + " " + load.Arguments);
        var unload = Assert.IsType<RunProcessAction>(Assert.Single(registry.Finally));
        Assert.Equal("unload \"HKLM\\NTLIKE_SOFTWARE\"", unload.Arguments);

        var operations = Assert.IsType<ApplyRegistryAction>(registry.Actions[1]).Operations;
        Assert.Equal(4, operations.Count);
        Assert.All(operations, o =>
        {
            Assert.Equal(ActiveSetupKey, o.Key);
            Assert.Equal(RegistryOperationKind.SetValue, o.Kind);
        });
        Assert.Contains(operations, o => o.Name is null && o.Type == RegistryValueType.String && o.Data == "NTLike - Test");
        Assert.Contains(operations, o => o.Name == "StubPath" && o.Type == RegistryValueType.ExpandString && o.Data == ActiveSetupRegistration.StubPath());
        Assert.Contains(operations, o => o.Name == "Version" && o.Type == RegistryValueType.String && o.Data == "2026,1201,1000,0");
        Assert.Contains(operations, o => o.Name == "IsInstalled" && o.Type == RegistryValueType.DWord && o.Data == "1");

        Assert.Contains("Invoke-NtlikeScriptItem -Item $script:NtlikeScripts['01-preferences']", steps.WrittenFile(Scripts + @"\UserFirstLogon.ps1").Content);
        Assert.Equal(TextFileEncoding.Utf8Bom, steps.WrittenFile(Scripts + @"\Custom\01-preferences.ps1").Encoding);
    }

    [Fact]
    public void Apply_FirstLogonWithoutAnswerFile_ReliesOnMachineRunOnce()
    {
        var context = Context(FirstLogonPreset());

        var steps = Apply(context);

        Assert.Empty(context.Contributions.FirstLogonCommands);
        var registry = steps.Single(s => s.Id.Contains(":postsetup.registry:", StringComparison.Ordinal));
        Assert.Equal("Post-installation : enregistrer RunOnce", registry.Title);
        var runOnce = Assert.Single(Assert.IsType<ApplyRegistryAction>(registry.Actions[1]).Operations);
        Assert.Equal(RunOnceKey, runOnce.Key);
        Assert.Equal("!NTLikeFirstLogon", runOnce.Name);
        Assert.Equal(RegistryValueType.ExpandString, runOnce.Type);
        Assert.Equal(PostSetupPlanner.FirstLogonLaunchCommand, runOnce.Data);
        var issue = Assert.Single(context.Issues, i => i.Code == PostSetupIssueCodes.RunOnceFallback);
        Assert.Contains("le fichier de réponses est désactivé", issue.Detail);
        Assert.Contains("la valeur RunOnce relancera la phase", steps.WrittenFile(Scripts + @"\FirstLogon.ps1").Content);
    }

    /// <summary>La valeur RunOnce accompagne la commande du fichier de réponses, que Windows peut perdre.</summary>
    [Fact]
    public void Apply_FirstLogonWithMediaAnswerFile_ContributesFirstLogonCommand()
    {
        var context = Context(FirstLogonPreset(p => p.Unattend.Enabled = true));

        var steps = Apply(context);

        var command = Assert.Single(context.Contributions.FirstLogonCommands);
        Assert.Equal(1000, command.Order);
        Assert.Equal(PostSetupPlanner.FirstLogonCommandLine, command.CommandLine);
        Assert.False(command.RequiresUserInput);
        Assert.True(command.CommandLine.All(c => c < 128));
        Assert.True(command.Description!.All(c => c < 128));
        Assert.Contains(steps.ActionsOf<ApplyRegistryAction>(), a => a.Operations.Any(o => o.Key == RunOnceKey));
        Assert.DoesNotContain(context.Issues, i => i.Code == PostSetupIssueCodes.RunOnceFallback);

        _ = PostSetupPlanner.Apply(context);
        Assert.Single(context.Contributions.FirstLogonCommands);
    }

    [Fact]
    public void Apply_FirstLogonWithEmbeddedAnswerFile_ContributesCommandForWimSource()
    {
        var context = Context(
            FirstLogonPreset(p =>
            {
                p.Unattend.Enabled = true;
                p.Unattend.EmbedInImage = true;
            }),
            TestContexts.WimRequest());

        var steps = Apply(context);

        Assert.Single(context.Contributions.FirstLogonCommands);
        Assert.Contains(steps.ActionsOf<ApplyRegistryAction>(), a => a.Operations.Any(o => o.Key == RunOnceKey));
        Assert.DoesNotContain(context.Issues, i => i.Code == PostSetupIssueCodes.RunOnceFallback);
    }

    [Fact]
    public void Apply_FirstLogonWithMediaOnlyAnswerFileAndWimSource_ReliesOnRunOnce()
    {
        var context = Context(FirstLogonPreset(p => p.Unattend.Enabled = true), TestContexts.WimRequest());

        var steps = Apply(context);

        Assert.Empty(context.Contributions.FirstLogonCommands);
        Assert.Contains(steps.ActionsOf<ApplyRegistryAction>(), a => a.Operations.Any(o => o.Key == RunOnceKey));
        Assert.Contains(context.Issues, i => i.Code == PostSetupIssueCodes.RunOnceFallback && i.Detail!.Contains("aucun fichier de réponses n'accompagne l'image", StringComparison.Ordinal));
    }

    [Fact]
    public void Apply_FirstLogonWithDirectDeployment_ReportsThatRunOnceMayBeAlone()
    {
        var context = Context(FirstLogonPreset(p =>
        {
            p.Unattend.Enabled = true;
            p.Deployment.Fog.Enabled = true;
        }));

        var steps = Apply(context);

        Assert.Single(context.Contributions.FirstLogonCommands);
        Assert.Contains(steps.ActionsOf<ApplyRegistryAction>(), a => a.Operations.Any(o => o.Key == RunOnceKey));
        var issue = Assert.Single(context.Issues, i => i.Code == PostSetupIssueCodes.RunOnceFallback);
        Assert.Contains("FOG, WDS ou réseau", issue.Detail);
        Assert.Contains("La commande FirstLogonCommands est aussi ajoutée", issue.Detail);
    }

    [Fact]
    public void Apply_FirstLogonWithCustomAnswerFile_ReliesOnRunOnce()
    {
        var context = Context(FirstLogonPreset(p =>
        {
            p.Unattend.Enabled = true;
            p.Unattend.CustomAnswerFile = @"D:\Answer\autounattend.xml";
        }));

        Apply(context);

        Assert.Empty(context.Contributions.FirstLogonCommands);
        Assert.Contains(context.Issues, i => i.Code == PostSetupIssueCodes.RunOnceFallback && i.Detail!.Contains("personnalisé", StringComparison.Ordinal));
    }

    [Fact]
    public void Apply_FirstLogonAndEveryUser_ShareOneRegistryStep()
    {
        var context = Context(FirstLogonPreset());
        context.Contributions.UserFirstLogonHooks.Add(Hook("Associations", "Write-NtlikeLog -Message 'ok'"));

        var registry = Apply(context).Single(s => s.Id.Contains(":postsetup.registry:", StringComparison.Ordinal));

        Assert.Equal("Post-installation : enregistrer Active Setup et RunOnce", registry.Title);
        Assert.Equal(5, Assert.IsType<ApplyRegistryAction>(registry.Actions[1]).Operations.Count);
    }

    [Fact]
    public void FirstLogonLaunchCommand_FitsRunOnceAndAnswerFileConstraints()
    {
        Assert.True(PostSetupPlanner.FirstLogonLaunchCommand.Length < 260);
        Assert.True(PostSetupPlanner.FirstLogonCommandLine.All(c => c < 128));
        Assert.StartsWith("\"%SystemRoot%\\System32\\WindowsPowerShell\\v1.0\\powershell.exe\" ", PostSetupPlanner.FirstLogonLaunchCommand, StringComparison.Ordinal);
        Assert.EndsWith("-File \"%SystemRoot%\\Setup\\NTLike\\Scripts\\FirstLogon.ps1\"", PostSetupPlanner.FirstLogonLaunchCommand, StringComparison.Ordinal);
        Assert.Equal("cmd.exe /d /s /c \"" + PostSetupPlanner.FirstLogonLaunchCommand + "\"", PostSetupPlanner.FirstLogonCommandLine);
    }

    [Fact]
    public void Apply_SetupComplete_PreservesExistingScriptBeforeWritingItsOwn()
    {
        var context = Context(NewPreset(p => p.PostSetup.Software.Add(Exe("7-Zip"))));

        var step = Apply(context).Single(s => s.Id.Contains(":postsetup.setupcomplete:", StringComparison.Ordinal));

        Assert.Collection(
            step.Actions,
            a => Assert.Equal(Mount + @"\Windows\Setup\Scripts", Assert.IsType<CreateDirectoryAction>(a).Path),
            a =>
            {
                var script = Assert.IsType<PowerShellAction>(a).Script;
                Assert.Contains("$folder = '" + Mount + "\\Windows\\Setup\\Scripts'", script);
                Assert.Contains("'NTLIKE-SETUPCOMPLETE'", script);
                Assert.Contains("'SetupComplete.oem.cmd'", script);
                Assert.Contains("Move-Item -LiteralPath $current -Destination $oem -Force", script);
            },
            a =>
            {
                var file = Assert.IsType<WriteTextFileAction>(a);
                Assert.Equal(SetupCompletePath, file.Path);
                Assert.Equal(TextFileEncoding.Ascii, file.Encoding);
                Assert.Contains("SetupComplete.oem.cmd", file.Content);
            });
    }

    [Fact]
    public void PreserveOemSetupCompleteScript_IsPowerShell51() =>
        ScriptChecks.AssertPowerShell51(PostSetupPlanner.PreserveOemSetupCompleteScript(Mount + @"\Windows\Setup\Scripts"));

    [Fact]
    public void Apply_LocalScripts_AreCopiedToTheirFolders()
    {
        var context = Context(NewPreset(p =>
        {
            p.PostSetup.Scripts.Add(new ScriptItem { Name = "Réglages", Path = @"D:\Scripts\reglages.ps1" });
            p.PostSetup.Scripts.Add(new ScriptItem { Name = "Clé", Path = @"D:\Scripts\cle.ps1", ContainsSecret = true });
        }));

        var steps = Apply(context);

        var copies = steps.ActionsOf<CopyAction>().ToList();
        Assert.Contains(copies, c => c.Source == @"D:\Scripts\reglages.ps1" && c.Destination == Scripts + @"\Custom\01-reglages.ps1" && !c.Recurse && !c.Sensitive);
        Assert.Contains(copies, c => c.Source == @"D:\Scripts\cle.ps1" && c.Destination == Scripts + @"\Secrets\02-cle.ps1" && c.Sensitive);
        var secrets = steps.Single(s => s.Id.Contains(":postsetup.secrets:", StringComparison.Ordinal));
        Assert.Contains(secrets.Actions, a => a is CopyAction { Source: @"D:\Scripts\cle.ps1" });
        Assert.Contains(secrets.Actions, a => a is RunProcessAction { FileName: "icacls.exe" });
    }

    [Fact]
    public void Apply_SeveralEditions_DoesNotDuplicateIssues()
    {
        var context = Context(NewPreset(p => p.PostSetup.Software.Add(new SoftwareItem { Name = "Sans arguments", Kind = SoftwareKind.Exe, Source = @"D:\Installers\setup.exe" })));

        var first = Apply(context);
        var count = context.Issues.Count;
        context.EndEdition();
        context.BeginEdition(new ImageTarget
        {
            Kind = ImageTargetKind.Install,
            ImageFile = context.InstallImagePath,
            Index = 2,
            MountDirectory = Mount,
            Build = 26200,
            Name = "Windows 11 Famille",
        });
        var second = Apply(context);

        Assert.True(count > 0);
        Assert.Equal(count, context.Issues.Count);
        Assert.All(second, s => Assert.StartsWith("install#2:", s.Id, StringComparison.Ordinal));
        Assert.Equal(first.Count, second.Count);
    }

    [Fact]
    public void Apply_IsDeterministic()
    {
        static List<string> Snapshot()
        {
            var context = Context(FullPreset());
            AddHooks(context);
            var steps = Apply(context);
            return steps.Select(s => s.Id + "|" + s.Title)
                .Concat(steps.ActionsOf<WriteTextFileAction>().Select(f => f.Path + "|" + f.Content))
                .Concat(context.Issues.Select(i => i.Code + "|" + i.Message))
                .ToList();
        }

        Assert.Equal(Snapshot(), Snapshot());
    }

    [Fact]
    public void Apply_RebootRequiredContribution_RestartsOnlyAfterSetupComplete()
    {
        var context = Context(FirstLogonPreset());
        context.Contributions.RebootRequired = true;

        var steps = Apply(context);

        Assert.Contains("$script:NtlikeRebootWhenDone = $true", steps.WrittenFile(Scripts + @"\PostSetup.ps1").Content);
        Assert.Contains("$script:NtlikeRebootWhenDone = $false", steps.WrittenFile(Scripts + @"\FirstLogon.ps1").Content);
        Assert.Contains("$script:NtlikeRebootWhenDone = $false", steps.WrittenFile(Scripts + @"\Deferred.ps1").Content);
    }

    [Fact]
    public void Preview_DoesNotChangeTheContext()
    {
        var context = Context(FirstLogonPreset(p => p.Unattend.Enabled = true));

        var preview = PostSetupPlanner.Preview(context);

        Assert.NotEmpty(preview.Files);
        Assert.NotEmpty(preview.Issues);
        Assert.Empty(context.Issues);
        Assert.Empty(context.Contributions.FirstLogonCommands);
        Assert.Equal("install#1:probe:001", context.StepId("probe"));
        Assert.Equal(
            PostSetupTriggers.For(PostSetupLaunch.Automatic) | PostSetupLaunchers.FirstLogonCommand | PostSetupLaunchers.RunOnce | PostSetupLaunchers.DeferredTask,
            preview.Launchers);
        Assert.Null(preview.ActiveSetupComponentId);
    }

    [Fact]
    public void Preview_MasksSensitiveContentUnlessRequested()
    {
        var context = Context(NewPreset(p => p.PostSetup.Scripts.Add(new ScriptItem { Name = "Clé", Content = "Write-Output '" + Secret + "'", ContainsSecret = true })));

        var masked = PostSetupPlanner.Preview(context);
        var full = PostSetupPlanner.Preview(context, includeSensitiveContent: true);

        var maskedFile = Assert.Single(masked.Files, f => f.Sensitive);
        Assert.Equal(PostSetupGeneratedFile.MaskedContent, maskedFile.Content);
        Assert.Equal("01-cle.ps1", maskedFile.FileName);
        Assert.All(masked.Files, f => Assert.DoesNotContain(Secret, f.Content, StringComparison.Ordinal));
        Assert.Contains(Secret, Assert.Single(full.Files, f => f.Sensitive).Content);
    }

    [Fact]
    public void Preview_WithoutTarget_KeepsMountTokenAndReportsLaunchers()
    {
        var context = TestContexts.Create(
            NewPreset(p =>
            {
                p.PostSetup.Software.Add(Exe("Outil", @"{mount}\Outils\setup.exe"));
                p.PostSetup.Scripts.Add(new ScriptItem { Name = "Profil", Content = "Write-Output 'ok'", Phase = PostSetupPhase.EveryUserFirstLogon });
            }),
            kind: null);

        var preview = PostSetupPlanner.Preview(context);

        Assert.DoesNotContain(preview.Issues, i => i.Severity == IssueSeverity.Error);
        Assert.Equal("{BDEBA491-91E6-530B-8A90-A8B08F6AD354}", preview.ActiveSetupComponentId);
        Assert.Equal(
            PostSetupTriggers.For(PostSetupLaunch.Automatic) | PostSetupLaunchers.ActiveSetup | PostSetupLaunchers.DeferredTask,
            preview.Launchers);
        Assert.Equal(
            ["SetupComplete.cmd", "PostSetup.ps1", "Launch.cmd", "Launch.xml", "Deferred.ps1", "UserFirstLogon.ps1", "01-profil.ps1"],
            preview.Files.Select(f => f.FileName));
    }

    [Fact]
    public void Preview_WithoutWork_IsEmpty()
    {
        var preview = PostSetupPlanner.Preview(Context(NewPreset()));

        Assert.Empty(preview.Files);
        Assert.Empty(preview.Issues);
        Assert.Equal(PostSetupLaunchers.None, preview.Launchers);
    }

    [Fact]
    public void Launchers_WithoutDeferrableWorkOrCleanup_HaveNoDeferredTask()
    {
        var preset = NewPreset(p =>
        {
            p.PostSetup.CleanupAnswerFiles = false;
            p.PostSetup.Software.Add(Exe("7-Zip"));
        });

        var preview = Preview(preset);

        Assert.Equal(PostSetupLaunchers.SetupComplete | PostSetupLaunchers.PostOobe | PostSetupLaunchers.Startup, preview.Launchers);
        Assert.DoesNotContain(preview.Files, f => f.FileName == "Deferred.ps1");
    }

    [Fact]
    public void CreateFirstLogonCommand_ReturnsNewInstances()
    {
        var first = PostSetupPlanner.CreateFirstLogonCommand();
        var second = PostSetupPlanner.CreateFirstLogonCommand();

        Assert.NotSame(first, second);
        Assert.Equal("NTLike - post-installation (premiere ouverture de session)", first.Description);
    }

    /// <summary>Preset couvrant toutes les phases : installateur local, paquet winget, scripts en ligne et sensible.</summary>
    internal static Preset FullPreset() => NewPreset(p =>
    {
        p.PostSetup.Software.Add(Exe("7-Zip", @"D:\Installers\7z.exe"));
        p.PostSetup.Software.Add(Winget("Git", "Git.Git"));
        p.PostSetup.Software.Add(Winget("PowerShell", "Microsoft.PowerShell", PostSetupPhase.FirstLogon));
        p.PostSetup.Scripts.Add(new ScriptItem { Name = "Réglages", Content = "Write-Output 'réglages'" });
        p.PostSetup.Scripts.Add(new ScriptItem { Name = "Nettoyage", Kind = ScriptKind.Cmd, Content = "@echo off\r\necho ok" });
        p.PostSetup.Scripts.Add(new ScriptItem { Name = "Clé", Content = "Write-Output '" + Secret + "'", ContainsSecret = true });
        p.PostSetup.Scripts.Add(new ScriptItem { Name = "Profil", Content = "Write-Output 'profil'", Phase = PostSetupPhase.EveryUserFirstLogon });
    });

    internal static void AddHooks(PlanContext context)
    {
        context.Contributions.SetupCompleteHooks.Add(Hook("Jonction", "Join-Test -Password '" + Secret + "'", PostSetupHookStage.AfterSoftware, secret: true));
        context.Contributions.SetupCompleteHooks.Add(Hook("Agent", "Write-NtlikeLog -Message 'agent'", PostSetupHookStage.Final));
        context.Contributions.UserFirstLogonHooks.Add(Hook("Associations", "Write-NtlikeLog -Message 'associations'"));
    }

    private static Preset FirstLogonPreset(Action<Preset>? configure = null) => NewPreset(p =>
    {
        p.PostSetup.Scripts.Add(new ScriptItem { Name = "Session", Content = "Write-Output 'session'", Phase = PostSetupPhase.FirstLogon });
        configure?.Invoke(p);
    });
}
