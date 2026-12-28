using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.Cli;

/// <summary>Chemins de la ligne de commande : arguments relatifs au dossier courant, chemins Windows lus sur un autre système.</summary>
internal static class HostPaths
{
    /// <summary>
    /// Chemin absolu d'un argument : un chemin relatif est résolu dans le dossier courant ; un chemin Windows absolu
    /// (lettre de lecteur, partage UNC) est conservé tel quel sur tous les systèmes.
    /// </summary>
    public static string ToAbsolute(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var trimmed = path.Trim();
        return trimmed.Length == 0 || (!OperatingSystem.IsWindows() && IsWindowsAbsolute(trimmed))
            ? trimmed
            : Path.GetFullPath(trimmed);
    }

    /// <summary>
    /// Espace de travail demandé, sinon <c>C:\NTLike</c> ; une image Linux se construit sur l'ordinateur Linux lui-même, dans
    /// <c>~/NTLike</c>.
    /// </summary>
    /// <param name="workspace">Valeur de <c>--workspace</c> ; null = par défaut.</param>
    /// <param name="preset">Preset construit ; null = Windows.</param>
    /// <param name="isWindows">Vrai sur un ordinateur Windows.</param>
    public static string Workspace(string? workspace, Preset? preset, bool isWindows) =>
        workspace is not null ? ToAbsolute(workspace)
        : !isWindows && preset?.System == PresetSystem.Linux ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "NTLike")
        : @"C:\NTLike";

    /// <summary>Comme <see cref="ToAbsolute"/>, mais conserve un chemin qui commence par un jeton (<c>{output}\win.iso</c>).</summary>
    public static string ToAbsoluteOrToken(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return path.TrimStart().StartsWith('{') ? path.Trim() : ToAbsolute(path);
    }

    /// <summary>Vrai si les outils Linux de cet ordinateur trouvent <c>D:\…</c> : sous Windows, ou dans une distribution WSL.</summary>
    /// <param name="isWindows">Vrai sur un ordinateur Windows.</param>
    public static bool ReadsWindowsPaths(bool isWindows)
    {
        const string Release = "/proc/sys/kernel/osrelease";
        return isWindows || (File.Exists(Release) && File.ReadAllText(Release).Contains("microsoft", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Chemin avec lettre de lecteur (<c>D:\…</c>) ou partage UNC (<c>\\serveur\…</c>).</summary>
    public static bool IsWindowsAbsolute(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return WinPath.IsUnc(path) || (path.Length >= 2 && char.IsAsciiLetter(path[0]) && path[1] == ':');
    }

    /// <summary>
    /// Chemin local correspondant à un chemin produit par le moteur de planification (toujours au format Windows). Hors
    /// Windows, <c>\home\admin\preset</c> désigne <c>/home/admin/preset</c> ; un chemin avec lettre de lecteur ou un
    /// partage UNC n'a pas d'équivalent (null).
    /// </summary>
    public static string? ToLocal(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (OperatingSystem.IsWindows())
        {
            return path;
        }

        return IsWindowsAbsolute(path) ? null : path.Replace(WinPath.Separator, '/');
    }

    /// <summary>
    /// Fichier ou dossier existant correspondant au chemin, casse ignorée (comme sous Windows) ; null s'il n'existe pas.
    /// </summary>
    public static string? FindExisting(string localPath)
    {
        ArgumentNullException.ThrowIfNull(localPath);
        if (File.Exists(localPath) || Directory.Exists(localPath))
        {
            return localPath;
        }

        if (OperatingSystem.IsWindows())
        {
            return null;
        }

        var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(localPath));
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(localPath));
        if (string.IsNullOrEmpty(parent) || string.IsNullOrEmpty(name) || FindExisting(parent) is not { } directory || !Directory.Exists(directory))
        {
            return null;
        }

        try
        {
            return Directory.EnumerateFileSystemEntries(directory)
                .Where(e => string.Equals(Path.GetFileName(e), name, StringComparison.OrdinalIgnoreCase))
                .Order(StringComparer.Ordinal)
                .FirstOrDefault();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
