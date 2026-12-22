using Ntlike.Core.Execution;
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
    /// <returns>Nombre de fichiers copiés.</returns>
    public Task<int> ExtractAsync(
        string imageRoot,
        IReadOnlyList<string> relativePaths,
        string destination,
        IProgress<(int Done, int Total)> progress,
        CancellationToken cancellationToken) => Task.Run(
        () =>
        {
            var copies = new List<(string Source, string Destination)>();
            foreach (var path in relativePaths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var source = WinPath.InImage(imageRoot, path);
                var target = WinPath.Combine(destination, WinPath.GetFileName(path));
                if (!_files.DirectoryExists(source))
                {
                    copies.Add((source, target));
                    continue;
                }

                _files.CreateDirectory(target);
                copies.AddRange(_files.EnumerateFiles(source, "*", recurse: true).Select(f => (f, WinPath.Combine(target, f[(source.Length + 1)..]))));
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

            return copies.Count;
        },
        cancellationToken);
}
