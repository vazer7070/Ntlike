using System.Globalization;
using System.Text.RegularExpressions;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Updates;

/// <summary>Origine du type retenu pour un paquet de mise à jour.</summary>
public enum UpdateKindSource
{
    /// <summary>Type indiqué dans le preset (<see cref="UpdatePackage.Kind"/>).</summary>
    Explicit,

    /// <summary>Déduit du nom du fichier (<c>SSU-…</c>, <c>…-ndp481…</c>, <c>WinPE-…</c>, <c>…-Package~31bf3856ad364e35~…</c>).</summary>
    FileName,

    /// <summary>Déduit du nom d'un dossier (<c>SSU</c>, <c>LCU</c>, <c>SafeOS</c>, <c>SetupDU</c>, <c>WinPE_OCs</c>…).</summary>
    Folder,

    /// <summary>Déduit de la taille du fichier : un .msu trop petit pour une mise à jour cumulative est un paquet d'activation.</summary>
    Size,

    /// <summary>Valeur par défaut : .msu portant un numéro KB = mise à jour cumulative ; sinon « autre ».</summary>
    Default,
}

/// <summary>Fichier (ou dossier non parcouru) de mise à jour, résolu et classé.</summary>
public sealed record UpdateFileInfo
{
    /// <summary>Chemin Windows complet du fichier, ou du dossier lorsqu'il n'a pas pu être parcouru (<see cref="IsFolder"/>).</summary>
    public required string Path { get; init; }

    /// <summary>Type retenu (jamais <see cref="UpdateKind.Auto"/>).</summary>
    public required UpdateKind Kind { get; init; }

    public UpdateKindSource KindSource { get; init; } = UpdateKindSource.Default;

    /// <summary>Numéro de l'article KB lu dans le nom (ex. 5048667), ou null.</summary>
    public int? KbNumber { get; init; }

    /// <summary>Architecture lue dans le nom (<c>x64</c>, <c>amd64</c>, <c>x86</c>, <c>arm64</c>) ou celle d'un dossier ; Unknown sinon.</summary>
    public ImageArchitecture Architecture { get; init; } = ImageArchitecture.Unknown;

    /// <summary>Langue en fin de nom (ex. <c>fr-fr</c> pour <c>WinPE-WMI_fr-fr.cab</c>), ou null.</summary>
    public string? Language { get; init; }

    /// <summary>Dossier ajouté tel quel à DISM (contenu non parcouru à la planification).</summary>
    public bool IsFolder { get; init; }

    /// <summary>Taille en octets, ou null si elle est inconnue.</summary>
    public long? Size { get; init; }

    /// <summary>Index du paquet dans <c>updates.packages</c>.</summary>
    public int PresetIndex { get; init; }

    /// <summary>Ordre manuel du paquet (<see cref="UpdatePackage.Order"/>).</summary>
    public int? Order { get; init; }

    /// <summary>Images ciblées par le paquet (<see cref="UpdatePackage.Targets"/>).</summary>
    public ImageTargets Targets { get; init; } = ImageTargets.Install;

    /// <summary>Éditions qui le reçoivent (<see cref="UpdatePackage.Editions"/>) ; vide = toutes.</summary>
    public IReadOnlyList<string> Editions { get; init; } = [];

    /// <summary>Nom du fichier (ou du dossier).</summary>
    public string FileName => WinPath.GetFileName(Path);

    /// <summary>Extension en minuscules (<c>.msu</c>, <c>.cab</c>), vide pour un dossier.</summary>
    public string Extension => IsFolder ? string.Empty : WinPath.GetExtension(Path).ToLowerInvariant();

    /// <summary>Libellé court pour les messages : « KB5048667 (windows11.0-kb5048667-x64….msu) » ou le nom du fichier.</summary>
    public string Display => KbNumber is { } kb ? $"KB{kb} ({FileName})" : FileName;
}

/// <summary>
/// Classement des paquets de mise à jour d'après leur nom (et celui de leurs dossiers), et applicabilité aux images.
/// Règles : type explicite du preset, puis marqueurs du nom de fichier, puis nom des dossiers, puis valeur par défaut ; la
/// taille distingue un paquet d'activation d'une mise à jour cumulative.
/// Aucun fichier n'est ouvert : un .msu ne peut pas être inspecté sans l'extraire.
/// </summary>
public static partial class UpdateClassifier
{
    /// <summary>Extensions des paquets intégrables par <c>/Add-Package</c>.</summary>
    public static IReadOnlyList<string> PackageExtensions { get; } = [".msu", ".cab"];

    /// <summary>Le chemin est celui d'un fichier de mise à jour : un paquet, ou le programme de l'application Sécurité Windows.</summary>
    public static bool IsUpdateFile(string path, UpdateKind kind = UpdateKind.Auto) =>
        PackageExtensions.Contains(WinPath.GetExtension(path), StringComparer.OrdinalIgnoreCase) || IsInstaller(path, kind);

    /// <summary>Programme que l'on n'intègre pas à une image : il est installé au premier démarrage.</summary>
    internal static bool IsInstaller(string path, UpdateKind kind) =>
        WinPath.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase)
        && (kind == UpdateKind.WindowsSecurity || WinPath.GetFileName(path).StartsWith("securityhealthsetup", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Fichiers ignorés lors du parcours d'un dossier : <c>WSUSSCAN.cab</c> est le catalogue d'analyse contenu dans un
    /// .msu extrait, pas un paquet.
    /// </summary>
    public static IReadOnlyList<string> IgnoredFileNames { get; } = ["wsusscan.cab"];

    /// <summary>Première build où s'appliquent les mises à jour cumulatives de point de contrôle (Windows 11 24H2, Windows Server 2025).</summary>
    public const int CheckpointFirstBuild = 26100;

    /// <summary>Un paquet d'activation pèse quelques centaines de kilo-octets.</summary>
    public const long EnablementMaximumSize = 5L << 20;

    /// <summary>Une mise à jour cumulative ou un point de contrôle pèse plus de cent mégaoctets.</summary>
    public const long CumulativeMinimumSize = 100L << 20;

    /// <summary>Paquets d'activation connus (Windows 10 1909 à 22H2, Windows 11 23H2 et 25H2), reconnus même sans la taille.</summary>
    private static readonly HashSet<int> EnablementPackages = [4517245, 4562830, 5000736, 5003791, 5015684, 5027397, 5054156];

    /// <summary>La mise à jour ne fait qu'activer une version de Windows déjà présente.</summary>
    internal static bool IsEnablement(int kb) => EnablementPackages.Contains(kb);

    private static readonly char[] TokenSeparators = ['-', '_', '.', '~', ' ', '(', ')', '[', ']', '+'];

    /// <summary>Indices de type portés par un nom de dossier (comparé sans casse ni séparateurs : « Servicing Stack » = « servicingstack »).</summary>
    private static readonly Dictionary<string, UpdateKind> FolderHints = new(StringComparer.Ordinal)
    {
        ["ssu"] = UpdateKind.ServicingStack,
        ["ssus"] = UpdateKind.ServicingStack,
        ["servicingstack"] = UpdateKind.ServicingStack,
        ["servicingstackupdate"] = UpdateKind.ServicingStack,
        ["servicingstackupdates"] = UpdateKind.ServicingStack,
        ["lcu"] = UpdateKind.Cumulative,
        ["lcus"] = UpdateKind.Cumulative,
        ["cu"] = UpdateKind.Cumulative,
        ["cumulative"] = UpdateKind.Cumulative,
        ["cumulativeupdate"] = UpdateKind.Cumulative,
        ["cumulativeupdates"] = UpdateKind.Cumulative,
        ["checkpoint"] = UpdateKind.Checkpoint,
        ["checkpoints"] = UpdateKind.Checkpoint,
        ["net"] = UpdateKind.DotNet,
        ["dotnet"] = UpdateKind.DotNet,
        ["dotnetcu"] = UpdateKind.DotNet,
        ["netcu"] = UpdateKind.DotNet,
        ["ndp"] = UpdateKind.DotNet,
        ["netfx"] = UpdateKind.DotNet,
        ["netframework"] = UpdateKind.DotNet,
        ["safeos"] = UpdateKind.SafeOS,
        ["safeosdu"] = UpdateKind.SafeOS,
        ["setupdu"] = UpdateKind.SetupDynamicUpdate,
        ["setup"] = UpdateKind.SetupDynamicUpdate,
        ["setupdynamicupdate"] = UpdateKind.SetupDynamicUpdate,
        ["lp"] = UpdateKind.LanguagePack,
        ["lps"] = UpdateKind.LanguagePack,
        ["langpacks"] = UpdateKind.LanguagePack,
        ["languagepack"] = UpdateKind.LanguagePack,
        ["languagepacks"] = UpdateKind.LanguagePack,
        ["languages"] = UpdateKind.LanguagePack,
        ["fod"] = UpdateKind.FeatureOnDemand,
        ["fods"] = UpdateKind.FeatureOnDemand,
        ["features"] = UpdateKind.FeatureOnDemand,
        ["featuresondemand"] = UpdateKind.FeatureOnDemand,
        ["languagesandoptionalfeatures"] = UpdateKind.FeatureOnDemand,
        ["winpe"] = UpdateKind.WinPEComponent,
        ["winpeocs"] = UpdateKind.WinPEComponent,
        ["winpeoc"] = UpdateKind.WinPEComponent,
        ["ocs"] = UpdateKind.WinPEComponent,
    };

    /// <summary>
    /// Rang d'installation des composants facultatifs de Windows PE, d'après les dépendances documentées dans la référence
    /// des composants facultatifs de l'ADK (ex. WinPE-PowerShell après WinPE-WMI, WinPE-NetFX et WinPE-Scripting).
    /// Les composants absents de la table sont installés ensuite, par ordre alphabétique.
    /// </summary>
    private static readonly Dictionary<string, int> WinPEComponentRanks = new(StringComparer.OrdinalIgnoreCase)
    {
        ["winpe-wmi"] = 10,
        ["winpe-securestartup"] = 15,
        ["winpe-platformid"] = 16,
        ["winpe-netfx"] = 20,
        ["winpe-scripting"] = 30,
        ["winpe-hta"] = 35,
        ["winpe-powershell"] = 40,
        ["winpe-storagewmi"] = 50,
        ["winpe-dismcmdlets"] = 60,
        ["winpe-securebootcmdlets"] = 60,
        ["winpe-pmemcmdlets"] = 60,
        ["winpe-setup"] = 70,
        ["winpe-setup-client"] = 75,
        ["winpe-setup-server"] = 75,
    };

    /// <summary>
    /// Classe un fichier de mise à jour. <paramref name="packageRoot"/> est le dossier déclaré dans le preset lorsque le
    /// fichier provient de son parcours : les noms de dossiers entre le fichier et cette racine (incluse) servent
    /// d'indices. Pour un fichier déclaré directement, seul son dossier parent est consulté. <paramref name="size"/> : taille
    /// du fichier, si elle est connue.
    /// </summary>
    public static UpdateFileInfo Classify(string path, UpdateKind declared = UpdateKind.Auto, string? packageRoot = null, long? size = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var normalized = WinPath.TrimTrailingSeparator(WinPath.Normalize(path));
        var fileName = WinPath.GetFileName(normalized);
        var extension = WinPath.GetExtension(fileName).ToLowerInvariant();
        var stem = (extension.Length > 0 ? fileName[..^extension.Length] : fileName).ToLowerInvariant();
        var tokens = stem.Split(TokenSeparators, StringSplitOptions.RemoveEmptyEntries);
        var folders = FolderNames(normalized, packageRoot);
        var kb = ParseKb(stem);
        var architecture = ParseArchitecture(tokens);
        if (architecture == ImageArchitecture.Unknown)
        {
            architecture = folders.Select(f => ParseArchitecture([f.ToLowerInvariant()])).FirstOrDefault(a => a != ImageArchitecture.Unknown);
        }

        UpdateKind kind;
        UpdateKindSource source;
        if (declared != UpdateKind.Auto)
        {
            (kind, source) = (declared, UpdateKindSource.Explicit);
        }
        else if (FromFileName(stem, tokens, extension) is { } byName)
        {
            (kind, source) = (byName, UpdateKindSource.FileName);
        }
        else if (extension == ".msu" && kb is { } number && EnablementPackages.Contains(number))
        {
            (kind, source) = (UpdateKind.Enablement, UpdateKindSource.FileName);
        }
        else if (FromFolders(folders, extension) is { } byFolder)
        {
            (kind, source) = (byFolder, UpdateKindSource.Folder);
        }
        else
        {
            (kind, source) = (kb is not null && extension == ".msu" ? UpdateKind.Cumulative : UpdateKind.Other, UpdateKindSource.Default);
        }

        if (source is UpdateKindSource.Folder or UpdateKindSource.Default
            && kind is UpdateKind.Cumulative or UpdateKind.Checkpoint
            && extension == ".msu"
            && size < EnablementMaximumSize)
        {
            (kind, source) = (UpdateKind.Enablement, UpdateKindSource.Size);
        }

        return new UpdateFileInfo
        {
            Path = normalized,
            Kind = kind,
            KindSource = source,
            KbNumber = kb,
            Size = size,
            Architecture = architecture,
            Language = LanguageSuffix().Match(stem) is { Success: true } language ? language.Groups[1].Value : null,
        };
    }

    /// <summary>Classe un dossier ajouté tel quel (non parcouru) d'après son type explicite ou son propre nom.</summary>
    public static UpdateFileInfo ClassifyFolder(string path, UpdateKind declared = UpdateKind.Auto)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var normalized = WinPath.TrimTrailingSeparator(WinPath.Normalize(path));
        var hint = declared != UpdateKind.Auto ? declared : FromFolders([WinPath.GetFileName(normalized)], extension: null);
        return new UpdateFileInfo
        {
            Path = normalized,
            Kind = hint ?? UpdateKind.Other,
            KindSource = declared != UpdateKind.Auto ? UpdateKindSource.Explicit : hint is null ? UpdateKindSource.Default : UpdateKindSource.Folder,
            IsFolder = true,
        };
    }

    /// <summary>Vrai si un paquet de ce type s'intègre dans ce type d'image (le Setup DU est une opération sur le support).</summary>
    public static bool AppliesTo(UpdateKind kind, ImageTargetKind target) => target switch
    {
        ImageTargetKind.Install => kind is UpdateKind.ServicingStack or UpdateKind.Cumulative or UpdateKind.Checkpoint or UpdateKind.Enablement
            or UpdateKind.DotNet or UpdateKind.LanguagePack or UpdateKind.FeatureOnDemand or UpdateKind.Other
            or UpdateKind.Oobe or UpdateKind.WindowsSecurity,
        ImageTargetKind.WinRE => kind is UpdateKind.ServicingStack or UpdateKind.Cumulative or UpdateKind.WinPEComponent or UpdateKind.SafeOS
            or UpdateKind.Other,
        ImageTargetKind.BootWinPE or ImageTargetKind.BootSetup or ImageTargetKind.Kit => kind is UpdateKind.ServicingStack or UpdateKind.Cumulative
            or UpdateKind.Checkpoint or UpdateKind.WinPEComponent or UpdateKind.Other,
        _ => false,
    };

    /// <summary>Images auxquelles un type de paquet peut s'appliquer.</summary>
    public static ImageTargets ApplicableTargets(UpdateKind kind)
    {
        var targets = ImageTargets.None;
        if (AppliesTo(kind, ImageTargetKind.Install))
        {
            targets |= ImageTargets.Install;
        }

        if (AppliesTo(kind, ImageTargetKind.WinRE))
        {
            targets |= ImageTargets.WinRE;
        }

        if (AppliesTo(kind, ImageTargetKind.BootWinPE))
        {
            targets |= ImageTargets.Boot;
        }

        return targets;
    }

    /// <summary>Libellé français d'un type de paquet.</summary>
    public static string KindLabel(UpdateKind kind) => kind switch
    {
        UpdateKind.ServicingStack => "pile de maintenance",
        UpdateKind.Cumulative => "mise à jour cumulative",
        UpdateKind.Checkpoint => "mise à jour cumulative de point de contrôle",
        UpdateKind.Enablement => "paquet d'activation",
        UpdateKind.DotNet => "mise à jour .NET Framework",
        UpdateKind.SafeOS => "mise à jour dynamique Safe OS",
        UpdateKind.SetupDynamicUpdate => "mise à jour dynamique du programme d'installation",
        UpdateKind.LanguagePack => "module linguistique",
        UpdateKind.FeatureOnDemand => "fonctionnalité à la demande",
        UpdateKind.WinPEComponent => "composant Windows PE",
        UpdateKind.Oobe => "mise à jour du premier démarrage (OOBE)",
        UpdateKind.WindowsSecurity => "application Sécurité Windows",
        UpdateKind.Other => "autre paquet",
        _ => "type automatique",
    };

    /// <summary>
    /// Ordre d'installation des composants Windows PE : composants de base selon leurs dépendances, puis le module
    /// linguistique <c>lp.cab</c>, puis les paquets de langue (<c>WinPE-WMI_fr-fr.cab</c>, <c>WinPE-FontSupport-ja-jp.cab</c>…)
    /// dans l'ordre de leur composant de base.
    /// </summary>
    public static IReadOnlyList<UpdateFileInfo> OrderWinPEComponents(IEnumerable<UpdateFileInfo> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        return files
            .OrderBy(f => WinPEGroup(f))
            .ThenBy(f => WinPERank(f))
            .ThenBy(f => WinPEBaseName(f), StringComparer.OrdinalIgnoreCase)
            .ThenBy(f => f.FileName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static int WinPEGroup(UpdateFileInfo file)
    {
        var stem = WinPath.GetFileNameWithoutExtension(file.FileName);
        if (stem.Equals("lp", StringComparison.OrdinalIgnoreCase))
        {
            return 1;
        }

        return file.Language is null ? 0 : 2;
    }

    private static int WinPERank(UpdateFileInfo file) =>
        WinPEComponentRanks.TryGetValue(WinPEBaseName(file), out var rank) ? rank : 100;

    private static string WinPEBaseName(UpdateFileInfo file)
    {
        var stem = WinPath.GetFileNameWithoutExtension(file.FileName).ToLowerInvariant();
        if (file.Language is { } language && stem.Length > language.Length + 1)
        {
            stem = stem[..^(language.Length + 1)];
        }

        return stem;
    }

    private static UpdateKind? FromFileName(string stem, string[] tokens, string extension)
    {
        var compact = Compact(stem);
        var isCab = extension == ".cab";
        if (extension == ".exe")
        {
            return stem.StartsWith("securityhealthsetup", StringComparison.Ordinal) ? UpdateKind.WindowsSecurity : null;
        }

        if (isCab && tokens.Contains("oobe"))
        {
            return UpdateKind.Oobe;
        }

        if (tokens.Contains("ssu") || compact.Contains("servicingstack", StringComparison.Ordinal))
        {
            return UpdateKind.ServicingStack;
        }

        if (tokens.Any(t => t.StartsWith("safeos", StringComparison.Ordinal)))
        {
            return UpdateKind.SafeOS;
        }

        if (isCab && (compact.Contains("setupdu", StringComparison.Ordinal) || compact.Contains("setupdynamic", StringComparison.Ordinal)))
        {
            return UpdateKind.SetupDynamicUpdate;
        }

        if (isCab && (tokens.Contains("winpe") || stem == "lp"))
        {
            return UpdateKind.WinPEComponent;
        }

        if (isCab && (stem.Contains("~31bf3856ad364e35~", StringComparison.Ordinal)
            || stem.Contains("-package~", StringComparison.Ordinal)
            || compact.StartsWith("microsoftwindowslanguagefeatures", StringComparison.Ordinal)
            || tokens.Contains("fod")))
        {
            return UpdateKind.FeatureOnDemand;
        }

        if (isCab && compact.Contains("languagepack", StringComparison.Ordinal))
        {
            return UpdateKind.LanguagePack;
        }

        if (tokens.Any(IsDotNetToken))
        {
            return UpdateKind.DotNet;
        }

        if (tokens.Contains("checkpoint"))
        {
            return UpdateKind.Checkpoint;
        }

        return null;
    }

    private static bool IsDotNetToken(string token) =>
        (token.StartsWith("ndp", StringComparison.Ordinal) && token.Length > 3 && token[3..].All(char.IsAsciiDigit))
        || token == "ndp"
        || token.StartsWith("dotnet", StringComparison.Ordinal)
        || token.StartsWith("netfx", StringComparison.Ordinal);

    /// <summary>Premier indice de dossier compatible avec l'extension (le plus proche du fichier d'abord).</summary>
    private static UpdateKind? FromFolders(IEnumerable<string> folders, string? extension)
    {
        foreach (var folder in folders)
        {
            if (!FolderHints.TryGetValue(Compact(folder.ToLowerInvariant()), out var kind))
            {
                continue;
            }

            // Ces types sont toujours des .cab : un .msu rangé dans un tel dossier n'en est pas un.
            var cabOnly = kind is UpdateKind.SafeOS or UpdateKind.SetupDynamicUpdate or UpdateKind.LanguagePack
                or UpdateKind.FeatureOnDemand or UpdateKind.WinPEComponent;
            if (cabOnly && extension is not null && extension != ".cab")
            {
                continue;
            }

            return kind;
        }

        return null;
    }

    /// <summary>Noms des dossiers du fichier vers la racine du paquet (incluse), ou le seul dossier parent sans racine.</summary>
    private static List<string> FolderNames(string path, string? packageRoot)
    {
        var names = new List<string>();
        var root = packageRoot is null ? null : WinPath.TrimTrailingSeparator(WinPath.Normalize(packageRoot));
        var current = WinPath.GetDirectoryName(path);
        while (current is not null)
        {
            var name = WinPath.GetFileName(current);
            if (name.Length == 0)
            {
                break;
            }

            names.Add(name);
            if (root is null || WinPath.EqualsPath(current, root) || !WinPath.IsUnder(current, root))
            {
                break;
            }

            current = WinPath.GetDirectoryName(current);
        }

        return names;
    }

    private static int? ParseKb(string stem) =>
        KbNumber().Match(stem) is { Success: true } match && int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var kb)
            ? kb
            : null;

    private static ImageArchitecture ParseArchitecture(IEnumerable<string> tokens)
    {
        foreach (var token in tokens)
        {
            switch (token)
            {
                case "x64" or "amd64":
                    return ImageArchitecture.Amd64;
                case "x86":
                    return ImageArchitecture.X86;
                case "arm64":
                    return ImageArchitecture.Arm64;
            }
        }

        return ImageArchitecture.Unknown;
    }

    private static string Compact(string value) => string.Concat(value.Where(char.IsAsciiLetterOrDigit));

    [GeneratedRegex(@"(?<![a-z0-9])kb(\d{6,8})(?!\d)", RegexOptions.CultureInvariant)]
    private static partial Regex KbNumber();

    [GeneratedRegex(@"(?:^|[-_])([a-z]{2,3}-(?:[a-z]{4}-)?[a-z]{2})$", RegexOptions.CultureInvariant)]
    private static partial Regex LanguageSuffix();
}
