using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Components.Protections;
using Ntlike.Core.Inventory;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;

namespace Ntlike.Cli.Tests.Commands;

/// <summary>Contrôle des fonctions protégées d'un preset dans une image montée.</summary>
public sealed class ImageVerifyCommandTests : IDisposable
{
    private readonly TemporaryDirectory _directory = new();
    private readonly CliTestHost _host = new() { Width = 250 };
    private readonly FakeInventory _inventory = new();
    private readonly string _preset;

    public ImageVerifyCommandTests()
    {
        Directory.CreateDirectory(_directory.File("Windows"));
        _host.Services.AddSingleton<IImageInventory>(_inventory);
        _preset = _directory.File("poste.ntlike.json");
        File.WriteAllText(_preset, """{ "name": "x", "components": { "protect": ["printing"] }, "services": { "remove": ["Spooler"] } }""");
    }

    public void Dispose()
    {
        _host.Dispose();
        _directory.Dispose();
    }

    [Fact]
    public void MissingItem_IsNamed_WithItsOwnExitCode()
    {
        var before = Run("--before");
        var complete = Run();
        Run("--before");
        _inventory.Services.RemoveAt(1);
        var incomplete = Run("--json");

        Assert.True(before.ExitCode == ExitCodes.Success, before.All);
        Assert.Empty(before.Output);
        Assert.True(complete.ExitCode == ExitCodes.Success, complete.All);
        Assert.Contains("Conservé pour l'impression : Spooler.", complete.Output);
        // Sans DISM, les applications, capacités et fonctionnalités ne sont pas lues.
        Assert.Contains("Impression : rien ne manque dans ce qui a pu être lu.", complete.Output);
        Assert.Equal(ExitCodes.ChecksFailed, incomplete.ExitCode);
        using var document = JsonDocument.Parse(incomplete.Output);
        var function = document.RootElement.GetProperty("functions")[0];
        Assert.Equal("incomplete", function.GetProperty("state").GetString());
        Assert.Equal("HTTP", function.GetProperty("missing")[0].GetProperty("name").GetString());
        Assert.True(_host.Files.FileExists(ProtectionReport.FileFor(new WorkspaceLayout(_directory.File("travail")), 1)));
    }

    [Fact]
    public void UnreadablePart_IsNotASuccess()
    {
        Run("--before");
        _inventory.Error = new IOException("ruche tenue par un autre programme");
        var result = Run();

        Assert.Equal(ExitCodes.ChecksFailed, result.ExitCode);
        Assert.Matches("non contrôlé : .*services", result.Errors);
        Assert.Contains("dans ce qui a pu être lu.", result.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("rien ne manque.", result.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("dans l'image d'origine", result.Output, StringComparison.Ordinal);

        using var document = JsonDocument.Parse(Run("--json").Output);
        Assert.Contains("services", document.RootElement.GetProperty("unread").EnumerateArray().Select(l => l.GetString()));
        Assert.Contains("services", document.RootElement.GetProperty("functions")[0].GetProperty("unread").EnumerateArray().Select(l => l.GetString()));
    }

    [Fact]
    public void InvalidArguments()
    {
        Assert.Equal(ExitCodes.InvalidArguments, _host.Run("image", "verify", _preset).ExitCode);
        Assert.Equal(ExitCodes.InvalidArguments, Run("--index", "1", "--index", "2").ExitCode);
        Assert.Contains("Pas de Windows", _host.Run("image", "verify", _preset, "--mounted", _directory.File("vide")).Errors);
        File.WriteAllText(_preset, """{ "name": "x" }""");
        Assert.Equal(ExitCodes.ValidationFailed, Run().ExitCode);
    }

    private CliResult Run(params string[] options) =>
        _host.Run(["image", "verify", _preset, "--mounted", _directory.Path, "--workspace", _directory.File("travail"), .. options]);

    private sealed class FakeInventory : IImageInventory
    {
        public List<ImageServiceInfo> Services { get; } = [new("Spooler") { StartMode = ServiceStartMode.Automatic }, new("HTTP") { IsDriver = true, StartMode = ServiceStartMode.Manual }];

        public Exception? Error { get; set; }

        public Task<IReadOnlyList<ImageServiceInfo>> GetServicesAsync(string imageRoot, CancellationToken cancellationToken = default) =>
            Error is { } error ? Task.FromException<IReadOnlyList<ImageServiceInfo>>(error) : Task.FromResult<IReadOnlyList<ImageServiceInfo>>([.. Services]);

        public Task<IReadOnlyList<ImageTaskInfo>> GetTasksAsync(string imageRoot, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ImageTaskInfo>>([]);

        public Task<IReadOnlyList<ImageSystemAppInfo>> GetSystemAppsAsync(string imageRoot, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ImageSystemAppInfo>>([]);

        public Task<IReadOnlyList<ImageCbsPackageInfo>> GetPackagesAsync(string imageRoot, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ImageCbsPackageInfo>>([]);

        public Task<IReadOnlyList<ImageDriverInfo>> GetDriversAsync(string imageRoot, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ImageDriverInfo>>([]);

        public Task<IReadOnlyList<ImageFileInfo>> ListFolderAsync(string imageRoot, string relativePath, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ImageFileInfo>>([]);

        public Task<long> MeasureAsync(string imageRoot, string relativePath, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<OfflineRegistryKey?> ReadRegistryKeyAsync(string imageRoot, string key, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
