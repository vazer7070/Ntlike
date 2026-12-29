using Ntlike.Core.Languages;
using Ntlike.Core.Languages.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Presets;

public static partial class PresetValidator
{
    private sealed partial class Checker
    {
        /// <summary>Langues de l'image (<c>languages</c>).</summary>
        private void CheckLanguages()
        {
            if (P.Languages is not { } options)
            {
                return;
            }

            var add = CheckTags(options.Add, "languages.add", patterns: false);
            CheckTags(options.Remove, "languages.remove", patterns: true);
            foreach (var (i, tag) in Items(options.Add))
            {
                if (!Has(tag) || !IsLanguageTag(tag))
                {
                    continue;
                }

                if ((options.Remove ?? []).Exists(r => Has(r) && !r.StartsWith('!') && !Wildcard.HasWildcards(r) && r.Trim().Equals(tag.Trim(), StringComparison.OrdinalIgnoreCase)))
                {
                    Warning("NTL-LANG-104", Index("languages.add", i), $"{tag.Trim()} est ajouté et retiré : il est ajouté.");
                }
            }

            CheckTag(options.Default, "languages.default");
            CheckTag(options.Fallback, "languages.fallback");
            if (Has(options.Default) && LanguageCatalog.Find(options.Default) is { Kind: LanguageKind.Region } region)
            {
                WarningDetailed("NTL-LANG-109", "languages.default", $"{region.Name} n'a pas d'interface : seuls les formats et le clavier changent.", "La langue d'affichage reste celle de l'image.");
            }

            if (Has(options.Fallback) && Has(options.Default) && options.Fallback.Trim().Equals(options.Default.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                Warning("NTL-LANG-110", "languages.fallback", "La langue de repli est la langue par défaut : elle ne sert à rien.");
            }

            foreach (var (i, source) in Items(options.Sources))
            {
                if (!Has(source))
                {
                    Error("NTL-LANG-108", Index("languages.sources", i), "Source de langues sans chemin.");
                }
            }

            if (options.Layout == LanguageLayout.ImagePerLanguage && add.Count == 0)
            {
                WarningDetailed("NTL-LANG-111", "languages.layout", "Une édition par langue, mais aucune langue à ajouter.", "Sans effet, sauf si l'image contient déjà plusieurs langues.");
            }

            CheckLanguageTargets(options, add);
            CheckLanguageAgreement(options);
        }

        /// <summary>WinRE et boot.wim ne reçoivent des langues que s'ils sont traités.</summary>
        private void CheckLanguageTargets(LanguageOptions options, HashSet<string> add)
        {
            if (options.Recovery && add.Count > 0 && !ProcessesWinRE)
            {
                WarningDetailed("NTL-LANG-107", "languages.recovery", "Langues de la récupération demandées, mais WinRE n'est pas traité.", "Page « Images de démarrage ».");
            }

            if (options.Setup && (add.Count > 0 || Has(options.Default)) && !ProcessesBootSetup)
            {
                WarningDetailed("NTL-LANG-107", "languages.setup", "Langues du programme d'installation demandées, mais boot.wim n'est pas traité.", "Page « Images de démarrage ».");
            }
        }

        /// <summary>Le fichier de réponses et les réglages régionaux s'accordent avec les langues de l'image.</summary>
        private void CheckLanguageAgreement(LanguageOptions options)
        {
            var request = LanguageRequest.Of(options, [], null, false);
            foreach (var (value, path, owner) in new[]
            {
                (P.Settings?.AllIntl ?? P.Settings?.UILanguage, "settings.uiLanguage", "les paramètres système"),
                (GeneratedAnswerFile ? U!.UILanguage : null, "unattend.uiLanguage", "le fichier de réponses"),
            })
            {
                if (!Has(value) || !IsLanguageTag(value))
                {
                    continue;
                }

                var tag = value.Trim();
                if (request.IsRemoved(tag))
                {
                    Warning("NTL-LANG-106", path, $"{tag} est retiré de l'image, mais {owner} l'emploie{(owner.StartsWith("les", StringComparison.Ordinal) ? "nt" : string.Empty)}.");
                }
                else if (options.Layout == LanguageLayout.ImagePerLanguage)
                {
                    if (request.Add.Where(t => !t.Equals(tag, StringComparison.OrdinalIgnoreCase)).ToList() is { Count: > 0 } others)
                    {
                        WarningDetailed(
                            "NTL-LANG-112", path, $"Une édition par langue, mais {owner} choisi{(owner.StartsWith("les", StringComparison.Ordinal) ? "ssent" : "t")} {tag} pour toutes.",
                            $"Aussi pour les éditions en {string.Join(", ", others)}.");
                    }
                }
                else if (Has(options.Default) && !tag.Equals(options.Default.Trim(), StringComparison.OrdinalIgnoreCase)
                    && !tag.Equals(LanguageRequest.BaseOf(options.Default.Trim(), []), StringComparison.OrdinalIgnoreCase))
                {
                    WarningDetailed(
                        "NTL-LANG-105", path, $"Langue par défaut {options.Default.Trim()}, mais {owner} choisi{(owner.StartsWith("les", StringComparison.Ordinal) ? "ssent" : "t")} {tag}.",
                        "La seconde l'emporte : elle est appliquée après.");
                }
            }
        }

        private HashSet<string> CheckTags(List<string>? tags, string path, bool patterns)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (i, value) in Items(tags))
            {
                var tag = value.Trim();
                var bare = patterns && tag.StartsWith('!') ? tag[1..].Trim() : tag;
                if (bare.Length == 0 || !(patterns && Wildcard.HasWildcards(bare) ? bare.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '*' or '?') : IsLanguageTag(bare)))
                {
                    Error("NTL-LANG-101", Index(path, i), $"Langue invalide : {Show(value)} (ex. fr-FR).");
                }
                else if (!seen.Add(tag))
                {
                    Info("NTL-LANG-103", Index(path, i), $"Langue répétée : {tag}.");
                }
                else if (!Wildcard.HasWildcards(bare) && LanguageCatalog.Find(bare) is null)
                {
                    WarningDetailed("NTL-LANG-102", Index(path, i), $"Langue {Show(bare)} inconnue du catalogue.", "Son module est cherché dans les sources sous ce nom.");
                }
            }

            return seen;
        }

        private void CheckTag(string? value, string path)
        {
            if (value is null)
            {
                return;
            }

            if (!Has(value) || !IsLanguageTag(value))
            {
                Error("NTL-LANG-101", path, $"Langue invalide : {Show(value)} (ex. fr-FR).");
            }
            else if (LanguageCatalog.Find(value) is null)
            {
                Warning("NTL-LANG-102", path, $"Langue {Show(value)} inconnue du catalogue.");
            }
        }
    }
}
