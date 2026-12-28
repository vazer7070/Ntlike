using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Ntlike.Core.Linux.Hosts;

/// <summary>
/// Session tenue par un seul programme (<c>Templates/Linux/session.sh</c>, protocole décrit à son début) : fichiers, secrets et étapes
/// passent par son entrée standard, en octets comptés.
/// </summary>
internal sealed class LinuxShellSession : ILinuxSession
{
    /// <summary>Attente du ménage d'une session finie : son dossier tient parfois plusieurs gigaoctets. Au-delà, la suivante le fait.</summary>
    private static readonly TimeSpan CleanTimeout = TimeSpan.FromMinutes(10);

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private readonly LinuxShellHost _host;
    private readonly ILinuxTransport _transport;
    private readonly StreamReader _output;

    /// <summary>Marque des lignes de la session ; imprévisible, un programme exécuté ne peut pas l'imiter.</summary>
    private readonly string _mark;

    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Début de chaque appel : fonctions de la machine qui construit, dossiers de la session.</summary>
    private readonly string _prologue;

    private bool _forced;

    private LinuxShellSession(LinuxShellHost host, ILinuxTransport transport, string id, string token)
    {
        _host = host;
        _transport = transport;
        _output = new StreamReader(transport.Output, Utf8, detectEncodingFromByteOrderMarks: false, 64 * 1024);
        _mark = $"##ntlike:{token} ";
        Id = id;
        Directory = $"{host.WorkDirectory}/session-{id}";
        _prologue = "set -euo pipefail\n. \"$NTLIKE_FILES/common.sh\"\n. \"$NTLIKE_FILES/host.sh\"\n"
            + host.Proxy.Export()
            + $"ntl_dirs \"$NTLIKE_WORK/session-{id}\" \"$NTLIKE_FILES\"\n";
    }

    /// <summary>Identifiant, qui permet d'arrêter la session de l'extérieur.</summary>
    public string Id { get; }

    /// <summary>Dossier de la session sur le disque du système Linux, effacé à la fin.</summary>
    public string Directory { get; }

    public static async Task<LinuxShellSession> StartAsync(LinuxShellHost host, Action<string>? output, CancellationToken cancellationToken)
    {
        var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12));
        var id = "n" + Guid.NewGuid().ToString("N")[..12];
        var transport = await host.StartAsync(LinuxShell.Template("session.sh"), [id], cancellationToken).ConfigureAwait(false);
        var session = new LinuxShellSession(host, transport, id, token);
        try
        {
            await session.SendAsync($"ntlike 1 {token}\n").ConfigureAwait(false);
            await session.WaitAsync("ready", output, cancellationToken).ConfigureAwait(false);
            await session.SendAsync($"work {host.WorkDirectory}\n").ConfigureAwait(false);
            await session.WaitAsync("work", output, cancellationToken).ConfigureAwait(false);
            await session.SendFileAsync("file", "common.sh", LinuxShell.Common()).ConfigureAwait(false);
            await session.SendFileAsync("file", "host.sh", LinuxShell.Host()).ConfigureAwait(false);
            var lines = new List<string>();
            var open = session._prologue + $"ntl_open\nntl_trim_cache {(host.CacheLimit is { } limit ? limit.ToString(CultureInfo.InvariantCulture) : "''")}\n";
            if (await session.StepAsync("open", open, lines.Add, cancellationToken).ConfigureAwait(false) != 0)
            {
                throw new LinuxHostException("Session Linux impossible à ouvrir : " + string.Join(' ', lines));
            }

            return session;
        }
        catch
        {
            await session.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async Task<int> RunAsync(LinuxScript script, Action<string> output, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(script);
        ArgumentNullException.ThrowIfNull(output);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await SendFileAsync("file", script.Name + ".sh", script.Text()).ConfigureAwait(false);
            var call = new StringBuilder(_prologue);
            foreach (var input in script.Inputs)
            {
                call.Append(input.Call).Append('\n');
            }

            if (script.Secrets.Count > 0)
            {
                // Lus par l'étape sur son entrée standard : jamais dans un fichier que voit l'image.
                await SendFileAsync("secret", script.Name, LinuxShell.Secrets(script.Secrets)).ConfigureAwait(false);
                call.Append(CultureInfo.InvariantCulture, $"exec 5<\"$NTLIKE_SECRETS/{script.Name}\"\nrm -f -- \"$NTLIKE_SECRETS/{script.Name}\"\n{script.Call} <&5 5<&-\n");
            }
            else
            {
                call.Append(script.Call).Append('\n');
            }

            // Résultats rendus à l'utilisateur qui a lancé NTLike par sudo.
            foreach (var name in script.HostPaths.Keys.Where(LinuxScript.IsOutput))
            {
                call.Append(CultureInfo.InvariantCulture, $"ntl_give {LinuxShell.HostPath(script.HostPaths[name])}\n");
            }

            return await StepAsync(script.Name, call.ToString(), output, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Remplace la table des chemins envoyés, que lit <c>ntl_path</c>.</summary>
    public async Task SetPathsAsync(IEnumerable<KeyValuePair<string, string>> paths, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await SendFileAsync("file", "paths", string.Concat(paths.Select(p => $"{p.Key}\t{p.Value}\n"))).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (!_transport.Exit.IsCompleted)
            {
                // L'entrée reste ouverte : par SSH, une fermeture reçue après la fin de la session ferait couper la liaison par le serveur.
                await WriteAsync("end\n").WaitAsync(_host.StopTimeout).ConfigureAwait(false);
                await DrainAsync().WaitAsync(_host.StopTimeout).ConfigureAwait(false);
                await CleanAsync().ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or InvalidOperationException)
        {
            await ForceAsync().ConfigureAwait(false);
        }

        if (_transport.Exit is { IsCompletedSuccessfully: true, Result: null } && !_forced)
        {
            // Liaison coupée : le système Linux ne s'en est peut-être pas aperçu, et l'étape continue.
            await ForceAsync().ConfigureAwait(false);
        }

        await _transport.DisposeAsync().ConfigureAwait(false);
        _output.Dispose();
    }

    /// <summary>Lit la sortie jusqu'à l'adieu de la session (un tube plein l'empêcherait de finir), ou attend la fin du programme.</summary>
    private async Task DrainAsync()
    {
        try
        {
            while (await _output.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                if (Answer(line, out _) == "bye")
                {
                    return;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // Une étape abandonnée lit encore, ou la liaison est fermée.
        }

        await _transport.Exit.ConfigureAwait(false);
    }

    /// <summary>La session est finie : laisse effacer son dossier avant de couper la liaison.</summary>
    private async Task CleanAsync()
    {
        try
        {
            await _transport.Exit.WaitAsync(CleanTimeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
        }
    }

    /// <summary>Attend une réponse de la session, avant toute étape.</summary>
    private async Task WaitAsync(string expected, Action<string>? output, CancellationToken cancellationToken)
    {
        var received = new StringBuilder();
        while (await ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            if (Answer(line, out _) is not { } answer)
            {
                if (received.Length < 8 * 1024)
                {
                    received.Append(line.Replace("\0", string.Empty, StringComparison.Ordinal)).Append('\n');
                }

                continue;
            }

            if (answer == expected)
            {
                return;
            }

            if (answer == "waiting")
            {
                output?.Invoke("Une autre construction se sert du dossier de travail : attente de sa fin.");
            }

            if (answer.StartsWith("error ", StringComparison.Ordinal))
            {
                throw new LinuxHostException("Session Linux refusée : " + answer["error ".Length..]);
            }
        }

        int? code = null;
        try
        {
            code = await _transport.Exit.WaitAsync(_host.StopTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // Sortie fermée sans fin du programme.
        }

        throw _host.Failure(received.Append(_transport.Errors).ToString().Trim(), code);
    }

    private async Task<string?> ReadLineAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await _output.ReadLineAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            return null;
        }
    }

    private async Task<int> StepAsync(string name, string script, Action<string> output, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await SendFileAsync("step", name, script).ConfigureAwait(false);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stop = cancellationToken.Register(() => _ = StopAsync(finished.Task));
        try
        {
            while (await ReadLineAsync(CancellationToken.None).ConfigureAwait(false) is { } line)
            {
                // La marque suit parfois une sortie sans fin de ligne.
                var answer = Answer(line, out var text);
                if (text.Length > 0 || answer is null)
                {
                    output(text);
                }

                if (answer?.StartsWith($"done {name} ", StringComparison.Ordinal) == true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    return int.Parse(answer[$"done {name} ".Length..], CultureInfo.InvariantCulture);
                }

                if (answer?.StartsWith("error ", StringComparison.Ordinal) == true)
                {
                    throw new LinuxHostException("Session Linux refusée : " + answer["error ".Length..]);
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            throw Stopped();
        }
        finally
        {
            finished.SetResult();
        }
    }

    /// <summary>Réponse de la session portée par cette ligne, ou null ; <paramref name="text"/> reçoit la sortie qui la précède.</summary>
    private string? Answer(string line, out string text)
    {
        var at = line.IndexOf(_mark, StringComparison.Ordinal);
        text = at < 0 ? line : line[..at];
        return at < 0 ? null : line[(at + _mark.Length)..];
    }

    private LinuxHostException Stopped()
    {
        if (_transport.Exit is { IsCompletedSuccessfully: true, Result: null })
        {
            return new LinuxHostException($"Liaison perdue avec {_host.Name}.");
        }

        var details = _transport.Errors.Trim();
        return new LinuxHostException("La session Linux s'est arrêtée." + (details.Length > 0 ? " " + details : string.Empty));
    }

    /// <summary>Arrête l'étape en cours ; une session qui ne répond plus est fermée de force.</summary>
    private async Task StopAsync(Task finished)
    {
        try
        {
            await WriteAsync("cancel\n").WaitAsync(_host.StopTimeout).ConfigureAwait(false);
            await finished.WaitAsync(_host.StopTimeout).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or TimeoutException)
        {
            await ForceAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Second canal, puis liaison coupée, puis dernier recours de l'hôte.</summary>
    private async Task ForceAsync()
    {
        _forced = true;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var stopped = false;
        try
        {
            stopped = await _host.StopSessionAsync(Id, limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Le système ne répond plus.
        }

        if (stopped)
        {
            await CleanAsync().ConfigureAwait(false);
        }

        _transport.Kill();
        if (!stopped)
        {
            await _host.TerminateAsync().ConfigureAwait(false);
        }
    }

    private Task SendFileAsync(string kind, string name, string text) => SendAsync($"{kind} {name} {Utf8.GetByteCount(text)}\n{text}");

    /// <summary>Envoie à la session. Si elle est déjà finie, ce n'est pas l'envoi mais l'attente de la réponse qui dit pourquoi.</summary>
    private async Task SendAsync(string text)
    {
        try
        {
            await WriteAsync(text).ConfigureAwait(false);
        }
        catch (IOException)
        {
            try
            {
                await _transport.Exit.WaitAsync(_host.StopTimeout).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // Entrée fermée sans fin du programme : aucune réponse ne viendrait.
                throw Stopped();
            }
        }
    }

    private async Task WriteAsync(string text)
    {
        try
        {
            await _transport.Input.WriteAsync(Utf8.GetBytes(text)).ConfigureAwait(false);
            await _transport.Input.FlushAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException ex)
        {
            throw new IOException(ex.Message, ex);
        }
    }
}
