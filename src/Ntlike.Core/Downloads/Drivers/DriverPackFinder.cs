using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Ntlike.Core.Downloads.Drivers;

/// <summary>Modèle cherché.</summary>
public sealed record DriverPackQuery
{
    /// <summary>Constructeur ; null = tous.</summary>
    public string? Manufacturer { get; init; }

    /// <summary>Nom du modèle, ou identifiant.</summary>
    public string? Model { get; init; }

    /// <summary>Identifiants annoncés par le firmware ; ils passent avant le nom.</summary>
    public IReadOnlyList<string> Identifiers { get; init; } = [];
}

/// <summary>Rapport entre le système voulu et celui du pack.</summary>
public enum DriverPackFit
{
    /// <summary>Le pack est fait pour ce système.</summary>
    Exact,

    /// <summary>Pack d'une autre version : la plus proche avant, sinon la première après.</summary>
    Closest,

    /// <summary>Système voulu inconnu : le pack le plus récent.</summary>
    Unknown,
}

/// <summary>Pack retenu.</summary>
public sealed record DriverPackChoice(DriverPack Pack, DriverPackFit Fit);

/// <summary>Recherche d'un pack dans les catalogues.</summary>
public static partial class DriverPackFinder
{
    /// <summary>Mots des noms de modèle qui ne les distinguent pas.</summary>
    private static readonly HashSet<string> Noise = new(StringComparer.Ordinal) { "notebook", "pc", "laptop", "computer", "inc" };

    /// <summary>Noms de constructeur qui précèdent parfois celui du modèle, le plus long d'abord ; Alienware fait partie du modèle.</summary>
    private static readonly string[] Prefixes = DriverPackSources.Default.Sources
        .SelectMany(s => s.Aliases.Append(s.Name))
        .Select(n => string.Join(' ', Words(n).Where(w => w != "inc")))
        .Where(n => n != "alienware")
        .Distinct(StringComparer.Ordinal)
        .OrderByDescending(n => n.Length)
        .ToArray();

    /// <summary>
    /// Recherche libre : chaque mot est dans le constructeur, le modèle, un identifiant ou le système ; à défaut, le texte est le nom
    /// complet qu'annonce un firmware (<c>21ML0010FR</c>).
    /// </summary>
    public static IReadOnlyList<DriverPack> Search(IEnumerable<DriverPack> packs, string? text)
    {
        ArgumentNullException.ThrowIfNull(packs);
        var words = Words(text);
        var all = packs as IReadOnlyCollection<DriverPack> ?? packs.ToList();
        var found = all.Where(p => words.Count == 0 || Contains(Fold($"{p.Manufacturer} {p.Model} {string.Join(' ', p.Identifiers)} {p.Os?.Text}"), words)).ToList();
        return Sort(found.Count > 0 ? found : OfModel(all, new DriverPackQuery { Model = text }));
    }

    /// <summary>Par constructeur et modèle, le système le plus récent d'abord.</summary>
    public static IReadOnlyList<DriverPack> Sort(IEnumerable<DriverPack> packs)
    {
        ArgumentNullException.ThrowIfNull(packs);
        return packs
            .OrderBy(p => p.Manufacturer, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.Model, StringComparer.OrdinalIgnoreCase)
            .ThenByDescending(p => p.Os?.Rank)
            .ThenByDescending(p => p.Os?.VersionRank)
            .ToList();
    }

    /// <summary>
    /// Packs d'un modèle : par identifiant, sinon par son nom exact, sinon par un nom qui contient tous ses mots
    /// (<see cref="IsApproaching"/>). Plusieurs modèles restent quand le nom ne suffit pas à les départager.
    /// </summary>
    public static IReadOnlyList<DriverPack> OfModel(IEnumerable<DriverPack> packs, DriverPackQuery query)
    {
        ArgumentNullException.ThrowIfNull(packs);
        ArgumentNullException.ThrowIfNull(query);
        var candidates = packs.Where(p => p.Model.Length > 0 && IsManufacturer(p, query.Manufacturer)).ToList();
        var identifiers = query.Identifiers.Append(query.Model ?? string.Empty).Select(i => i.Trim()).Where(i => i.Length > 0).ToList();
        var name = NormalizeModel(query.Model);
        var byIdentifier = candidates.Where(p => identifiers.Any(i => HasIdentifier(p, i))).ToList();
        if (byIdentifier.Count > 0)
        {
            // Une même carte sert parfois à plusieurs modèles, qui partagent leur pack : le nom départage s'il le peut.
            var named = byIdentifier.Where(p => NormalizeModel(p.Model) == name).ToList();
            return named.Count > 0 ? named : byIdentifier;
        }

        if (name.Length == 0)
        {
            return [];
        }

        var exact = candidates.Where(p => NormalizeModel(p.Model) == name).ToList();
        var words = Words(name);
        return exact.Count > 0 ? exact : candidates.Where(p => Words(p.Model).ToHashSet(StringComparer.Ordinal).IsSupersetOf(words)).ToList();
    }

    /// <summary>Le pack n'a ni le nom du modèle demandé ni un de ses identifiants : seuls les mots de son nom conviennent.</summary>
    public static bool IsApproaching(DriverPack pack, DriverPackQuery query)
    {
        ArgumentNullException.ThrowIfNull(pack);
        ArgumentNullException.ThrowIfNull(query);
        return pack.Model.Length > 0 && !IsNamed(pack, query) && !HasIdentifier(pack, query.Model?.Trim() ?? string.Empty) && !HasCommonIdentifier(pack, query);
    }

    /// <summary>
    /// Le pack est sûrement celui du modèle demandé, sans rien connaître des autres : ni son nom ni ses identifiants ne s'y opposent.
    /// </summary>
    internal static bool IsCertain(DriverPack pack, DriverPackQuery query) =>
        pack.Model.Length == 0
        || HasIdentifier(pack, query.Model?.Trim() ?? string.Empty)
        || (string.IsNullOrWhiteSpace(query.Model)
            ? HasCommonIdentifier(pack, query)
            : IsNamed(pack, query) && (query.Identifiers.Count == 0 || pack.Identifiers.Count == 0 || HasCommonIdentifier(pack, query)));

    /// <summary>Le modèle annonce cet identifiant, ou son début pour un type de machine Lenovo (<c>21ML0010FR</c> : <c>21ML</c>).</summary>
    public static bool HasIdentifier(DriverPack pack, string identifier)
    {
        ArgumentNullException.ThrowIfNull(pack);
        ArgumentNullException.ThrowIfNull(identifier);
        return pack.Identifiers.Contains(identifier, StringComparer.OrdinalIgnoreCase)
            || (identifier.Length == 10 && pack.Manufacturer == "Lenovo" && pack.Identifiers.Contains(identifier[..4], StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>Packs de Windows PE d'un constructeur, valables pour tous ses modèles.</summary>
    public static IReadOnlyList<DriverPack> ForWinPE(IEnumerable<DriverPack> packs, string? manufacturer)
    {
        ArgumentNullException.ThrowIfNull(packs);
        return packs.Where(p => p.Model.Length == 0 && p.Os is { IsWinPE: true } && IsManufacturer(p, manufacturer)).ToList();
    }

    /// <summary>
    /// Pack du système voulu ; à défaut la version la plus proche avant (24H2 puis 23H2, Windows 11 puis 10), sinon la première
    /// après. Null si aucun n'a la bonne architecture.
    /// </summary>
    /// <param name="packs">Packs d'un modèle.</param>
    /// <param name="os">Système voulu ; null = inconnu.</param>
    /// <param name="winPE">Pack pour les images de démarrage ; sans effet si <paramref name="os"/> est connu.</param>
    public static DriverPackChoice? Choose(IEnumerable<DriverPack> packs, DriverPackOs? os, bool winPE = false)
    {
        ArgumentNullException.ThrowIfNull(packs);
        var wanted = os?.IsWinPE ?? winPE;
        var candidates = packs
            .Where(p => p.Os is not null && p.Os.IsWinPE == wanted && (os is null || p.Os.Architecture == os.Architecture))
            .OrderByDescending(p => p.Os!.Rank)
            .ThenByDescending(p => p.Os!.VersionRank)
            .ThenByDescending(p => p.Date)
            .ToList();
        if (candidates.Count == 0)
        {
            return null;
        }

        if (os is null)
        {
            return new DriverPackChoice(candidates[0], DriverPackFit.Unknown);
        }

        var same = candidates.Where(p => p.Os!.Name == os.Name).ToList();
        if ((same.Find(p => os.Version is null || p.Os!.Version == os.Version) ?? same.Find(p => p.Os!.Version is null)) is { } exact)
        {
            return new DriverPackChoice(exact, DriverPackFit.Exact);
        }

        var before = candidates.Find(p => p.Os!.Rank < os.Rank || (p.Os.Rank == os.Rank && p.Os.VersionRank < os.VersionRank));
        return new DriverPackChoice(before ?? candidates[^1], DriverPackFit.Closest);
    }

    /// <summary>Nom comparable d'un modèle : sans constructeur, accents, ponctuation, mots inutiles ni liste de types.</summary>
    internal static string NormalizeModel(string? model)
    {
        var words = Words(Types().Replace(model ?? string.Empty, " ")).Where(w => !Noise.Contains(w)).ToList();
        var folded = " " + string.Join(' ', words) + " ";
        foreach (var name in Prefixes)
        {
            if (folded.StartsWith(" " + name + " ", StringComparison.Ordinal))
            {
                folded = folded[(name.Length + 1)..];
                break;
            }
        }

        return folded.Trim();
    }

    private static bool IsNamed(DriverPack pack, DriverPackQuery query) => NormalizeModel(query.Model) is { Length: > 0 } name && NormalizeModel(pack.Model) == name;

    private static bool HasCommonIdentifier(DriverPack pack, DriverPackQuery query) => query.Identifiers.Any(i => HasIdentifier(pack, i.Trim()));

    private static bool IsManufacturer(DriverPack pack, string? manufacturer) =>
        string.IsNullOrWhiteSpace(manufacturer)
        || pack.Manufacturer.Equals(manufacturer.Trim(), StringComparison.OrdinalIgnoreCase)
        || DriverPackSources.Default.Find(pack.Manufacturer)?.IsNamed(manufacturer) == true;

    private static bool Contains(string folded, List<string> words) => words.All(w => folded.Contains(w, StringComparison.Ordinal));

    private static List<string> Words(string? text) => [.. Fold(text).Split(' ', StringSplitOptions.RemoveEmptyEntries)];

    private static string Fold(string? text)
    {
        var builder = new StringBuilder();
        foreach (var c in (text ?? string.Empty).Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(char.IsLetterOrDigit(c) || c == '.' ? char.ToLowerInvariant(c) : ' ');
            }
        }

        return builder.ToString();
    }

    [GeneratedRegex(@"\(?\btypes?\b.*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Types();
}
