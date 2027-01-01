using System.Diagnostics;
using System.Text;
using Ntlike.Core.Components;
using Ntlike.Core.Components.Protections;
using Ntlike.Core.Components.System;
using Ntlike.Core.Drivers;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Reports;
using Ntlike.Core.Tests.Dism.Planning;
using Ntlike.Core.Tests.Media;
using Ntlike.Core.Tests.Platform;
using Ntlike.Core.Tests.PostSetup;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Platform.Windows;

namespace Ntlike.Core.Tests.Components.Offline;

public class SystemContentPlannerTests
{
    private const string Software = "NTLIKE_SOFTWARE";
    private const string Store = Software + @"\Microsoft\Windows\CurrentVersion\Appx\AppxAllUserStore";
    private const string Cache = Software + @"\Microsoft\Windows NT\CurrentVersion\Schedule\TaskCache";
    private const string Packages = Software + @"\Microsoft\Windows\CurrentVersion\Component Based Servicing\Packages";

    [Fact]
    public void Plan_RemovesTheRawContentOnceTheImageIsServiced()
    {
        const string cumulative = @"D:\Updates\windows11.0-kb5055523-x64_aaaa.msu";
        const string dotNet = @"D:\Updates\windows11.0-kb5054979-x64-ndp481_bbbb.msu";
        var preset = Everything();
        preset.Components.RemovePaths = [@"Windows\DiagTrack"];
        preset.Components.RemovePackages = ["*Wallpaper*"];
        preset.Drivers.RemoveDriverTargets = ImageTargets.All;
        preset.Drivers.Sources = [new DriverSource { Path = @"D:\Drivers", Targets = ImageTargets.All }];
        preset.Updates.Packages = [new UpdatePackage { Path = @"D:\Updates", Targets = ImageTargets.All }];
        preset.Features.EnableFeatures = ["NetFx3"];
        preset.Features.AddAppx = [new AppxProvisioning { PackagePath = @"D:\Apps\Contoso.msix" }];
        preset.Registry.Tweaks = ["privacy.disable-telemetry"];
        preset.BootImage.Enabled = true;
        preset.BootImage.ServiceWinRE = true;
        var request = TestContexts.IsoRequest(6);
        request.KnownImages = [TestContexts.Windows11Pro(6, 26100)];
        var inputs = new InMemoryPlanInputs().AddText(@"D:\Drivers\net.inf", "x").AddText(@"D:\Apps\Contoso.msix", "x").AddFile(cumulative, 900L << 20).AddFile(dotNet, 60L << 20);

        var plan = new PlanBuilder(inputs: inputs).Build(preset, request);

        PlanAssert.WellFormed(plan.Steps, plan.Issues);
        var install = Names("install#6");
        Assert.Equal(
            ["paths-remove", "system-apps-remove", "tasks-remove", "services-remove", "drivers-inbox-remove", "appx-add", "registry"],
            install.SkipWhile(n => n != "drivers-add").Skip(1).Take(7));
        Assert.Equal(1, install.Count(n => n == "paths-remove"));
        Assert.True(install.IndexOf("packages-remove") < install.IndexOf("updates-cu"));
        Assert.InRange(install.IndexOf("updates-dotnet"), install.IndexOf("feature-enable"), install.IndexOf("paths-remove"));
        Assert.All(new[] { "winre", "boot#1", "boot#2" }, scope =>
        {
            var names = Names(scope);
            Assert.InRange(names.IndexOf("drivers-inbox-remove"), names.FindLastIndex(n => n.StartsWith("updates-", StringComparison.Ordinal)) + 1, names.IndexOf("unmount"));
            Assert.InRange(names.IndexOf("drivers-add"), 0, names.IndexOf("drivers-inbox-remove"));
        });

        List<string> Names(string scope) => plan.Steps.Select(s => s.Id.Split(':')).Where(p => p[0].StartsWith(scope, StringComparison.Ordinal)).Select(p => p[1]).ToList();
    }

    [Fact]
    public void Remove_LoadsTheHivesAndRunsAWindowsPowerShellScript()
    {
        var preset = Everything();
        var context = TestContexts.Create(preset);

        var steps = SystemContentPlanner.Remove(context).Concat(DriverPlanner.RemoveInboxDrivers(context)).Concat(SystemContentPlanner.Finish(context)).ToList();

        PlanAssert.WellFormed(steps, context.Issues);
        Assert.Equal(
            ["system-apps-remove", "tasks-remove", "services-remove", "drivers-inbox-remove", "component-store-trim"],
            steps.Select(s => s.Id.Split(':')[1]));
        foreach (var script in steps.ActionsOf<PowerShellAction>().Select(a => a.Script))
        {
            ScriptChecks.AssertPowerShell51(script);
            Assert.DoesNotContain("\n", script.Replace("\r\n", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        }

        Assert.All(steps.Take(4), s => Assert.NotEmpty(s.Finally));
        Assert.Empty(context.Issues);
    }

    [Theory]
    [InlineData(ImageTargetKind.WinRE)]
    [InlineData(ImageTargetKind.BootWinPE)]
    [InlineData(ImageTargetKind.BootSetup)]
    public void OtherImages_OnlyLoseTheirDrivers(ImageTargetKind kind)
    {
        var preset = Everything();
        preset.Drivers.RemoveDriverTargets = ImageTargets.All;
        var context = TestContexts.Create(preset, kind: kind);

        Assert.Empty(SystemContentPlanner.Remove(context));
        Assert.Empty(SystemContentPlanner.Finish(context));
        var step = Assert.Single(DriverPlanner.RemoveInboxDrivers(context));
        PlanAssert.WellFormed([step], context.Issues);
        var script = Assert.Single(step.Actions.OfType<PowerShellAction>()).Script;
        Assert.Contains(@"$databases = @('NTLIKE_PE_SYSTEM\DriverDatabase', 'NTLIKE_PE_DRIVERS\DriverDatabase')", script, StringComparison.Ordinal);
    }

    [Fact]
    public void KeptPatternsAlone_PlanNothing()
    {
        var preset = new Preset();
        preset.Components.RemoveSystemApps = ["!*"];
        preset.Components.RemoveTasks = ["!*"];
        preset.Components.DisableTasks = ["!*"];
        preset.Services.Remove = ["!*"];
        preset.Drivers.RemoveInboxDrivers = ["!*"];
        var context = TestContexts.Create(preset);

        Assert.Empty(SystemContentPlanner.Remove(context).Concat(DriverPlanner.RemoveInboxDrivers(context)).Concat(SystemContentPlanner.Finish(context)));
        Assert.Empty(context.Contributions.SetupCompleteHooks);
    }

    [Fact]
    public void DisabledTasks_AreHandledAtBothEndsOfThePostSetup()
    {
        var preset = new Preset();
        preset.Components.DisableTasks = [@"\Microsoft\Windows\Defrag\*", @"!\Microsoft\Windows\Defrag\Scheduled*"];
        var context = TestContexts.Create(preset);

        Assert.Empty(SystemContentPlanner.Remove(context));

        Assert.Equal([PostSetupHookStage.Early, PostSetupHookStage.Final], context.Contributions.SetupCompleteHooks.Select(h => h.Stage));
        Assert.All(context.Contributions.SetupCompleteHooks, h =>
        {
            Assert.Contains(@"$patterns = @('\Microsoft\Windows\Defrag\*', '!\Microsoft\Windows\Defrag\Scheduled*')", h.PowerShell, StringComparison.Ordinal);
            ScriptChecks.AssertPowerShell40(h.PowerShell);
        });
    }

    [Fact]
    public void EnabledTasks_ComeAfterTheDisabledOnes()
    {
        var preset = new Preset();
        preset.Components.DisableTasks = ["*"];
        preset.Components.EnableTasks = [@"\Microsoft\Windows\Maps\MapsUpdateTask"];
        var context = TestContexts.Create(preset);

        Assert.Empty(SystemContentPlanner.Remove(context));

        var hooks = context.Contributions.SetupCompleteHooks.OrderBy(h => h.Stage).ThenBy(h => h.Order).ToList();
        Assert.Equal([false, true, false, true], hooks.Select(h => h.PowerShell.Contains("$enable = $true", StringComparison.Ordinal)));
        Assert.All(hooks, h => ScriptChecks.AssertPowerShell40(h.PowerShell));
    }

    [UnixPowerShellFact]
    public void TasksAreSwitched_OnlyWhenTheyAreNotAsAsked()
    {
        var preset = new Preset { Name = "Essai" };
        preset.Components.DisableTasks = [@"\Dossier\*"];
        preset.Components.EnableTasks = [@"\Dossier\Voulue", @"\Déjà"];
        var context = PostSetupTestHelpers.Context(preset);
        _ = SystemContentPlanner.Remove(context).ToList();
        using var sandbox = new PostSetupSandbox(context, """
            $TestTasks = @(foreach ($t in @('\Dossier\Autre|1', '\Dossier\Voulue|0', '\Déjà|1', '\Libre|0')) { $p, $s = $t -split '\|'; [pscustomobject]@{ Path = $p; Enabled = ($s -eq '1') } })
            function New-Object {
                if ($args[0] -ne '-ComObject') { return , (Microsoft.PowerShell.Utility\New-Object @args) }
                $scheduler = [pscustomobject]@{}
                $scheduler | Add-Member -MemberType ScriptMethod -Name Connect -Value { }
                $scheduler | Add-Member -MemberType ScriptMethod -Name GetFolder -Value { param($p) return $this }
                $scheduler | Add-Member -MemberType ScriptMethod -Name GetFolders -Value { param($z) }
                $scheduler | Add-Member -MemberType ScriptMethod -Name GetTasks -Value { param($z) return $TestTasks }
                return $scheduler
            }
            """);

        var run = sandbox.Run();

        Assert.True(run.ExitCode == 0, run.StandardOutput + run.StandardError);
        var log = sandbox.Log();
        foreach (var line in new[] { @"Tâche désactivée : \Dossier\Autre", @"Tâche activée : \Dossier\Voulue", "Tâches activées : 1." })
        {
            Assert.Contains(line, log, StringComparison.Ordinal);
        }

        Assert.DoesNotContain(@"\Déjà", log, StringComparison.Ordinal);
        Assert.DoesNotContain(@"\Libre", log, StringComparison.Ordinal);
    }

    [Fact]
    public void SystemApps_LoseTheirFolderAndRegistrationAndNeverComeBack()
    {
        if (!OfflineImageHarness.Available)
        {
            return;
        }

        const string aad = "Microsoft.AAD.BrokerPlugin_1000.19580.1000.0_neutral_neutral_cw5n1h2txyewy";
        const string bio = "Microsoft.BioEnrollment_10.0.19587.1000_neutral__cw5n1h2txyewy";
        const string settings = "windows.immersivecontrolpanel_10.0.8.1000_neutral_neutral_cw5n1h2txyewy";
        using var image = new OfflineImageHarness();
        image.AddFile(@"Windows\SystemApps\Microsoft.AAD.BrokerPlugin_cw5n1h2txyewy\AppxManifest.xml");
        image.AddFile(@"Windows\SystemApps\Microsoft.BioEnrollment_cw5n1h2txyewy\Assets\a.png");
        image.AddFile(@"Windows\SystemApps\Microsoft.Sans.Inscription_cw5n1h2txyewy\b.txt");
        image.AddFile(@"Windows\SystemApps\SxS\MicrosoftWindows.1.Essai_cw5n1h2txyewy\AppxManifest.xml");
        image.AddFile(@"Windows\SystemApps\Shared\c.dll");
        image.AddFile(@"Windows\ImmersiveControlPanel\AppxManifest.xml");
        image.AddText(Store + @"\InboxApplications\" + aad, "Path", @"C:\Windows\SystemApps\Microsoft.AAD.BrokerPlugin_cw5n1h2txyewy\Appxmanifest.xml");
        image.AddText(Store + @"\InboxApplications\" + bio, "Path", @"C:\Windows\SystemApps\Microsoft.BioEnrollment_cw5n1h2txyewy\AppxManifest.xml");
        image.AddText(Store + @"\InboxApplications\" + settings, "Path", @"C:\Windows\ImmersiveControlPanel\AppxManifest.xml");
        image.AddKeys(Store + @"\Applications\" + bio);

        var result = image.Run(Step(p => p.Components.RemoveSystemApps = ["*", "!Microsoft.AAD.BrokerPlugin*", "Contoso*"], "system-apps-remove"));

        Assert.Equal(
            [
                "Windows",
                @"Windows\SystemApps",
                @"Windows\SystemApps\Microsoft.AAD.BrokerPlugin_cw5n1h2txyewy",
                @"Windows\SystemApps\Microsoft.AAD.BrokerPlugin_cw5n1h2txyewy\AppxManifest.xml",
                @"Windows\SystemApps\Shared",
                @"Windows\SystemApps\Shared\c.dll",
                @"Windows\SystemApps\SxS",
            ],
            result.Files);
        Assert.DoesNotContain(result.Registry, l => l.Contains(bio, StringComparison.Ordinal) || l.Contains(settings, StringComparison.Ordinal));
        Assert.Contains(result.Registry, l => l.EndsWith(aad, StringComparison.Ordinal));
        Assert.Contains(Store + @"\Deprovisioned\Microsoft.BioEnrollment_cw5n1h2txyewy", result.Registry);
        Assert.Contains(Store + @"\Deprovisioned\windows.immersivecontrolpanel_cw5n1h2txyewy", result.Registry);
        Assert.Contains(Store + @"\Deprovisioned\Microsoft.Sans.Inscription_cw5n1h2txyewy", result.Registry);
        Assert.Contains(Store + @"\Deprovisioned\MicrosoftWindows.1.Essai_cw5n1h2txyewy", result.Registry);
        Assert.Contains("4 éléments retirés.", result.Output, StringComparison.Ordinal);
        Assert.Contains("Motifs sans correspondance : Contoso*.", result.Output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Microsoft.BioEnrollment_cw5n1h2txyewy")]
    [InlineData("Microsoft.BioEnrollment")]
    [InlineData("microsoft.bioenrollment_10.0.*")]
    public void SystemApps_AreDesignatedByFolderFamilyOrFullName(string pattern)
    {
        if (!OfflineImageHarness.Available)
        {
            return;
        }

        using var image = new OfflineImageHarness();
        image.AddFile(@"Windows\SystemApps\Microsoft.BioEnrollment_cw5n1h2txyewy\a.png");
        image.AddText(
            Store + @"\InboxApplications\Microsoft.BioEnrollment_10.0.19587.1000_neutral__cw5n1h2txyewy",
            "Path",
            @"C:\Windows\SystemApps\Microsoft.BioEnrollment_cw5n1h2txyewy\AppxManifest.xml");

        var result = image.Run(Step(p => p.Components.RemoveSystemApps = [pattern], "system-apps-remove"));

        Assert.Equal(["Windows", @"Windows\SystemApps"], result.Files);
        Assert.Contains("1 élément retiré.", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void Tasks_LoseTheirFileKeysAndEmptyFolders()
    {
        if (!OfflineImageHarness.Available)
        {
            return;
        }

        const string maps = "{11111111-1111-1111-1111-111111111111}";
        const string defrag = "{22222222-2222-2222-2222-222222222222}";
        using var image = new OfflineImageHarness();
        image.AddFile(@"Windows\System32\Tasks\Microsoft\Windows\Maps\MapsUpdateTask");
        image.AddFile(@"Windows\System32\Tasks\Microsoft\Windows\Defrag\ScheduledDefrag");
        image.AddFile(@"Windows\System32\Tasks\Contoso\Sans inscription");
        AddTask(image, @"\Microsoft\Windows\Maps\MapsUpdateTask", maps, "Plain");
        AddTask(image, @"\Microsoft\Windows\Defrag\ScheduledDefrag", defrag, "Maintenance");

        var result = image.Run(Step(p => p.Components.RemoveTasks = [@"\Microsoft\Windows\*", @"!\Microsoft\Windows\Defrag\*", @"Contoso\*"], "tasks-remove"));

        Assert.Equal([@"Windows\System32\Tasks\Microsoft\Windows\Defrag\ScheduledDefrag"], result.Files.Where(f => File.Exists(Path.Combine([image.Root, .. f.Split('\\')]))));
        Assert.DoesNotContain(@"Windows\System32\Tasks\Contoso", result.Files);
        Assert.DoesNotContain(@"Windows\System32\Tasks\Microsoft\Windows\Maps", result.Files);
        Assert.DoesNotContain(result.Registry, l => l.Contains("Maps", StringComparison.Ordinal) || l.Contains(maps, StringComparison.Ordinal));
        Assert.Contains(Cache + @"\Maintenance\" + defrag, result.Registry);
        Assert.Contains(Cache + @"\Tree\Microsoft\Windows\Defrag\ScheduledDefrag", result.Registry);
        Assert.Contains("2 éléments retirés.", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void Services_LeaveEveryControlSetAndWarnAboutTheirDependents()
    {
        if (!OfflineImageHarness.Available)
        {
            return;
        }

        using var image = new OfflineImageHarness();
        foreach (var set in new[] { @"NTLIKE_SYSTEM\ControlSet001\Services\", @"NTLIKE_SYSTEM\ControlSet002\Services\" })
        {
            image.AddNumber(set + "DiagTrack", "Type", 16);
            image.AddKeys(set + @"DiagTrack\Parameters");
            image.AddNumber(set + "Spooler", "Type", 272);
            image.AddNumber(set + "Fax", "Type", 16);
            image.AddList(set + "Fax", "DependOnService", "RpcSs", "spooler");
            image.AddKeys(set + @".NET CLR Data\Performance");
            image.AddNumber(set + "Protege", "Type", 1);
            image.AddNumber(set + "Protege", "REFUS", 1);
        }

        var result = image.Run(Step(p => p.Services.Remove = ["*", "!Fax", "Absent"], "services-remove"));

        Assert.Equal(
            [".NET CLR Data", @".NET CLR Data\Performance", "Fax", "Protege"],
            result.Registry.Where(l => l.StartsWith(@"NTLIKE_SYSTEM\ControlSet002\Services\", StringComparison.Ordinal) && !l.Contains('\t'))
                .Select(l => l[@"NTLIKE_SYSTEM\ControlSet002\Services\".Length..]));
        Assert.Contains("AVERTISSEMENT : Sans Spooler, ces services ne démarreront plus : Fax.", result.Output, StringComparison.Ordinal);
        Assert.Contains("AVERTISSEMENT : Protege : Accès refusé", result.Output, StringComparison.Ordinal);
        Assert.Contains("2 éléments retirés.", result.Output, StringComparison.Ordinal);
        Assert.Contains("Motifs sans correspondance : Absent.", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void ADependencyLeavesEveryControlSetAndTheServiceIsNoLongerNamed()
    {
        if (!OfflineImageHarness.Available)
        {
            return;
        }

        using var image = new OfflineImageHarness();
        foreach (var set in new[] { @"NTLIKE_SYSTEM\ControlSet001\Services\", @"NTLIKE_SYSTEM\ControlSet002\Services\" })
        {
            image.AddNumber(set + "Spooler", "Type", 272);
            image.AddNumber(set + "Fax", "Type", 16);
            image.AddList(set + "Fax", "DependOnService", "RpcSs", "spooler");
            image.AddNumber(set + "Seul", "Type", 16);
            image.AddList(set + "Seul", "DependOnService", "Spooler");
        }

        Action<Preset> arrange = p =>
        {
            p.Services.Remove = ["Spooler"];
            p.Services.RemoveDependencies =
            [
                new ServiceDependencyRemoval { Name = "Fax", Dependencies = ["Spooler"] },
                new ServiceDependencyRemoval { Name = "Seul", Dependencies = ["Spooler"] },
                new ServiceDependencyRemoval { Name = "Absent", Dependencies = ["Spooler"] },
            ];
        };
        var result = image.Run(Step(arrange, "services-dependencies"));
        var values = result.Registry.Where(l => l.Contains("DependOnService", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, values.Count);
        Assert.All(values, l => Assert.Contains("Fax", l, StringComparison.Ordinal));
        Assert.All(values, l => Assert.Contains("RpcSs", l, StringComparison.Ordinal));
        Assert.All(values, l => Assert.DoesNotContain("spooler", l, StringComparison.OrdinalIgnoreCase));
        Assert.Contains("Fax ne dépend plus de spooler.", result.Output, StringComparison.Ordinal);
        Assert.Contains("Absent ne dépendait pas de Spooler.", result.Output, StringComparison.Ordinal);

        var cut = Step(arrange, "services-dependencies");
        var scripts = new[] { cut, Step(arrange, "services-remove") }.Select(s => Assert.Single(s.Actions.OfType<PowerShellAction>()).Script).ToList();
        cut.Actions.Clear();
        cut.Actions.Add(new PowerShellAction(string.Join("\n", scripts)));
        result = image.Run(cut);
        Assert.Contains("Retiré : Spooler", result.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("ne démarreront plus", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void DependenciesAreRemovedBeforeTheFilesAndTheServices()
    {
        var preset = new Preset();
        preset.Services.Remove = ["Spooler"];
        preset.Components.RemovePaths = [@"Windows\System32\spoolsv.exe"];
        preset.Services.RemoveDependencies = [new ServiceDependencyRemoval { Name = "Fax", Dependencies = ["Spooler"] }];
        var context = TestContexts.Create(preset);
        var steps = SystemContentPlanner.Remove(context).ToList();
        PlanAssert.WellFormed(steps, context.Issues);
        Assert.Equal(["services-dependencies", "paths-remove", "services-remove"], steps.Select(s => s.Id.Split(':')[1]));
        ScriptChecks.AssertPowerShell51(Assert.Single(steps[0].Actions.OfType<PowerShellAction>()).Script);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EachRemovalHasItsLineInTheReport(bool isBuild)
    {
        if (!OfflineImageHarness.Available)
        {
            return;
        }

        using var image = new OfflineImageHarness();
        image.AddNumber(@"NTLIKE_SYSTEM\ControlSet001\Services\DiagTrack", "Type", 16);
        image.AddNumber(@"NTLIKE_SYSTEM\ControlSet001\Services\Protege", "Type", 1);
        image.AddNumber(@"NTLIKE_SYSTEM\ControlSet001\Services\Protege", "REFUS", 1);

        var result = image.Run(Step(p => p.Services.Remove = ["DiagTrack", "Protege", "Absent"], "services-remove"), wrap: isBuild);

        var lines = result.Output.Split('\n').Select(l => ReportEntry.TryParse(l.Trim())).OfType<ReportEntry>().ToList();
        if (!isBuild)
        {
            Assert.DoesNotContain("##ntlike", result.Output, StringComparison.Ordinal);
            return;
        }

        Assert.Equal(
            [("services", ReportStatus.Removed, "DiagTrack"), ("services", ReportStatus.Refused, "Protege"), ("services", ReportStatus.NotFound, "Absent")],
            lines.Select(e => (e.Section, e.Status, e.Name)));
        Assert.Contains("Accès refusé", lines[1].Detail, StringComparison.Ordinal);
    }

    /// <summary>Au niveau « Natif », rien n'est retiré en dehors de DISM : seule la fusion des fichiers identiques reste.</summary>
    [Fact]
    public void OldApps_StayAtLevelNative()
    {
        var preset = new Preset { Components = { CleanApps = true, Level = RemovalLevel.Native } };
        var effective = EffectiveRemovals.Of(preset);

        Assert.Equal(EffectiveRemovals.OldAppsOption, Assert.Single(effective.Excluded).Name);
        Assert.Contains("appx-optimize", Assert.Single(SystemContentPlanner.CleanApps(TestContexts.Create(effective.Preset))).Id, StringComparison.Ordinal);

        preset.Components.Level = RemovalLevel.KeepUpdates;
        effective = EffectiveRemovals.Of(preset);
        Assert.Empty(effective.Excluded);
        Assert.Equal(2, SystemContentPlanner.CleanApps(TestContexts.Create(effective.Preset)).Count());
    }

    /// <summary>La version d'un ensemble (.msixbundle) et celle de son paquet principal diffèrent : seul le manifeste les relie.</summary>
    [Fact]
    public void OldApps_LeaveOnlyWhatNothingUses()
    {
        if (!OfflineImageHarness.Available)
        {
            return;
        }

        const string apps = @"Program Files\WindowsApps\";
        const string publisher = "8wekyb3d8bbwe";
        using var image = new OfflineImageHarness();
        Bundle("Contoso.News", "2024.1.0.0", "1.5.0.0");
        Bundle("Contoso.News", "2024.2.0.0", "1.6.0.0");
        Registered("Contoso.News", "2024.1.0.0", "Lib_1.0.0.0_x64_");
        Registered("Contoso.News", "2024.2.0.0", "Lib_1.1.0.0_x64_");
        image.AddKeys($@"{Store}\Staged\Contoso.News_{publisher}\Contoso.News_1.5.0.0_x64__{publisher}");
        image.AddFile($@"ProgramData\Microsoft\Windows\AppRepository\Contoso.News_1.5.0.0_x64__{publisher}.xml");

        // Bibliothèque : 1.0 remplacée, 1.1 utilisée, 2.0 plus récente, x86 sans remplaçante.
        foreach (var library in new[] { "Lib_1.0.0.0_x64_", "Lib_1.1.0.0_x64_", "Lib_2.0.0.0_x64_", "Lib_1.0.0.0_x86_" })
        {
            image.AddFile($@"{apps}{library}_{publisher}\AppxManifest.xml");
        }

        // Manifeste illisible, version qu'un utilisateur emploie, application que rien n'inscrit : rien n'est touché.
        image.AddFile($@"{apps}Contoso.Casse_2.0.0.0_neutral_~_{publisher}\AppxMetadata\AppxBundleManifest.xml");
        image.AddFile($@"{apps}Contoso.Casse_1.0.0.0_x64__{publisher}\AppxManifest.xml");
        Registered("Contoso.Casse", "2.0.0.0");
        Bundle("Contoso.User", "3.0.0.0", "3.0.0.0");
        Registered("Contoso.User", "3.0.0.0");
        image.AddFile($@"{apps}Contoso.User_1.0.0.0_x64__{publisher}\AppxManifest.xml");
        image.AddKeys($@"{Store}\S-1-5-21-1\Contoso.User_1.0.0.0_x64__{publisher}");
        image.AddFile($@"{apps}Contoso.Seule_1.0.0.0_x64__{publisher}\AppxManifest.xml");
        image.AddFile(apps + @"Deleted\x");
        var steps = SystemContentPlanner.CleanApps(TestContexts.Create(new Preset { Components = { CleanApps = true } })).ToList();

        var result = image.Run(steps[0]);

        Assert.Equal(
            ["Contoso.News_1.5.0.0_x64_", "Contoso.News_2024.1.0.0_neutral_~", "Lib_1.0.0.0_x64_"],
            result.Output.Split('\n').Where(l => l.StartsWith("Retiré : ", StringComparison.Ordinal)).Select(l => l["Retiré : ".Length..].Trim().Replace("_" + publisher, string.Empty, StringComparison.Ordinal)));
        var left = result.Files.Where(f => f.StartsWith(apps, StringComparison.Ordinal) && f.Count(c => c == '\\') == 2).Select(f => f[apps.Length..].Replace("_" + publisher, string.Empty, StringComparison.Ordinal)).ToList();
        Assert.Equivalent(
            new[]
            {
                "Contoso.News_1.6.0.0_x64_", "Contoso.News_2024.2.0.0_neutral_~", "Lib_1.1.0.0_x64_", "Lib_2.0.0.0_x64_", "Lib_1.0.0.0_x86_", "Contoso.Casse_2.0.0.0_neutral_~",
                "Contoso.Casse_1.0.0.0_x64_", "Contoso.User_3.0.0.0_neutral_~", "Contoso.User_3.0.0.0_x64_", "Contoso.User_1.0.0.0_x64_", "Contoso.Seule_1.0.0.0_x64_", "Deleted",
            },
            left,
            strict: true);
        Assert.DoesNotContain(result.Registry, l => l.Contains("2024.1.0.0", StringComparison.Ordinal) || l.Contains("1.5.0.0", StringComparison.Ordinal));
        Assert.DoesNotContain(result.Files, f => f.EndsWith("1.5.0.0_x64__8wekyb3d8bbwe.xml", StringComparison.Ordinal));
        Assert.Contains(result.Registry, l => l.EndsWith($@"\Applications\Contoso.News_2024.2.0.0_neutral_~_{publisher}", StringComparison.Ordinal));
        Assert.Contains("/Optimize-ProvisionedAppxPackages", Assert.IsType<RunProcessAction>(Assert.Single(steps[1].Actions)).Arguments, StringComparison.Ordinal);
        ScriptChecks.AssertPowerShell51(steps[0].Actions.OfType<PowerShellAction>().Single().Script);

        void Bundle(string name, string version, string main)
        {
            File.WriteAllText(
                image.AddFile($@"{apps}{name}_{version}_neutral_~_{publisher}\AppxMetadata\AppxBundleManifest.xml"),
                $"""<Bundle xmlns="http://schemas.microsoft.com/appx/2013/bundle"><Identity Name="{name}" Version="{version}"/><Packages><Package Type="application" Version="{main}" Architecture="x64" FileName="a.msix"/><Package Type="resource" Version="{main}" ResourceId="split.scale-100" FileName="b.msix"/></Packages></Bundle>""");
            image.AddFile($@"{apps}{name}_{main}_x64__{publisher}\AppxManifest.xml");
        }

        void Registered(string name, string version, string? library = null)
        {
            var key = $@"{Store}\Applications\{name}_{version}_neutral_~_{publisher}";
            image.AddText(key, "Path", $@"%SYSTEMDRIVE%\Program Files\WindowsApps\{name}_{version}_neutral_~_{publisher}\AppxMetadata\AppxBundleManifest.xml");
            if (library is not null)
            {
                image.AddKeys($@"{key}\{library}_{publisher}");
            }
        }
    }

    [Fact]
    public void ProtectedServices_StayWithTheOnesTheyDependOn()
    {
        if (!OfflineImageHarness.Available)
        {
            return;
        }

        using var image = new OfflineImageHarness();
        const string services = @"NTLIKE_SYSTEM\ControlSet001\Services\";
        foreach (var name in new[] { "Spooler", "Contoso", "ContosoBase", "Autre", "DiagTrack" })
        {
            image.AddNumber(services + name, "Type", 16);
        }

        image.AddList(services + "Spooler", "DependOnService", "Contoso");
        image.AddList(services + "Contoso", "DependOnService", "contosobase", "Absent");

        var result = image.Run(ProtectedStep(p =>
        {
            p.Components.Protect = ["printing"];
            p.Services.Remove = ["*"];
        }, "services-remove"));

        Assert.Equal(
            ["Contoso", "ContosoBase", "Spooler"],
            result.Registry.Where(l => l.StartsWith(services, StringComparison.Ordinal) && !l.Contains('\t')).Select(l => l[services.Length..]));
        var kept = Assert.Single(result.Output.Split('\n'), l => l.Contains("Conservé pour l'impression : ", StringComparison.Ordinal));
        Assert.All(new[] { "Spooler", "Contoso", "ContosoBase" }, n => Assert.Contains(n, kept, StringComparison.Ordinal));
        Assert.Contains("2 éléments retirés.", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void KeepUpdates_KeepsTheServicesOfWindowsUpdateAndTheirChain()
    {
        if (!OfflineImageHarness.Available)
        {
            return;
        }

        using var image = new OfflineImageHarness();
        const string services = @"NTLIKE_SYSTEM\ControlSet001\Services\";
        foreach (var name in new[] { "wuauserv", "RpcSs", "DcomLaunch", "LanmanWorkstation" })
        {
            image.AddNumber(services + name, "Type", 32);
        }

        image.AddList(services + "wuauserv", "DependOnService", "rpcss");
        image.AddList(services + "RpcSs", "DependOnService", "DcomLaunch");

        var result = image.Run(ProtectedStep(p =>
        {
            p.Components.Level = RemovalLevel.KeepUpdates;
            p.Services.Remove = ["*"];
        }, "services-remove"));

        Assert.Equal(
            ["DcomLaunch", "RpcSs", "wuauserv"],
            result.Registry.Where(l => l.StartsWith(services, StringComparison.Ordinal) && !l.Contains('\t')).Select(l => l[services.Length..]));
        Assert.Contains("Conservé pour Windows Update : ", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void ProtectedTasks_AreNamedInTheOutput()
    {
        if (!OfflineImageHarness.Available)
        {
            return;
        }

        using var image = new OfflineImageHarness();
        AddTask(image, @"\Microsoft\Windows\Printing\EduPrintProv", "{1}", "Plain");
        AddTask(image, @"\Microsoft\Windows\Maps\MapsUpdateTask", "{2}", "Plain");

        var result = image.Run(ProtectedStep(p =>
        {
            p.Components.Protect = ["printing"];
            p.Components.RemoveTasks = [@"\Microsoft\Windows\*"];
        }, "tasks-remove"));

        Assert.Contains(@"Conservé pour l'impression : \Microsoft\Windows\Printing\EduPrintProv.", result.Output, StringComparison.Ordinal);
        Assert.Contains(result.Registry, l => l == Cache + @"\Tasks\{1}");
        Assert.DoesNotContain(result.Registry, l => l == Cache + @"\Tasks\{2}");
    }

    [Fact]
    public void ProtectedPaths_StayInsideARemovedFolder()
    {
        if (!OfflineImageHarness.Available)
        {
            return;
        }

        using var image = new OfflineImageHarness();
        image.AddFile(@"Windows\System32\spool\drivers\x64\a.dll");
        image.AddFile(@"Windows\System32\speech\b.dll");
        var preset = new Preset { Components = { Protect = ["printing"], RemovePaths = [@"Windows\System32\sp*"] } };

        var result = image.Run(Assert.Single(ComponentPlanner.RemovePaths(TestContexts.Create(EffectiveRemovals.Of(preset).Preset))));

        Assert.Contains(@"Windows\System32\spool\drivers\x64\a.dll", result.Files);
        Assert.DoesNotContain(@"Windows\System32\speech", result.Files);
        Assert.Contains(@"Conservé pour l'impression : Windows\System32\spool.", result.Output.Replace('/', '\\'), StringComparison.Ordinal);
    }

    /// <summary>Le programme, la bibliothèque et le pilote d'un service protégé, et de ceux dont il dépend, restent.</summary>
    [Fact]
    public void ProtectedPaths_KeepTheFilesOfTheProtectedServices()
    {
        if (!OfflineImageHarness.Available)
        {
            return;
        }

        using var image = new OfflineImageHarness();
        const string services = @"NTLIKE_SYSTEM\ControlSet001\Services\";
        image.AddNumber(services + "Spooler", "Type", 272);
        image.AddText(services + "Spooler", "ImagePath", @"%SystemRoot%\System32\spoolsv.exe");
        image.AddList(services + "Spooler", "DependOnService", "RPCSS", "http", "Agent");
        image.AddNumber(services + "RpcSs", "Type", 32);
        image.AddText(services + "RpcSs", "ImagePath", @"%SystemRoot%\System32\svchost.exe -k rpcss -p");
        image.AddText(services + @"RpcSs\Parameters", "ServiceDll", @"%SystemRoot%\System32\rpcss.dll");
        image.AddNumber(services + "HTTP", "Type", 1);
        image.AddText(services + "HTTP", "ImagePath", @"system32\drivers\HTTP.sys");
        image.AddList(services + "HTTP", "DependOnService", "msquic", "Autre");
        image.AddNumber(services + "msquic", "Type", 1);
        image.AddNumber(services + "Autre", "Type", 1);
        image.AddText(services + "Autre", "ImagePath", @"\SystemRoot\System32\drivers\autre.sys");
        image.AddNumber(services + "Agent", "Type", 16);
        image.AddText(services + "Agent", "ImagePath", "\"C:\\Program Files\\Contoso\\agent.exe\" /service");
        image.AddNumber(services + "Fax", "Type", 16);
        image.AddText(services + "Fax", "ImagePath", @"%systemroot%\System32\fxssvc.exe");
        string[] needed =
        [
            @"Program Files\Contoso\agent.exe", @"Windows\System32\drivers\HTTP.sys", @"Windows\System32\drivers\autre.sys", @"Windows\System32\drivers\msquic.sys",
            @"Windows\System32\rpcss.dll", @"Windows\System32\svchost.exe",
        ];
        string[] others = [@"Program Files\Contoso\aide.txt", @"Windows\System32\drivers\usb.sys", @"Windows\System32\fxssvc.exe"];
        Array.ForEach([.. needed, .. others], f => image.AddFile(f));
        var step = ProtectedStep(
            p =>
            {
                p.Components.Protect = ["printing"];
                p.Components.RemovePaths = [@"Program Files\Contoso", @"Windows\System32\drivers", @"Windows\System32\rpcss.dll", @"Windows\System32\svchost.exe", @"Windows\System32\fxssvc.exe"];
            },
            "paths-remove");

        var result = image.Run(step);

        Assert.All(needed, f => Assert.Contains(f, result.Files));
        Assert.All(others, f => Assert.DoesNotContain(f, result.Files));
        var kept = Assert.Single(result.Output.Replace('/', '\\').Split('\n'), l => l.Contains("Conservé pour l'impression : ", StringComparison.Ordinal));
        Assert.All(needed, f => Assert.Contains(f, kept, StringComparison.Ordinal));
        Assert.Equal((2, 1), (step.Actions.Count, step.Finally.Count));
    }

    /// <summary>Le niveau « Mises à jour conservées » garde de même les fichiers de Windows Update.</summary>
    [Fact]
    public void KeepUpdates_KeepsTheFilesOfTheServicesOfWindowsUpdate()
    {
        if (!OfflineImageHarness.Available)
        {
            return;
        }

        using var image = new OfflineImageHarness();
        const string services = @"NTLIKE_SYSTEM\ControlSet001\Services\";
        image.AddNumber(services + "wuauserv", "Type", 32);
        image.AddList(services + "wuauserv", "DependOnService", "rpcss");
        image.AddNumber(services + "RpcSs", "Type", 32);
        image.AddText(services + @"RpcSs\Parameters", "ServiceDll", @"%SystemRoot%\System32\rpcss.dll");
        image.AddFile(@"Windows\System32\rpcss.dll");

        var result = image.Run(ProtectedStep(
            p =>
            {
                p.Components.Level = RemovalLevel.KeepUpdates;
                p.Components.RemovePaths = [@"Windows\System32\rpcss.dll"];
            },
            "paths-remove"));

        Assert.Contains(@"Windows\System32\rpcss.dll", result.Files);
        Assert.Contains("Conservé pour Windows Update : ", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void InboxDrivers_LeaveTheStoreTheInfFolderAndTheDatabase()
    {
        if (!OfflineImageHarness.Available)
        {
            return;
        }

        const string database = @"NTLIKE_DRIVERS\DriverDatabase\";
        const string printer = "prnms009.inf_amd64_0123456789abcdef";
        const string disk = "disk.inf_amd64_fedcba9876543210";
        const string third = "prnhp.inf_amd64_00112233445566aa";
        using var image = new OfflineImageHarness();
        image.AddFile(@"Windows\System32\DriverStore\FileRepository\" + printer + @"\prnms009.inf");
        image.AddFile(@"Windows\System32\DriverStore\FileRepository\" + disk + @"\disk.inf");
        image.AddFile(@"Windows\System32\DriverStore\FileRepository\" + third + @"\prnhp.inf");
        foreach (var file in new[] { "prnms009.inf", "prnms009.pnf", "disk.inf", "oem1.inf", @"fr-FR\prnms009.inf_loc" })
        {
            image.AddFile(@"Windows\INF\" + file);
        }

        image.AddList(database + @"DriverInfFiles\prnms009.inf", string.Empty, printer);
        image.AddList(database + @"DriverInfFiles\disk.inf", string.Empty, disk);
        image.AddList(database + @"DriverInfFiles\oem1.inf", string.Empty, third);
        image.AddKeys(database + @"DriverPackages\" + printer + @"\Configurations", database + @"DriverPackages\" + disk, database + @"DriverPackages\" + third);
        image.AddText(database + @"DeviceIds\PRINTENUM\LocalPrintQueue", "prnms009.inf", "x");
        image.AddText(database + @"DeviceIds\GenDisk", "disk.inf", "x");
        image.AddText(database + @"DeviceIds\GenDisk", "prnms009.inf", "x");
        image.AddText(database + @"DriverFiles\MSXPSINC.GPD", string.Empty, "prnms009.inf");
        image.AddText(database + @"DriverFiles\disk.sys", string.Empty, "disk.inf");

        var context = TestContexts.Create(new Preset { Drivers = { RemoveInboxDrivers = ["*", "!disk.inf"] } });
        var result = image.Run(Assert.Single(DriverPlanner.RemoveInboxDrivers(context)));

        Assert.Equal(
            ["disk.inf", "fr-FR", "oem1.inf"],
            result.Files.Where(f => f.StartsWith(@"Windows\INF\", StringComparison.Ordinal)).Select(f => f[@"Windows\INF\".Length..]));
        Assert.Contains(@"Windows\System32\DriverStore\FileRepository\" + third + @"\prnhp.inf", result.Files);
        Assert.Contains(@"Windows\System32\DriverStore\FileRepository\" + disk, result.Files);
        Assert.DoesNotContain(result.Files.Concat(result.Registry), l => l.Contains("prnms009", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(database + "DeviceIds\\GenDisk\tdisk.inf\tx", result.Registry);
        Assert.DoesNotContain(result.Registry, l => l.StartsWith(database + @"DeviceIds\PRINTENUM", StringComparison.Ordinal));
        Assert.Equal([database + @"DriverFiles\disk.sys"], result.Registry.Where(l => l.StartsWith(database + @"DriverFiles\", StringComparison.Ordinal) && !l.Contains('\t')));
        Assert.Contains(database + @"DriverPackages\" + third, result.Registry);
    }

    [Fact]
    public void HiddenPackages_OnlyTheDesignatedOnesBecomeRemovable()
    {
        if (!OfflineImageHarness.Available)
        {
            return;
        }

        const string copilot = "Microsoft-Copilot-Package~31bf3856ad364e35~amd64~~10.0.26100.1";
        const string foundation = "Microsoft-Windows-Foundation-Package~31bf3856ad364e35~amd64~~10.0.26100.1";
        using var image = new OfflineImageHarness();
        foreach (var package in new[] { copilot, foundation })
        {
            image.AddNumber(Packages + '\\' + package, "Visibility", 2);
            image.AddNumber(Packages + '\\' + package + @"\Owners", package, 0x20070);
        }

        var preset = new Preset { Components = { RemovePackages = ["Microsoft-*", "!*Foundation*"] } };
        var context = TestContexts.Create(preset);
        var step = ComponentPlanner.RemoveComponents(context).First();
        Assert.Contains("packages-unhide", step.Id, StringComparison.Ordinal);

        var result = image.Run(step);

        Assert.Contains($"{Packages}\\{copilot}\tVisibility\t1", result.Registry);
        Assert.DoesNotContain($@"{Packages}\{copilot}\Owners", result.Registry);
        Assert.Contains($"{Packages}\\{foundation}\tVisibility\t2", result.Registry);
        Assert.Contains($@"{Packages}\{foundation}\Owners", result.Registry);

        preset.Components.UnhidePackages = true;
        Assert.DoesNotContain(ComponentPlanner.RemoveComponents(TestContexts.Create(preset)), s => s.Id.Contains("packages-unhide", StringComparison.Ordinal));
    }

    [Fact]
    public void TrimComponentStore_KeepsWhatARunningWindowsNeeds()
    {
        if (!OfflineImageHarness.Available)
        {
            return;
        }

        string[] kept =
        [
            @"Catalogs\a.cat",
            @"Manifests\a.manifest",
            @"amd64_microsoft-windows-servicingstack_31bf3856ad364e35_10.0.26100.6580_none_a\TiWorker.exe",
            @"amd64_microsoft.windows.common-controls_6595b64144ccf1df_6.0.26100.6584_none_b\comctl32.dll",
            @"x86_microsoft.vc90.crt_1fc8b3b9a1e18e3b_9.0.30729.9635_none_c\msvcr90.dll",
        ];
        using var image = new OfflineImageHarness();
        foreach (var file in kept.Append(@"amd64_microsoft-windows-notepad_31bf3856ad364e35_10.0.26100.1_none_d\notepad.exe").Append(@"Backup\x").Append("pending.xml"))
        {
            image.AddFile(@"Windows\WinSxS\" + file);
        }

        var result = image.Run(Assert.Single(SystemContentPlanner.Finish(TestContexts.Create(new Preset { Components = { TrimComponentStore = true } }))));

        Assert.Equal(
            kept.Order(StringComparer.Ordinal),
            result.Files.Where(f => kept.Any(k => f == @"Windows\WinSxS\" + k) || f.Contains("notepad", StringComparison.Ordinal) || f.Contains("Backup", StringComparison.Ordinal)
                || f.Contains("pending", StringComparison.Ordinal)).Select(f => f[@"Windows\WinSxS\".Length..]));
        Assert.Contains("3 éléments retirés, 5 conservés.", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void ExportedScript_RunsTheSameScripts()
    {
        var plan = new PlanBuilder().Build(Everything(), TestContexts.IsoRequest(6));

        var exported = new PowerShellScriptExporter().Export(plan);

        ScriptChecks.AssertPowerShell51(exported);
        foreach (var template in new[] { "SystemApps.ps1", "Tasks.ps1", "Services.ps1", "TrimComponentStore.ps1" })
        {
            var marker = SystemScripts.Template(template).Split('\n')[0].TrimEnd('\r');
            Assert.Contains(marker, exported, StringComparison.Ordinal);
        }
    }

    /// <summary>Tailles et positions de <c>WIN32_FIND_DATAW</c>, <c>FILE_BASIC_INFO</c> et <c>TOKEN_PRIVILEGES</c> (winbase.h, winnt.h).</summary>
    [Fact]
    public void NativeStructures_HaveTheLayoutOfWindows()
    {
        if (!PowerShellHarness.Available)
        {
            return;
        }

        using var ps = new PowerShellHarness();
        var run = ps.RunScript(SystemScripts.Template("Common.ps1") + """

            $flags = [System.Reflection.BindingFlags]'NonPublic'
            $find = [Ntlike.Offline.Files].GetNestedType('FindData', $flags)
            $basic = [Ntlike.Offline.Files].GetNestedType('BasicInfo', $flags)
            $token = [Ntlike.Offline.Registry].GetNestedType('TokenPrivileges', $flags)
            foreach ($type in @($find, $basic, $token)) {
                'R:' + [System.Runtime.InteropServices.Marshal]::SizeOf([type]$type)
            }
            foreach ($field in @('CreationTime', 'ReparseTag', 'Name')) {
                'R:' + [System.Runtime.InteropServices.Marshal]::OffsetOf($find, $field)
            }
            """);

        run.AssertSucceeded();
        Assert.Equal(["592", "40", "16", "4", "36", "44"], run.Results);
    }

    [WindowsFact]
    public void NativeFunctions_RemoveWhatBelongsToTrustedInstaller()
    {
        if (!Elevation.IsElevated())
        {
            return;
        }

        var folder = Directory.CreateTempSubdirectory("ntlike-offline-");
        try
        {
            var script = Path.Combine(folder.FullName, "essai.ps1");
            File.WriteAllText(
                script,
                SystemScripts.Template("Common.ps1") + """

                $ErrorActionPreference = 'Stop'
                $hive = Join-Path $PSScriptRoot 'essai.hiv'
                & reg.exe save 'HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Run' $hive /y | Out-Null
                & reg.exe load 'HKLM\NTLIKE_ESSAI' $hive | Out-Null
                try {
                    [Ntlike.Offline.Registry]::Write('NTLIKE_ESSAI\A\B', 'Nombre', [int]7)
                    [Ntlike.Offline.Registry]::Write('NTLIKE_ESSAI\A\B', 'Liste', [string[]]@('x', 'y'))
                    'R:' + [Ntlike.Offline.Registry]::Read('NTLIKE_ESSAI\A\B', 'Nombre')
                    'R:' + ([Ntlike.Offline.Registry]::Read('NTLIKE_ESSAI\A\B', 'Liste') -join '+')
                    'R:' + ([Ntlike.Offline.Registry]::SubKeys('NTLIKE_ESSAI\A') -join '+')
                    $key = Get-Item 'HKLM:\NTLIKE_ESSAI\A\B'
                    $acl = $key.GetAccessControl()
                    $acl.SetAccessRuleProtection($true, $false)
                    $key.Close()
                    Set-Acl -LiteralPath 'HKLM:\NTLIKE_ESSAI\A\B' -AclObject $acl
                    'R:' + [Ntlike.Offline.Registry]::DeleteKey('NTLIKE_ESSAI\A')
                    'R:' + [Ntlike.Offline.Registry]::Exists('NTLIKE_ESSAI\A')
                }
                finally {
                    [GC]::Collect()
                    & reg.exe unload 'HKLM\NTLIKE_ESSAI' | Out-Null
                }
                $protected = Join-Path $PSScriptRoot 'dossier'
                New-Item -ItemType Directory -Path (Join-Path $protected 'sous') | Out-Null
                Set-Content -LiteralPath (Join-Path $protected 'sous\a.txt') -Value 'x'
                (Get-Item -LiteralPath (Join-Path $protected 'sous\a.txt')).IsReadOnly = $true
                $outside = Join-Path $PSScriptRoot 'ailleurs'
                New-Item -ItemType Directory -Path $outside | Out-Null
                Set-Content -LiteralPath (Join-Path $outside 'b.txt') -Value 'x'
                New-Item -ItemType Junction -Path (Join-Path $protected 'lien') -Value $outside | Out-Null
                & icacls.exe (Join-Path $protected 'sous') /setowner 'NT SERVICE\TrustedInstaller' /T /C /Q | Out-Null
                & icacls.exe (Join-Path $protected 'sous') /inheritance:r /grant 'NT SERVICE\TrustedInstaller:(OI)(CI)F' /C /Q | Out-Null
                'R:' + (Remove-NtlItem -Path $protected)
                'R:' + (Test-Path -LiteralPath $protected)
                'R:' + (Test-Path -LiteralPath (Join-Path $outside 'b.txt'))
                """,
                new UTF8Encoding(true));
            var start = new ProcessStartInfo("powershell.exe", ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            start.Environment.Remove("PSModulePath");
            using var process = Process.Start(start)!;
            var error = process.StandardError.ReadToEndAsync();
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();

            Assert.True(process.ExitCode == 0, output + error.Result);
            Assert.Equal(
                ["R:7", "R:x+y", "R:B", "R:True", "R:False", "R:True", "R:False", "R:True"],
                output.Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith("R:", StringComparison.Ordinal)));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static void AddTask(OfflineImageHarness image, string path, string id, string list)
    {
        image.AddText(Cache + @"\Tree" + path, "Id", id);
        image.AddKeys(Cache + @"\Tasks\" + id, Cache + '\\' + list + '\\' + id);
    }

    private static PlanStep ProtectedStep(Action<Preset> arrange, string name)
    {
        var preset = new Preset();
        arrange(preset);
        return Assert.Single(SystemContentPlanner.Remove(TestContexts.Create(EffectiveRemovals.Of(preset).Preset)), s => s.Id.Contains(name, StringComparison.Ordinal));
    }

    private static PlanStep Step(Action<Preset> arrange, string name)
    {
        var preset = new Preset();
        arrange(preset);
        return Assert.Single(SystemContentPlanner.Remove(TestContexts.Create(preset)), s => s.Id.Contains(name, StringComparison.Ordinal));
    }

    private static Preset Everything() => new()
    {
        Components =
        {
            RemoveSystemApps = ["Microsoft.BioEnrollment*"],
            RemoveTasks = [@"\Microsoft\Windows\Maps\*"],
            TrimComponentStore = true,
        },
        Services = { Remove = ["DiagTrack"] },
        Drivers = { RemoveInboxDrivers = ["prn*.inf"] },
    };
}
