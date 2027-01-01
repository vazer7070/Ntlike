using Ntlike.Core.Components.Dependencies;
using Ntlike.Core.Components.Protections;
using Ntlike.Core.Dism;
using Ntlike.Core.Files;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Registry;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Components.System;

/// <summary>
/// Retrait de ce que DISM ne gère pas dans l'édition montée : fichiers, applications système, tâches planifiées, services et
/// magasin de composants. Les motifs sont comparés au contenu de l'image à l'exécution.
/// </summary>
public static class SystemContentPlanner
{
    /// <summary>Ordre des extraits de post-installation qui désactivent les tâches planifiées ; ceux qui en activent suivent.</summary>
    public const int DisableTasksHookOrder = 50;

    /// <summary>
    /// Éléments de <c>Windows\WinSxS</c> conservés par <see cref="Finish"/> : manifestes, catalogues, pile de maintenance,
    /// démarrage et assemblys que les programmes chargent directement depuis ce dossier (jetons de clé publique des
    /// assemblys Windows partagés et de Visual C++ 2005/2008).
    /// </summary>
    public static IReadOnlyList<string> KeptComponentStoreItems { get; } =
    [
        "Catalogs",
        "FileMaps",
        "Fusion",
        "InstallTemp",
        "Manifests",
        "SettingsManifests",
        "*_microsoft-windows-servicing*",
        "*_microsoft-windows-s..*stack*",
        "*_microsoft-windows-b*boot*",
        "*_6595b64144ccf1df_*",
        "*_1fc8b3b9a1e18e3b_*",
    ];

    /// <summary>Éléments sans lesquels le magasin n'est pas reconnu : rien n'y est alors supprimé.</summary>
    private static readonly string[] RequiredComponentStoreItems = ["Manifests", "Catalogs", "*_microsoft-windows-servicingstack_*", "*_microsoft.windows.common-controls_*"];

    /// <summary>
    /// Étapes de retrait de l'édition courante, après la maintenance de l'image (mises à jour, fonctionnalités, pilotes), qui
    /// remettrait ce contenu.
    /// </summary>
    public static IEnumerable<PlanStep> Remove(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Target is not { Kind: ImageTargetKind.Install })
        {
            return [];
        }

        AddTaskHooks(context, RemovalLists.Of(context.Preset, RemovalList.DisabledTasks), enable: false);
        AddTaskHooks(context, context.Preset.Components?.EnableTasks ?? [], enable: true);
        return new[] { ServiceDependenciesStep(context) }.OfType<PlanStep>().Concat(ComponentPlanner.RemovePaths(context)).Concat(new[]
        {
            HiveStep(context, RemovalList.SystemApps, "system-apps-remove", "applications système", "SystemApps.ps1", OfflineHiveKind.Software, "software"),
            HiveStep(context, RemovalList.Tasks, "tasks-remove", "tâches planifiées", "Tasks.ps1", OfflineHiveKind.Software, "software"),
            HiveStep(context, RemovalList.Services, "services-remove", "services", "Services.ps1", OfflineHiveKind.System, "system"),
        }.OfType<PlanStep>()).ToList();
    }

    /// <summary>
    /// Anciennes versions d'applications, une fois celles du preset ajoutées (<c>components.cleanApps</c>), puis fusion des fichiers
    /// identiques de celles qui restent. Au niveau « Natif », seule cette fusion, que DISM fait, a lieu.
    /// </summary>
    public static IEnumerable<PlanStep> CleanApps(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Target is not { Kind: ImageTargetKind.Install } target || context.Preset.Components?.CleanApps != true)
        {
            return [];
        }

        return new[]
        {
            !EffectiveRemovals.AllowsOldApps(context.Preset.Components.Level) ? null : RegistryPlanner.BuildHiveStep(
                context,
                target,
                "appx-old-remove",
                "Suppression des anciennes versions d'applications",
                PlanPhase.RemoveComponents,
                [OfflineHiveKind.Software],
                [
                    new PowerShellAction(SystemScripts.Build(context, "OldApps.ps1", ("software", SystemScripts.HiveName(OfflineHiveKind.Software, null))))
                    {
                        Description = "Supprime les versions d'applications que plus rien n'utilise",
                    },
                ],
                scope: null),
            new PlanStep
            {
                Id = context.StepId("appx-optimize"),
                Title = "Fusion des fichiers identiques des applications",
                Phase = PlanPhase.RemoveComponents,
                TargetLabel = target.Label,
                Actions =
                [
                    DismCommand.Create(
                        context,
                        DismArgs.OptimizeProvisionedAppx(DismImageRef.Offline(target.MountDirectory)),
                        "Remplace les fichiers identiques des applications par des liens (un échec n'arrête pas la construction)",
                        servicing: true) with { AllowFailure = true },
                ],
                IsLongRunning = true,
            },
        }.OfType<PlanStep>();
    }

    /// <summary>
    /// Dernières étapes avant le démontage, une fois l'image complète : dossiers qui contiennent WinRE s'il vient d'être traité,
    /// puis réduction du magasin de composants (<c>components.trimComponentStore</c>).
    /// </summary>
    public static IEnumerable<PlanStep> Finish(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Target is not { Kind: ImageTargetKind.Install } target)
        {
            yield break;
        }

        foreach (var step in ComponentPlanner.RemoveLatePaths(context))
        {
            yield return step;
        }

        if (context.Preset.Components?.TrimComponentStore == true)
        {
            yield return new PlanStep
            {
                Id = context.StepId("component-store-trim"),
                Title = "Réduction du magasin de composants (WinSxS)",
                Phase = PlanPhase.Cleanup,
                TargetLabel = target.Label,
                Actions =
                [
                    new PowerShellAction(SystemScripts.Build(
                        context,
                        "TrimComponentStore.ps1",
                        ("keep", KeptComponentStoreItems),
                        ("required", RequiredComponentStoreItems)))
                    {
                        Description = "Supprime de WinSxS ce que Windows n'utilise pas en fonctionnement",
                    },
                ],
                IsLongRunning = true,
            };
        }
    }

    /// <summary>
    /// Script qui rend supprimables les paquets CBS désignés, à exécuter avec la ruche SOFTWARE chargée ; null si aucun motif.
    /// </summary>
    internal static PlanStep? UnhideMatchingPackages(
        PlanContext context, IReadOnlyList<string> patterns, string id = "packages-unhide", string title = "Paquets à supprimer rendus visibles")
    {
        // « unhidePackages » a déjà rendu tous les paquets supprimables.
        return patterns.Count == 0 || context.Preset.Components.UnhidePackages
            ? null
            : RegistryPlanner.BuildHiveStep(
                context,
                context.RequireTarget(),
                id,
                title,
                PlanPhase.RemoveComponents,
                [OfflineHiveKind.Software],
                [
                    new PowerShellAction(SystemScripts.Build(context, "HiddenPackages.ps1", ("patterns", patterns), SystemScripts.Protected(context, RemovalList.Packages), ("software", SystemScripts.HiveName(OfflineHiveKind.Software, null))))
                    {
                        Description = $"Rend supprimables les paquets : {PlanningSupport.FormatList(patterns, 10)}",
                    },
                ],
                scope: null);
    }

    private static PlanStep? HiveStep(PlanContext context, RemovalList list, string name, string label, string template, OfflineHiveKind hive, string variable)
    {
        var patterns = RemovalPatterns.Normalize(RemovalLists.Of(context.Preset, list));
        if (RemovalPatterns.Parse(patterns).IsEmpty)
        {
            return null;
        }

        return RegistryPlanner.BuildHiveStep(
            context,
            context.RequireTarget(),
            name,
            $"Suppression : {label}",
            PlanPhase.RemoveComponents,
            [hive],
            [
                new PowerShellAction(SystemScripts.Build(context, template, ("patterns", patterns), SystemScripts.Protected(context, list), (variable, SystemScripts.HiveName(hive, null))))
                {
                    Description = $"Supprime {label} : {PlanningSupport.FormatList(patterns, 10)}",
                },
            ],
            scope: null);
    }

    /// <summary>Dépendances retirées, avant les fichiers et les services : ceux dont plus rien n'a besoin ne sont ni signalés ni conservés.</summary>
    private static PlanStep? ServiceDependenciesStep(PlanContext context)
    {
        foreach (var (i, name) in ServiceDependencies.InvalidNames(context.Preset))
        {
            context.AddOnce(
                IssueSeverity.Error,
                RegistryIssueCodes.InvalidServiceName,
                $"Nom de service invalide : {ShortText.Quote(name, 60)}",
                $"services.removeDependencies[{i}]",
                "Nom court attendu (ex. DiagTrack), sans « \\ » ni « / ».");
        }

        var removals = ServiceDependencies.Of(context.Preset);
        return removals.Count == 0 ? null : RegistryPlanner.BuildHiveStep(
            context,
            context.RequireTarget(),
            "services-dependencies",
            "Dépendances de services retirées",
            PlanPhase.RemoveComponents,
            [OfflineHiveKind.System],
            [
                new PowerShellAction(SystemScripts.Build(
                    context,
                    "ServiceDependencies.ps1",
                    ("dependencies", removals.SelectMany(r => r.Dependencies.Select(d => $"{r.Service}|{d}")).ToList()),
                    ("system", SystemScripts.HiveName(OfflineHiveKind.System, null))))
                {
                    Description = $"Retire des dépendances à : {PlanningSupport.FormatList(removals.Select(r => r.Service).ToList(), 10)}",
                },
            ],
            scope: null);
    }

    /// <summary>
    /// Le XML d'une tâche ne peut pas être modifié hors ligne (son empreinte est vérifiée) : les tâches sont désactivées ou activées au
    /// début de la post-installation, puis de nouveau à la fin pour celles que Windows ou un logiciel a créées entre-temps.
    /// </summary>
    private static void AddTaskHooks(PlanContext context, IReadOnlyList<string> list, bool enable)
    {
        var patterns = RemovalPatterns.Normalize(list);
        if (RemovalPatterns.Parse(patterns).IsEmpty)
        {
            return;
        }

        var script = PlanningSupport.Script(
        [
            "$patterns = " + SystemScripts.Literal(patterns),
            "$enable = " + (enable ? "$true" : "$false"),
            .. RemovalPatterns.PowerShellFunctions.Split('\n'),
            .. SystemScripts.Template("SwitchTasks.ps1").Split('\n'),
        ]);
        foreach (var (stage, label) in new[]
        {
            (PostSetupHookStage.Early, enable ? "Tâches planifiées activées" : "Tâches planifiées désactivées"),
            (PostSetupHookStage.Final, enable ? "Tâches planifiées activées (tâches récentes)" : "Tâches planifiées désactivées (tâches récentes)"),
        })
        {
            context.Contributions.SetupCompleteHooks.Add(new PostSetupHook
            {
                Label = label,
                PowerShell = script,
                Stage = stage,
                Order = DisableTasksHookOrder + (enable ? 1 : 0),
            });
        }
    }
}
