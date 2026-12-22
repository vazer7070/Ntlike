using Ntlike.Core.Execution;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Linux.Hosts;

/// <summary>Système Linux où s'exécutent les étapes : distribution WSL 2, cette machine, machine jointe par SSH.</summary>
public interface ILinuxHost
{
    /// <summary>Nom montré à l'utilisateur (« WSL 2 (NTLike) », « Cet ordinateur »).</summary>
    string Name { get; }

    /// <summary>Ce qui manque pour construire, ou null : présence et droits, sans rien lancer. Les programmes sont contrôlés à l'ouverture.</summary>
    string? Problem { get; }

    /// <summary>Ligne de commande qui lance un script exporté sur ce système.</summary>
    string ScriptCommand(string path);

    /// <summary>Ouvre une session : un seul programme, un espace de montage privé et un dossier de travail, tous effacés à la fin.</summary>
    /// <exception cref="LinuxHostException">Système absent ou droits insuffisants.</exception>
    Task<ILinuxSession> OpenAsync(CancellationToken cancellationToken = default);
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
public sealed class LinuxHostException(string message, Exception? innerException = null) : Exception(message, innerException);

/// <summary>Hôte joint par un programme qui lance <c>bash</c> en administrateur, relié par ses tubes.</summary>
/// <param name="name">Nom montré à l'utilisateur.</param>
/// <param name="workDirectory">Dossier Linux des sessions, réservé à l'une d'elles à la fois.</param>
public abstract class LinuxShellHost(string name, string workDirectory) : ILinuxHost
{
    /// <summary>
    /// Reçoit le programme de session (sa taille, puis ses octets) et le lance : rien n'est installé sur l'hôte et la version est
    /// toujours celle de NTLike. Seul ce texte fixe et l'identifiant passent par la ligne de commande.
    /// </summary>
    private const string Bootstrap = "IFS= read -r n; mkdir -p /run/ntlike; f=$(mktemp /run/ntlike/.ntlike-session.XXXXXX) || exit 70; head -c \"$n\" >\"$f\"; exec bash \"$f\" \"$1\"";

    public string Name { get; } = name;

    public abstract string? Problem { get; }

    public abstract string ScriptCommand(string path);

    /// <summary>Programme et arguments qui exécutent <c>bash</c> avec ces arguments, en administrateur.</summary>
    protected abstract ProcessRequest Bash(IReadOnlyList<string> arguments);

    public async Task<ILinuxSession> OpenAsync(CancellationToken cancellationToken = default)
    {
        var id = "n" + Guid.NewGuid().ToString("N")[..12];
        return await LinuxShellSession.StartAsync(Bash(["-c", Bootstrap, "ntlike", id]), id, workDirectory, cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>Machine Linux où tourne NTLike, lancé en administrateur.</summary>
public sealed class LocalLinuxHost(string workDirectory = "/var/tmp/ntlike") : LinuxShellHost("Cet ordinateur", workDirectory)
{
    public override string? Problem =>
        !OperatingSystem.IsLinux() ? "Linux requis" : Environment.IsPrivilegedProcess ? null : "Droits d'administrateur (root) requis";

    public override string ScriptCommand(string path) => "sudo bash " + LinuxShell.Quote(path.Replace('\\', '/'));

    protected override ProcessRequest Bash(IReadOnlyList<string> arguments) => new("bash", CommandLine.Join(arguments));
}

/// <summary>Distribution WSL 2 (non essayé ici : aucune machine Windows).</summary>
/// <param name="distribution">Nom de la distribution.</param>
/// <param name="workDirectory">Dossier des sessions, sur le disque de la distribution.</param>
/// <param name="problem">État de WSL lu dans le registre, donné par <c>Ntlike.Platform.Windows</c>.</param>
public sealed class WslLinuxHost(string distribution = "NTLike", string workDirectory = "/var/tmp/ntlike", Func<string?>? problem = null)
    : LinuxShellHost($"WSL 2 ({distribution})", workDirectory)
{
    public override string? Problem => OperatingSystem.IsWindows() ? problem?.Invoke() : "Windows requis";

    public override string ScriptCommand(string path) =>
        CommandLine.Join(["wsl.exe", "--distribution", distribution, "--user", "root", "--exec", "bash", LinuxPath.OfWindows(path)]);

    protected override ProcessRequest Bash(IReadOnlyList<string> arguments) =>
        new("wsl.exe", CommandLine.Join(["--distribution", distribution, "--user", "root", "--exec", "bash", .. arguments]))
        {
            Environment = new Dictionary<string, string> { ["WSL_UTF8"] = "1" },
        };
}
