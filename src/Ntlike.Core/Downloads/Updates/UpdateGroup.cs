using System.Globalization;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Updates;

namespace Ntlike.Core.Downloads.Updates;

/// <summary>Éditions que les mêmes mises à jour servent.</summary>
/// <param name="Target">Version cherchée ; sa révision est celle de l'édition la moins à jour.</param>
/// <param name="Indexes">Index des éditions, dans l'ordre de traitement.</param>
public sealed record UpdateGroup(UpdateTarget Target, IReadOnlyList<int> Indexes)
{
    /// <summary>boot.wim et le programme d'installation sont de cette version : la plus récente du support.</summary>
    public bool ServesMedia { get; init; } = true;

    /// <summary>Faux si d'autres éditions de la source, de version inconnue, n'ont pas ces mises à jour.</summary>
    public bool IsWholeSource { get; init; } = true;

    /// <summary>« Windows 11 25H2 x64 (index 1, 3 à 5) ».</summary>
    public string Name => $"{Target.Name} (index {Ranges(Indexes)})";

    /// <summary>
    /// Groupes des éditions à traiter, dans l'ordre de leur première édition, et éditions de version inconnue. Des versions servies par les
    /// mêmes fichiers (24H2 et 25H2) n'en font qu'un, que la plus récente nomme.
    /// </summary>
    public static (IReadOnlyList<UpdateGroup> Groups, IReadOnlyList<WimImageInfo> Unknown) Of(BuildRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var editions = request.KnownImages.Where(i => request.Indexes.Count == 0 || request.Indexes.Contains(i.Index)).ToList();
        return Of(editions);
    }

    /// <inheritdoc cref="Of(BuildRequest)"/>
    public static (IReadOnlyList<UpdateGroup> Groups, IReadOnlyList<WimImageInfo> Unknown) Of(IReadOnlyList<WimImageInfo> editions)
    {
        ArgumentNullException.ThrowIfNull(editions);
        var known = editions.Select(i => (Image: i, Target: UpdateTarget.From(i))).ToList();
        var groups = known
            .Where(e => e.Target is not null)
            .GroupBy(e => (UpdateAdvisor.ServicedAs(e.Target!.Release), e.Target.Architecture, e.Target.Support?.IntegrableUntil))
            .Select(g => new UpdateGroup(Weakest([.. g.Select(e => e.Target!)]), [.. g.Select(e => e.Image.Index)]))
            .ToList();

        // Le programme d'installation d'un support qui réunit plusieurs versions doit être celui de la plus récente ; boot.wim a l'architecture
        // de la première édition.
        var architecture = editions.Select(i => i.Architecture).FirstOrDefault(a => a != ImageArchitecture.Unknown);
        var media = groups.Where(g => g.Target.Architecture == architecture).DefaultIfEmpty(groups.FirstOrDefault()).MaxBy(g => g?.Target.Release.Build);
        return ([.. groups.Select(g => g with { ServesMedia = ReferenceEquals(g, media) })], [.. known.Where(e => e.Target is null).Select(e => e.Image)]);
    }

    /// <summary>
    /// Version de boot.wim et du programme d'installation parmi toutes les éditions d'une source, même celles qui ne sont pas traitées ; null si
    /// la source n'a qu'une version, ou si celles à traiter ne sont pas connues.
    /// </summary>
    /// <param name="editions">Éditions de la source.</param>
    /// <param name="indexes">Éditions à traiter ; vide = toutes.</param>
    public static (UpdateGroup Media, IReadOnlyList<UpdateGroup> All)? OfMedia(IReadOnlyList<WimImageInfo> editions, IReadOnlyCollection<int> indexes)
    {
        ArgumentNullException.ThrowIfNull(editions);
        ArgumentNullException.ThrowIfNull(indexes);
        var all = Of(editions).Groups;
        return all.Count > 1 && Of([.. editions.Where(e => indexes.Count == 0 || indexes.Contains(e.Index))]).Groups.FirstOrDefault(g => g.ServesMedia) is { } media
            ? (all.First(g => g.Indexes.Contains(media.Indexes[0])), all)
            : null;
    }

    /// <summary>« 1, 3 à 5 ».</summary>
    public static string Ranges(IEnumerable<int> indexes)
    {
        var parts = new List<(int First, int Last)>();
        foreach (var index in indexes.Distinct().Order())
        {
            if (parts.Count > 0 && parts[^1].Last == index - 1)
            {
                parts[^1] = (parts[^1].First, index);
            }
            else
            {
                parts.Add((index, index));
            }
        }

        return string.Join(", ", parts.SelectMany(p => p.Last - p.First > 1
            ? [string.Create(CultureInfo.InvariantCulture, $"{p.First} à {p.Last}")]
            : Enumerable.Range(p.First, p.Last - p.First + 1).Select(i => i.ToString(CultureInfo.InvariantCulture))));
    }

    /// <summary>L'édition la moins à jour décide ; une révision ou une date inconnue l'est pour toutes.</summary>
    private static UpdateTarget Weakest(IReadOnlyList<UpdateTarget> targets) => targets.MaxBy(t => t.Release.Build)! with
    {
        Revision = targets.Any(t => t.Revision is null) ? null : targets.Min(t => t.Revision),
        Date = targets.Any(t => t.Date is null) ? null : targets.Min(t => t.Date),

        // L'édition dont le support finit le plus tôt le dit pour les autres.
        Support = targets.Select(t => t.Support).OfType<WindowsSupport>().MinBy(s => s.End),
    };
}
