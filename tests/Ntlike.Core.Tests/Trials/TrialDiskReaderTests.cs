using Ntlike.Core.Installed;
using Ntlike.Core.Inventory;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.SecureBoot;
using Ntlike.Core.Trials;

namespace Ntlike.Core.Tests.Trials;

/// <summary>Disque d'un Windows essayé, lu machine éteinte.</summary>
public sealed class TrialDiskReaderTests
{
    [Theory]
    [InlineData("1", "0", true, TrialCheckState.Failed)]
    [InlineData("0", "1", true, TrialCheckState.Failed)]
    [InlineData("0", "0", false, TrialCheckState.Right)]
    [InlineData(null, null, false, TrialCheckState.Review)]
    public async Task WindowsStoppedOnAQuestion_IsNotFinished(string? setup, string? oobe, bool unfinished, TrialCheckState state)
    {
        var inventory = new Keys();
        if (setup is not null)
        {
            inventory.Values[@"HKLM\SYSTEM\Setup"] = [new("SystemSetupInProgress", RegistryValueType.DWord, setup), new("OOBEInProgress", RegistryValueType.DWord, oobe!)];
        }

        var reader = new TrialDiskReader(new Disk(), inventory, null!);
        var plan = TrialPlanner.Create(new TrialRequest { Image = @"D:\poste.iso", Preset = TrialRunnerTests.Preset(), Layout = new WorkspaceLayout(@"D:\NTLike") }, new InMemoryPlanInputs().AddFile(@"D:\poste.iso", 1));
        var reading = await reader.ReadAsync(plan, @"D:\systeme.vhdx", "aucun compte pour entrer dans la machine");
        Assert.Equal(unfinished, reading.IsUnfinished);
        Assert.Equal(state, Assert.Single(reading.Checks, c => c.Name == "Installation finie").State);
    }

    internal sealed class Keys : IImageInventory
    {
        public Dictionary<string, IReadOnlyList<OfflineRegistryValue>> Values { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Task<OfflineRegistryKey?> ReadRegistryKeyAsync(string imageRoot, string key, CancellationToken cancellationToken = default) =>
            Task.FromResult(Values.TryGetValue(key, out var values) ? new OfflineRegistryKey(key, [], values) : null);

        public Task<IReadOnlyList<ImageServiceInfo>> GetServicesAsync(string imageRoot, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<ImageTaskInfo>> GetTasksAsync(string imageRoot, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<ImageSystemAppInfo>> GetSystemAppsAsync(string imageRoot, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<ImageCbsPackageInfo>> GetPackagesAsync(string imageRoot, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<ImageDriverInfo>> GetDriversAsync(string imageRoot, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<ImageFileInfo>> ListFolderAsync(string imageRoot, string relativePath, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<long> MeasureAsync(string imageRoot, string relativePath, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    internal sealed class Disk : IInstalledHost
    {
        /// <summary>Preset auquel le disque a été comparé.</summary>
        public Preset? Compared { get; private set; }

        public InstalledWindows ThisComputer() => throw new NotSupportedException();

        public IReadOnlyList<string> OtherVolumes() => throw new NotSupportedException();

        public Task<OpenedWindows> OpenAsync(string? target, WorkspaceLayout layout, CancellationToken cancellationToken = default) =>
            Task.FromResult(new OpenedWindows(new InstalledWindows { Root = @"F:\", EditionId = "Professional" }, null));

        public Task CloseAsync(OpenedDisk disk, WorkspaceLayout layout) => throw new NotSupportedException();

        public Task<OpenedDisk> ReopenAsync(OpenedDisk disk, bool write, WorkspaceLayout layout, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<InstalledComparison> CompareAsync(Preset preset, InstalledRequest options, WorkspaceLayout layout, IPlanInputs? inputs = null, CancellationToken cancellationToken = default)
        {
            Compared = preset;
            return Task.FromResult(new InstalledComparison { Kind = "ntlike-installed" });
        }

        public Task<RepairResult> InspectAsync(RepairKind kind, InstalledWindows windows, WorkspaceLayout layout, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<UpgradeCheck> CheckUpgradeAsync(UpgradeOptions options, bool scan, WorkspaceLayout layout, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<UpgradeResult> ReadUpgradeAsync(WorkspaceLayout layout, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<AvailableUpdate>> SearchUpdatesAsync(WorkspaceLayout layout, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<UpdateHistoryEntry>> ReadUpdateHistoryAsync(WorkspaceLayout layout, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<KeepState> ReadKeepAsync(Preset preset, WorkspaceLayout layout, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<ComputerSecureBoot?> ReadSecureBootAsync(WorkspaceLayout layout, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
