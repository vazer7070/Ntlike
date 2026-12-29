using System.Text;
using System.Text.Json;
using Ntlike.Core.Planning;
using Ntlike.Core.Trials;
using Xunit;

namespace Ntlike.Tests.Shared;

/// <summary>Machine d'essai simulée : chaque lecture rend l'état suivant, le dernier se répète.</summary>
internal sealed class FakeTrialHost : ITrialHost
{
    private int _read, _reads;

    public TrialHostStatus Status { get; set; } = new() { State = TrialHostState.Ready };

    public List<TrialMachineState> States { get; set; } = [];

    public List<string> Calls { get; } = [];

    public List<TrialGuestJob> Jobs { get; } = [];

    public IReadOnlyList<TrialAccount> Accounts { get; private set; } = [];

    public TrialMachine? Machine { get; private set; }

    public Action<TrialMachine>? OnCreate { get; set; }

    public Action<int>? OnRead { get; set; }

    public Func<int, byte[]>? Screen { get; set; }

    public Queue<string> Fingerprints { get; set; } = new();

    public Queue<string> InstallDates { get; set; } = new();

    public string Maintenance { get; set; } = "{}";

    public string Version { get; set; } = "10.0.26200.1";

    /// <summary>Identifiant que porte l'image installée.</summary>
    public string BuildId { get; set; } = string.Empty;

    public long Free { get; set; } = 40L << 30;

    public int Runs { get; set; }

    public List<TrialLeftover> Leftovers { get; } = [];

    public void Reset(List<TrialMachineState> states)
    {
        Calls.Clear();
        Jobs.Clear();
        (States, _read, _reads) = (states, 0, 0);
    }

    public Task<TrialHostStatus> ReadStatusAsync(WorkspaceLayout layout, CancellationToken cancellationToken = default) => Task.FromResult(Status);

    /// <summary>Fois où Hyper-V a été activé.</summary>
    public int Enabled { get; private set; }

    public Action? OnEnable { get; set; }

    public Task<bool> EnableAsync(WorkspaceLayout layout, Action<string>? output = null, CancellationToken cancellationToken = default)
    {
        Enabled++;
        OnEnable?.Invoke();
        return Task.FromResult(true);
    }

    public Task<IReadOnlyList<string>> CreateAsync(TrialMachine machine, WorkspaceLayout layout, Action<string>? output = null, CancellationToken cancellationToken = default)
    {
        (Machine, _read) = (machine, 0);
        Calls.Add("create");
        OnCreate?.Invoke(machine);
        return Task.FromResult<IReadOnlyList<string>>([]);
    }

    public Task<string?> StartAsync(TrialMachine machine, bool fromMedia, WorkspaceLayout layout, CancellationToken cancellationToken = default)
    {
        Calls.Add(fromMedia ? "start media" : "start disk");
        return Task.FromResult<string?>(null);
    }

    public Task StopAsync(TrialMachine machine, bool cut, WorkspaceLayout layout, CancellationToken cancellationToken = default)
    {
        Calls.Add(cut ? "cut" : "stop");
        return Task.CompletedTask;
    }

    public Task<TrialMachineState> ReadAsync(TrialMachine machine, IReadOnlyList<TrialAccount> accounts, WorkspaceLayout layout, CancellationToken cancellationToken = default)
    {
        Accounts = accounts;
        _reads++;
        OnRead?.Invoke(_reads);
        return Task.FromResult(States[Math.Min(_read++, States.Count - 1)]);
    }

    public Task<byte[]?> CaptureAsync(TrialMachine machine, WorkspaceLayout layout, CancellationToken cancellationToken = default) =>
        Task.FromResult<byte[]?>(Screen is null ? Encoding.UTF8.GetBytes("écran " + _reads) : Screen(_reads));

    /// <summary>Le port série a demandé un nom.</summary>
    public bool Login { get; set; }

    public bool HasLogin(TrialMachine machine) => Login;

    public Task<string> RunAsync(TrialMachine machine, IReadOnlyList<TrialAccount> accounts, TrialGuestJob job, WorkspaceLayout layout, CancellationToken cancellationToken = default)
    {
        Calls.Add("job");
        Jobs.Add(job);
        return Task.FromResult(job.Main == "Maintenance.ps1" ? Maintenance : JsonSerializer.Serialize(new
        {
            name = "PC-ESSAI",
            system = "Windows 11",
            version = Version,
            installed = InstallDates.TryDequeue(out var date) ? date : "x",
            buildId = BuildId,
            size = 80L << 30,
            free = Free,
            accounts = new[] { new { name = "admin", enabled = true, administrator = true } },
            report = """{"format":1,"kind":"ntlike-computer","verdict":"right","name":{"current":"PC-ESSAI"}}""",
            comparison = """{"format":1,"kind":"ntlike-installed"}""",
        }));
    }

    public Task<string> FingerprintAsync(TrialMachine machine, WorkspaceLayout layout, CancellationToken cancellationToken = default)
    {
        Calls.Add("fingerprint");
        return Task.FromResult(Fingerprints.Dequeue());
    }

    public Task KeepAsync(TrialMachine machine, WorkspaceLayout layout, CancellationToken cancellationToken = default)
    {
        Calls.Add("keep");
        return Task.CompletedTask;
    }

    public Task RemoveAsync(TrialMachine machine, WorkspaceLayout layout, CancellationToken cancellationToken = default)
    {
        Assert.False(cancellationToken.CanBeCanceled);
        Calls.Add("remove");
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<TrialLeftover>> FindAsync(WorkspaceLayout layout, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<TrialLeftover>>([.. Leftovers]);

    public Task RemoveAsync(TrialLeftover leftover, WorkspaceLayout layout, CancellationToken cancellationToken = default)
    {
        Leftovers.Remove(leftover);
        return Task.CompletedTask;
    }
}
