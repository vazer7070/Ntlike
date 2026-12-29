using Ntlike.Core.Imaging;
using Ntlike.Core.Installed;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.SecureBoot;

namespace Ntlike.App.Tests.Infrastructure;

/// <summary>Ordinateur simulé : un poste, un volume avec un autre Windows et des réponses préparées.</summary>
public sealed class FakeInstalledHost : IInstalledHost
{
    public InstalledWindows Computer { get; set; } = new()
    {
        Root = @"C:\", Online = true, Computer = "PC-COMPTA-12", EditionId = "Professional", Release = "25H2", Build = 26200, Revision = 6584,
        InstallationType = "Client", Language = "fr-FR", Architecture = ImageArchitecture.Amd64,
    };

    public List<string> Calls { get; } = [];

    public List<string> Volumes { get; } = [@"E:\"];

    public InstalledComparison? Comparison { get; set; }

    /// <summary>Erreur de la prochaine opération.</summary>
    public InstalledHostException? Error { get; set; }

    public InstalledWindows ThisComputer() => Computer;

    public IReadOnlyList<string> OtherVolumes() => Volumes;

    public Task<OpenedWindows> OpenAsync(string? target, WorkspaceLayout layout, CancellationToken cancellationToken = default) => Answer("open " + target, () =>
        target is null ? new OpenedWindows(Computer, null)
            : new OpenedWindows(Computer with { Root = InstalledHost.IsDiskFile(target) ? @"F:\" : target, Online = false, Computer = "PC-EXTERNE" }, InstalledHost.IsDiskFile(target) ? new OpenedDisk(target, @"F:\", @"C:\NTLike\Temp\lecture.vhdx") { Children = Children } : null));

    /// <summary>Points de contrôle du disque virtuel.</summary>
    public IReadOnlyList<string> Children { get; set; } = [];

    public Task CloseAsync(OpenedDisk disk, WorkspaceLayout layout) => Answer("close " + disk.Path, () => true);

    public Task<OpenedDisk> ReopenAsync(OpenedDisk disk, bool write, WorkspaceLayout layout, CancellationToken cancellationToken = default) =>
        Answer((write ? "write " : "read ") + disk.Path, () => disk with { Copy = write ? null : @"C:\NTLike\Temp\lecture.vhdx" });

    public Task<InstalledComparison> CompareAsync(Preset preset, InstalledRequest options, WorkspaceLayout layout, IPlanInputs? inputs = null, CancellationToken cancellationToken = default) =>
        Answer("compare" + (options.Users ? " users" : string.Empty), () => Comparison ?? new InstalledComparison { Kind = "ntlike-installed", Preset = preset.Name, Computer = new ComparedComputer { Name = options.Windows.Computer } });

    public Dictionary<RepairKind, RepairResult> Repairs { get; } = [];

    public UpgradeCheck Upgrade { get; set; } = new() { Edition = "Professional", Version = "26200.7462", From = "26200.6584", Languages = ["fr-FR"], Architecture = "x64" };

    public UpgradeResult LastUpgrade { get; set; } = new() { Text = "Aucune mise à niveau" };

    public List<AvailableUpdate> Updates { get; } = [];

    public List<UpdateHistoryEntry> History { get; } = [];

    public KeepState Keep { get; set; } = new();

    public Task<RepairResult> InspectAsync(RepairKind kind, InstalledWindows windows, WorkspaceLayout layout, CancellationToken cancellationToken = default) =>
        Answer("inspect " + InstalledRepair.Id(kind), () => Repairs.GetValueOrDefault(kind) ?? new RepairResult { Kind = kind, State = RepairState.Healthy, Text = "Rien à réparer" });

    public Task<UpgradeCheck> CheckUpgradeAsync(UpgradeOptions options, bool scan, WorkspaceLayout layout, CancellationToken cancellationToken = default) =>
        Answer((scan ? "scan " : "check ") + options.Media, () => Upgrade);

    public Task<UpgradeResult> ReadUpgradeAsync(WorkspaceLayout layout, CancellationToken cancellationToken = default) => Answer("result", () => LastUpgrade);

    public Task<IReadOnlyList<AvailableUpdate>> SearchUpdatesAsync(WorkspaceLayout layout, CancellationToken cancellationToken = default) => Answer<IReadOnlyList<AvailableUpdate>>("updates", () => [.. Updates]);

    public Task<IReadOnlyList<UpdateHistoryEntry>> ReadUpdateHistoryAsync(WorkspaceLayout layout, CancellationToken cancellationToken = default) => Answer<IReadOnlyList<UpdateHistoryEntry>>("history", () => [.. History]);

    public Task<KeepState> ReadKeepAsync(Preset preset, WorkspaceLayout layout, CancellationToken cancellationToken = default) => Answer("keep", () => Keep);

    public ComputerSecureBoot? SecureBoot { get; set; }

    public Task<ComputerSecureBoot?> ReadSecureBootAsync(WorkspaceLayout layout, CancellationToken cancellationToken = default) => Answer("secureboot", () => SecureBoot);

    private Task<T> Answer<T>(string call, Func<T> result)
    {
        Calls.Add(call);
        if (Error is { } error)
        {
            Error = null;
            return Task.FromException<T>(error);
        }

        return Task.FromResult(result());
    }
}
