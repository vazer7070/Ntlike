using System.Globalization;
using System.Text;

namespace Ntlike.Core.Media;

/// <summary>
/// Règles de l'étiquette de volume de l'ISO. oscdimg (<c>-l</c>, sans espace) : 1 à 32 caractères parmi les lettres
/// ASCII, chiffres, « _ » et « - » ; sans étiquette, oscdimg écrit <c>DVD_ROM</c>. IMAPI2 (<c>VolumeName</c>) :
/// 15 caractères au plus, lettres ASCII, chiffres, « _ » et « . ».
/// </summary>
public static class IsoVolumeLabel
{
    /// <summary>Longueur maximale pour oscdimg.</summary>
    public const int MaxLength = 32;

    /// <summary>Longueur maximale pour IMAPI2 (<c>IFileSystemImage::put_VolumeName</c>).</summary>
    public const int ImapiMaxLength = 15;

    /// <summary>Étiquette utilisée lorsque rien d'exploitable n'est fourni.</summary>
    public const string Fallback = "NTLIKE";

    /// <summary>Vrai si l'étiquette respecte les règles d'oscdimg (1 à 32 caractères <c>[A-Za-z0-9_-]</c>).</summary>
    public static bool IsValid(string? label) =>
        !string.IsNullOrEmpty(label) && label.Length <= MaxLength && label.All(IsAllowed);

    /// <summary>
    /// Message (français) décrivant pourquoi l'étiquette n'est pas valide, ou null si elle l'est.
    /// </summary>
    public static string? Validate(string? label)
    {
        if (string.IsNullOrWhiteSpace(label))
        {
            return "l'étiquette est vide";
        }

        if (label.Length > MaxLength)
        {
            return $"l'étiquette dépasse {MaxLength} caractères ({label.Length})";
        }

        var invalid = label.Where(c => !IsAllowed(c)).Distinct().ToList();
        return invalid.Count == 0
            ? null
            : "caractères non autorisés : " + string.Join(" ", invalid.Select(Describe))
              + " (lettres sans accent, chiffres, « _ » et « - » uniquement)";
    }

    /// <summary>
    /// Étiquette valide pour oscdimg dérivée de <paramref name="label"/> : accents retirés, espaces et caractères non
    /// autorisés remplacés par « _ », longueur ramenée à 32 caractères ; <see cref="Fallback"/> si rien ne subsiste.
    /// Une étiquette déjà valide est retournée telle quelle.
    /// </summary>
    public static string Sanitize(string? label)
    {
        if (IsValid(label))
        {
            return label!;
        }

        var builder = new StringBuilder();
        foreach (var c in RemoveDiacritics(label ?? string.Empty).Trim())
        {
            builder.Append(IsAllowed(c) ? c : '_');
        }

        var result = CollapseUnderscores(builder.ToString()).Trim('_');
        if (result.Length > MaxLength)
        {
            result = result[..MaxLength].TrimEnd('_');
        }

        return result.Length == 0 ? Fallback : result;
    }

    /// <summary>
    /// Étiquette pour IMAPI2 dérivée d'une étiquette oscdimg : « - » devient « _ » et la longueur est limitée à 15 caractères.
    /// </summary>
    public static string ForImapi(string? label)
    {
        var result = Sanitize(label).Replace('-', '_');
        if (result.Length > ImapiMaxLength)
        {
            result = result[..ImapiMaxLength].TrimEnd('_');
        }

        return result.Length == 0 ? Fallback : result;
    }

    private static bool IsAllowed(char c) => char.IsAsciiLetterOrDigit(c) || c is '_' or '-';

    private static string Describe(char c) => c switch
    {
        ' ' => "espace",
        '\t' => "tabulation",
        _ when char.IsControl(c) => $"U+{(int)c:X4}",
        _ => $"« {c} »",
    };

    private static string RemoveDiacritics(string value)
    {
        var decomposed = value.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(c switch
                {
                    'œ' => "oe",
                    'Œ' => "OE",
                    'æ' => "ae",
                    'Æ' => "AE",
                    'ß' => "ss",
                    _ => c.ToString(),
                });
            }
        }

        return builder.ToString().Normalize(NormalizationForm.FormC);
    }

    private static string CollapseUnderscores(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var c in value)
        {
            if (c == '_' && builder.Length > 0 && builder[^1] == '_')
            {
                continue;
            }

            builder.Append(c);
        }

        return builder.ToString();
    }
}
