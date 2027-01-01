using System.Text;
using Ntlike.Core.Languages.Sources;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Planning;

/// <summary>
/// Lecture <b>seule</b> des fichiers d'entrée référencés par le preset, au moment de la planification : fichiers .reg,
/// blob de jonction hors ligne, fichier de réponses personnalisé, contenu des dossiers de pilotes et de mises à jour.
/// Les planificateurs n'accèdent jamais directement au disque : ils passent par cette abstraction, remplacée par
/// <see cref="InMemoryPlanInputs"/> dans les tests. Les chemins sont des chemins Windows de l'ordinateur de
/// construction, jetons déjà développés (<see cref="PlanContext.ExpandTokens"/>).
/// </summary>
/// <remarks>
/// Un fichier situé dans le support (<c>{media}</c>) ou produit par une étape antérieure n'existe pas encore au moment
/// de la planification : ne lire ici que des fichiers fournis par l'utilisateur. Si une entrée est introuvable, le
/// planificateur signale un problème (ou reporte le traitement à l'exécution lorsque c'est possible).
/// </remarks>
public interface IPlanInputs
{
    /// <summary>Faux si les entrées ne peuvent pas être lues (ex. <see cref="NoPlanInputs"/>) : les planificateurs se rabattent sur un traitement à l'exécution.</summary>
    bool IsAvailable { get; }

    bool FileExists(string path);

    bool DirectoryExists(string path);

    /// <summary>Contenu texte (BOM UTF-8, UTF-16 LE/BE détecté ; sinon UTF-8), ou null si le fichier est absent.</summary>
    string? TryReadText(string path);

    /// <summary>Octets du fichier, ou null s'il est absent.</summary>
    byte[]? TryReadBytes(string path);

    /// <summary>Taille en octets, ou null si le fichier est absent.</summary>
    long? GetFileSize(string path);

    /// <summary>Fichiers d'un dossier correspondant au motif (ex. <c>*.inf</c>, insensible à la casse), triés ; vide si le dossier est absent.</summary>
    IReadOnlyList<string> EnumerateFiles(string directory, string searchPattern, bool recurse);

    /// <summary>Taille et date d'un fichier ou du contenu d'un dossier, ou null s'il est absent.</summary>
    Execution.FileStamp? GetStamp(string path) => GetFileSize(path) is { } size ? new Execution.FileStamp(size, DateTimeOffset.UnixEpoch) : null;

    /// <summary>Fichiers d'un ISO, lus sans le monter ; null s'il est absent ou illisible.</summary>
    IReadOnlyList<DiscFile>? ListImage(string path) => null;

    /// <summary>L'ISO de Windows attend une touche au démarrage UEFI ; null si rien ne le dit.</summary>
    bool? WaitsForKey(string path) => null;

    /// <summary>Éditions d'un .wim, d'un .esd ou d'une ISO de Windows, lues sans DISM ; null si elles ne se lisent pas.</summary>
    IReadOnlyList<Imaging.WimImageInfo>? ReadEditions(string path) => null;

    /// <summary>Identifiant d'un .wim, d'un .esd ou d'une partie .swm, commun aux parties d'un même jeu ; null s'il ne se lit pas.</summary>
    Guid? ReadImageId(string path) => null;

    /// <summary>Ce qu'un .msi dit de lui-même ; null s'il est absent ou illisible.</summary>
    PostSetup.MsiPackage? ReadMsi(string path) => null;

    /// <summary>Nom écrit dans un paquet d'application (.msix, .appx et leurs groupes) ; null s'il ne se lit pas.</summary>
    string? ReadAppName(string path) => null;

    /// <summary>Place libre du volume d'un chemin, qui peut ne pas exister encore ; null si elle est inconnue.</summary>
    Execution.VolumeSpace? GetVolumeSpace(string path) => null;
}

/// <summary>Aucune entrée lisible (valeur par défaut) : <see cref="IPlanInputs.IsAvailable"/> vaut faux.</summary>
public sealed class NoPlanInputs : IPlanInputs
{
    public static NoPlanInputs Instance { get; } = new();

    public bool IsAvailable => false;

    public bool FileExists(string path) => false;

    public bool DirectoryExists(string path) => false;

    public string? TryReadText(string path) => null;

    public byte[]? TryReadBytes(string path) => null;

    public long? GetFileSize(string path) => null;

    public IReadOnlyList<string> EnumerateFiles(string directory, string searchPattern, bool recurse) => [];
}

/// <summary>Entrées en mémoire (tests) : chemins Windows insensibles à la casse.</summary>
public sealed class InMemoryPlanInputs : IPlanInputs
{
    private readonly Dictionary<string, byte[]> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> _sizes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IReadOnlyList<DiscFile>> _images = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, bool> _prompts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IReadOnlyList<Imaging.WimImageInfo>> _editions = new(StringComparer.OrdinalIgnoreCase);

    public bool IsAvailable => true;

    /// <summary>Ajoute un fichier vide dont seule la taille compte.</summary>
    public InMemoryPlanInputs AddFile(string path, long size)
    {
        _sizes[WinPath.Normalize(path)] = size;
        return AddBytes(path, []);
    }

    /// <summary>Ajoute un ISO dont seuls les noms de fichiers comptent.</summary>
    public InMemoryPlanInputs AddImage(string path, params string[] files)
    {
        ArgumentNullException.ThrowIfNull(files);
        _images[WinPath.Normalize(path)] = [.. files.Select(f => new DiscFile(f, 1024))];
        return AddBytes(path, []);
    }

    /// <summary>Dit si un ISO attend une touche au démarrage.</summary>
    public InMemoryPlanInputs SetPrompt(string path, bool waits)
    {
        _prompts[WinPath.Normalize(path)] = waits;
        return this;
    }

    /// <summary>Dit les éditions d'une image.</summary>
    public InMemoryPlanInputs SetEditions(string path, params Imaging.WimImageInfo[] editions)
    {
        _editions[WinPath.Normalize(path)] = editions;
        return this;
    }

    /// <summary>Place libre de tous les volumes ; null si elle est inconnue.</summary>
    public Execution.VolumeSpace? Space { get; set; }

    /// <summary>Ajoute un fichier texte (UTF-8 sans BOM, ou l'encodage indiqué, BOM compris).</summary>
    public InMemoryPlanInputs AddText(string path, string content, Encoding? encoding = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        var bytes = encoding is null
            ? Encoding.UTF8.GetBytes(content)
            : [.. encoding.GetPreamble(), .. encoding.GetBytes(content)];
        return AddBytes(path, bytes);
    }

    public InMemoryPlanInputs AddBytes(string path, byte[] content)
    {
        ArgumentNullException.ThrowIfNull(content);
        _files[WinPath.Normalize(path)] = content;
        return this;
    }

    public bool FileExists(string path) => _files.ContainsKey(WinPath.Normalize(path));

    public bool DirectoryExists(string path)
    {
        var prefix = WinPath.DirectoryPrefix(path);
        return _files.Keys.Any(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }

    public string? TryReadText(string path) =>
        _files.TryGetValue(WinPath.Normalize(path), out var bytes) ? PlanInputText.Decode(bytes) : null;

    public byte[]? TryReadBytes(string path) =>
        _files.TryGetValue(WinPath.Normalize(path), out var bytes) ? (byte[])bytes.Clone() : null;

    public Execution.FileStamp? GetStamp(string path)
    {
        List<string> files = FileExists(path) ? [path] : [.. EnumerateFiles(path, "*", recurse: true)];
        return files.Count == 0 ? null : new Execution.FileStamp(files.Sum(f => GetFileSize(f) ?? 0), DateTimeOffset.UnixEpoch, files.Count);
    }

    public IReadOnlyList<DiscFile>? ListImage(string path) => _images.GetValueOrDefault(WinPath.Normalize(path));

    public bool? WaitsForKey(string path) => _prompts.TryGetValue(WinPath.Normalize(path), out var waits) ? waits : null;

    public IReadOnlyList<Imaging.WimImageInfo>? ReadEditions(string path) => _editions.GetValueOrDefault(WinPath.Normalize(path));

    public Guid? ReadImageId(string path) => TryReadBytes(path) is { } bytes ? Imaging.WimEditions.ReadId(() => new MemoryStream(bytes, writable: false)) : null;

    public PostSetup.MsiPackage? ReadMsi(string path) => TryReadBytes(path) is { } bytes ? PostSetup.MsiDatabase.Read(new MemoryStream(bytes, writable: false)) : null;

    public string? ReadAppName(string path) => TryReadBytes(path) is { } bytes ? Components.AppPackage.ReadName(new MemoryStream(bytes, writable: false)) : null;

    public Execution.VolumeSpace? GetVolumeSpace(string path) => Space;

    public long? GetFileSize(string path) =>
        _sizes.TryGetValue(WinPath.Normalize(path), out var size) ? size
        : _files.TryGetValue(WinPath.Normalize(path), out var bytes) ? bytes.LongLength : null;

    public IReadOnlyList<string> EnumerateFiles(string directory, string searchPattern, bool recurse)
    {
        var prefix = WinPath.DirectoryPrefix(directory);
        return _files.Keys
            .Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Where(k => recurse || k.IndexOf('\\', prefix.Length) < 0)
            .Where(k => Wildcard.IsMatch(WinPath.GetFileName(k), searchPattern))
            .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}

/// <summary>Entrées lues sur le disque de l'ordinateur de construction (exécution réelle sous Windows).</summary>
public sealed class PhysicalPlanInputs : IPlanInputs
{
    public static PhysicalPlanInputs Instance { get; } = new();

    public bool IsAvailable => true;

    public bool FileExists(string path) => File.Exists(path);

    public bool DirectoryExists(string path) => Directory.Exists(path);

    public string? TryReadText(string path) => File.Exists(path) ? PlanInputText.Decode(File.ReadAllBytes(path)) : null;

    public byte[]? TryReadBytes(string path) => File.Exists(path) ? File.ReadAllBytes(path) : null;

    public long? GetFileSize(string path) => File.Exists(path) ? new FileInfo(path).Length : null;

    public IReadOnlyList<string> EnumerateFiles(string directory, string searchPattern, bool recurse)
    {
        return Directory.Exists(directory) ? FileTree.Files(directory, searchPattern, recurse) : [];
    }

    public Execution.FileStamp? GetStamp(string path) => new Execution.PhysicalFileSystem().GetStamp(path);

    public IReadOnlyList<DiscFile>? ListImage(string path) => DiscImageCache.List(path);

    public bool? WaitsForKey(string path) => Media.IsoBootPrompt.Waits(path);

    public IReadOnlyList<Imaging.WimImageInfo>? ReadEditions(string path) => Imaging.WimEditions.Read(path);

    public Guid? ReadImageId(string path) => Imaging.WimEditions.ReadId(() => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));

    public PostSetup.MsiPackage? ReadMsi(string path) => ReadFile(path, PostSetup.MsiDatabase.Read);

    public string? ReadAppName(string path) => ReadFile(path, Components.AppPackage.ReadName);

    private static T? ReadFile<T>(string path, Func<Stream, T?> read)
        where T : class
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return read(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    public Execution.VolumeSpace? GetVolumeSpace(string path) => new Execution.PhysicalFileSystem().GetVolumeSpace(path);
}

/// <summary>Décodage des fichiers texte d'entrée (BOM UTF-8, UTF-16 LE/BE, UTF-32 LE ; sinon UTF-8).</summary>
public static class PlanInputText
{
    public static string Decode(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (bytes is [0xEF, 0xBB, 0xBF, ..])
        {
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        }

        if (bytes is [0xFF, 0xFE, 0x00, 0x00, ..])
        {
            return Encoding.UTF32.GetString(bytes, 4, bytes.Length - 4);
        }

        if (bytes is [0xFF, 0xFE, ..])
        {
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        }

        if (bytes is [0xFE, 0xFF, ..])
        {
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        }

        return Encoding.UTF8.GetString(bytes);
    }
}
