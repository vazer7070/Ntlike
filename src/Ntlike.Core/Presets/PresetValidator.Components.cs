using Ntlike.Core.Utilities;

namespace Ntlike.Core.Presets;

public static partial class PresetValidator
{
    /// <summary>
    /// Applications système et frameworks à ne jamais supprimer (dépendances du shell, de l'OOBE, de la sécurité et de
    /// nombreuses applications) : noms représentatifs testés contre les motifs de suppression.
    /// </summary>
    internal static readonly string[] ProtectedAppx =
    [
        "Microsoft.VCLibs.140.00",
        "Microsoft.VCLibs.140.00.UWPDesktop",
        "Microsoft.UI.Xaml.2.8",
        "Microsoft.NET.Native.Framework.2.2",
        "Microsoft.NET.Native.Runtime.2.2",
        "Microsoft.WindowsAppRuntime.1.5",
        "Microsoft.Windows.ShellExperienceHost",
        "Microsoft.Windows.StartMenuExperienceHost",
        "Microsoft.Windows.CloudExperienceHost",
        "Microsoft.AAD.BrokerPlugin",
        "MicrosoftWindows.Client.CBS",
        "Microsoft.SecHealthUI",
    ];

    /// <summary>
    /// Familles de frameworks (début du nom de paquet) à ne jamais supprimer, quelle que soit leur version : un motif dont la
    /// partie fixe (avant le premier joker) commence par l'un de ces noms est refusé.
    /// </summary>
    internal static readonly string[] ProtectedAppxFamilies =
    [
        "Microsoft.VCLibs.",
        "Microsoft.UI.Xaml.",
        "Microsoft.NET.Native.Framework.",
        "Microsoft.NET.Native.Runtime.",
        "Microsoft.WindowsAppRuntime.",
    ];

    /// <summary>Dossiers de l'image (relatifs à sa racine, la racine comprise) qu'aucune suppression de fichiers ne doit viser.</summary>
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

    /// <summary>Applications dont la suppression est possible mais lourde de conséquences.</summary>
    internal static readonly (string Name, string Consequence)[] SensitiveAppx =
    [
        ("Microsoft.WindowsStore", "Microsoft Store : plus aucune application du Store ne pourra être installée ni mise à jour"),
        ("Microsoft.StorePurchaseApp", "achats du Microsoft Store"),
        ("Microsoft.DesktopAppInstaller", "App Installer : winget et l'installation de paquets .msix ne fonctionneront plus"),
        ("Microsoft.Winget.Platform.Source", "source de paquets de winget"),
        ("Microsoft.MicrosoftEdge.Stable", "Microsoft Edge, utilisé par des composants de Windows"),
    ];

    private const string AppInstaller = "Microsoft.DesktopAppInstaller";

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
                CheckProtectedApps(components);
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

        private void CheckProtectedApps(ComponentOptions components)
        {
            var removesAppInstaller = false;
            foreach (var (i, pattern) in Items(components.RemoveAppx))
            {
                if (!Has(pattern))
                {
                    continue;
                }

                var path = Index("components.removeAppx", i);
                var protectedMatches = ProtectedAppx.Where(name => MatchesPackage(name, pattern)).ToList();
                if (ProtectedFamily(pattern) is { } family && !protectedMatches.Any(name => name.StartsWith(family, StringComparison.OrdinalIgnoreCase)))
                {
                    protectedMatches.Insert(0, family + "*");
                }

                if (protectedMatches.Count > 0)
                {
                    Error(
                        "NTL-COMP-104",
                        path,
                        $"Le motif {Show(pattern)} inclut des composants système ou frameworks à ne jamais supprimer "
                        + $"({FormatList(protectedMatches.Take(3))}{(protectedMatches.Count > 3 ? "…" : string.Empty)}) : Windows ou des applications "
                        + "ne fonctionneraient plus.");
                    continue;
                }

                foreach (var (name, consequence) in SensitiveAppx)
                {
                    if (MatchesPackage(name, pattern))
                    {
                        Warning("NTL-COMP-105", path, $"Le motif {Show(pattern)} supprime {name} ({consequence}).");
                    }
                }

                removesAppInstaller |= MatchesPackage(AppInstaller, pattern);
            }

            if (removesAppInstaller && Items(P.PostSetup?.Software).Any(s => s.Item.Enabled && s.Item.Kind == SoftwareKind.Winget))
            {
                Error(
                    "NTL-COMP-106",
                    "components.removeAppx",
                    "App Installer (Microsoft.DesktopAppInstaller) est supprimé alors que des logiciels sont installés avec winget : "
                    + "ces installations échoueront.");
            }
        }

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

                var problem = ImageRelativePathProblem(value);
                var normalized = WinPath.TrimTrailingSeparator(WinPath.Normalize(value.Trim())).TrimStart('\\');
                if (problem is null && IsCriticalImageFolder(normalized))
                {
                    problem = "ce dossier est indispensable au système";
                }

                if (problem is null && IsTooBroad(normalized, minimumLiteral: 3))
                {
                    problem = "le motif désignerait une grande partie de l'image";
                }

                if (problem is null && Wildcard.HasWildcards(normalized) && CriticalImageFolders.Any(c => c.Length > 0 && Wildcard.IsMatch(c, normalized)))
                {
                    problem = "le motif inclut un dossier indispensable au système";
                }

                if (problem is null && IsBroadInCriticalFolder(normalized))
                {
                    problem = "le motif désignerait une grande partie d'un dossier indispensable au système (indiquez le début du nom avant le joker)";
                }

                if (problem is not null)
                {
                    Error("NTL-COMP-109", path, $"Fichier à supprimer {Show(value)} refusé : {problem}.");
                }
            }
        }

        private static bool IsCriticalImageFolder(string relative) =>
            CriticalImageFolders.Any(c => string.Equals(c, relative, StringComparison.OrdinalIgnoreCase));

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

            return CriticalImageFolders.Any(c => Wildcard.IsMatch(c, parent));
        }

        /// <summary>Famille de frameworks protégée désignée par la partie fixe du motif (avant le premier joker), ou null.</summary>
        private static string? ProtectedFamily(string pattern)
        {
            var trimmed = pattern.Trim();
            var wildcard = trimmed.IndexOfAny(['*', '?']);
            var literal = wildcard < 0 ? trimmed : trimmed[..wildcard];
            return ProtectedAppxFamilies.FirstOrDefault(family => literal.StartsWith(family, StringComparison.OrdinalIgnoreCase));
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

                    CheckTargets(package.Targets, path + ".targets", "NTL-UPD-101", "NTL-UPD-102", $"La mise à jour {Show(package.Path)}");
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
                    CheckTargets(source.Targets, Index("drivers.sources", i) + ".targets", "NTL-DRV-101", "NTL-DRV-102", $"Le dossier de pilotes {Show(source.Path)}");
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

        private void CheckTargets(ImageTargets targets, string path, string noneCode, string unprocessedCode, string subject)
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

            if (targets.HasFlag(ImageTargets.BootWinPE) && !ProcessesBootWinPE)
            {
                ignored.Add("bootWinPE (bootImage.processWinPE désactivé)");
            }

            if (targets.HasFlag(ImageTargets.BootSetup) && !ProcessesBootSetup)
            {
                ignored.Add("bootSetup (bootImage.processSetup désactivé)");
            }

            if (ignored.Count > 0)
            {
                Warning(unprocessedCode, path, $"{subject} vise des images qui ne seront pas traitées : {FormatList(ignored)}.");
            }
        }

        /// <summary>Vrai si le motif ne contient presque que des jokers (moins de <paramref name="minimumLiteral"/> caractères significatifs).</summary>
        private static bool IsTooBroad(string pattern, int minimumLiteral) =>
            pattern.Count(c => char.IsLetterOrDigit(c)) < minimumLiteral && Wildcard.HasWildcards(pattern);

        /// <summary>Vrai si le motif désigne le paquet (nom ou nom complet <c>Nom_Version_…</c>).</summary>
        private static bool MatchesPackage(string name, string pattern)
        {
            var p = pattern.Trim();
            return Wildcard.IsMatch(name, p) || p.StartsWith(name + "_", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Vrai si deux motifs (ou noms) peuvent désigner le même élément.</summary>
        private static bool Overlaps(string a, string b) =>
            string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase) || Wildcard.IsMatch(a.Trim(), b.Trim()) || Wildcard.IsMatch(b.Trim(), a.Trim());
    }
}
