using System.Globalization;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;
using Ntlike.Core.Presets;
using Ntlike.Core.Updates;

namespace Ntlike.Core.Tests.Downloads.Updates;

public sealed class UpdateAdvisorTests : IDisposable
{
    private readonly CatalogSite _site = new();
    private int _next;

    public void Dispose() => _site.Dispose();

    public static TheoryData<WindowsFamily, int> Releases()
    {
        var data = new TheoryData<WindowsFamily, int>();
        foreach (var release in WindowsReleases.All)
        {
            data.Add(release.Family, release.Build);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Releases))]
    public async Task EveryRelease_GetsItsOwnUpdates(WindowsFamily family, int build)
    {
        FillCatalog();
        var release = WindowsReleases.All.Single(r => r.Family == family && r.Build == build);
        using var catalog = _site.CreateCatalog();
        var advices = await new UpdateAdvisor(catalog).AdviseAsync(new UpdateTarget { Release = release, Architecture = ImageArchitecture.Amd64, Revision = 1 });

        Assert.Equal(UpdateAdvisor.Kinds.Where(k => UpdateAdvisor.Exists(k, release)), advices.Select(a => a.Kind));
        Assert.All(advices, a =>
        {
            Assert.Equal(UpdateAdviceState.Missing, a.State);
            Assert.Equal(a.Kind, a.Title!.Kind);
            Assert.False(a.Title.IsPreview);
            Assert.True(a.Title.IsFor(release, ImageArchitecture.Amd64), a.Update!.Title);
            Assert.Equal(new DateOnly(2025, 12, 9), a.Update!.Date);
        });
    }

    [Fact]
    public async Task Queries_FollowTheDocumentedForm()
    {
        Assert.Equal("-Dynamic Cumulative Update for Windows 11 version 24H2 for x64", UpdateAdvisor.Query(UpdateKind.Cumulative, Find(26100), ImageArchitecture.Amd64));
        Assert.Equal("-Dynamic Cumulative Update for Windows 10 version 1809 for Arm64", UpdateAdvisor.Query(UpdateKind.Cumulative, Find(17763), ImageArchitecture.Arm64));
        Assert.Equal("Setup Dynamic Update for Microsoft server operating system version 24H2 for x64", UpdateAdvisor.Query(UpdateKind.SetupDynamicUpdate, Find(26100, server: true), ImageArchitecture.Amd64));
        Assert.Equal("Security Monthly Quality Rollup for Windows Server 2012 R2 for x64", UpdateAdvisor.Query(UpdateKind.Cumulative, Find(9600, server: true), ImageArchitecture.Amd64));

        FillCatalog();
        using var catalog = _site.CreateCatalog();
        await new UpdateAdvisor(catalog).AdviseAsync(Target(26200), [UpdateKind.Cumulative]);
        Assert.Equal("/Search.aspx?q=-Dynamic Cumulative Update for Windows 11 version 25H2 for x64", Assert.Single(_site.Requests));
    }

    [Theory]
    [InlineData(1, UpdateAdviceState.Missing)]
    [InlineData(7461, UpdateAdviceState.Missing)]
    [InlineData(7462, UpdateAdviceState.Included)]
    [InlineData(8000, UpdateAdviceState.Included)]
    public async Task Cumulative_IsComparedByRevision(int revision, UpdateAdviceState expected)
    {
        Add("2025-12 Cumulative Update for Windows 11, version 25H2 for x64-based Systems (KB5072033) (26200.7462)", "12/9/2025");
        var advice = await One(Target(26200) with { Revision = revision, Date = new DateOnly(2025, 9, 1) }, UpdateKind.Cumulative);
        Assert.Equal(expected, advice.State);
    }

    [Theory]
    [InlineData("2020-01-01", false)]
    [InlineData("2025-12-09", true)]
    [InlineData("2025-12-20", true)]
    [InlineData(null, false)]
    public async Task ImageDateAlone_NeverProvesInstallation(string? date, bool verify)
    {
        Add("2025-12 Cumulative Update for .NET Framework 3.5 and 4.8.1 for Windows 11, version 25H2 for x64 (KB5072000)", "12/9/2025");
        var advice = await One(Target(26200) with { Date = date is null ? null : DateOnly.Parse(date, CultureInfo.InvariantCulture) }, UpdateKind.DotNet);
        Assert.Equal(UpdateAdviceState.Missing, advice.State);
        Assert.Equal(verify, advice.NeedsVerification);
    }

    [Theory]
    [InlineData("Package_for_KB5072000", "amd64", 112, true)]
    [InlineData("Package_for_KB5072000", "arm64", 112, false)]
    [InlineData("Package_for_KB5072000", "amd64", 80, false)]
    [InlineData("Package_for_KB50720001", "amd64", 112, false)]
    [InlineData("Other_KB5072000", "amd64", 112, false)]
    public async Task OnlyAnInstalledCbsIdentityForThisImageConfirmsTheKb(string name, string architecture, int state, bool included)
    {
        Add("2025-12 Cumulative Update for .NET Framework 3.5 and 4.8.1 for Windows 11, version 25H2 for x64 (KB5072000)", "12/9/2025");
        var target = Target(26200) with { Date = new DateOnly(2025, 12, 20) };
        var package = new ImageCbsPackageInfo($"{name}~31bf3856ad364e35~{architecture}~~10.0.1.1") { State = state };
        var advice = await One(target.WithInstalledPackages([package]), UpdateKind.DotNet);
        Assert.Equal(included ? UpdateAdviceState.Included : UpdateAdviceState.Missing, advice.State);
        Assert.Equal(!included, advice.NeedsVerification);
    }

    [Fact]
    public async Task Offline_AnOldVerdictDoesNotTransferBetweenImages()
    {
        Add("2025-12 Cumulative Update for .NET Framework 3.5 and 4.8.1 for Windows 11, version 25H2 for x64 (KB5072000)", "12/9/2025");
        var target = Target(26200) with { Date = new DateOnly(2025, 12, 20), Revision = 7462 };
        var package = new ImageCbsPackageInfo("Package_for_KB5072000~31bf3856ad364e35~amd64~~10.0.1.1") { State = 112 };
        var serviced = target.WithInstalledPackages([package]);
        var online = await One(serviced, UpdateKind.DotNet);
        var answer = new StoredAnswer
        {
            Kind = online.Kind, Update = online.Update, ReadAt = online.ReadAt!.Value.AddHours(1),
            WasIncluded = true, ImageRevision = serviced.Revision, ImageDate = serviced.Date,
        };

        using var catalog = _site.CreateCatalog();
        var advisor = new UpdateAdvisor(catalog);
        var other = Assert.Single(await advisor.RecallAsync(target, [online.Kind], false, [answer], CancellationToken.None));
        Assert.Equal(UpdateAdviceState.Missing, other.State);
        Assert.True(other.NeedsVerification);
        var same = Assert.Single(await advisor.RecallAsync(serviced, [online.Kind], false, [answer], CancellationToken.None));
        Assert.Equal(UpdateAdviceState.Included, same.State);
    }

    /// <summary>Les anciens dossiers ne disent pas depuis quelle cumulative la pile est comprise, seulement si leur image l'avait.</summary>
    [Theory]
    [InlineData(true, 8146, UpdateAdviceState.Included)]
    [InlineData(true, 8027, UpdateAdviceState.Missing)]
    [InlineData(false, 8146, UpdateAdviceState.Missing)]
    public async Task ServicingStack_OfAnOldFolder_IsJudgedByTheLevelOfItsImage(bool wasIncluded, int revision, UpdateAdviceState expected)
    {
        Add("2021-08 Servicing Stack Update for Windows 10 Version 1809 for x64-based Systems (KB5005112)", "8/10/2021");
        var stack = await One(Target(17763), UpdateKind.ServicingStack);
        var answer = new StoredAnswer { Kind = stack.Kind, Update = stack.Update, ReadAt = stack.ReadAt!.Value, WasIncluded = wasIncluded, ImageRevision = 8146 };
        using var catalog = _site.CreateCatalog();
        var advice = Assert.Single(await new UpdateAdvisor(catalog).RecallAsync(Target(17763) with { Revision = revision }, [stack.Kind], false, [answer], CancellationToken.None));
        Assert.Equal(expected, advice.State);
    }

    [Fact]
    public async Task ServicingStack_OlderThanTheImageLevel_IsIncluded()
    {
        Add("2021-08 Servicing Stack Update for Windows 10 Version 1809 for x64-based Systems (KB5005112)", "8/10/2021");
        Add("2025-11 Cumulative Update for Windows 10 Version 1809 for x64-based Systems (KB5068791) (17763.8027)", "11/11/2025");
        Add("2025-12 Cumulative Update for Windows 10 Version 1809 for x64-based Systems (KB5071544) (17763.8146)", "12/9/2025");
        using var catalog = _site.CreateCatalog();
        var advisor = new UpdateAdvisor(catalog);
        UpdateKind[] kinds = [UpdateKind.ServicingStack, UpdateKind.Cumulative];
        var old = await advisor.AdviseAsync(Target(17763) with { Revision = 316, Date = new DateOnly(2019, 2, 1) }, kinds);
        Assert.All(old, a => Assert.Equal(UpdateAdviceState.Missing, a.State));
        var serviced = await advisor.AdviseAsync(Target(17763) with { Revision = 8027, Date = new DateOnly(2019, 2, 1) }, kinds);
        Assert.Equal([UpdateAdviceState.Missing, UpdateAdviceState.Included], serviced.Select(a => a.State));
    }

    [Fact]
    public async Task Previews_OnlyWhenAsked()
    {
        Add("2025-12 Cumulative Update for Windows 11, version 25H2 for x64-based Systems (KB5072033) (26200.7462)", "12/9/2025");
        Add("2025-12 Cumulative Update Preview for Windows 11, version 25H2 for x64-based Systems (KB5074000) (26200.7600)", "12/22/2025");
        using var catalog = _site.CreateCatalog();
        var advisor = new UpdateAdvisor(catalog);
        Assert.Equal(5072033, (await advisor.AdviseAsync(Target(26200), [UpdateKind.Cumulative]))[0].Title!.Kb);
        Assert.Equal(5074000, (await advisor.AdviseAsync(Target(26200), [UpdateKind.Cumulative], includePreviews: true))[0].Title!.Kb);
    }

    [Fact]
    public async Task VersionAbsentFromTheTitles_FallsBackToTheSameServicing()
    {
        Add("2026-12 Cumulative Update for Windows 11, version 25H2 for x64-based Systems (KB5099999) (26200.9999)", "12/8/2026");
        Assert.Equal(5099999, (await One(Target(26300), UpdateKind.Cumulative)).Title!.Kb);
        Assert.Equal(UpdateAdviceState.NotFound, (await One(Target(28000), UpdateKind.Cumulative)).State);
    }

    [Fact]
    public async Task ManyPreviewsFirst_NextPagesAreRead()
    {
        for (var i = 0; i < 30; i++)
        {
            Add($"2026-01 Cumulative Update Preview for Windows 11, version 25H2 for x64-based Systems (KB{6000000 + i}) (26200.{9000 + i})", "1/27/2026");
        }

        Add("2025-12 Cumulative Update for Windows 11, version 25H2 for x64-based Systems (KB5072033) (26200.7462)", "12/9/2025");
        Assert.Equal(5072033, (await One(Target(26200), UpdateKind.Cumulative)).Title!.Kb);
        Assert.Equal(2, _site.Requests.Count);
    }

    [Fact]
    public async Task Unreachable_FailsOnce()
    {
        _site.IsDown = true;
        using var catalog = _site.CreateCatalog();
        var advices = await new UpdateAdvisor(catalog).AdviseAsync(Target(26200));
        Assert.Equal(4, advices.Count);
        Assert.All(advices, a => Assert.Equal((UpdateAdviceState.Failed, CatalogErrorKind.Network), (a.State, a.Error!.Kind)));
        Assert.Single(_site.Requests);
    }

    [Fact]
    public async Task ServerError_LeavesTheOtherKinds()
    {
        FillCatalog();
        _site.Pages.Enqueue(CatalogPages.ServerError);
        _site.Pages.Enqueue(CatalogPages.ServerError);
        using var catalog = _site.CreateCatalog();
        var advices = await new UpdateAdvisor(catalog).AdviseAsync(Target(26200));
        Assert.Equal(UpdateAdviceState.Failed, advices[0].State);
        Assert.All(advices.Skip(1), a => Assert.Equal(UpdateAdviceState.Missing, a.State));
    }

    [Fact]
    public void Targets_FollowTheProcessedImages()
    {
        Assert.Equal(ImageTargets.Install, UpdateAdvisor.Targets(UpdateKind.Cumulative, new BootImageOptions()));
        Assert.Equal(ImageTargets.None, UpdateAdvisor.Targets(UpdateKind.SafeOS, new BootImageOptions { Enabled = true }));
        var all = new BootImageOptions { Enabled = true, ServiceWinRE = true };
        Assert.Equal(ImageTargets.Install | ImageTargets.Boot | ImageTargets.WinRE, UpdateAdvisor.Targets(UpdateKind.Cumulative, all));
        Assert.Equal(ImageTargets.WinRE, UpdateAdvisor.Targets(UpdateKind.SafeOS, all));
        Assert.Equal(ImageTargets.Install, UpdateAdvisor.Targets(UpdateKind.DotNet, all));
        Assert.Equal(ImageTargets.Install | ImageTargets.BootSetup, UpdateAdvisor.Targets(UpdateKind.Cumulative, new BootImageOptions { Enabled = true, ProcessWinPE = false }));
    }

    [Fact]
    public void Target_OfAnEdition()
    {
        var image = new WimImageInfo { Index = 1, Name = "Windows Server 2022", Version = "10.0.20348", Build = 20348, ServicePackBuild = 587, Architecture = ImageArchitecture.Amd64, InstallationType = "Server", Created = new DateTime(2022, 3, 3) };
        var target = UpdateTarget.From(image)!;
        Assert.Equal(("Windows Server 2022 x64", "Server2022-x64", 587, new DateOnly(2022, 3, 3)), (target.Name, target.FolderName, target.Revision, target.Date));
        Assert.Null(UpdateTarget.From(new WimImageInfo { Index = 1, Name = "?", Version = "10.0.12345", Build = 12345, Architecture = ImageArchitecture.Amd64 }));
    }

    /// <summary>
    /// Le fichier d'un support Windows 10 22H2 dit 19041 : ses mises à jour sont celles de la plus récente des versions possibles, jamais la
    /// dernière que « version 2004 » ait eue.
    /// </summary>
    [Fact]
    public async Task AnUncertainVersion_GetsTheUpdatesOfTheMostRecent()
    {
        Add("2021-12 Cumulative Update for Windows 10 Version 2004 for x64-based Systems (KB5008212)", "12/14/2021");
        Add("2025-10 Cumulative Update for Windows 10 Version 22H2 for x64-based Systems (KB5066791)", "10/14/2025");
        var target = UpdateTarget.From(new WimImageInfo { Index = 1, Build = 19041, ServicePackBuild = 3803, EditionId = "Professional", InstallationType = "Client", Architecture = ImageArchitecture.Amd64 })!;
        Assert.Equal(("Windows 10 2004 à 22H2 x64", "Windows10-19041-x64"), (target.Name, target.FolderName));

        var advice = await One(target, UpdateKind.Cumulative);
        Assert.Equal((5066791, UpdateAdviceState.Missing), (advice.Title!.Kb, advice.State));
        Assert.Contains("version 22H2", Uri.UnescapeDataString(advice.Address), StringComparison.Ordinal);
        Assert.True(advice.Title.IsFor(target.Release, ImageArchitecture.Amd64));

        // Le registre de l'image montée dit laquelle : elle est alors nommée, avec son dossier et la fin de son support.
        var read = target.With(new SourceUpdates(new ImageUpdates("install.wim #1"), null, null) { InstalledBuild = 19045 });
        Assert.Equal(("Windows 10 22H2 x64", "Windows10-22H2-x64", new DateOnly(2025, 10, 14)), (read.Name, read.FolderName, read.Support!.End));
        Assert.Same(target, target.WithInstalledBuild(26200));
    }

    /// <summary>Un build choisi nomme la version à chercher d'abord ; l'ancien dossier de ses fichiers sert encore.</summary>
    [Fact]
    public async Task AnUncertainVersion_FollowsTheChosenBuild()
    {
        FillCatalog();
        Add("2025-09 Cumulative Update for Windows 11 Version 24H2 for x64-based Systems (KB5065426) (26100.6584)", "9/9/2025");
        var target = UpdateTarget.From(new WimImageInfo { Index = 1, Build = 26100, EditionId = "Professional", Architecture = ImageArchitecture.Amd64 })! with { Chosen = UpdateChoice.Parse("26100.6584") };
        Assert.Equal(5065426, (await One(target, UpdateKind.Cumulative)).Title!.Kb);
        Assert.Contains("version 24H2", _site.Requests[0], StringComparison.Ordinal);

        var root = Directory.CreateTempSubdirectory("ntlike-dossiers-").FullName;
        try
        {
            Assert.Equal(Path.Combine(root, "Windows11-26100-x64"), UpdateStore.For(root, target).Folder);
            Directory.CreateDirectory(Path.Combine(root, "Windows11-24H2-x64"));
            Assert.Equal(Path.Combine(root, "Windows11-24H2-x64"), UpdateStore.For(root, target).Folder);
            Directory.CreateDirectory(Path.Combine(root, "Windows11-26100-x64"));
            Assert.Equal(Path.Combine(root, "Windows11-26100-x64"), UpdateStore.For(root, target).Folder);

            // Monter l'image dit laquelle : ses fichiers sont toujours là. Un LTSC, un serveur ou une autre base ont les leurs.
            var read = target.WithInstalledBuild(26200);
            Assert.Equal("Windows11-25H2-x64", read.FolderName);
            Assert.Equal(Path.Combine(root, "Windows11-26100-x64"), UpdateStore.For(root, read).Folder);
            Assert.Equal(Path.Combine(root, "Windows11-24H2-x64"), UpdateStore.For(root, Target(26100)).Folder);
            Assert.Equal(Path.Combine(root, "Windows11-26100-x64"), UpdateStore.For(root, Target(26300)).Folder);
            Assert.Equal(Path.Combine(root, "Windows11-23H2-x64"), UpdateStore.For(root, Target(22631)).Folder);
            Assert.Equal(Path.Combine(root, "Windows11-25H2-x64"), UpdateStore.For(root, Target(26200) with { EditionId = "EnterpriseS" }).Folder);
            Assert.Equal(Path.Combine(root, "Server2025-x64"), UpdateStore.For(root, new UpdateTarget { Release = Find(26100, server: true), Architecture = ImageArchitecture.Amd64 }).Folder);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static WindowsRelease Find(int build, bool server = false) => WindowsReleases.Find(build, server)!;

    private static UpdateTarget Target(int build) => new() { Release = Find(build), Architecture = ImageArchitecture.Amd64 };

    private async Task<UpdateAdvice> One(UpdateTarget target, UpdateKind kind)
    {
        using var catalog = _site.CreateCatalog();
        return Assert.Single(await new UpdateAdvisor(catalog).AdviseAsync(target, [kind]));
    }

    private void Add(string title, string date, string products = "Windows") =>
        _site.Updates.Add(new SiteUpdate(CatalogSite.Id(++_next), title, date) { Products = products });

    /// <summary>Trois mois de mises à jour pour toutes les versions et deux architectures, avec les pièges habituels.</summary>
    private void FillCatalog()
    {
        var kb = 5_000_000;
        foreach (var (month, date) in new[] { ("2025-10", "10/14/2025"), ("2025-11", "11/11/2025"), ("2025-12", "12/9/2025") })
        {
            foreach (var release in WindowsReleases.All)
            {
                foreach (var architecture in new[] { "x64", "arm64" })
                {
                    var system = release switch
                    {
                        { Family: WindowsFamily.Server, Build: 26100 } => "Microsoft server operating system version 24H2",
                        { Family: WindowsFamily.Server, Build: 25398 } => "Microsoft server operating system, version 23H2",
                        { Family: WindowsFamily.Server, Build: 20348 } => "Microsoft server operating system version 21H2",
                        { Family: WindowsFamily.Server, Build: 7601 } => "Windows Server 2008 R2",
                        { Family: WindowsFamily.Server } => release.Name,
                        { Build: 22000 or 10240 } => release.FamilyName,
                        _ => release.FamilyName + " Version " + release.Label,
                    };
                    var legacy = release.Build < 10240;
                    Add($"{month} {(legacy ? "Security Monthly Quality Rollup" : "Cumulative Update")} for {system} for {architecture}-based Systems (KB{++kb})", date);
                    Add($"{month} {(legacy ? "Security and Quality Rollup" : "Cumulative Update")} for .NET Framework 3.5 and 4.8 for {system} for {architecture} (KB{++kb})", date);
                    Add($"{month} Servicing Stack Update for {system} for {architecture}-based Systems (KB{++kb})", date);
                    if (!legacy)
                    {
                        Add($"{month} Dynamic Cumulative Update for {system} for {architecture}-based Systems (KB{kb})", date);
                        Add($"{month} Cumulative Update Preview for {system} for {architecture}-based Systems (KB{++kb})", date.Replace("/2025", "/2026", StringComparison.Ordinal));
                        var windows10 = release.Family == WindowsFamily.Windows10;
                        Add($"{month} {(windows10 ? string.Empty : "Safe OS ")}Dynamic Update for {system} for {architecture}-based Systems (KB{++kb})", date, "Windows Safe OS Dynamic Update");
                        Add($"{month} {(windows10 ? string.Empty : "Setup ")}Dynamic Update for {system} for {architecture}-based Systems (KB{++kb})", date, "Windows 10 and later Dynamic Update");
                    }
                }
            }
        }
    }
}
