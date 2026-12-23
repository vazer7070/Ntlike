using Ntlike.Core.Presets;

namespace Ntlike.Core.Linux.Images;

/// <summary>Systèmes de l'image à modifier et à garder (<c>linux.image</c>).</summary>
public sealed class LinuxImageModule : LinuxModule
{
    /// <summary>Usage du secret <see cref="LinuxImageOptions.Passphrase"/>, pour sa saisie.</summary>
    public const string PassphrasePurpose = "Phrase de passe de l'image de disque";

    internal const string PassphrasePath = "linux.image.passphrase";

    /// <summary>Langue de la couche qui sert à toutes les langues absentes du catalogue, où elle est notée « '' ».</summary>
    internal const string NoLanguage = "no-languages";

    public override string Section => "image";

    public override IEnumerable<string> Describe(LinuxOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var image = options.Image;
        return
        [
            .. image.Variants.Contains(LinuxTargets.None, StringComparer.OrdinalIgnoreCase) ? ["aucune variante"] : image.Variants.Count == 1 ? [image.Variants[0]] : LinuxModules.Count(image.Variants.Count, "variante", "variantes"),
            .. image.Languages.Count > 0 ? [$"langue {string.Join(", ", image.Languages)}"] : Array.Empty<string>(),
            .. image.RemoveOthers ? ["autres systèmes retirés"] : Array.Empty<string>(),
            .. image.ModifyLive ? ["session live modifiée"] : Array.Empty<string>(),
        ];
    }

    public override string? DescribeSecret(LinuxOptions options, string path) => string.Equals(path, PassphrasePath, StringComparison.OrdinalIgnoreCase) ? PassphrasePurpose : null;

    public override void Check(LinuxCheckContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Image is not { } image)
        {
            return;
        }

        var options = context.Options.Image;
        if (!options.Variants.Contains(LinuxTargets.None, StringComparer.OrdinalIgnoreCase) || image.Variants.Count == 0)
        {
            CheckNames(options.Variants, "variants", "NTL-LIMG-101", "Variante", image.Variants.Select(v => v.Id), name => image.Variants.Any(v => LinuxTargets.IsNamed(v, name)));
        }

        CheckNames(options.Languages, "languages", "NTL-LIMG-102", "Langue", image.Variants.SelectMany(v => v.Languages.Keys).Distinct(StringComparer.Ordinal), null);
        if (options.ModifyLive && image.LiveLayers.Count == 0)
        {
            context.Warn("NTL-LIMG-103", "linux.image.modifyLive", "Cette image n'a pas de session live.");
        }

        var chosen = image.Variants.Where(v => LinuxTargets.IsChosen(v, options)).ToList();
        if (image.Variants.Count > 0 && chosen.Count == 0)
        {
            if (options.RemoveOthers)
            {
                context.Warn("NTL-LIMG-105", "linux.image.removeOthers", "Toutes les variantes de l'image seraient retirées : elle n'installerait plus rien.");
            }
            else if (LinuxTargets.Of(image, options).Count == 0)
            {
                context.Warn("NTL-LIMG-104", "linux.image.variants", "Aucun système de l'image n'est choisi : rien ne sera modifié.");
            }

            return;
        }

        if (!options.RemoveOthers)
        {
            return;
        }

        var removed = LinuxTargets.Removed(image, options);

        // Subiquity prend cette couche pour toute langue absente du catalogue.
        if (chosen.Any(v => v.Languages.TryGetValue(NoLanguage, out var layer) && removed.Any(l => l.Name == layer)))
        {
            context.Warn("NTL-LIMG-106", "linux.image.languages", "L'installation dans une autre langue échouera.", $"La couche « {NoLanguage} », qui sert à toutes les autres langues, est retirée : ajoutez-la aux langues pour la garder.");
        }

        var needed = image.Variants.Except(chosen).SelectMany(v => v.Layers).Distinct(StringComparer.Ordinal)
            .Where(n => image.LiveLayers.Contains(n, StringComparer.Ordinal) && !chosen.Any(v => v.Layers.Contains(n, StringComparer.Ordinal)) && !removed.Any(l => l.Name == n)).ToList();
        if (needed.Count > 0)
        {
            context.Info("NTL-LIMG-107", "linux.image.removeOthers", $"La session live garde la couche {string.Join(", ", needed.Select(n => $"« {n} »"))}.");
        }

        void CheckNames(List<string> names, string property, string code, string label, IEnumerable<string> known, Func<string, bool>? isKnown)
        {
            var list = known.ToList();
            for (var i = 0; i < names.Count; i++)
            {
                if (!(isKnown?.Invoke(names[i]) ?? list.Contains(names[i], StringComparer.OrdinalIgnoreCase)))
                {
                    context.Warn(code, PresetPath.Index("linux.image." + property, i), $"{label} absente de l'image : {names[i]}.", list.Count > 0 ? "Dans l'image : " + string.Join(", ", list) + "." : null);
                }
            }
        }
    }
}
