namespace Ntlike.Core.Linux.Hosts;

/// <summary>Session du plan en cours, partagée par ses étapes ; service unique de l'application.</summary>
public sealed class LinuxSessions(ILinuxHost host) : IAsyncDisposable, IDisposable
{
    public ILinuxHost Host { get; } = host;

    public ILinuxSession? Current { get; private set; }

    public Task OpenAsync(CancellationToken cancellationToken) => OpenAsync(null, cancellationToken);

    /// <param name="output">Reçoit ce qui retarde l'ouverture.</param>
    /// <param name="cancellationToken">Annulation.</param>
    public async Task OpenAsync(Action<string>? output, CancellationToken cancellationToken)
    {
        await CloseAsync().ConfigureAwait(false);
        Current = await Host.OpenAsync(output, cancellationToken).ConfigureAwait(false);
    }

    public async Task CloseAsync()
    {
        if (Current is { } session)
        {
            Current = null;
            await session.DisposeAsync().ConfigureAwait(false);
        }
    }

    public ValueTask DisposeAsync() => new(CloseAsync());

    /// <summary>Fermeture de l'application ; en temps normal, l'étape de fermeture du plan est déjà passée.</summary>
    public void Dispose() => Task.Run(CloseAsync).GetAwaiter().GetResult();
}
