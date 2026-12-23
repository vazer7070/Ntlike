namespace Ntlike.Core.Linux.Deployment.Network;

/// <summary>
/// Liste, gardée dans le dossier servi, des fichiers que NTLike y a écrits : la préparation suivante retire ceux de l'image précédente et ne
/// touche à aucun autre fichier. Elle ne contient que des noms.
/// </summary>
internal sealed class LinuxNetworkFolderList(string root)
{
    public const string FileName = ".ntlike-files";

    /// <summary>Suffixe d'un fichier en cours d'écriture.</summary>
    public const string Temporary = ".ntlike-new";

    private readonly string _list = Path.Combine(root, FileName);

    private IReadOnlyList<string> _previous = [];

    /// <summary>Avant l'écriture : les fichiers à venir s'ajoutent aux précédents, qu'une préparation interrompue ne perd pas.</summary>
    /// <param name="paths">Chemins sous le dossier, séparés par <c>/</c>.</param>
    public void Begin(IReadOnlyCollection<string> paths)
    {
        _previous = File.Exists(_list) ? File.ReadAllLines(_list) : [];
        Directory.CreateDirectory(root);
        File.WriteAllLines(_list, _previous.Concat(paths).Distinct(StringComparer.Ordinal));
    }

    /// <summary>Après l'écriture : retire les fichiers précédents qui n'en font plus partie.</summary>
    /// <returns>Nombre de fichiers retirés.</returns>
    public int End(IReadOnlyCollection<string> paths)
    {
        // Un partage ne distingue pas toujours la casse : « EFI/boot » et « EFI/BOOT » y sont le même dossier.
        var wanted = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var removed = 0;
        foreach (var path in _previous.Where(p => !wanted.Contains(p)))
        {
            if (Locate(path) is not { } file)
            {
                continue;
            }

            File.Delete(file + Temporary);
            if (File.Exists(file) || new FileInfo(file).LinkTarget is not null)
            {
                Delete(file);
                removed++;
            }

            for (var folder = Path.GetDirectoryName(file)!; folder.Length > root.Length && Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any(); folder = Path.GetDirectoryName(folder)!)
            {
                Directory.Delete(folder);
            }
        }

        File.WriteAllLines(_list, paths);
        return removed;
    }

    /// <summary>Supprime un fichier, ou un lien sans toucher à ce qu'il désigne.</summary>
    private static void Delete(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path);
        }
        else
        {
            File.Delete(path);
        }
    }

    /// <summary>Chemin sur l'ordinateur ; null s'il sort du dossier, ou passe par un lien.</summary>
    private string? Locate(string path)
    {
        var parts = path.Split('/');
        if (parts.Any(p => p.Trim() is "" or "." or ".." || p.AsSpan().ContainsAny('\\', ':', '\0')))
        {
            return null;
        }

        var current = root;
        foreach (var part in parts[..^1])
        {
            current = Path.Combine(current, part);
            if (new DirectoryInfo(current) is not { Exists: true, LinkTarget: null })
            {
                return null;
            }
        }

        return Path.Combine(current, parts[^1]);
    }
}
