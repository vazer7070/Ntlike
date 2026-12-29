using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Downloads.Drivers;

/// <summary>Pack gardé sur le disque : un dossier de pilotes, et les modèles qui s'en servent.</summary>
public sealed record ShelvedDriverPack
{
    /// <summary>Dossier des pilotes.</summary>
    public required string Folder { get; init; }

    /// <summary>Packs que ce dossier sert : des modèles différents peuvent partager la même archive.</summary>
    public required IReadOnlyList<DriverPack> Packs { get; init; }

    /// <summary>Notes de ces packs.</summary>
    internal IReadOnlyList<string> Notes { get; init; } = [];

    public required long SizeBytes { get; init; }

    /// <summary>Dernière construction, ou téléchargement, qui s'en est servi.</summary>
    public required DateTimeOffset LastUsed { get; init; }

    /// <summary>Une révision plus récente du même pack (modèle et système) est aussi sur le disque.</summary>
    public bool IsSuperseded { get; init; }

    public DriverPack Pack => Packs[0];
}

/// <summary>Packs gardés sur le disque : ce qu'ils pèsent, ce qui sert encore, et leur suppression.</summary>
public static class DriverPackShelf
{
    /// <summary>Packs extraits sous une racine, par constructeur et modèle, le plus récent d'abord.</summary>
    public static IReadOnlyList<ShelvedDriverPack> Read(string root, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        var shelved = DriverPackStore.ReadNotes(root).GroupBy(n => n.Stored.Folder, StringComparer.OrdinalIgnoreCase).Select(g =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new ShelvedDriverPack
            {
                Folder = g.Key,
                Packs = [.. g.Select(n => n.Stored.Pack).OrderBy(p => p.Model, StringComparer.OrdinalIgnoreCase)],
                Notes = [.. g.Select(n => n.Path)],
                SizeBytes = SizeOf(g.Key),
                LastUsed = g.Max(n => LastWrite(n.Path)),
            };
        }).ToList();
        return [.. shelved
            .Select(s => s with { IsSuperseded = s.Packs.All(p => shelved.Exists(o => o != s && o.Packs.Any(q => Replaces(q, p)))) })
            .OrderBy(s => s.Pack.Manufacturer, StringComparer.OrdinalIgnoreCase).ThenBy(s => s.Pack.Model, StringComparer.OrdinalIgnoreCase)
            .ThenBy(s => s.Pack.Os?.Text, StringComparer.OrdinalIgnoreCase).ThenByDescending(s => s.Pack.Date)];
    }

    /// <summary>Packs qu'aucun de ces presets ne demande.</summary>
    public static IReadOnlyList<ShelvedDriverPack> Unused(IEnumerable<ShelvedDriverPack> packs, IEnumerable<Preset> presets)
    {
        ArgumentNullException.ThrowIfNull(packs);
        ArgumentNullException.ThrowIfNull(presets);
        var wanted = presets.SelectMany(References).Where(DriverPackResolver.IsDescribed).ToList();
        return [.. packs.Where(s => !s.Packs.Any(p => wanted.Exists(r => Serves(p, r))))];
    }

    /// <summary>
    /// Supprime un pack et ses notes. Les notes partent d'abord : une suppression interrompue ne laisse jamais passer un dossier incomplet pour un pack.
    /// </summary>
    /// <exception cref="IOException">Un fichier est encore ouvert.</exception>
    public static void Delete(string root, ShelvedDriverPack pack)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentNullException.ThrowIfNull(pack);
        if (!Path.GetFullPath(pack.Folder).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Ce dossier n'est pas celui d'un pack : " + pack.Folder);
        }

        foreach (var note in pack.Notes)
        {
            File.Delete(note);
        }

        if (Directory.Exists(pack.Folder))
        {
            FileTree.Delete(pack.Folder);
        }

        // Les dossiers du modèle et du constructeur ne restent pas vides.
        foreach (var folder in pack.Notes.Append(pack.Folder).Select(Path.GetDirectoryName).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            for (var parent = folder; parent.Length > Path.TrimEndingDirectorySeparator(root).Length && Directory.Exists(parent) && !Directory.EnumerateFileSystemEntries(parent).Any(); parent = Path.GetDirectoryName(parent)!)
            {
                Directory.Delete(parent);
            }
        }
    }

    /// <summary>Note qu'un pack vient de servir ; sans effet si la note ne peut pas être touchée.</summary>
    internal static void MarkUsed(string root, string folder)
    {
        try
        {
            foreach (var note in DriverPackStore.ReadNotes(root).Where(n => n.Stored.Folder.Equals(folder, StringComparison.OrdinalIgnoreCase)))
            {
                File.SetLastWriteTimeUtc(note.Path, DateTime.UtcNow);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // La date ne sert qu'au ménage.
        }
    }

    private static bool Replaces(DriverPack newer, DriverPack older) =>
        !newer.IsSameArchive(older) && newer.Date is { } date && older.Date is { } other && date > other
        && newer.Manufacturer.Equals(older.Manufacturer, StringComparison.OrdinalIgnoreCase)
        && newer.Model.Equals(older.Model, StringComparison.OrdinalIgnoreCase)
        && string.Equals(newer.Os?.Text, older.Os?.Text, StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<DriverPackReference> References(Preset preset) => (preset.Drivers?.Packs ?? [])
        .Concat((preset.Deployment?.Fog?.ModelDrivers?.Models ?? []).Select(m => m?.Pack))
        .OfType<DriverPackReference>();

    private static bool Serves(DriverPack pack, DriverPackReference reference) => string.IsNullOrWhiteSpace(reference.Address)
        ? DriverPackFinder.OfModel([pack], DriverPackResolver.QueryOf(reference)).Count > 0
            || (pack.Model.Length == 0 && DriverPackFinder.ForWinPE([pack], reference.Manufacturer).Count > 0)
        : pack.Address.Equals(reference.Address.Trim(), StringComparison.OrdinalIgnoreCase);

    private static long SizeOf(string folder)
    {
        try
        {
            return new DirectoryInfo(folder).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }).Sum(f => f.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static DateTimeOffset LastWrite(string path)
    {
        try
        {
            return new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return DateTimeOffset.MinValue;
        }
    }
}
