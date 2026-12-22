using System.Globalization;
using System.Text.RegularExpressions;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Unattend;

/// <summary>
/// Règles de validation des valeurs d'un fichier de réponses (utilisables par l'interface pour une validation immédiate).
/// Chaque méthode <c>Check…</c> retourne null si la valeur est valide, sinon la raison en français.
/// </summary>
public static partial class UnattendValidation
{
    /// <summary>Longueur maximale d'un nom d'ordinateur (NetBIOS).</summary>
    public const int MaxComputerNameLength = ComputerNameRules.MaxLength;

    /// <summary>Longueur maximale d'un nom de compte local.</summary>
    public const int MaxAccountNameLength = 20;

    /// <summary>Longueur maximale de <c>RunSynchronousCommand/Path</c>.</summary>
    public const int MaxCommandPathLength = 259;

    /// <summary>Nombre maximal de commandes d'une liste (<c>Order</c> de 1 à 500).</summary>
    public const int MaxCommandCount = 500;

    /// <summary>Noms de comptes réservés par Windows (comparaison insensible à la casse).</summary>
    public static IReadOnlyList<string> ReservedAccountNames { get; } =
    [
        "administrator", "guest", "defaultaccount", "system", "network service", "local service", "none",
        "wdagutilityaccount", "wsiaccount",
    ];

    /// <summary>Jetons reconnus dans un modèle de nom d'ordinateur (<c>{SERIAL:8}</c>, <c>{MAC:6}</c>, <c>{RANDOM:5}</c>).</summary>
    public static IReadOnlyList<string> ComputerNamePatternTokens { get; } = ["SERIAL", "MAC", "RANDOM"];

    /// <summary>
    /// Nom d'ordinateur : 2 à 15 caractères, lettres non accentuées, chiffres et tirets, pas de tiret en tête ou en fin, pas
    /// uniquement des chiffres, pas un nom réservé (règles communes : <see cref="ComputerNameRules"/>).
    /// </summary>
    public static string? CheckComputerName(string? name) => ComputerNameRules.Check(name);

    /// <summary>
    /// Modèle de nom d'ordinateur (<see cref="Presets.ComputerNameMode.Pattern"/>) : texte autorisé et jetons
    /// <c>{SERIAL[:n]}</c>, <c>{MAC[:n]}</c>, <c>{RANDOM[:n]}</c> (n de 1 à 15), 15 caractères au plus au total (un jeton sans
    /// longueur compte pour un caractère). Un résultat d'un seul caractère, numérique ou réservé est corrigé sur le poste
    /// (<see cref="ComputerNamePatternScript"/>).
    /// </summary>
    public static string? CheckComputerNamePattern(string? pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern))
        {
            return "le modèle de nom est vide";
        }

        var literal = PatternToken().Replace(pattern, string.Empty);
        if (literal.Contains('{') || literal.Contains('}'))
        {
            return "le modèle contient un jeton inconnu (jetons reconnus : {SERIAL:n}, {MAC:n}, {RANDOM:n})";
        }

        if (!literal.All(ComputerNameRules.IsAllowedCharacter))
        {
            return "le texte fixe du modèle ne peut contenir que des lettres non accentuées, des chiffres et des tirets";
        }

        var minimumLength = literal.Length;
        var tokens = 0;
        foreach (Match match in PatternToken().Matches(pattern))
        {
            tokens++;
            var length = 1;
            if (match.Groups[2].Success
                && (!int.TryParse(match.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out length)
                    || length < 1 || length > MaxComputerNameLength))
            {
                return $"la longueur du jeton {match.Value} doit être comprise entre 1 et {MaxComputerNameLength}";
            }

            minimumLength += length;
        }

        if (tokens == 0)
        {
            return "le modèle ne contient aucun jeton : utilisez le mode « nom fixe »";
        }

        return minimumLength > MaxComputerNameLength
            ? $"le modèle prévoit {minimumLength} caractères, au-delà des {MaxComputerNameLength} autorisés (texte fixe et longueurs des jetons)"
            : null;
    }

    /// <summary>
    /// Longueur maximale d'un nom produit par le modèle, avant troncature : un jeton <c>{SERIAL}</c> ou <c>{MAC}</c> sans longueur
    /// compte pour 15, <c>{RANDOM}</c> pour <see cref="ComputerNamePatternScript.DefaultRandomLength"/>.
    /// </summary>
    public static int ComputerNamePatternMaxLength(string pattern)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        var total = PatternToken().Replace(pattern, string.Empty).Length;
        foreach (Match match in PatternToken().Matches(pattern))
        {
            total += match.Groups[2].Success && int.TryParse(match.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n)
                ? n
                : match.Groups[1].Value.Equals("RANDOM", StringComparison.OrdinalIgnoreCase)
                    ? ComputerNamePatternScript.DefaultRandomLength
                    : MaxComputerNameLength;
        }

        return total;
    }

    /// <summary>Nom de compte local : 1 à 20 caractères, sans <c>/ \ [ ] : ; | = , + * ? &lt; &gt; " % @</c>, ni nom réservé.</summary>
    public static string? CheckAccountName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "le nom du compte est vide";
        }

        if (name != name.Trim())
        {
            return "le nom du compte ne peut pas commencer ni se terminer par un espace";
        }

        if (name.Length > MaxAccountNameLength)
        {
            return $"le nom du compte dépasse {MaxAccountNameLength} caractères";
        }

        if (name.Any(char.IsControl) || name.IndexOfAny(AccountForbiddenCharacters) >= 0)
        {
            return "le nom du compte contient un caractère interdit (/ \\ [ ] : ; | = , + * ? < > \" % @ ou caractère de contrôle)";
        }

        if (name.EndsWith('.'))
        {
            return "le nom du compte ne peut pas se terminer par un point";
        }

        if (name.All(c => c is ' ' or '.'))
        {
            return "le nom du compte ne peut pas être composé uniquement d'espaces et de points";
        }

        if (ReservedAccountNames.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            return $"« {name} » est un nom de compte réservé par Windows";
        }

        return null;
    }

    /// <summary>Nom de groupe de travail : 1 à 15 caractères, sans <c>" / \ [ ] : ; | = , + * ? &lt; &gt;</c> ni caractère de contrôle.</summary>
    public static string? CheckWorkgroupName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "le nom du groupe de travail est vide";
        }

        if (name.Length > MaxComputerNameLength)
        {
            return $"le nom du groupe de travail dépasse {MaxComputerNameLength} caractères";
        }

        if (name.Any(char.IsControl) || name.IndexOfAny(WorkgroupForbiddenCharacters) >= 0)
        {
            return "le nom du groupe de travail contient un caractère interdit (\" / \\ [ ] : ; | = , + * ? < >)";
        }

        if (name.All(c => c is ' ' or '.'))
        {
            return "le nom du groupe de travail ne peut pas être composé uniquement d'espaces et de points";
        }

        return null;
    }

    /// <summary>Nom DNS de domaine (ex. <c>corp.contoso.local</c>) : étiquettes de 1 à 63 caractères (lettres, chiffres, tirets), 255 au total.</summary>
    public static string? CheckDomainName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "le nom du domaine est vide";
        }

        if (name.Contains("://", StringComparison.Ordinal) || name.Contains('/') || name.Contains('\\'))
        {
            return "le nom du domaine doit être un nom DNS (ex. corp.contoso.local), pas une adresse ni un chemin";
        }

        if (name.Length > 255)
        {
            return "le nom du domaine dépasse 255 caractères";
        }

        if (!DomainNamePattern().IsMatch(name))
        {
            return "le nom du domaine n'est pas un nom DNS valide (étiquettes de lettres, chiffres et tirets séparées par des points)";
        }

        return null;
    }

    /// <summary>Clé de produit : cinq groupes de cinq caractères (<c>XXXXX-XXXXX-XXXXX-XXXXX-XXXXX</c>).</summary>
    public static string? CheckProductKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return "la clé de produit est vide";
        }

        return ProductKeyPattern().IsMatch(NormalizeProductKey(key))
            ? null
            : "la clé de produit doit comporter cinq groupes de cinq lettres ou chiffres (XXXXX-XXXXX-XXXXX-XXXXX-XXXXX)";
    }

    /// <summary>Clé de produit en majuscules, sans espaces autour.</summary>
    public static string NormalizeProductKey(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return key.Trim().ToUpperInvariant();
    }

    /// <summary>Étiquette de langue (ex. <c>fr-FR</c>, <c>sr-Latn-RS</c>).</summary>
    public static string? CheckLanguageTag(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag))
        {
            return "la langue est vide";
        }

        return LanguageTagPattern().IsMatch(tag) ? null : $"« {tag} » n'est pas une étiquette de langue valide (ex. fr-FR)";
    }

    /// <summary>
    /// Disposition(s) de clavier <c>InputLocale</c> séparées par <c>;</c> : <c>LCID:KLID</c> (ex. <c>040c:0000040c</c>),
    /// étiquette de langue (ex. <c>fr-FR</c>) ou identifiants d'éditeur de méthode d'entrée <c>{GUID}{GUID}</c>.
    /// </summary>
    public static string? CheckInputLocale(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "la disposition de clavier est vide";
        }

        foreach (var part in value.Split(';'))
        {
            var item = part.Trim();
            if (!(InputLocalePattern().IsMatch(item) || LanguageTagPattern().IsMatch(item) || InputMethodPattern().IsMatch(item)))
            {
                return $"« {item} » n'est pas une disposition de clavier valide (ex. 040c:0000040c)";
            }
        }

        return null;
    }

    /// <summary>
    /// Unité d'organisation (DN LDAP), ex. <c>OU=Postes,DC=corp,DC=contoso,DC=local</c> : composants <c>OU=</c> ou <c>CN=</c>
    /// suivis des composants <c>DC=</c> du domaine.
    /// </summary>
    public static string? CheckOrganizationalUnit(string? distinguishedName)
    {
        if (string.IsNullOrWhiteSpace(distinguishedName))
        {
            return "l'unité d'organisation est vide";
        }

        if (distinguishedName.StartsWith("LDAP://", StringComparison.OrdinalIgnoreCase))
        {
            return "l'unité d'organisation doit être un nom distinctif sans préfixe LDAP:// (ex. OU=Postes,DC=corp,DC=local)";
        }

        var components = SplitDistinguishedName(distinguishedName);
        if (components is null)
        {
            return "l'unité d'organisation n'est pas un nom distinctif valide (composants « type=valeur » séparés par des virgules)";
        }

        var seenDc = false;
        var containers = 0;
        foreach (var (type, value) in components)
        {
            if (value.Length == 0)
            {
                return $"le composant « {type}= » de l'unité d'organisation est vide";
            }

            switch (type.ToUpperInvariant())
            {
                case "OU":
                case "CN":
                    if (seenDc)
                    {
                        return "les composants DC= doivent terminer l'unité d'organisation";
                    }

                    containers++;
                    break;
                case "DC":
                    seenDc = true;
                    break;
                default:
                    return $"composant « {type}= » inattendu dans l'unité d'organisation (OU=, CN= et DC= uniquement)";
            }
        }

        if (containers == 0)
        {
            return "l'unité d'organisation doit contenir au moins un composant OU= ou CN=";
        }

        return seenDc ? null : "l'unité d'organisation doit se terminer par les composants DC= du domaine";
    }

    /// <summary>Nom DNS déduit des composants <c>DC=</c> d'un nom distinctif (ex. <c>corp.contoso.local</c>), ou null.</summary>
    public static string? DomainFromDistinguishedName(string distinguishedName)
    {
        ArgumentNullException.ThrowIfNull(distinguishedName);
        var components = SplitDistinguishedName(distinguishedName);
        if (components is null)
        {
            return null;
        }

        var labels = components.Where(c => c.Type.Equals("DC", StringComparison.OrdinalIgnoreCase)).Select(c => c.Value).ToList();
        return labels.Count == 0 ? null : string.Join('.', labels);
    }

    /// <summary>
    /// Compte de jonction : nom seul (<c>svc-join</c>) ou UPN (<c>svc-join@corp.contoso.local</c>). La forme
    /// <c>DOMAINE\compte</c> est refusée : le domaine du compte se renseigne à part.
    /// </summary>
    public static string? CheckJoinUsername(string? username)
    {
        if (string.IsNullOrWhiteSpace(username))
        {
            return "le compte de jonction est vide";
        }

        if (username.Contains('\\'))
        {
            return "indiquez le compte sans domaine (svc-join) ou sous forme d'UPN (svc-join@corp.contoso.local), pas DOMAINE\\compte";
        }

        if (username.Any(char.IsControl) || username != username.Trim())
        {
            return "le compte de jonction contient des espaces en tête ou en fin, ou un caractère de contrôle";
        }

        var at = username.IndexOf('@');
        if (at >= 0)
        {
            if (at == 0 || at != username.LastIndexOf('@') || at == username.Length - 1)
            {
                return "l'UPN du compte de jonction doit avoir la forme compte@domaine";
            }

            return CheckDomainName(username[(at + 1)..]) is null
                ? null
                : "le suffixe de l'UPN du compte de jonction n'est pas un nom DNS valide";
        }

        return username.IndexOfAny(JoinUserForbiddenCharacters) >= 0
            ? "le compte de jonction contient un caractère interdit (\" / [ ] : ; | = , + * ? < >)"
            : null;
    }

    /// <summary>Indique si le compte est un UPN (<c>compte@domaine</c>).</summary>
    public static bool IsUserPrincipalName(string username) => username.Contains('@');

    private static readonly char[] AccountForbiddenCharacters = ['/', '\\', '[', ']', ':', ';', '|', '=', ',', '+', '*', '?', '<', '>', '"', '%', '@'];

    private static readonly char[] WorkgroupForbiddenCharacters = ['"', '/', '\\', '[', ']', ':', ';', '|', '=', ',', '+', '*', '?', '<', '>'];

    private static readonly char[] JoinUserForbiddenCharacters = ['"', '/', '[', ']', ':', ';', '|', '=', ',', '+', '*', '?', '<', '>'];

    /// <summary>Découpe un nom distinctif en composants (virgules échappées <c>\,</c> prises en compte) ; null si mal formé.</summary>
    private static List<(string Type, string Value)>? SplitDistinguishedName(string dn)
    {
        var result = new List<(string, string)>();
        var current = new System.Text.StringBuilder();
        var parts = new List<string>();
        for (var i = 0; i < dn.Length; i++)
        {
            var c = dn[i];
            if (c == '\\' && i + 1 < dn.Length)
            {
                current.Append(c).Append(dn[i + 1]);
                i++;
                continue;
            }

            if (c == ',')
            {
                parts.Add(current.ToString());
                current.Clear();
                continue;
            }

            current.Append(c);
        }

        parts.Add(current.ToString());
        foreach (var raw in parts)
        {
            var part = raw.Trim();
            var equals = part.IndexOf('=');
            if (equals <= 0)
            {
                return null;
            }

            var type = part[..equals].Trim();
            if (!type.All(char.IsAsciiLetter))
            {
                return null;
            }

            result.Add((type, part[(equals + 1)..].Trim()));
        }

        return result;
    }

    [GeneratedRegex(@"\{(SERIAL|MAC|RANDOM)(?::(\d+))?\}", RegexOptions.IgnoreCase)]
    private static partial Regex PatternToken();

    [GeneratedRegex(@"^(?=.{1,255}$)[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?(?:\.[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?)*$")]
    private static partial Regex DomainNamePattern();

    [GeneratedRegex("^([A-Z0-9]{5}-){4}[A-Z0-9]{5}$")]
    private static partial Regex ProductKeyPattern();

    [GeneratedRegex("^[A-Za-z]{2,3}(?:-[A-Za-z0-9]{2,8})*$")]
    private static partial Regex LanguageTagPattern();

    [GeneratedRegex("^[0-9A-Fa-f]{4}:[0-9A-Fa-f]{8}$")]
    private static partial Regex InputLocalePattern();

    [GeneratedRegex(@"^\{[0-9A-Fa-f]{8}(?:-[0-9A-Fa-f]{4}){3}-[0-9A-Fa-f]{12}\}\{[0-9A-Fa-f]{8}(?:-[0-9A-Fa-f]{4}){3}-[0-9A-Fa-f]{12}\}$")]
    private static partial Regex InputMethodPattern();
}
