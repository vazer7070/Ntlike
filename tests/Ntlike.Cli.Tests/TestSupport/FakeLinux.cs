using Ntlike.Core.Linux.Hosts;

namespace Ntlike.Cli.Tests.TestSupport;

/// <summary>Système Linux simulé : un état, et la suite des opérations demandées.</summary>
internal sealed class FakeLinux : ILinuxHostManager, ILinuxHostKeys
{
    public const string Key = "SHA256:47DEQpj8HBSa+/TImW+5JCeuQeRkm5NMpJWZG3hSuFU";

    public LinuxHostStatus Status { get; set; } = new(LinuxHostKind.Wsl, "WSL 2 (NTLike)", LinuxHostState.Ready)
    {
        System = "Ubuntu 26.04.1 LTS",
        Kernel = "6.6.87.2-microsoft-standard-WSL2",
        Architecture = "x86_64",
        WslVersion = "2.6.3.0",
        FreeSpace = 200L * 1024 * 1024 * 1024,
        CacheSize = 3L * 1024 * 1024 * 1024,
    };

    /// <summary>État après une installation ou une réparation.</summary>
    public LinuxHostStatus? Installed { get; set; }

    public LinuxHostException? Failure { get; set; }

    public List<string> Calls { get; } = [];

    public LinuxInstallFiles? Files { get; private set; }

    public Task<LinuxHostStatus> StatusAsync(CancellationToken cancellationToken = default)
    {
        Calls.Add("status");
        return Task.FromResult(Status);
    }

    public Task<LinuxHostStatus> InstallAsync(LinuxInstallFiles? files = null, IProgress<LinuxHostProgress>? progress = null, CancellationToken cancellationToken = default) =>
        ChangeAsync("install", files, progress);

    public Task<LinuxHostStatus> RepairAsync(LinuxInstallFiles? files = null, IProgress<LinuxHostProgress>? progress = null, CancellationToken cancellationToken = default) =>
        ChangeAsync("repair", files, progress);

    public Task RemoveAsync(IProgress<LinuxHostProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        Calls.Add("remove");
        return Task.CompletedTask;
    }

    public Task<long> CleanAsync(CancellationToken cancellationToken = default)
    {
        Calls.Add("clean");
        return Failure is null ? Task.FromResult(3L * 1024 * 1024) : throw Failure;
    }

    public Task ExportAsync(string file, IProgress<LinuxHostProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        Calls.Add("export " + file);
        return Task.CompletedTask;
    }

    public Task<string> ReadAsync(LinuxSshSettings settings, CancellationToken cancellationToken)
    {
        Calls.Add("key " + settings.Address);
        return Task.FromResult(Key);
    }

    private Task<LinuxHostStatus> ChangeAsync(string name, LinuxInstallFiles? files, IProgress<LinuxHostProgress>? progress)
    {
        Calls.Add(name);
        Files = files;
        if (Failure is not null)
        {
            throw Failure;
        }

        progress?.Report(new LinuxHostProgress("Création de la distribution"));
        progress?.Report(new LinuxHostProgress("Installation des programmes", 5));
        progress?.Report(new LinuxHostProgress("Installation des programmes", 7));
        progress?.Report(new LinuxHostProgress("Installation des programmes", 100));
        Status = Installed ?? Status with { State = LinuxHostState.Ready, Message = LinuxHostStates.Message(LinuxHostState.Ready), Action = LinuxHostAction.None };
        return Task.FromResult(Status);
    }
}
