namespace Ntlike.Core.Linux.Images.FileSystems;

/// <summary>Élément d'un système de fichiers lu dans une image.</summary>
internal abstract class ImageNode
{
    protected ImageNode(string name, int mode, long id)
    {
        (Name, FileMode, Id) = (name, mode, id);
    }

    public string Name { get; }

    /// <summary>Numéro de l'élément dans son système de fichiers : un dossier n'y a qu'une place.</summary>
    public long Id { get; }

    /// <summary>Type et droits POSIX.</summary>
    public int FileMode { get; }

    public long Size { get; init; }

    public int Owner { get; init; }

    public int Group { get; init; }

    public DateTimeOffset Modified { get; init; }

    public string? LinkTarget { get; init; }

    /// <summary>Numéro d'un périphérique.</summary>
    public uint Device { get; init; }

    /// <summary>Dossier qui cache celui des couches du dessous.</summary>
    public virtual bool IsOpaque => false;

    public LinuxEntryType Type => (FileMode & 0xF000) switch
    {
        0x8000 => LinuxEntryType.File,
        0x4000 => LinuxEntryType.Directory,
        0xA000 => LinuxEntryType.Link,
        _ => LinuxEntryType.Other,
    };

    /// <summary>Marque d'un élément retiré par une couche : périphérique 0:0.</summary>
    public bool IsWhiteout => (FileMode & 0xF000) == 0x2000 && Device == 0;

    public LinuxEntry ToEntry() => new(Name, Type, Type == LinuxEntryType.File ? Size : 0)
    {
        Mode = FileMode & 0xFFF,
        Owner = Owner,
        Group = Group,
        Modified = Modified,
        LinkTarget = LinkTarget,
    };

    /// <summary>Date en secondes depuis 1970, sans échouer sur une valeur impossible.</summary>
    protected static DateTimeOffset Time(long seconds) => DateTimeOffset.FromUnixTimeSeconds(Math.Clamp(seconds, -62135596800, 253402300799));
}

/// <summary>Système de fichiers en lecture seule à l'intérieur d'une image. Les nœuds viennent de lui et ne servent qu'à lui.</summary>
internal abstract class ImageFileSystem : IDisposable
{
    public abstract ImageNode Root { get; }

    /// <summary>Contenu d'un dossier, sans « . » ni « .. », dans un ordre quelconque.</summary>
    public abstract IReadOnlyList<ImageNode> List(ImageNode directory);

    public abstract Stream OpenRead(ImageNode file);

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
    }

    internal static InvalidDataException Damaged(string detail) => new($"Système de fichiers abîmé : {detail}.");
}
