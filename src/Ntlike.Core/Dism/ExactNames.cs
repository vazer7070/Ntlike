using Ntlike.Core.Imaging;

namespace Ntlike.Core.Dism;

/// <summary>
/// Noms tels qu'ils sont écrits dans l'image ou sur le disque. DISM les affiche dans la page de codes de la console : « d’évaluation » y devient
/// « d'évaluation », et un nom russe une suite de points d'interrogation sur un Windows français.
/// </summary>
internal static class ExactNames
{
    private static readonly char[] Separators = ['\\', '/'];

    /// <summary>Rend aux noms leurs caractères perdus ; rien ne change si l'image ne se lit pas directement.</summary>
    /// <param name="images">Éditions lues par DISM, modifiées.</param>
    /// <param name="imageFile">Fichier que DISM a lu.</param>
    public static IReadOnlyList<WimImageInfo> Restore(IReadOnlyList<WimImageInfo> images, string imageFile)
    {
        if (WimEditions.Read(imageFile) is not { } written)
        {
            return images;
        }

        foreach (var image in images)
        {
            if (written.FirstOrDefault(w => w.Index == image.Index) is not { } exact)
            {
                continue;
            }

            if (IsShownAs(exact.Name, image.Name))
            {
                (image.Name, image.ImageName) = (exact.Name, exact.ImageName);
            }

            if (exact.Description is { } description && IsShownAs(description, image.Description))
            {
                image.Description = description;
            }
        }

        return images;
    }

    /// <summary>Fichier ou dossier que DISM a écrit ainsi ; le texte reçu si le disque n'a rien de tel, ou plusieurs noms possibles.</summary>
    public static string RestorePath(string shown)
    {
        if (Path.Exists(shown) || Path.GetPathRoot(shown) is not { Length: > 0 } root)
        {
            return shown;
        }

        try
        {
            var path = root;
            foreach (var part in shown[root.Length..].Split(Separators, StringSplitOptions.RemoveEmptyEntries))
            {
                var next = Path.Combine(path, part);
                if (!Path.Exists(next))
                {
                    if (Directory.EnumerateFileSystemEntries(path).Where(e => IsShownAs(Path.GetFileName(e), part)).Take(2).ToArray() is not [var only])
                    {
                        return shown;
                    }

                    next = only;
                }

                path = next;
            }

            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return shown;
        }
    }

    /// <summary>Même texte, aux caractères près que la page de codes n'a pas : elle en met un autre à la place de chacun.</summary>
    internal static bool IsShownAs(string written, string? shown)
    {
        var exact = written.AsSpan().Trim();
        var seen = shown.AsSpan().Trim();
        if (exact.Length != seen.Length)
        {
            return false;
        }

        for (var i = 0; i < exact.Length; i++)
        {
            if (char.ToUpperInvariant(exact[i]) != char.ToUpperInvariant(seen[i]) && exact[i] < 0x80)
            {
                return false;
            }
        }

        return true;
    }
}
