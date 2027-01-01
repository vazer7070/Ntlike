using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;
using Ntlike.Core.Planning;

namespace Ntlike.Core.Execution;

/// <summary>
/// Exécution réelle de processus (<see cref="Process"/>), sans interpréteur de commandes : la ligne d'arguments de
/// <see cref="ProcessRequest.Arguments"/> est transmise telle quelle (<see cref="ProcessStartInfo.Arguments"/>), elle doit
/// donc être déjà quotée (voir <see cref="Utilities.CommandLine"/>).
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>Sorties standard et d'erreur lues en continu et découpées en lignes sur CR, LF et CRLF ; chaque ligne est
/// transmise dès sa fin, sans attendre la suite. dism.exe redessine sa barre de progression par un retour chariot placé
/// <b>avant</b> chaque état : avec <see cref="ProcessRequest.OutputKind"/>, une barre est transmise dès qu'elle est complète.
/// Le rappel n'est jamais appelé en parallèle, ni après le retour de <see cref="RunAsync"/> (un descendant détaché qui garde
/// les tubes ouverts est attendu environ <see cref="OutputDrainTimeout"/> ; une lecture seulement en retard va à son terme).</item>
/// <item>Décodage : sous Windows, page de code OEM du système (celle des consoles, utilisée par dism.exe et reg.exe),
/// obtenue par <c>GetOEMCP</c> et <see cref="CodePagesEncodingProvider"/>, sauf les caractères UTF-8 (<see cref="ConsoleDecoder"/>) ; ailleurs, UTF-8.</item>
/// <item>Les dossiers de modules de PowerShell 7 sont retirés de <c>PSModulePath</c> (<see cref="ModulePath"/>).</item>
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
    /// Attente de la fin des flux après la sortie du processus (un petit-enfant détaché peut garder les tubes ouverts) ; ensuite,
    /// la lecture s'arrête dès que les tubes sont vides, et la sortie déjà lue est conservée.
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

        ModulePath.Clean(startInfo.Environment);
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

        using var family = ChildProcesses.Attach(process, request.Processors);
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
        var splitProgressBars = request.OutputKind == ProcessOutputKind.Dism;
        var outputPipe = new PipeReading();
        var errorPipe = new PipeReading();
        var outputTask = Task.Run(() => PumpAsync(process.StandardOutput.BaseStream, encoding, standardOutput, sink, splitProgressBars, outputPipe), CancellationToken.None);
        var errorTask = Task.Run(() => PumpAsync(process.StandardError.BaseStream, encoding, standardError, sink, splitProgressBars, errorPipe), CancellationToken.None);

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
        if (!cancelled && !timedOut)
        {
            family.Release();
        }

        if (!await DrainAsync(Task.WhenAll(outputTask, errorTask), outputPipe, errorPipe).ConfigureAwait(false))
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

    /// <summary>
    /// Attend la fin des flux d'un processus terminé ; false si un descendant les garde ouverts. Le délai ne suffit pas à le dire : sur un
    /// ordinateur chargé, ou avec un appelant lent, la lecture est seulement en retard, et s'arrêter perdrait ce que le processus a écrit.
    /// </summary>
    private async Task<bool> DrainAsync(Task streams, PipeReading output, PipeReading error)
    {
        var before = output.Bytes + error.Bytes;
        var step = OutputDrainTimeout;
        for (var empty = 0; empty < 2;)
        {
            await Task.WhenAny(streams, Task.Delay(step, CancellationToken.None)).ConfigureAwait(false);

            // Passe après les lectures déjà reçues, qui attendent leur tour dans la file des tâches.
            await Task.Factory.StartNew(static () => { }, CancellationToken.None, TaskCreationOptions.PreferFairness, TaskScheduler.Default).ConfigureAwait(false);
            if (streams.IsCompleted)
            {
                await streams.ConfigureAwait(false);
                return true;
            }

            // Au-delà de ce qu'un tube peut contenir, ce qui est lu a été écrit par un descendant, après la fin du processus.
            if (output.Bytes + error.Bytes - before > 2 * PipeReading.Capacity)
            {
                return false;
            }

            empty = output.IsEmpty && error.IsEmpty ? empty + 1 : 0;
            step = TimeSpan.FromMilliseconds(50);
        }

        return false;
    }

    private static async Task PumpAsync(Stream stream, Encoding encoding, StringBuilder capture, LineSink sink, bool splitProgressBars, PipeReading pipe)
    {
        var decoder = ConsoleDecoder.For(encoding);
        var bytes = new byte[4096];
        var chars = new char[ConsoleDecoder.MaxCharCount(encoding, bytes.Length)];
        var splitter = new OutputLineSplitter(sink.Emit, splitProgressBars);
        var first = true;
        try
        {
            while (true)
            {
                var reading = stream.ReadAsync(bytes.AsMemory(), CancellationToken.None);
                pipe.IsEmpty = !reading.IsCompleted;
                var read = await reading.ConfigureAwait(false);
                pipe.Add(read);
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
        pipe.IsEmpty = true;
    }

    /// <summary>Avancement de la lecture d'un tube, vu d'un autre fil.</summary>
    private sealed class PipeReading
    {
        /// <summary>Plus grand contenu d'un tube, en octets (limite de Linux ; 4 Ko sous Windows).</summary>
        public const long Capacity = 1 << 20;

        private long _bytes;
        private volatile bool _isEmpty;

        public long Bytes => Interlocked.Read(ref _bytes);

        /// <summary>Tout ce qui a été écrit est lu et traité : la lecture attend la suite, ou est finie.</summary>
        public bool IsEmpty
        {
            get => _isEmpty;
            set => _isEmpty = value;
        }

        public void Add(int read)
        {
            _isEmpty = false;
            Interlocked.Add(ref _bytes, read);
        }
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
/// Découpe un flux de caractères en lignes sur LF, CRLF et CR seul (redessin d'une barre de progression), indépendamment des
/// limites des blocs lus. Une ligne vide n'est émise que pour un saut de ligne réel (LF ou CRLF), pas pour un retour chariot
/// en début de ligne ni pour la séquence CR CR LF (ligne déjà terminée par un CR, écrite par un programme en mode texte).
/// Avec <c>splitProgressBars</c>, une barre de progression DISM est émise dès son <c>]</c> ; le texte qui la suit sur la même
/// ligne forme la ligne suivante, sans ses espaces de tête. Même découpage dans le script exporté (<c>Split-NtlOutput</c>).
/// </summary>
internal sealed class OutputLineSplitter
{
    private readonly Action<string> _emit;
    private readonly bool _splitProgressBars;
    private readonly StringBuilder _line = new();
    private bool _pendingCarriageReturn;
    private bool _carriageReturnOnEmptyLine;

    /// <summary>La ligne en cours a déjà été émise (CR, barre complète) : sa fin de ligne ne donne pas de ligne vide.</summary>
    private bool _lineAlreadyEmitted;
    private bool _afterProgressBar;

    public OutputLineSplitter(Action<string> emit, bool splitProgressBars = false)
    {
        _emit = emit ?? throw new ArgumentNullException(nameof(emit));
        _splitProgressBars = splitProgressBars;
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

                    _lineAlreadyEmitted = false;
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
                        _lineAlreadyEmitted = true;
                    }
                    else
                    {
                        _carriageReturnOnEmptyLine = !_lineAlreadyEmitted;
                    }

                    _pendingCarriageReturn = true;
                    _afterProgressBar = false;
                    break;
                case '\n':
                    if (_line.Length > 0 || !_lineAlreadyEmitted)
                    {
                        EmitLine();
                    }

                    _lineAlreadyEmitted = false;
                    _afterProgressBar = false;
                    break;
                case ' ' or '\t' when _afterProgressBar:
                    break;
                default:
                    _line.Append(c);
                    _lineAlreadyEmitted = false;
                    _afterProgressBar = false;
                    if (c == ']' && _splitProgressBars && DismOutput.TryParseProgress(_line.ToString()) is not null)
                    {
                        EmitLine();
                        _lineAlreadyEmitted = true;
                        _afterProgressBar = true;
                    }

                    break;
            }
        }
    }

    public void Flush()
    {
        _pendingCarriageReturn = false;
        _lineAlreadyEmitted = false;
        _afterProgressBar = false;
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
