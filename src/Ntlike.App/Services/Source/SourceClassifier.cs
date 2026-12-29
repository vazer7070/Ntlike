using Ntlike.Core.Execution;
using Ntlike.Core.Import;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.App.Services.Source;

/// <summary>Image d'installation trouvée dans un support ou choisie directement.</summary>
/// <param name="Path">install.wim, install.esd ou premier fichier d'un jeu .swm.</param>
/// <param name="Kind"><see cref="SourceKind.Wim"/>, <see cref="SourceKind.Esd"/> ou <see cref="SourceKind.Swm"/>.</param>
public sealed record InstallImageLocation(string Path, SourceKind Kind);

/// <summary>Reconnaissance d'une source (ISO, dossier de support, WIM, ESD, SWM) et de ses fichiers.</summary>
public static class SourceClassifier
{
    /// <summary>Filtre de la boîte « Ouvrir » pour une image Windows ou Linux.</summary>
    public static string FileFilter { get; } = CreateFilter();

    /// <summary>Noms des images d'installation d'un support, dans l'ordre de préférence du moteur.</summary>
    private static readonly string[] InstallImageNames = ["install.wim", "install.esd", "install.swm"];

    /// <summary>Vrai pour un fichier de preset.</summary>
    public static bool IsPreset(string path) => path.EndsWith(".json", StringComparison.OrdinalIgnoreCase);

    /// <summary>Fichier de réglages d'un autre outil, à importer : ni une image, ni un preset de NTLike.</summary>
    public static bool IsImport(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return Path.GetExtension(path).ToLowerInvariant() is ".xml" or ".ini" or ".reg" or ".config" || (IsPreset(path) && PresetImporter.RecognizeFile(path) is not (null or PresetImportKind.Preset));
    }

    /// <summary>
    /// Élément à ouvrir parmi des fichiers et dossiers déposés ensemble : un preset, sinon le chemin le plus court (un jeu de
    /// fichiers .swm commence par le fichier sans numéro).
    /// </summary>
    public static string? PickDropped(IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return paths.FirstOrDefault(IsPreset) ?? paths.OrderBy(p => p.Length).ThenBy(p => p, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
    }

    /// <summary>Dossier de la dernière source ouverte, où commencent les boîtes de sélection.</summary>
    public static string? LastDirectory(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.LastSourcePath is { Length: > 0 } last ? WinPath.GetDirectoryName(last) : null;
    }

    /// <summary>
    /// Nettoie un chemin saisi ou collé : guillemets de « Copier en tant que chemin d'accès », espaces, variables
    /// d'environnement (<c>%USERPROFILE%\Downloads</c>) et séparateurs. Une racine de lecteur garde sa barre finale.
    /// </summary>
    public static string CleanPath(string? input)
    {
        var text = (input ?? string.Empty).Trim().Trim('"').Trim();
        if (text.Length == 0)
        {
            return string.Empty;
        }

        text = Environment.ExpandEnvironmentVariables(text);
        var normalized = WinPath.Normalize(text);
        return normalized is [_, ':'] ? normalized + WinPath.Separator : WinPath.TrimTrailingSeparator(normalized);
    }

    /// <summary>Nature de la source, d'après le système de fichiers puis l'extension (mêmes règles que le moteur).</summary>
    /// <exception cref="SourceOperationException">Le chemin n'existe pas ou n'est pas une source prise en charge.</exception>
    public static SourceKind Classify(string path, IFileSystem fileSystem)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(fileSystem);
        if (fileSystem.DirectoryExists(path))
        {
            return SourceKind.MediaFolder;
        }

        if (!fileSystem.FileExists(path))
        {
            throw new SourceOperationException($"Source introuvable : {path}", IsoMountService.MissingFileAdvice(path));
        }

        var kind = new BuildRequest { SourcePath = path }.ResolveSourceKind();
        if (kind == SourceKind.MediaFolder)
        {
            throw new SourceOperationException(
                $"Type de fichier non pris en charge : {WinPath.GetFileName(path)}",
                "Formats acceptés : ISO, dossier, WIM, ESD, SWM ; disque, SquashFS, archive tar et .wsl pour Linux.");
        }

        return kind;
    }

    /// <summary>
    /// Racine du support : le dossier choisi, ou son parent si l'utilisateur a choisi le dossier <c>sources</c> lui-même.
    /// </summary>
    public static string ResolveMediaRoot(string folder, IFileSystem fileSystem)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        ArgumentNullException.ThrowIfNull(fileSystem);
        return string.Equals(WinPath.GetFileName(folder), "sources", StringComparison.OrdinalIgnoreCase)
            && InstallImageNames.Any(name => fileSystem.FileExists(WinPath.Combine(folder, name)))
            && WinPath.GetDirectoryName(folder) is { Length: > 0 } parent
            ? parent
            : folder;
    }

    /// <summary>Image d'installation d'un support (<c>sources\install.wim</c>, <c>.esd</c> ou <c>.swm</c>).</summary>
    /// <exception cref="SourceOperationException">Le dossier n'est pas un support Windows.</exception>
    public static InstallImageLocation LocateInstallImage(string mediaRoot, IFileSystem fileSystem, string sourceLabel)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mediaRoot);
        ArgumentNullException.ThrowIfNull(fileSystem);
        var sources = WinPath.Combine(mediaRoot, "sources");
        foreach (var name in InstallImageNames)
        {
            var candidate = WinPath.Combine(sources, name);
            if (fileSystem.FileExists(candidate))
            {
                return new InstallImageLocation(candidate, KindOf(candidate));
            }
        }

        // Support 32 et 64 bits de l'outil de création de média : un sous-dossier complet par architecture.
        var architectures = new[] { "x64", "x86", "arm64" }
            .Where(a => InstallImageNames.Any(name => fileSystem.FileExists(WinPath.Combine(mediaRoot, a, "sources", name))))
            .ToList();
        if (architectures.Count > 0)
        {
            throw new SourceOperationException(
                $"{sourceLabel} contient plusieurs architectures ({string.Join(", ", architectures)}).",
                $"Choisissez le sous-dossier d'une architecture (ex. {architectures[0]}).");
        }

        throw new SourceOperationException(
            $"{sourceLabel} n'est pas un support de Windows : aucun install.wim, .esd ou .swm dans {sources}.",
            "Choisissez le dossier qui contient « sources ».");
    }

    /// <summary>
    /// Vérifie une image .swm : seul le premier fichier du jeu décrit les éditions.
    /// </summary>
    /// <exception cref="SourceOperationException">Un fichier suivant du jeu (<c>install2.swm</c>…) a été choisi.</exception>
    public static void DemandFirstSplitFile(string path, IFileSystem fileSystem)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(fileSystem);
        var name = WinPath.GetFileNameWithoutExtension(path);
        var stem = name.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9');
        if (stem.Length == 0 || stem.Length == name.Length)
        {
            return;
        }

        var first = WinPath.Combine(WinPath.GetDirectoryName(path) ?? string.Empty, stem + ".swm");
        if (fileSystem.FileExists(first))
        {
            throw new SourceOperationException(
                $"« {WinPath.GetFileName(path)} » est la suite d'une image découpée.",
                $"Choisissez le premier fichier du jeu : {first}");
        }
    }

    /// <summary>Motif DISM des fichiers d'une image découpée (<c>/SWMFile</c>), ex. <c>D:\sources\install*.swm</c>.</summary>
    public static string SplitPattern(string firstFile)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(firstFile);
        return WinPath.Combine(WinPath.GetDirectoryName(firstFile) ?? string.Empty, WinPath.GetFileNameWithoutExtension(firstFile) + "*.swm");
    }

    /// <summary>
    /// Fichiers d'une image découpée : le premier puis ses suites numérotées (<c>install.swm</c>, <c>install2.swm</c>…).
    /// </summary>
    public static IReadOnlyList<string> SplitFiles(string firstFile, IFileSystem fileSystem)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(firstFile);
        ArgumentNullException.ThrowIfNull(fileSystem);
        var directory = WinPath.GetDirectoryName(firstFile) ?? string.Empty;
        var stem = WinPath.GetFileNameWithoutExtension(firstFile);
        var files = new List<string> { firstFile };
        for (var part = 2; part < 1000; part++)
        {
            var next = WinPath.Combine(directory, $"{stem}{part}.swm");
            if (!fileSystem.FileExists(next))
            {
                break;
            }

            files.Add(next);
        }

        return files;
    }

    /// <summary>Dossier d'un support complet dont ce fichier image fait partie (<c>…\sources\install.wim</c>), ou null.</summary>
    public static string? FindContainingMedia(string imageFile, IFileSystem fileSystem)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imageFile);
        ArgumentNullException.ThrowIfNull(fileSystem);
        var sources = WinPath.GetDirectoryName(imageFile);
        if (sources is null || !string.Equals(WinPath.GetFileName(sources), "sources", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return WinPath.GetDirectoryName(sources) is { Length: > 0 } root && fileSystem.FileExists(WinPath.Combine(sources, "boot.wim"))
            ? root
            : null;
    }

    private static string CreateFilter()
    {
        string[] windows = [".iso", ".wim", ".esd", ".swm"];
        var linux = LinuxImageProbe.Extensions;
        return $"Images|{Patterns(windows.Union(linux))}|Images Windows|{Patterns(windows)}|Images Linux|{Patterns(linux)}|Tous les fichiers|*.*";

        static string Patterns(IEnumerable<string> extensions) => string.Join(';', extensions.Select(e => "*" + e));
    }

    private static SourceKind KindOf(string imageFile) => new BuildRequest { SourcePath = imageFile }.ResolveSourceKind();
}
