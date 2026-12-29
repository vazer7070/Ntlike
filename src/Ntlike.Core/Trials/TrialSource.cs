using Ntlike.Core.Execution;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Trials;

/// <summary>Image d'une construction, à essayer.</summary>
/// <param name="Build">Construction.</param>
/// <param name="Path">Image produite.</param>
public sealed record TrialSource(BuildJournal Build, string Path)
{
    /// <summary>
    /// Image qu'une construction a produite : son ISO d'abord, qui essaie aussi l'installation, puis son disque virtuel, celui
    /// d'Hyper-V en premier, puis son fichier d'images. Null si elle a échoué, ou n'a rien produit qui se démarre.
    /// </summary>
    public static TrialSource? Of(BuildJournal journal)
    {
        ArgumentNullException.ThrowIfNull(journal);
        return journal.State is BuildState.Succeeded or BuildState.CompletedWithErrors
            ? journal.Outputs.Where(o => TrialPlanner.KindOf(o.Path) is not (null or TrialMediaKind.Network))
                .OrderBy(o => TrialPlanner.KindOf(o.Path) switch { TrialMediaKind.Iso => 0, TrialMediaKind.Disk => WinPath.GetExtension(o.Path).ToUpperInvariant() switch { ".VHDX" => 1, ".VHD" => 2, _ => 3 }, _ => 4 })
                .Select(o => new TrialSource(journal, o.Path)).FirstOrDefault()
            : null;
    }

    /// <summary>Dernière construction de ce preset (nom ou fichier) dont l'image se démarre.</summary>
    /// <param name="journals">Constructions, la plus récente d'abord.</param>
    /// <param name="preset">Nom du preset.</param>
    /// <param name="presetFile">Fichier du preset.</param>
    public static TrialSource? Last(IEnumerable<BuildJournal> journals, string preset, string? presetFile)
    {
        ArgumentNullException.ThrowIfNull(journals);
        return journals.Where(j => IsOf(j, preset, presetFile)).Select(Of).FirstOrDefault(s => s is not null);
    }

    /// <summary>Dernière construction réussie de ce preset, même si son image ne se démarre pas seule : le réseau la donne aux machines.</summary>
    /// <param name="journals">Constructions, la plus récente d'abord.</param>
    /// <param name="preset">Nom du preset.</param>
    /// <param name="presetFile">Fichier du preset.</param>
    public static BuildJournal? LastBuild(IEnumerable<BuildJournal> journals, string preset, string? presetFile)
    {
        ArgumentNullException.ThrowIfNull(journals);
        return journals.FirstOrDefault(j => IsOf(j, preset, presetFile) && j.State is BuildState.Succeeded or BuildState.CompletedWithErrors);
    }

    private static bool IsOf(BuildJournal journal, string preset, string? presetFile) =>
        string.Equals(journal.Preset, preset, StringComparison.Ordinal) || (presetFile is not null && journal.PresetFile is not null && WinPath.EqualsPath(journal.PresetFile, presetFile));

    /// <summary>Construction qui a produit ce fichier ; null si elle n'est pas connue.</summary>
    public static BuildJournal? BuildOf(IEnumerable<BuildJournal> journals, string path)
    {
        ArgumentNullException.ThrowIfNull(journals);
        return journals.FirstOrDefault(j => j.Outputs.Exists(o => WinPath.EqualsPath(o.Path, path)));
    }
}
