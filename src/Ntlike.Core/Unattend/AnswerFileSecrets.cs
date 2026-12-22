using System.Text.RegularExpressions;

namespace Ntlike.Core.Unattend;

/// <summary>Secrets que contient, ou peut contenir, un fichier de réponses.</summary>
[Flags]
internal enum AnswerFileSecrets
{
    /// <summary>Aucun secret reconnu.</summary>
    None = 0,

    /// <summary>Mots de passe (même masqués : l'encodage est réversible), identifiants ou blob de jonction hors ligne.</summary>
    Credentials = 1,

    /// <summary>Clé de produit absente du catalogue des clés publiées (MAK, clé commerciale).</summary>
    ProductKey = 2,

    /// <summary>Contenu non lu pendant la planification : traité comme s'il contenait des mots de passe.</summary>
    Unverified = 4,
}

/// <summary>
/// Recherche des secrets dans le texte d'un fichier de réponses, généré ou personnalisé. Elle porte sur le texte et non sur
/// l'arbre XML : les commentaires sont copiés avec le fichier et comptent donc aussi. Un mot de passe écrit dans une commande
/// (<c>net user</c>, script) n'est pas reconnu.
/// </summary>
internal static partial class AnswerFileSecretScan
{
    /// <summary>Secrets reconnus dans <paramref name="text"/>.</summary>
    public static AnswerFileSecrets Find(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var secrets = CredentialElement().IsMatch(text) ? AnswerFileSecrets.Credentials : AnswerFileSecrets.None;
        if (ProductKey().Matches(text).Any(m => ProductKeyCatalog.FindByKey(m.Value) is null))
        {
            secrets |= AnswerFileSecrets.ProductKey;
        }

        return secrets;
    }

    /// <summary>
    /// Élément dont le nom finit par <c>Password</c> (<c>AdministratorPassword</c>, <c>MachinePassword</c>…), <c>AccountData</c>
    /// (blob djoin) ou <c>Credentials</c>. La même expression sert à <c>Test-NtlikeAnswerFileSecrets</c> (Wds-ClientCommon.ps1).
    /// </summary>
    [GeneratedRegex(@"<\s*(?:[A-Za-z0-9_]+:)?(?:[A-Za-z0-9]*Password|AccountData|Credentials)\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex CredentialElement();

    [GeneratedRegex(@"(?<![A-Za-z0-9-])[A-Za-z0-9]{5}(?:-[A-Za-z0-9]{5}){4}(?![A-Za-z0-9-])", RegexOptions.CultureInvariant)]
    private static partial Regex ProductKey();
}
