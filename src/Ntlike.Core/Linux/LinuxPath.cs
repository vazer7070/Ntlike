namespace Ntlike.Core.Linux;

/// <summary>Chemins à l'intérieur d'une image Linux : séparateur « / », casse respectée (jamais <c>WinPath</c>).</summary>
public static class LinuxPath
{
    /// <summary>Raison pour laquelle le chemin ne désigne pas un élément de l'image, ou null.</summary>
    public static string? Problem(string? path) => path switch
    {
        null or "" => "chemin vide",
        _ when path[0] != '/' => "il commence par « / »",
        "/" => "la racine entière est refusée",
        _ when path.Contains('\0', StringComparison.Ordinal) || path.Contains('\n', StringComparison.Ordinal) => "caractère interdit",
        _ when path.Split('/').Contains("..") => "« .. » ferait sortir de l'image",
        _ => null,
    };

    /// <summary>Chemin, dans une distribution WSL, d'un fichier d'un disque fixe de Windows : <c>C:\ISO\x.iso</c> → <c>/mnt/c/ISO/x.iso</c>.</summary>
    public static string OfWindows(string path) => path is [var drive, ':', ..] && char.IsAsciiLetter(drive)
        ? $"/mnt/{char.ToLowerInvariant(drive)}{path[2..].Replace('\\', '/')}"
        : path.Replace('\\', '/');
}
