using System.Text.RegularExpressions;
using Ntlike.Core.Components;
using Ntlike.Core.Files;
using Ntlike.Core.Media;

namespace Ntlike.Core.Presets;

public static partial class PresetValidator
{
    private sealed partial class Checker
    {
        /// <summary>Contenu du support d'installation (<c>media</c>).</summary>
        private void CheckMedia()
        {
            if (P.Media is not { } media)
            {
                return;
            }

            foreach (var (i, file) in Items(media.Files))
            {
                var path = Index("media.files", i);
                if (!file.Enabled)
                {
                    continue;
                }

                if (!Has(file.Source))
                {
                    Error("NTL-MEDIA-120", path + ".source", "Fichier du support sans source.");
                }

                if (MediaPaths.TryNormalize(file.Destination, out var problem) is not { } destination)
                {
                    ErrorDetailed("NTL-MEDIA-121", path + ".destination", $"Destination : {problem}", file.Destination);
                }
                else if (MediaPaths.CriticalFile(destination) is { } critical && destination.Equals(critical, StringComparison.OrdinalIgnoreCase))
                {
                    Warning("NTL-MEDIA-122", path + ".destination", $"Fichier nécessaire remplacé sur le support : {critical}");
                }
            }

            var kept = MediaPaths.Kept(media.RemovePaths);
            foreach (var (i, value) in Items(media.RemovePaths))
            {
                var path = Index("media.removePaths", i);
                var keep = RemovalPatterns.IsKeep(value);
                var relative = MediaPaths.TryNormalize(keep ? RemovalPatterns.Bare(value) : value, out var problem, allowWildcards: true);
                if (string.IsNullOrEmpty(relative))
                {
                    ErrorDetailed("NTL-MEDIA-123", path, $"Retrait du support : {problem ?? "c'est la racine du support."}", value);
                }
                else if (!keep && MediaPaths.CriticalFile(relative, kept) is { } critical)
                {
                    Warning("NTL-MEDIA-124", path, $"Fichier nécessaire retiré du support : {critical}");
                }
            }

            if (Has(media.SetupProductKey) && !Regex.IsMatch(media.SetupProductKey.Trim(), MediaPaths.ProductKeyPattern, RegexOptions.CultureInvariant))
            {
                Error("NTL-MEDIA-125", "media.setupProductKey", "Clé du support invalide : XXXXX-XXXXX-XXXXX-XXXXX-XXXXX attendu.");
            }
        }
    }
}
