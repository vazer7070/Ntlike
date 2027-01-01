using Ntlike.Core.Imaging;
using Ntlike.Core.Installed;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Packages;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Planning;

/// <summary>Nature de la source à personnaliser.</summary>
public enum SourceKind
{
    /// <summary>Détection d'après l'extension / le contenu.</summary>
    Auto,

    /// <summary>Fichier .iso (monté puis copié dans l'espace de travail).</summary>
    Iso,

    /// <summary>Dossier contenant un support Windows extrait (sources\install.wim...).</summary>
    MediaFolder,

    Wim,

    Esd,

    Swm,
}

/// <summary>Demande de construction (paramètres d'exécution, distincts du preset réutilisable).</summary>
public sealed class BuildRequest
{
    /// <summary>ISO, dossier de support, ou fichier WIM/ESD/SWM.</summary>
    public string SourcePath { get; set; } = string.Empty;

    public SourceKind SourceKind { get; set; } = SourceKind.Auto;

    /// <summary>Éditions (index) à traiter ; vide = toutes les éditions connues (<see cref="KnownImages"/>), sinon l'index 1.</summary>
    public List<int> Indexes { get; set; } = new();

    /// <summary>Racine de l'espace de travail (Media, Mount, Scratch, Temp, Logs, Output).</summary>
    public string WorkspaceRoot { get; set; } = @"C:\NTLike";

    /// <summary>Pour un dossier de support : le copier dans l'espace de travail (sinon il est modifié sur place).</summary>
    public bool CopySourceToWorkspace { get; set; } = true;

    /// <summary>Édition déjà montée par l'interface : le plan ne la remonte pas (un seul index).</summary>
    public string? ExistingMountDirectory { get; set; }

    /// <summary>Informations connues des éditions (architecture, build), issues de <c>Get-ImageInfo</c>.</summary>
    public List<WimImageInfo> KnownImages { get; set; } = new();

    /// <summary>Image Linux reconnue ; exigée par un preset Linux.</summary>
    public LinuxImageInfo? LinuxImage { get; set; }

    /// <summary>Paquets de ses dépôts, s'ils ont été lus : un nom inconnu est signalé avant la construction.</summary>
    public LinuxPackageIndex? LinuxPackages { get; set; }

    /// <summary>Windows installé à modifier à la place d'une image ; null pour une construction.</summary>
    public InstalledRequest? Installed { get; set; }

    /// <summary>
    /// Copie de travail d'un fichier .wim, .esd ou .swm : l'image y est copiée ou convertie avant d'être modifiée, et la source n'est jamais
    /// écrite. Null = <c>Output\&lt;nom&gt;.wim</c> pour un .esd ou un .swm, et un .wim est modifié sur place.
    /// </summary>
    public string? WorkingImagePath { get; set; }

    /// <summary>Chemin de l'ISO de sortie (prioritaire sur le preset).</summary>
    public string? IsoOutputPath { get; set; }

    /// <summary>Dossier du fichier preset (jeton <c>{preset}</c> pour les chemins relatifs du preset) ; null = racine de l'espace de travail.</summary>
    public string? PresetDirectory { get; set; }

    /// <summary>Fichier du preset, que le script exporté transmet à <c>ntlike.exe</c> (<see cref="HostedAction"/>) ; null = demandé au lancement.</summary>
    public string? PresetFile { get; set; }

    /// <summary>Faux si l'ordinateur qui construit n'est pas sous Windows ; null = inconnu (script exporté pour un autre ordinateur).</summary>
    public bool? BuildsOnWindows { get; set; }

    /// <summary>Date utilisée dans les noms générés ; null = maintenant (fixer pour des sorties reproductibles).</summary>
    public DateTimeOffset? Timestamp { get; set; }

    /// <summary>Identifiant de la construction continuée ; null = donné par la date et l'espace de travail.</summary>
    public string? BuildId { get; set; }

    /// <summary>
    /// Éditions que la construction continuée garde elle-même (<see cref="Presets.UpdateOptions.KeepServicedImage"/>) : elles sont planifiées
    /// comme alors, même si l'image gardée est déjà là.
    /// </summary>
    public List<int> ServicedIndexes { get; set; } = new();

    /// <summary>
    /// Traite Winre.wim séparément pour chaque édition (plus long). Par défaut, il est traité une seule fois, avec la
    /// première des éditions de même version, architecture et langue, puis recopié dans les autres ; une édition dont le
    /// Winre.wim d'origine est différent garde alors le sien. À activer pour une image personnalisée dont les éditions ont
    /// des Winre.wim différents.
    /// </summary>
    public bool ServiceWinREPerEdition { get; set; }

    /// <summary>
    /// Le fichier de réponses de ce plan peut servir sans l'image construite (fichier enregistré depuis sa page) : il garde les commandes de
    /// première session du preset, que le script de l'image lancerait sinon.
    /// </summary>
    public bool StandaloneAnswerFiles { get; set; }

    /// <summary>Même demande, avec d'autres éditions.</summary>
    internal BuildRequest With(List<int> indexes, List<WimImageInfo> images)
    {
        var copy = (BuildRequest)MemberwiseClone();
        copy.Indexes = indexes;
        copy.KnownImages = images;
        return copy;
    }

    /// <summary>Résout le type de source d'après l'extension lorsque <see cref="SourceKind"/> vaut Auto.</summary>
    public SourceKind ResolveSourceKind()
    {
        if (SourceKind != SourceKind.Auto)
        {
            return SourceKind;
        }

        return WinPath.GetExtension(SourcePath).ToLowerInvariant() switch
        {
            ".iso" => SourceKind.Iso,
            ".wim" => SourceKind.Wim,
            ".esd" => SourceKind.Esd,
            ".swm" => SourceKind.Swm,
            _ => SourceKind.MediaFolder,
        };
    }
}

/// <summary>Arborescence de l'espace de travail (chemins Windows).</summary>
public sealed class WorkspaceLayout
{
    public WorkspaceLayout(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        var path = WinPath.TrimTrailingSeparator(WinPath.Normalize(root));
        Root = path.Split(WinPath.Separator).Any(p => p is "." or "..") ? WinPath.ComparisonPath(path) : path;
    }

    public string Root { get; }

    /// <summary>Support Windows extrait (racine de l'ISO).</summary>
    public string MediaDirectory => WinPath.Combine(Root, "Media");

    public string MountDirectory => WinPath.Combine(Root, "Mount");

    public string ScratchDirectory => WinPath.Combine(Root, "Scratch");

    /// <summary>Fichiers générés (unattend, .reg, scripts) avant copie.</summary>
    public string TempDirectory => WinPath.Combine(Root, "Temp");

    public string LogDirectory => WinPath.Combine(Root, "Logs");

    public string OutputDirectory => WinPath.Combine(Root, "Output");

    public string MediaSourcesDirectory => WinPath.Combine(MediaDirectory, "sources");

    public string DefaultInstallWim => WinPath.Combine(MediaSourcesDirectory, "install.wim");

    public string DefaultInstallEsd => WinPath.Combine(MediaSourcesDirectory, "install.esd");

    public string DefaultInstallSwm => WinPath.Combine(MediaSourcesDirectory, "install.swm");

    public string BootWim => WinPath.Combine(MediaSourcesDirectory, "boot.wim");

    public string DismLogFile => WinPath.Combine(LogDirectory, "dism.log");

    /// <summary>Dossier de montage pour un type de cible.</summary>
    public string MountDirectoryFor(ImageTargetKind kind) => kind switch
    {
        ImageTargetKind.Install => WinPath.Combine(MountDirectory, "Install"),
        ImageTargetKind.WinRE => WinPath.Combine(MountDirectory, "WinRE"),
        ImageTargetKind.BootWinPE or ImageTargetKind.BootSetup => WinPath.Combine(MountDirectory, "Boot"),
        ImageTargetKind.Kit => WinPath.Combine(MountDirectory, "Kit"),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };
}

/// <summary>Type d'image en cours de traitement.</summary>
public enum ImageTargetKind
{
    /// <summary>Édition de install.wim.</summary>
    Install,

    /// <summary>Winre.wim imbriqué dans l'édition montée.</summary>
    WinRE,

    /// <summary>boot.wim index 1.</summary>
    BootWinPE,

    /// <summary>boot.wim index 2.</summary>
    BootSetup,

    /// <summary>Image de démarrage du kit de déploiement réseau (copie de boot.wim index 1).</summary>
    Kit,
}

/// <summary>Image (édition) en cours de planification.</summary>
public sealed class ImageTarget
{
    public required ImageTargetKind Kind { get; init; }

    /// <summary>Fichier image (WIM).</summary>
    public required string ImageFile { get; init; }

    public required int Index { get; init; }

    public required string MountDirectory { get; init; }

    public string? Name { get; init; }

    public ImageArchitecture Architecture { get; init; } = ImageArchitecture.Amd64;

    /// <summary>Build Windows (ex. 26100) si connue.</summary>
    public int? Build { get; init; }

    public WimImageInfo? Info { get; init; }

    /// <summary>L'image est déjà montée (montage effectué hors du plan).</summary>
    public bool AlreadyMounted { get; init; }

    /// <summary>
    /// WinRE : fichier de l'espace de travail où conserver Winre.wim une fois traité, pour le recopier dans les autres
    /// éditions ; null si seule l'édition en cours l'utilise.
    /// </summary>
    public string? SharedImageFile { get; init; }

    /// <summary>Identifiant de portée (montage) unique, ex. <c>install#6</c>.</summary>
    public string ScopeId => Kind switch
    {
        ImageTargetKind.Install => $"install#{Index}",
        ImageTargetKind.WinRE => $"winre#{Index}",
        ImageTargetKind.BootWinPE => "boot#1",
        ImageTargetKind.BootSetup => "boot#2",
        ImageTargetKind.Kit => "kit#1",
        _ => $"image#{Index}",
    };

    /// <summary>Le drapeau <see cref="Presets.ImageTargets"/> correspondant.</summary>
    public Presets.ImageTargets AsTargetFlag => Kind switch
    {
        ImageTargetKind.Install => Presets.ImageTargets.Install,
        ImageTargetKind.WinRE => Presets.ImageTargets.WinRE,
        ImageTargetKind.BootWinPE => Presets.ImageTargets.BootWinPE,
        ImageTargetKind.BootSetup => Presets.ImageTargets.BootSetup,
        ImageTargetKind.Kit => Presets.ImageTargets.BootWinPE,
        _ => Presets.ImageTargets.None,
    };

    public bool IsBootImage => Kind is ImageTargetKind.BootWinPE or ImageTargetKind.BootSetup or ImageTargetKind.Kit;

    public string Label => $"{WinPath.GetFileName(ImageFile)} #{Index}" + (string.IsNullOrEmpty(Name) ? string.Empty : $" — {Name}");

    public override string ToString() => Label;
}

/// <summary>Emplacements standard dans une image Windows (relatifs à sa racine).</summary>
public static class ImagePaths
{
    public const string Panther = @"Windows\Panther";

    public const string PantherUnattend = @"Windows\Panther\unattend.xml";

    public const string SysprepDirectory = @"Windows\System32\Sysprep";

    public const string SetupScripts = @"Windows\Setup\Scripts";

    public const string SetupCompleteCmd = @"Windows\Setup\Scripts\SetupComplete.cmd";

    /// <summary>Scripts et charges utiles NTLike dans l'image.</summary>
    public const string NtlikeDirectory = @"Windows\Setup\Scripts\NTLike";

    public const string NtlikePayload = @"Windows\Setup\Scripts\NTLike\Payload";

    public const string WinRE = @"Windows\System32\Recovery\Winre.wim";

    public const string StartLayoutDirectory = @"Users\Default\AppData\Local\Microsoft\Windows\Shell";

    public const string WinPEStartnet = @"Windows\System32\startnet.cmd";
}

/// <summary>Emplacements sur le poste déployé (exécution).</summary>
public static class RuntimePaths
{
    /// <summary>Équivalent d'exécution de <see cref="ImagePaths.NtlikeDirectory"/> pour cmd.exe.</summary>
    public const string NtlikeDirectoryCmd = @"%WINDIR%\Setup\Scripts\NTLike";

    /// <summary>Équivalent d'exécution de <see cref="ImagePaths.NtlikeDirectory"/> pour PowerShell.</summary>
    public const string NtlikeDirectoryPowerShell = @"$env:WINDIR\Setup\Scripts\NTLike";

    public const string NtlikeDirectoryAbsolute = @"C:\Windows\Setup\Scripts\NTLike";
}
