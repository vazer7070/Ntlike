using System.Text.RegularExpressions;
using Ntlike.Core.Catalog;
using Ntlike.Core.Components;
using Ntlike.Core.Components.Bundles;
using Ntlike.Core.Components.System;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Presets;

public static partial class PresetValidator
{
    /// <summary>Commandes qui ajoutent une fonctionnalité, une capacité ou une mise à jour à Windows.</summary>
    [GeneratedRegex(@"Enable-WindowsOptionalFeature|Add-WindowsCapability|Add-WindowsPackage|Install-WindowsFeature|Install-WindowsUpdate|/(Enable-Feature|Add-Capability|Add-Package)\b|\bwusa(\.exe)?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ServicingCommand();

    private sealed partial class Checker
    {
        /// <summary>Ensembles, applications système, tâches, services et pilotes fournis avec Windows à retirer.</summary>
        private void CheckSystemContent()
        {
            if (P.Components is { } components)
            {
                CheckBundles(components);
                CheckContentList(RemovalList.SystemApps, components.RemoveSystemApps, "des applications système à supprimer", "NTL-COMP-120");
                CheckContentList(RemovalList.Tasks, components.RemoveTasks, "des tâches à supprimer", null);
                CheckContentList(RemovalList.DisabledTasks, components.DisableTasks, "des tâches à désactiver", null);
                CheckEnabledTasks(components);
                if (Removals.Components.TrimComponentStore)
                {
                    Report(
                        IssueSeverity.Warning,
                        "NTL-COMP-119",
                        "components.trimComponentStore",
                        "Windows n'acceptera plus ni mise à jour, ni fonctionnalité, ni langue.",
                        "Ce que le preset intègre à l'image reste installé. Ensuite, Windows Update, « dism /Enable-Feature », « /Add-Capability » "
                        + "et la réparation de Windows (sfc) échouent.");
                    foreach (var (i, script) in Items(P.PostSetup?.Scripts))
                    {
                        if (script.Enabled && Has(script.Content) && ServicingCommand().IsMatch(script.Content))
                        {
                            Report(
                                IssueSeverity.Warning,
                                "NTL-COMP-122",
                                Index("postSetup.scripts", i),
                                "Ce script ajoute à Windows un contenu que la réduction du magasin de composants rend impossible.",
                                "Demandez la fonctionnalité, la capacité ou la mise à jour dans « features » ou « updates » : elle est ajoutée à l'image avant "
                                + "la réduction.");
                        }
                    }
                }
            }

            CheckContentList(RemovalList.Services, P.Services?.Remove, "des services à supprimer", "NTL-COMP-121");
            CheckContentList(RemovalList.InboxDrivers, P.Drivers?.RemoveInboxDrivers, "des pilotes de Windows à supprimer", "NTL-DRV-106");
        }

        /// <summary>Tâches à activer : mêmes formes que les autres listes de tâches, et aucune qui soit aussi supprimée ou désactivée.</summary>
        private void CheckEnabledTasks(ComponentOptions components)
        {
            const string List = "components.enableTasks";
            CheckStringList(components.EnableTasks, List, "NTL-COMP-101", "NTL-COMP-103", "des tâches à activer");
            var removed = RemovalPatterns.Parse(RemovalLists.Of(Removals, RemovalList.Tasks));
            var disabled = RemovalPatterns.Parse(components.DisableTasks);
            foreach (var (i, pattern) in Items(components.EnableTasks))
            {
                if (!Has(pattern))
                {
                    continue;
                }

                if (RemovalLists.NameProblem(RemovalList.Tasks, pattern) is { } problem)
                {
                    Report(IssueSeverity.Error, "NTL-COMP-118", Index(List, i), $"{Brief(pattern)} : {problem}.");
                }
                else if (!RemovalPatterns.IsKeep(pattern))
                {
                    var name = RemovalPatterns.Bare(pattern);
                    var names = CriticalContent.NamesOf(RemovalList.Tasks, name);
                    if (removed.Match(names) is not null)
                    {
                        Report(IssueSeverity.Warning, "NTL-COMP-130", Index(List, i), $"{Brief(name)} est aussi supprimée : elle ne sera pas activée.");
                    }
                    else if (disabled.Match(names) is not null)
                    {
                        Report(IssueSeverity.Warning, "NTL-COMP-130", Index(List, i), $"{Brief(name)} est aussi désactivée : elle restera activée.");
                    }
                }
            }
        }

        private void CheckBundles(ComponentOptions components)
        {
            const string List = "components.removeBundles";
            CheckStringList(components.RemoveBundles, List, "NTL-COMP-101", "NTL-COMP-103", "des ensembles à retirer");
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (i, id) in Items(components.RemoveBundles))
            {
                if (!Has(id) || !seen.Add(id.Trim()))
                {
                    continue;
                }

                if (BundleCatalog.Default.Find(id) is not { } bundle)
                {
                    Report(IssueSeverity.Warning, "NTL-COMP-116", Index(List, i), $"Ensemble {Brief(id)} inconnu : il est ignoré.");
                }
                else if (bundle.Risk >= RiskLevel.Risky && (components.Protect is not { Count: > 0 } && components.Level == RemovalLevel.Unlimited || RemovalCoverage.Of(bundle, P) != BundleCoverage.None && !RemovalCoverage.IsProtected(bundle, P)))
                {
                    Report(IssueSeverity.Warning, "NTL-COMP-117", Index(List, i), $"{bundle.Name} : {Continuation(bundle.Description ?? string.Empty)}", bundle.Notes);
                }
            }
        }

        /// <summary>Phrase placée après deux-points : sans majuscule si elle commence par un mot courant.</summary>
        private static string Continuation(string sentence) =>
            sentence.Split(' ', '\'')[0] is "Plus" or "Les" or "Le" or "La" or "L" or "Un" or "Une" or "Certains" or "Seul"
                ? char.ToLowerInvariant(sentence[0]) + sentence[1..]
                : sentence;

        private void CheckContentList(RemovalList list, List<string>? patterns, string what, string? criticalCode)
        {
            var listPath = RemovalLists.PathOf(list);
            CheckStringList(patterns, listPath, "NTL-COMP-101", "NTL-COMP-103", what);
            foreach (var (i, pattern) in Items(patterns))
            {
                if (Has(pattern) && RemovalLists.NameProblem(list, pattern) is { } problem)
                {
                    Report(IssueSeverity.Error, "NTL-COMP-118", Index(listPath, i), $"{Brief(pattern)} : {problem}.");
                }
            }

            if (criticalCode is null)
            {
                return;
            }

            foreach (var (index, message, detail) in CriticalContent.Notices(list, RemovalLists.Of(Removals, list)))
            {
                Report(IssueSeverity.Warning, criticalCode, Index(listPath, index), message, detail);
            }
        }
    }
}
