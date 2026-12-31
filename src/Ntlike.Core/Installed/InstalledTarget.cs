using System.Globalization;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;
using Ntlike.Core.Languages;
using Ntlike.Core.Registry;

namespace Ntlike.Core.Installed;

/// <summary>Un Windows installé : celui de cet ordinateur, ou celui d'un autre volume.</summary>
public sealed record InstalledWindows
{
    /// <summary>Racine du volume (<c>C:\</c>, <c>E:\</c>).</summary>
    public required string Root { get; init; }

    /// <summary>Vrai pour le Windows démarré.</summary>
    public bool Online { get; init; }

    /// <summary>Nom de l'ordinateur, tel que son registre le donne.</summary>
    public string Computer { get; init; } = string.Empty;

    public string EditionId { get; init; } = string.Empty;

    /// <summary>« 25H2 ».</summary>
    public string Release { get; init; } = string.Empty;

    public int Build { get; init; }

    /// <summary>UBR.</summary>
    public int Revision { get; init; }

    public string InstallationType { get; init; } = string.Empty;

    /// <summary>Langue d'installation, « fr-FR » ; vide si le registre ne la donne pas.</summary>
    public string Language { get; init; } = string.Empty;

    /// <summary>Langue d'interface réglée pour le système ; vide si c'est celle de l'installation.</summary>
    public string DisplayLanguage { get; init; } = string.Empty;

    /// <summary>Langues dont l'interface est installée ; vide si elles n'ont pas été lues.</summary>
    public IReadOnlyList<string> Languages { get; init; } = [];

    public bool IsServer => InstallationType.StartsWith("Server", StringComparison.OrdinalIgnoreCase);

    public ImageArchitecture Architecture { get; init; } = ImageArchitecture.Amd64;

    public string Version => $"{Build.ToString(CultureInfo.InvariantCulture)}.{Revision.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>« PC-12 — Professional 25H2 (26200.6584) ».</summary>
    public string Label => $"{Computer} — {EditionId}{(Release.Length == 0 ? string.Empty : " " + Release)} ({Version})";

    /// <summary>Même description que celle d'une édition, pour les catalogues et les planificateurs.</summary>
    public WimImageInfo ToImageInfo() => new()
    {
        Index = 1,
        Name = Computer,
        Architecture = Architecture,
        Build = Build,
        InstalledBuild = Build,
        ServicePackBuild = Revision,
        Version = $"10.0.{Version}",
        EditionId = EditionId,
        InstallationType = InstallationType,
        ProductType = IsServer ? "ServerNT" : "WinNT",
        Languages = [.. new[] { Language }.Concat(Languages).Where(l => l.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)],
        DefaultLanguage = Language.Length == 0 ? null : Language,
    };
}

/// <summary>Lit l'identité d'un Windows installé, sans rien y écrire.</summary>
public static class InstalledWindowsReader
{
    private const string VersionKey = @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion";
    private const string NameKey = @"HKLM\SYSTEM\CurrentControlSet\Control\ComputerName\ComputerName";
    private const string EnvironmentKey = @"HKLM\SYSTEM\CurrentControlSet\Control\Session Manager\Environment";
    private const string LanguageKey = @"HKLM\SYSTEM\CurrentControlSet\Control\Nls\Language";
    private const string InterfaceKey = @"HKLM\SYSTEM\CurrentControlSet\Control\MUI\UILanguages";
    private const string DisplayKey = @"HKLM\SYSTEM\CurrentControlSet\Control\MUI\Settings";

    /// <summary>Le Windows démarré.</summary>
    /// <exception cref="PlatformNotSupportedException">NTLike ne fonctionne pas sous Windows.</exception>
    public static InstalledWindows ReadThisComputer(IRegistryEditor registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        if (!registry.IsAvailable)
        {
            throw new PlatformNotSupportedException("Cet ordinateur n'a pas de Windows à lire.");
        }

        var root = Path.GetPathRoot(Environment.SystemDirectory);
        return Create(string.IsNullOrEmpty(root) ? @"C:\" : root, online: true, (key, name) => registry.ReadString(key, name) ?? registry.ReadDword(key, name)?.ToString(CultureInfo.InvariantCulture) ?? registry.ReadStrings(key, name).FirstOrDefault(), registry.GetSubKeyNames(InterfaceKey));
    }

    /// <summary>Un Windows éteint, sur un autre volume.</summary>
    /// <exception cref="FileNotFoundException">Pas de Windows à cet endroit.</exception>
    public static async Task<InstalledWindows> ReadFolderAsync(string root, IImageInventory inventory, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentNullException.ThrowIfNull(inventory);
        var keys = new Dictionary<string, OfflineRegistryKey?>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in new[] { VersionKey, NameKey, EnvironmentKey, LanguageKey, InterfaceKey, DisplayKey })
        {
            keys[key] = await inventory.ReadRegistryKeyAsync(root, key, cancellationToken).ConfigureAwait(false);
        }

        if (keys[VersionKey] is null)
        {
            throw new FileNotFoundException($"Pas de Windows dans {root}");
        }

        return Create(root, online: false, (key, name) => keys[key]?.Values.FirstOrDefault(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase))?.Data, keys[InterfaceKey]?.SubKeys ?? []);
    }

    private static InstalledWindows Create(string root, bool online, Func<string, string, string?> read, IReadOnlyList<string> languages)
    {
        int Number(string name)
        {
            var text = read(VersionKey, name)?.Trim() ?? string.Empty;
            var hexadecimal = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
            return int.TryParse(hexadecimal ? text[2..] : text, hexadecimal ? NumberStyles.HexNumber : NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : 0;
        }

        return new InstalledWindows
        {
            Root = root.EndsWith('\\') || root.EndsWith('/') ? root : root + "\\",
            Online = online,
            Computer = read(NameKey, "ComputerName")?.Trim() ?? string.Empty,
            EditionId = read(VersionKey, "EditionID")?.Trim() ?? string.Empty,
            Release = read(VersionKey, "DisplayVersion")?.Trim() ?? read(VersionKey, "ReleaseId")?.Trim() ?? string.Empty,
            Build = Number("CurrentBuildNumber"),
            Revision = Number("UBR"),
            InstallationType = read(VersionKey, "InstallationType")?.Trim() ?? string.Empty,
            Language = LanguageOf(read(LanguageKey, "InstallLanguage")),
            DisplayLanguage = read(DisplayKey, "PreferredUILanguages")?.Split('\n')[0].Trim() ?? string.Empty,
            Languages = [.. languages.Select(LanguageCatalog.Normalize)],
            Architecture = read(EnvironmentKey, "PROCESSOR_ARCHITECTURE")?.Trim().ToUpperInvariant() switch
            {
                "X86" => ImageArchitecture.X86,
                "ARM64" => ImageArchitecture.Arm64,
                _ => ImageArchitecture.Amd64,
            },
        };
    }

    /// <summary>« 040C » → « fr-FR ».</summary>
    private static string LanguageOf(string? identifier)
    {
        if (!int.TryParse(identifier?.Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var lcid) || lcid is 0 or 0x1000)
        {
            return string.Empty;
        }

        try
        {
            return CultureInfo.GetCultureInfo(lcid).Name;
        }
        catch (CultureNotFoundException)
        {
            return string.Empty;
        }
    }
}
