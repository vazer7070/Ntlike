using Ntlike.Core.Drivers;

namespace Ntlike.Core.Inventory;

/// <summary>
/// Contenu réel d'une image montée, lu directement dans ses fichiers et ses ruches de registre, sans DISM et sans charger de
/// ruche. Lecture seule. Le premier argument est la racine de l'image (dossier de montage).
/// </summary>
public interface IImageInventory
{
    Task<IReadOnlyList<ImageServiceInfo>> GetServicesAsync(string imageRoot, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ImageTaskInfo>> GetTasksAsync(string imageRoot, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ImageSystemAppInfo>> GetSystemAppsAsync(string imageRoot, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ImageCbsPackageInfo>> GetPackagesAsync(string imageRoot, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ImageDriverInfo>> GetDriversAsync(string imageRoot, CancellationToken cancellationToken = default);

    /// <summary>Contenu d'un dossier de l'image (racine si vide), dossiers d'abord, triés par nom.</summary>
    Task<IReadOnlyList<ImageFileInfo>> ListFolderAsync(string imageRoot, string relativePath, CancellationToken cancellationToken = default);

    /// <summary>Taille d'un fichier ou d'un dossier de l'image, liens exclus.</summary>
    Task<long> MeasureAsync(string imageRoot, string relativePath, CancellationToken cancellationToken = default);

    /// <summary>Clé de registre « en ligne » lue dans les ruches de l'image ; null si elle n'existe pas.</summary>
    Task<OfflineRegistryKey?> ReadRegistryKeyAsync(string imageRoot, string key, CancellationToken cancellationToken = default);

    /// <summary>
    /// Texte désigné par une ressource de l'image (<c>@%SystemRoot%\System32\x.dll,-100</c>), dans sa langue ; null s'il est
    /// introuvable. Un texte ordinaire est rendu tel quel.
    /// </summary>
    Task<string?> ResolveTextAsync(string imageRoot, string text, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);

    /// <summary>
    /// Ce que l'image dit elle-même des besoins de ses éléments : services, programmes des tâches, manifestes des applications et des
    /// paquets. Lecture longue, à garder tant que l'image ne change pas.
    /// </summary>
    Task<ImageDependencyFacts> ReadDependenciesAsync(string imageRoot, CancellationToken cancellationToken = default) => Task.FromResult(new ImageDependencyFacts());

    /// <summary>Ruches présentes dans l'image et leur état.</summary>
    Task<IReadOnlyList<ImageHiveInfo>> GetHivesAsync(string imageRoot, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ImageHiveInfo>>([]);

    /// <summary>Base de pilotes de l'image : ses pilotes et les identifiants qu'ils reconnaissent ; null si elle n'en a pas.</summary>
    Task<DriverDatabase?> ReadDriverDatabaseAsync(string imageRoot, CancellationToken cancellationToken = default) => Task.FromResult<DriverDatabase?>(null);
}
