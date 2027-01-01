namespace Ntlike.Core.Imaging;

/// <summary>
/// Requêtes et opérations interactives sur les images via dism.exe (exécuté avec <c>/English</c>, sortie analysée).
/// Utilisé par l'interface (listes du contenu de l'image), la CLI et l'exécuteur de plan (actions dynamiques).
/// </summary>
public interface IDismService
{
    /// <summary>Le même service, dont les programmes n'ont que ces processeurs ; null : tous.</summary>
    IDismService WithProcessors(int? processors) => this;

    /// <summary>Résumé de toutes les éditions d'un fichier WIM/ESD/SWM.</summary>
    Task<IReadOnlyList<WimImageInfo>> GetImageInfoAsync(string imageFile, CancellationToken cancellationToken = default);

    /// <summary>Détails d'une édition (architecture, version, langues...).</summary>
    Task<WimImageInfo> GetImageInfoAsync(string imageFile, int index, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<MountedImageInfo>> GetMountedImagesAsync(CancellationToken cancellationToken = default);

    Task MountAsync(string imageFile, int index, string mountDirectory, bool readOnly, IProgress<double>? progress = null, CancellationToken cancellationToken = default);

    Task UnmountAsync(string mountDirectory, bool commit, IProgress<double>? progress = null, CancellationToken cancellationToken = default);

    Task CommitAsync(string mountDirectory, IProgress<double>? progress = null, CancellationToken cancellationToken = default);

    Task RemountAsync(string mountDirectory, CancellationToken cancellationToken = default);

    Task CleanupMountpointsAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AppxPackageInfo>> GetProvisionedAppxAsync(DismImageRef image, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CapabilityInfo>> GetCapabilitiesAsync(DismImageRef image, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<FeatureInfo>> GetFeaturesAsync(DismImageRef image, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PackageInfo>> GetPackagesAsync(DismImageRef image, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DriverInfo>> GetDriversAsync(DismImageRef image, bool includeInbox = false, CancellationToken cancellationToken = default);

    /// <summary>
    /// Exécute dism.exe avec les arguments donnés (sans <c>/English</c>, ajouté automatiquement).
    /// Lève <see cref="DismException"/> si le code de sortie n'est pas un succès (0 ou 3010, et 1641 avec <c>/Online</c>).
    /// </summary>
    Task<DismRunResult> RunAsync(string arguments, IProgress<double>? progress = null, IProgress<string>? output = null, CancellationToken cancellationToken = default);
}

/// <summary>Résultat brut d'une exécution de dism.exe.</summary>
public sealed record DismRunResult(int ExitCode, string Output)
{
    /// <summary>Redémarrage nécessaire (3010) ou déjà lancé (1641, commandes <c>/Online</c>).</summary>
    public bool RebootRequired => ExitCode is 3010 or 1641;
}

/// <summary>Échec d'une commande DISM, avec explication en français lorsque le code est connu.</summary>
public sealed class DismException : Exception
{
    public DismException(string message, int exitCode, string? errorCode, string output, string? explanation = null)
        : base(message)
    {
        ExitCode = exitCode;
        ErrorCode = errorCode;
        Output = output;
        Explanation = explanation;
    }

    public int ExitCode { get; }

    /// <summary>Code d'erreur affiché par DISM (ex. <c>0x800f081f</c>), si présent.</summary>
    public string? ErrorCode { get; }

    public string Output { get; }

    /// <summary>Explication et piste de résolution (français).</summary>
    public string? Explanation { get; }
}
