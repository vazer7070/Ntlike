using System.Security;

namespace Ntlike.Core.Downloads.Drivers;

/// <summary>Ce que le firmware d'un ordinateur annonce.</summary>
/// <param name="Manufacturer">Constructeur.</param>
/// <param name="Model">Modèle ; pour Lenovo, le type de machine (<c>21ML0010FR</c>).</param>
/// <param name="Identifiers">SKU du système et produit de la carte mère.</param>
/// <param name="Name">Nom commercial, quand il diffère du modèle (Lenovo).</param>
public sealed record ComputerIdentity(string Manufacturer, string Model, IReadOnlyList<string> Identifiers, string? Name = null)
{
    /// <summary>Nom à montrer.</summary>
    public string Display => Name ?? Model;

    public DriverPackQuery ToQuery() => new() { Manufacturer = Manufacturer, Model = Model, Identifiers = Identifiers };

    /// <summary>Construit l'identité à partir des valeurs du firmware ; null sans modèle.</summary>
    internal static ComputerIdentity? From(string? manufacturer, string? product, string? version, string? sku, string? board)
    {
        static string Clean(string? value) => value?.Trim() ?? string.Empty;
        if (Clean(product).Length == 0)
        {
            return null;
        }

        var isLenovo = DriverPackSources.Default.Find(manufacturer)?.Name == "Lenovo";
        return new ComputerIdentity(
            Clean(manufacturer),
            Clean(product),
            new[] { Clean(sku), Clean(board) }.Where(i => i.Length is > 0 and <= 10).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            isLenovo && Clean(version).Length > 0 ? Clean(version) : null);
    }
}

/// <summary>Lit l'identité de cet ordinateur (remplaçable dans les tests).</summary>
public interface IComputerIdentityReader
{
    /// <summary>Identité ; null si elle est inconnue.</summary>
    ComputerIdentity? Read();
}

/// <summary>Identité que Windows copie du SMBIOS dans le registre au démarrage.</summary>
public sealed class ComputerIdentityReader : IComputerIdentityReader
{
    /// <inheritdoc />
    public ComputerIdentity? Read()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
            string? Value(string name) => OperatingSystem.IsWindows() ? key?.GetValue(name) as string : null;
            return ComputerIdentity.From(Value("SystemManufacturer"), Value("SystemProductName"), Value("SystemVersion"), Value("SystemSKU"), Value("BaseBoardProduct"));
        }
        catch (Exception ex) when (ex is SecurityException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
