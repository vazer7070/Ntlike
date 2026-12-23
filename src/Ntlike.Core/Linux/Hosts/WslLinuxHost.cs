using Ntlike.Core.Downloads;
using Ntlike.Core.Execution;
using Ntlike.Core.Linux.Hosts.Wsl;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Linux.Hosts;

/// <summary>Distribution WSL 2. Rien de variable ne passe par la ligne de commande de <c>wsl.exe</c>.</summary>
/// <param name="machine">Lecture de WSL dans Windows, donnée par <c>Ntlike.Platform.Windows</c>.</param>
/// <param name="distribution">Nom de la distribution.</param>
/// <param name="workDirectory">Dossier des sessions, sur le disque de la distribution.</param>
public sealed class WslLinuxHost(IWslMachine machine, string distribution = WslLinuxHost.DefaultDistribution, string workDirectory = "/var/tmp/ntlike")
    : LinuxShellHost($"WSL 2 ({distribution})", workDirectory)
{
    /// <summary>Distribution de NTLike ; les autres ne sont jamais touchées.</summary>
    public const string DefaultDistribution = "NTLike";

    public string Distribution { get; } = distribution;

    public override string? Problem
    {
        get
        {
            var facts = machine.Read();
            if (facts.Program is null && !OperatingSystem.IsWindows())
            {
                return "Windows requis";
            }

            var state = WslStates.Resolve(facts, Distribution);
            return state == LinuxHostState.Ready ? null : LinuxHostStates.Message(state).TrimEnd('.');
        }
    }

    public override long? DiskFreeSpace => WslStates.Find(machine.Read(), Distribution)?.Directory is { } folder ? DiskSpace.Free(folder) : null;

    protected internal override LinuxProxy Proxy => LinuxProxy.FromSystem();

    public override string ScriptCommand(string path) =>
        CommandLine.Join(["wsl.exe", "--distribution", Distribution, "--user", "root", "--exec", "/bin/bash", LinuxPath.OfWindows(path)]);

    protected override string? PathOf(string path) => LinuxPath.OfWindows(path);

    /// <summary>Arrête la distribution : ses processus et ses montages disparaissent.</summary>
    protected internal override async Task TerminateAsync()
    {
        if (machine.Read().Program is { } program)
        {
            try
            {
                await new WslCommand(program).RunAsync(["--terminate", Distribution], TimeSpan.FromSeconds(30), CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is LinuxHostException or TimeoutException or IOException)
            {
                // Plus rien à tenter d'ici ; la distribution s'arrête seule quand elle n'a plus de programme.
            }
        }
    }

    protected override Task<ILinuxTransport> ConnectAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var facts = machine.Read();
        var state = WslStates.Resolve(facts, Distribution);
        if (facts.Program is not { } program || state is not (LinuxHostState.Ready or LinuxHostState.DistributionBroken))
        {
            throw new LinuxHostException(LinuxHostStates.Message(facts.Program is null && state == LinuxHostState.Ready ? LinuxHostState.WslMissing : state)) { State = state };
        }

        var line = CommandLine.Join(["--distribution", Distribution, "--user", "root", "--exec", "/bin/bash", .. arguments]);
        return Task.FromResult<ILinuxTransport>(ProcessTransport.Start(new ProcessRequest(program, line) { Environment = WslCommand.Variables }));
    }

    protected internal override LinuxHostException Failure(string text, int? exitCode)
    {
        var code = WslText.ErrorCode(text);
        var state = WslStates.FromCode(code) ?? LinuxHostState.DistributionBroken;
        return new LinuxHostException(LinuxHostStates.Message(state) + (code is not null ? $" ({code})" : text.Length > 0 ? " " + text.ReplaceLineEndings(" ") : string.Empty)) { State = state };
    }
}
