using System.Globalization;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Updates;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Downloads.Updates;

/// <summary>Build choisi (<c>updates.online.build</c>) au lieu du plus récent.</summary>
public sealed class ChosenBuildTests : IDisposable
{
    private readonly CatalogSite _site = new();
    private readonly DownloadSandbox _sandbox = new();
    private readonly ManualTime _time = new();

    /// <summary>Quarante mois : la mise à jour choisie est loin de la première page.</summary>
    public ChosenBuildTests()
    {
        for (var i = 0; i < 160; i++)
        {
            var date = new DateOnly(2025, 12, 9).AddDays(-7 * i);
            var text = date.ToString("M/d/yyyy", CultureInfo.InvariantCulture);
            var month = date.ToString("yyyy-MM", CultureInfo.InvariantCulture);
            _site.Updates.Add(new SiteUpdate(CatalogSite.Id(1000 + i), $"{month} Cumulative Update for Windows 11, version 25H2 for x64-based Systems (KB{5072000 - i}) (26200.{7462 - i})", text)
            {
                Files = [($"windows11.0-kb{5072000 - i}-x64_a.msu", DownloadSandbox.RandomBytes(500, i))],
            });
            _site.Updates.Add(new SiteUpdate(CatalogSite.Id(3000 + i), $"{month} Setup Dynamic Update for Windows 11 Version 25H2 for x64-based Systems (KB{5082000 - i})", text)
            {
                Products = "Windows 11 and later Dynamic Update", Files = [($"windows11.0-kb{5082000 - i}-x64_a.cab", DownloadSandbox.RandomBytes(100, i))],
            });
        }
    }

    public void Dispose()
    {
        _site.Dispose();
        _sandbox.Dispose();
    }

    [Theory]
    [InlineData("26100.4349", "26100.4349")]
    [InlineData(" 10.0.26200.7462 ", "26200.7462")]
    [InlineData("kb5060842", "KB5060842")]
    [InlineData("KB 5060842", "KB5060842")]
    [InlineData("", null)]
    [InlineData(null, null)]
    [InlineData("24H2", null)]
    [InlineData("26100", null)]
    public void Text_IsABuildOrAnArticle(string? text, string? expected) => Assert.Equal(expected, UpdateChoice.Parse(text)?.ToString());

    [Theory]
    [InlineData("26200.7332", 130)]
    [InlineData("KB5071870", 130)]
    [InlineData("26200.7462", 0)]
    public async Task ChosenBuild_IsFoundFarInTheCatalog_AndTheOthersStopAtItsDate(string build, int position)
    {
        var result = await ResolveAsync(build, OnlineUpdateMode.Search);
        Assert.Equal([5072000 - position, 5082000 - position], result.Updates.Select(u => u.Kb!.Value));
        Assert.Equal([CatalogSite.Id(1000 + position), CatalogSite.Id(3000 + position)], result.Updates.Select(u => u.Id));
        Assert.DoesNotContain(result.Issues, i => i.Severity == IssueSeverity.Error);
    }

    [Fact]
    public async Task UnknownBuild_IsAnError_NeverAnotherBuild()
    {
        await ResolveAsync(null, OnlineUpdateMode.Download);
        var result = await ResolveAsync("26200.1234", OnlineUpdateMode.Download);
        Assert.Empty(result.Updates);
        var error = Assert.Single(result.Issues, i => i.Severity == IssueSeverity.Error);
        Assert.Equal(UpdateIssueCodes.OnlineUnavailable, error.Code);
        Assert.Contains("Le catalogue n'a pas 26200.1234 pour Windows 11 25H2 x64.", error.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ImageBeyondTheChosenBuild_IsSaid()
    {
        var result = await ResolveAsync("26200.7400", OnlineUpdateMode.Search, revision: 7450);
        Assert.DoesNotContain(result.Updates, u => u.Kind == UpdateKind.Cumulative);
        var warning = Assert.Single(result.Issues, i => i.Code == UpdateIssueCodes.OnlineBuildPassed);
        Assert.Equal("L'image est déjà au-delà du build choisi : 26200.7450, pour 26200.7400.", warning.Message);
    }

    [Fact]
    public async Task WithoutTheCatalog_TheChosenFilesServe_AndTheLatestKeepTheirOwnAnswer()
    {
        await ResolveAsync("26200.7400", OnlineUpdateMode.Download);
        await ResolveAsync(null, OnlineUpdateMode.Download);
        _site.IsDown = true;
        Assert.Equal([5071938, 5081938], (await ResolveAsync("26200.7400", OnlineUpdateMode.Resume)).Updates.Select(u => u.Kb!.Value));
        Assert.Equal([5072000, 5082000], (await ResolveAsync(null, OnlineUpdateMode.Resume)).Updates.Select(u => u.Kb!.Value));
        _time.Advance(TimeSpan.FromDays(10));
        Assert.Equal([5071938, 5081938], (await ResolveAsync("26200.7400", OnlineUpdateMode.Download)).Updates.Select(u => u.Kb!.Value));
    }

    private Task<OnlineUpdateResult> ResolveAsync(string? build, OnlineUpdateMode mode, int revision = 1)
    {
        var preset = new Preset { Name = "Essai" };
        preset.Updates.Online = new OnlineUpdateOptions { Enabled = true, Build = build, Kinds = [UpdateKind.Cumulative, UpdateKind.SetupDynamicUpdate] };
        var request = new BuildRequest
        {
            SourcePath = @"D:\ISO\win11.iso",
            WorkspaceRoot = _sandbox.Folder,
            Indexes = [1],
            KnownImages = [new WimImageInfo { Index = 1, Name = "Windows 11 Pro", Version = "10.0.26200", Build = 26200, ServicePackBuild = revision, Architecture = ImageArchitecture.Amd64, InstallationType = "Client" }],
        };
        return new OnlineUpdateResolver(_site.CreateCatalog(_sandbox.At("cache"), _time), _site.CreateDownloader(), _time).ResolveAsync(preset, request, mode);
    }
}
