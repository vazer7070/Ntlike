using Ntlike.Core.Imaging;
using Ntlike.Core.Installed;
using Ntlike.Core.Inventory;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Tests.Execution;

namespace Ntlike.Core.Tests.Installed;

/// <summary>Preset écrit d'après un Windows installé et son image d'origine.</summary>
public sealed class InstalledDraftTests
{
    private static readonly InstalledWindows Windows = new() { Root = @"C:\", Online = true, Computer = "PC-12", Build = 26200, EditionId = "Professional" };

    private readonly World _image = new();
    private readonly World _computer = new();
    private readonly InMemoryRegistryEditor _registry = new();
    private readonly InMemoryFileSystem _files = new();
    private readonly DraftDism _dism;

    public InstalledDraftTests() => _dism = new DraftDism(_image, _computer);

    private InstalledDraft Draft => new(_dism, new DraftInventory(_image, _computer), _registry, _files);

    [Fact]
    public async Task Draft_HoldsWhatChangedSinceTheImage()
    {
        _image.Apps.AddRange(["Clipchamp.Clipchamp", "Microsoft.WindowsCalculator"]);
        _computer.Apps.Add("Microsoft.WindowsCalculator");
        _image.Capabilities.Add("App.StepsRecorder~~~~0.0.1.0");
        _computer.Capabilities.Add("OpenSSH.Server~~~~0.0.1.0");
        _image.Features.AddRange([("SMB1Protocol", true), ("TelnetClient", false), ("Retirée", true)]);
        _computer.Features.AddRange([("SMB1Protocol", false), ("TelnetClient", true), ("Nouvelle", true)]);
        _image.Services.AddRange([("DiagTrack", ServiceStartMode.Automatic), ("Spooler", ServiceStartMode.Automatic), ("BITS", ServiceStartMode.Manual), ("RemoteRegistry", ServiceStartMode.Disabled)]);
        _computer.Services.AddRange([("Spooler", ServiceStartMode.Disabled), ("BITS", ServiceStartMode.Automatic), ("RemoteRegistry", ServiceStartMode.Automatic), ("CDPUserSvc_5a3f1", ServiceStartMode.Automatic)]);
        _image.Tasks.AddRange([(@"\Microsoft\Windows\Feedback\Siuf\DmClient", true), (@"\Microsoft\Windows\Setup\SetupCleanupTask", true), (@"\Microsoft\Windows\Maps\MapsUpdateTask", true), (@"\Microsoft\Windows\Maps\MapsToastTask", false)]);
        _computer.Tasks.AddRange([(@"\Microsoft\Windows\Maps\MapsUpdateTask", false), (@"\Microsoft\Windows\Maps\MapsToastTask", true)]);

        // Un réglage du catalogue sans condition d'édition : posé ici, absent de l'image.
        var info = Windows.ToImageInfo();
        var tweak = TweakCatalog.Default.Entries.First(t => t.Resolve(26200, info) is { IsApplicable: true, Operations.Count: > 0 } r
            && r.Operations.All(o => o.Kind == RegistryOperationKind.SetValue && o.Key.StartsWith(@"HKLM\SOFTWARE\", StringComparison.OrdinalIgnoreCase)));
        foreach (var operation in tweak.Resolve(26200, info).Operations)
        {
            _computer.Values.Add((operation.Key, new OfflineRegistryValue(operation.Name, operation.Type, operation.Data!)));
        }

        // Un réglage personnel se lit dans le compte ouvert.
        var personal = TweakCatalog.Default.Entries.First(t => t.Resolve(26200, info) is { IsApplicable: true, Operations.Count: > 0 } r
            && r.Operations.All(o => o is { Kind: RegistryOperationKind.SetValue, Type: RegistryValueType.DWord } && o.Key.StartsWith(@"HKCU\", StringComparison.OrdinalIgnoreCase)));
        foreach (var operation in personal.Resolve(26200, info).Operations)
        {
            _registry.Set(operation.Key, operation.Name, operation.Type, operation.Data);
        }

        var draft = await Draft.ReadAsync(Windows, @"D:\install.wim", 6, new WorkspaceLayout(@"D:\NTLike"));

        var preset = draft.Preset;
        Assert.False(draft.IsEmpty);
        Assert.Equal("PC-12", preset.Name);
        Assert.Equal(["Clipchamp.Clipchamp"], preset.Components.RemoveAppx);
        Assert.Equal(["App.StepsRecorder~~~~0.0.1.0"], preset.Components.RemoveCapabilities);
        Assert.Equal(["OpenSSH.Server~~~~0.0.1.0"], preset.Features.AddCapabilities);
        Assert.Equal(["SMB1Protocol"], preset.Components.DisableFeatures);
        Assert.Equal(["TelnetClient"], preset.Features.EnableFeatures);
        Assert.Equal(["DiagTrack"], preset.Services.Remove);
        Assert.Equal([("RemoteRegistry", ServiceStartMode.Automatic), ("Spooler", ServiceStartMode.Disabled)], preset.Services.Changes.Select(c => (c.Name, c.StartMode)));
        Assert.Equal([@"\Microsoft\Windows\Feedback\Siuf\DmClient"], preset.Components.RemoveTasks);
        Assert.Equal([@"\Microsoft\Windows\Maps\MapsUpdateTask"], preset.Components.DisableTasks);
        Assert.Equal([@"\Microsoft\Windows\Maps\MapsToastTask"], preset.Components.EnableTasks);
        Assert.Contains(tweak.Id, preset.Registry.Tweaks);
        Assert.Contains(personal.Id, preset.Registry.Tweaks);
        Assert.Contains("26100", draft.Notes[0], StringComparison.Ordinal);
        Assert.Equal([@"mount D:\install.wim 6 ro", "unmount"], _dism.Calls);

        // Le brouillon est un preset valable, qui ne demande rien de plus à ce même ordinateur.
        Assert.DoesNotContain(PresetValidator.Validate(preset), i => i.Severity == Core.Validation.IssueSeverity.Error);
    }

    [Fact]
    public async Task SameWindows_GivesAnEmptyDraft_AndTheImageIsAlwaysUnmounted()
    {
        _image.Apps.Add("A");
        _computer.Apps.Add("A");
        Assert.True((await Draft.ReadAsync(Windows, @"D:\install.wim", 1, new WorkspaceLayout(@"D:\NTLike"))).IsEmpty);

        _dism.Failure = new IOException("DISM");
        await Assert.ThrowsAsync<IOException>(() => Draft.ReadAsync(Windows, @"D:\install.wim", 1, new WorkspaceLayout(@"D:\NTLike")));
        Assert.Equal("unmount", _dism.Calls[^1]);
    }

    [Fact]
    public async Task Original_IsTheSameEdition()
    {
        _files.AddFile(@"D:\Support\sources\install.wim").AddDirectory(@"D:\Support");
        Assert.Equal((@"D:\Support\sources\install.wim", 2), await Draft.FindOriginalAsync(Windows, @"D:\Support"));
        await Assert.ThrowsAsync<InstalledHostException>(() => Draft.FindOriginalAsync(Windows with { EditionId = "Education" }, @"D:\Support"));
        Assert.Equal((@"D:\Support\sources\install.wim", 1), await Draft.FindOriginalAsync(Windows with { EditionId = "Education" }, @"D:\Support", index: 1));
        await Assert.ThrowsAsync<InstalledHostException>(() => Draft.FindOriginalAsync(Windows, @"D:\install.esd"));
    }

    private sealed class World
    {
        public List<string> Apps { get; } = [];

        public List<string> Capabilities { get; } = [];

        public List<(string Name, bool On)> Features { get; } = [];

        public List<(string Name, ServiceStartMode Mode)> Services { get; } = [];

        public List<(string Path, bool On)> Tasks { get; } = [];

        public List<(string Key, OfflineRegistryValue Value)> Values { get; } = [];
    }

    private sealed class DraftInventory(World image, World computer) : IImageInventory
    {
        private World Of(string root) => root == @"C:\" ? computer : image;

        public Task<OfflineRegistryKey?> ReadRegistryKeyAsync(string imageRoot, string key, CancellationToken cancellationToken = default)
        {
            var values = Of(imageRoot).Values.Where(v => v.Key.Equals(key, StringComparison.OrdinalIgnoreCase)).Select(v => v.Value).ToList();
            return Task.FromResult(values.Count == 0 ? null : new OfflineRegistryKey(key, [], values));
        }

        public Task<IReadOnlyList<ImageServiceInfo>> GetServicesAsync(string imageRoot, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ImageServiceInfo>>([.. Of(imageRoot).Services.Select(s => new ImageServiceInfo(s.Name) { StartMode = s.Mode })]);

        public Task<IReadOnlyList<ImageTaskInfo>> GetTasksAsync(string imageRoot, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ImageTaskInfo>>([.. Of(imageRoot).Tasks.Select(t => new ImageTaskInfo(t.Path) { Enabled = t.On })]);

        public Task<IReadOnlyList<ImageSystemAppInfo>> GetSystemAppsAsync(string imageRoot, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ImageSystemAppInfo>>([]);

        public Task<IReadOnlyList<ImageCbsPackageInfo>> GetPackagesAsync(string imageRoot, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<ImageDriverInfo>> GetDriversAsync(string imageRoot, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<ImageFileInfo>> ListFolderAsync(string imageRoot, string relativePath, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<long> MeasureAsync(string imageRoot, string relativePath, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class DraftDism(World image, World computer) : IDismService
    {
        public List<string> Calls { get; } = [];

        public Exception? Failure { get; set; }

        private World Of(DismImageRef reference) => reference.IsOnline ? computer : image;

        public Task<IReadOnlyList<WimImageInfo>> GetImageInfoAsync(string imageFile, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<WimImageInfo>>([new WimImageInfo { Index = 1 }, new WimImageInfo { Index = 2 }]);

        public Task<WimImageInfo> GetImageInfoAsync(string imageFile, int index, CancellationToken cancellationToken = default) =>
            Task.FromResult(new WimImageInfo { Index = index, EditionId = index == 1 ? "Core" : "Professional", Build = 26100 });

        public Task MountAsync(string imageFile, int index, string mountDirectory, bool readOnly, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
        {
            Calls.Add($"mount {imageFile} {index}{(readOnly ? " ro" : string.Empty)}");
            return Task.CompletedTask;
        }

        public Task UnmountAsync(string mountDirectory, bool commit, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
        {
            Assert.False(commit);
            Calls.Add("unmount");
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<AppxPackageInfo>> GetProvisionedAppxAsync(DismImageRef reference, CancellationToken cancellationToken = default) =>
            Failure is { } failure ? throw failure : Task.FromResult<IReadOnlyList<AppxPackageInfo>>([.. Of(reference).Apps.Select(a => new AppxPackageInfo { DisplayName = a })]);

        public Task<IReadOnlyList<CapabilityInfo>> GetCapabilitiesAsync(DismImageRef reference, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<CapabilityInfo>>([.. Of(reference).Capabilities.Select(c => new CapabilityInfo { Name = c, State = InstallState.Installed }), new CapabilityInfo { Name = "Absente", State = InstallState.NotPresent }]);

        public Task<IReadOnlyList<FeatureInfo>> GetFeaturesAsync(DismImageRef reference, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<FeatureInfo>>([.. Of(reference).Features.Select(f => new FeatureInfo { Name = f.Name, State = f.On ? FeatureState.Enabled : FeatureState.Disabled })]);

        public Task<IReadOnlyList<PackageInfo>> GetPackagesAsync(DismImageRef reference, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<DriverInfo>> GetDriversAsync(DismImageRef reference, bool includeInbox = false, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<MountedImageInfo>> GetMountedImagesAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task CommitAsync(string mountDirectory, IProgress<double>? progress = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task RemountAsync(string mountDirectory, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task CleanupMountpointsAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<DismRunResult> RunAsync(string arguments, IProgress<double>? progress = null, IProgress<string>? output = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
