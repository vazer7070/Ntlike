using Ntlike.Core.Components;
using Ntlike.Core.Imaging;
using Ntlike.Core.Utilities;

namespace Ntlike.App.Services.Integrate;

/// <summary>Rôle d'un fichier ajouté à la liste des applications, d'après son nom.</summary>
public enum AppFileRole
{
    /// <summary>Paquet d'application.</summary>
    Package,

    /// <summary>Bibliothèque partagée (VCLibs, WinUI, .NET Native…) dont dépendent les applications.</summary>
    Framework,

    /// <summary>Fichier de licence (.xml).</summary>
    License,

    Other,
}

/// <summary>Reconnaissance des fichiers d'une application : paquet, dépendances et licence sont souvent livrés ensemble.</summary>
internal static class AppPackageFiles
{
    private const string FrameworkTag = "framework";

    /// <summary>Extensions des paquets acceptés par <c>dism /Add-ProvisionedAppxPackage</c>.</summary>
    public static readonly IReadOnlyList<string> Extensions = [".msix", ".msixbundle", ".appx", ".appxbundle"];

    public static bool IsPackage(string path) => Extensions.Contains(WinPath.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    public static AppFileRole RoleOf(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (WinPath.GetExtension(path).Equals(".xml", StringComparison.OrdinalIgnoreCase))
        {
            return AppFileRole.License;
        }

        return !IsPackage(path) ? AppFileRole.Other
            : CatalogMatcher.FindAppx(NameOf(path))?.Tags.Contains(FrameworkTag, StringComparer.OrdinalIgnoreCase) == true ? AppFileRole.Framework
            : AppFileRole.Package;
    }

    /// <summary>Architecture annoncée par le nom du fichier ; inconnue s'il n'en cite aucune ou plusieurs (paquet groupé).</summary>
    public static ImageArchitecture ArchitectureOf(string path)
    {
        var architectures = NameOf(path).Split('_', '.', '-')
            .Select(part => part.ToUpperInvariant() switch
            {
                "X64" or "AMD64" => ImageArchitecture.Amd64,
                "X86" => ImageArchitecture.X86,
                "ARM64" => ImageArchitecture.Arm64,
                _ => ImageArchitecture.Unknown,
            })
            .Where(a => a != ImageArchitecture.Unknown)
            .Distinct()
            .ToList();
        return architectures is [var single] ? single : ImageArchitecture.Unknown;
    }

    /// <summary>
    /// Vrai si le paquet ne peut pas s'exécuter sur l'image. Un paquet x86 s'exécute partout, et un paquet x64 aussi sur
    /// Windows 11 ARM64.
    /// </summary>
    public static bool IsIncompatible(ImageArchitecture package, ImageArchitecture image) => (package, image) switch
    {
        (ImageArchitecture.Arm64, ImageArchitecture.Amd64 or ImageArchitecture.X86) => true,
        (ImageArchitecture.Amd64, ImageArchitecture.X86) => true,
        _ => false,
    };

    private static string NameOf(string path)
    {
        var name = WinPath.GetFileName(path);
        return name[..^WinPath.GetExtension(name).Length];
    }
}
