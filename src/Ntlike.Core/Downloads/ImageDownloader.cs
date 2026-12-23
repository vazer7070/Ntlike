using System.Security.Cryptography;
using Ntlike.Core.Downloads.Linux;

namespace Ntlike.Core.Downloads;

/// <summary>Réglages de <see cref="ImageDownloader"/>.</summary>
public sealed record ImageDownloaderOptions
{
    /// <summary>Prépare le support d'installation après un fichier <c>.esd</c>.</summary>
    public bool Prepare { get; init; } = true;

    /// <summary>Garde le fichier <c>.esd</c> après la préparation.</summary>
    public bool KeepEsd { get; init; }

    /// <summary>Télécharge de nouveau une image présente ; l'ancienne reste jusqu'à ce que la nouvelle soit complète.</summary>
    public bool Replace { get; init; }

    /// <summary>Garde l'extension demandée, même si le contenu en appelle une autre.</summary>
    public bool KeepExtension { get; init; }

    /// <summary>
    /// Raison, en une phrase, qui empêche la préparation sur ce poste (hors de Windows, sans droits d'administrateur) ; null si elle
    /// est possible.
    /// </summary>
    public Func<string?> PreparationBlocker { get; init; } = static () =>
        !OperatingSystem.IsWindows() ? "La préparation demande Windows."
        : !Environment.IsPrivilegedProcess ? "La préparation demande les droits d'administrateur."
        : null;

    /// <summary>Place libre du disque d'un chemin ; null si elle est inconnue.</summary>
    public Func<string, long?> FreeSpace { get; init; } = DiskSpace.Free;
}

/// <summary>Télécharge, vérifie, prépare et range une image de la bibliothèque.</summary>
public sealed class ImageDownloader(FileDownloader downloader, MediaPreparer preparer)
{
    /// <summary>
    /// Mène une entrée jusqu'à son dernier état possible : <see cref="LibraryState.Ready"/>, ou <see cref="LibraryState.ToPrepare"/> si
    /// ce poste ne peut pas la préparer. Relancer reprend là où on s'était arrêté.
    /// </summary>
    /// <param name="library">Bibliothèque.</param>
    /// <param name="entry">Entrée créée par <c>ImageLibrary.Add</c>.</param>
    /// <param name="options">Réglages ; null = valeurs par défaut.</param>
    /// <param name="progress">Avancement.</param>
    /// <param name="cancellationToken">Mise en pause : ce qui est reçu est gardé, une préparation en cours est annulée.</param>
    /// <exception cref="DownloadException">Échec, avec un message affichable.</exception>
    public async Task<LibraryItem> RunAsync(
        ImageLibrary library,
        LibraryEntry entry,
        ImageDownloaderOptions? options = null,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(entry);
        options ??= new ImageDownloaderOptions();
        var canPrepare = options.Prepare && options.PreparationBlocker() is null;
        var item = library.Describe(entry);
        if (item.State == LibraryState.Incomplete || options.Replace)
        {
            entry = await DownloadAsync(library, entry, options, canPrepare, progress, cancellationToken).ConfigureAwait(false);
            item = library.Describe(entry);
        }

        if (item.State != LibraryState.ToPrepare || !canPrepare)
        {
            return item;
        }

        await PrepareAsync(library, entry, options, progress, cancellationToken).ConfigureAwait(false);
        return library.Describe(library.Find(entry.Name) ?? entry);
    }

    /// <summary>
    /// Donne la nouvelle adresse au téléchargement inachevé du même fichier, quand un lien à durée limitée a été renouvelé : <c>ImageLibrary.Add</c>
    /// rend alors cette entrée, qui reprend. Sans certitude (chemin, marque de version et taille identiques), rien ne change.
    /// </summary>
    /// <param name="library">Bibliothèque.</param>
    /// <param name="address">Nouvelle adresse.</param>
    /// <param name="sha256">Empreinte attendue, facultative.</param>
    /// <param name="allowInsecure">Accepte une adresse http sans empreinte.</param>
    /// <param name="isBusy">Entrée à laisser : elle est en cours.</param>
    /// <param name="cancellationToken">Annulation.</param>
    public async Task RenewAsync(
        ImageLibrary library, string address, string? sha256, bool allowInsecure, Func<LibraryEntry, bool>? isBusy = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(address);
        var hash = string.IsNullOrWhiteSpace(sha256) ? null : sha256.Trim().ToLowerInvariant();
        var source = address.Trim().Trim('"');
        foreach (var entry in library.FindRenewable(source, hash))
        {
            if (isBusy?.Invoke(entry) == true)
            {
                continue;
            }

            var request = new DownloadRequest { Address = source, Destination = library.FilePath(entry), Checksum = hash, AllowInsecure = allowInsecure };
            if (await downloader.CanContinueAsync(request, cancellationToken).ConfigureAwait(false))
            {
                library.Save(entry with { Address = source, AllowInsecure = allowInsecure });
                return;
            }
        }
    }

    /// <summary>Compare un fichier présent à l'image demandée ; null s'il est différent ou si aucune empreinte n'est connue.</summary>
    public static async Task<LibraryEntry?> CheckAsync(string path, LibraryEntry entry, IProgress<DownloadProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.Expected is not { } expected)
        {
            return null;
        }

        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.Asynchronous | FileOptions.SequentialScan);
            var size = stream.Length;
            if (entry.Size is { } published && published != size)
            {
                return null;
            }

            using var hash = IncrementalHash.CreateHash(FileChecksum.AlgorithmOf(expected) ?? HashAlgorithmName.SHA256);
            var buffer = new byte[1024 * 1024];
            var done = 0L;
            var shown = 0L;
            for (int read; (read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0;)
            {
                hash.AppendData(buffer, 0, read);
                done += read;
                if (done == size || done - shown >= size / 100)
                {
                    shown = done;
                    progress?.Report(new DownloadProgress(DownloadStage.Verify, done, size));
                }
            }

            var actual = Convert.ToHexStringLower(hash.GetHashAndReset());
            return actual.Equals(expected.Trim(), StringComparison.OrdinalIgnoreCase)
                ? entry with { ReceivedSize = size, ReceivedSha256 = entry.Sha256 is null ? null : actual, IsVerified = true }
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new DownloadException(DownloadErrorKind.Disk, "Lecture impossible du fichier présent.", ex);
        }
    }

    private async Task<LibraryEntry> DownloadAsync(
        ImageLibrary library,
        LibraryEntry entry,
        ImageDownloaderOptions options,
        bool canPrepare,
        IProgress<DownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        var previous = library.FilePath(entry);
        var result = await downloader.DownloadAsync(
            new DownloadRequest
            {
                Address = entry.Address,
                Destination = previous,
                Size = entry.Size,
                Sha256 = entry.Sha256,
                Sha1 = entry.Sha1,
                Checksum = entry.Checksum,
                IsMirrored = entry.Linux is not null,
                AllowInsecure = entry.AllowInsecure,
                Language = entry.Image?.Language,
                ExtraSpace = entry.NeedsPreparation && canPrepare ? MediaPreparer.EstimateSpace(entry.Size ?? 0) : 0,
                Place = (partial, received) => library.FilePath(entry = Accept(library, entry, partial, received, options.KeepExtension)),
            },
            progress,
            cancellationToken).ConfigureAwait(false);

        if (result.Path != previous)
        {
            // Remplacée par un fichier d'une autre nature.
            TryDelete(previous);
        }

        entry = entry with
        {
            ReceivedSize = result.Size,
            ReceivedSha256 = result.Sha256,
            IsVerified = result.IsVerified,
            IsMediaOutdated = entry.NeedsPreparation && ImageLibrary.IsMedia(library.MediaPath(entry)),
        };
        library.Save(entry);
        if (!entry.NeedsPreparation && canPrepare && entry.Extension == ".esd" && Identify(result.Path) == WindowsImageFileKind.Wim
            && await preparer.IsSetupMediaAsync(result.Path, cancellationToken).ConfigureAwait(false))
        {
            library.Save(entry = entry with { NeedsPreparation = true });
        }

        return entry;
    }

    /// <summary>Contrôle le contenu reçu, encore sous son nom provisoire ; pour une adresse personnelle, l'extension suit ce contenu.</summary>
    private static LibraryEntry Accept(ImageLibrary library, LibraryEntry entry, string partial, DownloadResult received, bool keepExtension)
    {
        var kind = Identify(partial);
        if (kind == WindowsImageFileKind.EncryptedEsd)
        {
            throw new DownloadException(DownloadErrorKind.Encrypted, "Fichier chiffré par Microsoft : NTLike ne peut pas l'utiliser.");
        }

        var linux = kind == WindowsImageFileKind.Unknown ? ReadLinuxExtension(partial) : null;
        if (kind == WindowsImageFileKind.Unknown && linux is null && !received.IsVerified)
        {
            throw new DownloadException(DownloadErrorKind.NotAnImage, "Le fichier reçu n'est pas une image.");
        }

        try
        {
            if (entry is { Image: null, Linux: null } && !keepExtension && ExtensionOf(partial, entry.Extension, received.FileName, linux) is var extension && extension != entry.Extension)
            {
                entry = library.Retype(entry, extension);
            }

            var path = library.FilePath(entry);
            if (File.Exists(path))
            {
                File.SetAttributes(path, FileAttributes.Normal);
            }

            return entry;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new DownloadException(DownloadErrorKind.Disk, "Écriture impossible dans le dossier des images.", ex);
        }
    }

    /// <summary>L'extension déclarée reste si le contenu lui convient ; sinon celle du nom donné par le serveur, puis celle du contenu.</summary>
    private static string ExtensionOf(string partial, string declared, string serverName, string? linux) =>
        linux is null ? WindowsImageFile.ExtensionOf(partial, declared, serverName)
        : declared != ".iso" && LinuxFileNames.IsImage("image" + declared) ? declared
        : LinuxFileNames.IsImage(serverName) && LinuxFileNames.ExtensionOf(serverName) is not ".iso" and var named ? named
        : linux;

    private static string? ReadLinuxExtension(string path)
    {
        try
        {
            return LinuxFileNames.ExtensionOfContent(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new DownloadException(DownloadErrorKind.Disk, "Lecture impossible du fichier reçu.", ex);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Ancien fichier encore utilisé : il reste, sans description.
        }
    }

    private async Task PrepareAsync(
        ImageLibrary library,
        LibraryEntry entry,
        ImageDownloaderOptions options,
        IProgress<DownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        var file = library.FilePath(entry);
        var size = new FileInfo(file).Length;
        var needed = MediaPreparer.EstimateSpace(size);
        if (options.FreeSpace(file) is { } free && free < needed)
        {
            throw new DownloadException(
                DownloadErrorKind.DiskFull, $"Place insuffisante : la préparation demande {DownloadText.Size(needed)}, il reste {DownloadText.Size(free)}.");
        }

        var steps = progress is null ? null : new PreparationRelay(progress);
        await preparer.PrepareAsync(file, library.MediaPath(entry), steps, cancellationToken, entry.IsMediaOutdated).ConfigureAwait(false);
        if (entry.IsMediaOutdated)
        {
            library.Save(entry with { IsMediaOutdated = false });
        }

        if (!options.KeepEsd)
        {
            try
            {
                File.Delete(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // L'image est prête ; le fichier part avec elle à la suppression.
            }
        }
    }

    private static WindowsImageFileKind Identify(string path)
    {
        try
        {
            return WindowsImageFile.Identify(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new DownloadException(DownloadErrorKind.Disk, "Lecture impossible du fichier reçu.", ex);
        }
    }

    private sealed class PreparationRelay(IProgress<DownloadProgress> target) : IProgress<PreparationProgress>
    {
        public void Report(PreparationProgress value) =>
            target.Report(new DownloadProgress(DownloadStage.Prepare, 0, null) { StagePercent = value.Percent, Notice = null });
    }
}
