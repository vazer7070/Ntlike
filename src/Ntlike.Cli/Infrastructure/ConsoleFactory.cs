using Spectre.Console;

namespace Ntlike.Cli;

/// <summary>
/// Consoles de la ligne de commande. Quand la sortie est redirigée (fichier, tube, journal d'intégration continue) :
/// largeur fixe, aucune séquence ANSI, aucune saisie. Sans terminal, la largeur rapportée par le système peut valoir 0
/// ou -1 et Spectre.Console n'afficherait alors que « … ».
/// </summary>
internal static class ConsoleFactory
{
    /// <summary>Largeur utilisée quand la sortie est redirigée ou quand la largeur du terminal n'est pas exploitable.</summary>
    public const int FallbackWidth = 200;

    /// <summary>Largeur minimale jugée exploitable pour un terminal.</summary>
    public const int MinimumWidth = 20;

    /// <summary>Console de la sortie standard (résultats des commandes).</summary>
    public static IAnsiConsole CreateOutput() =>
        Create(Console.Out, Console.IsOutputRedirected, Console.IsInputRedirected);

    /// <summary>Console de la sortie d'erreur (erreurs, messages d'accompagnement des sorties JSON).</summary>
    public static IAnsiConsole CreateError() =>
        Create(Console.Error, Console.IsErrorRedirected, Console.IsInputRedirected);

    internal static IAnsiConsole Create(TextWriter writer, bool outputRedirected, bool inputRedirected)
    {
        ArgumentNullException.ThrowIfNull(writer);
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Out = new AnsiConsoleOutput(writer),
            Ansi = outputRedirected ? AnsiSupport.No : AnsiSupport.Detect,
            ColorSystem = outputRedirected ? ColorSystemSupport.NoColors : ColorSystemSupport.Detect,
            Interactive = outputRedirected || inputRedirected ? InteractionSupport.No : InteractionSupport.Detect,

            // Spectre.Console rétablit les couleurs dans les journaux d'intégration continue qu'il reconnaît.
            Enrichment = new ProfileEnrichment { UseDefaultEnrichers = !outputRedirected },
        });
        ApplyWidth(console.Profile, outputRedirected);
        return console;
    }

    /// <summary>Fixe la largeur du profil si la sortie est redirigée ou si la largeur détectée est inexploitable.</summary>
    internal static void ApplyWidth(Profile profile, bool outputRedirected)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (outputRedirected || profile.Width < MinimumWidth)
        {
            profile.Width = FallbackWidth;
        }
    }
}

/// <summary>
/// Console de la sortie d'erreur (stderr), injectée séparément : les erreurs et les messages d'accompagnement n'altèrent
/// pas la sortie standard, qui reste exploitable par un script (<c>--json</c>, redirection).
/// </summary>
public sealed class ErrorConsole
{
    public ErrorConsole(IAnsiConsole console) => Console = console ?? throw new ArgumentNullException(nameof(console));

    public IAnsiConsole Console { get; }

    /// <summary>
    /// Console des saisies : la sortie standard, ou la sortie d'erreur quand seule la sortie standard est redirigée
    /// (<c>ntlike … &gt; fichier</c>) : la question reste visible et n'est pas écrite dans le fichier.
    /// </summary>
    /// <param name="output">Console de la sortie standard.</param>
    public IAnsiConsole ForPrompts(IAnsiConsole output)
    {
        ArgumentNullException.ThrowIfNull(output);
        return !output.Profile.Capabilities.Interactive && Console.Profile.Capabilities.Interactive ? Console : output;
    }
}
