using Ntlike.Core.Imaging;
using Ntlike.Core.Presets;
using Ntlike.Core.Updates;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Downloads.Updates;

/// <summary>
/// Fichiers .msu et .cab que désignent les paquets d'un preset, pour savoir quelles mises à jour y sont déjà. Un dossier est lu selon
/// <see cref="UpdatePackage.Recurse"/> et ses fichiers sont classés comme par le plan ; s'il n'est pas lisible ici, son nom décide.
/// </summary>
public sealed class PresetUpdateFiles
{
    private readonly Dictionary<(string Path, bool Recurse), Content?> _contents = [];

    private PresetUpdateFiles()
    {
    }

    /// <summary>Aucun dossier lu : seuls les noms comptent.</summary>
    public static PresetUpdateFiles NamesOnly { get; } = new();

    /// <summary>Lit les dossiers des paquets activés ; un fichier dont le nom porte un numéro KB ne demande aucune lecture.</summary>
    /// <param name="packages">Paquets du preset.</param>
    /// <param name="resolve">Chemin complet d'un paquet, jetons développés ; null s'il ne peut pas être lu maintenant.</param>
    /// <param name="cancellationToken">Annulation.</param>
    public static PresetUpdateFiles Read(IEnumerable<UpdatePackage> packages, Func<string, string?> resolve, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(packages);
        ArgumentNullException.ThrowIfNull(resolve);
        var files = new PresetUpdateFiles();
        foreach (var package in Unread(packages, files))
        {
            cancellationToken.ThrowIfCancellationRequested();
            files._contents[Key(package)] = resolve(package.Path.Trim()) is { } path ? Read(Local(path), package) : null;
        }

        return files;
    }

    /// <summary>Tous les dossiers de ces paquets ont été lus.</summary>
    public bool Knows(IEnumerable<UpdatePackage> packages)
    {
        ArgumentNullException.ThrowIfNull(packages);
        return Unread(packages, this).Count == 0;
    }

    /// <summary>Un fichier du paquet est cette mise à jour, du bon type, pour cette architecture ou sans architecture connue.</summary>
    internal bool Holds(UpdatePackage package, ImageArchitecture architecture, UpdateKind kind, int kb)
    {
        var content = _contents.GetValueOrDefault(Key(package));
        if (content is null && !IsPackage(package.Path))
        {
            // Une mise à jour du programme d'installation doit être un .cab reconnu, jamais un dossier.
            var folder = UpdateClassifier.ClassifyFolder(package.Path.Trim(), package.Kind) with { Architecture = UpdateClassifier.Classify(package.Path.Trim()).Architecture };
            return kind != UpdateKind.SetupDynamicUpdate && IsFor(folder, architecture)
                && (folder.KindSource == UpdateKindSource.Default || folder.Kind == kind) && UpdateStore.IsFileOf(folder.Path, kb);
        }

        return FilesOf(package, content).Any(f => IsFor(f, architecture) && (f.KindSource == UpdateKindSource.Default || f.Kind == kind) && kind switch
        {
            UpdateKind.Cumulative => IsNamed(f, content, kb) && (f.KbNumber is not null || f.Extension == ".msu"),
            UpdateKind.SetupDynamicUpdate => f.Kind == kind && f.Extension == ".cab" && UpdateStore.IsFileOf(f.Path, kb),
            _ => UpdateStore.IsFileOf(f.Path, kb),
        });
    }

    /// <summary>Le paquet, de type automatique, ne contient que des fichiers de cette mise à jour dont le nom ne dit pas le type.</summary>
    internal bool IsUntyped(UpdatePackage package, ImageArchitecture architecture, UpdateKind kind, int kb)
    {
        var content = _contents.GetValueOrDefault(Key(package));
        return package.Kind == UpdateKind.Auto && (content is not null || IsPackage(package.Path)) && FilesOf(package, content) is { Count: > 0 } files
            && files.All(f => f is { KindSource: UpdateKindSource.Default, Kind: UpdateKind.Other } && IsFor(f, architecture) && IsNamed(f, content, kb)
                && (kind != UpdateKind.SetupDynamicUpdate || f.Extension == ".cab"));
    }

    private static List<UpdatePackage> Unread(IEnumerable<UpdatePackage> packages, PresetUpdateFiles files) => packages.Where(p =>
        p is { Enabled: true } && !string.IsNullOrWhiteSpace(p.Path) && !files._contents.ContainsKey(Key(p))
        && !(IsPackage(p.Path) && UpdateClassifier.Classify(p.Path.Trim()).KbNumber is not null)).ToList();

    private static Content? Read(string path, UpdatePackage package)
    {
        try
        {
            if (Directory.Exists(path))
            {
                return new Content(path, Packages(path, package.Recurse));
            }

            if (!File.Exists(path))
            {
                return null;
            }

            // Un fichier sans numéro KB : ceux de son dossier disent s'il y est seul. Un autre type de fichier n'est pas un paquet.
            return new Content(null, IsPackage(path) ? Packages(Path.GetDirectoryName(path)!, recurse: false) : []);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static List<string> Packages(string folder, bool recurse) => UpdateClassifier.PackageExtensions
        .SelectMany(e => FileTree.Files(folder, "*" + e, recurse))
        .Where(f => !UpdateClassifier.IgnoredFileNames.Contains(Path.GetFileName(f).ToLowerInvariant()))
        .ToList();

    private static List<UpdateFileInfo> FilesOf(UpdatePackage package, Content? content) =>
        content?.Folder is { } folder ? content.Files.Select(f => UpdateClassifier.Classify(f, package.Kind, folder)).ToList()
        : content is null || content.Files.Count > 0 ? [UpdateClassifier.Classify(package.Path.Trim(), package.Kind)]
        : [];

    /// <summary>Comme le plan : seules deux architectures connues et différentes écartent un fichier.</summary>
    private static bool IsFor(UpdateFileInfo file, ImageArchitecture architecture) =>
        architecture == ImageArchitecture.Unknown || file.Architecture == ImageArchitecture.Unknown || file.Architecture == architecture;

    /// <summary>Le fichier porte le numéro, ou il n'en porte aucun et il est le seul de son dossier « KB… ».</summary>
    private static bool IsNamed(UpdateFileInfo file, Content? content, int kb) => file.KbNumber == kb
        || (file.KbNumber is null && UpdateStore.IsFileOf(file.Path, kb)
            && content?.Files.Count(f => WinPath.GetExtension(f).Equals(file.Extension, StringComparison.OrdinalIgnoreCase)
                && (content.Folder is null || WinPath.EqualsPath(WinPath.GetDirectoryName(WinPath.Normalize(f)), WinPath.GetDirectoryName(file.Path)))) is null or 1);

    private static (string, bool) Key(UpdatePackage package) => (package.Path.Trim(), package.Recurse);

    private static bool IsPackage(string path) => UpdateClassifier.PackageExtensions.Contains(WinPath.GetExtension(path.Trim()).ToLowerInvariant());

    /// <summary>Hors de Windows, un chemin du système garde ses barres obliques (essais, plan fait ailleurs).</summary>
    private static string Local(string path) => OperatingSystem.IsWindows() || !path.StartsWith('\\') ? path : path.Replace('\\', '/');

    /// <param name="Folder">Dossier du paquet ; null si le paquet est un fichier.</param>
    /// <param name="Files">Fichiers .msu et .cab du paquet, ou du dossier qui contient le fichier.</param>
    private sealed record Content(string? Folder, IReadOnlyList<string> Files);
}
