using Ntlike.Core.Linux.Hosts;

namespace Ntlike.App.Services.Linux;

/// <summary>Lecture de la clé d'une machine SSH, remplaçable dans les tests.</summary>
public interface ILinuxHostKeyReader
{
    Task<string> ReadAsync(LinuxSshSettings settings, CancellationToken cancellationToken);
}

internal sealed class LinuxHostKeyReader : ILinuxHostKeyReader
{
    public Task<string> ReadAsync(LinuxSshSettings settings, CancellationToken cancellationToken) => SshLinuxHost.ReadHostKeyAsync(settings, cancellationToken);
}
