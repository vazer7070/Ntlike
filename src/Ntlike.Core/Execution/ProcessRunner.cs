using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;

namespace Ntlike.Core.Execution;

/// <summary>
/// Exécution réelle de processus (<see cref="Process"/>), sans interpréteur de commandes : la ligne d'arguments de
/// <see cref="ProcessRequest.Arguments"/> est transmise telle quelle (<see cref="ProcessStartInfo.Arguments"/>), elle doit
/// donc être déjà quotée (voir <see cref="Utilities.CommandLine"/>).
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>Sorties standard et d'erreur lues en continu et découpées en lignes sur CR, LF et CRLF (dism.exe redessine sa
/// barre de progression avec des retours chariot) ; le rappel n'est jamais appelé en parallèle, ni après le retour de
/// <see cref="RunAsync"/> (un descendant détaché qui garde les tubes ouverts est attendu au plus
/// <see cref="OutputDrainTimeout"/>).</item>
/// <item>Décodage : sous Windows, page de code OEM du système (celle des consoles, utilisée par dism.exe et reg.exe),
/// obtenue par <c>GetOEMCP</c> et <see cref="CodePagesEncodingProvider"/> ; ailleurs, UTF-8.</item>
/// <item>L'entrée standard est fermée immédiatement : un programme qui attend une saisie reçoit une fin de fichier.</item>
/// <item>Délai dépassé ou annulation : toute l'arborescence de processus est terminée. Le délai donne un résultat
/// <see cref="ProcessResult.TimedOut"/> (code -1) ; l'annulation lève <see cref="OperationCanceledException"/>.</item>
/// </list>
/// </remarks>
public sealed class ProcessRunner : IProcessRunner
{
    private static readonly Lazy<Encoding> SystemOutputEncoding = new(ResolveSystemOutputEncoding);
    private readonly Encoding? _outputEncoding;

    /// <summary>Exécuteur utilisant l'encodage de sortie du système (<see cref="DefaultOutputEncoding"/>).</summary>
    public ProcessRunner()
    {
    }

    /// <summary>Exécuteur décodant les sorties avec l'encodage indiqué.</summary>
    public ProcessRunner(Encoding outputEncoding)
    {
        _outputEncoding = outputEncoding ?? throw new ArgumentNullException(nameof(outputEncoding));
    }

    /// <summary>Encodage de sortie par défaut : page de code OEM sous Windows, UTF-8 ailleurs.</summary>
    public static Encoding DefaultOutputEncoding => SystemOutputEncoding.Value;

    /// <summary>Encodage utilisé pour décoder les sorties des processus.</summary>
    public Encoding OutputEncoding => _outputEncoding ?? SystemOutputEncoding.Value;

    /// <summary>
    /// Attente maximale de la fin des flux après la sortie du processus (un petit-enfant détaché peut garder les tubes
    /// ouverts) ; au-delà, la sortie déjà lue est conservée.
    /// </summary>
    internal TimeSpan OutputDrainTimeout { get; init; } = TimeSpan.FromSeconds(10);

    public async Task<ProcessResult> RunAsync(ProcessRequest request, Action<string>? outputLine = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.FileName))
        {
            throw new ArgumentException("Le programme à exécuter n'est pas indiqué.", nameof(request));
        }

        cancellationToken.ThrowIfCancellationRequested();
        var encoding = OutputEncoding;
        var startInfo = new ProcessStartInfo
        {
            FileName = request.FileName,
            Arguments = request.Arguments ?? string.Empty,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = encoding,
            StandardErrorEncoding = encoding,
        };
        if (!string.IsNullOrEmpty(request.WorkingDirectory))
        {
            startInfo.WorkingDirectory = request.WorkingDirectory;
        }

        if (request.Environment is { } environment)
        {
            foreach (var (name, value) in environment)
            {
                startInfo.Environment[name] = value;
            }
        }

        using var process = new Process { StartInfo = startInfo };
        var stopwatch = Stopwatch.StartNew();
        try
        {
            if (!process.Start())
            {
                throw new InvalidOperationException($"Impossible de démarrer « {request.FileName} ».");
            }
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or PlatformNotSupportedException or InvalidOperationException)
        {
            throw new InvalidOperationException($"Impossible de démarrer « {request.FileName} » : {ex.Message}", ex);
        }

        try
        {
            process.StandardInput.Close();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // Le processus est peut-être déjà terminé : sans importance.
        }

        var sink = new LineSink(outputLine);
        var standardOutput = new StringBuilder();
        var standardError = new StringBuilder();
        var outputTask = Task.Run(() => PumpAsync(process.StandardOutput.BaseStream, encoding, standardOutput, sink), CancellationToken.None);
        var errorTask = Task.Run(() => PumpAsync(process.StandardError.BaseStream, encoding, standardError, sink), CancellationToken.None);

        using var timeoutSource = request.Timeout is { } timeout && timeout > TimeSpan.Zero && timeout != System.Threading.Timeout.InfiniteTimeSpan
            ? new CancellationTokenSource(timeout)
            : null;
        using var linkedSource = timeoutSource is null
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)
            : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutSource.Token);

        var timedOut = false;
        var cancelled = false;
        try
        {
            await process.WaitForExitAsync(linkedSource.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            cancelled = cancellationToken.IsCancellationRequested;
            timedOut = !cancelled;
            KillTree(process);
            try
            {
                await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // Processus impossible à terminer : on rend la main quand même.
            }
        }

        stopwatch.Stop();
        var streams = Task.WhenAll(outputTask, errorTask);
        if (await Task.WhenAny(streams, Task.Delay(OutputDrainTimeout, CancellationToken.None)).ConfigureAwait(false) != streams)
        {
            // Un descendant garde les tubes ouverts : on rend la main avec la sortie déjà lue.
            KillTree(process);
        }

        // Plus aucune ligne transmise après le retour : le rappel n'est jamais appelé pendant une autre action.
        sink.Close();
        sink.ThrowIfFailed();
        if (cancelled)
        {
            throw new OperationCanceledException(cancellationToken);
        }

        string output;
        string error;
        lock (standardOutput)
        {
            output = standardOutput.ToString();
        }

        lock (standardError)
        {
            error = standardError.ToString();
        }

        return new ProcessResult(timedOut ? -1 : process.ExitCode, output, error, stopwatch.Elapsed) { TimedOut = timedOut };
    }

    /// <summary>Encodage d'une page de code (via <see cref="CodePagesEncodingProvider"/>), ou UTF-8 si elle est inconnue.</summary>
    internal static Encoding GetEncodingOrUtf8(int codePage)
    {
        if (codePage is <= 0 or 65001)
        {
            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        }

        try
        {
            return CodePagesEncodingProvider.Instance.GetEncoding(codePage) ?? Encoding.GetEncoding(codePage);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        }
    }

    private static Encoding ResolveSystemOutputEncoding()
    {
        if (!OperatingSystem.IsWindows())
        {
            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        }

        int codePage;
        try
        {
            codePage = checked((int)NativeMethods.GetOEMCP());
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or OverflowException)
        {
            codePage = CultureInfo.CurrentCulture.TextInfo.OEMCodePage;
        }

        return GetEncodingOrUtf8(codePage);
    }

    private static void KillTree(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException or AggregateException)
        {
            // Déjà terminé ou inaccessible.
        }
    }

    private static async Task PumpAsync(Stream stream, Encoding encoding, StringBuilder capture, LineSink sink)
    {
        var decoder = encoding.GetDecoder();
        var bytes = new byte[4096];
        var chars = new char[encoding.GetMaxCharCount(bytes.Length) + 2];
        var splitter = new OutputLineSplitter(sink.Emit);
        var first = true;
        try
        {
            while (true)
            {
                var read = await stream.ReadAsync(bytes.AsMemory(), CancellationToken.None).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                var count = decoder.GetChars(bytes, 0, read, chars, 0, flush: false);
                var span = chars.AsSpan(0, count);
                if (first && span.Length > 0)
                {
                    first = false;
                    if (span[0] == '\uFEFF')
                    {
                        span = span[1..];
                    }
                }

                lock (capture)
                {
                    capture.Append(span);
                }

                splitter.Write(span);
            }

            var tail = decoder.GetChars([], 0, 0, chars, 0, flush: true);
            if (tail > 0)
            {
                lock (capture)
                {
                    capture.Append(chars, 0, tail);
                }

                splitter.Write(chars.AsSpan(0, tail));
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // Tube fermé brutalement (processus terminé) : on garde ce qui a été lu.
        }

        splitter.Flush();
    }

    /// <summary>Transmet les lignes au rappel sous verrou et mémorise sa première exception.</summary>
    private sealed class LineSink
    {
        private readonly Action<string>? _callback;
        private readonly object _sync = new();
        private ExceptionDispatchInfo? _failure;
        private bool _closed;

        public LineSink(Action<string>? callback)
        {
            _callback = callback;
        }

        public void Emit(string line)
        {
            if (_callback is null)
            {
                return;
            }

            lock (_sync)
            {
                if (_failure is not null || _closed)
                {
                    return;
                }

                try
                {
                    _callback(line);
                }
                catch (Exception ex)
                {
                    _failure = ExceptionDispatchInfo.Capture(ex);
                }
            }
        }

        /// <summary>Ignore les lignes lues ensuite (descendant détaché qui écrit encore).</summary>
        public void Close()
        {
            lock (_sync)
            {
                _closed = true;
            }
        }

        public void ThrowIfFailed()
        {
            lock (_sync)
            {
                _failure?.Throw();
            }
        }
    }

    private static class NativeMethods
    {
        [DllImport("kernel32.dll", ExactSpelling = true)]
        public static extern uint GetOEMCP();
    }
}

/// <summary>
/// Découpe un flux de caractères en lignes sur LF, CRLF et CR seul (redessin d'une barre de progression).
/// Une ligne vide n'est émise que pour un saut de ligne réel (LF ou CRLF), pas pour un retour chariot en début de ligne
/// ni pour la séquence CR CR LF (ligne déjà terminée par un CR, écrite par un programme en mode texte).
/// </summary>
internal sealed class OutputLineSplitter
{
    private readonly Action<string> _emit;
    private readonly StringBuilder _line = new();
    private bool _pendingCarriageReturn;
    private bool _carriageReturnOnEmptyLine;
    private bool _lineEndedByCarriageReturn;

    public OutputLineSplitter(Action<string> emit)
    {
        _emit = emit ?? throw new ArgumentNullException(nameof(emit));
    }

    public void Write(ReadOnlySpan<char> chars)
    {
        foreach (var c in chars)
        {
            if (_pendingCarriageReturn)
            {
                _pendingCarriageReturn = false;
                if (c == '\n')
                {
                    if (_carriageReturnOnEmptyLine)
                    {
                        _emit(string.Empty);
                    }

                    _lineEndedByCarriageReturn = false;
                    continue;
                }
            }

            switch (c)
            {
                case '\r':
                    if (_line.Length > 0)
                    {
                        _carriageReturnOnEmptyLine = false;
                        EmitLine();
                        _lineEndedByCarriageReturn = true;
                    }
                    else
                    {
                        _carriageReturnOnEmptyLine = !_lineEndedByCarriageReturn;
                    }

                    _pendingCarriageReturn = true;
                    break;
                case '\n':
                    EmitLine();
                    _lineEndedByCarriageReturn = false;
                    break;
                default:
                    _line.Append(c);
                    _lineEndedByCarriageReturn = false;
                    break;
            }
        }
    }

    public void Flush()
    {
        _pendingCarriageReturn = false;
        _lineEndedByCarriageReturn = false;
        if (_line.Length > 0)
        {
            EmitLine();
        }
    }

    private void EmitLine()
    {
        var text = _line.ToString();
        _line.Clear();
        _emit(text);
    }
}
