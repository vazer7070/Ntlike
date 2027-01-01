using Ntlike.Core.Components;
using Ntlike.Core.Components.Protections;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Reports;
using Ntlike.Core.Tests.Execution;
using Ntlike.Core.Tests.Inventory;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.Components.Protections;

/// <summary>Contrôle des fonctions protégées : une image fabriquée, lue avant et après ses modifications.</summary>
public sealed class VerifyProtectionsActionTests : IDisposable
{
    private const string Config = @"Windows\System32\config\";

    private const string Token = "~31bf3856ad364e35~amd64~~";

    private readonly TemporaryFolder _folder = new();

    private readonly FakeDismService _dism = new();

    private readonly PhysicalFileSystem _files = new();

    public VerifyProtectionsActionTests()
    {
        _dism.Features.AddRange(
        [
            new FeatureInfo { Name = "Printing-PrintToPDFServices-Features", State = FeatureState.Enabled },
            new FeatureInfo { Name = "Printing-Foundation-InternetPrinting-Client", State = FeatureState.Disabled },
            new FeatureInfo { Name = "Microsoft-Windows-Subsystem-Linux", State = FeatureState.Disabled },
        ]);
        _folder.Write(@"image\Windows\System32\spoolsv.exe", [1]);
        _folder.Write(@"image\Windows\System32\autre.dll", [1]);
        WriteHives("10.0.1", rpc: true, spoolerStart: 2);
    }

    private string Image => _folder["image"];

    private WorkspaceLayout Layout => new(_folder["travail"]);

    public void Dispose() => _folder.Dispose();

    [Fact]
    public async Task UntouchedImage_IsComplete_EvenAfterAnUpdate()
    {
        await RunAsync(before: true, "printing", "wsl");
        WriteHives("10.0.2", rpc: true, spoolerStart: 2);

        var report = await RunAsync(before: false, "printing", "wsl");

        Assert.True(report!.Succeeded);
        Assert.Empty(report.Unread);
        var printing = report.Functions[0];
        Assert.Equal((ProtectionState.Complete, "printing"), (printing.State, printing.Id));
        Assert.Equal("Impression : rien ne manque (non installé : Printing-Foundation-InternetPrinting-Client).", printing.Describe());
        Assert.Equal(ProtectionState.Absent, report.Functions[1].State);
        Assert.Equal("WSL : rien dans l'image d'origine.", report.Functions[1].Describe());
    }

    /// <summary>Une mise à jour remplace la pile de maintenance par une autre, au nom différent ; retirée sans remplaçante, elle manque.</summary>
    [Fact]
    public async Task NewServicingStack_IsNotALoss()
    {
        WriteHives("10.0.1", rpc: true, spoolerStart: 2, "Package_for_ServicingStack_5074");
        await RunAsync(before: true, "servicing");
        WriteHives("10.0.1", rpc: true, spoolerStart: 2, "Package_for_ServicingStack_6725");
        var updated = await RunAsync(before: false, "servicing");

        await RunAsync(before: true, "servicing");
        WriteHives("10.0.1", rpc: true, spoolerStart: 2);
        var removed = await RunAsync(before: false, "servicing");

        Assert.Empty(updated!.Functions[0].Missing);
        Assert.Equal("Package_for_ServicingStack_6725" + Token + "10.0.1", Assert.Single(removed!.Functions[0].Missing).Name);
    }

    /// <summary>Un service dont dépend la fonction compte aussi ; ce que l'image n'avait pas ne compte jamais.</summary>
    [Fact]
    public async Task WhatIsGoneOrDisabled_IsNamed()
    {
        await RunAsync(before: true, "printing");
        WriteHives(null, rpc: false, spoolerStart: 4);
        _dism.Features[0].State = FeatureState.Disabled;
        File.Delete(_folder[@"image\Windows\System32\spoolsv.exe"]);

        var report = await RunAsync(before: false, "printing");

        var printing = Assert.Single(report!.Functions);
        Assert.False(report.Succeeded);
        Assert.Equal(ProtectionState.Incomplete, printing.State);
        Assert.Equal(
            ["Microsoft-Windows-Printing-Foundation" + Token + "10.0.1", "Printing-PrintToPDFServices-Features (désactivé)", "RpcSs", "Spooler (désactivé)", @"Windows\System32\spoolsv.exe"],
            printing.Missing.Select(m => m.ToString()).Order(StringComparer.OrdinalIgnoreCase));
        Assert.StartsWith("Impression : il manque ", printing.Describe(), StringComparison.Ordinal);
        Assert.Contains(VerifyProtectionsAction.Describe(report), l => l.IsWarning && l.Line == printing.Describe());

        // Le résultat est lu par le compte rendu ; l'état d'origine n'est gardé que jusqu'au contrôle.
        var saved = ProtectionReport.Read(_files, Layout, 1);
        Assert.Equal(printing.Missing, saved!.Functions[0].Missing);
        Assert.Null(ProtectionReport.Read(_files, Layout, 2));
        Assert.False(_files.FileExists(ProtectionReport.SourceFileFor(Layout, 1)));
    }

    /// <summary>Une construction coupée entre ce contrôle et l'enregistrement de l'image le refait, avec le même contenu d'origine.</summary>
    [Fact]
    public async Task CheckDoneAgainByAResume_StillKnowsTheOrigin()
    {
        var plan = new PlanBuilder().Build(new Preset { Components = { Protect = ["printing"] } }, TestContexts.IsoRequest(1));
        var (before, after) = plan.Steps.SelectMany(s => s.Actions).OfType<VerifyProtectionsAction>().ToList() is [var first, var last] ? (first, last) : throw new InvalidOperationException();
        Task<ProtectionReport?> RunAsync(VerifyProtectionsAction action) =>
            (action with { MountDirectory = Image, Layout = Layout, SourceFile = _folder[plan.Identity!.Id + ".json"] }).VerifyAsync(_files, null, _dism, CancellationToken.None);

        Assert.Equal(before.SourceFile, after.SourceFile);
        Assert.Contains(plan.Identity!.Id, before.SourceFile, StringComparison.Ordinal);
        await RunAsync(before);
        WriteHives(null, rpc: false, spoolerStart: 4);

        Assert.True(after.CanRepeat);
        Assert.False((await RunAsync(after))!.Succeeded);
        Assert.Equal(ProtectionState.Incomplete, (await RunAsync(after))!.Functions[0].State);
    }

    [Fact]
    public async Task WithoutItsOrigin_OnlyWhatIsPresentIsSaid()
    {
        var report = await RunAsync(before: false, "printing");
        var blind = await Action(false, "printing").VerifyAsync(_files, null, null, CancellationToken.None);

        Assert.Equal(ProtectionState.Present, report!.Functions[0].State);
        Assert.Matches(@"^Impression : \d+ éléments présents", report.Functions[0].Describe());
        Assert.Equal([RemovalList.Features], blind!.Unread);
        Assert.Contains(VerifyProtectionsAction.Describe(blind), l => l.IsWarning && l.Line.Contains("fonctionnalités", StringComparison.Ordinal));
    }

    /// <summary>« Conservé pour » n'est écrit que de ce que l'image contient.</summary>
    [Fact]
    public async Task KeptRemovals_AreSaid_WhenTheImageHasThem()
    {
        var preset = new Preset { Components = { Protect = ["printing"], TrimComponentStore = true }, Services = { Remove = ["Spooler", "PrintNotify"] } };
        var plan = new PlanBuilder().Build(preset, TestContexts.IsoRequest(1));
        var steps = plan.Steps.Where(s => s.Id.Contains(":protections-", StringComparison.Ordinal)).ToList();
        var last = Assert.IsType<VerifyProtectionsAction>(Assert.Single(steps[1].Actions));
        var report = await (last with { MountDirectory = Image, Layout = Layout }).VerifyAsync(_files, null, _dism, CancellationToken.None);

        Assert.Equal("Conservé pour l'impression : Spooler.", VerifyProtectionsAction.Describe(report!).First().Line);
        Assert.Equal("Vérification des fonctions protégées", steps[1].Title);
        Assert.True(plan.Steps.IndexOf(steps[0]) < plan.Steps.FindIndex(s => s.Phase == PlanPhase.RemoveComponents && s != steps[0]) || !plan.Steps.Exists(s => s.Phase == PlanPhase.RemoveComponents && s != steps[0]));
        Assert.Equal(PlanPhase.Unmount, plan.Steps[plan.Steps.IndexOf(steps[1]) + 1].Phase);
        Assert.DoesNotContain(new PlanBuilder().Build(new Preset(), TestContexts.IsoRequest(1)).Steps, s => s.Id.Contains(":protections-", StringComparison.Ordinal));
    }

    /// <summary>Un service gardé parce qu'un service de la fonction en dépend est nommé, comme son fichier ; seule l'image le dit.</summary>
    [Fact]
    public async Task WhatOnlyTheImageKeeps_IsNamed()
    {
        _folder.Write(@"image\Windows\System32\chaine.dll", [1]);
        var preset = new Preset { Components = { Protect = ["printing"], RemovePaths = [@"Windows\System32\chaine.dll", @"Windows\System32\absent.dll"] }, Services = { Remove = ["Chaine", "Fax", "Absent"] } };
        var plan = new PlanBuilder().Build(preset, TestContexts.IsoRequest(1));
        var last = plan.Steps.SelectMany(s => s.Actions).OfType<VerifyProtectionsAction>().Single(a => !a.ReadsSource);

        var report = await (last with { MountDirectory = Image, Layout = Layout }).VerifyAsync(_files, null, _dism, CancellationToken.None);

        Assert.Equal(["Chaine", @"Windows\System32\chaine.dll"], report!.Functions[0].Kept);
        Assert.Equal("Conservé pour l'impression : Chaine, chaine.dll.", VerifyProtectionsAction.Describe(report).First().Line);
    }

    /// <summary>Sans le fichier d'un de ses services, la fonction est incomplète, que le service soit encore là ou non.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MissingServiceFile_IsALoss(bool chain)
    {
        _folder.Write(@"image\Windows\System32\chaine.dll", [1]);
        await RunAsync(before: true, "printing");
        File.Delete(_folder[@"image\Windows\System32\chaine.dll"]);
        WriteHives("10.0.1", rpc: true, spoolerStart: 2, chain: chain);

        var report = await RunAsync(before: false, "printing");

        string[] expected = chain ? [@"Windows\System32\chaine.dll"] : ["Chaine", @"Windows\System32\chaine.dll"];
        Assert.Equal(expected, report!.Functions[0].Missing.Select(m => m.Name));
    }

    [Fact]
    public async Task Build_RunsBothSteps_AndTheScriptCallsNtlike()
    {
        var before = Action(true, "printing");
        var spooler = new KeptRemoval(ProtectionCatalog.Default.Find("printing")!, RemovalList.Services, "Spooler", "Spooler");
        var after = Action(false, "printing") with { Kept = [spooler] };
        var plan = TestPlans.Plan(TestPlans.Step("a", before), TestPlans.Step("b", after));
        var observer = new RecordingObserver();

        var result = await new PlanExecutor(new FakeProcessRunner(), _files, _dism).ExecuteAsync(plan, new ExecutionOptions(), observer);
        var script = new PowerShellScriptExporter().Export(plan);

        Assert.True(result.Success, result.Error);
        Assert.Contains(observer.Outputs, o => o.Contains("Impression : rien ne manque", StringComparison.Ordinal));
        Assert.Empty(result.Steps[0].Report);
        Assert.Equal(
            [(ReportSections.Protections, ReportStatus.Done, "Impression"), (ReportSections.Protections, ReportStatus.Kept, "Spooler")],
            result.Steps[1].Report.Select(e => (e.Section, e.Status, e.Name)));
        Assert.Equal("Conservé pour l'impression", result.Steps[1].Report[1].Detail);
        Assert.Contains($"Invoke-NtlHosted -Command 'image verify --mounted \"{Image}\" --index 1 --before'", script, StringComparison.Ordinal);
        Assert.Contains(" -NoConfirmation -AllowFailure", script, StringComparison.Ordinal);
        ScriptChecks.AssertPowerShell51(script);
    }

    /// <summary>Ce qui manque à une fonction protégée est un échec dans le compte rendu, sans arrêter la construction.</summary>
    [Fact]
    public async Task MissingContent_FailsInTheReport_ButNotTheBuild()
    {
        await RunAsync(before: true, "printing");
        WriteHives(null, rpc: false, spoolerStart: 4);

        var result = await new PlanExecutor(new FakeProcessRunner(), _files, _dism).ExecuteAsync(
            TestPlans.Plan(TestPlans.Step("b", Action(false, "printing"))), new ExecutionOptions(), new RecordingObserver());

        Assert.True(result.Success, result.Error);
        var entry = Assert.Single(result.Steps[0].Report, e => e.Status != ReportStatus.Info);
        Assert.Equal((ReportSections.Protections, ReportStatus.Failed, "Impression"), (entry.Section, entry.Status, entry.Name));
        Assert.Contains("Spooler", entry.Detail, StringComparison.Ordinal);
    }

    private VerifyProtectionsAction Action(bool before, params string[] functions) => new(functions, Image, Layout, 1) { ReadsSource = before };

    private Task<ProtectionReport?> RunAsync(bool before, params string[] functions) => Action(before, functions).VerifyAsync(_files, null, _dism, CancellationToken.None);

    private void WriteHives(string? package, bool rpc, uint spoolerStart, string? servicingStack = null, bool chain = true)
    {
        var system = new HiveBuilder();
        system.Key("Select").Set("Current", 1);
        var services = system.Key(@"ControlSet001\Services");
        services.Key("Spooler").Set("Type", 272).Set("Start", spoolerStart).Set("DependOnService", RegistryValueType.MultiString, "RpcSs");
        services.Key("Fax").Set("Type", 32).Set("Start", 3);
        if (rpc)
        {
            services.Key("RpcSs").Set("Type", 32).Set("Start", 2).Set("DependOnService", RegistryValueType.MultiString, "Chaine");
        }

        if (chain)
        {
            var service = services.Key("Chaine");
            service.Set("Type", 32).Set("Start", 2);
            service.Key("Parameters").Set("ServiceDll", @"%SystemRoot%\system32\chaine.dll");
        }

        Directory.CreateDirectory(_folder[@"image\" + Config]);
        system.Save(_folder[@"image\" + Config + "SYSTEM"]);
        var software = new HiveBuilder();
        var packages = software.Key(@"Microsoft\Windows\CurrentVersion\Component Based Servicing\Packages");
        packages.Key("Autre" + Token + "10.0.1").Set("CurrentState", 112);
        if (servicingStack is not null)
        {
            packages.Key(servicingStack + Token + "10.0.1").Set("CurrentState", 112);
        }

        if (package is not null)
        {
            packages.Key("Microsoft-Windows-Printing-Foundation" + Token + package).Set("CurrentState", 112);
        }

        software.Save(_folder[@"image\" + Config + "SOFTWARE"]);
    }
}
