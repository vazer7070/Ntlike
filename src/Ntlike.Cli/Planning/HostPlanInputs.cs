using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Languages.Sources;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Cli.Planning;

/// <summary>
/// Lecture des fichiers d'entrée du preset sur cet ordinateur. Le moteur manipule des chemins Windows : ils sont traduits
/// vers le système local quand c'est possible, y compris quand la planification n'a pas lieu sur l'ordinateur de
/// construction (dossier du preset déplacé avec <c>--preset-dir</c>, système autre que Windows).
/// </summary>
/// <remarks>
/// Un chemin Windows sans équivalent local (<c>D:\Pilotes</c>, <c>\\serveur\partage</c>) ne peut pas être vérifié : il est
/// mémorisé dans <see cref="UnverifiablePaths"/> et l'appelant replanifie sans vérification des fichiers au lieu de
/// signaler à tort un fichier introuvable. La source de la construction est supposée présente sur l'ordinateur de
/// construction.
/// </remarks>
internal sealed class HostPlanInputs : IPlanInputs
{
    private readonly IHostEnvironment _host;
    private readonly string? _mappedDirectory;
    private readonly string? _localDirectory;
    private readonly string? _assumedSource;
    private readonly string[] _assumedPaths;
    private readonly SortedSet<string> _unverifiable = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="host">Système hôte (chemins accessibles).</param>
    /// <param name="mappedDirectory">Dossier Windows à lire dans <paramref name="localDirectory"/> (dossier du preset sur l'ordinateur de construction), ou null.</param>
    /// <param name="localDirectory">Dossier local correspondant.</param>
    /// <param name="assumedSource">Source de la construction, supposée présente quand elle n'est pas accessible ici.</param>
    /// <param name="assumedPaths">Autres dossiers supposés présents, avec leur contenu (ex. module WinPE de l'ADK).</param>
    public HostPlanInputs(IHostEnvironment host, string? mappedDirectory, string? localDirectory, string? assumedSource, IReadOnlyList<string>? assumedPaths = null)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _assumedPaths = (assumedPaths ?? []).Select(p => WinPath.TrimTrailingSeparator(WinPath.Normalize(p))).ToArray();
        _mappedDirectory = string.IsNullOrWhiteSpace(mappedDirectory) ? null : WinPath.TrimTrailingSeparator(WinPath.Normalize(mappedDirectory));
        _localDirectory = localDirectory;
        _assumedSource = string.IsNullOrWhiteSpace(assumedSource) ? null : WinPath.TrimTrailingSeparator(WinPath.Normalize(assumedSource));
    }

    public bool IsAvailable => true;

    /// <summary>Chemins demandés par la planification sans équivalent sur ce système.</summary>
    public IReadOnlyCollection<string> UnverifiablePaths => _unverifiable;

    public bool FileExists(string path) =>
        Resolve(path, out var unverifiable) is { } local
            ? PhysicalPlanInputs.Instance.FileExists(local)
            : unverifiable && (IsAssumedSourceFile(path) || IsAssumed(path));

    public bool DirectoryExists(string path) =>
        Resolve(path, out var unverifiable) is { } local
            ? PhysicalPlanInputs.Instance.DirectoryExists(local)
            : unverifiable && ((_assumedSource is not null && WinPath.EqualsPath(path, _assumedSource)) || IsAssumed(path));

    public string? TryReadText(string path) => Resolve(path, out _) is { } local ? PhysicalPlanInputs.Instance.TryReadText(local) : null;

    public byte[]? TryReadBytes(string path) => Resolve(path, out _) is { } local ? PhysicalPlanInputs.Instance.TryReadBytes(local) : null;

    public long? GetFileSize(string path) => Resolve(path, out _) is { } local ? PhysicalPlanInputs.Instance.GetFileSize(local) : null;

    public FileStamp? GetStamp(string path) => Resolve(path, out _) is { } local ? PhysicalPlanInputs.Instance.GetStamp(local) : null;

    public IReadOnlyList<DiscFile>? ListImage(string path) => Resolve(path, out _) is { } local ? PhysicalPlanInputs.Instance.ListImage(local) : null;

    public bool? WaitsForKey(string path) => Resolve(path, out _) is { } local ? PhysicalPlanInputs.Instance.WaitsForKey(local) : null;

    public IReadOnlyList<WimImageInfo>? ReadEditions(string path) => Resolve(path, out _) is { } local ? PhysicalPlanInputs.Instance.ReadEditions(local) : null;

    public Guid? ReadImageId(string path) => Resolve(path, out _) is { } local ? PhysicalPlanInputs.Instance.ReadImageId(local) : null;

    public Core.PostSetup.MsiPackage? ReadMsi(string path) => Resolve(path, out _) is { } local ? PhysicalPlanInputs.Instance.ReadMsi(local) : null;

    public string? ReadAppName(string path) => Resolve(path, out _) is { } local ? PhysicalPlanInputs.Instance.ReadAppName(local) : null;

    public VolumeSpace? GetVolumeSpace(string path) => HostPaths.ToLocal(path) is { } local ? PhysicalPlanInputs.Instance.GetVolumeSpace(local) : null;

    public IReadOnlyList<string> EnumerateFiles(string directory, string searchPattern, bool recurse)
    {
        if (Resolve(directory, out _) is not { } local || !Directory.Exists(local))
        {
            return [];
        }

        // Les chemins restitués gardent la forme demandée : l'appelant en retire le préfixe.
        var prefix = WinPath.TrimTrailingSeparator(WinPath.Normalize(directory));
        return PhysicalPlanInputs.Instance.EnumerateFiles(local, searchPattern, recurse)
            .Select(f => WinPath.Combine(prefix, Path.GetRelativePath(local, f)))
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Fichier ou dossier local existant qui correspond à un chemin du plan ; null s'il est absent ou inaccessible ici.</summary>
    public string? FindLocal(string path) => Resolve(path, out _) is { } local ? HostPaths.FindExisting(local) : null;

    /// <summary>Chemin local existant ou non ; null si le chemin n'a pas d'équivalent ici (<paramref name="unverifiable"/>).</summary>
    private string? Resolve(string path, out bool unverifiable)
    {
        unverifiable = false;
        var normalized = WinPath.TrimTrailingSeparator(WinPath.Normalize(path));
        string? local;
        if (_mappedDirectory is not null && _localDirectory is not null && WinPath.IsUnder(normalized, _mappedDirectory))
        {
            var relative = normalized[_mappedDirectory.Length..].TrimStart(WinPath.Separator).Replace(WinPath.Separator, Path.DirectorySeparatorChar);
            local = relative.Length == 0 ? _localDirectory : Path.Combine(_localDirectory, relative);
        }
        else
        {
            local = _host.ToLocalPath(normalized);
        }

        if (local is null)
        {
            unverifiable = true;
            if ((_assumedSource is null || !WinPath.IsUnder(normalized, _assumedSource)) && !IsAssumed(normalized))
            {
                _unverifiable.Add(normalized);
            }

            return null;
        }

        return HostPaths.FindExisting(local) ?? local;
    }

    private bool IsAssumed(string path) => Array.Exists(_assumedPaths, p => WinPath.EqualsPath(path, p) || WinPath.IsUnder(path, p));

    /// <summary>La source elle-même, ou l'image d'installation d'un dossier de support : supposées présentes.</summary>
    private bool IsAssumedSourceFile(string path) =>
        _assumedSource is not null
        && (WinPath.EqualsPath(path, _assumedSource)
            || WinPath.EqualsPath(path, WinPath.Combine(_assumedSource, "sources", "install.wim"))
            || WinPath.EqualsPath(path, WinPath.Combine(_assumedSource, "sources", "boot.wim")));
}
