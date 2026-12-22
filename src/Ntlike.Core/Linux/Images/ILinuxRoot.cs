using System.Text;

namespace Ntlike.Core.Linux.Images;

/// <summary>Nature d'un élément d'un système Linux.</summary>
public enum LinuxEntryType
{
    File,

    Directory,

    /// <summary>Lien symbolique.</summary>
    Link,

    /// <summary>Périphérique, tube ou prise.</summary>
    Other,
}

/// <summary>Élément d'un dossier.</summary>
/// <param name="Name">Nom, sans son dossier.</param>
/// <param name="Type">Nature.</param>
/// <param name="Size">Taille en octets ; 0 pour un dossier.</param>
public sealed record LinuxEntry(string Name, LinuxEntryType Type, long Size)
{
    /// <summary>Droits, en octal (<c>0755</c> = 493).</summary>
    public int Mode { get; init; }

    public int Owner { get; init; }

    public int Group { get; init; }

    public DateTimeOffset Modified { get; init; }

    /// <summary>Destination d'un lien.</summary>
    public string? LinkTarget { get; init; }
}

/// <summary>
/// Système racine d'une image, lu sans le modifier. Les couches sont fusionnées : l'appelant ne voit qu'un système. Les chemins sont
/// absolus, avec « / », et respectent la casse.
/// </summary>
/// <remarks>Peut servir à plusieurs lectures à la fois.</remarks>
public interface ILinuxRoot : IDisposable
{
    /// <summary>Élément à ce chemin, ou null. Les liens des dossiers sont suivis ; le dernier élément, seulement avec <paramref name="follow"/>.</summary>
    LinuxEntry? Find(string path, bool follow = true);

    /// <summary>Éléments d'un dossier, triés par nom ; vide si le dossier n'existe pas.</summary>
    IReadOnlyList<LinuxEntry> List(string directory);

    /// <summary>Contenu d'un fichier ; les liens sont suivis.</summary>
    /// <exception cref="FileNotFoundException">Aucun fichier à ce chemin.</exception>
    Stream OpenRead(string path);
}

/// <summary>Lectures courantes d'un système racine.</summary>
public static class LinuxRootExtensions
{
    /// <summary>Texte UTF-8 d'un fichier, ou null s'il n'existe pas.</summary>
    public static string? ReadText(this ILinuxRoot root, string path)
    {
        ArgumentNullException.ThrowIfNull(root);
        if (root.Find(path) is not { Type: LinuxEntryType.File })
        {
            return null;
        }

        using var reader = new StreamReader(root.OpenRead(path), Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>Éléments d'un dossier et de ses sous-dossiers, avec leur chemin ; les liens ne sont pas suivis.</summary>
    public static IEnumerable<(string Path, LinuxEntry Entry)> Walk(this ILinuxRoot root, string directory)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(directory);
        var pending = new Stack<string>([directory.TrimEnd('/')]);
        while (pending.TryPop(out var current))
        {
            foreach (var entry in root.List(current.Length == 0 ? "/" : current))
            {
                var path = current + "/" + entry.Name;
                yield return (path, entry);
                if (entry.Type == LinuxEntryType.Directory)
                {
                    pending.Push(path);
                }
            }
        }
    }
}

/// <summary>Ouvre le système racine d'une cible pour le lire (paquets, unités, fichiers), sans monter l'image ni exiger de droits.</summary>
public interface ILinuxRootReader
{
    /// <param name="imagePath">Fichier de l'image.</param>
    /// <param name="image">Image reconnue dans ce fichier.</param>
    /// <param name="target">Système à lire.</param>
    /// <param name="cancellationToken">Annulation.</param>
    /// <returns>Le système, à libérer par l'appelant ; null si cette image ne se lit pas ainsi.</returns>
    Task<ILinuxRoot?> OpenAsync(string imagePath, LinuxImageInfo image, LinuxTarget target, CancellationToken cancellationToken = default);
}
