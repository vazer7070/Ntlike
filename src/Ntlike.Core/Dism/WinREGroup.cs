using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Updates;

namespace Ntlike.Core.Dism;

/// <summary>
/// Éditions qui partagent le même Winre.wim : il est traité une seule fois, avec la première édition du groupe, puis
/// recopié dans les autres (<see cref="ImagePlanner.ReuseWinRE"/>). Sur un support Microsoft, toutes les éditions
/// contiennent le même fichier ; l'exemple de mise à jour dynamique de Microsoft et W10UI procèdent aussi ainsi, et le
/// monter, le mettre à jour et le réexporter pour chaque édition coûterait plusieurs minutes à chaque fois.
/// <para>
/// Rien ne garantit pourtant que les Winre.wim d'une image quelconque soient identiques. À la planification, seules les
/// éditions dont l'architecture, la version, le type d'installation et les langues connus sont les mêmes sont regroupées.
/// À l'exécution, le fichier traité n'est recopié que si l'empreinte SHA-256 du Winre.wim d'origine est la même ; sinon
/// l'édition garde son propre fichier et un avertissement est consigné. <see cref="BuildRequest.ServiceWinREPerEdition"/>
/// impose un traitement séparé.
/// </para>
/// </summary>
/// <param name="ServicedIndex">Édition avec laquelle Winre.wim est traité (la première du groupe).</param>
/// <param name="ReusedBy">Autres éditions du groupe, dans l'ordre de traitement.</param>
internal sealed record WinREGroup(int ServicedIndex, IReadOnlyList<int> ReusedBy)
{
    /// <summary>Winre.wim traité doit être conservé pour d'autres éditions.</summary>
    public bool IsShared => ReusedBy.Count > 0;

    /// <summary>Vrai pour la dernière édition qui a besoin du fichier traité (il peut ensuite être supprimé).</summary>
    public bool IsLastUse(int index) => ReusedBy.Count > 0 && ReusedBy[^1] == index;

    /// <summary>Groupes d'une demande, dans l'ordre de traitement des éditions.</summary>
    /// <param name="request">Demande.</param>
    /// <param name="updates">Mises à jour du preset : deux éditions dont WinRE ne reçoit pas les mêmes ne le partagent pas.</param>
    public static IReadOnlyList<WinREGroup> Create(BuildRequest request, UpdateOptions? updates = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        var editions = PlanBuilder.ResolveEditions(request);
        if (request.ServiceWinREPerEdition)
        {
            return editions.Select(e => new WinREGroup(e.Index, [])).ToList();
        }

        var restricted = (updates?.Packages ?? []).Where(p => p is { Enabled: true, Editions.Count: > 0 } && p.Targets.HasFlag(ImageTargets.WinRE)).ToList();
        return editions
            .GroupBy(e => Key(e.Info) + string.Concat(restricted.Select(p => EditionSelector.Matches(p.Editions, e.Index, e.Info) ? '1' : '0')), StringComparer.Ordinal)
            .Select(g => new WinREGroup(g.First().Index, g.Skip(1).Select(e => e.Index).ToList()))
            .ToList();
    }

    /// <summary>Groupe d'une édition (elle-même seule si elle ne fait pas partie de la demande).</summary>
    public static WinREGroup For(BuildRequest request, int index, UpdateOptions? updates = null) =>
        Create(request, updates).FirstOrDefault(g => g.ServicedIndex == index || g.ReusedBy.Contains(index)) ?? new WinREGroup(index, []);

    /// <summary>
    /// Ce qui distingue deux environnements de récupération parmi les informations de <c>Get-ImageInfo</c>. Les éditions
    /// sans information forment un seul groupe : seule l'empreinte, à l'exécution, peut les départager.
    /// </summary>
    private static string Key(WimImageInfo? info)
    {
        if (info is null)
        {
            return string.Empty;
        }

        var languages = info.Languages.Select(l => l.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase);
        FormattableString key = $"{info.Architecture}|{DismCompatibility.BuildOf(info)}|{info.ServicePackBuild}|{info.InstallationType?.Trim()}|{string.Join(',', languages)}|{info.DefaultLanguage?.Trim()}";
        return FormattableString.Invariant(key).ToUpperInvariant();
    }
}
