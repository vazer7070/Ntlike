using System.Globalization;
using System.Text;

namespace Ntlike.Core.Media.Usb;

/// <summary>Étiquette de volume d'une clé : 11 caractères au plus sur FAT32.</summary>
public static class UsbVolumeLabel
{
    public const int MaxLength = 11;

    /// <summary>Étiquette par défaut.</summary>
    public const string Fallback = "WINDOWS";

    /// <summary>Étiquette d'une clé dont la création n'est pas allée au bout.</summary>
    public const string Unfinished = "INACHEVEE";

    private const string Forbidden = "*?/\\|.,;:+=[]<>\"";

    /// <summary>Ce qui ne va pas dans l'étiquette (message court), ou null si FAT32 l'accepte.</summary>
    public static string? Validate(string? label)
    {
        if (string.IsNullOrWhiteSpace(label))
        {
            return "Étiquette vide.";
        }

        if (label.Trim().Length > MaxLength)
        {
            return $"Étiquette de {label.Trim().Length} caractères : {MaxLength} au plus.";
        }

        var invalid = label.Trim().Where(c => char.IsControl(c) || Forbidden.Contains(c)).Distinct().ToList();
        return invalid.Count == 0 ? null : "Caractères refusés dans l'étiquette : " + string.Join(' ', invalid.Select(c => char.IsControl(c) ? $"U+{(int)c:X4}" : c.ToString()));
    }

    /// <summary>Étiquette valide tirée d'un nom quelconque (étiquette d'un ISO, nom d'un dossier).</summary>
    public static string Suggest(string? name)
    {
        var text = new string((name ?? string.Empty).Where(c => !char.IsControl(c)).Select(c => Forbidden.Contains(c) ? '_' : c).ToArray()).Trim(' ', '_');
        text = text.Length > MaxLength ? text[..MaxLength].Trim(' ', '_') : text;
        return text.Length == 0 ? Fallback : text;
    }

    /// <summary>La même étiquette sans accent, pour les Windows dont la page de codes n'a pas ces lettres.</summary>
    internal static string ToAscii(string label)
    {
        var builder = new StringBuilder();
        foreach (var c in label.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(char.IsAscii(c) ? c : '_');
            }
        }

        return builder.ToString();
    }
}
