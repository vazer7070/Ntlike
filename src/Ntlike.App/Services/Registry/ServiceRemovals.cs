using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.App.Services.Registry;

/// <summary>
/// Suppressions de services (<c>services.remove</c>) : noms courts ou motifs à jokers. Un motif précédé de <c>!</c> conserve ce qu'il
/// désigne, quelle que soit sa position.
/// </summary>
public static class ServiceRemovals
{
    private const char Keep = '!';

    /// <summary>Motif qui supprime le service, ou null s'il est conservé.</summary>
    public static string? Find(Preset preset, string service)
    {
        ArgumentNullException.ThrowIfNull(preset);
        ArgumentNullException.ThrowIfNull(service);
        var patterns = preset.Services.Remove.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        return patterns.Any(p => IsKeep(p) && Matches(service, Body(p)))
            ? null
            : patterns.Find(p => !IsKeep(p) && Matches(service, Body(p)));
    }

    /// <summary>Supprime ou conserve un service sans changer le sort des autres.</summary>
    /// <param name="known">Tous les services connus : un motif <c>!</c> trop large est remplacé par le nom de ceux qu'il protégeait.</param>
    public static void Set(Preset preset, string service, bool remove, IReadOnlyCollection<string> known)
    {
        ArgumentNullException.ThrowIfNull(preset);
        ArgumentNullException.ThrowIfNull(known);
        var list = preset.Services.Remove;
        list.RemoveAll(p => p is not null && IsKeep(p) == remove && Body(p).Equals(service, StringComparison.OrdinalIgnoreCase));
        if (remove)
        {
            foreach (var pattern in list.Where(p => !string.IsNullOrWhiteSpace(p) && IsKeep(p) && Matches(service, Body(p))).ToList())
            {
                list.Remove(pattern);
                list.AddRange(known.Where(k => !k.Equals(service, StringComparison.OrdinalIgnoreCase) && Matches(k, Body(pattern))).Select(k => Keep + k));
            }
        }

        if ((Find(preset, service) is not null) != remove)
        {
            list.Add(remove ? service : Keep + service);
        }
    }

    /// <summary>Noms complets de la liste (sans joker), à montrer même si l'image ne les contient pas.</summary>
    public static IEnumerable<string> Names(Preset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        return preset.Services.Remove.Where(p => !string.IsNullOrWhiteSpace(p) && !IsKeep(p) && !Wildcard.HasWildcards(p)).Select(Body);
    }

    private static bool IsKeep(string pattern) => pattern.TrimStart().StartsWith(Keep);

    private static string Body(string pattern) => pattern.Trim().TrimStart(Keep).Trim();

    private static bool Matches(string service, string pattern) => pattern.Length > 0 && Wildcard.IsMatch(service, pattern);
}
