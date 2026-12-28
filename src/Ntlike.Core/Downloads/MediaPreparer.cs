using Ntlike.Core.Dism;
using Ntlike.Core.Imaging;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Downloads;

/// <summary>Avancement d'une préparation.</summary>
/// <param name="Percent">Pourcentage de l'ensemble (0 à 100).</param>
/// <param name="Step">Étape en cours.</param>
public sealed record PreparationProgress(double Percent, string Step);

/// <summary>
/// Transforme le fichier <c>.esd</c> de l'outil de création de support en dossier d'installation : fichiers du support (index 1),
/// <c>sources\boot.wim</c> (index 2 et 3), <c>sources\install.wim</c> (éditions).
/// </summary>
public sealed class MediaPreparer(IDismService dism)
{
    /// <summary>Extension du dossier en cours de préparation.</summary>
    public const string WorkExtension = ".preparation";

    /// <summary>Extension du dossier remplacé, le temps de le supprimer.</summary>
    internal const string ReplacedExtension = ".ancien" + WorkExtension;

    private const int FirstEditionIndex = 4;

    /// <summary>Place libre du disque d'un chemin ; null si elle est inconnue.</summary>
    internal Func<string, long?> FreeSpace { get; init; } = DiskSpace.Free;

    /// <summary>Place à prévoir pour préparer un fichier : <c>install.wim</c> est moins compressé que le <c>.esd</c>.</summary>
    public static long EstimateSpace(long esdSize) => esdSize + (esdSize / 2) + (1024L * 1024 * 1024);

    /// <summary>Indique si le fichier a la disposition d'un support d'installation.</summary>
    public async Task<bool> IsSetupMediaAsync(string esdFile, CancellationToken cancellationToken = default) =>
        IsSetupMedia(await ReadImagesAsync(esdFile, cancellationToken).ConfigureAwait(false));

    /// <summary>Prépare le support.</summary>
    /// <param name="esdFile">Fichier téléchargé.</param>
    /// <param name="mediaFolder">Dossier à créer ; il n'apparaît sous ce nom que complet.</param>
    /// <param name="progress">Avancement.</param>
    /// <param name="cancellationToken">Annulation ; le résultat partiel est supprimé.</param>
    /// <param name="replace">Remplace le dossier existant, une fois le nouveau complet.</param>
    /// <exception cref="DownloadException">Échec.</exception>
    public async Task PrepareAsync(
        string esdFile, string mediaFolder, IProgress<PreparationProgress>? progress = null, CancellationToken cancellationToken = default, bool replace = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(esdFile);
        ArgumentException.ThrowIfNullOrWhiteSpace(mediaFolder);
        mediaFolder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(mediaFolder));
        var work = mediaFolder + WorkExtension;
        var replaced = mediaFolder + ReplacedExtension;
        var source = Path.GetFullPath(esdFile);
        if (Path.GetDirectoryName(mediaFolder) is null)
        {
            throw new DownloadException(DownloadErrorKind.Preparation, "Choisissez un sous-dossier pour préparer le support.");
        }

        if (Contains(mediaFolder, source) || Contains(work, source) || Contains(replaced, source) || Contains(work + ".verrou", source))
        {
            throw new DownloadException(DownloadErrorKind.Preparation, "Déplacez le fichier source hors des chemins utilisés pour préparer le support.");
        }

        CheckDestination(mediaFolder, replace);
        using var turn = Lock(work);
        var started = false;
        try
        {
            progress?.Report(new PreparationProgress(0, "Lecture du fichier"));
            if (WindowsImageFile.Identify(esdFile) == WindowsImageFileKind.EncryptedEsd)
            {
                throw new DownloadException(DownloadErrorKind.Encrypted, "Fichier chiffré par Microsoft : NTLike ne peut pas l'utiliser.");
            }

            var images = await ReadImagesAsync(esdFile, cancellationToken).ConfigureAwait(false);
            if (!IsSetupMedia(images))
            {
                throw new DownloadException(DownloadErrorKind.Preparation, "Ce fichier ne contient pas de support d'installation Windows.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            FileTree.Delete(work);
            var sources = Path.Combine(work, "sources");
            var boot = Path.Combine(sources, "boot.wim");
            var install = Path.Combine(sources, "install.wim");
            Directory.CreateDirectory(work);
            started = true;

            var steps = new List<(string Name, string Arguments, double Weight)>
            {
                ("Fichiers du support", DismArgs.ApplyImage(esdFile, images[0].Index, work), images[0].SizeBytes),
                ("Démarrage (1 sur 2)", DismArgs.ExportImage(esdFile, images[1].Index, boot), images[1].SizeBytes),
                ("Démarrage (2 sur 2)", DismArgs.ExportImage(esdFile, images[2].Index, boot, bootable: true), images[2].SizeBytes * 0.3),
            };

            // Les éditions partagent presque tous leurs fichiers : la première fait l'essentiel du travail.
            var editions = images.Skip(FirstEditionIndex - 1).ToList();
            steps.AddRange(editions.Select((image, i) => (
                editions.Count == 1 ? "Éditions" : $"Éditions ({i + 1} sur {editions.Count})",
                DismArgs.ExportImage(esdFile, image.Index, install),
                image.SizeBytes * (i == 0 ? 1 : 0.05))));

            var total = steps.Sum(s => Math.Max(1, s.Weight));
            var done = 0d;
            for (var i = 0; i < steps.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (i == 1)
                {
                    PrepareSources(sources, boot, install);
                }

                var (name, arguments, rawWeight) = steps[i];
                var weight = Math.Max(1, rawWeight);
                var start = done;
                progress?.Report(new PreparationProgress(100 * start / total, name));
                var step = progress is null
                    ? null
                    : new StepProgress(p => progress.Report(new PreparationProgress(100 * (start + (weight * Math.Clamp(p, 0, 100) / 100)) / total, name)));
                await dism.RunAsync(arguments, step, null, cancellationToken).ConfigureAwait(false);
                done += weight;
            }

            if (new FileInfo(boot) is not { Exists: true, Length: > 0 } || new FileInfo(install) is not { Exists: true, Length: > 0 })
            {
                throw new DownloadException(DownloadErrorKind.Preparation, "La préparation n'a pas produit les fichiers attendus.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            Install(work, mediaFolder, replaced, replace);
            started = false;
            progress?.Report(new PreparationProgress(100, "Terminé"));
        }
        catch (Exception ex)
        {
            // Avant le nettoyage, qui libère la place.
            var isFull = ex is DismException dismFailure && (IsDiskFull(dismFailure) || FreeSpaceIsLow(mediaFolder));
            if (started)
            {
                TryDeleteFolder(work);
            }

            if (ex is DownloadException or OperationCanceledException)
            {
                throw;
            }

            throw ex switch
            {
                DismException when isFull => new DownloadException(DownloadErrorKind.DiskFull, "Le disque est plein : libérez de la place, puis relancez la préparation.", ex),
                DismException dismError => new DownloadException(
                    DownloadErrorKind.Preparation, "DISM n'a pas pu préparer l'image" + (dismError.ErrorCode is { } code ? $" ({code})." : "."), ex),
                IOException or UnauthorizedAccessException => new DownloadException(DownloadErrorKind.Disk, "Écriture impossible dans le dossier des images.", ex),
                _ => ex,
            };
        }
    }

    private static bool Contains(string folder, string path)
    {
        var relative = Path.GetRelativePath(folder, path);
        return !Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    private static void CheckDestination(string mediaFolder, bool replace)
    {
        if (!replace && Path.Exists(mediaFolder))
        {
            throw new DownloadException(DownloadErrorKind.Preparation, "Le dossier de l'image existe déjà.");
        }
    }

    /// <summary>Réserve le dossier de travail : la page et la ligne de commande peuvent préparer la même image.</summary>
    private static FileStream Lock(string work)
    {
        try
        {
            return new FileStream(work + ".verrou", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        }
        catch (IOException ex) when (ex.HResult is unchecked((int)0x80070020) or 11)
        {
            throw new DownloadException(DownloadErrorKind.InUse, "Cette image est déjà en préparation.", ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new DownloadException(DownloadErrorKind.Disk, "Écriture impossible dans le dossier des images.", ex);
        }
    }

    /// <summary>Donne son nom au support ; celui qu'il remplace revient en place si ce n'est pas possible.</summary>
    private static void Install(string work, string mediaFolder, string replaced, bool replace)
    {
        // Une autre préparation a pu terminer pendant les exports DISM.
        CheckDestination(mediaFolder, replace);
        var isReplacing = replace && Directory.Exists(mediaFolder);
        if (isReplacing)
        {
            FileTree.Delete(replaced);
            FileTree.Move(mediaFolder, replaced);
        }

        try
        {
            FileTree.Move(work, mediaFolder);
        }
        catch when (isReplacing)
        {
            FileTree.Move(replaced, mediaFolder);
            throw;
        }

        if (replace)
        {
            // Aussi l'ancien support d'un remplacement coupé entre ses deux renommages.
            TryDeleteFolder(replaced);
        }
    }

    private static void TryDeleteFolder(string folder)
    {
        try
        {
            FileTree.Delete(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Un fichier encore ouvert : la préparation suivante recommence par ce nettoyage.
        }
    }

    /// <summary>Retire les images que l'index 1 contiendrait déjà : l'export s'y ajouterait.</summary>
    private static void PrepareSources(string sources, params string[] files)
    {
        Directory.CreateDirectory(sources);
        foreach (var file in files.Where(File.Exists))
        {
            File.SetAttributes(file, FileAttributes.Normal);
            File.Delete(file);
        }
    }

    private static bool IsDiskFull(DismException error)
    {
        const uint DiskFull = 112;
        return DismErrors.Find(error.ErrorCode)?.Code == DiskFull || DismErrors.FindByExitCode(error.ExitCode)?.Code == DiskFull;
    }

    private bool FreeSpaceIsLow(string path) => FreeSpace(path) < 512L * 1024 * 1024;

    private static bool IsSetupMedia(IReadOnlyList<WimImageInfo> images) =>
        images.Count >= FirstEditionIndex && images[0].Name.Contains("Setup Media", StringComparison.OrdinalIgnoreCase);

    private async Task<IReadOnlyList<WimImageInfo>> ReadImagesAsync(string esdFile, CancellationToken cancellationToken)
    {
        try
        {
            return (await dism.GetImageInfoAsync(esdFile, cancellationToken).ConfigureAwait(false)).OrderBy(i => i.Index).ToList();
        }
        catch (DismException ex)
        {
            throw new DownloadException(DownloadErrorKind.Preparation, "DISM ne peut pas lire le fichier téléchargé.", ex);
        }
    }

    private sealed class StepProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
