using System.Text;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Execution;

/// <summary>
/// Système de fichiers réel (<see cref="System.IO"/>), utilisé par l'exécuteur sur l'ordinateur de construction.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>Écriture : octets exacts de <see cref="TextFileEncodings.GetBytes"/> (BOM selon l'encodage), dossiers parents créés.</item>
/// <item>Copie de dossier : contenu copié dans la destination en conservant l'arborescence ; avec <c>overwrite = false</c>, les
/// fichiers déjà présents sont conservés ; l'attribut lecture seule d'une destination remplacée est retiré.</item>
/// <item>Les liens symboliques et jonctions de dossiers ne sont jamais suivis (ni à la copie, ni à la suppression, ni à
/// l'énumération) : une jonction d'une image Windows ne peut pas entraîner la copie ou la suppression de fichiers extérieurs.</item>
/// <item>Suppression : l'attribut lecture seule est retiré au préalable ; un chemin absent n'est pas une erreur.</item>
/// </list>
/// </remarks>
public sealed class PhysicalFileSystem : IFileSystem
{
    /// <summary><c>ERROR_DIR_NOT_EMPTY</c> sous forme de HRESULT.</summary>
    private const int DirectoryNotEmpty = unchecked((int)0x80070091);

    /// <summary><c>ERROR_SHARING_VIOLATION</c> sous forme de HRESULT.</summary>
    private const int SharingViolation = unchecked((int)0x80070020);

    /// <summary><c>EWOULDBLOCK</c> : même refus hors Windows.</summary>
    private const int WouldBlock = 11;

    public bool FileExists(string path) => File.Exists(path);

    public VolumeSpace? GetVolumeSpace(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            var drive = DriveInfo.GetDrives()
                .Where(d => full.StartsWith(d.RootDirectory.FullName, comparison))
                .MaxBy(d => d.RootDirectory.FullName.Length);
            return drive is { IsReady: true } ? new VolumeSpace(drive.Name, drive.AvailableFreeSpace) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    public bool DirectoryExists(string path) => Directory.Exists(path);

    public void CreateDirectory(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        Directory.CreateDirectory(path);
    }

    public void WriteAllText(string path, string content, TextFileEncoding encoding)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(content);
        var bytes = TextFileEncodings.GetBytes(content, encoding, path);
        EnsureParentDirectory(path);
        ClearReadOnly(path);
        File.WriteAllBytes(path, bytes);
    }

    public void WriteAllBytes(string path, byte[] content)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        EnsureParentDirectory(path);
        ClearReadOnly(path);
        File.WriteAllBytes(path, content);
    }

    public string ReadAllText(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return PlanInputText.Decode(File.ReadAllBytes(path));
    }

    /// <summary>
    /// Copie un fichier (destination = chemin complet du fichier) ou le contenu d'un dossier (destination = dossier cible,
    /// créé si besoin ; sous-dossiers seulement si <paramref name="recurse"/>).
    /// </summary>
    /// <exception cref="FileNotFoundException">La source n'existe pas.</exception>
    /// <exception cref="IOException">La destination est située dans le dossier source.</exception>
    public void Copy(string source, string destination, bool recurse, bool overwrite)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        if (File.Exists(source))
        {
            CopyFile(source, destination, overwrite);
            return;
        }

        if (!Directory.Exists(source))
        {
            throw new FileNotFoundException($"Source introuvable : {source}", source);
        }

        var sourceFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        var destinationFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        if (IsSameOrUnder(destinationFull, sourceFull))
        {
            throw new IOException($"La destination « {destination} » est située dans le dossier source « {source} ».");
        }

        CopyDirectory(sourceFull, destinationFull, recurse, overwrite);
    }

    /// <summary>Supprime un fichier ou un dossier (récursivement si <paramref name="recurse"/>) ; sans effet si le chemin est absent.</summary>
    /// <remarks>Un lien symbolique ou une jonction est supprimé lui-même, sans toucher à sa cible.</remarks>
    /// <exception cref="IOException">Dossier non vide sans <paramref name="recurse"/>, ou fichier verrouillé.</exception>
    public void Delete(string path, bool recurse)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var directory = new DirectoryInfo(path);
        if (directory.Exists)
        {
            if (FileTree.IsLink(directory))
            {
                DeleteDirectoryLink(directory.FullName);
                return;
            }

            if (recurse)
            {
                ClearReadOnlyTree(directory);
            }

            if ((directory.Attributes & FileAttributes.ReadOnly) != 0)
            {
                directory.Attributes &= ~FileAttributes.ReadOnly;
            }

            directory.Delete(recurse);
            return;
        }

        var file = new FileInfo(path);
        if (file.Exists)
        {
            if (!FileTree.IsLink(file))
            {
                ClearReadOnly(path);
            }

            File.Delete(path);
        }
        else if (file.LinkTarget is not null)
        {
            // Lien cassé.
            File.Delete(path);
        }
    }

    /// <summary>
    /// Fichiers du dossier correspondant au motif (<c>*</c> et <c>?</c>, insensible à la casse ; <c>*.*</c> = tous),
    /// chemins complets triés ; vide si le dossier est absent. Les dossiers liés (jonctions) ne sont pas parcourus.
    /// </summary>
    public IEnumerable<string> EnumerateFiles(string directory, string searchPattern, bool recurse)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        if (!Directory.Exists(directory))
        {
            return [];
        }

        return FileTree.Files(directory, string.IsNullOrEmpty(searchPattern) || searchPattern == "*.*" ? "*" : searchPattern, recurse);
    }

    /// <inheritdoc />
    /// <remarks>Un point d'analyse dont la cible est illisible est considéré comme un lien ; un chemin absent n'en est pas un.</remarks>
    public bool IsLink(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return FileTree.IsLink(path);
    }

    /// <inheritdoc />
    /// <remarks>Sans effet si le chemin est absent, est un fichier ou est lui-même un lien.</remarks>
    public string? DeleteLinks(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        return Directory.Exists(directory) && !IsLink(directory) ? DeleteLinks(new DirectoryInfo(directory)) : null;
    }

    /// <inheritdoc />
    public IDisposable? TryLock(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        EnsureParentDirectory(path);
        try
        {
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, bufferSize: 1, FileOptions.DeleteOnClose);
        }
        catch (IOException ex) when (ex.HResult is SharingViolation or WouldBlock)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public string? RestrictDirectory(string path, bool contents)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return OperatingSystem.IsWindows() && FolderRights.Restrict(path, contents) is { Length: > 0 } note ? note : null;
    }

    /// <inheritdoc />
    public IDisposable WriteHeldText(string path, string content, TextFileEncoding encoding)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(content);
        var bytes = TextFileEncodings.GetBytes(content, encoding, path);
        EnsureParentDirectory(path);

        // Fichier neuf : celui qu'un autre compte aurait préparé lui appartiendrait encore.
        Delete(path, recurse: false);
        using (var writer = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            writer.Write(bytes);
        }

        // Tant que ce descripteur est ouvert, ni le fichier ni ses dossiers ne peuvent être changés ou renommés.
        var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            var actual = new byte[bytes.Length];
            if (held.Length != bytes.Length || held.ReadAtLeast(actual, actual.Length, throwOnEndOfStream: false) != actual.Length || !actual.AsSpan().SequenceEqual(bytes))
            {
                throw new IOException($"Fichier modifié par un autre programme : {path}");
            }

            return held;
        }
        catch
        {
            held.Dispose();
            throw;
        }
    }

    /// <inheritdoc />
    public void WriteDurable(string path, string content)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(content);
        EnsureParentDirectory(path);
        var temporary = $"{path}.{Path.GetRandomFileName()}.tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(content));
                file.Flush(flushToDisk: true);
            }

            FileTree.Replace(temporary, path);
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }
    }

    /// <inheritdoc />
    public FileStamp? GetStamp(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                var file = new FileInfo(path);
                return new FileStamp(file.Length, Seconds(file.LastWriteTimeUtc));
            }

            if (!Directory.Exists(path))
            {
                return null;
            }

            var (bytes, modified, count) = (0L, DateTime.UnixEpoch, 0);
            foreach (var file in FileTree.Files(path, "*", recurse: true).Select(f => new FileInfo(f)))
            {
                (bytes, count) = (bytes + file.Length, count + 1);
                modified = file.LastWriteTimeUtc > modified ? file.LastWriteTimeUtc : modified;
            }

            return new FileStamp(bytes, Seconds(modified), count);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }

        static DateTimeOffset Seconds(DateTime utc) => DateTimeOffset.FromUnixTimeSeconds(new DateTimeOffset(utc).ToUnixTimeSeconds());
    }

    /// <inheritdoc />
    public void FlushVolume(string path)
    {
        try
        {
            // Volume entier : l'image montée est écrite par DISM, dont NTLike ne tient pas les fichiers.
            if (OperatingSystem.IsWindows() && Path.GetPathRoot(Path.GetFullPath(path)) is [var letter, ':', ..])
            {
                using var volume = File.OpenHandle($@"\\.\{letter}:", FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
                RandomAccess.FlushToDisk(volume);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // Sans droits sur le volume : le système écrira de lui-même.
        }
    }

    /// <inheritdoc />
    public Stream? OpenRead(string path) => File.Exists(path) ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20, FileOptions.SequentialScan) : null;

    private static string? DeleteLinks(DirectoryInfo directory)
    {
        var children = new List<DirectoryInfo>();
        try
        {
            foreach (var entry in directory.EnumerateFileSystemInfos("*", NoRecursion).ToList())
            {
                if ((entry.Attributes & FileAttributes.ReparsePoint) == 0)
                {
                    if (entry is DirectoryInfo child)
                    {
                        children.Add(child);
                    }
                }
                else if (entry is DirectoryInfo link)
                {
                    try
                    {
                        // Sans récursion : seul un lien (ou un dossier vide) peut être supprimé ainsi.
                        DeleteDirectoryLink(link.FullName);
                    }
                    catch (IOException ex) when (ex.HResult == DirectoryNotEmpty)
                    {
                        // Point d'analyse d'une autre nature (image montée, fichiers à la demande…) : dossier ordinaire.
                        children.Add(link);
                    }
                }
                else if (FileTree.IsLink(entry))
                {
                    File.Delete(entry.FullName);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return directory.FullName;
        }

        foreach (var child in children)
        {
            if (DeleteLinks(child) is { } refused)
            {
                return refused;
            }
        }

        return null;
    }

    private static void CopyFile(string source, string destination, bool overwrite)
    {
        if (Directory.Exists(destination))
        {
            throw new IOException($"La destination « {destination} » est un dossier : indiquer le chemin complet du fichier.");
        }

        if (File.Exists(destination))
        {
            if (!overwrite)
            {
                return;
            }

            CopyBeside([(source, destination)]);
            return;
        }

        EnsureParentDirectory(destination);
        File.Copy(source, destination, overwrite: true);
    }

    /// <summary>
    /// Remplace des fichiers sans jamais laisser une moitié de copie sous leur nom : tout est copié à côté, puis renommé.
    /// Une copie qui échoue (disque plein, partage coupé) laisse les anciens fichiers en place.
    /// </summary>
    private static void CopyBeside(IReadOnlyList<(string Source, string Target)> files)
    {
        var staged = new List<(string Beside, string Target)>(files.Count);
        try
        {
            foreach (var (source, target) in files)
            {
                if (FileTree.IsLink(new FileInfo(target)))
                {
                    // Un lien garde sa cible : c'est elle qui est écrite.
                    File.Copy(source, target, overwrite: true);
                    continue;
                }

                var beside = Beside(target);
                staged.Add((beside, target));
                ClearReadOnly(beside);
                File.Copy(source, beside, overwrite: true);
            }

            foreach (var (beside, target) in staged)
            {
                ClearReadOnly(target);
                File.Move(beside, target, overwrite: true);
            }
        }
        catch
        {
            foreach (var (beside, _) in staged)
            {
                try
                {
                    ClearReadOnly(beside);
                    File.Delete(beside);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // La copie suivante réécrit ce fichier.
                }
            }

            throw;
        }
    }

    /// <summary>Nom fixe : une copie coupée par une panne est réécrite par la suivante.</summary>
    private static string Beside(string target)
    {
        const string suffix = ".ntlike-copie";
        var name = Path.GetFileName(target);
        return Path.Combine(
            Path.GetDirectoryName(target)!,
            name.Length + suffix.Length <= 200 ? name + suffix : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(name)))[..32] + suffix);
    }

    private static void CopyDirectory(string source, string destination, bool recurse, bool overwrite)
    {
        // Un dossier déjà servi (partage de déploiement) change d'un coup : les morceaux d'une image vont ensemble.
        var merges = Directory.Exists(destination);
        Directory.CreateDirectory(destination);
        var replaced = new List<(string, string)>();
        foreach (var file in Directory.EnumerateFiles(source, "*", NoRecursion))
        {
            var target = Path.Combine(destination, Path.GetFileName(file));
            if (!merges)
            {
                File.Copy(file, target, overwrite: true);
            }
            else if (overwrite || !File.Exists(target))
            {
                replaced.Add((file, target));
            }
        }

        if (replaced.Exists(f => File.Exists(f.Item2)))
        {
            CopyBeside(replaced);
        }
        else
        {
            replaced.ForEach(f => File.Copy(f.Item1, f.Item2, overwrite: true));
        }

        if (!recurse)
        {
            return;
        }

        foreach (var subdirectory in Directory.EnumerateDirectories(source, "*", NoRecursion))
        {
            var info = new DirectoryInfo(subdirectory);
            if (FileTree.IsLink(info) || FileTree.IsVolumeFolder(info.Name))
            {
                // Les jonctions et liens de dossiers ne sont pas suivis.
                continue;
            }

            CopyDirectory(subdirectory, Path.Combine(destination, info.Name), recurse, overwrite);
        }
    }

    private static EnumerationOptions NoRecursion { get; } = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = false,
        AttributesToSkip = 0,
        ReturnSpecialDirectories = false,
    };

    private static void ClearReadOnlyTree(DirectoryInfo root)
    {
        foreach (var entry in root.EnumerateFileSystemInfos("*", NoRecursion))
        {
            if (FileTree.IsLink(entry))
            {
                // Ne jamais modifier la cible d'un lien.
                continue;
            }

            if ((entry.Attributes & FileAttributes.ReadOnly) != 0)
            {
                entry.Attributes &= ~FileAttributes.ReadOnly;
            }

            if (entry is DirectoryInfo child)
            {
                ClearReadOnlyTree(child);
            }
        }
    }

    private static void DeleteDirectoryLink(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            // RemoveDirectory supprime la jonction ou le lien, pas la cible.
            Directory.Delete(path, recursive: false);
        }
        else
        {
            // unlink : supprime le lien symbolique lui-même.
            File.Delete(path);
        }
    }

    private static void ClearReadOnly(string path)
    {
        var info = new FileInfo(path);
        if (info.Exists && (info.Attributes & FileAttributes.ReadOnly) != 0)
        {
            info.Attributes &= ~FileAttributes.ReadOnly;
        }
    }

    private static void EnsureParentDirectory(string path)
    {
        var parent = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(parent))
        {
            Directory.CreateDirectory(parent);
        }
    }

    private static bool IsSameOrUnder(string path, string root)
    {
        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return string.Equals(path, root, comparison)
               || path.StartsWith(root + Path.DirectorySeparatorChar, comparison)
               || path.StartsWith(root + Path.AltDirectorySeparatorChar, comparison);
    }
}
