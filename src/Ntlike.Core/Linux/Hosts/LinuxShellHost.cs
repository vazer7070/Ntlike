using System.Globalization;
using System.Text;
using Ntlike.Core.Execution;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Linux.Hosts;

/// <summary>Résultat d'un script exécuté hors d'une session.</summary>
internal sealed record LinuxCommandResult(int? ExitCode, string Output, string Errors)
{
    public string AllText => (Output.TrimEnd() + "\n" + Errors.TrimEnd()).Trim();
}

/// <summary>Hôte joint par une liaison qui lance <c>bash</c> en administrateur : processus de cet ordinateur ou commande SSH.</summary>
/// <param name="name">Nom montré à l'utilisateur.</param>
/// <param name="workDirectory">Dossier de travail choisi (<see cref="LinuxHostSettings.WorkFolder"/>).</param>
public abstract class LinuxShellHost(string name, string workDirectory) : ILinuxHost
{
    /// <summary>
    /// Reçoit un programme (sa taille, puis ses octets) et le lance avec ses arguments : rien n'est installé sur le système et la version
    /// est toujours celle de NTLike. Seuls ce texte fixe et un identifiant passent par la ligne de commande ; il ne contient aucun
    /// guillemet, que <c>wsl.exe</c> et SSH devraient sinon transmettre.
    /// </summary>
    private const string Bootstrap =
        "read -r n; mkdir -p /run/ntlike; f=$(mktemp /run/ntlike/.ntlike-session.XXXXXX) || exit 70; head -c $n >$f; exec /bin/bash $f $1 $2";

    /// <summary>Efface le programme dès son lancement : bash le tient déjà ouvert.</summary>
    private const string CommandHeader = "rm -f -- \"$0\"\nset -uo pipefail\numask 077\ncd /\nexport PATH=/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin LC_ALL=C.UTF-8 LANGUAGE=\n";

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    public string Name { get; } = name;

    /// <summary>Dossier Linux des sessions et du cache, réservé à une session à la fois ; il n'appartient qu'à NTLike.</summary>
    public string WorkDirectory { get; } = LinuxHostSettings.WorkFolder(workDirectory);

    /// <summary>Taille maximale du cache, en octets ; null : aucune limite.</summary>
    public long? CacheLimit { get; init; }

    /// <summary>Attente de l'arrêt d'une étape annulée ou de la session (10 s laissées aux scripts), avant de la fermer de force.</summary>
    internal TimeSpan StopTimeout { get; init; } = TimeSpan.FromSeconds(20);

    public abstract string? Problem { get; }

    public virtual long? DiskFreeSpace => null;

    /// <summary>Mandataire à donner aux étapes ; vide : celui que déclare le système Linux.</summary>
    protected internal virtual LinuxProxy Proxy => LinuxProxy.None;

    public abstract string ScriptCommand(string path);

    /// <summary>Chemin d'un fichier de cet ordinateur vu du système Linux, ou null s'il n'y est pas.</summary>
    protected virtual string? PathOf(string path) => null;

    public string ScriptCommand(string path, string? secrets) =>
        ScriptCommand(path) + (secrets is null ? string.Empty : " --secrets " + (PathOf(secrets) is { } known ? CommandLine.Quote(known) : "DOSSIER"));

    public Task<ILinuxSession> OpenAsync(CancellationToken cancellationToken = default) => OpenAsync(null, cancellationToken);

    public virtual async Task<ILinuxSession> OpenAsync(Action<string>? output, CancellationToken cancellationToken) =>
        await OpenShellAsync(output, cancellationToken).ConfigureAwait(false);

    /// <summary>Lance <c>bash</c> avec ces arguments, en administrateur ; un mot de passe éventuel est déjà envoyé.</summary>
    protected abstract Task<ILinuxTransport> ConnectAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken);

    /// <summary>Dernier recours quand une session refuse de s'arrêter.</summary>
    protected internal virtual Task TerminateAsync() => Task.CompletedTask;

    /// <summary>Explique un programme terminé avant d'avoir répondu : tout ce qui a été reçu vient alors de <c>wsl.exe</c>, <c>sudo</c> ou SSH.</summary>
    protected internal virtual LinuxHostException Failure(string text, int? exitCode) =>
        new("Le système Linux n'a pas démarré." + (text.Length > 0 ? " " + LastLine(text) : exitCode is { } code ? $" (code {code.ToString(CultureInfo.InvariantCulture)})" : string.Empty))
        {
            State = exitCode == 77 ? LinuxHostState.RightsMissing : LinuxHostState.Failed,
        };

    internal Task<LinuxShellSession> OpenShellAsync(Action<string>? output, CancellationToken cancellationToken) =>
        LinuxShellSession.StartAsync(this, output, cancellationToken);

    /// <summary>Lance un programme bash ; son entrée reste ouverte pour la suite.</summary>
    internal async Task<ILinuxTransport> StartAsync(string program, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var transport = await ConnectAsync(["-c", Bootstrap, "ntlike", .. arguments], cancellationToken).ConfigureAwait(false);
        try
        {
            var bytes = Utf8.GetBytes(program);
            await transport.Input.WriteAsync(Utf8.GetBytes(bytes.Length.ToString(CultureInfo.InvariantCulture) + "\n"), cancellationToken).ConfigureAwait(false);
            await transport.Input.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
            await transport.Input.FlushAsync(cancellationToken).ConfigureAwait(false);
            return transport;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // Le programme s'est arrêté avant de lire : son code et sa sortie disent pourquoi.
            var text = await TextAsync(transport).ConfigureAwait(false);
            await transport.DisposeAsync().ConfigureAwait(false);
            throw Failure(text, transport.Exit.IsCompletedSuccessfully ? transport.Exit.Result : null);
        }
        catch
        {
            await transport.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Exécute un script court hors d'une session (état, ménage) et rend sa sortie.</summary>
    /// <exception cref="LinuxHostException">Système injoignable.</exception>
    internal async Task<LinuxCommandResult> ExecuteAsync(string script, CancellationToken cancellationToken)
    {
        const string mark = "##ntlike:script";
        await using var transport = await StartAsync($"echo '{mark}'\n{CommandHeader}{script}\n", [], cancellationToken).ConfigureAwait(false);
        using var output = new MemoryStream();
        await transport.Output.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
        var code = await transport.Exit.WaitAsync(cancellationToken).ConfigureAwait(false);
        var text = WslText.Decode(output.ToArray());
        var at = text.IndexOf(mark, StringComparison.Ordinal);
        return at < 0
            ? throw Failure((text.TrimEnd() + "\n" + transport.Errors.TrimEnd()).Trim(), code)
            : new LinuxCommandResult(code, text[(at + mark.Length)..].TrimStart('\r', '\n'), transport.Errors);
    }

    /// <summary>Lance un script dont l'entrée ou la sortie est un fichier ; à refermer par l'appelant.</summary>
    internal Task<ILinuxTransport> StreamAsync(string script, CancellationToken cancellationToken) =>
        StartAsync(CommandHeader + script + "\n", [], cancellationToken);

    /// <summary>Arrête une session de l'extérieur. Vrai si elle n'existe plus.</summary>
    internal async Task<bool> StopSessionAsync(string id, CancellationToken cancellationToken)
    {
        try
        {
            await using var transport = await StartAsync(LinuxShell.Template("session.sh"), [id, "--stop"], cancellationToken).ConfigureAwait(false);
            return await transport.Exit.WaitAsync(cancellationToken).ConfigureAwait(false) == 0;
        }
        catch (Exception ex) when (ex is LinuxHostException or IOException or ObjectDisposedException)
        {
            return false;
        }
    }

    private static async Task<string> TextAsync(ILinuxTransport transport)
    {
        using var output = new MemoryStream();
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await transport.Output.CopyToAsync(output, limit.Token).ConfigureAwait(false);
            await transport.Exit.WaitAsync(limit.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
        {
            // Ce qui est lu suffit.
        }

        return (WslText.Decode(output.ToArray()).TrimEnd() + "\n" + transport.Errors.TrimEnd()).Trim();
    }

    private static string LastLine(string text) => text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)[^1];
}

/// <summary>Mandataire des téléchargements, transmis aux étapes sous <c>http_proxy</c>, <c>https_proxy</c> et <c>no_proxy</c>.</summary>
public sealed record LinuxProxy(string? Http, string? Https, string? Except)
{
    public static LinuxProxy None { get; } = new(null, null, null);

    /// <summary>Celui des variables de NTLike.</summary>
    public static LinuxProxy FromEnvironment() => new(Variable("http_proxy"), Variable("https_proxy"), Variable("no_proxy"));

    /// <summary>Celui de Windows ; un mandataire de cet ordinateur (127.0.0.1) serait injoignable depuis la distribution.</summary>
    public static LinuxProxy FromSystem()
    {
        return new LinuxProxy(Address("http://archive.ubuntu.com/"), Address("https://archive.ubuntu.com/"), Variable("no_proxy"));

        static string? Address(string target)
        {
            var uri = new Uri(target);
            try
            {
                return HttpClient.DefaultProxy.GetProxy(uri) is { IsLoopback: false } proxy && proxy != uri ? proxy.AbsoluteUri : null;
            }
            catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or PlatformNotSupportedException)
            {
                return null;
            }
        }
    }

    private static string? Variable(string name) =>
        (Environment.GetEnvironmentVariable(name) ?? Environment.GetEnvironmentVariable(name.ToUpperInvariant())) is { Length: > 0 } value ? value : null;

    /// <summary>Lignes bash.</summary>
    internal string Export()
    {
        var text = new StringBuilder();
        foreach (var (name, value) in new[] { ("http_proxy", Http), ("https_proxy", Https), ("no_proxy", Except) })
        {
            if (value is not null)
            {
                text.Append("export ").Append(name).Append('=').Append(LinuxShell.Quote(value)).Append('\n');
            }
        }

        return text.ToString();
    }
}

/// <summary>Machine Linux où tourne NTLike : en administrateur, sinon par <c>sudo</c>, qui demande son mot de passe dans le terminal.</summary>
public sealed class LocalLinuxHost(string workDirectory = "/var/tmp/ntlike") : LinuxShellHost("Cet ordinateur", workDirectory)
{
    public override string? Problem =>
        !OperatingSystem.IsLinux() ? "Linux requis" : Environment.IsPrivilegedProcess || Sudo() is not null ? null : "Droits d'administrateur (root) requis";

    protected internal override LinuxProxy Proxy => LinuxProxy.FromEnvironment();

    public override string ScriptCommand(string path) => "sudo bash " + LinuxShell.Quote(path.Replace('\\', '/'));

    protected override string? PathOf(string path) => path.Replace('\\', '/');

    protected override Task<ILinuxTransport> ConnectAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        if (Problem is { } problem)
        {
            throw new LinuxHostException(problem + ".") { State = OperatingSystem.IsLinux() ? LinuxHostState.RightsMissing : LinuxHostState.WrongSystem };
        }

        var request = Environment.IsPrivilegedProcess
            ? new ProcessRequest("/bin/bash", CommandLine.Join(arguments))
            : new ProcessRequest(Sudo()!, CommandLine.Join([.. HasTerminal() ? Array.Empty<string>() : ["-n"], "--", "/bin/bash", .. arguments]));
        return Task.FromResult<ILinuxTransport>(ProcessTransport.Start(request));
    }

    protected internal override LinuxHostException Failure(string text, int? exitCode) => Environment.IsPrivilegedProcess
        ? base.Failure(text, exitCode)
        : new LinuxHostException("sudo refuse ce compte ou attend un mot de passe : lancez NTLike dans un terminal ou en root." + (text.Length > 0 ? $" ({text.ReplaceLineEndings(" ")})" : string.Empty))
        {
            State = LinuxHostState.RightsMissing,
        };

    private static string? Sudo() => (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
        .Split(':', StringSplitOptions.RemoveEmptyEntries)
        .Select(d => Path.Combine(d, "sudo"))
        .FirstOrDefault(File.Exists);

    /// <summary>sudo peut poser sa question : le terminal s'ouvre.</summary>
    private static bool HasTerminal()
    {
        try
        {
            using var terminal = File.Open("/dev/tty", FileMode.Open, FileAccess.ReadWrite);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
