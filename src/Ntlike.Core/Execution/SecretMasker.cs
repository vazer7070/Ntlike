using System.Text.RegularExpressions;

namespace Ntlike.Core.Execution;

/// <summary>
/// Masque les secrets dans un texte destiné au journal, à l'observateur ou à l'aperçu : valeurs connues (secrets résolus)
/// et détection des formes usuelles (<c>/password:…</c>, <c>-Token …</c>, <c>password=…</c>,
/// <c>ConvertTo-SecureString '…'</c>).
/// </summary>
/// <remarks>
/// La détection automatique ne reconnaît pas un mot de passe passé en argument positionnel (ex. <c>net use … motdepasse</c>) :
/// les modules ne doivent jamais placer un secret dans une ligne de commande (utiliser un fichier
/// <see cref="Planning.WriteTextFileAction.Sensitive"/>).
/// </remarks>
public sealed partial class SecretMasker
{
    /// <summary>Texte de remplacement d'un secret.</summary>
    public const string Mask = "********";

    private const string SensitiveWords = "password|passwd|passphrase|pwd|secret|token|apikey|api-key|api_key|credential";

    private readonly string[] _knownSecrets;

    /// <param name="knownSecrets">Valeurs à masquer partout où elles apparaissent (les valeurs vides sont ignorées).</param>
    public SecretMasker(IEnumerable<string>? knownSecrets = null)
    {
        _knownSecrets = (knownSecrets ?? [])
            .Where(s => !string.IsNullOrEmpty(s))
            .Distinct(StringComparer.Ordinal)
            .OrderByDescending(s => s.Length)
            .ToArray();
    }

    /// <summary>Masqueur sans valeur connue (détection automatique seule).</summary>
    public static SecretMasker Default { get; } = new();

    /// <summary>Retourne le texte avec les secrets remplacés par <see cref="Mask"/>.</summary>
    public string Apply(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text ?? string.Empty;
        }

        var result = text;
        foreach (var secret in _knownSecrets)
        {
            result = result.Replace(secret, Mask, StringComparison.Ordinal);
        }

        result = OptionValue().Replace(result, m => m.Groups["prefix"].Value + Mask);
        result = KeyValue().Replace(result, m => m.Groups["prefix"].Value + Mask);
        result = SecureStringLiteral().Replace(result, m => m.Groups["prefix"].Value + "'" + Mask + "'");
        return result;
    }

    /// <summary>Le nom (valeur de registre, option, variable) évoque un secret (password, pwd, token, secret…).</summary>
    public static bool IsSensitiveName(string? name) => !string.IsNullOrEmpty(name) && SensitiveName().IsMatch(name);

    [GeneratedRegex(SensitiveWords, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SensitiveName();

    /// <summary><c>/Password:valeur</c>, <c>-Token valeur</c>, <c>--api-key=valeur</c>…</summary>
    [GeneratedRegex(
        @"(?<prefix>(?<![\w-])(?:/|--?)[\w.-]*(?:" + SensitiveWords + @")[\w.-]*(?:[:=]\s*|\s+))(?<value>""(?:[^""\\]|\\.)*""|'(?:[^']|'')*'|[^\s""']+)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OptionValue();

    /// <summary><c>password=valeur</c>, <c>"token": "valeur"</c>… ; un code de problème (<c>NTL-SECRET-001 : …</c>) n'est pas un nom.</summary>
    [GeneratedRegex(
        @"(?<prefix>(?<![\w/-])(?!NTL-[A-Z0-9]+-\d+\s*:)[""']?[\w.-]*(?:" + SensitiveWords + @")[\w.-]*[""']?\s*[=:]\s*)(?<value>""[^""]*""|'[^']*'|[^\s;&,""']+)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex KeyValue();

    /// <summary><c>ConvertTo-SecureString 'valeur'</c> ou <c>ConvertTo-SecureString -String "valeur"</c>.</summary>
    [GeneratedRegex(
        @"(?<prefix>ConvertTo-SecureString\s+(?:-String\s+)?)(?<value>'(?:[^']|'')*'|""[^""]*"")",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SecureStringLiteral();
}
