namespace Ntlike.Core.Imaging;

/// <summary>Architecture processeur d'une image Windows.</summary>
public enum ImageArchitecture
{
    Unknown,
    X86,
    Amd64,
    Arm64,
}

/// <summary>Informations sur une édition (index) d'un fichier WIM/ESD/SWM (<c>dism /Get-ImageInfo</c>).</summary>
public sealed class WimImageInfo
{
    /// <summary>Même image, pour en changer quelques valeurs.</summary>
    internal WimImageInfo Copy()
    {
        var copy = (WimImageInfo)MemberwiseClone();
        copy.Languages = [.. Languages];
        return copy;
    }

    public int Index { get; set; }

    /// <summary>Nom montré par DISM et par le programme d'installation.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Nom écrit dans l'image (<c>NAME</c>), celui des scripts, quand une image traduite en montre un autre ; null s'il est le même ou n'a pas été lu.
    /// </summary>
    public string? ImageName { get; set; }

    /// <summary>L'édition a ce nom : celui qui est montré, ou celui qui est écrit dans l'image.</summary>
    public bool IsNamed(string? name) =>
        name?.Trim() is { Length: > 0 } text && (text.Equals(Name, StringComparison.OrdinalIgnoreCase) || text.Equals(ImageName, StringComparison.OrdinalIgnoreCase));

    public string? Description { get; set; }

    public long SizeBytes { get; set; }

    public ImageArchitecture Architecture { get; set; } = ImageArchitecture.Unknown;

    /// <summary>Version (ex. <c>10.0.26100</c>).</summary>
    public string? Version { get; set; }

    /// <summary>Numéro de build (ex. 26100), extrait de <see cref="Version"/>.</summary>
    public int? Build { get; set; }

    /// <summary>
    /// Build du Windows que l'image contient, lu dans son registre ou donné par le catalogue dont elle vient ; null si seul le fichier parle. Il
    /// dépasse <see cref="Build"/> pour une version activée au-dessus d'une autre (<c>19045</c> pour <c>19041</c>).
    /// </summary>
    public int? InstalledBuild { get; set; }

    /// <summary>Même image, dont le build installé est connu ; inchangée si ce n'est pas lui (autre base de maintenance).</summary>
    public WimImageInfo WithInstalledBuild(int? build)
    {
        if (build is not { } known || Build is not { } written || Dism.DismCompatibility.ServicingBaseBuild(known) != Dism.DismCompatibility.ServicingBaseBuild(written))
        {
            return this;
        }

        var copy = Copy();
        copy.InstalledBuild = known;
        return copy;
    }

    /// <summary>« ServicePack Build » (UBR, ex. 1742).</summary>
    public int? ServicePackBuild { get; set; }

    public int? ServicePackLevel { get; set; }

    /// <summary>Identifiant d'édition (ex. <c>Professional</c>, <c>Enterprise</c>, <c>ServerStandard</c>).</summary>
    public string? EditionId { get; set; }

    /// <summary>Type d'installation (<c>Client</c>, <c>Server</c>, <c>Server Core</c>, <c>WindowsPE</c>).</summary>
    public string? InstallationType { get; set; }

    public string? ProductType { get; set; }

    public string? ProductSuite { get; set; }

    public string? SystemRoot { get; set; }

    public string? Hal { get; set; }

    public List<string> Languages { get; set; } = new();

    public string? DefaultLanguage { get; set; }

    public DateTime? Created { get; set; }

    public DateTime? Modified { get; set; }

    /// <summary>
    /// Date de création telle qu'affichée par DISM (format dépendant des paramètres régionaux de l'hôte), conservée
    /// même lorsqu'elle n'a pas pu être interprétée (<see cref="Created"/> vaut alors null).
    /// </summary>
    public string? CreatedText { get; set; }

    /// <summary>Date de modification telle qu'affichée par DISM, conservée même si <see cref="Modified"/> vaut null.</summary>
    public string? ModifiedText { get; set; }

    public bool? WimBoot { get; set; }

    public int? DirectoryCount { get; set; }

    public int? FileCount { get; set; }

    /// <summary>Vrai si les détails (<c>/Index</c>) ont été lus, faux pour un simple résumé.</summary>
    public bool HasDetails { get; set; }

    public bool IsWindowsPE => string.Equals(InstallationType, "WindowsPE", StringComparison.OrdinalIgnoreCase);

    public bool IsServer => InstallationType?.StartsWith("Server", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>Windows Server sans bureau.</summary>
    public bool IsServerCore => string.Equals(InstallationType, "Server Core", StringComparison.OrdinalIgnoreCase);

    public string DisplayName => $"{Index} — {Name}";

    /// <summary>Index de l'édition dont celle-ci est la copie, une par langue ; null pour une édition de la source.</summary>
    internal int? CopyOf { get; set; }

    public override string ToString() => DisplayName;
}

/// <summary>Image actuellement montée (<c>dism /Get-MountedImageInfo</c>).</summary>
public sealed class MountedImageInfo
{
    public string MountDir { get; set; } = string.Empty;

    public string ImageFile { get; set; } = string.Empty;

    public int Index { get; set; }

    public bool ReadWrite { get; set; }

    /// <summary>Statut brut (<c>Ok</c>, <c>Needs Remount</c>, <c>Invalid</c>...).</summary>
    public string Status { get; set; } = string.Empty;

    public bool IsOk => string.Equals(Status, "Ok", StringComparison.OrdinalIgnoreCase);

    public bool NeedsRemount => Status.Contains("Remount", StringComparison.OrdinalIgnoreCase);
}

/// <summary>État d'un paquet ou d'une capacité.</summary>
public enum InstallState
{
    Unknown,
    NotPresent,
    Staged,
    Installed,
    InstallPending,
    UninstallPending,
    Superseded,
    PartiallyInstalled,
    Removed,
}

/// <summary>État d'une fonctionnalité facultative.</summary>
public enum FeatureState
{
    Unknown,
    Enabled,
    Disabled,
    DisabledWithPayloadRemoved,
    EnablePending,
    DisablePending,
}

/// <summary>Application Appx/MSIX provisionnée (<c>/Get-ProvisionedAppxPackages</c>).</summary>
public sealed class AppxPackageInfo
{
    /// <summary>Nom court (ex. <c>Microsoft.BingWeather</c>).</summary>
    public string DisplayName { get; set; } = string.Empty;

    public string? Version { get; set; }

    public string? Architecture { get; set; }

    public string? ResourceId { get; set; }

    /// <summary>Nom complet requis pour la suppression (ex. <c>Microsoft.BingWeather_4.53.52892.0_neutral_~_8wekyb3d8bbwe</c>).</summary>
    public string PackageName { get; set; } = string.Empty;

    public string? Regions { get; set; }
}

/// <summary>Capacité (Feature on Demand) (<c>/Get-Capabilities</c>).</summary>
public sealed class CapabilityInfo
{
    /// <summary>Identité (ex. <c>App.StepsRecorder~~~~0.0.1.0</c>).</summary>
    public string Name { get; set; } = string.Empty;

    public InstallState State { get; set; }

    public string RawState { get; set; } = string.Empty;
}

/// <summary>Fonctionnalité facultative (<c>/Get-Features</c>).</summary>
public sealed class FeatureInfo
{
    public string Name { get; set; } = string.Empty;

    public FeatureState State { get; set; }

    public string RawState { get; set; } = string.Empty;
}

/// <summary>Paquet CBS (<c>/Get-Packages</c>).</summary>
public sealed class PackageInfo
{
    /// <summary>Identité (ex. <c>Package_for_RollupFix~31bf3856ad364e35~amd64~~26100.1742.1.10</c>).</summary>
    public string Identity { get; set; } = string.Empty;

    public InstallState State { get; set; }

    public string RawState { get; set; } = string.Empty;

    public string? ReleaseType { get; set; }

    /// <summary>Date d'installation telle qu'affichée par DISM (format variable).</summary>
    public string? InstallTime { get; set; }
}

/// <summary>Pilote présent dans l'image (<c>/Get-Drivers</c>).</summary>
public sealed class DriverInfo
{
    /// <summary>Nom publié (ex. <c>oem12.inf</c>).</summary>
    public string PublishedName { get; set; } = string.Empty;

    public string? OriginalFileName { get; set; }

    public bool Inbox { get; set; }

    public string? ClassName { get; set; }

    public string? ProviderName { get; set; }

    public string? Date { get; set; }

    public string? Version { get; set; }

    public bool? BootCritical { get; set; }
}

/// <summary>Cible d'une commande de maintenance DISM : image hors ligne (dossier de montage) ou système en cours (<c>/Online</c>).</summary>
public readonly record struct DismImageRef(string? Path)
{
    public bool IsOnline => Path is null;

    public static DismImageRef Online => new(null);

    public static DismImageRef Offline(string mountDirectory) => new(mountDirectory);

    public override string ToString() => IsOnline ? "/Online" : Path!;
}
