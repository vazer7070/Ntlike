using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;

namespace Ntlike.Core.Drivers;

/// <summary>Pilotes d'une image montée et Windows auquel ils s'adressent.</summary>
public sealed record ImageDrivers(DriverDatabase Database, DriverPlatform Platform)
{
    /// <summary>Lit une image montée, ou un Windows en cours ; null si elle n'a pas de base de pilotes.</summary>
    /// <exception cref="IOException">Ruche illisible.</exception>
    public static async Task<ImageDrivers?> ReadAsync(IImageInventory inventory, string imageRoot, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        if (await inventory.ReadDriverDatabaseAsync(imageRoot, cancellationToken).ConfigureAwait(false) is not { } database)
        {
            return null;
        }

        var version = await inventory.ReadRegistryKeyAsync(imageRoot, @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion", cancellationToken).ConfigureAwait(false);
        var system = await inventory.ReadRegistryKeyAsync(imageRoot, @"HKLM\SYSTEM\CurrentControlSet\Control\Session Manager\Environment", cancellationToken).ConfigureAwait(false);
        var architecture = Downloads.ImageArchitectures.Parse(Text(system, "PROCESSOR_ARCHITECTURE")) ?? ImageArchitecture.Unknown;
        int? build = int.TryParse(Text(version, "CurrentBuildNumber"), System.Globalization.CultureInfo.InvariantCulture, out var number) ? number : null;
        return new ImageDrivers(database, DriverPlatform.Of(architecture, build, Text(version, "InstallationType")?.StartsWith("Server", StringComparison.OrdinalIgnoreCase) == true));
    }

    private static string? Text(OfflineRegistryKey? key, string name) => key?.Values.FirstOrDefault(v => name.Equals(v.Name, StringComparison.OrdinalIgnoreCase))?.Data?.ToString()?.Trim();
}
