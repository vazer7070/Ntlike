using System.Text;
using System.Text.RegularExpressions;
using Ntlike.Core.Linux.Images.FileSystems;

namespace Ntlike.Core.Linux.Images.Probing;

/// <summary>Élément d'un support : chemin sans « / » au début, position dans le fichier de l'image.</summary>
internal sealed record MediaItem(string Path, bool IsDirectory, long Size, long Offset)
{
    /// <summary>Lien, dans une image extraite.</summary>
    public bool IsLink { get; init; }

    public string Name => Path[(Path.LastIndexOf('/') + 1)..];
}

/// <summary>Support d'installation : image ISO, ou dossier où elle a été extraite. Les noms sont comparés sans tenir compte de la casse.</summary>
internal abstract class ImageMedia : IDisposable
{
    /// <summary>Au-delà, un fichier texte n'est pas un menu ni un réglage.</summary>
    private const int MaxText = 1024 * 1024;

    private readonly Dictionary<string, IReadOnlyList<MediaItem>> _folders = new(StringComparer.OrdinalIgnoreCase);

    public virtual string? Label => null;

    /// <summary>Contenu d'un dossier, trié par nom ; vide s'il n'existe pas.</summary>
    public IReadOnlyList<MediaItem> List(string directory)
    {
        if (_folders.TryGetValue(directory, out var known))
        {
            return known;
        }

        var item = directory.Length == 0 ? null : Find(directory);
        IReadOnlyList<MediaItem> items = directory.Length > 0 && item is not { IsDirectory: true }
            ? []
            : ReadFolder(item?.Path ?? string.Empty).OrderBy(i => i.Name, StringComparer.Ordinal).ToList();
        _folders[directory] = items;
        return items;
    }

    public MediaItem? Find(string path)
    {
        var slash = path.LastIndexOf('/');
        var name = path[(slash + 1)..];
        var items = List(slash < 0 ? string.Empty : path[..slash]);
        return items.FirstOrDefault(i => i.Name == name) ?? items.FirstOrDefault(i => string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Tous les dossiers, chacun avant son contenu ; un lien peut mener à un dossier qui le contient (<c>ubuntu</c> vers « . »).</summary>
    public IReadOnlyList<string> ListFolders()
    {
        var folders = List(string.Empty).Where(IsFolder).Select(i => i.Path).ToList();
        for (var i = 0; i < folders.Count; i++)
        {
            folders.AddRange(List(folders[i]).Where(IsFolder).Select(item => item.Path));
        }

        return folders;

        static bool IsFolder(MediaItem item) => item is { IsDirectory: true, IsLink: false };
    }

    public bool HasFile(string path) => Find(path) is { IsDirectory: false };

    public bool HasFolder(string path) => Find(path) is { IsDirectory: true };

    /// <summary>Texte d'un petit fichier ; null s'il est absent ou trop grand.</summary>
    public string? ReadText(string path) => Find(path) is { IsDirectory: false } item ? ReadText(item) : null;

    public string? ReadText(MediaItem item)
    {
        if (item.IsDirectory || item.Size > MaxText)
        {
            return null;
        }

        using var source = Open(item);
        var data = source.Read(0, (int)source.Length).AsSpan();
        return Encoding.UTF8.GetString(data.StartsWith("\uFEFF"u8) ? data[3..] : data);
    }

    /// <summary>Contenu d'un fichier.</summary>
    public abstract ImageSource Open(MediaItem item);

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
    }

    protected abstract IEnumerable<MediaItem> ReadFolder(string directory);
}

internal sealed class IsoMedia(ImageSource source) : ImageMedia
{
    private readonly Iso9660Image _iso = Iso9660Image.Open(source, leaveOpen: true);

    public override string? Label => _iso.VolumeId is { Length: > 0 } label ? label : null;

    /// <summary>Octets annoncés par l'image.</summary>
    public long VolumeSize => _iso.VolumeSize;

    public override ImageSource Open(MediaItem item) => source.Slice(item.Offset, item.Size);

    protected override void Dispose(bool disposing) => _iso.Dispose();

    protected override IEnumerable<MediaItem> ReadFolder(string directory)
    {
        foreach (var entry in _iso.List("/" + directory))
        {
            var path = entry.Path[1..];
            if (entry.Kind == IsoEntryKind.Directory)
            {
                yield return new MediaItem(path, true, 0, 0);
            }
            else if (entry.Kind == IsoEntryKind.File && !entry.IsCompressed && IsOnePiece(entry))
            {
                yield return new MediaItem(path, false, entry.Size, entry.Extents.Count > 0 ? entry.Extents[0].Offset : 0);
            }
        }
    }

    /// <summary>Un fichier de plus de 4 Gio est écrit en plusieurs morceaux, qui se suivent.</summary>
    private static bool IsOnePiece(IsoEntry entry)
    {
        for (var i = 1; i < entry.Extents.Count; i++)
        {
            if (entry.Extents[i].Offset != entry.Extents[i - 1].Offset + entry.Extents[i - 1].Length)
            {
                return false;
            }
        }

        return true;
    }
}

internal sealed partial class FolderMedia(string root) : ImageMedia
{
    private string? _label;

    /// <summary>L'extraction perd le nom du volume ; les menus de Fedora, de Red Hat, d'openSUSE et d'Arch le citent.</summary>
    public override string? Label => (_label ??= ReadLabel()) is { Length: > 0 } label ? label : null;

    public override ImageSource Open(MediaItem item) => new FileSource(Path.Combine(root, item.Path));

    protected override IEnumerable<MediaItem> ReadFolder(string directory)
    {
        foreach (var info in new DirectoryInfo(Path.Combine(root, directory)).EnumerateFileSystemInfos())
        {
            var path = directory.Length == 0 ? info.Name : directory + "/" + info.Name;
            yield return new MediaItem(path, info is DirectoryInfo, info is FileInfo file ? file.Length : 0, 0) { IsLink = info.LinkTarget is not null };
        }
    }

    private string ReadLabel() => List("loader/entries").Select(i => i.Path)
        .Concat(["EFI/BOOT/grub.cfg", "boot/grub2/grub.cfg", "isolinux/isolinux.cfg", "boot/grub/grub.cfg"])
        .Select(path => VolumeName().Match(ReadText(path) ?? string.Empty))
        .FirstOrDefault(m => m.Success)?.Groups["name"].Value is { } text
            ? EscapedByte().Replace(text, m => ((char)Convert.ToByte(m.Groups[1].Value, 16)).ToString())
            : string.Empty;

    [GeneratedRegex(@"(?:LABEL=|archisolabel=)(?<name>[^\s:'""]+)|^\s*search\s.*\s(?:-l|--label|--fs-label)\s+['""]?(?<name>[^'""\r\n]+?)['""]?\s*$", RegexOptions.Multiline)]
    private static partial Regex VolumeName();

    [GeneratedRegex(@"\\x([0-9a-fA-F]{2})")]
    private static partial Regex EscapedByte();
}
