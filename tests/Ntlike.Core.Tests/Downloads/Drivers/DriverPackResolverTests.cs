using Ntlike.Core.Downloads.Drivers;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Drivers;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Downloads.Drivers;

public sealed class DriverPackResolverTests : IAsyncLifetime
{
    private readonly DriverPackSite _site = new();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _site.DisposeAsync();

    [Fact]
    public async Task WithoutPack_NothingIsRead()
    {
        var preset = Create(new DriverPackReference { Model = "Latitude 5450", Enabled = false }, new DriverPackReference());
        preset.Deployment.Fog.ModelDrivers.Models.Add(new FogModelDrivers { Model = "x", Pack = new DriverPackReference { Model = "Latitude 5450" } });
        var result = await ResolveAsync(preset);
        Assert.Same(preset, result.Preset);
        Assert.Empty(result.Issues);
        Assert.Empty(_site.Server.Requests);
    }

    [Fact]
    public async Task Packs_BecomeSources_ByImage()
    {
        var preset = Create(new DriverPackReference { Manufacturer = "Dell", Model = "Latitude 5450", Targets = ImageTargets.Install | ImageTargets.WinRE | ImageTargets.BootWinPE });
        preset.Drivers.Sources.Add(new DriverSource { Path = @"D:\Pilotes" });
        var result = await ResolveAsync(preset);

        Assert.Empty(result.Issues);
        Assert.Single(preset.Drivers.Sources);
        var added = result.Preset.Drivers.Sources.Skip(1).ToList();
        Assert.Equal([ImageTargets.Install, ImageTargets.WinRE | ImageTargets.BootWinPE], added.Select(s => s.Targets));
        Assert.Equal(["Dell Latitude 5450, Windows 11", "Dell, Windows PE 11"], added.Select(s => s.Label));
        Assert.All(added, s => Assert.True(DriverCabinet.IsExtracted(s.Path)));
        Assert.All(result.Packs, p => Assert.True(p.IsPresent));

        // Deuxième construction : rien ne passe par le réseau.
        var requests = _site.Server.Requests.Count;
        Assert.Equal(added.Select(s => s.Path), (await ResolveAsync(preset, catalog: _site.NewCatalog())).Preset.Drivers.Sources.Skip(1).Select(s => s.Path));
        Assert.Equal(requests, _site.Server.Requests.Count);
    }

    [Fact]
    public async Task FogModels_ReceiveTheirFolder()
    {
        var preset = Create();
        var fog = preset.Deployment.Fog;
        fog.Enabled = fog.ModelDrivers.Enabled = true;
        fog.ModelDrivers.Models.AddRange(
        [
            new FogModelDrivers { Model = "OptiPlex 7010", Path = @"D:\Pilotes\7010", Pack = new DriverPackReference { Model = "Latitude 5450" } },
            new FogModelDrivers { Model = "21ML", Match = FogModelMatch.Prefix, Pack = new DriverPackReference { Manufacturer = "LENOVO", Identifiers = ["21ML"] } },
        ]);
        var result = await ResolveAsync(preset, build: 22631);
        Assert.Empty(result.Issues);
        Assert.Empty(result.Preset.Drivers.Sources);
        var models = result.Preset.Deployment.Fog.ModelDrivers.Models;
        Assert.Equal(@"D:\Pilotes\7010", models[0].Path);
        Assert.Equal(Path.Combine(_site.Root, "Lenovo", "ThinkPad T14 Gen 5 Type 21ML 21MM", "Windows 11 23H2"), models[1].Path);
        Assert.Equal(string.Empty, fog.ModelDrivers.Models[1].Path);
    }

    [Fact]
    public async Task ClosestVersion_IsSaid()
    {
        var result = await ResolveAsync(Create(new DriverPackReference { Model = "ThinkPad T14 Gen 5" }));
        var issue = Assert.Single(result.Issues);
        Assert.Equal((IssueSeverity.Warning, DriverIssueCodes.PackClosestVersion, "drivers.packs[0]"), (issue.Severity, issue.Code, issue.Path));
        Assert.Equal("Lenovo ThinkPad T14 Gen 5 Type 21ML 21MM : pas de pack Windows 11 24H2, celui de Windows 11 23H2 est utilisé.", issue.Message);
        Assert.Single(result.Preset.Drivers.Sources);

        result = await ResolveAsync(Create(new DriverPackReference { Model = "ThinkPad T14 Gen 5" }), build: null);
        Assert.StartsWith("Version de l'image inconnue", Assert.Single(result.Issues).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ChosenVersion_IsUsedEverywhere()
    {
        var result = await ResolveAsync(Create(new DriverPackReference { Model = "ThinkPad T14 Gen 5", OsVersion = "11 23H2", Targets = ImageTargets.Install | ImageTargets.WinRE }));
        Assert.Empty(result.Issues);
        Assert.Equal(ImageTargets.Install | ImageTargets.WinRE, Assert.Single(result.Preset.Drivers.Sources).Targets);
    }

    [Fact]
    public async Task WinPEPackOfAManufacturer_NeedsNoModel()
    {
        var result = await ResolveAsync(Create(new DriverPackReference { Manufacturer = "Dell", OsVersion = "PE 11", Targets = ImageTargets.BootWinPE }));
        Assert.Empty(result.Issues);
        Assert.Equal("Dell, Windows PE 11", Assert.Single(result.Preset.Drivers.Sources).Label);
    }

    [Fact]
    public async Task NoWinPEPack_IsAWarning()
    {
        var result = await ResolveAsync(Create(new DriverPackReference { Manufacturer = "HP", Model = "EliteBook 840 14 inch G11", Targets = ImageTargets.Install | ImageTargets.WinRE }));
        var issue = Assert.Single(result.Issues);
        Assert.Equal((IssueSeverity.Warning, DriverIssueCodes.PackWithoutWinPE), (issue.Severity, issue.Code));
        Assert.Equal(ImageTargets.Install, Assert.Single(result.Preset.Drivers.Sources).Targets);
    }

    [Theory]
    [InlineData("ThinkPad T14", DriverIssueCodes.PackAmbiguous, "ThinkPad T14 Gen 4")]
    [InlineData("OptiPlex 9999", DriverIssueCodes.PackUnavailable, "address")]
    public async Task UnclearModel_IsAnError(string model, string code, string detail)
    {
        var result = await ResolveAsync(Create(new DriverPackReference { Model = model }));
        var issue = Assert.Single(result.Issues);
        Assert.Equal((IssueSeverity.Error, code), (issue.Severity, issue.Code));
        Assert.Contains(detail, issue.Detail);
        Assert.Empty(result.Packs);
    }

    [Fact]
    public async Task Search_PlansWithoutDownloading()
    {
        var preset = Create(new DriverPackReference { Model = "Latitude 5450" });
        var result = await ResolveAsync(preset, OnlineUpdateMode.Search);
        Assert.Equal(0, _site.Server.Hits(DriverPackSite.DellPack));
        var issue = Assert.Single(result.Issues);
        Assert.Equal((IssueSeverity.Info, DriverIssueCodes.PackToDownload), (issue.Severity, issue.Code));
        Assert.StartsWith("À télécharger au lancement : Dell Latitude 5450 ", issue.Message, StringComparison.Ordinal);

        var request = Request();
        var inputs = result.WrapInputs(new InMemoryPlanInputs().AddText(request.SourcePath, "ISO"));
        var plan = new PlanBuilder(new DefaultToolLocator(), inputs).Build(result.Preset, request, SecretResolver.Basic);
        Assert.DoesNotContain(plan.Issues, i => i.Severity == IssueSeverity.Error || i.Code.StartsWith("NTL-DRV", StringComparison.Ordinal));
        Assert.Contains("Latitude 5450", PlanTextRenderer.Render(plan, includeCommands: true));
        PlanAssert.WellFormed(plan.Steps);
    }

    [Fact]
    public async Task Offline_NeverUsesTheNetwork()
    {
        var preset = Create(new DriverPackReference { Model = "Latitude 5450" });
        var result = await ResolveAsync(preset, OnlineUpdateMode.Offline);
        Assert.Equal("Pack de pilotes à chercher au lancement : Latitude 5450.", Assert.Single(result.Issues).Message);
        Assert.Empty(_site.Server.Requests);
        await _site.Catalog.LoadAsync();
        var requests = _site.Server.Requests.Count;
        Assert.False(Assert.Single((await ResolveAsync(preset, OnlineUpdateMode.Offline)).Packs).IsPresent);
        Assert.Equal(requests, _site.Server.Requests.Count);
    }

    [Fact]
    public async Task Latest_LooksForANewerPack_AndKeepsTheOldOneWithoutNetwork()
    {
        var preset = Create(new DriverPackReference { Model = "Latitude 5450", Latest = true });
        await ResolveAsync(preset);
        const string newer = "https://downloads.dell.com/FOLDER11/1/latitude-5450-win11-a06.exe";
        _site.Serve(newer, DriverPackSite.DellBytes);
        _site.Serve(DriverPackSite.DellCatalog, DriverPackSite.Cabinet(DriverPackSite.DellXml.Replace("win11-a05.exe\" type", "win11-a06.exe\" type", StringComparison.Ordinal)));
        _site.Time.Advance(TimeSpan.FromDays(2));
        Assert.Equal(newer, Assert.Single((await ResolveAsync(preset)).Packs).Pack.Address);

        _site.Server.Files.Clear();
        _site.Time.Advance(TimeSpan.FromDays(2));
        var result = await ResolveAsync(preset);
        Assert.Equal(DriverIssueCodes.PackLastCopyUsed, Assert.Single(result.Issues).Code);
        Assert.Single(result.Packs);
    }

    [Fact]
    public async Task NoNetwork_IsOneError()
    {
        _site.Server.Files.Clear();
        var issue = Assert.Single((await ResolveAsync(Create(new DriverPackReference { Manufacturer = "HP", Model = "EliteBook 840" }))).Issues);
        Assert.Equal((IssueSeverity.Error, DriverIssueCodes.PackUnavailable), (issue.Severity, issue.Code));
        Assert.Equal("HP : Fichier introuvable sur le serveur (404).", issue.Detail);
    }

    [Fact]
    public async Task RefusedPack_IsAnError()
    {
        _site.Runner.SignatureStatus = "NotTrusted";
        var result = await ResolveAsync(Create(new DriverPackReference { Model = "Latitude 5450" }));
        var issue = Assert.Single(result.Issues);
        Assert.Equal((IssueSeverity.Error, DriverIssueCodes.PackUnavailable), (issue.Severity, issue.Code));
        Assert.Contains("NotTrusted", issue.Detail);
        Assert.Empty(result.Preset.Drivers.Sources);
    }

    [Fact]
    public async Task FreeAddress_NeedsNoCatalog()
    {
        const string address = "https://exemple.test/portable.cab";
        _site.Serve(address, DriverPackSite.DellPEBytes);
        var result = await ResolveAsync(Create(new DriverPackReference { Manufacturer = "Marque", Address = address, Targets = ImageTargets.Install | ImageTargets.WinRE }));
        Assert.Empty(result.Issues);
        Assert.Equal(Path.Combine(_site.Root, "Marque", "portable", "Toutes versions"), Assert.Single(result.Preset.Drivers.Sources).Path);
        Assert.Single(_site.Server.Requests);

        var unknown = await ResolveAsync(Create(new DriverPackReference { Address = "https://exemple.test/a.exe", Sha256 = new string('a', 64) }));
        Assert.Contains("constructeur inconnu", Assert.Single(unknown.Issues).Detail);
    }

    [Fact]
    public async Task Progress_IsReported()
    {
        var texts = new List<string>();
        await new DriverPackResolver(_site.Catalog, _site.Store).ResolveAsync(
            Create(new DriverPackReference { Model = "Latitude 5450" }), Request(), OnlineUpdateMode.Download, new Recorder(p => texts.Add(p.Text)));
        Assert.Contains("Lecture des catalogues de pilotes…", texts);
        Assert.Contains(texts, t => t.StartsWith("Téléchargement de Dell Latitude 5450 : ", StringComparison.Ordinal));
        Assert.Contains("Extraction de Dell Latitude 5450…", texts);
    }

    private static Preset Create(params DriverPackReference[] packs)
    {
        var preset = new Preset { Name = "Essai" };
        preset.Drivers.Packs.AddRange(packs);
        return preset;
    }

    private BuildRequest Request(int? build = 26100) => new()
    {
        SourcePath = @"D:\ISO\win11.iso",
        WorkspaceRoot = _site.Sandbox.Folder,
        Indexes = [1],
        KnownImages = [new WimImageInfo { Index = 1, Name = "Windows 11 Pro", Version = "10.0", Build = build, Architecture = ImageArchitecture.Amd64, InstallationType = "Client" }],
    };

    private Task<DriverPackResult> ResolveAsync(Preset preset, OnlineUpdateMode mode = OnlineUpdateMode.Download, int? build = 26100, IDriverPackCatalog? catalog = null) =>
        new DriverPackResolver(catalog ?? _site.Catalog, _site.Store).ResolveAsync(preset, Request(build), mode);

    private sealed class Recorder(Action<OnlineUpdateProgress> report) : IProgress<OnlineUpdateProgress>
    {
        public void Report(OnlineUpdateProgress value) => report(value);
    }
}
