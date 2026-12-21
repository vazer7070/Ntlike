using System.Text.Json;

namespace Ntlike.Core.Presets;

/// <summary>
/// Preset illisible : JSON mal formé, valeur incompatible avec le type attendu, propriété en double, version de schéma
/// non prise en charge… Le message, en français, indique la propriété concernée et, lorsqu'ils sont connus, la ligne et
/// la colonne dans le texte source.
/// </summary>
/// <remarks>
/// Dérive de <see cref="JsonException"/> pour rester compatible avec le code qui intercepte déjà les erreurs JSON :
/// <see cref="JsonException.Path"/> (format <c>$.unattend.computerName</c>), <see cref="JsonException.LineNumber"/> et
/// <see cref="JsonException.BytePositionInLine"/> (base 0) sont renseignés lorsqu'ils sont connus. Préférer
/// <see cref="Line"/> et <see cref="Column"/> (base 1) pour l'affichage.
/// </remarks>
public sealed class PresetFormatException : JsonException
{
    /// <summary>Crée une erreur de format sans position connue.</summary>
    /// <param name="code">Code stable (<c>NTL-PRESET-xxx</c>, voir <see cref="PresetIssueCodes.Format"/>).</param>
    /// <param name="message">Message complet en français.</param>
    /// <param name="innerException">Exception d'origine (détail technique), facultative.</param>
    public PresetFormatException(string code, string message, Exception? innerException = null)
        : this(code, message, propertyPath: null, location: null, innerException)
    {
    }

    internal PresetFormatException(string code, string message, string? propertyPath, PresetTextLocation? location, Exception? innerException = null)
        : base(message, PresetPath.ToSerializerPath(propertyPath), location?.Line - 1, location?.BytePositionInLine, innerException)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        Code = code;
        PropertyPath = propertyPath;
        Line = location?.Line;
        Column = location?.Column;
    }

    /// <summary>Code stable du problème (ex. <c>NTL-PRESET-005</c>).</summary>
    public string Code { get; }

    /// <summary>Chemin de la propriété au format des problèmes de validation (ex. <c>unattend.localAccounts[0].name</c>) ; null pour la racine ou si inconnu.</summary>
    public string? PropertyPath { get; }

    /// <summary>Ligne (base 1) dans le texte source, si connue.</summary>
    public int? Line { get; }

    /// <summary>Colonne (base 1, en caractères) dans le texte source, si connue.</summary>
    public int? Column { get; }

    /// <summary>Nom de la source (chemin du fichier) si elle a été indiquée au chargement.</summary>
    public string? SourceName { get; init; }
}
