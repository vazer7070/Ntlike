using Ntlike.Core.Execution;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Utilities;

namespace Ntlike.App.Services.Linux;

/// <summary>Copie des éléments d'une image Linux vers un dossier de cet ordinateur.</summary>
public sealed class LinuxFileExtractor
{
    private static readonly char[] Forbidden = [.. Path.GetInvalidFileNameChars().Union(['<', '>', ':', '"', '|', '?', '*', '\\'])];

    /// <summary>Copie des éléments sous leur nom, avec leur contenu. Un lien devient le fichier qu'il désigne ; un lien vers un dossier, ou rompu, est passé.</summary>
    /// <param name="progress">Fichiers copiés.</param>
    /// <returns>Fichiers copiés, et chemins passés.</returns>
    public (int Copied, IReadOnlyList<string> Skipped) Extract(ILinuxRoot root, IReadOnlyList<string> paths, string destination, IProgress<int>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(paths);
        var copied = 0;
        var skipped = new List<string>();
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            Copy(path, destination);
        }

        return (copied, skipped);

        void Copy(string path, string folder)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entry = root.Find(path, follow: false);
            var target = AllocateTarget(path, folder, targets);
            if (entry?.Type == LinuxEntryType.Link)
            {
                // La taille à vérifier est celle du fichier désigné. Ne jamais descendre dans un dossier lié.
                entry = root.Find(path) is { Type: LinuxEntryType.File } file ? file : null;
            }

            switch (entry?.Type)
            {
                case LinuxEntryType.Directory:
                    Directory.CreateDirectory(target);
                    foreach (var child in root.List(path))
                    {
                        Copy(path.TrimEnd('/') + "/" + child.Name, target);
                    }

                    break;
                case LinuxEntryType.File:
                    Directory.CreateDirectory(folder);
                    CopyFile(root, path, target, entry.Size, cancellationToken);
                    copied++;
                    progress?.Report(copied);
                    break;
                default:
                    skipped.Add(path);
                    break;
            }
        }
    }

    /// <summary>Éléments déjà présents dans le dossier de destination.</summary>
    public IReadOnlyList<string> FindExisting(IEnumerable<string> paths, string destination)
    {
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return paths.Select(path => AllocateTarget(path, destination, targets)).Where(Path.Exists).Select(path => Path.GetFileName(path)).ToList();
    }

    // Utiliser les mêmes suffixes pour la confirmation et la copie, même si deux noms ne diffèrent que par la casse.
    private static string AllocateTarget(string path, string folder, HashSet<string> targets)
    {
        var name = SafeName(path);
        var target = Path.Combine(folder, name);
        for (var n = 2; !targets.Add(target); n++)
        {
            target = Path.Combine(folder, $"{name}~{n}");
        }

        return target;
    }

    private static void CopyFile(ILinuxRoot root, string path, string target, long size, CancellationToken cancellationToken)
    {
        // Le fichier précédent reste accessible jusqu'à la fermeture des deux flux et au dernier contrôle d'annulation.
        var temporary = Path.Combine(Path.GetDirectoryName(target)!, Path.GetRandomFileName());
        var created = false;
        try
        {
            using (var source = root.OpenRead(path))
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                var buffer = new byte[128 * 1024];
                for (int read; (read = source.Read(buffer)) > 0;)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (read > size - output.Position)
                    {
                        throw new IOException($"Taille dépassée lors de l'extraction de {path}.");
                    }

                    output.Write(buffer, 0, read);
                }

                if (output.Position != size)
                {
                    throw new EndOfStreamException($"Fichier incomplet dans l'image : {path}.");
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            FileTree.Replace(temporary, target);
            created = false;
        }
        finally
        {
            if (created)
            {
                try
                {
                    File.Delete(temporary);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Garder l'erreur de lecture ou l'annulation si le temporaire est encore occupé.
                }
            }
        }
    }

    /// <summary>Nom accepté par Windows : Linux permet « : », « ? » et « aux » dans un nom.</summary>
    private static string SafeName(string path)
    {
        var name = path[(path.LastIndexOf('/') + 1)..];
        name = string.Concat(name.Select(c => Forbidden.Contains(c) || char.IsControl(c) ? '_' : c)).TrimEnd('.', ' ');
        return name.Length == 0 ? "racine" : SafeFileName.IsReserved(name) ? "_" + name : name;
    }
}
