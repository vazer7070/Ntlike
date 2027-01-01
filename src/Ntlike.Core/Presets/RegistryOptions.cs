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

/// <summary>Dépendances retirées à un service : il démarre sans elles.</summary>
public sealed class ServiceDependencyRemoval
{
    /// <summary>Nom court du service.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Noms courts des services dont il ne dépend plus (<c>DependOnService</c>).</summary>
    public List<string> Dependencies { get; set; } = new();
}

public sealed class ServiceOptions
{
    public List<ServiceChange> Changes { get; set; } = new();

    /// <summary>Services supprimés de l'image : motifs sur le nom court.</summary>
    public List<string> Remove { get; set; } = new();

    /// <summary>Services qui démarrent sans une dépendance désactivée ou supprimée.</summary>
    public List<ServiceDependencyRemoval> RemoveDependencies { get; set; } = new();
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

    /// <summary>Édition vers laquelle l'image est convertie (<c>dism /Set-Edition</c>, ex. <c>Professional</c>).</summary>
    public string? Edition { get; set; }

    /// <summary>Clé de produit écrite dans l'image (<c>dism /Set-ProductKey</c>).</summary>
    public string? ProductKey { get; set; }

    /// <summary>Fichier XML importé par <c>dism /Import-DefaultAppAssociations</c>.</summary>
    public string? DefaultAppAssociations { get; set; }

    /// <summary>Disposition du menu Démarrer (LayoutModification.json pour Windows 11, .xml pour Windows 10).</summary>
    public string? StartLayout { get; set; }

    /// <summary>Dossiers montrés en bas du menu Démarrer de Windows 11 ; vide = ceux de Windows.</summary>
    public List<StartFolder> StartFolders { get; set; } = new();

    /// <summary>Informations OEM (Paramètres → Système → Informations).</summary>
    public OemInformation? Oem { get; set; }

    /// <summary>Fond d'écran, écran de verrouillage et image de compte.</summary>
    public AppearanceOptions Appearance { get; set; } = new();

    /// <summary>Fichiers et dossiers à copier dans l'image.</summary>
    public List<FileCopy> Files { get; set; } = new();

    /// <summary>Dossier <c>$OEM$</c> à fusionner (<c>$$</c> → Windows, <c>$1</c> → racine du lecteur système).</summary>
    public string? OemFolder { get; set; }
}

/// <summary>Dossier à côté du bouton d'alimentation, dans l'ordre où Windows les montre.</summary>
public enum StartFolder
{
    Settings,
    FileExplorer,
    Documents,
    Downloads,
    Music,
    Pictures,
    Videos,
    Network,
    PersonalFolder,
}

public sealed class OemInformation
{
    public string? Manufacturer { get; set; }

    public string? Model { get; set; }

    public string? SupportUrl { get; set; }

    public string? SupportPhone { get; set; }

    public string? SupportHours { get; set; }

    /// <summary>Nom de qui assure le support, s'il n'est pas le fabricant.</summary>
    public string? SupportProvider { get; set; }

    /// <summary>Adresse de l'application de support, ouverte depuis les informations du PC.</summary>
    public string? SupportAppUrl { get; set; }

    /// <summary>Logo BMP 120×120 (copié dans <c>Windows\System32\oemlogo.bmp</c>).</summary>
    public string? LogoPath { get; set; }
}

public sealed class AppearanceOptions
{
    /// <summary>Fond d'écran des nouveaux utilisateurs (.jpg, .png).</summary>
    public string? Wallpaper { get; set; }

    /// <summary>Image de l'écran de verrouillage (.jpg, .png).</summary>
    public string? LockScreen { get; set; }

    /// <summary>Image de compte par défaut (.jpg, .png, .bmp).</summary>
    public string? UserPicture { get; set; }

    /// <summary>Empêche l'utilisateur de changer le fond d'écran et l'écran de verrouillage.</summary>
    public bool Enforce { get; set; }
}

public sealed class FileCopy
{
    /// <summary>Fichier ou dossier source sur l'ordinateur de construction.</summary>
    public string Source { get; set; } = string.Empty;

    /// <summary>Destination relative à la racine de l'image (ex. <c>Windows\Web\Wallpaper\Entreprise</c>).</summary>
    public string Destination { get; set; } = string.Empty;

    /// <summary>Images dans lesquelles le fichier est copié (démarrage et récupération comprises).</summary>
    public ImageTargets Targets { get; set; } = ImageTargets.Install;

    /// <summary>Remplace un fichier déjà présent dans l'image ; sinon il est gardé, et seuls les fichiers absents sont copiés.</summary>
    public bool Overwrite { get; set; } = true;

    public bool Enabled { get; set; } = true;
}
