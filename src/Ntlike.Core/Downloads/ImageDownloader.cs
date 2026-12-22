namespace Ntlike.Core.Downloads;

/// <summary>Réglages de <see cref="ImageDownloader"/>.</summary>
public sealed record ImageDownloaderOptions
{
    /// <summary>Prépare le support d'installation après un fichier <c>.esd</c>.</summary>
    public bool Prepare { get; init; } = true;

    /// <summary>Garde le fichier <c>.esd</c> après la préparation.</summary>
    public bool KeepEsd { get; init; }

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
        if (item.State == LibraryState.Incomplete)
        {
            entry = await DownloadAsync(library, entry, canPrepare, progress, cancellationToken).ConfigureAwait(false);
            item = library.Describe(entry);
        }

        if (item.State != LibraryState.ToPrepare || !canPrepare)
        {
            return item;
        }

        await PrepareAsync(library, entry, options, progress, cancellationToken).ConfigureAwait(false);
        return library.Describe(entry);
    }

    private async Task<LibraryEntry> DownloadAsync(
        ImageLibrary library,
        LibraryEntry entry,
        bool canPrepare,
        IProgress<DownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        var path = library.FilePath(entry);
        var result = await downloader.DownloadAsync(
            new DownloadRequest
            {
                Address = entry.Address,
                Destination = path,
                Size = entry.Size,
                Sha256 = entry.Sha256,
                Sha1 = entry.Sha1,
                AllowInsecure = entry.AllowInsecure,
                Language = entry.Image?.Language,
                ExtraSpace = entry.NeedsPreparation && canPrepare ? MediaPreparer.EstimateSpace(entry.Size ?? 0) : 0,
            },
            progress,
            cancellationToken).ConfigureAwait(false);

        var kind = Identify(path);
        if (kind == WindowsImageFileKind.EncryptedEsd)
        {
            File.Delete(path);
            throw new DownloadException(DownloadErrorKind.Encrypted, "Fichier chiffré par Microsoft : NTLike ne peut pas l'utiliser.");
        }

        if (kind == WindowsImageFileKind.Unknown && !result.IsVerified)
        {
            File.Delete(path);
            throw new DownloadException(DownloadErrorKind.NotAnImage, "Le fichier reçu n'est pas une image Windows.");
        }

        var needsPreparation = entry.NeedsPreparation;
        if (!needsPreparation && canPrepare && entry.Extension == ".esd" && kind == WindowsImageFileKind.Wim)
        {
            needsPreparation = await preparer.IsSetupMediaAsync(path, cancellationToken).ConfigureAwait(false);
        }

        entry = entry with
        {
            Size = result.Size,
            Sha256 = entry.Sha256 ?? result.Sha256,
            IsVerified = result.IsVerified,
            NeedsPreparation = needsPreparation,
        };
        library.Save(entry);
        return entry;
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
        await preparer.PrepareAsync(file, library.MediaPath(entry), steps, cancellationToken).ConfigureAwait(false);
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
