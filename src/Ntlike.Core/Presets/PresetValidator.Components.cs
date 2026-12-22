using System.Text.RegularExpressions;
using Ntlike.Core.Components;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Presets;

public static partial class PresetValidator
{
    /// <summary>
    /// Dossiers de l'image (relatifs à sa racine, la racine comprise) où un motif sans partie fixe significative (<c>*.log</c>)
    /// est refusé, en plus des contrôles d'<see cref="ImagePathGuard"/>.
    /// </summary>
    internal static readonly string[] CriticalImageFolders =
    [
        string.Empty,
        "Windows",
        @"Windows\System32",
        @"Windows\SysWOW64",
        @"Windows\WinSxS",
        @"Windows\System32\drivers",
        @"Windows\System32\config",
        @"Windows\Boot",
        "Program Files",
        "Program Files (x86)",
        "ProgramData",
        "Users",
        "Boot",
        "EFI",
    ];

    private sealed partial class Checker
    {
        private void CheckComponents()
        {
            var components = P.Components;
            var features = P.Features;
            if (components is not null)
            {
                CheckRemovalPatterns(components.RemoveAppx, "components.removeAppx", "des applications à supprimer");
                CheckRemovalPatterns(components.RemoveCapabilities, "components.removeCapabilities", "des capacités à supprimer");
                CheckRemovalPatterns(components.DisableFeatures, "components.disableFeatures", "des fonctionnalités à désactiver");
                CheckRemovalPatterns(components.RemovePackages, "components.removePackages", "des paquets à supprimer");
                CheckRemovedComponents(components);
                CheckRemovedPaths(components);

                if (components.RemovePackages?.Count > 0)
                {
                    Warning(
                        "NTL-COMP-107",
                        "components.removePackages",
                        "Suppression de paquets du magasin de composants : opération risquée qui peut empêcher l'installation des mises à jour "
                        + "cumulatives ou de fonctionnalités. Testez l'image avant de la déployer.");
                }

                if (components.UnhidePackages)
                {
                    Warning(
                        "NTL-COMP-107",
                        "components.unhidePackages",
                        "Affichage des paquets masqués : il permet de supprimer des composants que Windows protège normalement (risque d'image "
                        + "non maintenable).");
                }

                if (components.RemoveFeaturePayload && components.DisableFeatures?.Any(Has) == true)
                {
                    Warning(
                        "NTL-COMP-113",
                        "components.removeFeaturePayload",
                        "Les fichiers des fonctionnalités désactivées seront supprimés : les réactiver exigera une source (sxs ou Windows Update).");
                }
            }

            if (features is null)
            {
                return;
            }

            CheckStringList(features.EnableFeatures, "features.enableFeatures", "NTL-COMP-101", "NTL-COMP-103", "des fonctionnalités à activer");
            CheckStringList(features.AddCapabilities, "features.addCapabilities", "NTL-COMP-101", "NTL-COMP-103", "des capacités à ajouter");

            foreach (var (i, feature) in Items(features.EnableFeatures))
            {
                if (!Has(feature))
                {
                    continue;
                }

                var disabled = components?.DisableFeatures?.FirstOrDefault(d => Has(d) && Overlaps(d, feature));
                if (disabled is not null)
                {
                    Error(
                        "NTL-COMP-110",
                        Index("features.enableFeatures", i),
                        $"La fonctionnalité {Show(feature)} est à la fois activée et désactivée (motif {Show(disabled)}).");
                }

                if (Wildcard.IsMatch("NetFx3", feature) && !Has(features.FeatureSource))
                {
                    Error(
                        "NTL-COMP-112",
                        "features.featureSource",
                        ".NET Framework 3.5 (NetFx3) ne peut pas être activé hors ligne sans source : indiquez « featureSource » "
                        + "(par défaut « {media}\\sources\\sxs »).");
                }
            }

            foreach (var (i, capability) in Items(features.AddCapabilities))
            {
                var removed = Has(capability) ? components?.RemoveCapabilities?.FirstOrDefault(r => Has(r) && Overlaps(r, capability)) : null;
                if (removed is not null)
                {
                    Error(
                        "NTL-COMP-111",
                        Index("features.addCapabilities", i),
                        $"La capacité {Show(capability)} est à la fois ajoutée et supprimée (motif {Show(removed)}).");
                }
            }
        }

        private void CheckRemovalPatterns(List<string>? patterns, string path, string what)
        {
            CheckStringList(patterns, path, "NTL-COMP-101", "NTL-COMP-103", what);
            foreach (var (i, pattern) in Items(patterns))
            {
                if (Has(pattern) && IsTooBroad(pattern, minimumLiteral: 3))
                {
                    Error(
                        "NTL-COMP-102",
                        Index(path, i),
                        $"Motif trop large {Show(pattern)} dans la liste {what} : il désignerait la plupart des éléments. "
                        + "Indiquez un nom précis (ex. « Microsoft.BingWeather* »).");
                }

                if (Has(pattern) && pattern.Contains("webview", StringComparison.OrdinalIgnoreCase))
                {
                    Error(
                        "NTL-COMP-114",
                        Index(path, i),
                        $"Le motif {Show(pattern)} vise WebView2 : ce composant est utilisé par Windows et de nombreuses applications, "
                        + "il ne doit jamais être supprimé.");
                }
            }
        }

        /// <summary>
        /// Composants désignés par les listes de suppression, d'après les catalogues : mêmes règles que le planificateur
        /// (<see cref="ComponentPlanner"/>), qui fait autorité. Composant protégé : erreur ; composant risqué : avertissement ;
        /// composant requis par winget alors que la post-installation l'utilise : erreur.
        /// </summary>
        private void CheckRemovedComponents(ComponentOptions components)
        {
            var requiredByWinget = new List<string>();
            foreach (var (kind, patterns, list) in new[]
            {
                (ComponentKind.Appx, components.RemoveAppx, "components.removeAppx"),
                (ComponentKind.Capability, components.RemoveCapabilities, "components.removeCapabilities"),
                (ComponentKind.Feature, components.DisableFeatures, "components.disableFeatures"),
                (ComponentKind.Package, components.RemovePackages, "components.removePackages"),
            })
            {
                foreach (var (i, pattern) in Items(patterns))
                {
                    // Motif vide ou trop large : déjà refusé (NTL-COMP-101, NTL-COMP-102).
                    if (!Has(pattern) || IsTooBroad(pattern, minimumLiteral: 3))
                    {
                        continue;
                    }

                    var path = Index(list, i);
                    var hits = CatalogMatcher.FindEntries(kind, pattern).Where(e => e.Protected || e.AppliesToBuild(Build)).ToList();
                    requiredByWinget.AddRange(hits.OfType<AppxCatalogEntry>().Where(e => e.RequiredByWinget).Select(Describe));

                    var protectedEntries = CatalogMatcher.FindProtectedConflicts(kind, [pattern]).Select(c => Describe(c.Entry)).ToList();
                    if (protectedEntries.Count > 0)
                    {
                        Error(
                            "NTL-COMP-104",
                            path,
                            $"Le motif {Show(pattern)} désigne des composants protégés, à ne jamais supprimer "
                            + $"({FormatList(protectedEntries.Take(3))}{(protectedEntries.Count > 3 ? "…" : string.Empty)}) : Windows, ses applications ou "
                            + "sa maintenance ne fonctionneraient plus.");
                        continue;
                    }

                    foreach (var entry in hits.Where(e => e.WarnsOnRemoval))
                    {
                        var notes = CatalogReference().Replace(entry.Notes ?? string.Empty, string.Empty).Trim();
                        Warning(
                            "NTL-COMP-105",
                            path,
                            $"Le motif {Show(pattern)} {(kind == ComponentKind.Feature ? "désactive" : "supprime")} {Describe(entry)}"
                            + (notes.Length > 0 ? $" : {notes}" : ", composant dont dépendent d'autres fonctions."));
                    }
                }
            }

            if (requiredByWinget.Count > 0 && Items(P.PostSetup?.Software).Any(s => s.Item.Enabled && s.Item.Kind == SoftwareKind.Winget))
            {
                Error(
                    "NTL-COMP-106",
                    "components.removeAppx",
                    $"Suppression de composants requis par winget ({FormatList(requiredByWinget.Distinct(StringComparer.Ordinal))}) alors que des logiciels "
                    + "sont installés avec winget : ces installations échoueront.");
            }
        }

        private static string Describe(ComponentCatalogEntry entry) =>
            string.Equals(entry.Name, entry.PrimaryName, StringComparison.OrdinalIgnoreCase) ? entry.Name : $"{entry.Name} ({entry.PrimaryName})";

        private void CheckRemovedPaths(ComponentOptions components)
        {
            if (components.RemovePaths is not { Count: > 0 } paths)
            {
                return;
            }

            Warning(
                "NTL-COMP-108",
                "components.removePaths",
                "Suppression de fichiers dans l'image : opération très risquée (vérification des fichiers système, mises à jour). "
                + "Préférez la suppression de composants.");
            foreach (var (i, value) in Items(paths))
            {
                var path = Index("components.removePaths", i);
                if (!Has(value))
                {
                    Error("NTL-COMP-101", path, "Entrée vide dans la liste des fichiers à supprimer.");
                    continue;
                }

                // Même contrôle que le planificateur, puis refus des motifs trop larges qu'il accepterait.
                var check = ImagePathGuard.Check(value);
                var problem = check.Problem;
                if (problem is null && IsTooBroad(check.RelativePath!, minimumLiteral: 3))
                {
                    problem = "le motif désignerait une grande partie de l'image";
                }

                if (problem is null && IsBroadInCriticalFolder(check.RelativePath!))
                {
                    problem = "le motif désignerait une grande partie d'un dossier indispensable au système (indiquez le début du nom avant le joker)";
                }

                if (problem is not null)
                {
                    Error("NTL-COMP-109", path, $"Fichier à supprimer {Show(value)} refusé : {problem}.");
                }
            }
        }

        /// <summary>
        /// Vrai si le dernier élément du chemin est un motif sans partie fixe significative (ex. <c>*</c>, <c>*.dll</c>) dans un
        /// dossier indispensable (ex. <c>Windows\System32\*.dll</c>, <c>Windows\*</c>).
        /// </summary>
        private static bool IsBroadInCriticalFolder(string relative)
        {
            var separator = relative.LastIndexOf('\\');
            var last = separator < 0 ? relative : relative[(separator + 1)..];
            var parent = separator < 0 ? string.Empty : relative[..separator];
            var wildcard = last.IndexOfAny(['*', '?']);
            if (wildcard < 0 || last[..wildcard].Count(char.IsLetterOrDigit) >= 3)
            {
                return false;
            }

            return CriticalImageFolders.Contains(parent, StringComparer.OrdinalIgnoreCase);
        }

        private void CheckUpdatesAndDrivers()
        {
            if (P.Updates is { } updates)
            {
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var (i, package) in Items(updates.Packages))
                {
                    var path = Index("updates.packages", i);
                    if (!package.Enabled)
                    {
                        continue;
                    }

                    CheckTargets(package.Targets, ProcessesBootWinPE, path + ".targets", "NTL-UPD-101", "NTL-UPD-102", $"La mise à jour {Show(package.Path)}");
                    if (Has(package.Path))
                    {
                        var extension = WinPath.GetExtension(package.Path.Trim());
                        if (extension.Length > 0 && !extension.Equals(".msu", StringComparison.OrdinalIgnoreCase) && !extension.Equals(".cab", StringComparison.OrdinalIgnoreCase))
                        {
                            Warning("NTL-UPD-104", path + ".path", $"Mise à jour {Show(package.Path)} : fichier .msu ou .cab (ou dossier) attendu.");
                        }

                        if (!seen.Add(WinPath.Normalize(package.Path.Trim())))
                        {
                            Warning("NTL-UPD-105", path + ".path", $"La mise à jour {Show(package.Path)} figure plusieurs fois.");
                        }
                    }
                }

                if (updates.ResetBase && !updates.StartComponentCleanup)
                {
                    Warning(
                        "NTL-UPD-103",
                        "updates.resetBase",
                        "« resetBase » n'a d'effet qu'avec « startComponentCleanup » (dism /StartComponentCleanup /ResetBase).");
                }
            }

            if (P.Drivers is not { } drivers)
            {
                return;
            }

            foreach (var (i, source) in Items(drivers.Sources))
            {
                if (source.Enabled)
                {
                    CheckTargets(source.Targets, ProcessesBootWinPE || KitTakesWinPEDrivers, Index("drivers.sources", i) + ".targets", "NTL-DRV-101", "NTL-DRV-102", $"Le dossier de pilotes {Show(source.Path)}");
                }
            }

            if (drivers.ForceUnsigned)
            {
                Warning(
                    "NTL-DRV-103",
                    "drivers.forceUnsigned",
                    "Pilotes non signés acceptés : sur les systèmes 64 bits, Windows refusera de les charger (sauf mode test) et ils "
                    + "peuvent compromettre la sécurité.");
            }

            foreach (var (i, pattern) in Items(drivers.RemoveDrivers))
            {
                var path = Index("drivers.removeDrivers", i);
                if (!Has(pattern))
                {
                    Error("NTL-DRV-104", path, "Entrée vide dans la liste des pilotes à supprimer.");
                }
                else if (IsTooBroad(pattern.Trim().EndsWith(".inf", StringComparison.OrdinalIgnoreCase) ? pattern.Trim()[..^4] : pattern, minimumLiteral: 2))
                {
                    Error("NTL-DRV-105", path, $"Motif trop large {Show(pattern)} : il supprimerait la plupart des pilotes de l'image.");
                }
            }
        }

        private void CheckTargets(ImageTargets targets, bool processesBootWinPE, string path, string noneCode, string unprocessedCode, string subject)
        {
            if ((targets & ImageTargets.All) == ImageTargets.None)
            {
                Error(noneCode, path, $"{subject} n'a aucune image cible (install, winRE, bootWinPE, bootSetup).");
                return;
            }

            var ignored = new List<string>();
            if (targets.HasFlag(ImageTargets.WinRE) && !ProcessesWinRE)
            {
                ignored.Add("winRE (bootImage.serviceWinRE désactivé)");
            }

            if (targets.HasFlag(ImageTargets.BootWinPE) && !processesBootWinPE)
            {
                ignored.Add("bootWinPE (bootImage.enabled ou bootImage.processWinPE désactivé)");
            }

            if (targets.HasFlag(ImageTargets.BootSetup) && !ProcessesBootSetup)
            {
                ignored.Add("bootSetup (bootImage.enabled ou bootImage.processSetup désactivé)");
            }

            if (ignored.Count > 0)
            {
                Warning(unprocessedCode, path, $"{subject} vise des images qui ne seront pas traitées : {FormatList(ignored)}.");
            }
        }

        /// <summary>Vrai si le motif ne contient presque que des jokers (moins de <paramref name="minimumLiteral"/> caractères significatifs).</summary>
        private static bool IsTooBroad(string pattern, int minimumLiteral) =>
            pattern.Count(c => char.IsLetterOrDigit(c)) < minimumLiteral && Wildcard.HasWildcards(pattern);

        /// <summary>Renvoi à la note de recherche en fin de remarque d'un catalogue (<c>Réf. A63.</c>), inutile à l'utilisateur.</summary>
        [GeneratedRegex(@"\s*Réf\. [A-Z]+[0-9]+\.?\s*$", RegexOptions.CultureInvariant)]
        private static partial Regex CatalogReference();

        /// <summary>Vrai si deux motifs (ou noms) peuvent désigner le même élément.</summary>
        private static bool Overlaps(string a, string b) =>
            string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase) || Wildcard.IsMatch(a.Trim(), b.Trim()) || Wildcard.IsMatch(b.Trim(), a.Trim());
    }
}
