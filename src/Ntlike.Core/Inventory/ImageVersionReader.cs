using System.Globalization;

namespace Ntlike.Core.Inventory;

/// <summary>Build du Windows d'une image, d'après son registre : le fichier de l'image ne donne que celui de sa base (19041 pour 19045).</summary>
public static class ImageVersionReader
{
    private const string VersionKey = @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion";

    /// <summary>Lit <c>CurrentBuildNumber</c> ; null si la ruche ou la valeur manque.</summary>
    public static async Task<int?> ReadBuildAsync(IImageInventory inventory, string imageRoot, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        try
        {
            return BuildOf(await inventory.ReadRegistryKeyAsync(imageRoot, VersionKey, cancellationToken).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>Build écrit dans la clé de la version.</summary>
    internal static int? BuildOf(OfflineRegistryKey? version) =>
        int.TryParse(version?.Values.FirstOrDefault(v => "CurrentBuildNumber".Equals(v.Name, StringComparison.OrdinalIgnoreCase))?.Data?.ToString()?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var build) && build > 0
            ? build
            : null;
}
