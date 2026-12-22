using System.Text;
using Ntlike.Core.Execution;

namespace Ntlike.Cli;

/// <summary>Petits scripts Windows PowerShell exécutés directement par la ligne de commande (lecture seule).</summary>
internal static class PowerShellInline
{
    /// <summary>Chaîne entre apostrophes ; PowerShell traite aussi U+2018 à U+201B comme des apostrophes : elles sont doublées.</summary>
    public static string Quote(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var sb = new StringBuilder(value.Length + 2).Append('\'');
        foreach (var c in value)
        {
            if (c is '\'' or '\u2018' or '\u2019' or '\u201A' or '\u201B')
            {
                sb.Append(c);
            }

            sb.Append(c);
        }

        return sb.Append('\'').ToString();
    }

    /// <summary>
    /// Demande d'exécution d'un script court, transmis par <c>-EncodedCommand</c> (aucun problème de guillemets).
    /// </summary>
    /// <param name="powerShellPath">Chemin de powershell.exe.</param>
    /// <param name="script">Script ; toute erreur est écrite sur la sortie d'erreur et donne le code de sortie 1.</param>
    /// <param name="timeout">Délai maximal.</param>
    public static ProcessRequest CreateRequest(string powerShellPath, string script, TimeSpan? timeout = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(powerShellPath);
        ArgumentNullException.ThrowIfNull(script);
        var full = $$"""
            $ErrorActionPreference = 'Stop'; $ProgressPreference = 'SilentlyContinue'
            try {
            {{script}}
            }
            catch { [Console]::Error.WriteLine($_.Exception.Message); exit 1 }
            """;
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(full));
        return new ProcessRequest(powerShellPath, "-NoProfile -NonInteractive -ExecutionPolicy Bypass -OutputFormat Text -EncodedCommand " + encoded)
        {
            Timeout = timeout ?? TimeSpan.FromMinutes(5),
        };
    }

    /// <summary>Exécute un script et retourne ses lignes de sortie non vides.</summary>
    /// <param name="runner">Exécution des processus.</param>
    /// <param name="powerShellPath">Chemin de powershell.exe.</param>
    /// <param name="script">Script (voir <see cref="CreateRequest"/>).</param>
    /// <param name="failure">Début du message d'erreur (ex. « Montage de l'ISO impossible »).</param>
    /// <param name="cancellationToken">Annulation.</param>
    /// <param name="outputLine">Reçoit chaque ligne dès qu'elle est écrite, même si le script est ensuite interrompu.</param>
    /// <exception cref="CliException">Le script a échoué.</exception>
    public static async Task<IReadOnlyList<string>> RunAsync(
        IProcessRunner runner,
        string powerShellPath,
        string script,
        string failure,
        CancellationToken cancellationToken,
        Action<string>? outputLine = null)
    {
        ArgumentNullException.ThrowIfNull(runner);
        var result = await runner.RunAsync(CreateRequest(powerShellPath, script), outputLine, cancellationToken).ConfigureAwait(false);
        if (result.TimedOut)
        {
            throw new CliException(ExitCodes.ExecutionFailed, $"{failure} : délai dépassé.");
        }

        if (result.ExitCode != 0)
        {
            var details = string.Join(" ", SplitLines(result.StandardError).Concat(SplitLines(result.StandardOutput)).Take(5));
            throw new CliException(ExitCodes.ExecutionFailed, $"{failure} : {(details.Length == 0 ? $"code {result.ExitCode}" : details)}");
        }

        return SplitLines(result.StandardOutput);
    }

    private static string[] SplitLines(string text) =>
        text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>Script transmis par <see cref="CreateRequest"/> (tests et diagnostic).</summary>
    public static string? DecodeScript(ProcessRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        const string marker = "-EncodedCommand ";
        var start = request.Arguments.IndexOf(marker, StringComparison.Ordinal);
        return start < 0 ? null : Encoding.Unicode.GetString(Convert.FromBase64String(request.Arguments[(start + marker.Length)..]));
    }
}
