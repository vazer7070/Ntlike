using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Packages;

namespace Ntlike.App.Services.Linux;

/// <summary>Image à laquelle s'applique un preset.</summary>
/// <param name="Distribution">Nom de la distribution (<c>ubuntu</c>), ou null.</param>
/// <param name="Architecture">Architecture, ou null.</param>
public sealed record LinuxPackageTarget(LinuxPackageGraph Graph, LinuxFamily Family, string? Distribution, string? Architecture)
{
    public LinuxRemovalRequest Request(LinuxOptions options) => LinuxRemovalRequest.Of(options, Family, Distribution, Architecture);

    public LinuxRemovalEffect Effect(LinuxOptions options) => Request(options).Effect(Graph);
}

/// <summary>
/// Traduit un choix fait paquet par paquet en lignes de <c>linux.packages</c>, en tenant compte des motifs et des groupes déjà écrits.
/// </summary>
public static class LinuxPackageEdits
{
    /// <summary>Retire des paquets, avec ce qui dépend d'eux.</summary>
    public static void Remove(LinuxOptions options, LinuxPackageTarget target, IReadOnlyCollection<string> names)
    {
        Forget(options, target, names);
        options.Packages.Keep.RemoveAll(names.Contains);
        var chosen = Chosen(options, target);
        options.Packages.Remove.AddRange(names.Where(n => !chosen.Contains(n)));
    }

    /// <summary>Retire des paquets seuls : ce qui dépend d'eux reste.</summary>
    public static void RemoveAlone(LinuxOptions options, LinuxPackageTarget target, IReadOnlyCollection<string> names)
    {
        Forget(options, target, names);
        options.Packages.Keep.RemoveAll(names.Contains);
        options.Packages.RemoveOnly.AddRange(names.Except(options.Packages.RemoveOnly));
    }

    /// <summary>Laisse des paquets dans l'image, qu'ils partent par leur nom, un motif, un groupe ou une dépendance.</summary>
    public static void Restore(LinuxOptions options, LinuxPackageTarget target, IReadOnlyCollection<string> names)
    {
        Forget(options, target, names);
        options.Packages.Remove.AddRange(Chosen(options, target).Where(names.Contains).Order(StringComparer.Ordinal).Select(n => "!" + n).ToList());
        options.Packages.RemoveOnly.AddRange(target.Graph.Choose(options.Packages.RemoveOnly, LinuxRemovalRequest.KeptLanguages(options)).Where(names.Contains).Order(StringComparer.Ordinal).Select(n => "!" + n).ToList());
        var leaving = target.Effect(options).All.ToHashSet(StringComparer.Ordinal);
        options.Packages.Keep.AddRange(names.Where(leaving.Contains).Except(options.Packages.Keep).ToList());
    }

    /// <summary>Garde des paquets quoi qu'il arrive, même si d'autres lignes les retirent plus tard par conséquence.</summary>
    public static void Keep(LinuxOptions options, LinuxPackageTarget target, IReadOnlyCollection<string> names)
    {
        Restore(options, target, names);
        options.Packages.Keep.AddRange(names.Except(options.Packages.Keep).ToList());
    }

    /// <summary>Efface les lignes qui nomment exactement ces paquets.</summary>
    private static void Forget(LinuxOptions options, LinuxPackageTarget target, IReadOnlyCollection<string> names)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(names);
        foreach (var list in new[] { options.Packages.Remove, options.Packages.RemoveOnly })
        {
            list.RemoveAll(l => names.Contains(l?.Trim().TrimStart('!') ?? string.Empty));
        }
    }

    private static IReadOnlySet<string> Chosen(LinuxOptions options, LinuxPackageTarget target)
    {
        var request = target.Request(options);
        return target.Graph.Choose(request.GroupLines.Concat(request.Lines), request.Languages);
    }
}
