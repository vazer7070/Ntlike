using Ntlike.Core.Components;
using Ntlike.Core.Components.Bundles;
using Ntlike.Core.Components.Protections;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Drivers;
using Ntlike.Core.Updates;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

using Ntlike.Core.Installed;

namespace Ntlike.Core.Presets;

public static partial class PresetValidator
{
    private sealed partial class Checker
    {
        private void CheckComponents()
        {
            var components = P.Components;
            var features = P.Features;
            if (components is not null)
            {
                CheckStringList(components.RemoveAppx, "components.removeAppx", "NTL-COMP-101", "NTL-COMP-103", "des applications à supprimer");
                CheckStringList(components.RemoveCapabilities, "components.removeCapabilities", "NTL-COMP-101", "NTL-COMP-103", "des capacités à supprimer");
                CheckStringList(components.DisableFeatures, "components.disableFeatures", "NTL-COMP-101", "NTL-COMP-103", "des fonctionnalités à désactiver");
                CheckStringList(components.RemovePackages, "components.removePackages", "NTL-COMP-101", "NTL-COMP-103", "des paquets à supprimer");
                CheckStringList(components.RemovePaths, "components.removePaths", "NTL-COMP-101", "NTL-COMP-103", "des fichiers à supprimer");
                CheckProtections(components);
                if (components.RemoveAgain && P.System == PresetSystem.Windows && !InstalledScript.RemovesAgain(P))
                {
                    Report(IssueSeverity.Info, "NTL-HOST-101", "components.removeAgain", "Aucun retrait à refaire après une mise à jour.");
                }

                // Ce qui n'est pas retiré (niveau, fonctions protégées) n'a pas à être signalé.
                components = Removals.Components;
                CheckRemovedComponents(components);
                CheckRemovedPaths(components);
                if (components.RemovePackages?.Any(Has) == true)
                {
                    Report(
                        IssueSeverity.Warning,
                        "NTL-COMP-107",
                        "components.removePackages",
                        "Retirer des paquets peut empêcher les mises à jour de Windows.");
                }

                if (components.UnhidePackages)
                {
                    Report(
                        IssueSeverity.Warning,
                        "NTL-COMP-107",
                        "components.unhidePackages",
                        "Tous les paquets protégés par Windows deviennent supprimables.",
                        "Inutile pour les paquets à retirer : ils sont déjà rendus supprimables.");
                }

                if (components.RemoveFeaturePayload && components.DisableFeatures?.Any(Has) == true)
                {
                    Report(
                        IssueSeverity.Warning,
                        "NTL-COMP-113",
                        "components.removeFeaturePayload",
                        "Réactiver ces fonctionnalités demandera une source d'installation.",
                        "Leurs fichiers sont supprimés : la source est le dossier sources\\sxs du support, ou Windows Update.");
                }
            }

            if (features is null)
            {
                return;
            }

            CheckStringList(features.EnableFeatures, "features.enableFeatures", "NTL-COMP-101", "NTL-COMP-103", "des fonctionnalités à activer");
            CheckStringList(features.AddCapabilities, "features.addCapabilities", "NTL-COMP-101", "NTL-COMP-103", "des capacités à ajouter");

            var bundles = BundleExpansion.Resolve(components?.RemoveBundles);
            var disabled = RemovalPatterns.Parse(Removals.Components?.DisableFeatures);
            foreach (var (i, feature) in Items(features.EnableFeatures))
            {
                if (!Has(feature))
                {
                    continue;
                }

                if (disabled.Match(feature.Trim()) is { } pattern)
                {
                    Report(
                        IssueSeverity.Warning,
                        "NTL-COMP-110",
                        Index("features.enableFeatures", i),
                        $"{Brief(feature)} est désactivée par {Brief(pattern)}, puis activée.");
                }
                else if (bundles.FirstOrDefault(b => RemovalPatterns.Parse(b.DisableFeatures).Match(feature.Trim()) is not null) is { } bundle)
                {
                    ReportAddedFromBundle("NTL-COMP-110", Index("features.enableFeatures", i), feature, bundle, "désactivée", "activée");
                }

                if (Wildcard.IsMatch("NetFx3", feature) && !Has(features.FeatureSource))
                {
                    Report(
                        IssueSeverity.Error,
                        "NTL-COMP-112",
                        "features.featureSource",
                        ".NET Framework 3.5 (NetFx3) demande une source d'installation.",
                        "Indiquez le dossier sources\\sxs du support, par défaut « {media}\\sources\\sxs ».");
                }
            }

            var sysmon = (features.EnableFeatures ?? []).FindIndex(f => Sysmon.FeatureName.Equals(f?.Trim(), StringComparison.OrdinalIgnoreCase));
            if (features.StartSysmon && sysmon < 0)
            {
                Report(IssueSeverity.Warning, "NTL-COMP-128", "features.startSysmon", "Sysmon est démarré, mais sa fonctionnalité n'est pas activée.", "Sans elle, sysmon.exe manque, sauf si l'image l'a déjà.");
            }

            if (sysmon >= 0 || features.StartSysmon)
            {
                foreach (var (i, item) in Items(P.PostSetup?.Software))
                {
                    if (item.Enabled && Sysmon.IsStandalone(item))
                    {
                        Report(IssueSeverity.Warning, "NTL-COMP-129", Index("postSetup.software", i), "Le Sysmon de Sysinternals ne fonctionne pas à côté de celui de Windows.", "Microsoft demande de désinstaller l'un avant d'activer l'autre.");
                    }
                }
            }

            var removed = RemovalPatterns.Parse(Removals.Components?.RemoveCapabilities);
            foreach (var (i, capability) in Items(features.AddCapabilities))
            {
                if (Has(capability) && removed.Match(capability.Trim(), CatalogMatcher.IdentityName(ComponentKind.Capability, capability)) is { } pattern)
                {
                    Report(
                        IssueSeverity.Warning,
                        "NTL-COMP-111",
                        Index("features.addCapabilities", i),
                        $"{Brief(capability)} est retirée par {Brief(pattern)}, puis ajoutée.");
                }
                else if (Has(capability) && bundles.FirstOrDefault(b => RemovalPatterns.Parse(b.RemoveCapabilities).Match(capability.Trim(), CatalogMatcher.IdentityName(ComponentKind.Capability, capability)) is not null) is { } bundle)
                {
                    ReportAddedFromBundle("NTL-COMP-111", Index("features.addCapabilities", i), capability, bundle, "retirée", "ajoutée");
                }
            }
        }

        /// <summary>
        /// Élément ajouté qui fait partie d'un ensemble à retirer : l'ajout suit le retrait par DISM, mais précède celui des fichiers
        /// et des services de l'ensemble.
        /// </summary>
        private void ReportAddedFromBundle(string code, string path, string name, RemovalBundle bundle, string removed, string added)
        {
            var takesMore = bundle.RemovePaths.Count + bundle.RemoveSystemApps.Count + bundle.RemoveServices.Count + bundle.DisableServices.Count > 0;
            Report(
                IssueSeverity.Warning,
                takesMore ? "NTL-COMP-123" : code,
                path,
                takesMore
                    ? $"{Brief(name)} est {added}, mais un ensemble retire ce qu'il lui faut."
                    : $"{Brief(name)} est {removed} par un ensemble, puis {added}.",
                $"Ensemble « {bundle.Name} ».");
        }

        /// <summary>Fonctions protégées et niveau de retrait : ce qu'ils laissent en place, contenu des ensembles compris.</summary>
        private void CheckProtections(ComponentOptions components)
        {
            CheckStringList(components.Protect, "components.protect", "NTL-COMP-101", "NTL-COMP-103", "des fonctions protégées");
            var effective = EffectiveRemovals.Of(P);
            foreach (var (i, id) in Items(components.Protect))
            {
                if (!Has(id))
                {
                    continue;
                }

                if (ProtectionCatalog.Default.Find(id) is not { } function)
                {
                    Report(IssueSeverity.Warning, "NTL-COMP-126", Index("components.protect", i), $"Fonction protégée {Brief(id)} inconnue : elle est ignorée.");
                    continue;
                }

                var kept = effective.Kept.Where(k => k.Function.Id == function.Id).ToList();
                if (kept.Count > 0)
                {
                    Report(
                        IssueSeverity.Info,
                        "NTL-COMP-124",
                        Index("components.protect", i),
                        RemovalAdvice.KeptSentence(function, kept.Select(k => k.Name)),
                        kept.Count == 1 ? null : string.Join("\n", kept.Select(k => k.Name).Distinct(StringComparer.OrdinalIgnoreCase)));
                }
            }

            if (components.BlockAppsReturn && AppsReturnPolicy.Families(effective.Preset).Count == 0)
            {
                Report(IssueSeverity.Warning, "NTL-COMP-131", "components.blockAppsReturn", "Aucune application retirée ne fait partie de celles que la stratégie bloque.");
            }

            if (effective.Excluded.Count > 0)
            {
                var count = effective.Excluded.Count;
                Report(
                    IssueSeverity.Warning,
                    "NTL-COMP-125",
                    "components.level",
                    count == 1
                        ? $"1 retrait dépasse le niveau {Brief(EffectiveRemovals.LabelOf(components.Level))} : il n'est pas fait."
                        : $"{count} retraits dépassent le niveau {Brief(EffectiveRemovals.LabelOf(components.Level))} : ils ne sont pas faits.",
                    string.Join("\n", effective.Excluded.Select(e => e.Name).Distinct(StringComparer.OrdinalIgnoreCase)));
            }

            foreach (var service in effective.Disabled.GroupBy(d => (d.Index, d.Service)))
            {
                Report(
                    IssueSeverity.Warning,
                    "NTL-COMP-127",
                    Index("services.changes", service.Key.Index),
                    $"{Brief(service.Key.Service)} est désactivé, mais nécessaire pour {service.First().Function.Purpose}.",
                    service.Count() == 1 ? null : "Fonctions concernées : " + string.Join(", ", service.Select(d => d.Function.Name)) + ".");
            }
        }

        /// <summary>Composants utiles que retirent les listes : mêmes phrases que le planificateur (<see cref="RemovalAdvice"/>).</summary>
        private void CheckRemovedComponents(ComponentOptions components)
        {
            var usesWinget = Items(P.PostSetup?.Software).Any(s => s.Item.Enabled && s.Item.Kind == SoftwareKind.Winget);
            foreach (var (kind, patterns, list) in new[]
            {
                (ComponentKind.Appx, components.RemoveAppx, "components.removeAppx"),
                (ComponentKind.Capability, components.RemoveCapabilities, "components.removeCapabilities"),
                (ComponentKind.Feature, components.DisableFeatures, "components.disableFeatures"),
                (ComponentKind.Package, components.RemovePackages, "components.removePackages"),
            })
            {
                foreach (var notice in RemovalAdvice.ForPatterns(kind, patterns, list, Build, usesWinget))
                {
                    var code = notice.Reason switch
                    {
                        RemovalReason.TooBroad => "NTL-COMP-102",
                        RemovalReason.Protected => "NTL-COMP-104",
                        RemovalReason.RequiredByWinget => "NTL-COMP-106",
                        RemovalReason.WebView => "NTL-COMP-114",
                        _ => "NTL-COMP-105",
                    };
                    Report(IssueSeverity.Warning, code, notice.Path, notice.Message, notice.Detail);
                }
            }
        }

        private void CheckRemovedPaths(ComponentOptions components)
        {
            if (components.RemovePaths?.Any(Has) != true)
            {
                return;
            }

            if (!components.RemoveAgain)
            {
                Report(
                    IssueSeverity.Warning,
                    "NTL-COMP-108",
                    "components.removePaths",
                    "Une mise à jour de Windows peut remettre les fichiers supprimés.");
            }

            foreach (var notice in RemovalAdvice.ForPaths(components.RemovePaths, "components.removePaths"))
            {
                if (notice.Reason == RemovalReason.InvalidPath)
                {
                    Report(IssueSeverity.Error, "NTL-COMP-115", notice.Path, notice.Message, notice.Detail);
                }
                else
                {
                    Report(IssueSeverity.Warning, "NTL-COMP-109", notice.Path, notice.Message, notice.Detail);
                }
            }
        }

        /// <summary>Valeur du preset citée dans une phrase courte.</summary>
        private static string Brief(string value) => RemovalAdvice.Quote(value.Trim());

        private void CheckUpdatesAndDrivers()
        {
            if (P.Updates is { } updates)
            {
                var seen = new Dictionary<string, ImageTargets>(StringComparer.OrdinalIgnoreCase);
                foreach (var (i, package) in Items(updates.Packages))
                {
                    var path = Index("updates.packages", i);
                    if (!package.Enabled)
                    {
                        continue;
                    }

                    CheckTargets(package.Targets, ProcessesBootWinPE, path + ".targets", "NTL-UPD-101", "NTL-UPD-102", $"La mise à jour {Brief(package.Path ?? string.Empty)}");
                    foreach (var (j, edition) in Items(package.Editions))
                    {
                        if (!EditionSelector.IsValid(edition))
                        {
                            Error("NTL-UPD-106", Index(path + ".editions", j), $"Édition incorrecte : {Brief(edition)}.", "Un index (6) ou un identifiant (Professional, *Education*).");
                        }
                    }

                    if (Has(package.Path))
                    {
                        var extension = WinPath.GetExtension(package.Path.Trim());
                        if (extension.Length > 0 && !extension.Equals(".msu", StringComparison.OrdinalIgnoreCase) && !extension.Equals(".cab", StringComparison.OrdinalIgnoreCase))
                        {
                            Warning("NTL-UPD-104", path + ".path", $"{Brief(package.Path)} n'est ni un .msu, ni un .cab, ni un dossier.");
                        }

                        // Le même fichier pour des éditions différentes n'est pas un doublon.
                        var key = WinPath.Normalize(package.Path.Trim())
                            + "|" + string.Join('|', (package.Editions ?? []).Select(e => e?.Trim()).Where(e => !string.IsNullOrEmpty(e)).Order(StringComparer.OrdinalIgnoreCase));
                        var previous = seen.GetValueOrDefault(key);
                        if ((previous & package.Targets) != ImageTargets.None)
                        {
                            Warning("NTL-UPD-105", path + ".path", $"La mise à jour {Brief(package.Path)} figure plusieurs fois.");
                        }

                        seen[key] = previous | package.Targets;
                    }
                }

                if (updates.ResetBase && !updates.StartComponentCleanup)
                {
                    Warning("NTL-UPD-103", "updates.resetBase", "Les mises à jour ne deviennent définitives (/ResetBase) qu'avec le nettoyage du magasin WinSxS.");
                }

                if (updates.ResetBaseAtFirstStart && updates.ResetBase && updates.StartComponentCleanup)
                {
                    Warning("NTL-UPD-107", "updates.resetBaseAtFirstStart", "Le magasin de composants est nettoyé deux fois : dans l'image, puis au premier démarrage.");
                }

                CheckDefender(updates.Defender);
                CheckOnlineUpdates(updates.Online);
            }

            if (P.Drivers is not { } drivers)
            {
                return;
            }

            foreach (var (i, source) in Items(drivers.Sources))
            {
                if (source.Enabled)
                {
                    CheckTargets(source.Targets, ProcessesBootWinPE || KitTakesWinPEDrivers, Index("drivers.sources", i) + ".targets", "NTL-DRV-101", "NTL-DRV-102", $"Le dossier de pilotes {Brief(source.Path ?? string.Empty)}");
                }
            }

            foreach (var (i, pack) in Items(drivers.Packs))
            {
                if (pack.Enabled)
                {
                    var path = Index("drivers.packs", i);
                    CheckDriverPack(pack, path);
                    CheckTargets(pack.Targets, ProcessesBootWinPE || KitTakesWinPEDrivers, path + ".targets", "NTL-DRV-101", "NTL-DRV-102", $"Le pack de pilotes {Brief(pack.Model ?? string.Empty)}");
                }
            }

            if ((drivers.Hardware ?? []).TrueForAll(h => !Has(h)))
            {
                foreach (var (i, _) in Items(drivers.Sources).Where(s => s.Item is { Enabled: true, OnlyForHardware: true }))
                {
                    Report(IssueSeverity.Warning, "NTL-DRV-107", Index("drivers.sources", i) + ".onlyForHardware", NoHardware);
                }

                foreach (var (i, _) in Items(drivers.Packs).Where(p => p.Item is { Enabled: true, OnlyForHardware: true }))
                {
                    Report(IssueSeverity.Warning, "NTL-DRV-107", Index("drivers.packs", i) + ".onlyForHardware", NoHardware);
                }
            }

            if (drivers.ForceUnsigned)
            {
                Report(
                    IssueSeverity.Warning,
                    "NTL-DRV-103",
                    "drivers.forceUnsigned",
                    "Windows 64 bits ne charge pas les pilotes non signés.",
                    "Ils sont intégrés, mais ne fonctionnent qu'en mode test (bcdedit /set testsigning on).");
            }

            foreach (var (i, pattern) in Items(drivers.RemoveDrivers))
            {
                var path = Index("drivers.removeDrivers", i);
                if (!Has(pattern))
                {
                    Error("NTL-DRV-104", path, "Motif de pilote vide.");
                }
                else if (DriverPlanner.IsBroad(pattern))
                {
                    Report(IssueSeverity.Warning, "NTL-DRV-105", path, DriverPlanner.BroadMessage(pattern));
                }
            }
        }

        private void CheckDefender(DefenderUpdateOptions? defender)
        {
            if (defender is { InImage: true } && Has(defender.Kit)
                && WinPath.GetExtension(defender.Kit.Trim()) is var kit && !kit.Equals(".zip", StringComparison.OrdinalIgnoreCase) && !kit.Equals(".cab", StringComparison.OrdinalIgnoreCase))
            {
                Error("NTL-UPD-108", "updates.defender.kit", $"{Brief(defender.Kit)} n'est pas un kit de Microsoft Defender (.zip ou .cab).");
            }

            if (defender is { AtFirstStart: true } && Has(defender.Installer)
                && !WinPath.GetExtension(defender.Installer.Trim()).Equals(".exe", StringComparison.OrdinalIgnoreCase))
            {
                Error("NTL-UPD-109", "updates.defender.installer", $"{Brief(defender.Installer)} n'est pas un programme (.exe).");
            }
        }

        private const string NoHardware = "Aucun matériel importé : tous les pilotes sont ajoutés.";

        private void CheckOnlineUpdates(OnlineUpdateOptions? online)
        {
            if (online is not { Enabled: true })
            {
                return;
            }

            if (online.Kinds is not { Count: > 0 } kinds)
            {
                Warning("NTL-UPD-020", "updates.online.kinds", "Mises à jour en ligne : aucun type n'est choisi, rien ne sera cherché.");
                return;
            }

            for (var i = 0; i < kinds.Count; i++)
            {
                if (!UpdateAdvisor.SearchableKinds.Contains(kinds[i]))
                {
                    Warning("NTL-UPD-021", Index("updates.online.kinds", i), $"Le type « {CamelCase(kinds[i].ToString())} » ne se cherche pas en ligne : il est ignoré.");
                }
            }

            if (Has(online.Folder) && online.Folder.Trim() is var folder
                && (folder.IndexOfAny(['"', '<', '>', '|', '?', '*']) >= 0 || folder.Any(char.IsControl)))
            {
                Error("NTL-UPD-022", "updates.online.folder", $"Dossier des mises à jour en ligne incorrect : {Brief(folder)}.");
            }

            if (Has(online.Build) && UpdateChoice.Parse(online.Build) is null)
            {
                Error("NTL-UPD-040", "updates.online.build", $"Build à atteindre incorrect : {Brief(online.Build)}.", "Un build et sa révision (26100.4349), ou un article (KB5060842).");
            }
        }

        private void CheckTargets(ImageTargets targets, bool processesBootWinPE, string path, string noneCode, string unprocessedCode, string subject)
        {
            if ((targets & ImageTargets.All) == ImageTargets.None)
            {
                Error(noneCode, path, $"{subject} n'a aucune image cible.");
                return;
            }

            var ignored = new List<string>();
            if (targets.HasFlag(ImageTargets.WinRE) && !ProcessesWinRE)
            {
                ignored.Add("WinRE");
            }

            if (targets.HasFlag(ImageTargets.BootWinPE) && !processesBootWinPE)
            {
                ignored.Add("Windows PE");
            }

            if (targets.HasFlag(ImageTargets.BootSetup) && !ProcessesBootSetup)
            {
                ignored.Add("programme d'installation");
            }

            if (ignored.Count > 0)
            {
                Report(
                    IssueSeverity.Warning,
                    unprocessedCode,
                    path,
                    $"{subject} vise des images non traitées.",
                    $"{FormatList(ignored)} : activez leur traitement, page « Images de démarrage ».");
            }
        }
    }
}
