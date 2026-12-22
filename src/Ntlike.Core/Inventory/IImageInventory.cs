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
}
