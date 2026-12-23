using System.Text.RegularExpressions;

namespace Ntlike.Core.Downloads.Linux;

/// <summary>Lit les empreintes publiées : <c>SHA256SUMS</c>, <c>CHECKSUM</c> au format de GNU ou de BSD, ou petit fichier à côté d'une image.</summary>
internal static partial class ChecksumList
{
    /// <summary>Suffixes d'un fichier d'empreinte propre à une image, le meilleur d'abord.</summary>
    private static readonly string[] Suffixes = [".sha256", ".sha256sum", ".sha256.txt", ".checksum", ".sha512", ".sha512sum", ".sha1", ".md5"];

    /// <summary>Fichiers d'empreintes d'un dossier, le meilleur d'abord.</summary>
    public static IEnumerable<FolderEntry> In(IEnumerable<FolderEntry> folder) =>
        folder.Where(e => !e.IsFolder && Collective().IsMatch(e.Name) && !LinuxFileNames.IsImage(StripSuffix(e.Name)))
            .OrderByDescending(e => Rank(e.Name)).ThenBy(e => e.Name, StringComparer.Ordinal);

    /// <summary>Fichier d'empreinte propre à une image, ou null.</summary>
    public static FolderEntry? For(string fileName, IReadOnlyDictionary<string, FolderEntry> folder) =>
        Suffixes.SelectMany(s => new[] { s, s.ToUpperInvariant() }).Select(s => folder.GetValueOrDefault(fileName + s)).FirstOrDefault(e => e is { IsFolder: false });

    /// <summary>Taille des empreintes annoncée par le nom d'une liste : 5 pour SHA-256, 1 pour MD5, 3 si le nom ne dit rien.</summary>
    public static int Rank(string name) =>
        name.Contains("256", StringComparison.Ordinal) ? 5
        : name.Contains("512", StringComparison.Ordinal) ? 4
        : name.Contains("sha1", StringComparison.OrdinalIgnoreCase) ? 2
        : name.Contains("md5", StringComparison.OrdinalIgnoreCase) ? 1
        : 3;

    /// <summary>Empreintes par nom de fichier, avec les tailles données en commentaire par Fedora et Rocky (<c># x.iso: 123 bytes</c>).</summary>
    public static IReadOnlyDictionary<string, (string Checksum, long? Size)> Read(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var sizes = new Dictionary<string, long>(StringComparer.Ordinal);
        var files = new Dictionary<string, (string Checksum, long? Size)>(StringComparer.Ordinal);
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (SizeComment().Match(line) is { Success: true } size && long.TryParse(size.Groups["size"].Value, out var bytes))
            {
                sizes[NameOf(size.Groups["name"].Value)] = bytes;
                continue;
            }

            var match = Bsd().Match(line) is { Success: true } bsd ? bsd : Gnu().Match(line);
            if (!match.Success || FileChecksum.AlgorithmOf(match.Groups["hash"].Value) is null)
            {
                continue;
            }

            var name = NameOf(match.Groups["name"].Value);
            var hash = match.Groups["hash"].Value.ToLowerInvariant();
            if (!files.TryGetValue(name, out var known) || FileChecksum.Strength(hash) > FileChecksum.Strength(known.Checksum))
            {
                files[name] = (hash, null);
            }
        }

        return files.ToDictionary(f => f.Key, f => (f.Value.Checksum, sizes.TryGetValue(f.Key, out var size) ? (long?)size : null), StringComparer.Ordinal);
    }

    /// <summary>Empreinte d'une image dans son propre fichier : la ligne qui la nomme, sinon la seule empreinte du fichier.</summary>
    public static string? ReadSingle(string text, string fileName)
    {
        var files = Read(text);
        if (files.TryGetValue(fileName, out var named))
        {
            return named.Checksum;
        }

        // « latest » peut désigner une image datée : le fichier n'a alors qu'une ligne.
        var hashes = Hash().Matches(text).Select(m => m.Value.ToLowerInvariant()).Distinct(StringComparer.Ordinal).ToList();
        return hashes.Count == 1 && FileChecksum.AlgorithmOf(hashes[0]) is not null ? hashes[0] : null;
    }

    private static string NameOf(string path) => path.Trim()[(path.Trim().LastIndexOf('/') + 1)..];

    private static string StripSuffix(string name) =>
        Suffixes.FirstOrDefault(s => name.EndsWith(s, StringComparison.OrdinalIgnoreCase)) is { } suffix ? name[..^suffix.Length] : name;

    [GeneratedRegex(@"^(?:(?:sha(?:1|256|512)|md5)sums?(?:\.txt)?|(?:.*-)?checksums?(?:\.txt)?(?:\.sha\d+)?|.*-(?:sha(?:256|512))sums?)$", RegexOptions.IgnoreCase)]
    private static partial Regex Collective();

    [GeneratedRegex(@"^(?<hash>[0-9A-Fa-f]{32,128})\s+\*?(?<name>\S.*)$")]
    private static partial Regex Gnu();

    [GeneratedRegex(@"^(?:SHA\d+|MD5)\s*\((?<name>[^)]+)\)\s*=\s*(?<hash>[0-9A-Fa-f]{32,128})$", RegexOptions.IgnoreCase)]
    private static partial Regex Bsd();

    [GeneratedRegex(@"^#\s*(?<name>\S+):\s*(?<size>\d+) bytes$")]
    private static partial Regex SizeComment();

    [GeneratedRegex(@"(?<![0-9A-Fa-f])(?:[0-9A-Fa-f]{128}|[0-9A-Fa-f]{96}|[0-9A-Fa-f]{64}|[0-9A-Fa-f]{40}|[0-9A-Fa-f]{32})(?![0-9A-Fa-f])")]
    private static partial Regex Hash();
}
