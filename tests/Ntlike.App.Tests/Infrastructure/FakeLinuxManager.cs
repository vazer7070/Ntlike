using Ntlike.App.Services.Linux;
using Ntlike.Core.Linux.Hosts;

namespace Ntlike.App.Tests.Infrastructure;

/// <summary>Système Linux simulé : un état, et la suite des opérations demandées.</summary>
public sealed class FakeLinuxManager : ILinuxHostManager, ILinuxHostKeyReader
{
    public const string Key = "SHA256:47DEQpj8HBSa+/TImW+5JCeuQeRkm5NMpJWZG3hSuFU";

    public LinuxHostStatus Status { get; set; } = Ready;

    /// <summary>Distribution installée et prête.</summary>
    public static LinuxHostStatus Ready { get; } = new(LinuxHostKind.Wsl, "WSL 2", LinuxHostState.Ready)
    {
        System = "Ubuntu 26.04.1 LTS",
        Kernel = "6.6.87.2-microsoft-standard-WSL2",
        Architecture = "x86_64",
        WslVersion = "2.6.3.0",
        FreeSpace = 200L * 1024 * 1024 * 1024,
        CacheSize = 3L * 1024 * 1024 * 1024,
    };

    /// <summary>État après une installation ou une réparation.</summary>
    public LinuxHostStatus Installed { get; set; } = Ready;

    /// <summary>Échec de l'opération suivante.</summary>
    public LinuxHostException? Failure { get; set; }

    /// <summary>Attente de l'opération suivante.</summary>
    public Task? Gate { get; set; }

    public List<string> Calls { get; } = [];

    public LinuxInstallFiles? Files { get; private set; }

    public async Task<LinuxHostStatus> StatusAsync(CancellationToken cancellationToken = default)
    {
        await RunAsync("status").ConfigureAwait(false);
        return Status;
    }

    public Task<LinuxHostStatus> InstallAsync(LinuxInstallFiles? files = null, IProgress<LinuxHostProgress>? progress = null, CancellationToken cancellationToken = default) =>
        ChangeAsync("install", files, progress);

    public Task<LinuxHostStatus> RepairAsync(LinuxInstallFiles? files = null, IProgress<LinuxHostProgress>? progress = null, CancellationToken cancellationToken = default) =>
        ChangeAsync("repair", files, progress);

    public async Task RemoveAsync(IProgress<LinuxHostProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        await RunAsync("remove").ConfigureAwait(false);
        Status = new LinuxHostStatus(LinuxHostKind.Wsl, "WSL 2", LinuxHostState.DistributionMissing);
    }

    public async Task<long> CleanAsync(CancellationToken cancellationToken = default)
    {
        await RunAsync("clean").ConfigureAwait(false);
        Status = Status with { CacheSize = 0 };
        return 3L * 1024 * 1024 * 1024;
    }

    public Task ExportAsync(string file, IProgress<LinuxHostProgress>? progress = null, CancellationToken cancellationToken = default) => RunAsync("export " + file);

    public async Task<string> ReadAsync(LinuxSshSettings settings, CancellationToken cancellationToken)
    {
        await RunAsync("key " + settings.Address).ConfigureAwait(false);
        return Key;
    }

    private async Task<LinuxHostStatus> ChangeAsync(string name, LinuxInstallFiles? files, IProgress<LinuxHostProgress>? progress)
    {
        Files = files;
        progress?.Report(new LinuxHostProgress("Installation des programmes", 40));
        await RunAsync(name).ConfigureAwait(false);
        return Status = Installed;
    }

    private async Task RunAsync(string name)
    {
        Calls.Add(name);
        if (Gate is { } gate)
        {
            Gate = null;
            await gate.ConfigureAwait(false);
        }

        if (Failure is { } failure)
        {
            Failure = null;
            throw failure;
        }
    }
}
