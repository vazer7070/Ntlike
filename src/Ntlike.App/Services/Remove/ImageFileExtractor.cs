using Ntlike.Core.Execution;
using Ntlike.Core.Files;
using Ntlike.Core.Utilities;

namespace Ntlike.App.Services.Remove;

/// <summary>Copie des fichiers et des dossiers de l'image montée vers cet ordinateur.</summary>
public sealed class ImageFileExtractor
{
    private readonly IFileSystem _files;

    public ImageFileExtractor(IFileSystem files)
    {
        _files = files ?? throw new ArgumentNullException(nameof(files));
    }

    /// <summary>Éléments déjà présents dans le dossier de destination.</summary>
    public IReadOnlyList<string> FindExisting(IEnumerable<string> relativePaths, string destination)
    {
        ArgumentNullException.ThrowIfNull(relativePaths);
        return relativePaths.Select(WinPath.GetFileName)
            .Where(n => _files.FileExists(WinPath.Combine(destination, n)) || _files.DirectoryExists(WinPath.Combine(destination, n)))
            .ToList();
    }

    /// <summary>Copie chaque élément sous son nom ; les fichiers existants sont remplacés.</summary>
    /// <remarks>
    /// La cible d'un lien est un chemin absolu : elle désigne un dossier de cet ordinateur. Un lien créé par Windows donne donc
    /// le dossier de l'image qu'il représente ; tout autre lien est laissé.
    /// </remarks>
    /// <returns>Nombre de fichiers copiés et de liens laissés.</returns>
    public Task<(int Files, int Links)> ExtractAsync(
        string imageRoot,
        IReadOnlyList<string> relativePaths,
        string destination,
        IProgress<(int Done, int Total)> progress,
        CancellationToken cancellationToken) => Task.Run(
        () =>
        {
            var copies = new List<(string Source, string Destination)>();
            var links = 0;
            foreach (var path in relativePaths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var source = WinPath.InImage(imageRoot, ImageDestinations.FollowCompatibilityLinks(path));
                var target = WinPath.Combine(destination, WinPath.GetFileName(path));
                if (_files.IsLink(source))
                {
                    links++;
                    continue;
                }

                if (!_files.DirectoryExists(source))
                {
                    copies.Add((source, target));
                    continue;
                }

                _files.CreateDirectory(target);
                foreach (var file in _files.EnumerateFiles(source, "*", recurse: true))
                {
                    if (_files.IsLink(file))
                    {
                        links++;
                    }
                    else
                    {
                        copies.Add((file, WinPath.Combine(target, file[(source.Length + 1)..])));
                    }
                }
            }

            for (var i = 0; i < copies.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (WinPath.GetDirectoryName(copies[i].Destination) is { Length: > 0 } folder && !_files.DirectoryExists(folder))
                {
                    _files.CreateDirectory(folder);
                }

                _files.Copy(copies[i].Source, copies[i].Destination, recurse: false, overwrite: true);
                progress.Report((i + 1, copies.Count));
            }

            return (copies.Count, links);
        },
        cancellationToken);
}
