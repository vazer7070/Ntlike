using System.Text.RegularExpressions;

namespace Ntlike.Cli;

/// <summary>
/// Traduction des messages de l'analyseur de la ligne de commande (Spectre.Console.Cli ne les fournit qu'en anglais).
/// Un message inconnu est conservé tel quel.
/// </summary>
internal static partial class ParserMessages
{
    /// <summary>Rappel de l'aide, affiché après une erreur d'arguments.</summary>
    public const string HelpHint = "Aide : ntlike <commande> --help";

    public static string Translate(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return "Ligne de commande invalide.";
        }

        foreach (var (pattern, replacement) in Translations())
        {
            var match = pattern.Match(message);
            if (match.Success)
            {
                return match.Result(replacement);
            }
        }

        return message;
    }

    private static IEnumerable<(Regex Pattern, string Replacement)> Translations()
    {
        yield return (UnknownCommand(), "Commande inconnue : « ${name} ».");
        yield return (UnknownOption(), "Option inconnue : « ${name} ».");
        yield return (MissingArgument(), "Argument obligatoire manquant : « ${name} » (commande « ${command} »).");
        yield return (MissingOption(), "Option obligatoire manquante : « ${name} » (commande « ${command} »).");
        yield return (MissingArgumentShort(), "Argument obligatoire manquant : « ${name} ».");
        yield return (MissingOptionShort(), "Option obligatoire manquante : « ${name} ».");
        yield return (MissingValue(), "L'option « ${name} » attend une valeur.");
        yield return (ConversionWithValues(), "Valeur invalide : « ${value} ». Valeurs acceptées : ${values}.");
        yield return (ListConversion(), "Valeur invalide : « ${value} » (nombre entier attendu ; répétez l'option pour indiquer plusieurs valeurs).");
        yield return (NumberConversion(), "Valeur invalide : « ${value} » (nombre entier attendu).");
        yield return (Conversion(), "Valeur invalide : « ${value} » (type attendu : ${type}).");
        yield return (CouldNotMatch(), "Argument inattendu : « ${value} ».");
        yield return (FlagValue(), "Cette option n'accepte pas de valeur.");
        yield return (MissingOptionName(), "Nom d'option manquant après le tiret.");
        yield return (UnexpectedOption(), "Option inattendue : « ${name} ».");
        yield return (MissingValueAfterSeparator(), "Valeur manquante après « = » ou « : ».");
        yield return (InvalidOptionName(), "Nom d'option invalide.");
    }

    [GeneratedRegex(@"^Unknown command '(?<name>[^']*)'", RegexOptions.CultureInvariant)]
    private static partial Regex UnknownCommand();

    [GeneratedRegex(@"^Unknown option '(?<name>[^']*)'", RegexOptions.CultureInvariant)]
    private static partial Regex UnknownOption();

    [GeneratedRegex(@"^Command '(?<command>[^']*)' is missing required argument '(?<name>[^']*)'", RegexOptions.CultureInvariant)]
    private static partial Regex MissingArgument();

    [GeneratedRegex(@"^Command '(?<command>[^']*)' is missing required option '(?<name>[^']*)'", RegexOptions.CultureInvariant)]
    private static partial Regex MissingOption();

    [GeneratedRegex(@"^Missing required argument '(?<name>[^']*)'", RegexOptions.CultureInvariant)]
    private static partial Regex MissingArgumentShort();

    [GeneratedRegex(@"^Missing required option '(?<name>[^']*)'", RegexOptions.CultureInvariant)]
    private static partial Regex MissingOptionShort();

    [GeneratedRegex(@"^Option '(?<name>[^']*)' is defined but no value has been provided", RegexOptions.CultureInvariant)]
    private static partial Regex MissingValue();

    [GeneratedRegex(@"^Failed to convert '(?<value>[^']*)' to (?<type>\S+)\. Valid values are '(?<values>[^']*)'", RegexOptions.CultureInvariant)]
    private static partial Regex ConversionWithValues();

    [GeneratedRegex(@"^Failed to convert '(?<value>[^']*)' to Int32\[\]", RegexOptions.CultureInvariant)]
    private static partial Regex ListConversion();

    /// <summary>Les seules options converties sont des nombres entiers, facultatifs (<c>Nullable`1</c>) ou non.</summary>
    [GeneratedRegex(@"^Failed to convert '(?<value>[^']*)' to (?:Int32|Nullable`1)", RegexOptions.CultureInvariant)]
    private static partial Regex NumberConversion();

    [GeneratedRegex(@"^Failed to convert '(?<value>[^']*)' to (?<type>\S+?)\.?(?:\s|$)", RegexOptions.CultureInvariant)]
    private static partial Regex Conversion();

    [GeneratedRegex(@"^Could not match '(?<value>[^']*)' with an argument", RegexOptions.CultureInvariant)]
    private static partial Regex CouldNotMatch();

    [GeneratedRegex(@"^Flags cannot be assigned a value", RegexOptions.CultureInvariant)]
    private static partial Regex FlagValue();

    [GeneratedRegex(@"^(?:Option does not have a name|Missing option name)", RegexOptions.CultureInvariant)]
    private static partial Regex MissingOptionName();

    [GeneratedRegex(@"^Unexpected option '(?<name>[^']*)'", RegexOptions.CultureInvariant)]
    private static partial Regex UnexpectedOption();

    [GeneratedRegex(@"^Expected an option value", RegexOptions.CultureInvariant)]
    private static partial Regex MissingValueAfterSeparator();

    [GeneratedRegex(@"^(?:Invalid (?:long )?option name|Short option does not have a valid name)", RegexOptions.CultureInvariant)]
    private static partial Regex InvalidOptionName();
}
