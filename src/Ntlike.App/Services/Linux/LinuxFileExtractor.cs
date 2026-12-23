using Ntlike.Core.Linux.Images;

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
            var target = Path.Combine(folder, SafeName(path));

            // Windows ne distingue pas « Makefile » de « makefile » : le second garde son contenu sous un autre nom.
            for (var n = 2; !targets.Add(target); n++)
            {
                target = Path.Combine(folder, $"{SafeName(path)}~{n}");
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
                case LinuxEntryType.Link when root.Find(path) is { Type: LinuxEntryType.File }:
                    Directory.CreateDirectory(folder);
                    using (var source = root.OpenRead(path))
                    using (var output = File.Create(target))
                    {
                        var buffer = new byte[128 * 1024];
                        for (int read; (read = source.Read(buffer)) > 0;)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            output.Write(buffer, 0, read);
                        }
                    }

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
    public IReadOnlyList<string> FindExisting(IEnumerable<string> paths, string destination) =>
        paths.Select(SafeName).Where(n => Path.Exists(Path.Combine(destination, n))).ToList();

    /// <summary>Nom accepté par Windows : Linux permet « : » et « ? » dans un nom.</summary>
    private static string SafeName(string path)
    {
        var name = path[(path.LastIndexOf('/') + 1)..];
        name = string.Concat(name.Select(c => Forbidden.Contains(c) || char.IsControl(c) ? '_' : c)).TrimEnd('.', ' ');
        return name.Length == 0 ? "racine" : name;
    }
}
