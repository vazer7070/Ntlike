using System.Text.Json.Serialization;

namespace Ntlike.Core.Presets;

/// <summary>Ce que Setup va chercher dans Windows Update pendant une mise à niveau (<c>/DynamicUpdate</c>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<UpgradeDownloads>))]
public enum UpgradeDownloads
{
    /// <summary>Tout, comme Setup le fait de lui-même.</summary>
    Enable,

    /// <summary>Rien : le support contient déjà ce qu'il faut.</summary>
    Disable,

    /// <summary>Tout, sauf les pilotes.</summary>
    NoDrivers,

    /// <summary>Tout, sauf la mise à jour cumulative.</summary>
    NoLcu,

    /// <summary>Ni pilotes, ni mise à jour cumulative.</summary>
    NoDriversNoLcu,
}

/// <summary>BitLocker pendant une mise à niveau (<c>/BitLocker</c>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<UpgradeBitLocker>))]
public enum UpgradeBitLocker
{
    /// <summary>Gardé si Setup le peut, sinon suspendu.</summary>
    TryKeepActive,

    AlwaysSuspend,

    /// <summary>Gardé, quitte à échouer.</summary>
    ForceKeepActive,
}

/// <summary>
/// Mise à niveau, ou réparation, sur place d'ordinateurs déjà installés : le programme d'installation d'un support remplace Windows en
/// gardant applications et fichiers.
/// </summary>
public sealed class UpgradeOptions
{
    /// <summary>Publie dans FOG un snapin « Mise à niveau », à lancer sur les ordinateurs ou les groupes choisis.</summary>
    public bool Enabled { get; set; }

    /// <summary>Support : dossier, partage (<c>\\serveur\partage\Win11</c>) ou <c>.iso</c>, vu de l'ordinateur à mettre à niveau.</summary>
    public string? Media { get; set; }

    /// <summary>Ce que Setup télécharge.</summary>
    public UpgradeDownloads Downloads { get; set; }

    public UpgradeBitLocker BitLocker { get; set; }

    /// <summary>Passe les avertissements de compatibilité que Setup laisse ignorer.</summary>
    public bool IgnoreWarnings { get; set; }

    /// <summary>Accepte un ordinateur sans TPM 2.0, Secure Boot ou processeur pris en charge.</summary>
    public bool AllowUnsupportedHardware { get; set; }

    /// <summary>Applique le preset au nouveau Windows, avant l'ouverture de session.</summary>
    public bool ApplyPreset { get; set; } = true;

    /// <summary>Avec <see cref="ApplyPreset"/> : les réglages personnels vont aussi aux comptes existants.</summary>
    public bool ApplyToUsers { get; set; }

    /// <summary>Arguments de plus pour <c>setup.exe</c> (ex. <c>/InstallDrivers \\serveur\pilotes</c>).</summary>
    public string? Arguments { get; set; }
}
