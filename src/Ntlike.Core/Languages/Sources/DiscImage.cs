using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Images.FileSystems;

namespace Ntlike.Core.Languages.Sources;

/// <summary>Fichier d'un ISO : chemin depuis sa racine, séparé par « \ », et taille.</summary>
public readonly record struct DiscFile(string Path, long Size);

/// <summary>Contenu d'un ISO, UDF ou ISO 9660, lu sans le monter.</summary>
public sealed class DiscImage : IDisposable
{
    private readonly UdfImage? _udf;
    private readonly Iso9660Image? _iso;
    private readonly Dictionary<string, object> _files = new(StringComparer.OrdinalIgnoreCase);

    private DiscImage(UdfImage? udf, Iso9660Image? iso)
    {
        _udf = udf;
        _iso = iso;
        var files = new List<DiscFile>();
        if (udf is not null)
        {
            foreach (var file in udf.Walk())
            {
                _files[file.Path] = file;
                files.Add(new DiscFile(file.Path, file.Size));
            }
        }
        else
        {
            foreach (var entry in iso!.Walk().Where(e => e.Kind == IsoEntryKind.File))
            {
                var path = entry.Path.TrimStart('/').Replace('/', '\\');
                _files[path] = entry;
                files.Add(new DiscFile(path, entry.Size));
            }
        }

        Files = files;
    }

    /// <summary>Nom du volume.</summary>
    public string Label => _udf?.VolumeId ?? _iso!.VolumeId;

    public IReadOnlyList<DiscFile> Files { get; }

    /// <exception cref="InvalidDataException">Le fichier n'est pas un ISO lisible.</exception>
    /// <exception cref="IOException">Fichier absent ou verrouillé.</exception>
    public static DiscImage Open(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        bool isUdf;
        using (var source = new FileSource(path))
        {
            isUdf = Iso9660Image.HasUdf(source);
        }

        UdfImage? udf = null;
        Iso9660Image? iso = null;
        try
        {
            udf = isUdf ? UdfImage.Open(path) : null;
            iso = isUdf ? null : Iso9660Image.Open(path);
            return new DiscImage(udf, iso);
        }
        catch (EndOfStreamException ex)
        {
            udf?.Dispose();
            iso?.Dispose();
            throw new InvalidDataException("ISO incomplet.", ex);
        }
        catch
        {
            udf?.Dispose();
            iso?.Dispose();
            throw;
        }
    }

    /// <summary>Ouvre un fichier ; null s'il est absent.</summary>
    public Stream? OpenRead(string path) => !_files.TryGetValue(path, out var file) ? null
        : file is UdfFile udf ? _udf!.OpenRead(udf) : _iso!.OpenRead((IsoEntry)file);

    public void Dispose()
    {
        _udf?.Dispose();
        _iso?.Dispose();
    }
}
