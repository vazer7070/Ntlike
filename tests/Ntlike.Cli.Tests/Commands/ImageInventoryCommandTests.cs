using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Dism;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;
using Ntlike.Core.Presets;

namespace Ntlike.Cli.Tests.Commands;

/// <summary>Contenu d'une image montée.</summary>
public sealed class ImageInventoryCommandTests : IDisposable
{
    private readonly TemporaryDirectory _directory = new();
    private readonly List<CliTestHost> _hosts = [];

    public ImageInventoryCommandTests() => Directory.CreateDirectory(_directory.File("Windows"));

    public void Dispose()
    {
        _hosts.ForEach(h => h.Dispose());
        _directory.Dispose();
    }

    [Fact]
    public void Administrator_SeesEverything()
    {
        var host = Host(CliTestHost.Windows(elevated: true));
        host.Dism.Apps.Add(new AppxPackageInfo { DisplayName = "Microsoft.XboxApp", Version = "1.2", PackageName = "Microsoft.XboxApp_1.2_neutral_~_8wekyb3d8bbwe" });
        host.Dism.Features.Add(new FeatureInfo { Name = "TelnetClient", State = FeatureState.Disabled });

        var text = host.Run("image", "inventory", _directory.Path);
        var json = host.Run("image", "inventory", _directory.Path, "--json");
        var search = host.Run("image", "inventory", _directory.Path, "--search", "XBOX");

        Assert.True(text.ExitCode == ExitCodes.Success, text.All);
        Assert.All(["Microsoft.XboxApp", "TelnetClient", "DiagTrack", "automatique (différé)", "ScheduledDefrag", "oem1.inf", "Package_A", "masqué", "ShellExperienceHost"], s => Assert.Contains(s, text.Output));
        using var document = JsonDocument.Parse(json.Output);
        var items = document.RootElement.EnumerateArray().ToList();
        Assert.Equal(["app", "feature", "package", "service", "task", "driver", "systemApp"], items.Select(i => i.GetProperty("kind").GetString()!));
        Assert.Equal("automaticDelayed", items[3].GetProperty("state").GetString());
        Assert.Contains("Microsoft.XboxApp", search.Output);
        Assert.DoesNotContain("DiagTrack", search.Output);
    }

    /// <summary>Le fichier est nommé, jamais lu : il peut porter un mot de passe.</summary>
    [Fact]
    public void AnswerFilesOfTheImage_AreNamed()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_directory.Path, "Windows", "Panther"));
        File.WriteAllText(Path.Combine(folder.FullName, "unattend.xml"), "<Password>Secret-987</Password>");
        var host = Host(new CliTestHost());

        var result = host.Run("image", "inventory", _directory.Path, "--only", "answer-files");

        Assert.True(result.ExitCode == ExitCodes.Success, result.All);
        Assert.Contains(@"Windows\Panther\unattend.xml", result.Output);
        Assert.DoesNotContain("Secret-987", result.All);
    }

    /// <summary>Server Core n'a pas d'applications, Windows 8.1 pas de capacités : le reste se lit quand même.</summary>
    [Fact]
    public void ListRefusedByDism_LeavesTheRest()
    {
        var host = Host(CliTestHost.Windows(elevated: true));
        host.Dism.Failure = new DismException("DISM a refusé la demande.", 50, "0x80070032", string.Empty);

        var all = host.Run("image", "inventory", _directory.Path, "--json");
        var apps = host.Run("image", "inventory", _directory.Path, "--only", "apps");

        Assert.True(all.ExitCode == ExitCodes.Success, all.All);
        using var document = JsonDocument.Parse(all.Output);
        Assert.Equal(["package", "service", "task", "driver", "systemApp"], document.RootElement.EnumerateArray().Select(i => i.GetProperty("kind").GetString()!));
        Assert.Contains("DISM a refusé la demande.", all.Errors);
        Assert.NotEqual(ExitCodes.Success, apps.ExitCode);
    }

    [Fact]
    public void WithoutWindows_ReadsTheRest()
    {
        var host = Host(new CliTestHost());
        var all = host.Run("image", "inventory", _directory.Path);
        var apps = host.Run("image", "inventory", _directory.Path, "--only", "apps");
        var services = host.Run("image", "inventory", _directory.Path, "--only", "services,tasks");

        Assert.Equal(ExitCodes.Success, all.ExitCode);
        Assert.Contains("non lues", all.Errors);
        Assert.Contains("DiagTrack", all.Output);
        Assert.Equal(ExitCodes.WindowsRequired, apps.ExitCode);
        Assert.Empty(services.Errors);
        Assert.DoesNotContain("oem1.inf", services.Output);
    }

    [Fact]
    public void InvalidArguments()
    {
        var host = Host(new CliTestHost());
        Assert.Equal(ExitCodes.InvalidArguments, host.Run("image", "inventory", _directory.Path, "--only", "autre").ExitCode);
        var empty = Directory.CreateDirectory(_directory.File("vide")).FullName;
        Assert.Contains("Ni Windows ni Linux", host.Run("image", "inventory", empty, "--only", "services").Errors);
    }

    private CliTestHost Host(CliTestHost host)
    {
        _hosts.Add(host);
        host.Width = 250;
        host.Services.AddSingleton<IImageInventory>(new FakeInventory());
        return host;
    }

    private sealed class FakeInventory : IImageInventory
    {
        public Task<IReadOnlyList<ImageServiceInfo>> GetServicesAsync(string imageRoot, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ImageServiceInfo>>([new("DiagTrack") { DisplayName = "Télémétrie", StartMode = ServiceStartMode.AutomaticDelayed, ServiceDll = "diagtrack.dll" }]);

        public Task<IReadOnlyList<ImageTaskInfo>> GetTasksAsync(string imageRoot, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ImageTaskInfo>>([new(@"\Microsoft\Windows\Defrag\ScheduledDefrag") { Action = "defrag.exe" }]);

        public Task<IReadOnlyList<ImageSystemAppInfo>> GetSystemAppsAsync(string imageRoot, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ImageSystemAppInfo>>([new("ShellExperienceHost_cw5n1h2txyewy") { SizeBytes = 2048 }]);

        public Task<IReadOnlyList<ImageCbsPackageInfo>> GetPackagesAsync(string imageRoot, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ImageCbsPackageInfo>>([new("Package_A") { State = 112, IsHidden = true }]);

        public Task<IReadOnlyList<ImageDriverInfo>> GetDriversAsync(string imageRoot, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ImageDriverInfo>>([new("carte.inf") { PublishedName = "oem1.inf", ClassName = "Net", Provider = "Contoso" }]);

        public Task<IReadOnlyList<ImageFileInfo>> ListFolderAsync(string imageRoot, string relativePath, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ImageFileInfo>>([]);

        public Task<long> MeasureAsync(string imageRoot, string relativePath, CancellationToken cancellationToken = default) => Task.FromResult(0L);

        public Task<OfflineRegistryKey?> ReadRegistryKeyAsync(string imageRoot, string key, CancellationToken cancellationToken = default) => Task.FromResult<OfflineRegistryKey?>(null);
    }
}
