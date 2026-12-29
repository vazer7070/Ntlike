using System.Text.RegularExpressions;
using Ntlike.Core.Inventory;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Languages;

/// <summary>Langue présente dans une image, d'après ses paquets.</summary>
/// <param name="Tag">Langue.</param>
/// <param name="HasInterface">Son interface est installée.</param>
/// <param name="Features">Ses composants installés, dans l'ordre d'ajout.</param>
public sealed partial record ImageLanguage(string Tag, bool HasInterface, IReadOnlyList<LanguageFeature> Features)
{
    public string Name => LanguageCatalog.NameOf(Tag);

    /// <summary>Nom, étiquette et composants.</summary>
    public string Display => $"{Name} ({Tag})" + (HasInterface ? string.Empty : ", sans interface") + (Features.Count > 0 ? " : " + string.Join(", ", Features.Select(LanguageCapability.LabelOf)) : string.Empty);

    /// <summary>Langues d'une image, de WinRE ou de boot.wim ; celles qui ont une interface d'abord.</summary>
    /// <param name="packages">Paquets lus par <see cref="IImageInventory.GetPackagesAsync"/>.</param>
    public static IReadOnlyList<ImageLanguage> Of(IEnumerable<ImageCbsPackageInfo> packages)
    {
        ArgumentNullException.ThrowIfNull(packages);
        return FromIdentities(packages.Where(p => p.IsInstalled).Select(p => p.Identity));
    }

    /// <summary>Même lecture, à partir des identités seules.</summary>
    public static IReadOnlyList<ImageLanguage> FromIdentities(IEnumerable<string> identities)
    {
        ArgumentNullException.ThrowIfNull(identities);
        var found = new Dictionary<string, (bool HasInterface, HashSet<LanguageFeature> Features)>(StringComparer.OrdinalIgnoreCase);
        (bool HasInterface, HashSet<LanguageFeature> Features) Get(string tag) => found.TryGetValue(tag, out var value) ? value : (false, []);
        foreach (var identity in identities)
        {
            var parts = identity.Split('~');
            if (parts.Length > 3 && parts[3].Length > 0 && Pack().IsMatch(parts[0]))
            {
                var tag = LanguageCatalog.Normalize(parts[3]);
                found[tag] = (true, Get(tag).Features);
            }
            else if (Feature().Match(parts[0]) is { Success: true } match && Enum.TryParse<LanguageFeature>(match.Groups[1].Value, ignoreCase: true, out var feature) && feature != LanguageFeature.Fonts)
            {
                var tag = LanguageCatalog.Normalize(match.Groups[2].Value);
                var language = Get(tag);
                language.Features.Add(feature);
                found[tag] = language;
            }
        }

        return
        [
            .. found.OrderBy(f => f.Value.HasInterface ? 0 : 1).ThenBy(f => f.Key, StringComparer.OrdinalIgnoreCase)
                .Select(f => new ImageLanguage(f.Key, f.Value.HasInterface, [.. LanguageCapability.Order.Where(f.Value.Features.Contains)])),
        ];
    }

    /// <summary>Module linguistique d'une édition, module d'interface, ou langue de Windows PE.</summary>
    [GeneratedRegex(@"\A(?:Microsoft-Windows-(?:Client|Server|Lip|WinPE)-Language-?Pack|WinPE-LanguagePack|Microsoft-Windows-LanguagePack).*-Package\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Pack();

    [GeneratedRegex(@"\AMicrosoft-Windows-LanguageFeatures-([a-z]+)-([a-z]{2,3}(?:-[a-z0-9]+)+)-Package\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Feature();
}
