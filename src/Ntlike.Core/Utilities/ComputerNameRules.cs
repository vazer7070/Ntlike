namespace Ntlike.Core.Utilities;

/// <summary>Raison du refus d'un nom d'ordinateur (voir <see cref="ComputerNameRules"/>).</summary>
public enum ComputerNameProblem
{
    /// <summary>Nom vide.</summary>
    Empty,

    /// <summary>Un seul caractère (un nom d'hôte DNS en compte au moins deux).</summary>
    TooShort,

    /// <summary>Plus de 15 caractères (limite NetBIOS).</summary>
    TooLong,

    /// <summary>Autre caractère qu'une lettre non accentuée, un chiffre ou un tiret.</summary>
    InvalidCharacters,

    /// <summary>Tiret en tête ou en fin.</summary>
    EdgeHyphen,

    /// <summary>Uniquement des chiffres.</summary>
    DigitsOnly,

    /// <summary>Nom réservé (chaîne SID du langage SDDL, RFC 952 ou mot réservé de Windows).</summary>
    Reserved,
}

/// <summary>
/// Règles uniques des noms d'ordinateur, communes au fichier de réponses, à la validation des presets, à la jonction au
/// domaine et au script qui calcule un nom selon un modèle.
/// </summary>
/// <remarks>
/// Source : « Naming conventions in Active Directory for computers, domains, sites, and OUs » (Microsoft Learn,
/// troubleshoot/windows-server/active-directory). Le nom NetBIOS d'un poste Windows étant aussi son nom d'hôte DNS, les deux
/// jeux de règles se cumulent : 2 à 15 caractères, lettres non accentuées, chiffres et tirets, ni tiret en tête ou en fin, ni
/// uniquement des chiffres. Sont réservés : les chaînes SID de deux lettres du langage SDDL (« SID Strings », sddl.h), les
/// noms GATEWAY, GW et TAC (RFC 952) et les mots réservés de Windows (ceux qui contiennent un espace sont déjà exclus par les
/// caractères autorisés). La comparaison ignore la casse.
/// </remarks>
public static class ComputerNameRules
{
    /// <summary>Longueur minimale (nom d'hôte DNS).</summary>
    public const int MinLength = 2;

    /// <summary>Longueur maximale (nom NetBIOS).</summary>
    public const int MaxLength = 15;

    /// <summary>
    /// Préfixe ajouté par le script des modèles à un nom d'un seul caractère ou réservé (<c>BA</c> donne <c>PC-BA</c>).
    /// </summary>
    public const string SafePrefix = "PC-";

    /// <summary>Chaînes SID du langage SDDL, séparées par des espaces.</summary>
    internal const string SddlSidStringList =
        "AA AC AN AO AP AU BA BG BO BU CA CD CG CN CO CY DA DC DD DG DU EA ED EK ER ES HA HI HO IS IU KA LA LG LS LU LW ME MP MU "
        + "NO NS NU OW PA PO PS PU RA RC RD RE RM RO RS RU SA SH SI SO SS SU SY UD WD WR";

    /// <summary>Noms réservés par la RFC 952, séparés par des espaces.</summary>
    internal const string RfcReservedNameList = "GATEWAY GW TAC";

    /// <summary>Mots réservés de Windows d'un seul tenant, séparés par des espaces.</summary>
    internal const string WindowsReservedWordList =
        "ANONYMOUS BATCH BUILTIN DIALUP DOMAIN ENTERPRISE INTERACTIVE INTERNET LOCAL NETWORK NULL PROXY RESTRICTED SELF SERVER "
        + "SERVICE SYSTEM USERS WORLD";

    /// <summary>Tous les noms réservés, séparés par des espaces (repris tels quels par le script des modèles).</summary>
    internal const string ReservedNameList = SddlSidStringList + " " + RfcReservedNameList + " " + WindowsReservedWordList;

    /// <summary>Chaînes SID de deux lettres du langage SDDL (<c>BA</c>, <c>SY</c>…).</summary>
    public static IReadOnlyList<string> SddlSidStrings { get; } = SddlSidStringList.Split(' ');

    /// <summary>Noms d'hôte réservés par la RFC 952.</summary>
    public static IReadOnlyList<string> RfcReservedNames { get; } = RfcReservedNameList.Split(' ');

    /// <summary>Mots réservés de Windows (« Table of reserved words ») utilisables comme nom sans espace.</summary>
    public static IReadOnlyList<string> WindowsReservedWords { get; } = WindowsReservedWordList.Split(' ');

    /// <summary>Indique si le nom est réservé (casse ignorée).</summary>
    public static bool IsReserved(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return SddlSidStrings.Concat(RfcReservedNames).Concat(WindowsReservedWords).Contains(name, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Caractère autorisé dans un nom d'ordinateur : lettre non accentuée, chiffre ou tiret.</summary>
    public static bool IsAllowedCharacter(char c) => char.IsAsciiLetterOrDigit(c) || c == '-';

    /// <summary>Tous les problèmes du nom, le plus important en tête ; liste vide si le nom est valide.</summary>
    public static IReadOnlyList<ComputerNameProblem> Problems(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return [ComputerNameProblem.Empty];
        }

        var problems = new List<ComputerNameProblem>();
        if (name.Length < MinLength)
        {
            problems.Add(ComputerNameProblem.TooShort);
        }

        if (name.Length > MaxLength)
        {
            problems.Add(ComputerNameProblem.TooLong);
        }

        if (!name.All(IsAllowedCharacter))
        {
            problems.Add(ComputerNameProblem.InvalidCharacters);
        }

        if (name[0] == '-' || name[^1] == '-')
        {
            problems.Add(ComputerNameProblem.EdgeHyphen);
        }

        if (name.All(char.IsAsciiDigit))
        {
            problems.Add(ComputerNameProblem.DigitsOnly);
        }

        if (IsReserved(name))
        {
            problems.Add(ComputerNameProblem.Reserved);
        }

        return problems;
    }

    /// <summary>Raison du refus en français (sans majuscule ni point final), ou null si le nom est valide.</summary>
    public static string? Check(string? name)
    {
        var problems = Problems(name);
        return problems.Count == 0 ? null : Describe(name ?? string.Empty, problems[0]);
    }

    /// <summary>Description en français d'un problème de <see cref="Problems"/> (sans majuscule ni point final).</summary>
    public static string Describe(string name, ComputerNameProblem problem)
    {
        ArgumentNullException.ThrowIfNull(name);
        return problem switch
        {
            ComputerNameProblem.Empty => "le nom de l'ordinateur est vide",
            ComputerNameProblem.TooShort => $"le nom de l'ordinateur doit comporter au moins {MinLength} caractères",
            ComputerNameProblem.TooLong => $"le nom de l'ordinateur dépasse {MaxLength} caractères",
            ComputerNameProblem.InvalidCharacters =>
                "le nom de l'ordinateur ne peut contenir que des lettres non accentuées, des chiffres et des tirets",
            ComputerNameProblem.EdgeHyphen => "le nom de l'ordinateur ne peut pas commencer ni se terminer par un tiret",
            ComputerNameProblem.DigitsOnly => "le nom de l'ordinateur ne peut pas être composé uniquement de chiffres",
            ComputerNameProblem.Reserved => $"« {name} » est un nom réservé ({DescribeReservation(name)})",
            _ => throw new ArgumentOutOfRangeException(nameof(problem), problem, null),
        };
    }

    private static string DescribeReservation(string name)
    {
        if (SddlSidStrings.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            return "abréviation d'un compte bien connu dans les descripteurs de sécurité de Windows";
        }

        return RfcReservedNames.Contains(name, StringComparer.OrdinalIgnoreCase) ? "RFC 952" : "mot réservé de Windows";
    }
}
