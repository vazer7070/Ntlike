using Ntlike.Core.Registry;

namespace Ntlike.Core.Presets;

/// <summary>Réglages du registre appliqués aux ruches hors ligne.</summary>
public sealed class RegistryOptions
{
    /// <summary>Identifiants de réglages du catalogue intégré (ex. <c>privacy.disable-telemetry</c>).</summary>
    public List<string> Tweaks { get; set; } = new();

    /// <summary>Fichiers .reg à importer (chemins « en ligne » traduits vers l'image : HKLM\SOFTWARE, HKCU → utilisateur par défaut...).</summary>
    public List<string> RegFiles { get; set; } = new();

    /// <summary>Opérations personnalisées.</summary>
    public List<RegistryOperation> Operations { get; set; } = new();
}

/// <summary>Mode de démarrage d'un service (valeur <c>Start</c>, avec <c>DelayedAutostart</c> pour le différé).</summary>
public enum ServiceStartMode
{
    Boot = 0,
    System = 1,
    Automatic = 2,
    Manual = 3,
    Disabled = 4,

    /// <summary>Automatique (début différé) : Start=2 et DelayedAutostart=1.</summary>
    AutomaticDelayed = 5,
}

public sealed class ServiceChange
{
    /// <summary>Nom court du service (clé sous <c>SYSTEM\ControlSet001\Services</c>), ex. <c>DiagTrack</c>.</summary>
    public string Name { get; set; } = string.Empty;

    public ServiceStartMode StartMode { get; set; } = ServiceStartMode.Disabled;
}

public sealed class ServiceOptions
{
    public List<ServiceChange> Changes { get; set; } = new();
}

/// <summary>Paramètres système appliqués hors ligne.</summary>
public sealed class SystemSettingsOptions
{
    /// <summary><c>dism /Set-AllIntl</c> (ex. <c>fr-FR</c>) : langue d'interface par défaut, paramètres régionaux et clavier.</summary>
    public string? AllIntl { get; set; }

    /// <summary><c>dism /Set-InputLocale</c> (ex. <c>040c:0000040c</c> ou <c>fr-FR</c>).</summary>
    public string? InputLocale { get; set; }

    /// <summary><c>dism /Set-SysLocale</c>.</summary>
    public string? SystemLocale { get; set; }

    /// <summary><c>dism /Set-UserLocale</c>.</summary>
    public string? UserLocale { get; set; }

    /// <summary><c>dism /Set-UILang</c> (le module linguistique doit être présent).</summary>
    public string? UILanguage { get; set; }

    /// <summary><c>dism /Set-TimeZone</c> (identifiant Windows, ex. <c>Romance Standard Time</c>).</summary>
    public string? TimeZone { get; set; }

    /// <summary>Fichier XML importé par <c>dism /Import-DefaultAppAssociations</c>.</summary>
    public string? DefaultAppAssociations { get; set; }

    /// <summary>Disposition du menu Démarrer (LayoutModification.json pour Windows 11, .xml pour Windows 10).</summary>
    public string? StartLayout { get; set; }

    /// <summary>Informations OEM (Paramètres → Système → Informations).</summary>
    public OemInformation? Oem { get; set; }

    /// <summary>Fichiers et dossiers à copier dans l'image.</summary>
    public List<FileCopy> Files { get; set; } = new();

    /// <summary>Dossier <c>$OEM$</c> à fusionner (<c>$$</c> → Windows, <c>$1</c> → racine du lecteur système).</summary>
    public string? OemFolder { get; set; }
}

public sealed class OemInformation
{
    public string? Manufacturer { get; set; }

    public string? Model { get; set; }

    public string? SupportUrl { get; set; }

    public string? SupportPhone { get; set; }

    public string? SupportHours { get; set; }

    /// <summary>Logo BMP 120×120 (copié dans <c>Windows\System32\oemlogo.bmp</c>).</summary>
    public string? LogoPath { get; set; }
}

public sealed class FileCopy
{
    /// <summary>Fichier ou dossier source sur l'ordinateur de construction.</summary>
    public string Source { get; set; } = string.Empty;

    /// <summary>Destination relative à la racine de l'image (ex. <c>Windows\Web\Wallpaper\Entreprise</c>).</summary>
    public string Destination { get; set; } = string.Empty;

    public bool Enabled { get; set; } = true;
}
