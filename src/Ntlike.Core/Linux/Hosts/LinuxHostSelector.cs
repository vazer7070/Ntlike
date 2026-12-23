using System.Text.Json;
using Ntlike.Core.Linux.Hosts.Wsl;
using Ntlike.Core.Security;

namespace Ntlike.Core.Linux.Hosts;

/// <summary>
/// Hôte choisi dans les réglages, relus à chaque usage : ils peuvent changer pendant que l'application tourne. Automatique : cet
/// ordinateur sous Linux ; sous Windows, WSL 2 s'il est prêt, sinon la machine SSH si elle est indiquée.
/// </summary>
public sealed class LinuxHostSelector(IWslMachine machine, ISecretResolver secrets, Func<LinuxHostSettings> settings) : ILinuxHost, IAsyncDisposable, IDisposable
{
    private readonly object _sync = new();
    private (string Key, LinuxShellHost Host)? _current;

    public LinuxHostSettings Settings => settings();

    /// <summary>Appelé quand la machine SSH refuse un mot de passe : une réponse gardée en mémoire est à oublier.</summary>
    public Action? SecretRefused { get; init; }

    public string Name => Current.Name;

    public string? Problem => Current.Problem;

    public long? DiskFreeSpace => Current.DiskFreeSpace;

    /// <summary>Hôte que désignent les réglages.</summary>
    public LinuxHostKind Kind => Resolve(Settings);

    /// <summary>Lecture de WSL dans Windows.</summary>
    public IWslMachine Machine { get; } = machine;

    internal LinuxShellHost Current
    {
        get
        {
            var options = Settings;
            var kind = Resolve(options);
            var key = kind + JsonSerializer.Serialize(options);
            lock (_sync)
            {
                if (_current is { } known)
                {
                    if (known.Key == key)
                    {
                        return known.Host;
                    }

                    _ = Task.Run(() => CloseAsync(known.Host));
                }

                var host = Create(kind, options);
                _current = (key, host);
                return host;
            }
        }
    }

    public string ScriptCommand(string path) => Current.ScriptCommand(path);

    public string ScriptCommand(string path, string? secrets) => Current.ScriptCommand(path, secrets);

    public Task<ILinuxSession> OpenAsync(CancellationToken cancellationToken = default) => Current.OpenAsync(cancellationToken);

    public Task<ILinuxSession> OpenAsync(Action<string>? output, CancellationToken cancellationToken) => Current.OpenAsync(output, cancellationToken);

    public async ValueTask DisposeAsync()
    {
        LinuxShellHost? host;
        lock (_sync)
        {
            host = _current?.Host;
            _current = null;
        }

        if (host is not null)
        {
            await CloseAsync(host).ConfigureAwait(false);
        }
    }

    public void Dispose() => Task.Run(async () => await DisposeAsync().ConfigureAwait(false)).GetAwaiter().GetResult();

    private static async Task CloseAsync(LinuxShellHost host)
    {
        if (host is IAsyncDisposable connection)
        {
            await connection.DisposeAsync().ConfigureAwait(false);
        }
    }

    private LinuxHostKind Resolve(LinuxHostSettings options)
    {
        if (options.Host != LinuxHostKind.Auto)
        {
            return options.Host;
        }

        if (OperatingSystem.IsLinux() && Machine.Read().Program is null)
        {
            return LinuxHostKind.Local;
        }

        return !options.Ssh.IsConfigured || WslStates.Resolve(Machine.Read(), WslLinuxHost.DefaultDistribution) == LinuxHostState.Ready
            ? LinuxHostKind.Wsl
            : LinuxHostKind.Ssh;
    }

    private LinuxShellHost Create(LinuxHostKind kind, LinuxHostSettings options)
    {
        var folder = string.IsNullOrWhiteSpace(options.WorkDirectory) ? "/var/tmp/ntlike" : options.WorkDirectory.Trim();
        return kind switch
        {
            LinuxHostKind.Local => new LocalLinuxHost(folder) { CacheLimit = options.CacheLimitBytes },
            LinuxHostKind.Ssh => new SshLinuxHost(options.Ssh, secrets, folder) { CacheLimit = options.CacheLimitBytes, SecretRefused = SecretRefused },
            _ => new WslLinuxHost(Machine, workDirectory: folder) { CacheLimit = options.CacheLimitBytes },
        };
    }
}
