using Ntlike.Core.Components;
using Ntlike.Core.Dism;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Reports;
using Ntlike.Core.Tests.Components;
using Ntlike.Core.Tests.Execution;
using Ntlike.Core.Tests.Media;
using Ntlike.Core.Tests.Media.Usb;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Updates;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Updates;

/// <summary>Plans : éditions, ordre après une langue, image gardée, composants, nettoyage au premier démarrage.</summary>
public class UpdatePlanTests
{
    private const string Pro = @"D:\MAJ\windows11.0-kb5072033-x64_a.msu";
    private const string Old = @"D:\MAJ\windows11.0-kb5043080-x64_b.msu";
    private const string DotNet = @"D:\MAJ\windows11.0-kb5049624-x64-ndp481_c.msu";
    private const string SafeOS = @"D:\MAJ\windows11.0-kb5070001-x64_d.cab";

    private static WimImageInfo Enterprise(int index) => Info(index, 26200, i => { i.Name = "Windows 11 Entreprise"; i.EditionId = "Enterprise"; });

    private static WimImageInfo Info(int index, int build, Action<WimImageInfo> edit)
    {
        var info = TestContexts.Windows11Pro(index, build);
        edit(info);
        return info;
    }

    private static InMemoryPlanInputs Files(params string[] paths) =>
        paths.Aggregate(new InMemoryPlanInputs().AddFile(TestContexts.IsoRequest().SourcePath, 5L << 30), (inputs, path) => inputs.AddFile(path, 700L << 20));

    private static BuildPlan Build(Action<Preset> edit, InMemoryPlanInputs inputs, Action<BuildRequest>? change = null, params WimImageInfo[] images)
    {
        var preset = new Preset { Name = "Poste" };
        edit(preset);
        var known = images.Length == 0 ? [TestContexts.Windows11Pro()] : images;
        var request = TestContexts.IsoRequest([.. known.Select(i => i.Index)]);
        request.KnownImages = [.. known];
        change?.Invoke(request);
        return new PlanBuilder(inputs: inputs).Build(preset, request);
    }

    private static List<string> Titles(BuildPlan plan, string target) => [.. plan.Steps.Where(s => s.TargetLabel == target).Select(s => s.Title)];

    private static List<string> Added(BuildPlan plan, string prefix) =>
        [.. plan.Steps.Where(s => s.Id.Contains(prefix, StringComparison.Ordinal)).SelectMany(s => s.Actions).Where(a => a.Guard is UpdatePackageGuard { IsPreparation: false })
            .SelectMany(a => ((UpdatePackageGuard)a.Guard!).Calls).Select(c => "KB" + c.File.KbNumber)];

    [Fact]
    public void AnUpdateOfOneEdition_GoesToThatEditionAndItsRecovery()
    {
        var plan = Build(
            p =>
            {
                p.BootImage.ServiceWinRE = true;
                p.Updates.Packages =
                [
                    new() { Path = Pro, Kind = UpdateKind.Cumulative, Editions = ["Pro*"] },
                    new() { Path = DotNet, Kind = UpdateKind.DotNet },
                    new() { Path = SafeOS, Kind = UpdateKind.SafeOS, Targets = ImageTargets.WinRE, Editions = ["6"] },
                ];
            },
            Files(Pro, DotNet, SafeOS),
            null,
            Enterprise(3),
            TestContexts.Windows11Pro(6));

        Assert.False(plan.HasErrors, string.Join('\n', plan.Issues.Select(i => i.Message)));
        Assert.Equal(["KB5049624"], Added(plan, "install#3"));
        Assert.Equal(["KB5072033", "KB5049624"], Added(plan, "install#6"));
        Assert.Equal(["install", "install", "winre"], plan.Steps.Where(s => s.Actions.OfType<VerifyUpdatesAction>().Any()).Select(s => s.Id.Split('#')[0]).Order());
        Assert.True(plan.Steps.ToList().FindIndex(s => s.Id.StartsWith("winre", StringComparison.Ordinal) && s.Title.Contains("KB5070001", StringComparison.Ordinal))
            > plan.Steps.ToList().FindIndex(s => s.Id.StartsWith("install#6:mount", StringComparison.Ordinal)));
    }

    /// <summary>Un support qui réunit deux versions n'a qu'un boot.wim, de la plus récente : il ne reçoit pas les mises à jour de l'autre.</summary>
    [Fact]
    public void TheBootImage_OnlyGetsTheUpdatesOfItsVersion()
    {
        const string older = @"D:\MAJ\windows11.0-kb5079999-x64_o.msu", setup = @"D:\MAJ\windows11.0-kb5079998-x64_s.cab";
        BuildPlan Plan(int first, params int[] indexes) => Build(
            p =>
            {
                p.BootImage.Enabled = p.BootImage.ProcessSetup = p.BootImage.ProcessWinPE = true;
                p.Updates.Packages =
                [
                    new() { Path = older, Kind = UpdateKind.Cumulative, Targets = ImageTargets.Install | ImageTargets.Boot, Editions = ["3"] },
                    new() { Path = Pro, Kind = UpdateKind.Cumulative, Targets = ImageTargets.Install | ImageTargets.Boot, Editions = ["6"] },
                    new() { Path = setup, Kind = UpdateKind.SetupDynamicUpdate, Editions = ["3"] },
                ];
            },
            Files(older, Pro, setup),
            r => r.Indexes = indexes.Length == 0 ? r.Indexes : [.. indexes],
            Info(3, first, _ => { }),
            Info(6, 28000, _ => { }));

        var plan = Plan(26200);
        Assert.False(plan.HasErrors, string.Join('\n', plan.Issues.Select(i => i.Message)));
        Assert.Equal(["KB5072033"], Added(plan, "boot#1").Distinct());
        Assert.Equal(["KB5072033"], Added(plan, "boot#2").Distinct());
        Assert.DoesNotContain(plan.Steps, s => s.Title.Contains("point de contrôle", StringComparison.Ordinal) && s.Id.StartsWith("boot", StringComparison.Ordinal));
        Assert.DoesNotContain(plan.Steps, s => s.Id.Contains("setup-du", StringComparison.Ordinal));
        Assert.Contains(plan.Issues, i => i.Code == UpdateIssueCodes.NotApplicable && i.Severity == IssueSeverity.Info && i.Message.Contains("autre version", StringComparison.Ordinal));

        // Seules les éditions traitées comptent.
        Assert.Equal(["KB5072033"], Added(Plan(26200, 6), "boot#2").Distinct());
        Assert.Equal(["KB5079999"], Added(Plan(26200, 3), "boot#2").Distinct());

        // Une seule version : le choix d'une édition ne concerne pas boot.wim.
        Assert.Contains("KB5079999", Added(Plan(28000), "boot#2"));
    }

    /// <summary>Windows 10 Pro et LTSC n'ont pas la même fin de support, mais les mêmes mises à jour.</summary>
    [Fact]
    public void TheBootImage_GetsTheUpdatesOfAnEditionServicedTheSameWay()
    {
        const string update = @"D:\MAJ\windows10.0-kb5066791-x64_a.msu";
        WimImageInfo[] images = [Info(1, 19045, i => i.InstallationType = "Client"), Info(2, 19044, i => (i.EditionId, i.InstallationType) = ("EnterpriseS", "Client"))];
        Assert.Equal(2, UpdateGroup.Of(images).Groups.Count);

        var plan = Build(
            p =>
            {
                p.BootImage.Enabled = p.BootImage.ProcessSetup = true;
                p.Updates.Packages = [new() { Path = update, Kind = UpdateKind.Cumulative, Targets = ImageTargets.Install | ImageTargets.Boot, Editions = ["2"] }];
            },
            Files(update),
            null,
            images);

        Assert.Contains("KB5066791", Added(plan, "boot#2"));
    }

    [Fact]
    public void AComponentThatEnablesAFeature_IsAddedAfterTheCleanup()
    {
        var plan = Build(p => { p.Updates.StartComponentCleanup = true; p.Updates.Components = [WindowsComponent.Wsl]; }, Files());
        var cleanup = plan.Steps.FindIndex(s => s.Id.Contains("updates-cleanup", StringComparison.Ordinal));
        Assert.True(cleanup >= 0 && cleanup < plan.Steps.FindIndex(s => s.Id.Contains("feature-enable", StringComparison.Ordinal)));
        Assert.Contains(plan.Issues, i => i.Code == UpdateIssueCodes.EarlyCleanup);
    }

    [Fact]
    public void AnEditionThatIsNotBuilt_IsTold()
    {
        var plan = Build(p => p.Updates.Packages = [new() { Path = Pro, Editions = ["Education", "6"] }], Files(Pro));
        var issue = Assert.Single(plan.Issues, i => i.Code == UpdateIssueCodes.UnknownEdition);
        Assert.Equal(IssueSeverity.Warning, issue.Severity);
        Assert.Contains("Education", issue.Message);
    }

    [Theory]
    [InlineData("6", true)]
    [InlineData("*", true)]
    [InlineData("professional", true)]
    [InlineData("Prof*", true)]
    [InlineData("7", false)]
    [InlineData("Education", false)]
    [InlineData(" ", true)]
    public void AnEdition_IsAnIndexOrAnIdentifier(string choice, bool matches) =>
        Assert.Equal(matches, EditionSelector.Matches([choice], 6, TestContexts.Windows11Pro()));

    [Fact]
    public void WhatIsAddedAfterTheCumulative_GetsItAgain_OnlyOnce()
    {
        var context = TestContexts.Create(
            new Preset { Updates = { Packages = [new() { Path = Pro, Kind = UpdateKind.Cumulative }, new() { Path = DotNet, Kind = UpdateKind.DotNet }] } }, inputs: Files(Pro, DotNet), info: TestContexts.Windows11Pro());
        _ = UpdatePlanner.IntegrateUpdates(context).ToList();
        Assert.Empty(UpdatePlanner.ReapplyCumulative(context));

        UpdatePlanner.RequestCumulative(context, "langue de-DE");
        UpdatePlanner.RequestCumulative(context, "langue de-DE");
        UpdatePlanner.RequestCumulative(context, "Hyper-V");
        var step = Assert.Single(UpdatePlanner.ReapplyCumulative(context));

        Assert.Contains("langue de-DE", step.Title);
        var guards = step.Actions.Select(a => a.Guard).OfType<UpdatePackageGuard>().ToList();
        Assert.All(guards, g => Assert.False(g.CanSkip));
        Assert.Equal([5072033], guards.Where(g => !g.IsPreparation).SelectMany(g => g.Calls).Select(c => c.File.KbNumber!.Value));
        Assert.Empty(UpdatePlanner.ReapplyCumulative(context));
        Assert.DoesNotContain(context.Issues, i => i.Code == UpdateIssueCodes.CumulativeNeeded);
    }

    [Fact]
    public void WithoutACumulative_AnUpdatedImageIsTold()
    {
        var updated = TestContexts.Create(new Preset(), inputs: Files(), info: Info(6, 26200, i => i.ServicePackBuild = 6584));
        UpdatePlanner.RequestCumulative(updated, "langue de-DE");
        Assert.Empty(UpdatePlanner.ReapplyCumulative(updated));
        Assert.Contains("langue de-DE", Assert.Single(updated.Issues, i => i.Code == UpdateIssueCodes.CumulativeNeeded).Message);
    }

    [Fact]
    public void TheResult_IsReadOnceEverythingIsIntegrated()
    {
        var plan = Build(
            p =>
            {
                p.Updates.StartComponentCleanup = true;
                p.Updates.Packages = [new() { Path = Pro, Kind = UpdateKind.Cumulative }];
            },
            Files(Pro),
            null,
            Info(6, 26100, i => i.ServicePackBuild = 6584));
        var steps = plan.Steps.ToList();
        var verify = steps.FindIndex(s => s.Actions.OfType<VerifyUpdatesAction>().Any());
        Assert.True(verify > steps.FindIndex(s => s.Title.StartsWith("Nettoyage du magasin", StringComparison.Ordinal)));
        Assert.Equal([5072033], steps[verify].Actions.OfType<VerifyUpdatesAction>().Single().Expected.Select(f => f.KbNumber!.Value));
        Assert.Equal(6584, steps[verify].Actions.OfType<VerifyUpdatesAction>().Single().RevisionBefore);
        Assert.DoesNotContain(Build(_ => { }, Files()).Steps, s => s.Actions.OfType<VerifyUpdatesAction>().Any());
    }

    [Fact]
    public void AKeptImage_IsMadeThenUsed_AndTheRestIsStillDone()
    {
        void Edit(Preset p)
        {
            p.Updates.KeepServicedImage = true;
            p.Updates.Packages = [new() { Path = Pro, Kind = UpdateKind.Cumulative }];
            p.Drivers.Sources = [new() { Path = @"D:\Pilotes" }];
            p.Drivers.Hardware = [@"D:\pc.materiel.json"];
            p.Updates.Components = [WindowsComponent.Terminal];
        }

        static string Inf(string architecture) => $"[Version]\r\nSignature=\"$WINDOWS NT$\"\r\nClass=Net\r\n[Manufacturer]\r\nx=x,{architecture}\r\n[x.{architecture}]\r\n";
        static string Hardware(string id) => new Ntlike.Core.Drivers.Hardware.HardwareList { Computers = [new() { Name = "PC", Devices = [new() { Name = "Carte", HardwareIds = [id] }] }] }.ToJson();
        InMemoryPlanInputs Inputs(params string[] more) => Files([Pro, @"D:\Pilotes\a.inf", .. more]).AddText(@"D:\pc.materiel.json", Hardware(@"PCI\VEN_1234&DEV_0001"));
        string File(BuildPlan plan) => plan.Steps.Single(s => s.Id.Contains("serviced-image.keep", StringComparison.Ordinal))
            .Actions.OfType<PowerShellAction>().Select(a => System.Text.RegularExpressions.Regex.Match(a.Script, @"poste-6-[0-9a-f]{32}")).First(m => m.Success).Value;

        var first = Build(Edit, Inputs());
        var name = File(first);
        Assert.Contains(first.Steps, s => s.Commits is not null);

        // Même contenu un autre jour, dans un autre espace de travail : même image. Une autre mise à jour ou un autre retrait en font une autre.
        Assert.Equal(name, File(Build(Edit, Inputs(), r => { r.Timestamp = r.Timestamp!.Value.AddDays(3); r.WorkspaceRoot = @"E:\Autre"; })));
        Assert.Equal(name, File(Build(p => { Edit(p); p.Updates.Components = []; p.Services.Changes = [new() { Name = "DiagTrack" }]; }, Inputs())));
        Assert.NotEqual(name, File(Build(Edit, Inputs().AddFile(Pro, 701L << 20))));
        Assert.NotEqual(name, File(Build(p => { Edit(p); p.Components.RemoveAppx = ["Microsoft.BingNews"]; }, Inputs())));
        Assert.NotEqual(name, File(Build(Edit, Inputs().AddFile(@"D:\Pilotes\a.sys", 40_000))));

        // Un pilote d'une autre architecture est laissé de côté : celui qui reste est donné à DISM par son .inf, sans ses autres fichiers.
        InMemoryPlanInputs Mixed() => Inputs().AddText(@"D:\Pilotes\a.inf", Inf("NTamd64")).AddText(@"D:\Pilotes\b.inf", Inf("NTarm64")).AddFile(@"D:\Pilotes\a.sys", 40_000);
        var mixed = Build(Edit, Mixed());
        Assert.Contains(mixed.Steps.SelectMany(s => s.Actions).OfType<RunProcessAction>(), a => a.Arguments.Contains(@"Pilotes\a.inf", StringComparison.Ordinal));
        Assert.Equal(File(mixed), File(Build(Edit, Mixed())));
        Assert.NotEqual(File(mixed), File(Build(Edit, Mixed().AddFile(@"D:\Pilotes\a.sys", 40_001))));

        var second = Build(Edit, Inputs($@"C:\NTLike\Images\Gardees\{name}.wim"));
        Assert.Contains("déjà mise à jour", Assert.Single(second.Issues, i => i.Code == UpdateIssueCodes.ServicedImageUsed).Message);
        Assert.Empty(Added(second, "install#6"));
        var steps = second.Steps.ToList();
        var restore = steps.FindIndex(s => s.Id.Contains("install.serviced", StringComparison.Ordinal));
        Assert.True(restore >= 0 && restore < steps.FindIndex(s => s.OpensScope is not null));
        Assert.Contains(name, Assert.Single(steps[restore].Actions.OfType<RunProcessAction>()).Arguments);

        // Le contrôle du matériel se fait quand même, et un autre PC dans la liste ne refait pas l'image.
        Assert.IsType<Ntlike.Core.Drivers.VerifyDriversAction>(Assert.Single(Assert.Single(steps, s => s.Phase == PlanPhase.Drivers).Actions));
        Assert.Equal(name, File(Build(Edit, Inputs().AddText(@"D:\pc.materiel.json", Hardware(@"PCI\VEN_1234&DEV_0002")))));
        Assert.Contains(steps, s => s.Actions.OfType<ProvisionComponentAction>().Any());
        Assert.True(steps.Count < first.Steps.Count);
        Assert.Empty(PlanAssertIds(second));
    }

    private static IEnumerable<string> PlanAssertIds(BuildPlan plan) => plan.Steps.GroupBy(s => s.Id).Where(g => g.Count() > 1).Select(g => g.Key);

    private static void Kept(Preset p)
    {
        p.Updates.KeepServicedImage = true;
        p.Updates.Packages = [new() { Path = Pro, Kind = UpdateKind.Cumulative }];
    }

    private static string KeptName(BuildPlan plan) => plan.Steps.SelectMany(s => s.Actions).OfType<PowerShellAction>()
        .Select(a => System.Text.RegularExpressions.Regex.Match(a.Script, @"poste-6-[0-9a-f]{32}")).First(m => m.Success).Value;

    [Fact]
    public void ACommandThatChangesTheSource_MakesAnotherKeptImage()
    {
        const string script = @"D:\Scripts\image.ps1";
        InMemoryPlanInputs Inputs(long image = 5, string text = @"Copy-Item 'D:\Entreprise\pilote.wim' $env:NTLIKE_MEDIA") =>
            Files(Pro).AddFile(@"D:\Entreprise\install.wim", image << 30).AddFile(@"D:\Entreprise\pilote.wim", image << 20).AddText(script, text);
        string Name(InMemoryPlanInputs inputs, BuildStage stage, string content, string? path = null) =>
            KeptName(Build(p => { Kept(p); p.Commands.Add(new() { Stage = stage, Content = content, Path = path }); }, inputs));

        var none = KeptName(Build(Kept, Inputs()));
        const string copy = @"Copy-Item D:\Entreprise\install.wim {media}\sources\install.wim";
        var before = Name(Inputs(), BuildStage.BeforeBuild, copy);
        var ready = Name(Inputs(), BuildStage.SourceReady, copy);

        Assert.Equal(4, new[] { none, before, ready, Name(Inputs(), BuildStage.SourceReady, copy.Replace("Entreprise", "Autre", StringComparison.Ordinal)) }.Distinct().Count());
        Assert.Equal(ready, Name(Inputs(), BuildStage.SourceReady, copy));
        Assert.NotEqual(ready, Name(Inputs(6), BuildStage.SourceReady, copy));
        Assert.Equal(none, Name(Inputs(), BuildStage.AfterBuild, copy));

        var file = Name(Inputs(), BuildStage.SourceReady, string.Empty, script);
        Assert.NotEqual(file, Name(Inputs(6), BuildStage.SourceReady, string.Empty, script));
        Assert.NotEqual(file, Name(Inputs(text: "exit 0"), BuildStage.SourceReady, string.Empty, script));
    }

    [Fact]
    public void AnotherProductKey_MakesAnotherKeptImage()
    {
        string Name(string? key) => KeptName(Build(p => { Kept(p); p.Settings.ProductKey = key; }, Files(Pro)));
        var first = Name("BCDFG-HJKMP-QRTVW-XY234-6789B");
        Assert.Equal(3, new[] { first, Name("BCDFG-HJKMP-QRTVW-XY234-6789C"), Name(null) }.Distinct().Count());
        Assert.Equal(first, Name("bcdfg-hjkmp-qrtvw-xy234-6789b"));
    }

    [Fact]
    public void AKeptImage_DoesNotSpareTheSetupUpdateOfTheMedia()
    {
        const string setup = @"D:\MAJ\windows11.0-kb5070002-x64_s.cab";
        void Edit(Preset p)
        {
            Kept(p);
            p.Updates.Packages.Add(new() { Path = setup, Kind = UpdateKind.SetupDynamicUpdate });
        }

        var name = KeptName(Build(Edit, Files(Pro, setup)));
        Assert.Equal(name, KeptName(Build(Kept, Files(Pro, setup))));
        var second = Build(Edit, Files(Pro, setup, $@"C:\NTLike\Images\Gardees\{name}.wim"));
        Assert.Contains(second.Issues, i => i.Code == UpdateIssueCodes.ServicedImageUsed);
        Assert.Single(second.Steps, s => s.Id.Contains("setup-du", StringComparison.Ordinal));
        Assert.Empty(Added(second, "install#6"));
    }

    /// <summary>La construction interrompue a gardé l'image elle-même : la reprise retrouve son plan, et ce qu'elle a fini.</summary>
    [Fact]
    public async Task ABuildThatKeptItsImage_IsStillResumed()
    {
        var first = Build(Kept, Files(Pro));
        var journal = BuildJournal.For(first);
        var done = first.Steps.FindIndex(s => s.Id.Contains("serviced-image.keep", StringComparison.Ordinal));
        journal.Steps.Take(done + 1).ToList().ForEach(s => s.State = JournalStepState.Succeeded);
        journal.Steps[done + 1].State = JournalStepState.Running;
        journal.State = BuildState.Failed;
        var file = $@"C:\NTLike\Images\Gardees\{KeptName(first)}.wim";

        var again = Build(Kept, Files(Pro, file), journal.Continue);
        var resume = await BuildResume.AnalyzeAsync(journal, again, new InMemoryFileSystem(), new FakeDismService(), DefaultToolLocator.Instance);

        Assert.Equal(first.Steps.Select(s => s.Id), again.Steps.Select(s => s.Id));
        Assert.Equal((done + 1, 0), (resume.KeptSteps, resume.RedoneSteps));
        Assert.Contains(Build(Kept, Files(Pro, file)).Issues, i => i.Code == UpdateIssueCodes.ServicedImageUsed);

        // Repartie d'une image gardée, elle y repart encore.
        var second = Build(Kept, Files(Pro, file));
        var resumed = Build(Kept, Files(Pro, file), BuildJournal.For(second).Continue);
        Assert.Equal(second.Steps.Select(s => s.Id), resumed.Steps.Select(s => s.Id));
    }

    [Fact]
    public void OtherEditions_AreRebuiltAroundTheKeptOne()
    {
        void Edit(Preset p)
        {
            p.Updates.KeepServicedImage = true;
            p.Updates.Packages = [new() { Path = Pro, Kind = UpdateKind.Cumulative }];
        }

        WimImageInfo[] images = [Enterprise(1), TestContexts.Windows11Pro(2)];
        void Second(BuildRequest r) => r.Indexes = [2];
        var name = Build(Edit, Files(Pro), Second, images).Steps.SelectMany(s => s.Actions).OfType<PowerShellAction>()
            .Select(a => System.Text.RegularExpressions.Regex.Match(a.Script, @"poste-2-[0-9a-f]{32}")).First(m => m.Success).Value;
        var plan = Build(Edit, Files(Pro, $@"C:\NTLike\Images\Gardees\{name}.wim"), Second, images);
        var exports = plan.Steps.Single(s => s.Id.Contains("install.serviced", StringComparison.Ordinal)).Actions.OfType<RunProcessAction>().Select(a => a.Arguments).ToList();
        Assert.Equal(2, exports.Count);
        Assert.Contains("/SourceIndex:1", exports[0]);
        Assert.DoesNotContain(name, exports[0]);
        Assert.Contains(name, exports[1]);
    }

    [Fact]
    public void ASourceChangedInPlace_IsNotKept()
    {
        var preset = new Preset { Updates = { KeepServicedImage = true, Packages = [new() { Path = Pro }] } };
        var request = TestContexts.WimRequest(indexes: 6);
        request.KnownImages = [TestContexts.Windows11Pro()];
        var plan = new PlanBuilder(inputs: Files(Pro)).Build(preset, request);
        Assert.Contains("modifiée sur place", Assert.Single(plan.Issues, i => i.Code == UpdateIssueCodes.ServicedImageUnavailable).Message);
        Assert.DoesNotContain(plan.Steps, s => s.Id.Contains("serviced", StringComparison.Ordinal));
    }

    [Fact]
    public void Components_AreChosenOneByOne()
    {
        Assert.Empty(new Preset().Updates.Components);
        var nothing = Build(_ => { }, Files());
        Assert.DoesNotContain(nothing.Steps, s => s.Actions.Exists(a => a is ProvisionComponentAction or UpdateDefenderAction));

        var plan = Build(
            p =>
            {
                p.Updates.Components = [WindowsComponent.Terminal, WindowsComponent.PowerShell, WindowsComponent.Wsl];
                p.Updates.Defender = new DefenderUpdateOptions { InImage = true, AtFirstStart = true };
            },
            Files());

        Assert.False(plan.HasErrors, string.Join('\n', plan.Issues.Select(i => i.Message)));
        Assert.Equal("Microsoft.WindowsTerminal", Assert.Single(plan.Steps.SelectMany(s => s.Actions).OfType<ProvisionComponentAction>()).Download.PackageId);
        var defender = Assert.Single(plan.Steps, s => s.Actions.OfType<UpdateDefenderAction>().Any());
        Assert.Equal(FailurePolicy.Continue, defender.OnFailure);
        Assert.Contains(plan.Steps.DismArguments(), a => a.Contains("VirtualMachinePlatform", StringComparison.Ordinal));
        var firstStart = string.Join('\n', plan.Steps.SelectMany(s => s.Actions).OfType<WriteTextFileAction>().Select(a => a.Content));
        Assert.Contains("Microsoft.PowerShell", firstStart);
        Assert.Contains("Microsoft.WSL", firstStart);
        Assert.Contains("Définitions de Microsoft Defender", firstStart);
        Assert.DoesNotContain(plan.Issues, i => i.Code == Ntlike.Core.PostSetup.PostSetupIssueCodes.ExeWithoutArguments);
        Assert.DoesNotContain("Microsoft.WindowsTerminal", firstStart);
    }

    /// <summary>Le programme de l'application Sécurité Windows n'est pas un paquet de DISM : copié dans chaque édition voulue, lancé au premier démarrage.</summary>
    [Fact]
    public void TheWindowsSecurityInstaller_RunsAtTheFirstStart()
    {
        const string setup = @"D:\MAJ\securityhealthsetup_ee65.exe";
        var plan = Build(
            p => p.Updates.Packages = [new() { Path = setup, Editions = ["6"] }],
            Files(setup),
            images: [TestContexts.Windows11Pro(), TestContexts.Windows11Pro(7)]);

        Assert.False(plan.HasErrors, string.Join('\n', plan.Issues.Select(i => i.Message)));
        Assert.DoesNotContain(plan.Steps.DismArguments(), a => a.Contains("/Add-Package", StringComparison.Ordinal));
        Assert.StartsWith("install#6:", Assert.Single(plan.Steps, s => s.Actions.OfType<CopyAction>().Any(a => a.Source == setup)).Id);
        Assert.Contains(plan.Steps.SelectMany(s => s.Actions).OfType<WriteTextFileAction>(), a => a.Content.Contains("securityhealthsetup_ee65.exe", StringComparison.Ordinal));
    }

    [Fact]
    public void AnApplication_IsRefusedOnAnOldWindows_AndAMissingKitStopsTheBuild()
    {
        var plan = Build(
            p =>
            {
                p.Updates.Components = [WindowsComponent.AppInstaller];
                p.Updates.Defender = new DefenderUpdateOptions { InImage = true, Kit = @"D:\absent.zip" };
            },
            Files(),
            null,
            Info(6, 14393, i => i.Name = "Windows 10 Enterprise LTSB"));
        Assert.Contains(plan.Issues, i => i.Code == UpdateIssueCodes.ComponentUnavailable);
        Assert.Contains(plan.Issues, i => i.Code == UpdateIssueCodes.DefenderKit && i.Severity == IssueSeverity.Error);
    }

    [Fact]
    public void ResetBase_CanBeLeftToTheComputer()
    {
        ScriptChecks.AssertPowerShell40(FirstStartUpdates.Script());
        var plan = Build(p => p.Updates.ResetBaseAtFirstStart = true, Files());
        Assert.DoesNotContain(plan.Steps.DismArguments(), a => a.Contains("/ResetBase", StringComparison.Ordinal));
        Assert.Contains(FirstStartUpdates.Label, plan.Steps.SelectMany(s => s.Actions).OfType<WriteTextFileAction>().First(a => a.Path.EndsWith("PostSetup.ps1", StringComparison.Ordinal)).Content);
        var context = TestContexts.Create(new Preset { Updates = { ResetBaseAtFirstStart = true } });
        FirstStartUpdates.Contribute(context);
        var script = Assert.Single(context.Contributions.SetupCompleteHooks).PowerShell;
        ScriptChecks.AssertPowerShell40(script);
        Assert.Contains("/StartComponentCleanup /ResetBase'", script);
    }

    /// <summary>Le vrai script de la tâche, avec un poste simulé : il se retire quand DISM a réussi, et abandonne après cinq essais.</summary>
    [UnixPowerShellTheory]
    [InlineData("0", false, 1, true, "Terminé.")]
    [InlineData("5", false, 1, false, "Échec (0x00000005)")]
    [InlineData("5", false, 6, true, "Abandon après cinq essais.")]
    [InlineData("0", true, 1, false, "Redémarrage en attente")]
    public void TheTask_StopsWhenTheCleanupIsDone(string exitCode, bool pending, int runs, bool removed, string text)
    {
        using var folder = new TempDirectory();
        var log = Path.Combine(folder.FullName, "ResetBase.log");
        var system = Path.Combine(folder.FullName, "System32");
        Directory.CreateDirectory(system);
        var dism = Path.Combine(system, "dism.exe");
        File.WriteAllText(dism, $"#!/bin/sh\necho \"$@\" >> '{folder.FullName}/appels'\nexit {exitCode}\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(dism, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        var script = FirstStartUpdates.Script().Replace("@LOG@", log, StringComparison.Ordinal).Replace("exit 0", "return", StringComparison.Ordinal);
        var result = PwshRunner.Run(
            $$"""
            $env:SystemRoot = '{{folder.FullName}}'
            $global:tries = 0
            $global:removed = 0
            function Get-ItemProperty { param($LiteralPath, $Name, $ErrorAction) if ($LiteralPath -like '*Setup') { [pscustomobject]@{ SystemSetupInProgress = 0; OOBEInProgress = 0 } } else { [pscustomobject]@{ Tries = $global:tries } } }
            function Test-Path { param($LiteralPath) if ($LiteralPath -like '*RebootPending') { ${{(pending ? "true" : "false")}} } else { $true } }
            function New-Item { param($Path, [switch]$Force) }
            function New-ItemProperty { param($LiteralPath, $Name, $Value, $PropertyType, [switch]$Force) $global:tries = $Value }
            function Unregister-ScheduledTask { param($TaskPath, $TaskName, [switch]$Confirm, $ErrorAction) $global:removed++ }
            function Remove-Item { param($LiteralPath, [switch]$Recurse, [switch]$Force, $ErrorAction) }
            $task = {
            {{script}}
            }
            for ($i = 0; $i -lt {{runs}}; $i++) { & $task }
            "retirée=$global:removed"
            """);
        Assert.True(result.Succeeded, result.Output);
        Assert.Contains(removed ? "retirée=1" : "retirée=0", result.Output);
        Assert.Contains(text, File.ReadAllText(log));
        Assert.Equal(pending ? 0 : Math.Min(runs, 5), File.Exists(folder.FullName + "/appels") ? File.ReadAllLines(folder.FullName + "/appels").Length : 0);
    }
}
