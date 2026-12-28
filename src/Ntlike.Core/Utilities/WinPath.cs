namespace Ntlike.Core.Utilities;

/// <summary>
/// Manipulation de chemins Windows (séparateur <c>\</c>) indépendante de l'OS hôte.
/// Le moteur de planification produit toujours des chemins Windows, même lorsqu'il s'exécute sous Linux
/// (tests, génération de scripts) : n'utilisez jamais <see cref="System.IO.Path"/> pour un chemin de l'image cible.
/// </summary>
public static class WinPath
{
    public const char Separator = '\\';

    /// <summary>Chemin d'un lecteur ou d'un partage : Windows n'y distingue pas les majuscules, un dossier de Linux si.</summary>
    internal static bool HasDriveOrShare(string path) => IsUnc(path) || (path.Length >= 2 && char.IsAsciiLetter(path[0]) && path[1] == ':');

    /// <summary>Remplace les <c>/</c> par des <c>\</c> et réduit les séparateurs dupliqués (hors préfixe UNC).</summary>
    public static string Normalize(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var p = path.Replace('/', Separator);
        var isUnc = p.StartsWith(@"\\", StringComparison.Ordinal);
        var body = isUnc ? p[2..] : p;
        var sb = new System.Text.StringBuilder(body.Length);
        var previousWasSeparator = false;
        foreach (var c in body)
        {
            if (c == Separator)
            {
                if (previousWasSeparator)
                {
                    continue;
                }

                previousWasSeparator = true;
            }
            else
            {
                previousWasSeparator = false;
            }

            sb.Append(c);
        }

        return (isUnc ? @"\\" : string.Empty) + sb;
    }

    /// <summary>
    /// Réduit les segments « . » et « .. » pour comparer des chemins Windows, même sur un hôte Linux.
    /// La racine d'un lecteur et les deux premiers éléments d'un partage UNC ne peuvent pas être remontés.
    /// Sur un lecteur ou un partage, les points et espaces finaux tombent comme sous Windows, sauf derrière <c>\\?\</c>.
    /// </summary>
    internal static string ComparisonPath(string path)
    {
        var normalized = Normalize(path);
        // Seuls les préfixes de lecteurs et de partages sont des alias. Garder les chemins de volume par GUID.
        var literal = normalized.StartsWith(@"\\?\", StringComparison.Ordinal);
        var device = literal || normalized.StartsWith(@"\\.\", StringComparison.Ordinal);
        if (device && normalized[4..].StartsWith(@"UNC\", StringComparison.OrdinalIgnoreCase))
        {
            normalized = @"\\" + normalized[8..];
        }
        else if (device && normalized.Length >= 7 &&
            char.IsAsciiLetter(normalized[4]) && normalized[5] == ':' && normalized[6] == Separator)
        {
            normalized = normalized[4..];
        }

        var unc = IsUnc(normalized);
        var rootLength = unc ? 2 : normalized.StartsWith(Separator) ? 1
            : normalized.Length >= 3 && normalized[1] == ':' && normalized[2] == Separator ? 3 : 0;
        if (rootLength == 0)
        {
            return normalized;
        }

        var parts = new List<string>();
        var fixedParts = unc ? 2 : 0;
        var segments = normalized[rootLength..].Split(Separator, StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < segments.Length; i++)
        {
            var part = segments[i];
            if (part == "..")
            {
                if (parts.Count > fixedParts)
                {
                    parts.RemoveAt(parts.Count - 1);
                }

                continue;
            }

            // Windows retire tous les points et espaces finaux du dernier élément, un seul point final des autres.
            if (part != "." && !literal && rootLength > 1 && parts.Count >= fixedParts)
            {
                part = i == segments.Length - 1 && !normalized.EndsWith(Separator) ? part.TrimEnd('.', ' ')
                    : part.EndsWith('.') && !part.EndsWith("..", StringComparison.Ordinal) ? part[..^1]
                    : part;
            }

            if (part.Length > 0 && part != ".")
            {
                parts.Add(part);
            }
        }

        return normalized[..rootLength] + string.Join(Separator, parts);
    }

    /// <summary>Indique si le chemin est absolu (<c>C:\...</c>, <c>\\serveur\partage</c> ou <c>\...</c>).</summary>
    public static bool IsRooted(string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return false;
        }

        var p = path.Replace('/', Separator);
        if (p.StartsWith(Separator))
        {
            return true;
        }

        return p.Length >= 2 && char.IsAsciiLetter(p[0]) && p[1] == ':';
    }

    /// <summary>Indique si le chemin est un chemin UNC (<c>\\serveur\partage</c>).</summary>
    public static bool IsUnc(string path) =>
        !string.IsNullOrEmpty(path) && path.Replace('/', Separator).StartsWith(@"\\", StringComparison.Ordinal);

    /// <summary>
    /// Combine des segments avec <c>\</c>. Un segment absolu (lettre de lecteur ou UNC) réinitialise la combinaison,
    /// comme <see cref="System.IO.Path.Combine(string[])"/>. Les segments vides sont ignorés.
    /// </summary>
    public static string Combine(params string[] parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        var result = string.Empty;
        foreach (var raw in parts)
        {
            if (string.IsNullOrEmpty(raw))
            {
                continue;
            }

            var part = raw.Replace('/', Separator);
            if (result.Length == 0 || (IsRooted(part) && !part.StartsWith(Separator)) || IsUnc(part))
            {
                result = part;
                continue;
            }

            result = result.TrimEnd(Separator) + Separator + part.TrimStart(Separator);
        }

        return result;
    }

    /// <summary>Combine une racine d'image montée et un chemin relatif à cette racine (le <c>\</c> initial est ignoré).</summary>
    public static string InImage(string imageRoot, string relativePath) =>
        Combine(imageRoot, relativePath.Replace('/', Separator).TrimStart(Separator));

    /// <summary>Nom de fichier (dernier segment).</summary>
    public static string GetFileName(string path)
    {
        var p = path.Replace('/', Separator).TrimEnd(Separator);
        var i = p.LastIndexOf(Separator);
        var name = i >= 0 ? p[(i + 1)..] : p;
        return name.Length == 2 && name[1] == ':' ? string.Empty : name;
    }

    /// <summary>Nom de fichier sans extension.</summary>
    public static string GetFileNameWithoutExtension(string path)
    {
        var name = GetFileName(path);
        var dot = name.LastIndexOf('.');
        return dot > 0 ? name[..dot] : name;
    }

    /// <summary>Extension avec le point (ex. <c>.wim</c>) ou chaîne vide.</summary>
    public static string GetExtension(string path)
    {
        var name = GetFileName(path);
        var dot = name.LastIndexOf('.');
        return dot >= 0 && dot < name.Length - 1 ? name[dot..] : string.Empty;
    }

    /// <summary>Change (ou supprime si <paramref name="extension"/> est null) l'extension.</summary>
    public static string ChangeExtension(string path, string? extension)
    {
        var p = path.Replace('/', Separator);
        var name = GetFileName(p);
        var dir = p[..^name.Length];
        var dot = name.LastIndexOf('.');
        var stem = dot > 0 ? name[..dot] : name;
        if (string.IsNullOrEmpty(extension))
        {
            return dir + stem;
        }

        return dir + stem + (extension.StartsWith('.') ? extension : "." + extension);
    }

    /// <summary>Dossier parent, ou null pour une racine.</summary>
    public static string? GetDirectoryName(string path)
    {
        var p = path.Replace('/', Separator).TrimEnd(Separator);
        var i = p.LastIndexOf(Separator);
        if (i < 0)
        {
            return null;
        }

        if (i == 2 && p.Length > 1 && p[1] == ':')
        {
            return p[..3];
        }

        if (p.StartsWith(@"\\", StringComparison.Ordinal))
        {
            // \\serveur\partage est une racine.
            var rest = p[2..];
            var segments = rest.Split(Separator, StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length <= 2)
            {
                return null;
            }
        }

        return i == 0 ? p[..1] : p[..i];
    }

    /// <summary>Supprime le séparateur final, sauf pour une racine de lecteur (<c>C:\</c>).</summary>
    public static string TrimTrailingSeparator(string path)
    {
        var p = path.Replace('/', Separator);
        if (p.Length == 3 && p[1] == ':' && p[2] == Separator)
        {
            return p;
        }

        return p.Length > 1 ? p.TrimEnd(Separator) : p;
    }

    /// <summary>Préfixe des fichiers d'un dossier, avec un seul séparateur final, même à la racine d'un lecteur.</summary>
    public static string DirectoryPrefix(string directory)
    {
        var path = TrimTrailingSeparator(Normalize(directory));
        return path.EndsWith(Separator) ? path : path + Separator;
    }

    /// <summary>Compare deux chemins Windows sans tenir compte de la casse ni des séparateurs finaux.</summary>
    public static bool EqualsPath(string? a, string? b)
    {
        if (a is null || b is null)
        {
            return a is null && b is null;
        }

        return string.Equals(
            TrimTrailingSeparator(Normalize(a)),
            TrimTrailingSeparator(Normalize(b)),
            StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Indique si <paramref name="path"/> est situé sous <paramref name="root"/> (ou égal).</summary>
    public static bool IsUnder(string path, string root)
    {
        var p = TrimTrailingSeparator(Normalize(path));
        var r = TrimTrailingSeparator(Normalize(root));
        if (string.Equals(p, r, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var prefix = r.EndsWith(Separator) ? r : r + Separator;
        return p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }
}
