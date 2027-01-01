using System.Collections.ObjectModel;
using Ntlike.Core.Components;
using Ntlike.Core.Dism;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Execution;

/// <summary>Élément de l'image retenu par une action DISM dynamique.</summary>
/// <param name="Name">Nom transmis à la commande de suppression (PackageName, identité, nom de fonctionnalité, nom publié).</param>
/// <param name="DisplayName">Nom lisible (DisplayName d'une application, nom d'origine d'un pilote…).</param>
/// <param name="Pattern">Premier motif ayant retenu l'élément.</param>
public sealed record DismPatternMatch(string Name, string DisplayName, string Pattern);

/// <summary>Éléments retenus par une action DISM dynamique.</summary>
public sealed class DismPatternMatches : ReadOnlyCollection<DismPatternMatch>
{
    internal DismPatternMatches(IList<DismPatternMatch> matches, IReadOnlyList<string> unmatchedPatterns, IReadOnlyList<(string Purpose, string Name)>? kept = null)
        : base(matches)
    {
        UnmatchedPatterns = unmatchedPatterns;
        Kept = kept ?? [];
    }

    /// <summary>Éléments désignés par un motif de retrait et conservés pour une fonction protégée.</summary>
    public IReadOnlyList<(string Purpose, string Name)> Kept { get; }

    /// <summary>Motifs de retrait qui ne désignent aucun élément, même conservé (les motifs <c>!</c> n'en font pas partie).</summary>
    public IReadOnlyList<string> UnmatchedPatterns { get; }
}

/// <summary>
/// Résolution des actions DISM dynamiques (<see cref="DismPatternAction"/>) contre le contenu réel de l'image : motifs à
/// jokers (<c>*</c>, <c>?</c>) insensibles à la casse, <c>!</c> pour conserver (<see cref="RemovalPatterns"/>). Utilisé par l'exécuteur et par
/// les interfaces (aperçu de ce qui sera supprimé).
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>Applications provisionnées : DisplayName ou PackageName.</item>
/// <item>Capacités : identité complète ou nom avant le premier <c>~</c> ; les capacités absentes (NotPresent, Removed,
/// UninstallPending) sont ignorées.</item>
/// <item>Fonctionnalités : nom ; seulement les fonctionnalités activées (Enabled, EnablePending), plus les désactivées dont la
/// charge utile est présente si <see cref="DisableFeaturesAction.RemovePayload"/>.</item>
/// <item>Paquets : identité ; paquets absents (NotPresent, Removed, UninstallPending) ignorés.</item>
/// <item>Pilotes : nom publié (<c>oem12.inf</c>) ou nom de fichier d'origine ; pilotes intégrés (inbox) ignorés.</item>
/// </list>
/// L'ordre est celui de la liste DISM ; chaque élément n'apparaît qu'une fois.
/// </remarks>
public static class DismPatternMatcher
{
    /// <summary>Motifs utilisables (non vides, sans espaces de bord ni doublon), <c>!</c> compris.</summary>
    public static IReadOnlyList<string> NormalizePatterns(IEnumerable<string>? patterns) => RemovalPatterns.Normalize(patterns);

    public static DismPatternMatches Match(RemoveProvisionedAppxAction action, IEnumerable<AppxPackageInfo> packages)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(packages);
        return Collect(
            action,
            packages.Where(p => !string.IsNullOrWhiteSpace(p.PackageName)),
            p => p.PackageName,
            p => string.IsNullOrWhiteSpace(p.DisplayName) ? p.PackageName : p.DisplayName,
            p => [p.DisplayName, p.PackageName]);
    }

    public static DismPatternMatches Match(RemoveCapabilitiesAction action, IEnumerable<CapabilityInfo> capabilities)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(capabilities);
        return Collect(
            action,
            capabilities.Where(c => !string.IsNullOrWhiteSpace(c.Name) && !IsAbsent(c.State)),
            c => c.Name,
            c => c.Name,
            c => [c.Name, NameBeforeTilde(c.Name)]);
    }

    public static DismPatternMatches Match(DisableFeaturesAction action, IEnumerable<FeatureInfo> features)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(features);
        return Collect(
            action,
            features.Where(f => !string.IsNullOrWhiteSpace(f.Name) && IsDisableCandidate(f.State, action.RemovePayload)),
            f => f.Name,
            f => f.Name,
            f => [f.Name]);
    }

    public static DismPatternMatches Match(RemovePackagesAction action, IEnumerable<PackageInfo> packages)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(packages);
        return Collect(
            action,
            packages.Where(p => !string.IsNullOrWhiteSpace(p.Identity) && !IsAbsent(p.State)),
            p => p.Identity,
            p => p.Identity,
            p => [p.Identity]);
    }

    public static DismPatternMatches Match(RemoveDriversAction action, IEnumerable<DriverInfo> drivers)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(drivers);
        return Collect(
            action,
            drivers.Where(d => !d.Inbox && !string.IsNullOrWhiteSpace(d.PublishedName)),
            d => d.PublishedName,
            d => string.IsNullOrWhiteSpace(d.OriginalFileName) ? d.PublishedName : $"{d.PublishedName} ({WinPath.GetFileName(d.OriginalFileName)})",
            d => [d.PublishedName, d.OriginalFileName, d.OriginalFileName is null ? null : WinPath.GetFileName(d.OriginalFileName)]);
    }

    /// <summary>Libellé français du type d'élément (pluriel), ex. « applications provisionnées ».</summary>
    public static string KindLabel(DismPatternAction action) => action switch
    {
        RemoveProvisionedAppxAction => "applications provisionnées",
        RemoveCapabilitiesAction => "capacités",
        DisableFeaturesAction => "fonctionnalités",
        RemovePackagesAction => "paquets",
        RemoveDriversAction => "pilotes",
        _ => "éléments",
    };

    /// <summary>Arguments dism.exe de la liste (sans <c>/English</c>, comme les requêtes de <see cref="IDismService"/>).</summary>
    public static string ListArguments(DismPatternAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var image = DismImageRef.Offline(action.ImagePath);
        return action switch
        {
            RemoveProvisionedAppxAction => DismArgs.GetProvisionedAppx(image),
            RemoveCapabilitiesAction => DismArgs.GetCapabilities(image),
            DisableFeaturesAction => DismArgs.GetFeatures(image),
            RemovePackagesAction => DismArgs.GetPackages(image),
            RemoveDriversAction => DismArgs.GetDrivers(image),
            _ => throw new ArgumentOutOfRangeException(nameof(action), action.GetType().Name, "Action DISM dynamique inconnue."),
        };
    }

    /// <summary>Lectures à ajouter à la liste : les fonctionnalités désignées par un motif que DISM ne liste pas (<see cref="DismArgs.UnlistedFeatures"/>).</summary>
    public static IReadOnlyList<string> UnlistedArguments(DismPatternAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (action is not DisableFeaturesAction)
        {
            return [];
        }

        var patterns = RemovalPatterns.Parse(action.Patterns);
        return [.. DismArgs.UnlistedFeatures.Where(f => patterns.Match(f) is not null).Select(f => DismArgs.GetFeatureInfo(DismImageRef.Offline(action.ImagePath), f))];
    }

    /// <summary>
    /// Arguments dism.exe complets de la suppression d'un élément, avec les conventions de
    /// <see cref="DismCommand.Create"/> : <c>/English</c>, <c>/LogPath</c> et <c>/ScratchDir</c> de l'espace de travail.
    /// </summary>
    public static string RemoveArguments(DismPatternAction action, string itemName, WorkspaceLayout layout)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(itemName);
        ArgumentNullException.ThrowIfNull(layout);
        var image = DismImageRef.Offline(action.ImagePath);
        var command = action switch
        {
            RemoveProvisionedAppxAction => DismArgs.RemoveProvisionedAppx(image, itemName),
            RemoveCapabilitiesAction => DismArgs.RemoveCapability(image, itemName),
            DisableFeaturesAction feature => DismArgs.DisableFeature(image, itemName, feature.RemovePayload),
            RemovePackagesAction => DismArgs.RemovePackage(image, itemName),
            RemoveDriversAction => DismArgs.RemoveDriver(image, itemName),
            _ => throw new ArgumentOutOfRangeException(nameof(action), action.GetType().Name, "Action DISM dynamique inconnue."),
        };
        return command
               + " /English " + CommandLine.Option("LogPath", layout.DismLogFile)
               + " " + CommandLine.Option("ScratchDir", layout.ScratchDirectory);
    }

    private static DismPatternMatches Collect<T>(
        DismPatternAction action,
        IEnumerable<T> items,
        Func<T, string> name,
        Func<T, string> displayName,
        Func<T, string?[]> keys)
    {
        var patterns = RemovalPatterns.Parse(action.Patterns);
        var result = new List<DismPatternMatch>();
        var kept = new List<(string, string)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in patterns.IsEmpty ? [] : items)
        {
            var found = patterns.Matching(keys(item)).ToList();
            used.UnionWith(found);
            if (found.Count > 0)
            {
                kept.AddRange(action.Protected.Where(p => keys(item).Any(k => Wildcard.IsMatch(k, p.Pattern))).Select(p => (p.Purpose, displayName(item).Trim())));
            }

            if (patterns.Match(keys(item)) is not { } pattern)
            {
                continue;
            }

            var itemName = name(item).Trim();
            if (seen.Add(itemName))
            {
                result.Add(new DismPatternMatch(itemName, displayName(item).Trim(), pattern));
            }
        }

        return new DismPatternMatches(result, patterns.Remove.Where(p => !used.Contains(p)).ToList(), kept.Distinct().ToList());
    }

    private static string NameBeforeTilde(string identity)
    {
        var index = identity.IndexOf('~', StringComparison.Ordinal);
        return index < 0 ? identity : identity[..index];
    }

    private static bool IsAbsent(InstallState state) =>
        state is InstallState.NotPresent or InstallState.Removed or InstallState.UninstallPending;

    private static bool IsDisableCandidate(FeatureState state, bool removePayload) =>
        state is FeatureState.Enabled or FeatureState.EnablePending
        || (removePayload && state == FeatureState.Disabled);
}
