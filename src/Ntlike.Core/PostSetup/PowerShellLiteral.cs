using System.Globalization;
using System.Text;

namespace Ntlike.Core.PostSetup;

/// <summary>Littéraux PowerShell sûrs pour les scripts générés (aucune donnée utilisateur entre guillemets doubles).</summary>
internal static class PowerShellLiteral
{
    /// <summary>
    /// Première ligne des scripts exécutés par un Windows installé : Windows 8.1 et Windows Server 2012 R2 ont PowerShell 4.0. Les tests
    /// (<c>ScriptChecks</c>) y refusent ce qui est venu après.
    /// </summary>
    internal const string Requirement = "#Requires -Version 4.0";

    /// <summary>Première build de Windows qui a PowerShell 4.0.</summary>
    internal const int FirstBuild = 9600;

    /// <summary>
    /// Chaîne entre apostrophes. PowerShell traite aussi U+2018, U+2019, U+201A et U+201B comme des apostrophes :
    /// toutes sont doublées.
    /// </summary>
    public static string Quote(string? value) => value is null ? "$null" : "'" + Escape(value) + "'";

    public static string Escape(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var sb = new StringBuilder(value.Length + 8);
        foreach (var c in value)
        {
            if (c is '\0')
            {
                continue;
            }

            sb.Append(c);
            if (IsSingleQuote(c))
            {
                sb.Append(c);
            }
        }

        return sb.ToString();
    }

    public static string Bool(bool value) => value ? "$true" : "$false";

    public static string Int(int value) => value.ToString(CultureInfo.InvariantCulture);

    public static string IntArray(IEnumerable<int> values) =>
        "@(" + string.Join(", ", values.Select(v => v.ToString(CultureInfo.InvariantCulture))) + ")";

    public static string StringArray(IEnumerable<string> values) => "@(" + string.Join(", ", values.Select(Quote)) + ")";

    /// <summary>Texte d'une seule ligne, sans caractères de contrôle, pour un commentaire ou un libellé.</summary>
    public static string SingleLine(string? value, int maxLength = 200)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(value.Length);
        var previousSpace = false;
        foreach (var c in value)
        {
            var space = char.IsControl(c) || char.IsWhiteSpace(c) || c is '\u2028' or '\u2029';
            if (space)
            {
                if (!previousSpace && sb.Length > 0)
                {
                    sb.Append(' ');
                }

                previousSpace = true;
                continue;
            }

            sb.Append(c);
            previousSpace = false;
        }

        var text = sb.ToString().Trim();
        return text.Length <= maxLength ? text : text[..maxLength].TrimEnd() + "…";
    }

    /// <summary>
    /// Code PowerShell transmis comme texte : chaîne verbatim (<c>@'…'@</c>) si possible, sinon décodage base64 UTF-8
    /// (une ligne commençant par une apostrophe suivie de <c>@</c> fermerait la chaîne verbatim).
    /// </summary>
    public static string Code(string code)
    {
        ArgumentNullException.ThrowIfNull(code);
        var normalized = NormalizeNewLines(code).TrimEnd('\r', '\n');
        if (CanUseHereString(normalized))
        {
            return "@'\r\n" + normalized + "\r\n'@";
        }

        var base64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(normalized));
        return "([System.Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('" + base64 + "')))";
    }

    /// <summary>Fins de ligne CRLF uniquement.</summary>
    public static string NormalizeNewLines(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Replace("\n", "\r\n", StringComparison.Ordinal);
    }

    internal static bool CanUseHereString(string normalized)
    {
        if (normalized.Contains('\0'))
        {
            return false;
        }

        foreach (var line in normalized.Split("\r\n"))
        {
            var trimmed = line.TrimStart(' ', '\t');
            if (trimmed.Length >= 2 && IsSingleQuote(trimmed[0]) && trimmed[1] == '@')
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsSingleQuote(char c) => c is '\'' or '\u2018' or '\u2019' or '\u201A' or '\u201B';
}
