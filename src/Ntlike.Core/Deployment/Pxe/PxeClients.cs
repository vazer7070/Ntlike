using Ntlike.Core.Presets;

namespace Ntlike.Core.Deployment.Pxe;

/// <summary>Type de poste qui démarre par le réseau, d'après l'architecture qu'il annonce (option DHCP 93).</summary>
public enum PxeClientKind
{
    Bios,
    UefiX86,
    UefiX64,
    UefiArm64,

    /// <summary>iPXE déjà chargé (classe d'utilisateur <c>iPXE</c>) : seconde étape.</summary>
    Ipxe,
}

/// <summary>Architectures annoncées par un type de poste.</summary>
/// <param name="Kind">Type de poste.</param>
/// <param name="Name">Libellé.</param>
/// <param name="Tag">Nom court des classes et des étiquettes générées.</param>
/// <param name="Architectures">Valeurs de l'option 93 en démarrage PXE.</param>
/// <param name="HttpArchitecture">Valeur de l'option 93 en démarrage HTTP, ou null.</param>
public sealed record PxeClientType(PxeClientKind Kind, string Name, string Tag, IReadOnlyList<int> Architectures, int? HttpArchitecture)
{
    /// <summary>Types de poste pris en charge, hors iPXE.</summary>
    public static IReadOnlyList<PxeClientType> All { get; } =
    [
        new(PxeClientKind.Bios, "BIOS", "bios", [0], null),
        new(PxeClientKind.UefiX86, "UEFI 32 bits", "uefi32", [6, 2], 15),
        new(PxeClientKind.UefiX64, "UEFI x64", "uefi64", [7, 8, 9], 16),
        new(PxeClientKind.UefiArm64, "UEFI ARM64", "arm64", [11], 19),
    ];

    /// <summary>Type qui annonce cette architecture, ou null.</summary>
    public static PxeClientType? FromArchitecture(int architecture) =>
        All.FirstOrDefault(t => t.Architectures.Contains(architecture) || t.HttpArchitecture == architecture);

    /// <summary>Début de l'option 60 d'un poste PXE : <c>PXEClient:Arch:00007</c>.</summary>
    public static string VendorClass(int architecture, bool http = false) =>
        $"{(http ? "HTTPClient" : "PXEClient")}:Arch:{architecture.ToString("D5", System.Globalization.CultureInfo.InvariantCulture)}";
}

/// <summary>Fichiers de démarrage de chaque type de poste ; null = type non proposé.</summary>
public sealed record PxeBootFiles(string? Bios, string? UefiX86, string? UefiX64, string? UefiArm64, string? Ipxe)
{
    /// <summary>Fichier BIOS de FOG.</summary>
    public const string FogBios = "undionly.kkpxe";

    /// <summary>Fichier UEFI x64 de FOG : shim signé, Secure Boot compris.</summary>
    public const string FogUefiX64 = "secureboot/snponly-shimx64.efi";

    /// <summary>Fichier UEFI ARM64 de FOG : shim signé, Secure Boot compris.</summary>
    public const string FogUefiArm64 = "secureboot/arm64-efi/snponly-shimaa64.efi";

    /// <summary>Script de seconde étape de FOG.</summary>
    public const string FogIpxe = "default.ipxe";

    /// <summary>
    /// Autres fichiers que FOG peut publier, par type : sans Secure Boot, chaîne signée par le serveur (HTTPS avec une autorité
    /// privée), pilotes réseau d'iPXE.
    /// </summary>
    public static IReadOnlyList<string> FogAlternatives(PxeClientKind kind) => kind switch
    {
        PxeClientKind.Bios => ["undionly.kkpxe", "undionly.kpxe", "undionly.pxe", "ipxe.pxe", "10secdelay/undionly.kkpxe"],
        PxeClientKind.UefiX86 => ["i386-efi/snponly.efi", "i386-efi/ipxe.efi"],
        PxeClientKind.UefiX64 => [FogUefiX64, "secureboot-local/snponly-shimx64.efi", "snponly.efi", "secureboot/ipxe-shimx64.efi", "ipxe.efi"],
        PxeClientKind.UefiArm64 => [FogUefiArm64, "secureboot-local/arm64-efi/snponly-shimaa64.efi", "arm64-efi/snponly.efi", "secureboot/arm64-efi/ipxe-shimaa64.efi", "arm64-efi/ipxe.efi"],
        _ => [FogIpxe],
    };

    /// <summary>Fichiers du preset, complétés par ceux de FOG.</summary>
    public static PxeBootFiles FromPreset(PxeOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new PxeBootFiles(
            Clean(options.BiosBootFile),
            Clean(options.UefiX86BootFile),
            options.UefiX64BootFile is null ? FogUefiX64 : Clean(options.UefiX64BootFile),
            options.UefiArm64BootFile is null ? FogUefiArm64 : Clean(options.UefiArm64BootFile),
            Clean(options.IpxeBootFile));
    }

    public string? For(PxeClientKind kind) => kind switch
    {
        PxeClientKind.Bios => Bios,
        PxeClientKind.UefiX86 => UefiX86,
        PxeClientKind.UefiX64 => UefiX64,
        PxeClientKind.UefiArm64 => UefiArm64,
        _ => Ipxe,
    };

    private static string? Clean(string? file) => string.IsNullOrWhiteSpace(file) ? null : file.Trim();
}
