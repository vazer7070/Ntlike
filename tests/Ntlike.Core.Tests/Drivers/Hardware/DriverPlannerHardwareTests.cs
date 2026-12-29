using Ntlike.Core.Drivers;
using Ntlike.Core.Drivers.Hardware;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Reports;
using Ntlike.Core.Tests.Components;
using Ntlike.Core.Tests.Execution;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Validation;
using static Ntlike.Core.Tests.Drivers.Hardware.HardwareSamples;

namespace Ntlike.Core.Tests.Drivers.Hardware;

/// <summary>« Seulement pour le matériel importé », doublons, signatures et vérification de l'image terminée.</summary>
public class DriverPlannerHardwareTests
{
    private const string List = @"D:\materiel\uc1.materiel.json";

    private readonly InMemoryPlanInputs _inputs = new InMemoryPlanInputs()
        .AddText(@"D:\dell\net\net.inf", Inf([@"PCI\VEN_8086&DEV_15FB"]))
        .AddFile(@"D:\dell\net\net.sys", 100)
        .AddText(@"D:\dell\raid\raid.inf", Inf([@"PCI\VEN_8086&DEV_A77F"], "SCSIAdapter"))
        .AddText(@"D:\dell\other\other.inf", Inf([@"PCI\VEN_10EC&DEV_8168"]))
        .AddFile(@"D:\dell\other\other.sys", 5_000_000);

    private readonly Preset _preset = new()
    {
        Drivers = { Hardware = [@"D:\materiel"], Sources = [new DriverSource { Path = @"D:\dell", Label = "Dell", OnlyForHardware = true, Targets = ImageTargets.Install | ImageTargets.WinRE }] },
    };

    public DriverPlannerHardwareTests() => _inputs.AddText(List, new HardwareList { Computers = [Computer(Network, Storage, Display)] }.ToJson());

    private PlanContext Context(ImageTargetKind kind = ImageTargetKind.Install) =>
        TestContexts.Create(_preset, new BuildRequest { SourcePath = @"D:\win.iso", WorkspaceRoot = @"C:\NTLike", KnownImages = [TestContexts.Windows11Pro(1, 26100)] }, kind, build: 26100, inputs: _inputs);

    private static List<string> Added(IEnumerable<PlanStep> steps) =>
        [.. steps.SelectMany(s => s.Actions).OfType<RunProcessAction>().Select(a => a.Arguments!.Split("/Driver:\"")[1].Split('"')[0] + (a.Arguments.Contains("/Recurse", StringComparison.Ordinal) ? "+" : string.Empty))];

    private static IEnumerable<string> Codes(PlanContext context) => context.Issues.Select(i => i.Code).Where(c => c != DriverIssueCodes.SignatureInvalid);

    [Fact]
    public void OnlyUsefulDrivers_AreAdded_AndTheRestIsTold()
    {
        var context = Context();

        var step = Assert.Single(DriverPlanner.AddDrivers(context));

        Assert.Equal([@"D:\dell\net+", @"D:\dell\raid+"], Added([step]));
        var issue = Assert.Single(context.Issues, i => i.Code == DriverIssueCodes.NotNeeded);
        Assert.Equal((IssueSeverity.Info, "other.inf"), (issue.Severity, issue.Detail));
        Assert.Contains("1 pilote sur 3", issue.Message, StringComparison.Ordinal);
        Assert.Contains("Mo)", issue.Message, StringComparison.Ordinal);
        Assert.Equal((ReportStatus.Info, "Dell"), (Assert.Single(step.Report).Status, step.Report[0].Name));
    }

    [Fact]
    public void WithoutFilter_NothingIsLeftOut()
    {
        _preset.Drivers.Sources[0].OnlyForHardware = false;
        var context = Context();

        Assert.Equal([@"D:\dell+"], Added(DriverPlanner.AddDrivers(context)));
        Assert.Empty(Codes(context));
    }

    [Fact]
    public void FilterWithoutAnyComputer_AddsEverything()
    {
        _preset.Drivers.Hardware.Clear();
        var context = Context();

        Assert.Equal([@"D:\dell+"], Added(DriverPlanner.AddDrivers(context)));
        Assert.Empty(Codes(context));
        Assert.Empty(DriverPlanner.VerifyHardware(context));
    }

    [Theory]
    [InlineData(@"D:\absent.json")]
    [InlineData(@"D:\dell")]
    [InlineData(@"D:\dell\net\net.sys")]
    public void UnreadableList_IsAnError_OnlyWhenTheFilterNeedsIt(string path)
    {
        _preset.Drivers.Hardware = [path];
        var context = Context();
        _ = DriverPlanner.AddDrivers(context).ToList();
        _ = DriverPlanner.VerifyHardware(context).ToList();
        Assert.Equal([DriverIssueCodes.HardwareUnreadable], Codes(context));

        _preset.Drivers.Sources[0].OnlyForHardware = false;
        context = Context();
        _ = DriverPlanner.AddDrivers(context).ToList();
        _ = DriverPlanner.VerifyHardware(context).ToList();
        Assert.Equal([DriverIssueCodes.HardwareIgnored], Codes(context));
    }

    [Fact]
    public void SourceWithoutAnyUsefulDriver_AddsNothing_AndWarns()
    {
        _inputs.AddText(List, new HardwareList { Computers = [Computer(Display)] }.ToJson());
        var context = Context();

        Assert.Empty(DriverPlanner.AddDrivers(context));
        Assert.Equal([DriverIssueCodes.NotNeeded, DriverIssueCodes.NoneNeeded], Codes(context));
    }

    [Fact]
    public void Duplicates_KeepTheMostRecent_AcrossSources()
    {
        _inputs.AddText(@"D:\hp\net.inf", Inf([@"PCI\VEN_8086&DEV_15FB"], date: "01/01/2026", version: "2.0"));
        _inputs.AddText(@"D:\hp\wifi\wifi.inf", Inf([@"PCI\VEN_8086&DEV_51F0"]));
        _preset.Drivers.Sources.Add(new DriverSource { Path = @"D:\hp", Label = "HP" });
        _preset.Drivers.Sources[0].OnlyForHardware = false;
        _preset.Drivers.SkipDuplicates = true;
        var context = Context();

        Assert.Equal([@"D:\dell\other+", @"D:\dell\raid+", @"D:\hp+"], Added(DriverPlanner.AddDrivers(context)));
        Assert.Contains("2.0 dans HP", Assert.Single(context.Issues, i => i.Code == DriverIssueCodes.DuplicatesSkipped).Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Duplicate_StaysWhenTheBetterOneIsFilteredOut()
    {
        // La version récente est dans une source filtrée dont le matériel ne contient pas cette carte.
        _inputs.AddText(List, new HardwareList { Computers = [Computer(Storage)] }.ToJson());
        _inputs.AddText(@"D:\hp\net.inf", Inf([@"PCI\VEN_8086&DEV_15FB"], date: "01/01/2020", version: "0.5"));
        _preset.Drivers.Sources.Add(new DriverSource { Path = @"D:\hp", Label = "HP" });
        _preset.Drivers.SkipDuplicates = true;

        Assert.Equal([@"D:\dell\raid+", @"D:\hp+"], Added(DriverPlanner.AddDrivers(Context())));
    }

    [Fact]
    public void UnsignedDrivers_AreToldBeforeTheBuild()
    {
        _inputs.AddText(@"D:\dell\net\net.inf", Inf([@"PCI\VEN_8086&DEV_15FB"], header: "CatalogFile = net.cat"));
        _inputs.AddBytes(@"D:\dell\net\net.cat", [1, 2, 3]);
        var context = Context();

        _ = DriverPlanner.AddDrivers(context).ToList();

        var issue = Assert.Single(context.Issues, i => i.Code == DriverIssueCodes.SignatureInvalid);
        Assert.Contains("2 pilotes sans signature valide, que DISM refusera", issue.Message, StringComparison.Ordinal);
        Assert.Contains("net.inf : net.cat illisible", issue.Detail, StringComparison.Ordinal);
        Assert.Contains("démarrage sécurisé", issue.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void SignedDrivers_RaiseNothing()
    {
        using var certificate = TestCatalog.Certificate("Contoso");
        var inf = Utf8(Inf([@"PCI\VEN_8086&DEV_15FB"], header: "CatalogFile = net.cat"));
        _inputs.AddBytes(@"D:\seul\net.inf", inf).AddBytes(@"D:\seul\net.cat", TestCatalog.Build(certificate, [inf]));
        _preset.Drivers.Sources = [new DriverSource { Path = @"D:\seul" }];
        var context = Context();

        _ = DriverPlanner.AddDrivers(context).ToList();

        Assert.Empty(context.Issues);
    }

    [Fact]
    public async Task Verification_ReadsTheFinishedImage_AndReportsEachModel()
    {
        var context = Context(ImageTargetKind.WinRE);
        var step = Assert.Single(DriverPlanner.VerifyHardware(context));
        var action = Assert.IsType<VerifyDriversAction>(Assert.Single(step.Actions));
        Assert.Equal((ImageTargets.WinRE, true), (action.Image, action.CommandOptions.EndsWith("--image winRE --built", StringComparison.Ordinal)));
        var database = new DriverDatabase([new ImageDriverInfo("net.inf") { PublishedName = "oem1.inf" }], [(@"PCI\VEN_8086&DEV_15FB", new DriverDatabaseMatch("oem1.inf", 0xFF, true))]);
        var hosted = new HostedContext(new Inventory(database));

        await action.RunAsync(hosted, CancellationToken.None);

        // La carte graphique ne compte pas dans Windows RE.
        Assert.StartsWith("Dell Latitude 5450 : 1 périphérique sans pilote dans ", Assert.Single(hosted.Warnings), StringComparison.Ordinal);
        Assert.Equal([(ReportStatus.Info, "Dell Latitude 5450"), (ReportStatus.NotFound, "Dell Latitude 5450 : Contrôleur RAID")], hosted.Entries.Select(e => (e.Status, e.Name)));
        Assert.Equal("2 périphériques : 1 pilote ajouté, 1 sans pilote", hosted.Entries[0].Detail);
        Assert.Equal(@"PCI\VEN_8086&DEV_A77F&SUBSYS_0A1F1028", hosted.Entries[1].Detail);
    }

    private sealed class Inventory(DriverDatabase? database) : IImageInventory
    {
        public Task<DriverDatabase?> ReadDriverDatabaseAsync(string imageRoot, CancellationToken cancellationToken = default) => Task.FromResult(database);

        public Task<IReadOnlyList<ImageServiceInfo>> GetServicesAsync(string imageRoot, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<ImageTaskInfo>> GetTasksAsync(string imageRoot, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<ImageSystemAppInfo>> GetSystemAppsAsync(string imageRoot, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<ImageCbsPackageInfo>> GetPackagesAsync(string imageRoot, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<ImageDriverInfo>> GetDriversAsync(string imageRoot, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<ImageFileInfo>> ListFolderAsync(string imageRoot, string relativePath, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<long> MeasureAsync(string imageRoot, string relativePath, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<OfflineRegistryKey?> ReadRegistryKeyAsync(string imageRoot, string key, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class HostedContext(IImageInventory inventory) : IHostedActionContext
    {
        public List<string> Warnings { get; } = [];

        public List<ReportEntry> Entries { get; } = [];

        public IProcessRunner Processes { get; } = new FakeProcessRunner();

        public IFileSystem Files { get; } = new InMemoryFileSystem();

        public IToolLocator Tools => DefaultToolLocator.Instance;

        public T? GetService<T>()
            where T : class => inventory as T;

        public void Report(string message)
        {
        }

        public void ReportProgress(double percent)
        {
        }

        public void Warn(string message) => Warnings.Add(message);

        public void Contribute(ReportEntry entry) => Entries.Add(entry);
    }
}
