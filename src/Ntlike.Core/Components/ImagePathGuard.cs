using System.Text.RegularExpressions;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Components;

/// <summary>Verdict du contrôle d'un chemin à supprimer dans l'image.</summary>
public enum ImagePathVerdict
{
    /// <summary>Chemin accepté (la suppression reste dangereuse : aucun contrôle de dépendances).</summary>
    Allowed,

    /// <summary>Chemin mal formé (absolu, <c>..</c>, caractères interdits…) ou qui passe par un lien de compatibilité.</summary>
    Invalid,

    /// <summary>Chemin indispensable au système ou à NTLike (ou dossier qui en contient un).</summary>
    Critical,
}

/// <summary>Résultat du contrôle d'un chemin de <c>components.removePaths</c>.</summary>
/// <param name="Input">Valeur saisie.</param>
/// <param name="RelativePath">Chemin normalisé relatif à la racine de l'image (sans <c>\</c> initial), ou null s'il est invalide.</param>
/// <param name="Verdict">Verdict.</param>
/// <param name="Problem">Raison du refus (français), ou null.</param>
public sealed record ImagePathCheck(string? Input, string? RelativePath, ImagePathVerdict Verdict, string? Problem)
{
    /// <summary>Vrai si la suppression est acceptée.</summary>
    public bool IsAllowed => Verdict == ImagePathVerdict.Allowed;

    /// <summary>Vrai si le dernier élément contient un joker (résolu à l'exécution dans le dossier parent).</summary>
    public bool HasWildcard => RelativePath is not null && Wildcard.HasWildcards(RelativePath);
}

/// <summary>
/// Contrôle des chemins à supprimer dans une image montée (<c>components.removePaths</c>) : le chemin doit être relatif à la
/// racine de l'image, sans <c>..</c>, sans jeton, sans nom court 8.3 ambigu ni joker ailleurs que dans le dernier élément,
/// sans passer par un lien de compatibilité de Windows (<see cref="CompatibilityLinks"/>), et ne doit viser ni contenir
/// aucun élément indispensable (Windows, System32, WinSxS, ruches du registre, fichiers d'amorçage, WebView2, dossiers
/// utilisés par NTLike…).
/// </summary>
/// <remarks>Filet de sécurité, pas une garantie : une suppression acceptée peut toujours casser l'image.</remarks>
public static partial class ImagePathGuard
{
    /// <summary>Dossiers indispensables : ni eux ni leurs dossiers parents ne peuvent être supprimés (leur contenu peut l'être).</summary>
    public static IReadOnlyList<string> CriticalFolders { get; } =
    [
        "Windows",
        @"Windows\System32",
        @"Windows\SysWOW64",
        @"Windows\SystemApps",
        @"Windows\SystemResources",
        @"Windows\Fonts",
        @"Windows\INF",
        ImagePaths.Panther,
        @"Windows\Setup",
        ImagePaths.SetupScripts,
        ImagePaths.NtlikeDirectory,
        PayloadConventions.RootInImage,
        @"Windows\System32\drivers",
        @"Windows\System32\wbem",
        @"Windows\System32\oobe",
        ImagePaths.SysprepDirectory,
        @"Windows\System32\Recovery",
        @"Windows\Microsoft.NET",
        "Program Files",
        "Program Files (x86)",
        @"Program Files\Common Files",
        @"Program Files (x86)\Common Files",
        @"Program Files\Windows Defender",
        "ProgramData",
        @"ProgramData\Microsoft",
        @"ProgramData\Microsoft\Windows",
        "Users",
        @"Users\Default",
        @"Users\Default\AppData",
        @"Users\Public",
    ];

    /// <summary>Arborescences protégées : ni le dossier, ni son contenu, ni ses dossiers parents ne peuvent être supprimés.</summary>
    public static IReadOnlyList<string> CriticalTrees { get; } =
    [
        @"Windows\WinSxS",
        @"Windows\servicing",
        @"Windows\Boot",
        @"Windows\System32\config",
        @"Windows\System32\DriverStore",
        @"Windows\System32\CatRoot",
        @"Windows\System32\CatRoot2",
        @"Windows\System32\CodeIntegrity",
        @"Windows\System32\SMI",
        @"Windows\System32\spp",
        @"Windows\System32\WindowsPowerShell",
        @"Windows\System32\Microsoft-Edge-Webview",
        @"Program Files (x86)\Microsoft\EdgeWebView",
        @"Program Files\WindowsApps",
        "Boot",
        "EFI",
    ];

    /// <summary>Fichiers indispensables (amorçage, noyau, processus critiques, outils utilisés par la post-installation).</summary>
    public static IReadOnlyList<string> CriticalFiles { get; } =
    [
        "bootmgr",
        "bootmgr.efi",
        @"Windows\explorer.exe",
        @"Windows\System32\ntoskrnl.exe",
        @"Windows\System32\hal.dll",
        @"Windows\System32\winload.exe",
        @"Windows\System32\winload.efi",
        @"Windows\System32\winresume.exe",
        @"Windows\System32\winresume.efi",
        @"Windows\System32\ci.dll",
        @"Windows\System32\kernel32.dll",
        @"Windows\System32\kernelbase.dll",
        @"Windows\System32\ntdll.dll",
        @"Windows\System32\smss.exe",
        @"Windows\System32\csrss.exe",
        @"Windows\System32\wininit.exe",
        @"Windows\System32\winlogon.exe",
        @"Windows\System32\services.exe",
        @"Windows\System32\lsass.exe",
        @"Windows\System32\userinit.exe",
        @"Windows\System32\setupcl.exe",
        @"Windows\System32\cmd.exe",
        @"Windows\System32\reg.exe",
        @"Windows\System32\msiexec.exe",
        @"Users\Default\NTUSER.DAT",
    ];

    /// <summary>
    /// Liens de compatibilité créés par Windows (jonctions et lien symbolique), avec le chemin réel dans l'image, tous deux
    /// relatifs à sa racine. Leur cible est un chemin absolu (<c>C:\ProgramData</c>, <c>C:\Users</c>…) : dans une image montée,
    /// un chemin qui les traverse peut donc désigner un dossier de l'ordinateur, et échapperait aux listes d'éléments
    /// indispensables. Noms communs à toutes les langues, puis ceux ajoutés par les images françaises.
    /// </summary>
    public static IReadOnlyDictionary<string, string> CompatibilityLinks { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["Documents and Settings"] = "Users",
        [@"Users\All Users"] = "ProgramData",
        [@"Users\Default User"] = @"Users\Default",
        [@"ProgramData\Application Data"] = "ProgramData",
        [@"ProgramData\Desktop"] = @"Users\Public\Desktop",
        [@"ProgramData\Documents"] = @"Users\Public\Documents",
        [@"ProgramData\Start Menu"] = @"ProgramData\Microsoft\Windows\Start Menu",
        [@"ProgramData\Templates"] = @"ProgramData\Microsoft\Windows\Templates",
        [@"Users\Default\Application Data"] = @"Users\Default\AppData\Roaming",
        [@"Users\Default\Cookies"] = @"Users\Default\AppData\Local\Microsoft\Windows\INetCookies",
        [@"Users\Default\Local Settings"] = @"Users\Default\AppData\Local",
        [@"Users\Default\My Documents"] = @"Users\Default\Documents",
        [@"Users\Default\NetHood"] = @"Users\Default\AppData\Roaming\Microsoft\Windows\Network Shortcuts",
        [@"Users\Default\PrintHood"] = @"Users\Default\AppData\Roaming\Microsoft\Windows\Printer Shortcuts",
        [@"Users\Default\Recent"] = @"Users\Default\AppData\Roaming\Microsoft\Windows\Recent",
        [@"Users\Default\SendTo"] = @"Users\Default\AppData\Roaming\Microsoft\Windows\SendTo",
        [@"Users\Default\Start Menu"] = @"Users\Default\AppData\Roaming\Microsoft\Windows\Start Menu",
        [@"Users\Default\Templates"] = @"Users\Default\AppData\Roaming\Microsoft\Windows\Templates",
        [@"Users\Default\AppData\Local\Application Data"] = @"Users\Default\AppData\Local",
        [@"Users\Default\AppData\Local\History"] = @"Users\Default\AppData\Local\Microsoft\Windows\History",
        [@"Users\Default\AppData\Local\Temporary Internet Files"] = @"Users\Default\AppData\Local\Microsoft\Windows\INetCache",
        [@"Users\Default\Documents\My Music"] = @"Users\Default\Music",
        [@"Users\Default\Documents\My Pictures"] = @"Users\Default\Pictures",
        [@"Users\Default\Documents\My Videos"] = @"Users\Default\Videos",
        [@"Users\Public\Documents\My Music"] = @"Users\Public\Music",
        [@"Users\Public\Documents\My Pictures"] = @"Users\Public\Pictures",
        [@"Users\Public\Documents\My Videos"] = @"Users\Public\Videos",

        ["Programmes"] = "Program Files",
        [@"ProgramData\Bureau"] = @"Users\Public\Desktop",
        [@"ProgramData\Menu Démarrer"] = @"ProgramData\Microsoft\Windows\Start Menu",
        [@"ProgramData\Modèles"] = @"ProgramData\Microsoft\Windows\Templates",
        [@"Users\Default\Menu Démarrer"] = @"Users\Default\AppData\Roaming\Microsoft\Windows\Start Menu",
        [@"Users\Default\Mes documents"] = @"Users\Default\Documents",
        [@"Users\Default\Modèles"] = @"Users\Default\AppData\Roaming\Microsoft\Windows\Templates",
        [@"Users\Default\Voisinage d'impression"] = @"Users\Default\AppData\Roaming\Microsoft\Windows\Printer Shortcuts",
        [@"Users\Default\Voisinage réseau"] = @"Users\Default\AppData\Roaming\Microsoft\Windows\Network Shortcuts",
        [@"Users\Default\Documents\Ma musique"] = @"Users\Default\Music",
        [@"Users\Default\Documents\Mes images"] = @"Users\Default\Pictures",
        [@"Users\Default\Documents\Mes vidéos"] = @"Users\Default\Videos",
        [@"Users\Public\Documents\Ma musique"] = @"Users\Public\Music",
        [@"Users\Public\Documents\Mes images"] = @"Users\Public\Pictures",
        [@"Users\Public\Documents\Mes vidéos"] = @"Users\Public\Videos",
    };

    private static readonly string[] Tokens = ["{mount}", "{media}", "{workspace}", "{temp}", "{output}", "{preset}"];

    private static readonly string[] ReservedNames =
    [
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    ];

    /// <summary>Contrôle un chemin relatif à la racine de l'image.</summary>
    public static ImagePathCheck Check(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return Invalid(path, "chemin vide");
        }

        var value = path.Trim().Replace('/', '\\');
        if (value.Any(char.IsControl))
        {
            return Invalid(path, "caractère de contrôle interdit");
        }

        if (value.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return Invalid(path, "chemin réseau interdit : chemin relatif à la racine de l'image attendu");
        }

        if (value.Contains(':'))
        {
            return Invalid(path, "chemin absolu (ou flux de données alternatif) interdit : chemin relatif à la racine de l'image attendu, ex. Windows\\System32\\OneDriveSetup.exe");
        }

        if (Tokens.Any(t => value.Contains(t, StringComparison.OrdinalIgnoreCase)))
        {
            return Invalid(path, "jeton non pris en charge : chemin relatif à la racine de l'image attendu");
        }

        var segments = value.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            return Critical(path, string.Empty, "racine de l'image");
        }

        for (var i = 0; i < segments.Length; i++)
        {
            var problem = SegmentProblem(segments[i], isLast: i == segments.Length - 1);
            if (problem is not null)
            {
                return Invalid(path, problem);
            }
        }

        var relative = string.Join('\\', segments);
        if (CompatibilityLinkOf(relative) is { } link)
        {
            return Invalid(
                path,
                $"« {link} » est un lien de compatibilité de Windows, dont la cible peut être un dossier de cet ordinateur : indiquez le chemin réel dans l'image, « {FollowCompatibilityLinks(relative)} »");
        }

        var protectedPaths = CriticalFolders.Concat(CriticalTrees).Concat(CriticalFiles).ToList();
        var leaf = segments[^1];
        if (!Wildcard.HasWildcards(leaf))
        {
            var tree = CriticalTrees.FirstOrDefault(t => WinPath.IsUnder(relative, t));
            if (tree is not null)
            {
                return Critical(path, relative, $"élément de {tree}, arborescence indispensable au système");
            }

            var contained = protectedPaths.FirstOrDefault(c => WinPath.IsUnder(c, relative));
            if (contained is not null)
            {
                return Critical(
                    path,
                    relative,
                    WinPath.EqualsPath(contained, relative) ? "élément indispensable au système" : $"contient {contained}, indispensable au système");
            }

            return new ImagePathCheck(path, relative, ImagePathVerdict.Allowed, null);
        }

        var parent = string.Join('\\', segments[..^1]);
        if (parent.Length > 0)
        {
            var tree = CriticalTrees.FirstOrDefault(t => WinPath.IsUnder(parent, t));
            if (tree is not null)
            {
                return Critical(path, relative, $"élément de {tree}, arborescence indispensable au système");
            }
        }

        foreach (var candidate in protectedPaths)
        {
            var child = ChildBelow(candidate, parent);
            if (child is not null && Wildcard.IsMatch(child, leaf))
            {
                return Critical(path, relative, $"le motif désignerait {candidate}, indispensable au système");
            }
        }

        return new ImagePathCheck(path, relative, ImagePathVerdict.Allowed, null);
    }

    /// <summary>Lien de compatibilité que <paramref name="relative"/> désigne ou traverse, ou null.</summary>
    private static string? CompatibilityLinkOf(string relative) => CompatibilityLinks.Keys.FirstOrDefault(l => WinPath.IsUnder(relative, l));

    /// <summary>Chemin réel dans l'image : liens de compatibilité remplacés par leur cible, de proche en proche.</summary>
    private static string FollowCompatibilityLinks(string relative)
    {
        while (CompatibilityLinkOf(relative) is { } link)
        {
            relative = CompatibilityLinks[link] + relative[link.Length..];
        }

        return relative;
    }

    /// <summary>Premier élément de <paramref name="path"/> sous <paramref name="parent"/> (racine si vide), ou null s'il n'est pas dessous.</summary>
    private static string? ChildBelow(string path, string parent)
    {
        string rest;
        if (parent.Length == 0)
        {
            rest = path;
        }
        else if (path.StartsWith(parent + "\\", StringComparison.OrdinalIgnoreCase))
        {
            rest = path[(parent.Length + 1)..];
        }
        else
        {
            return null;
        }

        var index = rest.IndexOf('\\');
        return index < 0 ? rest : rest[..index];
    }

    private static string? SegmentProblem(string segment, bool isLast)
    {
        if (segment is "." or "..")
        {
            return "les éléments « . » et « .. » sont interdits";
        }

        if (segment.IndexOfAny(['<', '>', '"', '|']) >= 0)
        {
            return $"caractère interdit dans « {segment} »";
        }

        if (Wildcard.HasWildcards(segment) && !isLast)
        {
            return "joker autorisé uniquement dans le dernier élément du chemin";
        }

        if (segment.StartsWith(' ') || segment.EndsWith(' ') || segment.EndsWith('.'))
        {
            return $"« {segment} » commence par une espace ou se termine par une espace ou un point";
        }

        var stem = segment.Split('.')[0];
        if (ReservedNames.Any(r => r.Equals(stem, StringComparison.OrdinalIgnoreCase)))
        {
            return $"« {segment} » est un nom de périphérique réservé";
        }

        if (ShortName().IsMatch(segment))
        {
            return $"« {segment} » ressemble à un nom court 8.3 (ambigu) : indiquez le nom long";
        }

        return null;
    }

    private static ImagePathCheck Invalid(string? input, string problem) => new(input, null, ImagePathVerdict.Invalid, problem);

    private static ImagePathCheck Critical(string? input, string relative, string problem) => new(input, relative, ImagePathVerdict.Critical, problem);

    [GeneratedRegex(@"~[0-9]+(\.|$)", RegexOptions.CultureInvariant)]
    private static partial Regex ShortName();
}
