using System.Globalization;
using System.Text;

namespace Ntlike.Core.Execution;

/// <summary>Niveau d'une ligne du journal d'exécution.</summary>
internal enum ExecutionLogLevel
{
    Info,
    Warning,
    Error,
    Output,
}

/// <summary>
/// Journal texte de l'exécution (<see cref="ExecutionOptions.LogFile"/>) : une ligne horodatée par message,
/// <c>2026-12-21 10:00:00.000 [INFO  ] message</c>, secrets masqués, UTF-8 avec BOM, ajout en fin de fichier existant.
/// Une erreur d'écriture désactive le journal sans interrompre l'exécution.
/// </summary>
internal sealed class ExecutionLog : IDisposable
{
    private readonly object _sync = new();
    private readonly SecretMasker _masker;
    private readonly Func<DateTimeOffset> _clock;
    private StreamWriter? _writer;

    private ExecutionLog(StreamWriter? writer, SecretMasker masker, Func<DateTimeOffset> clock, string? openError)
    {
        _writer = writer;
        _masker = masker;
        _clock = clock;
        OpenError = openError;
    }

    /// <summary>Erreur d'ouverture ou d'écriture du fichier (français), null si tout va bien.</summary>
    public string? OpenError { get; private set; }

    /// <summary>Ouvre le journal (aucun fichier si <paramref name="path"/> est vide).</summary>
    public static ExecutionLog Open(string? path, SecretMasker masker, Func<DateTimeOffset> clock)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return new ExecutionLog(null, masker, clock, null);
        }

        try
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
            var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true)) { AutoFlush = true, NewLine = "\r\n" };
            return new ExecutionLog(writer, masker, clock, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return new ExecutionLog(null, masker, clock, $"Impossible d'ouvrir le journal « {path} » : {ex.Message}");
        }
    }

    /// <summary>Écrit un message (chaque ligne d'un message multiligne est horodatée).</summary>
    public void Write(ExecutionLogLevel level, string message)
    {
        if (_writer is null)
        {
            return;
        }

        var masked = _masker.Apply(message);
        var tag = level switch
        {
            ExecutionLogLevel.Warning => "AVERT ",
            ExecutionLogLevel.Error => "ERREUR",
            ExecutionLogLevel.Output => "SORTIE",
            _ => "INFO  ",
        };
        lock (_sync)
        {
            if (_writer is null)
            {
                return;
            }

            try
            {
                var timestamp = _clock().ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
                foreach (var line in masked.ReplaceLineEndings("\n").Split('\n'))
                {
                    _writer.WriteLine($"{timestamp} [{tag}] {line}");
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or UnauthorizedAccessException)
            {
                OpenError = $"Écriture du journal impossible, journal désactivé (l'exécution continue) : {ex.Message}";
                var writer = _writer;
                _writer = null;
                try
                {
                    writer.Dispose();
                }
                catch (Exception disposeError) when (disposeError is IOException or ObjectDisposedException)
                {
                    // Le journal est déjà inutilisable.
                }
            }
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            _writer?.Dispose();
            _writer = null;
        }
    }
}
