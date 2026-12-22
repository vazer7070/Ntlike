using System.Text;
using System.Text.Json;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Serialization;
using Ntlike.Core.Unattend;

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

    /// <summary>Adresse ou chemin d'origine.</summary>
    public string Address { get; init; } = string.Empty;

    /// <summary>Extension du fichier téléchargé (<c>.iso</c>, <c>.esd</c>, <c>.wim</c>).</summary>
    public string Extension { get; init; } = ".iso";

    public long? Size { get; init; }

    public string? Sha256 { get; init; }

    public string? Sha1 { get; init; }

    /// <summary>L'utilisateur accepte une adresse http sans empreinte.</summary>
    public bool AllowInsecure { get; init; }

    /// <summary>Le fichier doit être préparé avant usage.</summary>
    public bool NeedsPreparation { get; init; }

    /// <summary>Le contenu correspond à une empreinte publiée ou fournie.</summary>
    public bool IsVerified { get; init; }

    public DateTimeOffset Date { get; init; }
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
    public string Title => Entry?.Image?.Name ?? System.IO.Path.GetFileName(Path);

    /// <summary>Langue en français, si connue.</summary>
    public string? Language => Entry?.Image is { } image ? LocaleCatalog.Find(image.Language)?.Name ?? image.Language : null;

    /// <summary>Éditions, si connues.</summary>
    public string? Edition => Entry?.Image?.EditionText;

    /// <summary>Architecture, si connue.</summary>
    public ImageArchitecture? Architecture => Entry?.Image?.Architecture;
}

/// <summary>Images téléchargées dans un dossier ; tout l'état est sur le disque.</summary>
public sealed class ImageLibrary(string folder, TimeProvider? time = null)
{
    /// <summary>Extension des descriptions.</summary>
    public const string EntryExtension = ".image.json";

    private static readonly string[] ImageExtensions = [".iso", ".wim", ".esd", ".swm"];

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
                .Where(f => ImageExtensions.Contains(f.Extension, StringComparer.OrdinalIgnoreCase) && !known.Contains(f.FullName) && !known.Contains(Path.Combine(Folder, f.Name)))
                .Select(f => new LibraryItem(Path.GetFileNameWithoutExtension(f.Name), f.FullName, LibraryState.Ready, f.Length, f.LastWriteTimeUtc, null)));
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

    /// <summary>Enregistre une adresse personnelle (https, http, chemin réseau ou local).</summary>
    /// <param name="address">Adresse.</param>
    /// <param name="sha256">Empreinte attendue, facultative.</param>
    /// <param name="allowInsecure">Accepte une adresse http sans empreinte.</param>
    public LibraryEntry Add(string address, string? sha256 = null, bool allowInsecure = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(address);
        var hash = string.IsNullOrWhiteSpace(sha256) ? null : sha256.Trim().ToLowerInvariant();
        var source = address.Trim().Trim('"');
        var refusal = FileDownloader.Check(new DownloadRequest { Address = source, Destination = string.Empty, Sha256 = hash, AllowInsecure = allowInsecure });
        if (refusal is not null)
        {
            throw new DownloadException(DownloadErrorKind.InvalidAddress, refusal);
        }

        var fileName = DownloadHttp.ParseAddress(source) is { } uri
            ? Uri.UnescapeDataString(uri.Segments[^1])
            : source[(source.LastIndexOfAny(['\\', '/']) + 1)..];
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        var isKnown = ImageExtensions.Contains(extension);
        return Add(new LibraryEntry
        {
            Name = SafeFileName.From(isKnown ? Path.GetFileNameWithoutExtension(fileName) : fileName, "image"),
            Address = source,
            Extension = isKnown ? extension : ".iso",
            Sha256 = hash,
            AllowInsecure = allowInsecure,
        });
    }

    /// <summary>Entrée enregistrée sous ce nom, ou null.</summary>
    public LibraryEntry? Find(string name) => ReadEntry(EntryPath(name));

    /// <summary>État actuel d'une entrée.</summary>
    public LibraryItem Describe(LibraryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var file = new FileInfo(FilePath(entry));
        var media = MediaPath(entry);
        if (entry.NeedsPreparation && IsMedia(media))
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
            AtomicFile.Write(EntryPath(entry.Name), Encoding.UTF8.GetBytes(NtlikeJson.Serialize(entry)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new DownloadException(DownloadErrorKind.Disk, "Écriture impossible dans le dossier des images.", ex);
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
                MediaPreparer.DeleteFolder(item.Path);
                DeleteFile(item.Path);
                return;
            }

            FileDownloader.Discard(FilePath(entry));
            DeleteFile(FilePath(entry));
            if (entry.NeedsPreparation)
            {
                MediaPreparer.DeleteFolder(MediaPath(entry) + MediaPreparer.WorkExtension);
                MediaPreparer.DeleteFolder(MediaPath(entry));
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
            File.Delete(path);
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
        for (var n = 1; ; n++)
        {
            var name = n == 1 ? baseName : $"{baseName}_{n}";
            var candidate = entry with { Name = name, Date = _time.GetUtcNow() };
            if (Find(name) is { } existing)
            {
                var isSame = existing.Address == entry.Address && existing.Extension == entry.Extension
                    && ((entry.Sha256 ?? entry.Sha1) is null || (existing.Sha256 ?? existing.Sha1) == (entry.Sha256 ?? entry.Sha1));
                if (!isSame)
                {
                    continue;
                }

                if (existing.AllowInsecure != entry.AllowInsecure)
                {
                    existing = existing with { AllowInsecure = entry.AllowInsecure };
                    Save(existing);
                }

                return existing;
            }

            // Un fichier du même nom copié à la main n'est jamais écrasé.
            if (!File.Exists(FilePath(candidate)) && !Directory.Exists(MediaPath(candidate)))
            {
                Save(candidate);
                return candidate;
            }
        }
    }

    private string EntryPath(string name) => Path.Combine(Folder, name + EntryExtension);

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
            return NtlikeJson.Deserialize<LibraryEntry>(File.ReadAllText(path)) is { } entry && ImageExtensions.Contains(entry.Extension)
                ? entry with { Name = name }
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return null;
        }
    }
}
