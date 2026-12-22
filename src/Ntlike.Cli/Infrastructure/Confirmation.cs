using Spectre.Console;

namespace Ntlike.Cli;

/// <summary>Demande de confirmation des opérations qui modifient une image, un poste ou un serveur (<c>--yes</c> la supprime).</summary>
internal static class Confirmation
{
    /// <summary>Refuse l'opération si la confirmation ne peut pas être demandée (console non interactive, sans <c>--yes</c>).</summary>
    /// <param name="prompts">Console des saisies (voir <see cref="ErrorConsole.ForPrompts"/>).</param>
    /// <param name="yes">Option <c>--yes</c>.</param>
    /// <param name="advice">Marche à suivre affichée avec le refus.</param>
    /// <exception cref="CliException">Console non interactive.</exception>
    public static void EnsurePossible(IAnsiConsole prompts, bool yes, string advice)
    {
        ArgumentNullException.ThrowIfNull(prompts);
        if (!yes && !prompts.Profile.Capabilities.Interactive)
        {
            throw new CliException(ExitCodes.InvalidArguments, "Confirmation impossible : la console n'est pas interactive.", advice);
        }
    }

    /// <summary>Pose une question fermée ; la réponse par défaut est toujours « non ».</summary>
    public static Task<bool> AskAsync(IAnsiConsole prompts, string question, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(prompts);

        // La question est écrite à part : une invite interprète son texte.
        prompts.Write(new Text(question));
        var prompt = new ConfirmationPrompt(string.Empty)
        {
            Yes = 'o',
            No = 'n',
            DefaultValue = false,
            InvalidChoiceMessage = "[red]Répondez par o (oui) ou n (non).[/]",
        };
        return prompt.ShowAsync(prompts, cancellationToken);
    }
}
