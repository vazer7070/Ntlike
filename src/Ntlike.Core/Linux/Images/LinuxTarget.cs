using System.Globalization;
using Ntlike.Core.Linux.Hosts;

namespace Ntlike.Core.Linux.Images;

/// <summary>Nature d'un système modifié.</summary>
public enum LinuxTargetKind
{
    /// <summary>Système livré ou installé.</summary>
    Installed,

    /// <summary>Session live, qui porte le programme d'installation.</summary>
    Live,
}

/// <summary>
/// Système modifié par un plan : celui d'une variante de l'image, dans une langue, ou la session live. Les modules sont planifiés une
/// fois par cible, comme pour chaque édition de Windows.
/// </summary>
public sealed record LinuxTarget
{
    /// <summary>
    /// Identifiant unique dans l'image (<c>ubuntu-server</c>, <c>ubuntu-desktop-fr</c>, <c>live</c>) : nom de la couche ajoutée, des dossiers et des
    /// étapes. Tiré de l'image, il est réduit à des caractères sans effet dans un script ; <see cref="LinuxVariant.Id"/> garde l'original.
    /// </summary>
    public required string Id { get; init; }

    /// <summary>Nom montré à l'utilisateur.</summary>
    public required string Name { get; init; }

    public LinuxTargetKind Kind { get; init; }

    public LinuxVariant? Variant { get; init; }

    /// <summary>Langue de la couche employée, ou null.</summary>
    public string? Language { get; init; }

    /// <summary>Couches à empiler, de la plus basse à la plus haute ; vide pour un installeur ou un disque.</summary>
    public IReadOnlyList<LinuxLayer> Layers { get; init; } = [];
}

/// <summary>Cibles d'une image d'après les choix du preset (<c>linux.image</c>) : une seule règle pour le plan et l'interface.</summary>
public static class LinuxTargets
{
    /// <summary>Choix d'aucune variante : seule la session live est modifiée.</summary>
    public const string None = "none";

    /// <summary>Cibles, dans l'ordre de l'image ; la session live vient en dernier.</summary>
    public static IReadOnlyList<LinuxTarget> Of(LinuxImageInfo image, LinuxImageOptions options)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(options);
        var layers = image.Layers.ToDictionary(l => l.Name, StringComparer.Ordinal);
        var targets = new List<LinuxTarget>();
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var variant in image.Variants.Where(v => IsChosen(v, options)))
        {
            var name = variant.Name ?? variant.Id;
            var stack = Stack(variant.Layers);
            var languages = variant.Languages.Where(l => options.Languages.Contains(l.Key, StringComparer.OrdinalIgnoreCase)).ToList();
            if (languages.Count == 0)
            {
                targets.Add(new LinuxTarget { Id = Id(variant.Id), Name = name, Variant = variant, Layers = stack });
            }

            foreach (var (language, layer) in languages)
            {
                targets.Add(new LinuxTarget
                {
                    Id = Id($"{variant.Id}-{language.ToLowerInvariant()}"),
                    Name = $"{name} ({language})",
                    Variant = variant,
                    Language = language,
                    Layers = [.. stack, .. Stack([layer])],
                });
            }
        }

        if (image.Variants.Count == 0)
        {
            targets.Add(new LinuxTarget { Id = "system", Name = image.Name ?? image.Label ?? "Système", Layers = image.Layers });
        }

        if (options.ModifyLive && HasLive(image))
        {
            targets.Add(new LinuxTarget { Id = Id("live"), Name = "Session live", Kind = LinuxTargetKind.Live, Layers = Stack(image.LiveLayers) });
        }

        return targets;

        string Id(string text)
        {
            var slug = LinuxShell.Slug(text);
            var id = slug;
            for (var n = 2; !known.Add(id); n++)
            {
                id = string.Create(CultureInfo.InvariantCulture, $"{slug}-{n}");
            }

            return id;
        }

        List<LinuxLayer> Stack(IEnumerable<string> names) => names.Select(n => layers.GetValueOrDefault(n)).OfType<LinuxLayer>().ToList();
    }

    /// <summary>Variante gardée et modifiée : toutes si le preset n'en nomme aucune de l'image.</summary>
    public static bool IsChosen(LinuxVariant variant, LinuxImageOptions options)
    {
        ArgumentNullException.ThrowIfNull(variant);
        ArgumentNullException.ThrowIfNull(options);
        return options.Variants.Count == 0 || options.Variants.Any(name => IsNamed(variant, name));
    }

    /// <summary>Vrai si ce nom, saisi ou lu dans un preset, désigne la variante.</summary>
    public static bool IsNamed(LinuxVariant variant, string name)
    {
        ArgumentNullException.ThrowIfNull(variant);
        return string.Equals(variant.Id, name, StringComparison.OrdinalIgnoreCase) || string.Equals(variant.Name, name, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Variante que désigne un nom, un identifiant ou un numéro (comme dans « ntlike info ») ; null si l'image ne l'a pas.</summary>
    public static LinuxVariant? Find(LinuxImageInfo image, string name)
    {
        ArgumentNullException.ThrowIfNull(image);
        return image.Variants.FirstOrDefault(v => IsNamed(v, name))
            ?? (int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? image.Variants.ElementAtOrDefault(number - 1) : null);
    }

    /// <summary>Vrai si la session live est un système à part ; sur beaucoup d'images, c'est celui qui est installé.</summary>
    public static bool HasLive(LinuxImageInfo image)
    {
        ArgumentNullException.ThrowIfNull(image);
        return image.LiveLayers.Count > 0 && (image.Variants.Count > 0 || !image.Layers.Select(l => l.Name).SequenceEqual(image.LiveLayers, StringComparer.Ordinal));
    }

    /// <summary>Couches qu'aucun système gardé n'emploie, à retirer de l'image ; vide sans <see cref="LinuxImageOptions.RemoveOthers"/>.</summary>
    /// <remarks>La session live garde les siennes, et ce qui n'appartient à aucune variante reste en place.</remarks>
    public static IReadOnlyList<LinuxLayer> Removed(LinuxImageInfo image, LinuxImageOptions options)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(options);
        if (!options.RemoveOthers)
        {
            return [];
        }

        var kept = new HashSet<string>(image.LiveLayers, StringComparer.Ordinal);
        var known = new HashSet<string>(StringComparer.Ordinal);
        foreach (var variant in image.Variants)
        {
            var languages = variant.Languages.Keys.Where(l => options.Languages.Contains(l, StringComparer.OrdinalIgnoreCase)).ToList();
            known.UnionWith(LayersOf(variant, variant.Languages.Keys));
            if (IsChosen(variant, options))
            {
                kept.UnionWith(LayersOf(variant, languages.Count > 0 ? languages : variant.Languages.Keys));
            }
        }

        return image.Layers.Where(l => known.Contains(l.Name) && !kept.Contains(l.Name)).ToList();

        // Les couches de remplacement ont leurs propres langues, au même nom.
        static IEnumerable<string> LayersOf(LinuxVariant variant, IEnumerable<string> languages) =>
            variant.Layers.Concat(variant.Alternates).Concat(languages.SelectMany(l => variant.Alternates.Select(a => $"{a}.{l}").Append(variant.Languages[l])));
    }
}
