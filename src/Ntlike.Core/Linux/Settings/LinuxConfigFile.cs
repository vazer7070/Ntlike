using System.Text.RegularExpressions;

namespace Ntlike.Core.Linux.Settings;

/// <summary>Lecture d'un fichier de configuration, avec les mêmes règles que <c>ntl_value</c>.</summary>
public static partial class LinuxConfigFile
{
    [GeneratedRegex(@"^\[(.*)\]\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex Header();

    [GeneratedRegex(@"^(Match|Host)\s", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex SshHeader();

    /// <summary>Valeur en vigueur d'une clé, sans les guillemets qui l'entourent ; null si elle n'est pas donnée.</summary>
    /// <param name="text">Contenu du fichier.</param>
    /// <param name="section">Section ; null ou vide = hors section.</param>
    /// <param name="key">Clé.</param>
    /// <param name="ssh">Fichier de ssh : la première valeur compte, « Match » et « Host » ouvrent une section, la casse est indifférente.</param>
    public static string? Value(string? text, string? section, string key, bool ssh = false)
    {
        ArgumentNullException.ThrowIfNull(key);
        string? found = null;
        var here = string.IsNullOrEmpty(section);
        var free = here;
        foreach (var raw in (text ?? string.Empty).Split('\n'))
        {
            var line = raw.Trim();
            var header = ssh ? (SshHeader().IsMatch(line) ? line : null) : Header().Match(line) is { Success: true } match ? match.Groups[1].Value : null;
            if (header is not null)
            {
                here = !free && header == section;
            }
            else if (here && line.Length > 0 && line[0] is not ('#' or ';') && Of(line, key, ssh) is { } value)
            {
                found = value;
                if (ssh)
                {
                    break;
                }
            }
        }

        return found;
    }

    /// <summary>Le chemin désigne un fichier de configuration de ssh.</summary>
    public static bool IsSsh(string path) => path.StartsWith("/etc/ssh/ssh", StringComparison.Ordinal) && path.Contains("_config", StringComparison.Ordinal);

    private static string? Of(string line, string key, bool ignoreCase)
    {
        if (!line.StartsWith(key, ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
        {
            return null;
        }

        var rest = line[key.Length..];
        if (rest.Length > 0 && !char.IsWhiteSpace(rest[0]) && rest[0] is not ('=' or ':'))
        {
            return null;
        }

        rest = rest.TrimStart();
        if (rest.Length > 0 && rest[0] is '=' or ':')
        {
            rest = rest[1..].TrimStart();
        }

        // Clé d'apt : « Clé "valeur"; ».
        rest = rest.EndsWith("\";", StringComparison.Ordinal) ? rest[..^1] : rest;
        return rest.Length >= 2 && rest[0] is '"' or '\'' && rest[^1] == rest[0] ? rest[1..^1] : rest;
    }
}
