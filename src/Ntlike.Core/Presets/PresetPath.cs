using System.Globalization;
using System.Text;

namespace Ntlike.Core.Presets;

/// <summary>Position d'un élément dans le texte JSON source (ligne et colonne en base 1, colonne en caractères).</summary>
internal readonly record struct PresetTextLocation(int Line, int Column, long BytePositionInLine)
{
    public override string ToString() => $"ligne {Line.ToString(CultureInfo.InvariantCulture)}, colonne {Column.ToString(CultureInfo.InvariantCulture)}";
}

/// <summary>
/// Chemins de propriétés d'un preset. Format « pointé » des problèmes de validation (ex. <c>unattend.localAccounts[0].name</c>,
/// chaîne vide pour la racine) et format du sérialiseur (ex. <c>$.unattend.localAccounts[0].name</c>).
/// </summary>
internal static class PresetPath
{
    public static string Property(string parent, string name) =>
        parent.Length == 0 ? name : parent + "." + name;

    public static string Index(string parent, int index) =>
        parent + "[" + index.ToString(CultureInfo.InvariantCulture) + "]";

    /// <summary>Chemin pointé → chemin du sérialiseur (<c>$</c> pour la racine, null si inconnu).</summary>
    public static string? ToSerializerPath(string? path) => path switch
    {
        null => null,
        "" => "$",
        _ when path.StartsWith('[') => "$" + path,
        _ => "$." + path,
    };

    /// <summary>
    /// Chemin du sérialiseur (<c>$.a.b[0]</c>, <c>$['nom spécial']</c>) → chemin pointé. Retourne null si le chemin est absent.
    /// </summary>
    public static string? FromSerializerPath(string? path)
    {
        if (path is null)
        {
            return null;
        }

        var p = path.StartsWith('$') ? path[1..] : path;
        var sb = new StringBuilder(p.Length);
        var i = 0;
        while (i < p.Length)
        {
            if (p[i] == '.')
            {
                if (sb.Length > 0)
                {
                    sb.Append('.');
                }

                i++;
            }
            else if (p[i] == '[' && i + 1 < p.Length && p[i + 1] == '\'')
            {
                var end = p.IndexOf("']", i + 2, StringComparison.Ordinal);
                if (end < 0)
                {
                    sb.Append(p, i, p.Length - i);
                    break;
                }

                if (sb.Length > 0)
                {
                    sb.Append('.');
                }

                sb.Append(p, i + 2, end - i - 2);
                i = end + 2;
            }
            else
            {
                sb.Append(p[i]);
                i++;
            }
        }

        return sb.ToString();
    }

    /// <summary>Chemin parent (sans le dernier segment), null pour la racine.</summary>
    public static string? Parent(string path)
    {
        if (path.Length == 0)
        {
            return null;
        }

        if (path.EndsWith(']'))
        {
            var open = path.LastIndexOf('[');
            return open >= 0 ? path[..open] : string.Empty;
        }

        var dot = path.LastIndexOf('.');
        return dot >= 0 ? path[..dot] : string.Empty;
    }

    /// <summary>Texte « (ligne x, colonne y) » à ajouter à un message, ou chaîne vide.</summary>
    public static string Describe(PresetTextLocation? location) =>
        location is { } l ? " (" + l + ")" : string.Empty;
}
