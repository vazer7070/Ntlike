using Spectre.Console;

namespace Ntlike.Cli;

/// <summary>Saisie masquée d'un mot de passe ou d'un jeton.</summary>
internal static class MaskedInput
{
    /// <summary>Demande une valeur sans l'afficher.</summary>
    /// <param name="prompts">Console interactive (voir <see cref="ErrorConsole.ForPrompts"/>).</param>
    /// <param name="label">Question, sans balisage.</param>
    /// <param name="cancellationToken">Annulation (Ctrl+C).</param>
    /// <param name="allowEmpty">Accepte une réponse vide.</param>
    /// <exception cref="OperationCanceledException">Saisie interrompue.</exception>
    public static string Ask(IAnsiConsole prompts, string label, CancellationToken cancellationToken, bool allowEmpty = false)
    {
        ArgumentNullException.ThrowIfNull(prompts);

        // La question est écrite à part : une invite interprète son texte.
        prompts.Write(new Text(label));
        var prompt = new TextPrompt<string>(string.Empty).Secret();
        if (allowEmpty)
        {
            prompt.AllowEmpty();
        }

        // Le moteur résout les secrets de façon synchrone, mais seule la lecture asynchrone est interrompue par Ctrl+C.
        return prompt.ShowAsync(prompts, cancellationToken).GetAwaiter().GetResult();
    }
}
