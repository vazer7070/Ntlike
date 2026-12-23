using Ntlike.Cli.Commands.Deploy;
using Ntlike.Core.Deployment.Fog.ModelDrivers;
using Ntlike.Core.Security;

namespace Ntlike.Cli.Tests.TestSupport;

/// <summary>Serveur SSH en mémoire : clé présentée, fichiers envoyés, commandes lancées.</summary>
internal sealed class FakeFogShells : IFogShells, IFogServerShell
{
    public const string HostKey = "SHA256:47DEQpj8HBSa+/TImW+5JCeuQeRkm5NMpJWZG3hSuFU";

    private readonly Dictionary<string, long> _lengths = [];

    public List<string> Files { get; } = [];

    /// <summary>Paramètres reçus à la connexion ; null = aucune connexion.</summary>
    public FogSshSettings? Connected { get; private set; }

    public (string Host, int Port)? Asked { get; private set; }

    public Task<string> ReadHostKeyAsync(string host, int port, CancellationToken cancellationToken)
    {
        Asked = (host, port);
        return Task.FromResult(HostKey);
    }

    public Task<IFogServerShell> ConnectAsync(FogSshSettings settings, ISecretResolver secrets, CancellationToken cancellationToken)
    {
        Connected = settings;
        return Task.FromResult<IFogServerShell>(this);
    }

    public Task<IReadOnlyList<FogServerFile>> ListAsync(string directory, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<FogServerFile>>([.. _lengths.Where(f => f.Key.StartsWith(directory + "/", StringComparison.Ordinal)).Select(f => new FogServerFile(f.Key[(directory.Length + 1)..], f.Value, DateTime.MinValue))]);

    public Task CreateDirectoryAsync(string directory, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task UploadAsync(Stream content, string path, DateTime? modifiedUtc, Action<long>? sent, CancellationToken cancellationToken)
    {
        lock (Files)
        {
            Files.Add(path);
            _lengths[path] = content.Length;
        }

        return Task.CompletedTask;
    }

    public Task DeleteAsync(string path, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task<FogServerCommandResult> RunAsync(string command, string? input, CancellationToken cancellationToken) => Task.FromResult(new FogServerCommandResult(0, string.Empty));

    public void Dispose()
    {
    }
}
