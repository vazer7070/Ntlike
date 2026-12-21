using System.Globalization;
using System.Text;

namespace Ntlike.Core.PostSetup;

/// <summary>Noms sûrs et déterministes pour les dossiers et fichiers de la charge utile.</summary>
internal static class PostSetupNames
{
    private static readonly HashSet<string> ReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>
    /// Identifiant ASCII en minuscules (accents retirés, autres caractères remplacés par <c>-</c>), au plus
    /// <paramref name="maxLength"/> caractères ; <paramref name="fallback"/> s'il est vide.
    /// </summary>
    public static string Slug(string? value, string fallback, int maxLength = 40)
    {
        var sb = new StringBuilder();
        var pendingDash = false;
        foreach (var c in (value ?? string.Empty).Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            var replacement = c switch
            {
                'œ' or 'Œ' => "oe",
                'æ' or 'Æ' => "ae",
                'ß' => "ss",
                'ø' or 'Ø' => "o",
                'đ' or 'Đ' => "d",
                'ł' or 'Ł' => "l",
                _ => null,
            };
            if (c == '+')
            {
                // « Notepad++ » → « notepad-plus-plus ».
                if (sb.Length > 0)
                {
                    sb.Append('-');
                }

                sb.Append("plus");
                pendingDash = true;
                continue;
            }

            if (replacement is null && char.IsAsciiLetterOrDigit(c))
            {
                replacement = char.ToLowerInvariant(c).ToString();
            }

            if (replacement is null)
            {
                pendingDash = sb.Length > 0;
                continue;
            }

            if (pendingDash)
            {
                sb.Append('-');
                pendingDash = false;
            }

            sb.Append(replacement.ToLowerInvariant());
        }

        var slug = sb.ToString();
        if (slug.Length > maxLength)
        {
            slug = slug[..maxLength].TrimEnd('-');
        }

        return slug.Length == 0 ? fallback : slug;
    }

    /// <summary>Clé d'un élément : numéro d'ordre sur deux chiffres (au moins) suivi du nom simplifié.</summary>
    public static string Key(int number, string? name, string fallback) =>
        number.ToString("D2", CultureInfo.InvariantCulture) + "-" + Slug(name, fallback);

    /// <summary>
    /// Nom de fichier Windows sûr (caractères <c>A-Z a-z 0-9 . _ -</c>, sans nom de périphérique réservé), extension
    /// conservée, au plus 80 caractères ; <paramref name="fallback"/> s'il est vide.
    /// </summary>
    public static string SafeFileName(string? value, string fallback)
    {
        var sb = new StringBuilder();
        foreach (var c in (value ?? string.Empty).Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            sb.Append(char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' ? c : '_');
        }

        var name = sb.ToString().Trim('.', ' ', '_');
        if (name.Length == 0)
        {
            return fallback;
        }

        if (name.Length > 80)
        {
            var dot = name.LastIndexOf('.');
            var extension = dot > 0 && name.Length - dot <= 12 ? name[dot..] : string.Empty;
            name = name[..(80 - extension.Length)].TrimEnd('.', '_') + extension;
        }

        var stem = name.Split('.')[0];
        return ReservedDeviceNames.Contains(stem) ? "_" + name : name;
    }
}
