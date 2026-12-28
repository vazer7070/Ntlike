using System.Security.Cryptography.X509Certificates;
using System.Text;
using Ntlike.Core.Drivers;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.Components;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Drivers;

public class DriverPlannerTests
{
    private static readonly string X64 = InfParserTests.ContosoNet;
    private static readonly string X86 = InfParserTests.LegacyInf();

    private static string AddDriver(string path, string mount = "Install", bool recurse = false, bool forceUnsigned = false) =>
        $@"/Image:""C:\NTLike\Mount\{mount}"" /Add-Driver /Driver:""{path}"""
        + (recurse ? " /Recurse" : string.Empty)
        + (forceUnsigned ? " /ForceUnsigned" : string.Empty);

    private static Preset Drivers(params DriverSource[] sources)
    {
        var preset = new Preset();
        preset.Drivers.Sources = sources.ToList();
        return preset;
    }

    /// <summary>Contexte install.wim x64 ; l'architecture n'est « connue » (filtrage actif) que si <paramref name="knownX64"/>.</summary>
    private static PlanContext Context(
        Preset preset,
        IPlanInputs? inputs,
        bool knownX64 = true,
        ImageTargetKind kind = ImageTargetKind.Install,
        ImageArchitecture architecture = ImageArchitecture.Amd64,
        BuildRequest? request = null)
    {
        request ??= TestContexts.IsoRequest(1);
        if (knownX64)
        {
            request.KnownImages = [TestContexts.Windows11Pro(1, 26100)];
        }

        return TestContexts.Create(preset, request, kind, architecture: architecture, build: kind == ImageTargetKind.Install ? 26100 : null, inputs: inputs);
    }

    private static readonly Lazy<X509Certificate2> Signer = new(() => TestCatalog.Certificate("Contoso"));

    /// <summary>Pilotes signés : le catalogue de chaque dossier couvre ses .inf.</summary>
    private static InMemoryPlanInputs Infs(params (string Path, string Content)[] files)
    {
        var inputs = new InMemoryPlanInputs();
        foreach (var (path, content) in files)
        {
            inputs.AddText(path, content, path.Contains("utf16", StringComparison.OrdinalIgnoreCase) ? Encoding.Unicode : null);
        }

        foreach (var folder in files.GroupBy(f => WinPath.GetDirectoryName(f.Path)!, StringComparer.OrdinalIgnoreCase))
        {
            var catalog = TestCatalog.Build(Signer.Value, folder.Select(f => inputs.TryReadBytes(f.Path)!));
            inputs.AddBytes(WinPath.Combine(folder.Key, "contoso.cat"), catalog).AddBytes(WinPath.Combine(folder.Key, "legacy.cat"), catalog);
        }

        return inputs;
    }

    [Theory]
    [InlineData(@"D:\", @"D:\Net", @"D:\S")]
    [InlineData(@"\\nas\pilotes\", @"\\nas\pilotes\Net", @"\\nas\pilotes\S")]
    public void Cover_keeps_the_first_letter_of_each_directory_at_the_root(string root, string network, string storage)
    {
        var skipped = new HashSet<string>([root + "old.inf"], StringComparer.OrdinalIgnoreCase);
        var infs = new[] { root + "old.inf", network + @"\ethernet.inf", storage + @"\disque.inf" };

        Assert.Equal([(network, true, false), (storage, true, false)], DriverPlanner.Cover(root, infs, skipped, recurse: true));
    }

    [Fact]
    public void Folder_WithoutArchitectureConflict_IsAddedWithOneRecursiveCommand()
    {
        var context = Context(
            Drivers(new DriverSource { Path = @"D:\Drivers\" }),
            Infs((@"D:\Drivers\Net\contoso.inf", X64), (@"D:\Drivers\Storage\utf16-storage.inf", X64)));

        var step = Assert.Single(DriverPlanner.AddDrivers(context));

        Assert.Equal("install#1:drivers-add:001", step.Id);
        Assert.Equal(@"Pilotes : D:\Drivers", step.Title);
        Assert.Equal(PlanPhase.Drivers, step.Phase);
        Assert.True(step.IsLongRunning);
        Assert.Equal([AddDriver(@"D:\Drivers", recurse: true)], new[] { step }.DismArguments());
        Assert.Equal(
            @"dism.exe /Image:""C:\NTLike\Mount\Install"" /Add-Driver /Driver:""D:\Drivers"" /Recurse" + ComponentPlannerTests.Tail,
            step.CommandLines().Single());
        Assert.Empty(context.Issues);
    }

    [Fact]
    public void SingleInf_IsAddedWithoutRecurse_AndTheLabelNamesTheStep()
    {
        var context = Context(
            Drivers(new DriverSource { Path = @"D:\Drivers\Net\contoso.inf", Label = "Contoso Laptop 15" }),
            Infs((@"D:\Drivers\Net\contoso.inf", X64)));

        var step = Assert.Single(DriverPlanner.AddDrivers(context));

        Assert.Equal("Pilotes : Contoso Laptop 15", step.Title);
        Assert.Equal([AddDriver(@"D:\Drivers\Net\contoso.inf")], new[] { step }.DismArguments());
    }

    [Fact]
    public void ArchitectureMismatch_CommandsCoverOnlyTheKeptDrivers()
    {
        var context = Context(
            Drivers(new DriverSource { Path = @"D:\Drivers" }),
            Infs(
                (@"D:\Drivers\root.inf", X64),
                (@"D:\Drivers\Common\a.inf", X64),
                (@"D:\Drivers\Common\b.inf", X86),
                (@"D:\Drivers\x64\Net\e1.inf", X64),
                (@"D:\Drivers\x64\Storage\s1.inf", X64),
                (@"D:\Drivers\x86\net.inf", X86)));

        var step = Assert.Single(DriverPlanner.AddDrivers(context));

        Assert.Equal(
            [AddDriver(@"D:\Drivers"), AddDriver(@"D:\Drivers\Common\a.inf"), AddDriver(@"D:\Drivers\x64", recurse: true)],
            new[] { step }.DismArguments());
        var warning = Assert.Single(context.Issues);
        Assert.Equal(DriverIssueCodes.ArchitectureSkipped, warning.Code);
        Assert.Equal(IssueSeverity.Warning, warning.Severity);
        Assert.Equal("drivers.sources[0]", warning.Path);
        Assert.Contains("2 pilotes ignorés pour install.wim (x64)", warning.Message, StringComparison.Ordinal);
        Assert.Contains("b.inf (x86), net.inf (x86)", warning.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void ArchitectureMismatch_ListsAtMostTenSkippedDrivers()
    {
        var files = Enumerable.Range(1, 12).Select(i => ($@"D:\Drivers\x86\d{i:D2}.inf", X86)).Append((@"D:\Drivers\x64\ok.inf", X64)).ToArray();
        var context = Context(Drivers(new DriverSource { Path = @"D:\Drivers" }), Infs(files));

        var step = Assert.Single(DriverPlanner.AddDrivers(context));

        Assert.Equal([AddDriver(@"D:\Drivers\x64", recurse: true)], new[] { step }.DismArguments());
        var warning = Assert.Single(context.Issues, i => i.Code == DriverIssueCodes.ArchitectureSkipped);
        Assert.Contains("d10.inf (x86) … et 2 autres.", warning.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("d11.inf", warning.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void ArchitectureFilter_NeedsAKnownArchitectureAndCanBeDisabled()
    {
        var inputs = Infs((@"D:\Drivers\x64.inf", X64), (@"D:\Drivers\x86.inf", X86));
        var unknown = Context(Drivers(new DriverSource { Path = @"D:\Drivers" }), inputs, knownX64: false);
        var disabledPreset = Drivers(new DriverSource { Path = @"D:\Drivers" });
        disabledPreset.Drivers.SkipArchitectureMismatch = false;
        var disabled = Context(disabledPreset, inputs);

        Assert.Equal([AddDriver(@"D:\Drivers", recurse: true)], DriverPlanner.AddDrivers(unknown).DismArguments());
        Assert.Equal([AddDriver(@"D:\Drivers", recurse: true)], DriverPlanner.AddDrivers(disabled).DismArguments());
        Assert.Empty(unknown.Issues);
        Assert.Empty(disabled.Issues);
    }

    [Fact]
    public void AllDriversSkipped_IgnoresTheSource()
    {
        var context = Context(Drivers(new DriverSource { Path = @"D:\Drivers\x86" }), Infs((@"D:\Drivers\x86\net.inf", X86)));

        Assert.Empty(DriverPlanner.AddDrivers(context));
        Assert.Contains(context.Issues, i => i.Code == DriverIssueCodes.ArchitectureSkipped);
        Assert.Contains(context.Issues, i => i is { Code: DriverIssueCodes.AllSkipped, Severity: IssueSeverity.Warning });
    }

    [Fact]
    public void UnreadableInf_IsKeptAndReported()
    {
        var inputs = Infs((@"D:\Drivers\good.inf", X64));
        inputs.AddBytes(@"D:\Drivers\bad.inf", []);
        var context = Context(Drivers(new DriverSource { Path = @"D:\Drivers", Recurse = false }), inputs);

        Assert.Equal([AddDriver(@"D:\Drivers")], DriverPlanner.AddDrivers(context).DismArguments());
        var warning = Assert.Single(context.Issues);
        Assert.Equal(DriverIssueCodes.InfUnreadable, warning.Code);
        Assert.Contains(@"D:\Drivers\bad.inf", warning.Message, StringComparison.Ordinal);
        Assert.Contains("fichier illisible ou vide", warning.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void NonRecursiveFolder_OnlyConsidersItsOwnInfFiles()
    {
        var context = Context(
            Drivers(new DriverSource { Path = @"D:\Drivers", Recurse = false }),
            Infs((@"D:\Drivers\a.inf", X64), (@"D:\Drivers\b.inf", X86), (@"D:\Drivers\Sub\c.inf", X86)));

        Assert.Equal([AddDriver(@"D:\Drivers\a.inf")], DriverPlanner.AddDrivers(context).DismArguments());
        Assert.Contains("1 pilote ignoré", Assert.Single(context.Issues).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Cover_AddsCleanSubtreesAsAWholeAndTheRestFileByFile()
    {
        var infs = new[] { @"D:\D\x\y\z\1.inf", @"D:\D\x\y\2.inf", @"D:\D\x\w\3.inf", @"D:\D\x\w\deep\4.inf" };
        var skipped = new HashSet<string>([@"D:\D\x\y\z\1.inf"], StringComparer.OrdinalIgnoreCase);

        var cover = DriverPlanner.Cover(@"D:\D\", infs, skipped, recurse: true);

        Assert.Equal([(@"D:\D\x\w", true, false), (@"D:\D\x\y", false, false)], cover);
        Assert.Equal([(@"D:\D", true, false)], DriverPlanner.Cover(@"D:\D", infs, new HashSet<string>(), recurse: true));
    }

    [Fact]
    public void Cover_WithoutRecursionListsTheKeptFilesOfTheFolder()
    {
        var infs = new[] { @"D:\D\a.inf", @"D:\D\b.inf", @"D:\D\c.inf", @"D:\D\sub\d.inf" };
        var skipped = new HashSet<string>([@"D:\D\b.inf"], StringComparer.OrdinalIgnoreCase);

        Assert.Equal([(@"D:\D\a.inf", false, true), (@"D:\D\c.inf", false, true)], DriverPlanner.Cover(@"D:\D", infs, skipped, recurse: false));
    }

    [Fact]
    public void RemovalStep_KeepsDistinctPatternsAndWarnsAboutBroadOnes()
    {
        var preset = Drivers();
        preset.Drivers.RemoveDrivers = ["oem*.inf", "*", " ", "OEM*.INF", "!contoso*.inf", "?.*"];
        var context = Context(preset, inputs: null);

        var step = Assert.Single(DriverPlanner.AddDrivers(context));

        Assert.Equal("install#1:drivers-remove:001", step.Id);
        Assert.Equal(PlanPhase.Drivers, step.Phase);
        var action = Assert.IsType<RemoveDriversAction>(Assert.Single(step.Actions));
        Assert.Equal(@"C:\NTLike\Mount\Install", action.ImagePath);
        Assert.Equal(["oem*.inf", "*", "!contoso*.inf", "?.*"], action.Patterns);
        Assert.Equal(
            ["drivers.removeDrivers[1]", "drivers.removeDrivers[5]"],
            context.Issues.Where(i => i.Code == DriverIssueCodes.RemovePatternTooBroad && i.Severity == IssueSeverity.Warning).Select(i => i.Path));
    }

    [Fact]
    public void RemovalStep_RunsBeforeAdditionsAndOnlyOnConfiguredImages()
    {
        var preset = Drivers(new DriverSource { Path = @"D:\Drivers", Targets = ImageTargets.All });
        preset.Drivers.RemoveDrivers = ["contoso*.inf"];
        var install = Context(preset, inputs: null);
        var winre = Context(preset, inputs: null, kind: ImageTargetKind.WinRE);

        Assert.Equal(["drivers-remove", "drivers-add"], DriverPlanner.AddDrivers(install).Select(s => s.Id.Split(':')[1]));
        Assert.Equal(["drivers-add"], DriverPlanner.AddDrivers(winre).Select(s => s.Id.Split(':')[1]));

        preset.Drivers.RemoveDriverTargets = ImageTargets.Install | ImageTargets.WinRE;
        var removal = DriverPlanner.AddDrivers(Context(preset, inputs: null, kind: ImageTargetKind.WinRE)).First();
        Assert.Equal(@"C:\NTLike\Mount\WinRE", Assert.IsType<RemoveDriversAction>(Assert.Single(removal.Actions)).ImagePath);
    }

    [Fact]
    public void ForceUnsigned_IsOnlyPassedForX64Images()
    {
        var preset = Drivers(new DriverSource { Path = @"D:\Drivers" }, new DriverSource { Path = @"D:\More" });
        preset.Drivers.ForceUnsigned = true;
        var x64 = Context(preset, inputs: null, knownX64: false);
        var arm64 = Context(preset, inputs: null, knownX64: false, architecture: ImageArchitecture.Arm64);

        Assert.Equal(
            [AddDriver(@"D:\Drivers", recurse: true, forceUnsigned: true), AddDriver(@"D:\More", recurse: true, forceUnsigned: true)],
            DriverPlanner.AddDrivers(x64).DismArguments());
        Assert.Equal([AddDriver(@"D:\Drivers", recurse: true), AddDriver(@"D:\More", recurse: true)], DriverPlanner.AddDrivers(arm64).DismArguments());
        var warning = Assert.Single(arm64.Issues, i => i.Code == DriverIssueCodes.ForceUnsignedIgnored);
        Assert.Equal(IssueSeverity.Warning, warning.Severity);
        Assert.Contains("ARM64", warning.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Sources_AreFilteredByTargetImage()
    {
        var preset = Drivers(
            new DriverSource { Path = @"D:\Boot", Targets = ImageTargets.Boot },
            new DriverSource { Path = @"D:\Install" },
            new DriverSource { Path = @"D:\Disabled", Targets = ImageTargets.All, Enabled = false });

        Assert.Equal([AddDriver(@"D:\Install", recurse: true)], DriverPlanner.AddDrivers(Context(preset, inputs: null)).DismArguments());
        Assert.Equal(
            [AddDriver(@"D:\Boot", "Boot", recurse: true)],
            DriverPlanner.AddDrivers(Context(preset, inputs: null, kind: ImageTargetKind.BootSetup)).DismArguments());
        Assert.Equal(
            [AddDriver(@"D:\Boot", "Kit", recurse: true)],
            DriverPlanner.AddDrivers(Context(preset, inputs: null, kind: ImageTargetKind.Kit)).DismArguments());
        Assert.Empty(DriverPlanner.AddDrivers(Context(preset, inputs: null, kind: ImageTargetKind.WinRE)));
    }

    [Fact]
    public void WithoutInputs_SourcesArePassedAsIsWithAnInformation()
    {
        var context = Context(
            Drivers(
                new DriverSource { Path = @"D:\Drivers" },
                new DriverSource { Path = @"D:\Flat", Recurse = false },
                new DriverSource { Path = @"D:\One\x.INF" }),
            inputs: null);

        Assert.Equal(
            [AddDriver(@"D:\Drivers", recurse: true), AddDriver(@"D:\Flat"), AddDriver(@"D:\One\x.INF")],
            DriverPlanner.AddDrivers(context).DismArguments());
        Assert.Equal(
            ["drivers.sources[0].path", "drivers.sources[1].path", "drivers.sources[2].path"],
            context.Issues.Where(i => i is { Code: DriverIssueCodes.NotInspected, Severity: IssueSeverity.Info }).Select(i => i.Path));
    }

    [Fact]
    public void MediaAndWorkspacePaths_AreNotInspectedEvenWithInputs()
    {
        var context = Context(
            Drivers(new DriverSource { Path = @"{media}\Drivers" }, new DriverSource { Path = @"{workspace}\Temp\Drivers" }),
            new InMemoryPlanInputs());

        Assert.Equal(
            [AddDriver(@"C:\NTLike\Media\Drivers", recurse: true), AddDriver(@"C:\NTLike\Temp\Drivers", recurse: true)],
            DriverPlanner.AddDrivers(context).DismArguments());
        Assert.All(context.Issues, i => Assert.Equal(DriverIssueCodes.NotInspected, i.Code));
    }

    [Fact]
    public void DriverPackStore_IsFilledBeforeThePlan_SoItIsInspected()
    {
        var context = Context(
            Drivers(new DriverSource { Path = @"{workspace}\Drivers\Dell" }, new DriverSource { Path = @"{workspace}\Drivers\HP" }),
            Infs((@"C:\NTLike\Drivers\Dell\net\contoso.inf", X64)));

        Assert.Equal([AddDriver(@"C:\NTLike\Drivers\Dell", recurse: true)], DriverPlanner.AddDrivers(context).DismArguments());
        Assert.Contains(context.Issues, i => i is { Code: DriverIssueCodes.NotFound, Path: "drivers.sources[1].path" });
    }

    [Fact]
    public void RelativePath_IsResolvedAgainstThePresetFolder()
    {
        var request = TestContexts.IsoRequest(1);
        request.PresetDirectory = @"D:\Presets\";
        var context = Context(Drivers(new DriverSource { Path = @"Drivers\Net" }), Infs((@"D:\Presets\Drivers\Net\contoso.inf", X64)), request: request);

        Assert.Equal([AddDriver(@"D:\Presets\Drivers\Net", recurse: true)], DriverPlanner.AddDrivers(context).DismArguments());
    }

    [Fact]
    public void InvalidSources_AreReportedWithTheirPresetPath()
    {
        var inputs = Infs((@"D:\Drivers\readme.txt", "texte"), (@"D:\Empty\notes.txt", "texte"));
        var context = Context(
            Drivers(
                new DriverSource { Path = "  " },
                new DriverSource { Path = @"D:\Missing" },
                new DriverSource { Path = @"D:\Drivers\readme.txt" },
                new DriverSource { Path = @"D:\Empty" },
                new DriverSource { Path = @"{media}\Drivers" }),
            inputs,
            request: TestContexts.WimRequest());

        Assert.Empty(DriverPlanner.AddDrivers(context));
        Assert.Contains(context.Issues, i => i is { Code: DriverIssueCodes.PathEmpty, Severity: IssueSeverity.Error, Path: "drivers.sources[0].path" });
        Assert.Contains(context.Issues, i => i is { Code: DriverIssueCodes.NotFound, Severity: IssueSeverity.Error, Path: "drivers.sources[1].path" });
        Assert.Contains(context.Issues, i => i is { Code: DriverIssueCodes.NotAnInf, Severity: IssueSeverity.Error, Path: "drivers.sources[2].path" });
        Assert.Contains(context.Issues, i => i is { Code: DriverIssueCodes.NoInf, Severity: IssueSeverity.Warning, Path: "drivers.sources[3].path" });
        Assert.Contains(
            context.Issues,
            i => i is { Code: DriverIssueCodes.NotFound, Severity: IssueSeverity.Error, Path: "drivers.sources[4].path" } && i.Message.Contains("{media}", StringComparison.Ordinal));
    }

    [Fact]
    public void Issues_AreReportedOnceAcrossEditions()
    {
        var context = Context(
            Drivers(new DriverSource { Path = @"D:\Drivers" }),
            Infs((@"D:\Drivers\a.inf", X64), (@"D:\Drivers\b.inf", X86)));

        var first = DriverPlanner.AddDrivers(context).Single();
        var second = DriverPlanner.AddDrivers(context).Single();

        Assert.NotEqual(first.Id, second.Id);
        Assert.Single(context.Issues);
    }

    [Fact]
    public void NoTarget_ReturnsNothing()
    {
        var context = TestContexts.Create(Drivers(new DriverSource { Path = @"D:\Drivers" }), kind: null);

        Assert.Empty(DriverPlanner.AddDrivers(context));
        Assert.Empty(context.Issues);
    }

    [Fact]
    public void PlanBuilder_AddsDriversToEveryTargetedImage()
    {
        var preset = Drivers(new DriverSource { Path = @"D:\Drivers", Targets = ImageTargets.All });
        preset.BootImage.Enabled = true;
        preset.BootImage.ServiceWinRE = true;
        var request = TestContexts.IsoRequest(1);
        request.KnownImages = [TestContexts.Windows11Pro(1, 26100)];

        var plan = new PlanBuilder().Build(preset, request);

        var steps = plan.Steps.Where(s => s.Id.Contains(":drivers-", StringComparison.Ordinal)).ToList();
        Assert.Equal(["install#1:drivers-add", "winre#1:drivers-add", "boot#1:drivers-add", "boot#2:drivers-add"], steps.Select(s => s.Id[..s.Id.LastIndexOf(':')]));
        Assert.Equal(
            [
                AddDriver(@"D:\Drivers", recurse: true),
                AddDriver(@"D:\Drivers", "WinRE", recurse: true),
                AddDriver(@"D:\Drivers", "Boot", recurse: true),
                AddDriver(@"D:\Drivers", "Boot", recurse: true),
            ],
            steps.DismArguments());
        Assert.Single(plan.Issues, i => i.Code == DriverIssueCodes.NotInspected);
    }

    [Fact]
    public void PlanBuilder_FiltersWinREDriversOnTheArchitectureOfItsEdition()
    {
        // Fichier de plusieurs architectures : la première édition connue est x86, celle qui est traitée est x64.
        var preset = Drivers(new DriverSource { Path = @"D:\Drivers", Targets = ImageTargets.Install | ImageTargets.WinRE });
        preset.BootImage.ServiceWinRE = true;
        var x86 = TestContexts.Windows11Pro(1, 19045);
        x86.Architecture = ImageArchitecture.X86;
        var request = TestContexts.WimRequest(indexes: [2]);
        request.KnownImages = [x86, TestContexts.Windows11Pro(2, 19045)];

        var plan = new PlanBuilder(inputs: Infs((@"D:\Drivers\contoso.inf", X64), (@"D:\Drivers\Old\legacy.inf", X86))).Build(preset, request);

        Assert.Equal(
            [AddDriver(@"D:\Drivers"), AddDriver(@"D:\Drivers", "WinRE")],
            plan.Steps.Where(s => s.Id.Contains(":drivers-add:", StringComparison.Ordinal)).DismArguments());
        Assert.All(plan.Issues.Where(i => i.Code == DriverIssueCodes.ArchitectureSkipped), i => Assert.Contains("(x64)", i.Message, StringComparison.Ordinal));
        Assert.DoesNotContain(plan.Issues, i => i.Code == DriverIssueCodes.AllSkipped);
    }
}
