using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ntlike.Core.Downloads.Linux;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Serialization;
using Ntlike.Core.Unattend;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Downloads;

/// <summary>État d'une image de la bibliothèque.</summary>
public enum LibraryState
{
    /// <summary>Téléchargement à commencer ou à reprendre.</summary>
    Incomplete,

    /// <summary>Fichier <c>.esd</c> reçu, support d'installation à préparer.</summary>
    ToPrepare,

    /// <summary>Utilisable comme source.</summary>
    Ready,
}

/// <summary>Description enregistrée à côté de chaque image (<c>&lt;nom&gt;.image.json</c>).</summary>
public sealed record LibraryEntry
{
    /// <summary>Nom de base du fichier ou du dossier.</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>Image d'origine ; null pour une adresse personnelle.</summary>
    public DownloadableImage? Image { get; init; }

    /// <summary>Fichier d'une distribution Linux ; null pour une image Windows ou une adresse personnelle.</summary>
    public LinuxDownload? Linux { get; init; }

    /// <summary>Adresse ou chemin d'origine.</summary>
    public string Address { get; init; } = string.Empty;

    /// <summary>Extension du fichier téléchargé (<c>.iso</c>, <c>.esd</c>, <c>.img.xz</c>…).</summary>
    public string Extension { get; init; } = ".iso";

    /// <summary>Taille publiée ; null si elle est inconnue.</summary>
    public long? Size { get; init; }

    /// <summary>Empreinte publiée ou fournie ; jamais celle calculée.</summary>
    public string? Sha256 { get; init; }

    /// <summary>Empreinte publiée, utilisée seulement sans <see cref="Sha256"/>.</summary>
    public string? Sha1 { get; init; }

    /// <summary>Empreinte publiée ou fournie d'un autre algorithme (<see cref="FileChecksum"/>), utilisée seulement sans les deux autres.</summary>
    public string? Checksum { get; init; }

    /// <summary>Empreinte attendue ; null si aucune n'est connue.</summary>
    [JsonIgnore]
    public string? Expected => Sha256 ?? Sha1 ?? Checksum;

    /// <summary>Taille du fichier reçu ; null tant qu'il n'est pas complet.</summary>
    public long? ReceivedSize { get; init; }

    /// <summary>Empreinte calculée du fichier reçu.</summary>
    public string? ReceivedSha256 { get; init; }

    /// <summary>L'utilisateur accepte une adresse http sans empreinte.</summary>
    public bool AllowInsecure { get; init; }

    /// <summary>Le fichier doit être préparé avant usage.</summary>
    public bool NeedsPreparation { get; init; }

    /// <summary>Le dossier de support vient d'un fichier plus ancien : il est remplacé à la prochaine préparation.</summary>
    public bool IsMediaOutdated { get; init; }

    /// <summary>Le contenu correspond à une empreinte publiée ou fournie.</summary>
    public bool IsVerified { get; init; }

    public DateTimeOffset Date { get; init; }

    /// <summary>L'entrée décrit ce même fichier, et non une autre build du même produit.</summary>
    public bool IsSameFile(DownloadableImage image)
    {
        ArgumentNullException.ThrowIfNull(image);
        return Image?.Id == image.Id
            && (Sha256 is not null && image.Sha256 is not null ? Sha256.Equals(image.Sha256, StringComparison.OrdinalIgnoreCase)
                : Sha1 is not null && image.Sha1 is not null ? Sha1.Equals(image.Sha1, StringComparison.OrdinalIgnoreCase)
                : Address == image.Address);
    }
}

/// <summary>Image présente dans le dossier.</summary>
/// <param name="Name">Nom de base.</param>
/// <param name="Path">Fichier ou dossier à utiliser.</param>
/// <param name="State">État.</param>
/// <param name="Size">Taille en octets ; pour une image incomplète, octets reçus.</param>
/// <param name="Date">Date d'ajout ou de modification.</param>
/// <param name="Entry">Description ; null pour un fichier copié à la main.</param>
public sealed record LibraryItem(string Name, string Path, LibraryState State, long Size, DateTimeOffset Date, LibraryEntry? Entry)
{
    /// <summary>Nom affiché (ex. « Windows 11 25H2 », ou nom du fichier).</summary>
    public string Title => Entry?.Image?.Name ?? Entry?.Linux?.Name ?? System.IO.Path.GetFileName(Path);

    /// <summary>Langue en français, si connue.</summary>
    public string? Language => Entry?.Image is { } image ? LocaleCatalog.Find(image.Language)?.Name ?? image.Language : null;

    /// <summary>Éditions, si connues.</summary>
    public string? Edition => Entry?.Image?.EditionText ?? Entry?.Linux?.Edition;

    /// <summary>Architecture d'une image Windows, si connue.</summary>
    public ImageArchitecture? Architecture => Entry?.Image?.Architecture;
}

/// <summary>Images téléchargées dans un dossier ; tout l'état est sur le disque.</summary>
/// <param name="folder">Dossier des images.</param>
/// <param name="time">Horloge.</param>
/// <param name="descriptions">Dossier des descriptions ; null = celui des images.</param>
public sealed class ImageLibrary(string folder, TimeProvider? time = null, string? descriptions = null)
{
    /// <summary>Extension des descriptions.</summary>
    public const string EntryExtension = ".image.json";

    private static readonly string[] ImageExtensions = [".iso", ".wim", ".esd", ".swm"];

    /// <summary>Extensions acceptées dans une adresse ; un disque virtuel copié à la main n'est pas listé.</summary>
    private static readonly string[] FileExtensions = [.. ImageExtensions, ".vhdx", ".vhd"];

    /// <summary>Images Linux listées quand elles sont copiées à la main ; une archive quelconque ne l'est pas.</summary>
    private static readonly string[] LinuxExtensions = [".img", ".img.xz", ".img.gz", ".img.zst", ".raw.xz", ".qcow2", ".wsl", ".squashfs"];

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>Dossier des images.</summary>
    public string Folder { get; } = folder;

    /// <summary>Fichier téléchargé d'une entrée.</summary>
    public string FilePath(LibraryEntry entry) => Path.Combine(Folder, entry.Name + entry.Extension);

    /// <summary>Dossier d'installation préparé d'une entrée.</summary>
    public string MediaPath(LibraryEntry entry) => Path.Combine(Folder, entry.Name);

    /// <summary>Images du dossier, la plus récente d'abord.</summary>
    public IReadOnlyList<LibraryItem> List()
    {
        var items = new List<LibraryItem>();
        try
        {
            if (!Directory.Exists(Folder))
            {
                return items;
            }

            var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in Directory.EnumerateFiles(Folder, "*" + EntryExtension))
            {
                if (ReadEntry(path) is { } entry)
                {
                    known.Add(FilePath(entry));
                    known.Add(MediaPath(entry));
                    items.Add(Describe(entry));
                }
            }

            items.AddRange(new DirectoryInfo(Folder).EnumerateFiles()
                .Where(f => (ImageExtensions.Contains(f.Extension, StringComparer.OrdinalIgnoreCase) || LinuxExtensions.Contains(LinuxFileNames.ExtensionOf(f.Name))) && !known.Contains(f.FullName) && !known.Contains(Path.Combine(Folder, f.Name)))
                .Select(f => new LibraryItem(WithoutExtension(f.Name), f.FullName, LibraryState.Ready, f.Length, f.LastWriteTimeUtc, null)));
            items.AddRange(new DirectoryInfo(Folder).EnumerateDirectories()
                .Where(d => !d.Name.EndsWith(MediaPreparer.WorkExtension, StringComparison.OrdinalIgnoreCase) && !known.Contains(Path.Combine(Folder, d.Name)) && IsMedia(d.FullName))
                .Select(d => new LibraryItem(d.Name, d.FullName, LibraryState.Ready, FolderSize(d.FullName), d.LastWriteTimeUtc, null)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Dossier retiré pendant la lecture (disque débranché) : on rend ce qui a été lu.
        }

        return items.OrderByDescending(i => i.Date).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Enregistre une image à télécharger ; rend l'entrée existante si elle est déjà dans le dossier.</summary>
    public LibraryEntry Add(DownloadableImage image)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (image.IsEncrypted)
        {
            throw new DownloadException(DownloadErrorKind.Encrypted, "Fichier chiffré par Microsoft : NTLike ne peut pas l'utiliser.");
        }

        if (image.Address is null)
        {
            throw new DownloadException(DownloadErrorKind.InvalidAddress, "Adresse inconnue : ouvrez la page Microsoft, puis collez l'adresse du fichier.");
        }

        return Add(new LibraryEntry
        {
            Name = image.BaseName,
            Image = image,
            Address = image.Address,
            Extension = image.Format == DownloadFormat.Esd ? ".esd" : ".iso",
            Size = image.Size,
            Sha256 = image.Sha256,
            Sha1 = image.Sha1,
            NeedsPreparation = image.Format == DownloadFormat.Esd,
        });
    }

    /// <summary>Enregistre un fichier d'une distribution Linux ; rend l'entrée existante s'il est déjà dans le dossier.</summary>
    /// <param name="file">Fichier, complété par <see cref="LinuxDownloadService.ResolveAsync"/>.</param>
    public LibraryEntry Add(LinuxDownload file)
    {
        ArgumentNullException.ThrowIfNull(file);
        var extension = LinuxFileNames.ExtensionOf(file.FileName);
        if (!IsKnownExtension(extension))
        {
            throw new DownloadException(DownloadErrorKind.InvalidAddress, "Ce fichier n'est pas une image.");
        }

        return Add(WithChecksum(
            new LibraryEntry { Name = WithoutExtension(file.FileName), Linux = file, Address = file.Address, Extension = extension, Size = file.Size }, file.Checksum));
    }

    /// <summary>Enregistre une adresse personnelle (https, http, chemin réseau ou local).</summary>
    /// <param name="address">Adresse.</param>
    /// <param name="sha256">Empreinte attendue, facultative : SHA-256, SHA-512, SHA-1 ou MD5, d'après sa longueur.</param>
    /// <param name="allowInsecure">Accepte une adresse http sans empreinte.</param>
    public LibraryEntry Add(string address, string? sha256 = null, bool allowInsecure = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(address);
        var hash = string.IsNullOrWhiteSpace(sha256) ? null : sha256.Trim().ToLowerInvariant();
        var source = address.Trim().Trim('"');
        var refusal = FileDownloader.Check(new DownloadRequest { Address = source, Destination = string.Empty, Checksum = hash, AllowInsecure = allowInsecure });
        if (refusal is not null)
        {
            throw new DownloadException(DownloadErrorKind.InvalidAddress, refusal);
        }

        var fileName = DownloadHttp.ParseAddress(source) is { } uri
            ? Uri.UnescapeDataString(uri.Segments[^1])
            : source[(source.LastIndexOfAny(['\\', '/']) + 1)..];
        var extension = LinuxFileNames.ExtensionOf(fileName);

        // Extension inconnue : le contenu reçu décidera.
        var isKnown = IsKnownExtension(extension);
        return Add(WithChecksum(
            new LibraryEntry
            {
                Name = SafeFileName.From(isKnown ? WithoutExtension(fileName) : fileName, "image"),
                Address = source,
                Extension = isKnown ? extension : ".iso",
                AllowInsecure = allowInsecure,
            },
            hash));
    }

    /// <summary>Entrée enregistrée sous ce nom, ou null.</summary>
    public LibraryEntry? Find(string name) => ReadEntry(EntryPath(name));

    /// <summary>
    /// Build de Windows d'une image venue du catalogue de Microsoft par NTLike : son fichier ne donne que celui de sa base (19041 pour 19045). Null pour
    /// tout autre fichier.
    /// </summary>
    /// <param name="path">Fichier téléchargé, support préparé, ou son <c>sources\install.*</c>.</param>
    public static int? BuildOf(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var local = Path.TrimEndingDirectorySeparator(LocalPathFileSystem.PathForThisComputer(path.Trim().Trim('"')));
        if (Path.GetDirectoryName(local) is { } parent && Path.GetFileName(parent).Equals("sources", StringComparison.OrdinalIgnoreCase))
        {
            local = Path.GetDirectoryName(parent) ?? local;
        }

        if (Path.GetDirectoryName(local) is not { Length: > 0 } folder)
        {
            return null;
        }

        var library = new ImageLibrary(folder);
        return new[] { Path.GetFileName(local), Path.GetFileNameWithoutExtension(local) }.Select(library.Find).OfType<LibraryEntry>()
            .FirstOrDefault(e => library.FilePath(e).Equals(local, StringComparison.OrdinalIgnoreCase) || (e.NeedsPreparation && library.MediaPath(e).Equals(local, StringComparison.OrdinalIgnoreCase)))
            ?.Image?.WindowsBuild;
    }

    /// <summary>État actuel d'une entrée.</summary>
    public LibraryItem Describe(LibraryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var file = new FileInfo(FilePath(entry));
        var media = MediaPath(entry);
        if (entry.NeedsPreparation && IsMedia(media) && !(entry.IsMediaOutdated && file.Exists))
        {
            return new LibraryItem(entry.Name, media, LibraryState.Ready, FolderSize(media), entry.Date, entry);
        }

        return file.Exists
            ? new LibraryItem(entry.Name, file.FullName, entry.NeedsPreparation ? LibraryState.ToPrepare : LibraryState.Ready, file.Length, entry.Date, entry)
            : new LibraryItem(entry.Name, file.FullName, LibraryState.Incomplete, FileDownloader.ReceivedBytes(file.FullName), entry.Date, entry);
    }

    /// <summary>Met à jour la description d'une entrée.</summary>
    public void Save(LibraryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        try
        {
            Directory.CreateDirectory(Folder);
            AtomicFile.Write(EntryPath(entry.Name), ToJson(entry));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw WriteError(ex);
        }
    }

    /// <summary>Extension d'une image nommée par une adresse ; null si elle n'en nomme aucune.</summary>
    public static string? ExtensionIn(string address)
    {
        var extension = LinuxFileNames.ExtensionOf(DownloadHttp.ParseAddress(address)?.AbsolutePath ?? address?.Trim().Trim('"') ?? string.Empty);
        return IsKnownExtension(extension) ? extension : null;
    }

    /// <summary>Même entrée avec une autre extension, sous un autre nom si le fichier existe déjà.</summary>
    internal LibraryEntry Retype(LibraryEntry entry, string extension)
    {
        var typed = entry with { Extension = extension };
        for (var n = 2; File.Exists(FilePath(typed)); n++)
        {
            var candidate = typed with { Name = $"{entry.Name}_{n}" };
            if (IsFree(candidate) && TryCreate(candidate))
            {
                DeleteFile(EntryPath(entry.Name));
                return candidate;
            }
        }

        return typed;
    }

    /// <summary>
    /// Téléchargements inachevés dont l'adresse ne diffère que par sa partie après « ? » (lien renouvelé). Le chemin doit nommer une image :
    /// ailleurs, cette partie peut désigner un autre fichier.
    /// </summary>
    internal IReadOnlyList<LibraryEntry> FindRenewable(string address, string? sha256)
    {
        if (DownloadHttp.ParseAddress(address) is not { } wanted || ExtensionIn(address) is null || !Directory.Exists(Folder))
        {
            return [];
        }

        try
        {
            return Directory.EnumerateFiles(Folder, "*" + EntryExtension).Select(ReadEntry).OfType<LibraryEntry>()
                .Where(e => e is { Image: null, Linux: null } && e.Address != address && e.Expected == sha256 && !File.Exists(FilePath(e))
                    && DownloadHttp.ParseAddress(e.Address) is { } known && known.GetLeftPart(UriPartial.Path) == wanted.GetLeftPart(UriPartial.Path))
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>Supprime une image et tout ce qui l'accompagne.</summary>
    public void Delete(LibraryItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        try
        {
            if (item.Entry is not { } entry)
            {
                FileTree.Delete(item.Path);
                DeleteFile(item.Path);
                return;
            }

            FileDownloader.Discard(FilePath(entry));
            DeleteFile(FilePath(entry));
            if (entry.NeedsPreparation)
            {
                FileTree.Delete(MediaPath(entry) + MediaPreparer.WorkExtension);
                FileTree.Delete(MediaPath(entry) + MediaPreparer.ReplacedExtension);
                FileTree.Delete(MediaPath(entry));
            }

            DeleteFile(EntryPath(entry.Name));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new DownloadException(DownloadErrorKind.Disk, "Suppression impossible : l'image est peut-être en cours d'utilisation.", ex);
        }
    }

    /// <summary>Le dossier contient un support d'installation.</summary>
    internal static bool IsMedia(string folder) =>
        new[] { "install.wim", "install.esd", "install.swm" }.Any(f => File.Exists(Path.Combine(folder, "sources", f)));

    private static void DeleteFile(string path)
    {
        if (File.Exists(path))
        {
            File.SetAttributes(path, FileAttributes.Normal);
            FileTree.DeleteFile(path);
        }
    }

    private static long FolderSize(string folder)
    {
        try
        {
            return new DirectoryInfo(folder)
                .EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint })
                .Sum(f => f.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private LibraryEntry Add(LibraryEntry entry)
    {
        var baseName = SafeFileName.From(entry.Name, "image");
        for (var n = 1; ;)
        {
            var name = n == 1 ? baseName : $"{baseName}_{n}";
            var candidate = entry with { Name = name, Date = _time.GetUtcNow() };
            if (Find(name) is { } existing)
            {
                // L'extension peut différer : elle suit le contenu reçu.
                var isSame = existing.Address == entry.Address
                    && (entry.Expected is null || (existing.Expected ?? existing.ReceivedSha256) == entry.Expected);
                if (!isSame)
                {
                    n++;
                    continue;
                }

                var updated = existing with { AllowInsecure = entry.AllowInsecure };
                if (existing.Expected is null && entry.Sha256 is not null)
                {
                    // L'empreinte fournie après coup est celle du fichier reçu.
                    updated = updated with { Sha256 = entry.Sha256, IsVerified = true };
                }

                if (updated != existing)
                {
                    Save(updated);
                }

                return updated;
            }

            // Un fichier du même nom copié à la main n'est jamais écrasé.
            if (IsFree(candidate) && TryCreate(candidate))
            {
                return candidate;
            }

            // Un autre programme vient peut-être de prendre ce nom : sa description est alors comparée.
            if (Find(name) is null)
            {
                n++;
            }
        }
    }

    private bool IsFree(LibraryEntry entry) =>
        !File.Exists(FilePath(entry)) && !Directory.Exists(MediaPath(entry)) && !File.Exists(EntryPath(entry.Name));

    private bool TryCreate(LibraryEntry entry)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            return AtomicFile.TryCreate(EntryPath(entry.Name), ToJson(entry));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw WriteError(ex);
        }
    }

    /// <summary>Extension d'une image Windows ou Linux, et rien d'autre : elle vient aussi de descriptions modifiables à la main.</summary>
    private static bool IsKnownExtension(string extension) =>
        FileExtensions.Contains(extension) || (LinuxFileNames.IsImage("image" + extension) && LinuxFileNames.ExtensionOf("image" + extension) == extension);

    private static string WithoutExtension(string fileName) => fileName[..^LinuxFileNames.ExtensionOf(fileName).Length];

    private static LibraryEntry WithChecksum(LibraryEntry entry, string? checksum) => FileChecksum.AlgorithmOf(checksum)?.Name switch
    {
        null => entry,
        "SHA256" => entry with { Sha256 = checksum },
        "SHA1" => entry with { Sha1 = checksum },
        _ => entry with { Checksum = checksum },
    };

    private static DownloadException WriteError(Exception ex) => new(DownloadErrorKind.Disk, "Écriture impossible dans le dossier des images.", ex);

    private static byte[] ToJson(LibraryEntry entry) => Encoding.UTF8.GetBytes(NtlikeJson.Serialize(entry));

    private string EntryPath(string name) => Path.Combine(descriptions ?? Folder, name + EntryExtension);

    private static LibraryEntry? ReadEntry(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            // Le nom vient du fichier : une description modifiée ne peut pas désigner un autre dossier.
            var name = Path.GetFileName(path)[..^EntryExtension.Length];
            return NtlikeJson.Deserialize<LibraryEntry>(File.ReadAllText(path)) is { } entry && IsKnownExtension(entry.Extension.ToLowerInvariant())
                ? Upgrade(entry with { Name = name })
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Anciennes descriptions : la taille et l'empreinte calculées y prenaient la place de celles attendues.</summary>
    private static LibraryEntry Upgrade(LibraryEntry entry) =>
        entry is { Image: null, Linux: null, Size: { } size }
            ? entry with { Size = null, ReceivedSize = size, ReceivedSha256 = entry.Sha256, Sha256 = entry.IsVerified ? entry.Sha256 : null }
            : entry.Image is { Sha256: null, Sha1: null } image && entry.Sha256 is not null
                ? entry with { Size = image.Size, ReceivedSize = entry.Size, ReceivedSha256 = entry.Sha256, Sha256 = null }
                : entry;
}
