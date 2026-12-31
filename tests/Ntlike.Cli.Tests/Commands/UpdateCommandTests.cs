using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Components.Protections;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Inventory;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;

namespace Ntlike.Cli.Tests.Commands;

public sealed class UpdateCommandTests : IDisposable
{
    private const string Wim = @"D:\Images\install.wim";
    private const string Lcu = "windows11.0-kb5072033-x64.msu";

    private readonly CliTestHost _host = CliTestHost.Windows();
    private readonly TemporaryDirectory _directory = new();

    public UpdateCommandTests()
    {
        _host.Dism.Images = [TestPresets.Edition()];
        _host.Files.Add(Wim);
        _host.Updates.Add(1, "2025-12 Cumulative Update for Windows 11, version 24H2 for x64-based Systems (KB5072033) (26100.7462)", "2025-12-09", Lcu, "windows11.0-kb5043080-x64.msu");
        _host.Updates.Add(2, "2025-12 Cumulative Update for Windows 11, version 24H2 for arm64-based Systems (KB5072033) (26100.7462)", "2025-12-09", "windows11.0-kb5072033-arm64.msu");
        _host.Updates.Add(3, "2025-12 Cumulative Update for .NET Framework 3.5 and 4.8.1 for Windows 11, version 24H2 for x64 (KB5072000)", "2025-12-09", "windows11.0-kb5072000-x64-ndp481.msu");
    }

    public void Dispose()
    {
        _host.Dispose();
        _directory.Dispose();
    }

    [Fact]
    public void List_ComparesTheCatalogWithTheImage()
    {
        var result = Run(160, "updates", "list", Wim);

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains("Windows 11 24H2 x64 (26100.4946)", result.Output);
        Assert.Contains("KB5072033", result.Output);
        Assert.Contains("09/12/2025", result.Output);
        Assert.Contains("à ajouter", result.Output);
        Assert.Contains("aucune", result.Output);
    }

    [Fact]
    public void List_RecentImageWithoutPackageEvidence_StillOffersDotNet()
    {
        var image = TestPresets.Edition();
        image.Created = new DateTime(2025, 12, 20, 0, 0, 0, DateTimeKind.Utc);
        _host.Dism.Images = [image];

        var text = Run(180, "updates", "list", Wim);
        Assert.Contains("présence à vérifier", text.Output);
        var result = _host.Run("updates", "list", Wim, "--json");
        using var document = JsonDocument.Parse(result.Output);
        var dotNet = document.RootElement.GetProperty("updates")[1];
        Assert.Equal(5072000, dotNet.GetProperty("kb").GetInt32());
        Assert.Equal("missing", dotNet.GetProperty("state").GetString());
        Assert.True(dotNet.GetProperty("needsVerification").GetBoolean());
    }

    [Fact]
    public void List_Json()
    {
        var result = _host.Run("updates", "list", Wim, "--json", "--refresh");
        using var document = JsonDocument.Parse(result.Output);
        Assert.Equal("Windows 11 24H2 x64", document.RootElement.GetProperty("windows").GetString());
        var first = document.RootElement.GetProperty("updates")[0];
        Assert.Equal(("cumulative", "missing", 5072033, "2025-12-09"), (
            first.GetProperty("kind").GetString(), first.GetProperty("state").GetString(), first.GetProperty("kb").GetInt32(), first.GetProperty("date").GetString()));
        Assert.All(_host.Updates.Searches, s => Assert.Equal(CatalogRead.Refresh, s.Read));
    }

    [Fact]
    public void List_Mount_ReadsTheInstalledUpdates()
    {
        _host.Services.AddSingleton<IImageInventory>(new Packages(
            new("Package_for_RollupFix~31bf3856ad364e35~amd64~~26100.7462.1.9") { State = 112 },
            new("Package_for_DotNetRollup~31bf3856ad364e35~amd64~~10.0.9321.1") { State = 80 }));

        var text = Run(200, "updates", "list", Wim, "--mount");
        Assert.Equal(ExitCodes.Success, text.ExitCode);
        Assert.Contains("26100.7462", text.Output);
        Assert.Contains("déjà dans l'image", text.Output);

        var result = _host.Run("updates", "list", Wim, "--mount", "--json");
        using var document = JsonDocument.Parse(result.Output);
        var installed = document.RootElement.GetProperty("installed").EnumerateArray().Single();
        Assert.Equal(("install.wim #6", 7462), (installed.GetProperty("image").GetString(), installed.GetProperty("revision").GetInt32()));
        Assert.Equal([112, 80], installed.GetProperty("updates").EnumerateArray().Select(u => u.GetProperty("state").GetInt32()));
        Assert.Equal("included", document.RootElement.GetProperty("updates")[0].GetProperty("state").GetString());
        Assert.All(_host.Dism.Calls.Where(c => c.StartsWith("Mount ", StringComparison.Ordinal)), c => Assert.EndsWith("(lecture seule)", c));
        Assert.Equal(_host.Dism.Calls.Count(c => c.StartsWith("Mount ", StringComparison.Ordinal)), _host.Dism.Calls.Count(c => c.EndsWith(" discard", StringComparison.Ordinal)));
    }

    [Fact]
    public void List_Mount_RefusesAnEsd()
    {
        _host.Files.Add(@"D:\Images\install.esd");
        var result = _host.Run("updates", "list", @"D:\Images\install.esd", "--mount");
        Assert.Equal(ExitCodes.InvalidArguments, result.ExitCode);
        Assert.Contains("ntlike image convert", result.Errors);
        Assert.DoesNotContain(_host.Dism.Calls, c => c.StartsWith("Mount ", StringComparison.Ordinal));
    }

    [Fact]
    public void List_TellsAnEndedSupport_BeforeTheSearch()
    {
        var image = TestPresets.Edition();
        (image.Build, image.InstalledBuild) = (19041, 19045);
        _host.Dism.Images = [image];
        var result = _host.Run("updates", "list", Wim, "--json");
        Assert.Contains("14/10/2025", result.Errors);
        using var document = JsonDocument.Parse(result.Output);
        Assert.Contains("(ESU) ne s'intègrent pas à une image", document.RootElement.GetProperty("support").GetString());
    }

    [Fact]
    public void Cache_ShowsThenDeletes()
    {
        var kept = Path.Combine(Directory.CreateDirectory(Path.Combine(_directory.Path, "Images", "Gardees")).FullName, $"poste-6-{new string('a', 32)}.wim");
        File.WriteAllBytes(kept, new byte[3000]);
        var result = _host.Run("updates", "cache", "--workspace", _directory.Path, "--json");
        using (var document = JsonDocument.Parse(result.Output))
        {
            Assert.Equal(3000, document.RootElement.GetProperty("size").GetProperty("images").GetInt64());
        }

        Assert.Equal(ExitCodes.InvalidArguments, _host.Run("updates", "cache", "--older-than", "3").ExitCode);
        Assert.Equal(ExitCodes.Success, _host.Run("updates", "cache", "--workspace", _directory.Path, "--clear", "--older-than", "3").ExitCode);
        Assert.True(File.Exists(kept));

        var cleared = _host.Run("updates", "cache", "--workspace", _directory.Path, "--clear");
        Assert.Contains("Libéré", cleared.Output);
        Assert.False(File.Exists(kept));
    }

    /// <summary>Magasin de composants d'une image montée.</summary>
    private sealed class Packages(params ImageCbsPackageInfo[] packages) : IImageInventory
    {
        public Task<IReadOnlyList<ImageCbsPackageInfo>> GetPackagesAsync(string imageRoot, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ImageCbsPackageInfo>>(packages);

        public Task<IReadOnlyList<ImageServiceInfo>> GetServicesAsync(string imageRoot, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<ImageTaskInfo>> GetTasksAsync(string imageRoot, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<ImageSystemAppInfo>> GetSystemAppsAsync(string imageRoot, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<ImageDriverInfo>> GetDriversAsync(string imageRoot, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<ImageFileInfo>> ListFolderAsync(string imageRoot, string relativePath, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<long> MeasureAsync(string imageRoot, string relativePath, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<OfflineRegistryKey?> ReadRegistryKeyAsync(string imageRoot, string key, CancellationToken cancellationToken = default) => Task.FromResult<OfflineRegistryKey?>(null);
    }

    [Fact]
    public void Failure_GivesTheAddress()
    {
        _host.Updates.Failure = new UpdateCatalogException(CatalogErrorKind.NotUnderstood, "Page non comprise.", "https://catalogue.test/page");
        foreach (var arguments in new[] { new[] { "updates", "list", Wim }, ["updates", "search", "KB5072033"], ["updates", "get", "KB5072033", "-o", _directory.Path] })
        {
            var result = _host.Run(arguments);
            Assert.Equal(ExitCodes.RemoteServiceFailed, result.ExitCode);
            Assert.Contains("Page non comprise.", result.Errors);
            Assert.Contains("https://catalogue.test/page", result.Errors);
        }
    }

    [Fact]
    public void Search_WorksOnAnySystem()
    {
        _host.Host.IsWindows = false;
        _host.Updates.HasMore = true;
        var result = Run(220, "updates", "search", "KB5072033");
        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains("00000001-1111-4222-8333-444455556666", result.Output);
        Assert.Contains("00000002-1111-4222-8333-444455556666", result.Output);
        Assert.Contains("--page 2", result.Errors);

        var none = _host.Run("updates", "search", "introuvable", "--page", "3");
        Assert.Equal(ExitCodes.Success, none.ExitCode);
        Assert.Contains("aucun résultat", none.Errors);
        Assert.Equal(("introuvable", 3, CatalogRead.Normal), _host.Updates.Searches[^1]);

        using var document = JsonDocument.Parse(_host.Run("updates", "search", "KB5072000", "--json").Output);
        Assert.Equal("KB5072000", document.RootElement.GetProperty("query").GetString());
        Assert.Equal(1, document.RootElement.GetProperty("updates").GetArrayLength());
    }

    [Fact]
    public void Get_Source_FillsTheFolderOfTheVersion()
    {
        var result = _host.Run("updates", "get", Wim, "--output", _directory.Path, "--json");
        Assert.Equal(ExitCodes.Success, result.ExitCode);
        using var document = JsonDocument.Parse(result.Output);
        var folder = Path.Combine(_directory.Path, "Windows11-24H2-x64");
        Assert.Equal(folder, document.RootElement.GetProperty("folder").GetString());
        Assert.Equal(2, document.RootElement.GetProperty("updates").GetArrayLength());
        Assert.True(File.Exists(Path.Combine(folder, "KB5072033", Lcu)));
        Assert.True(File.Exists(Path.Combine(folder, "KB5072033", "windows11.0-kb5043080-x64.msu")));
        Assert.True(File.Exists(Path.Combine(folder, "KB5072000", "windows11.0-kb5072000-x64-ndp481.msu")));

        // Déjà là : rien n'est repris.
        var count = _host.Updates.Downloads.Count;
        _host.Run("updates", "get", Wim, "--output", _directory.Path);
        Assert.Equal(count, _host.Updates.Downloads.Count);
    }

    [Fact]
    public void Get_Kb_AsksWhichOne()
    {
        _host.Host.IsWindows = false;
        var several = Run(220, "updates", "get", "KB5072033", "-o", _directory.Path);
        Assert.Equal(ExitCodes.InvalidArguments, several.ExitCode);
        Assert.Contains("--architecture", several.Errors);
        Assert.Contains("00000002-1111-4222-8333-444455556666", several.Errors);
        Assert.Empty(_host.Updates.Downloads);

        var one = _host.Run("updates", "get", "5072033", "--architecture", "arm64", "-o", _directory.Path);
        Assert.Equal(ExitCodes.Success, one.ExitCode);
        Assert.Equal(["windows11.0-kb5072033-arm64.msu"], _host.Updates.Downloads);

        Assert.Equal(ExitCodes.Success, _host.Run("updates", "get", "KB5072033", "--all", "-o", _directory.Path).ExitCode);
        Assert.Equal(3, _host.Updates.Downloads.Count);
        Assert.Equal(ExitCodes.RemoteServiceFailed, _host.Run("updates", "get", "KB1234567", "-o", _directory.Path).ExitCode);
    }

    [Fact]
    public void Get_Identifier()
    {
        _host.Host.IsWindows = false;
        var result = _host.Run("updates", "get", "00000003-1111-4222-8333-444455556666", "-o", _directory.Path);
        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.True(File.Exists(Path.Combine(_directory.Path, "KB5072000", "windows11.0-kb5072000-x64-ndp481.msu")));
    }

    [Theory]
    [InlineData("updates", "get", "KB5072033")]
    [InlineData("updates", "get", "KB5072033", "-o", "x", "--architecture", "ppc")]
    [InlineData("updates", "search", " ")]
    [InlineData("updates", "search", "a", "--page", "0")]
    [InlineData("updates", "list", "a.wim", "--index", "0")]
    public void InvalidArguments_AreRefused(params string[] arguments) => Assert.Equal(ExitCodes.InvalidArguments, _host.Run(arguments).ExitCode);

    [Fact]
    public void List_NeedsWindows()
    {
        _host.Host.IsWindows = false;
        Assert.Equal(ExitCodes.WindowsRequired, _host.Run("updates", "list", Wim).ExitCode);
    }

    [Fact]
    public void Build_DownloadsTheUpdatesAndAddsThem()
    {
        _host.Runner.Handler = _ => FakeProcessRunner.Ok();
        var result = Build("--yes");
        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains(Lcu, _host.Updates.Downloads);
        Assert.Contains("Téléchargement de KB5072033…", result.Output);
        Assert.Contains(_host.Runner.Requests, r => r.Arguments.Contains("/Add-Package", StringComparison.Ordinal) && r.Arguments.Contains(Lcu, StringComparison.Ordinal));
        Assert.Empty(PresetSerializer.LoadFile(_directory.File("preset.ntlike.json")).Preset.Updates.Packages);
    }

    [Fact]
    public void Resume_RefusesAFileThatChanged_WhilePlanAndValidateDoNotReadIt()
    {
        _host.Runner.Handler = _ => FakeProcessRunner.Ok();
        Assert.Equal(ExitCodes.Success, Build("--yes").ExitCode);
        var path = Directory.GetFiles(_directory.Path, Lcu, SearchOption.AllDirectories).Single();
        var written = File.GetLastWriteTimeUtc(path);
        var bytes = File.ReadAllBytes(path);
        bytes[0] ^= 1;
        File.WriteAllBytes(path, bytes);
        File.SetLastWriteTimeUtc(path, written);
        var requests = _host.Runner.Requests.Count;

        var resumed = Build("--yes", "--start-at", "etape:inconnue");
        Assert.Equal(ExitCodes.ValidationFailed, resumed.ExitCode);
        Assert.Contains("NTL-UPD-025", resumed.Output);
        Assert.Equal(requests, _host.Runner.Requests.Count);

        foreach (var command in new[] { "validate", "plan" })
        {
            var result = Run(200, command, Save(), "--source", Wim, "--index", "6", "--workspace", _directory.Path);
            Assert.Equal(ExitCodes.Success, result.ExitCode);
            Assert.DoesNotContain("Contrôle de KB", result.All);
        }
    }

    [Fact]
    public void WhatIf_AndPlan_OnlyNameThem()
    {
        var simulated = Build("--what-if");
        Assert.Equal(ExitCodes.Success, simulated.ExitCode);
        Assert.Contains("NTL-UPD-023", simulated.Output);
        var plan = Run(200, "plan", Save(), "--source", Wim, "--index", "6", "--workspace", _directory.Path, "--commands");
        Assert.Contains(Lcu, plan.Output);
        Assert.Empty(_host.Updates.Downloads);
    }

    [Fact]
    public void Validate_NeverSearches()
    {
        var result = _host.Run("validate", Save(), "--source", Wim, "--index", "6", "--workspace", _directory.Path);
        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains("À chercher au lancement", string.Join(' ', result.Output.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));
        Assert.Empty(_host.Updates.Searches);
    }

    [Fact]
    public void Build_WithoutNetwork_IsRefused_ThenGoesOnWithoutThem()
    {
        _host.Runner.Handler = _ => FakeProcessRunner.Ok();
        _host.Updates.Failure = new UpdateCatalogException(CatalogErrorKind.Network, "Catalogue injoignable.", "https://catalogue.test/");
        var refused = Build("--yes");
        Assert.Equal(ExitCodes.ValidationFailed, refused.ExitCode);
        Assert.Contains("NTL-UPD-025", refused.Output);
        Assert.Empty(_host.Runner.Requests);
        Assert.Equal(ExitCodes.Success, Build("--yes", "--no-online-updates").ExitCode);
    }

    [Fact]
    public void PresetShow_NamesTheKinds() =>
        Assert.Contains("Mises à jour cherchées en ligne", _host.Run("preset", "show", Save()).Output);

    [Fact]
    public void ExportScript_OffWindows_SaysThatTheFilesAreMissing()
    {
        _host.Host.IsWindows = false;
        var script = _directory.File("build.ps1");
        var result = _host.Run("export-script", Save(), "--source", Wim, "--output", script);
        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.True(File.Exists(script));
        Assert.Empty(_host.Updates.Downloads);
    }

    private CliResult Build(params string[] options) =>
        _host.Run(["build", Save(), "--source", Wim, "--index", "6", "--workspace", _directory.Path, "--log", _directory.File("build.log"), .. options]);

    private string Save()
    {
        var preset = TestPresets.Simple();
        preset.Updates.Online = new OnlineUpdateOptions { Enabled = true, Kinds = [UpdateKind.Cumulative, UpdateKind.DotNet] };
        var path = _directory.File("preset.ntlike.json");
        File.WriteAllText(path, PresetSerializer.Save(preset));
        return path;
    }

    private CliResult Run(int width, params string[] arguments)
    {
        _host.Width = width;
        try
        {
            return _host.Run(arguments);
        }
        finally
        {
            _host.Width = null;
        }
    }
}
