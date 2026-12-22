namespace Ntlike.Cli;

/// <summary>
/// Refus ou échec attendu d'une commande : le message français est affiché tel quel sur la sortie d'erreur (sans pile
/// d'appels) et <see cref="ExitCode"/> devient le code de sortie du processus.
/// </summary>
public sealed class CliException : Exception
{
    /// <param name="exitCode">Code de sortie (voir <see cref="ExitCodes"/>).</param>
    /// <param name="message">Message français, sans valeur secrète.</param>
    /// <param name="advice">Marche à suivre, affichée sous le message.</param>
    /// <param name="inner">Cause (affichée avec <c>NTLIKE_DEBUG=1</c>).</param>
    public CliException(int exitCode, string message, string? advice = null, Exception? inner = null)
        : base(message, inner)
    {
        ExitCode = exitCode;
        Advice = advice;
    }

    public int ExitCode { get; }

    public string? Advice { get; }
}
