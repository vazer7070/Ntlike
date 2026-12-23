namespace Ntlike.Core.Linux.Hosts;

/// <summary>Système Linux où s'exécutent les étapes : distribution WSL 2, cette machine, machine jointe par SSH.</summary>
public interface ILinuxHost
{
    /// <summary>Nom montré à l'utilisateur (« WSL 2 (NTLike) », « Cet ordinateur »).</summary>
    string Name { get; }

    /// <summary>Ce qui manque pour construire, ou null : présence et droits, sans rien lancer. Les programmes sont contrôlés à l'ouverture.</summary>
    string? Problem { get; }

    /// <summary>Place libre du disque Windows qui porte celui de l'hôte : son système de fichiers en annonce une bien plus grande. Null ailleurs.</summary>
    long? DiskFreeSpace => null;

    /// <summary>Ligne de commande qui lance un script exporté sur ce système.</summary>
    string ScriptCommand(string path);

    /// <summary>Même commande, avec le dossier des secrets écrits à côté du script, ou null.</summary>
    string ScriptCommand(string path, string? secrets) => ScriptCommand(path) + (secrets is null ? string.Empty : " --secrets DOSSIER");

    /// <summary>Ouvre une session : un seul programme, un espace de montage privé et un dossier de travail, tous effacés à la fin.</summary>
    /// <exception cref="LinuxHostException">Système absent ou droits insuffisants.</exception>
    Task<ILinuxSession> OpenAsync(CancellationToken cancellationToken = default);

    /// <summary>Ouvre une session ; <paramref name="output"/> reçoit ce qui la retarde (autre construction en cours).</summary>
    Task<ILinuxSession> OpenAsync(Action<string>? output, CancellationToken cancellationToken) => OpenAsync(cancellationToken);
}

/// <summary>Session ouverte. Les étapes s'y suivent ; leurs montages restent d'une étape à l'autre et disparaissent avec elle.</summary>
public interface ILinuxSession : IAsyncDisposable
{
    /// <summary>
    /// Exécute une étape et rend son code de sortie. L'annulation arrête l'étape et ses descendants ; la session reste utilisable.
    /// </summary>
    /// <param name="script">Étape.</param>
    /// <param name="output">Reçoit chaque ligne de sortie, dans l'ordre.</param>
    /// <param name="cancellationToken">Annulation.</param>
    Task<int> RunAsync(LinuxScript script, Action<string> output, CancellationToken cancellationToken = default);
}

/// <summary>Système Linux inutilisable ; message montré tel quel.</summary>
public sealed class LinuxHostException(string message, Exception? innerException = null) : Exception(message, innerException)
{
    /// <summary>État reconnu, quand l'échec le donne.</summary>
    public LinuxHostState State { get; init; } = LinuxHostState.Failed;

    /// <summary>Clé SSH présentée par la machine, quand elle est inconnue ou différente.</summary>
    public string? HostKey { get; init; }
}
