using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Ntlike.Core.Execution;

namespace Ntlike.Core.Linux.Hosts;

/// <summary>
/// Session tenue par un seul programme (<c>Templates/Linux/session.sh</c>, protocole décrit à son début) : fichiers, secrets et étapes
/// passent par son entrée standard, en octets comptés.
/// </summary>
internal sealed class LinuxShellSession : ILinuxSession
{
    /// <summary>Attente de l'arrêt d'une étape annulée ou de la session (10 s laissées aux scripts), avant de la fermer de force.</summary>
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(20);

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private readonly Process _process;

    /// <summary>Marque des lignes de la session ; imprévisible, un programme exécuté ne peut pas l'imiter.</summary>
    private readonly string _mark;

    private readonly StringBuilder _errors = new();
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Début de chaque appel : fonctions de la machine qui construit, dossiers de la session.</summary>
    private readonly string _prologue;

    private LinuxShellSession(Process process, string id, string token)
    {
        _process = process;
        _mark = $"##ntlike:{token} ";
        _prologue = "set -euo pipefail\n. \"$NTLIKE_FICHIERS/common.sh\"\n. \"$NTLIKE_FICHIERS/host.sh\"\n"
            + $"ntl_dirs \"$NTLIKE_TRAVAIL/session-{id}\" \"$NTLIKE_FICHIERS\"\n";
    }

    public static async Task<LinuxShellSession> StartAsync(ProcessRequest request, string id, string workDirectory, CancellationToken cancellationToken)
    {
        var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12));
        var session = new LinuxShellSession(Start(request), id, token);
        try
        {
            session.ReadErrors();
            var program = LinuxShell.Template("session.sh");
            await session.SendAsync($"{Bytes(program)}\n{program}ntlike 1 {token}\n").ConfigureAwait(false);
            await session.WaitAsync("pret", cancellationToken).ConfigureAwait(false);
            await session.SendAsync($"travail {workDirectory}\n").ConfigureAwait(false);
            await session.WaitAsync("travail", cancellationToken).ConfigureAwait(false);
            await session.SendFileAsync("fichier", "common.sh", LinuxShell.Common()).ConfigureAwait(false);
            await session.SendFileAsync("fichier", "host.sh", LinuxShell.Host()).ConfigureAwait(false);
            var lines = new List<string>();
            if (await session.StepAsync("ouvrir", session._prologue + "ntl_open\n", lines.Add, cancellationToken).ConfigureAwait(false) != 0)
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
            await SendFileAsync("fichier", script.Name + ".sh", script.Text()).ConfigureAwait(false);
            var call = new StringBuilder(_prologue);
            foreach (var input in script.Inputs)
            {
                call.Append(CultureInfo.InvariantCulture, $"ntl_input {LinuxShell.Quote(input.Name)} {LinuxShell.Quote(input.HostPath)}\n");
            }

            var place = script.Place == LinuxPlace.Host ? "host" : "root";
            if (script.Secrets.Count > 0)
            {
                // Lus par l'étape sur son entrée standard : jamais dans un fichier que voit l'image.
                await SendFileAsync("secret", script.Name, LinuxShell.Secrets(script.Secrets)).ConfigureAwait(false);
                call.Append(CultureInfo.InvariantCulture, $"exec 5<\"$NTLIKE_SECRETS/{script.Name}\"\nrm -f -- \"$NTLIKE_SECRETS/{script.Name}\"\nntl_run {place} {script.Name} <&5 5<&-\n");
            }
            else
            {
                call.Append(CultureInfo.InvariantCulture, $"ntl_run {place} {script.Name}\n");
            }

            return await StepAsync(script.Name, call.ToString(), output, cancellationToken).ConfigureAwait(false);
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
            if (!_process.HasExited)
            {
                await SendAsync("fin\n").ConfigureAwait(false);
                _process.StandardInput.Close();
                await _process.WaitForExitAsync().WaitAsync(StopTimeout).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or InvalidOperationException)
        {
            Kill();
        }

        _process.Dispose();
    }

    private static Process Start(ProcessRequest request)
    {
        var info = new ProcessStartInfo(request.FileName, request.Arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = Utf8,
            StandardOutputEncoding = Utf8,
            StandardErrorEncoding = Utf8,
        };
        foreach (var (name, value) in request.Environment ?? new Dictionary<string, string>())
        {
            info.Environment[name] = value;
        }

        try
        {
            return Process.Start(info) ?? throw new LinuxHostException($"Impossible de démarrer « {request.FileName} ».");
        }
        catch (Win32Exception ex)
        {
            throw new LinuxHostException($"Impossible de démarrer « {request.FileName} » : {ex.Message}", ex);
        }
    }

    /// <summary>Attend une réponse de la session, avant toute étape.</summary>
    private async Task WaitAsync(string expected, CancellationToken cancellationToken)
    {
        while (await _process.StandardOutput.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            if (Answer(line, out _) is not { } answer)
            {
                continue;
            }

            if (answer == expected)
            {
                return;
            }

            if (answer.StartsWith("erreur ", StringComparison.Ordinal))
            {
                throw new LinuxHostException("Session Linux refusée : " + answer["erreur ".Length..]);
            }
        }

        throw Stopped();
    }

    private async Task<int> StepAsync(string name, string script, Action<string> output, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await SendFileAsync("etape", name, script).ConfigureAwait(false);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stop = cancellationToken.Register(() => _ = StopAsync(finished.Task));
        try
        {
            while (await _process.StandardOutput.ReadLineAsync(CancellationToken.None).ConfigureAwait(false) is { } line)
            {
                // La marque suit parfois une sortie sans fin de ligne.
                var answer = Answer(line, out var text);
                if (text.Length > 0 || answer is null)
                {
                    output(text);
                }

                if (answer?.StartsWith($"fin {name} ", StringComparison.Ordinal) == true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    return int.Parse(answer[$"fin {name} ".Length..], CultureInfo.InvariantCulture);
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
        lock (_errors)
        {
            var details = _errors.ToString().Trim();
            return new LinuxHostException("La session Linux s'est arrêtée." + (details.Length > 0 ? " " + details : string.Empty));
        }
    }

    private void ReadErrors()
    {
        _process.ErrorDataReceived += (_, e) =>
        {
            lock (_errors)
            {
                _errors.AppendLine(e.Data);
            }
        };
        _process.BeginErrorReadLine();
    }

    /// <summary>Arrête l'étape en cours ; une session qui ne répond plus est fermée de force.</summary>
    private async Task StopAsync(Task finished)
    {
        try
        {
            await SendAsync("annuler\n").ConfigureAwait(false);
            await finished.WaitAsync(StopTimeout).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or TimeoutException)
        {
            Kill();
        }
    }

    private void Kill()
    {
        try
        {
            _process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException or AggregateException)
        {
            // Déjà terminée.
        }
    }

    private Task SendFileAsync(string kind, string name, string text) => SendAsync($"{kind} {name} {Bytes(text)}\n{text}");

    private async Task SendAsync(string text)
    {
        await _process.StandardInput.BaseStream.WriteAsync(Utf8.GetBytes(text)).ConfigureAwait(false);
        await _process.StandardInput.BaseStream.FlushAsync().ConfigureAwait(false);
    }

    private static int Bytes(string text) => Utf8.GetByteCount(text);
}

/// <summary>Session du plan en cours, partagée par ses étapes ; service unique de l'application.</summary>
public sealed class LinuxSessions(ILinuxHost host) : IAsyncDisposable, IDisposable
{
    public ILinuxHost Host { get; } = host;

    public ILinuxSession? Current { get; private set; }

    public async Task OpenAsync(CancellationToken cancellationToken)
    {
        await CloseAsync().ConfigureAwait(false);
        Current = await Host.OpenAsync(cancellationToken).ConfigureAwait(false);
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
