using Ntlike.Core.Components;
using Ntlike.Core.Inventory;
using Ntlike.Core.Utilities;

namespace Ntlike.App.Services.Remove;

/// <summary>Éléments de l'image désignés par une entrée de <c>components.removePaths</c>.</summary>
public sealed class ImagePathMatcher
{
    private readonly IImageInventory _inventory;

    public ImagePathMatcher(IImageInventory inventory)
    {
        _inventory = inventory ?? throw new ArgumentNullException(nameof(inventory));
    }

    /// <summary>Fichiers et dossiers désignés ; aucun si le chemin est mal formé, absent ou illisible.</summary>
    public async Task<IReadOnlyList<ImageFileInfo>> MatchAsync(string imageRoot, string pattern, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imageRoot);
        if (Relative(pattern) is not { Length: > 0 } path)
        {
            return [];
        }

        try
        {
            var name = WinPath.GetFileName(path);
            return (await _inventory.ListFolderAsync(imageRoot, ParentOf(path), cancellationToken)).Where(f => Wildcard.IsMatch(f.Name, name)).ToList();
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        {
            return [];
        }
    }

    /// <summary>Taille de ce qu'une entrée désigne, ou null si rien n'est trouvé.</summary>
    public async Task<long?> MeasureAsync(string imageRoot, string pattern, CancellationToken cancellationToken)
    {
        long? total = null;
        foreach (var item in await MatchAsync(imageRoot, pattern, cancellationToken))
        {
            total = (total ?? 0) + (item is { IsDirectory: true, IsLink: false }
                ? await MeasureFolderAsync(imageRoot, item.RelativePath, cancellationToken) ?? 0
                : item.SizeBytes ?? 0);
        }

        return total;
    }

    /// <summary>Taille d'un dossier, ou null s'il est illisible.</summary>
    public async Task<long?> MeasureFolderAsync(string imageRoot, string relativePath, CancellationToken cancellationToken)
    {
        try
        {
            return await _inventory.MeasureAsync(imageRoot, relativePath, cancellationToken);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        {
            return null;
        }
    }

    /// <summary>Chemin relatif à l'image, sans <c>\</c> de bord ; null s'il est mal formé.</summary>
    public static string? Relative(string? path) => ImagePathGuard.Check(path).RelativePath;

    /// <summary>Dossier parent, vide pour la racine de l'image.</summary>
    public static string ParentOf(string relativePath)
    {
        ArgumentNullException.ThrowIfNull(relativePath);
        var index = relativePath.LastIndexOf('\\');
        return index < 0 ? string.Empty : relativePath[..index];
    }
}
