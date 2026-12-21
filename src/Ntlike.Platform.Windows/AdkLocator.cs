using System.Runtime.InteropServices;
using System.Text;
using Ntlike.Core.Utilities;

namespace Ntlike.Platform.Windows;

/// <summary>Composants de l'ADK utiles à NTLike.</summary>
[Flags]
public enum AdkComponents
{
    /// <summary>Aucun.</summary>
    None = 0,

    /// <summary>dism.exe des « Deployment Tools » pour l'architecture de l'hôte.</summary>
    Dism = 1,

    /// <summary>oscdimg.exe des « Deployment Tools » (création d'ISO amorçable).</summary>
    Oscdimg = 2,

    /// <summary>Module complémentaire « Windows Preinstallation Environment » (winpe.wim).</summary>
    WinPEAddon = 4,

    /// <summary>Tous les composants.</summary>
    All = Dism | Oscdimg | WinPEAddon,
}

/// <summary>
/// État de l'ADK (Windows Assessment and Deployment Kit) sur l'hôte : racine, versions, chemins des outils et composants
/// manquants. Instantané produit par <see cref="AdkLocator.Locate"/>.
/// </summary>
public sealed record AdkInfo
{
    /// <summary>Racine des kits (valeur <c>KitsRoot10</c>, ex. <c>C:\Program Files (x86)\Windows Kits\10\</c>) ou null.</summary>
    public string? KitsRoot { get; init; }

    /// <summary>Origine de <see cref="KitsRoot"/> (clé de registre lue ou emplacement par défaut), pour le diagnostic.</summary>
    public string? KitsRootSource { get; init; }

    /// <summary>Dossier <c>Assessment and Deployment Kit</c> s'il existe, sinon null.</summary>
    public string? AdkRoot { get; init; }

    /// <summary>Vrai si le dossier de l'ADK existe.</summary>
    public bool IsInstalled => AdkRoot is not null;

    /// <summary>Sous-dossier d'architecture de l'hôte (<c>amd64</c>, <c>arm64</c>, <c>x86</c>) ou null si l'hôte n'est pas pris en charge.</summary>
    public string? HostArchitectureFolder { get; init; }

    /// <summary>Dossier <c>Deployment Tools</c> s'il existe, sinon null.</summary>
    public string? DeploymentToolsPath { get; init; }

    /// <summary>Version de l'ADK lue dans son entrée de désinstallation (ex. 10.1.26100.2454) ou null si inconnue.</summary>
    public Version? Version { get; init; }

    /// <summary>Version du module WinPE lue dans son entrée de désinstallation ou null si inconnue.</summary>
    public Version? WinPEAddonVersion { get; init; }

    /// <summary>dism.exe de l'ADK pour l'architecture de l'hôte, s'il existe.</summary>
    public string? DismPath { get; init; }

    /// <summary>Version de fichier de <see cref="DismPath"/> ou null.</summary>
    public Version? DismVersion { get; init; }

    /// <summary>oscdimg.exe de l'ADK (architecture de l'hôte en priorité), s'il existe.</summary>
    public string? OscdimgPath { get; init; }

    /// <summary>Dossier <c>Windows Preinstallation Environment</c> s'il contient au moins un <c>winpe.wim</c>, sinon null.</summary>
    public string? WinPEAddonPath { get; init; }

    /// <summary>Architectures pour lesquelles le module WinPE fournit <c>&lt;arch&gt;\en-us\winpe.wim</c>.</summary>
    public IReadOnlyList<string> WinPEArchitectures { get; init; } = [];

    /// <summary>Composants introuvables.</summary>
    public AdkComponents MissingComponents { get; init; } = AdkComponents.All;

    /// <summary>ADK absent (hors Windows ou non installé).</summary>
    public static AdkInfo NotInstalled { get; } = new();

    /// <summary>Résumé en français pour l'interface (une ligne par élément).</summary>
    public string Describe()
    {
        if (!IsInstalled)
        {
            return KitsRoot is null
                ? "ADK : non installé (oscdimg indisponible : l'ISO sera créé avec IMAPI2 ; DISM du système)."
                : $"ADK : dossier « {AdkLocator.AdkFolderName} » introuvable sous {KitsRoot} (oscdimg indisponible : "
                  + "l'ISO sera créé avec IMAPI2 ; DISM du système).";
        }

        var builder = new StringBuilder();
        builder.Append("ADK ").Append(Version?.ToString() ?? "(version inconnue)").Append(" : ").Append(AdkRoot).AppendLine();
        builder.Append("  DISM de l'ADK : ")
            .Append(DismPath is null ? "absent" : DismPath + (DismVersion is null ? string.Empty : $" ({DismVersion})"))
            .AppendLine();
        builder.Append("  oscdimg : ").Append(OscdimgPath ?? "absent (l'ISO sera créé avec IMAPI2)").AppendLine();
        builder.Append("  Module WinPE : ");
        if (WinPEAddonPath is null)
        {
            builder.Append("absent");
        }
        else
        {
            builder.Append(WinPEAddonPath);
            if (WinPEAddonVersion is not null)
            {
                builder.Append(" (").Append(WinPEAddonVersion).Append(')');
            }

            builder.Append(" ; architectures : ").Append(string.Join(", ", WinPEArchitectures));
        }

        if (MissingComponents != AdkComponents.None)
        {
            builder.AppendLine().Append("  Composants manquants : ").Append(DescribeComponents(MissingComponents));
        }

        return builder.ToString();
    }

    /// <summary>Noms français des composants.</summary>
    public static string DescribeComponents(AdkComponents components)
    {
        var names = new List<string>();
        if (components.HasFlag(AdkComponents.Dism))
        {
            names.Add("DISM (Deployment Tools)");
        }

        if (components.HasFlag(AdkComponents.Oscdimg))
        {
            names.Add("oscdimg (Deployment Tools)");
        }

        if (components.HasFlag(AdkComponents.WinPEAddon))
        {
            names.Add("module WinPE");
        }

        return names.Count == 0 ? "aucun" : string.Join(", ", names);
    }
}

/// <summary>
/// Localise l'ADK : <c>KitsRoot10</c> sous <c>HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows Kits\Installed Roots</c>
/// (programme d'installation 32 bits), puis sous <c>HKLM\SOFTWARE\Microsoft\Windows Kits\Installed Roots</c>, puis
/// l'emplacement par défaut <c>%ProgramFiles(x86)%\Windows Kits\10\</c>. La première racine qui contient le dossier
/// <c>Assessment and Deployment Kit</c> est retenue (KitsRoot10 peut n'avoir été écrit que par le Windows SDK).
/// </summary>
public static class AdkLocator
{
    /// <summary>Clé des racines des kits dans la vue 32 bits (WOW64).</summary>
    public const string InstalledRootsKeyWow64 = @"SOFTWARE\WOW6432Node\Microsoft\Windows Kits\Installed Roots";

    /// <summary>Clé des racines des kits dans la vue native.</summary>
    public const string InstalledRootsKey = @"SOFTWARE\Microsoft\Windows Kits\Installed Roots";

    /// <summary>Valeur contenant la racine des kits Windows 10/11.</summary>
    public const string KitsRootValueName = "KitsRoot10";

    /// <summary>Dossier de l'ADK sous la racine des kits.</summary>
    public const string AdkFolderName = "Assessment and Deployment Kit";

    /// <summary>Dossier des outils de déploiement sous l'ADK.</summary>
    public const string DeploymentToolsFolderName = "Deployment Tools";

    /// <summary>Dossier du module WinPE sous l'ADK.</summary>
    public const string WinPEFolderName = "Windows Preinstallation Environment";

    /// <summary>Début du nom affiché des entrées de désinstallation de l'ADK et de son module WinPE.</summary>
    public const string UninstallDisplayNamePrefix = "Windows Assessment and Deployment Kit";

    internal const string UninstallKeyWow64 = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall";
    internal const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    /// <summary>Origine affichée lorsque la racine des kits est l'emplacement par défaut.</summary>
    public const string DefaultLocationSource = "emplacement par défaut";

    private static readonly string[] WinPEArchitectureFolders = ["amd64", "arm64", "x86"];

    /// <summary>Sous-dossier ADK d'une architecture (<c>amd64</c>, <c>arm64</c>, <c>x86</c>) ou null si elle n'est pas prise en charge.</summary>
    public static string? ArchitectureFolder(Architecture architecture) => architecture switch
    {
        Architecture.X64 => "amd64",
        Architecture.Arm64 => "arm64",
        Architecture.X86 => "x86",
        _ => null,
    };

    /// <summary>
    /// Dossiers d'architecture où chercher oscdimg.exe, dans l'ordre : celui de l'hôte, puis ceux qu'il peut exécuter
    /// (x86 partout ; x64 émulé sur ARM64 en dernier, Windows 11 uniquement).
    /// </summary>
    public static IReadOnlyList<string> OscdimgArchitectureFolders(Architecture architecture) => architecture switch
    {
        Architecture.X64 => ["amd64", "x86"],
        Architecture.Arm64 => ["arm64", "x86", "amd64"],
        Architecture.X86 => ["x86"],
        _ => [],
    };

    /// <summary>Localise l'ADK avec les accès de <paramref name="probe"/>.</summary>
    public static AdkInfo Locate(ToolProbe probe)
    {
        ArgumentNullException.ThrowIfNull(probe);

        var hostFolder = ArchitectureFolder(probe.OSArchitecture);
        var (kitsRoot, source) = FindKitsRoot(probe);
        if (kitsRoot is null)
        {
            return AdkInfo.NotInstalled with { HostArchitectureFolder = hostFolder };
        }

        var adkRoot = WinPath.Combine(kitsRoot, AdkFolderName);
        if (!probe.DirectoryExists(adkRoot))
        {
            return AdkInfo.NotInstalled with { KitsRoot = kitsRoot, KitsRootSource = source, HostArchitectureFolder = hostFolder };
        }

        var deploymentTools = WinPath.Combine(adkRoot, DeploymentToolsFolderName);
        string? dism = null;
        if (hostFolder is not null)
        {
            var candidate = WinPath.Combine(deploymentTools, hostFolder, "DISM", "dism.exe");
            dism = probe.FileExists(candidate) ? candidate : null;
        }

        var oscdimg = OscdimgArchitectureFolders(probe.OSArchitecture)
            .Select(folder => WinPath.Combine(deploymentTools, folder, "Oscdimg", "oscdimg.exe"))
            .FirstOrDefault(probe.FileExists);

        var winPERoot = WinPath.Combine(adkRoot, WinPEFolderName);
        var winPEArchitectures = WinPEArchitectureFolders
            .Where(folder => probe.FileExists(WinPath.Combine(winPERoot, folder, "en-us", "winpe.wim")))
            .ToList();

        var (adkVersion, winPEVersion) = ReadInstalledVersions(probe);

        var missing = AdkComponents.None;
        if (dism is null)
        {
            missing |= AdkComponents.Dism;
        }

        if (oscdimg is null)
        {
            missing |= AdkComponents.Oscdimg;
        }

        if (winPEArchitectures.Count == 0)
        {
            missing |= AdkComponents.WinPEAddon;
        }

        return new AdkInfo
        {
            KitsRoot = kitsRoot,
            KitsRootSource = source,
            AdkRoot = adkRoot,
            HostArchitectureFolder = hostFolder,
            DeploymentToolsPath = probe.DirectoryExists(deploymentTools) ? deploymentTools : null,
            Version = adkVersion,
            WinPEAddonVersion = winPEArchitectures.Count == 0 ? null : winPEVersion,
            DismPath = dism,
            DismVersion = dism is null ? null : probe.GetFileVersion(dism),
            OscdimgPath = oscdimg,
            WinPEAddonPath = winPEArchitectures.Count == 0 ? null : winPERoot,
            WinPEArchitectures = winPEArchitectures,
            MissingComponents = missing,
        };
    }

    /// <summary>
    /// Racine des kits : la première candidate (registre WOW64, registre natif, emplacement par défaut) qui contient
    /// l'ADK ; à défaut, la première trouvée dans le registre (ADK absent).
    /// </summary>
    private static (string? Root, string? Source) FindKitsRoot(ToolProbe probe)
    {
        var candidates = new List<(string Root, string Source)>();
        AddRegistryCandidate(probe, InstalledRootsKeyWow64, candidates);
        AddRegistryCandidate(probe, InstalledRootsKey, candidates);
        if (!string.IsNullOrWhiteSpace(probe.ProgramFilesX86))
        {
            candidates.Add((WithTrailingSeparator(WinPath.Combine(probe.ProgramFilesX86, "Windows Kits", "10")), DefaultLocationSource));
        }

        foreach (var (root, source) in candidates)
        {
            if (probe.DirectoryExists(WinPath.Combine(root, AdkFolderName)))
            {
                return (root, source);
            }
        }

        var fromRegistry = candidates.FirstOrDefault(c => c.Source != DefaultLocationSource);
        return fromRegistry.Root is null ? (null, null) : (fromRegistry.Root, fromRegistry.Source);
    }

    private static void AddRegistryCandidate(ToolProbe probe, string key, List<(string Root, string Source)> candidates)
    {
        var value = probe.ReadMachineString(key, KitsRootValueName);
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        var root = WinPath.Normalize(value.Trim().Trim('"'));
        if (!WinPath.IsRooted(root) || candidates.Any(c => WinPath.EqualsPath(c.Root, WithTrailingSeparator(root))))
        {
            return;
        }

        candidates.Add((WithTrailingSeparator(root), $@"HKLM\{key}\{KitsRootValueName}"));
    }

    /// <summary>Versions de l'ADK et du module WinPE lues dans les entrées de désinstallation (DisplayName / DisplayVersion).</summary>
    private static (Version? Adk, Version? WinPE) ReadInstalledVersions(ToolProbe probe)
    {
        Version? adk = null;
        Version? winPE = null;
        foreach (var uninstallKey in new[] { UninstallKeyWow64, UninstallKey })
        {
            foreach (var subKey in probe.GetMachineSubKeyNames(uninstallKey))
            {
                var key = uninstallKey + @"\" + subKey;
                var name = probe.ReadMachineString(key, "DisplayName");
                if (name is null || !name.StartsWith(UninstallDisplayNamePrefix, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!Version.TryParse(probe.ReadMachineString(key, "DisplayVersion")?.Trim(), out var version))
                {
                    continue;
                }

                if (name.Contains("Preinstallation Environment", StringComparison.OrdinalIgnoreCase))
                {
                    winPE = Max(winPE, version);
                }
                else
                {
                    adk = Max(adk, version);
                }
            }
        }

        return (adk, winPE);
    }

    private static Version Max(Version? current, Version candidate) =>
        current is null || candidate > current ? candidate : current;

    private static string WithTrailingSeparator(string path) =>
        path.EndsWith(WinPath.Separator) ? path : path + WinPath.Separator;
}
