using System.Globalization;
using Ntlike.Core.Components.Bundles;
using Ntlike.Core.Components.Protections;
using Ntlike.Core.Components.System;
using Ntlike.Core.Dism;
using Ntlike.Core.Imaging;
using Ntlike.Core.Languages;
using Ntlike.Core.Languages.Planning;
using Ntlike.Core.Languages.Sources;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Reports;
using Ntlike.Core.Updates;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Components;

/// <summary>
/// Suppression (Appx, capacités, fonctionnalités, paquets, fichiers) et ajouts (fonctionnalités, capacités, Appx) dans une
/// édition d'install.wim. Les suppressions de composants sont des actions DISM dynamiques (<see cref="DismPatternAction"/>) résolues à
/// l'exécution contre le contenu réel de l'image ; le planificateur signale les motifs qui touchent un composant utile à
/// Windows, sans en écarter aucun.
/// </summary>
public static class ComponentPlanner
{
    /// <summary>
    /// Dernière build où .NET Framework 3.5 est une fonctionnalité : à partir de Windows 11 26H1 (28000), Microsoft n'en livre qu'un programme
    /// d'installation, que DISM ne peut pas ajouter à une image.
    /// </summary>
    public const int NetFx3LastFeatureBuild = 27964;

    private static readonly string[] AppxExtensions = [".appx", ".appxbundle", ".msix", ".msixbundle"];

    /// <summary>
    /// Étapes de suppression par DISM pour l'édition courante (cibles Install uniquement), dans l'ordre : applications,
    /// capacités, fonctionnalités, paquets.
    /// </summary>
    public static IEnumerable<PlanStep> RemoveComponents(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var target = context.Target;
        if (target is null || target.Kind != ImageTargetKind.Install || context.Preset.Components is not { } options)
        {
            return [];
        }

        var build = PlanningSupport.ResolveBuild(context);
        var image = target.MountDirectory;
        var steps = new List<PlanStep>();

        var appx = PatternsOf(context, ComponentKind.Appx, options.RemoveAppx, "components.removeAppx", build);
        if (appx.Count > 0)
        {
            steps.Add(RemovalStep(
                context,
                "appx-remove",
                $"Suppression des applications provisionnées ({Count(appx.Count, "motif")})",
                new RemoveProvisionedAppxAction(image, appx) { Protected = ProtectedOf(context, RemovalList.Appx), MayBeUnsupported = !PlanningSupport.HasApps(context), Description = $"Supprime les applications provisionnées : {PlanningSupport.FormatList(appx, 10)}" }));
        }

        var capabilities = PatternsOf(context, ComponentKind.Capability, options.RemoveCapabilities, "components.removeCapabilities", build);
        if (capabilities.Count > 0)
        {
            steps.Add(RemovalStep(
                context,
                "capabilities-remove",
                $"Suppression des capacités ({Count(capabilities.Count, "motif")})",
                new RemoveCapabilitiesAction(image, capabilities) { Protected = ProtectedOf(context, RemovalList.Capabilities), MayBeUnsupported = !PlanningSupport.HasCapabilities(context), Description = $"Supprime les capacités : {PlanningSupport.FormatList(capabilities, 10)}" }));
        }

        var features = PatternsOf(context, ComponentKind.Feature, options.DisableFeatures, "components.disableFeatures", build);
        if (features.Count > 0)
        {
            steps.Add(RemovalStep(
                context,
                "features-disable",
                $"Désactivation des fonctionnalités ({Count(features.Count, "motif")})" + (options.RemoveFeaturePayload ? ", charge utile supprimée" : string.Empty),
                new DisableFeaturesAction(image, features)
                {
                    RemovePayload = options.RemoveFeaturePayload,
                    Protected = ProtectedOf(context, RemovalList.Features),
                    Description = $"Désactive les fonctionnalités : {PlanningSupport.FormatList(features, 10)}"
                        + (options.RemoveFeaturePayload ? " (avec /Remove)" : string.Empty),
                }));
        }

        var packages = PatternsOf(context, ComponentKind.Package, options.RemovePackages, "components.removePackages", build);
        if (packages.Count > 0)
        {
            if (SystemContentPlanner.UnhideMatchingPackages(context, packages) is { } unhide)
            {
                steps.Add(unhide);
            }

            steps.Add(RemovalStep(
                context,
                "packages-remove",
                $"Suppression de paquets du magasin de composants ({Count(packages.Count, "motif")})",
                new RemovePackagesAction(image, packages) { Protected = ProtectedOf(context, RemovalList.Packages), Description = $"Supprime les paquets : {PlanningSupport.FormatList(packages, 10)}" }));
        }

        return steps;
    }

    /// <summary>
    /// Second retrait des fonctionnalités, entre les mises à jour et les fonctionnalités demandées : fait plus tard, il
    /// désactiverait celles qu'<c>/Enable-Feature /All</c> vient d'activer.
    /// </summary>
    internal static IEnumerable<PlanStep> RemoveReturnedFeatures(PlanContext context) =>
        Again(context, "features-returned", "Fonctionnalités revenues avec les mises à jour", action => action is DisableFeaturesAction);

    /// <summary>
    /// Second retrait des applications, capacités et paquets, après le dernier paquet ajouté : ce que les mises à jour ont ramené.
    /// Ce que le preset ajoute lui-même est gardé.
    /// </summary>
    internal static IEnumerable<PlanStep> RemoveReturned(PlanContext context)
    {
        var (packages, capabilities) = UpdatePlanner.RequestedPackages(context);
        var again = Again(
            context,
            "returned-remove",
            "Retrait de ce que les ajouts ont ramené",
            action => action is not DisableFeaturesAction,
            action => action switch
            {
                RemovePackagesAction => packages,
                RemoveCapabilitiesAction => capabilities,
                _ => [],
            }).ToList();

        // Les paquets que les mises à jour ont remis sont de nouveau masqués : DISM refuserait de les retirer.
        const string Id = "returned-unhide";
        const string Title = "Paquets revenus rendus supprimables";
        var patterns = again.SelectMany(s => s.Actions).OfType<RemovePackagesAction>().SelectMany(a => a.Patterns).ToList();
        return RegistryPlanner.UnhidePackages(context, Id, Title)
            .Concat(new[] { SystemContentPlanner.UnhideMatchingPackages(context, patterns, Id, Title) }.OfType<PlanStep>())
            .Concat(again);
    }

    private static IEnumerable<PlanStep> Again(
        PlanContext context, string id, string title, Func<DismPatternAction, bool> include, Func<DismPatternAction, IReadOnlyList<string>>? kept = null)
    {
        var actions = RemoveComponents(context).SelectMany(s => s.Actions).OfType<DismPatternAction>().Where(include)
            .Select(PlanAction (a) => a with { Returned = true, Description = null, Patterns = [.. a.Patterns, .. (kept?.Invoke(a) ?? []).Select(RemovalPatterns.ToKeep)] })
            .ToList();
        return actions.Count == 0 ? [] :
        [
            new PlanStep
            {
                Id = context.StepId(id),
                Title = title,
                Phase = PlanPhase.RemoveComponents,
                TargetLabel = context.RequireTarget().Label,
                Actions = actions,
                IsLongRunning = true,
            },
        ];
    }

    /// <summary>Fichiers et dossiers à supprimer, sauf ceux de <see cref="RemoveLatePaths"/>.</summary>
    internal static IEnumerable<PlanStep> RemovePaths(PlanContext context) =>
        RemovePathsStep(context, context.Preset.Components?.RemovePaths, late: false) is { } step ? [step] : [];

    /// <summary>Chemins qui contiennent Winre.wim, supprimés après son traitement.</summary>
    internal static IEnumerable<PlanStep> RemoveLatePaths(PlanContext context) =>
        RemovePathsStep(context, context.Preset.Components?.RemovePaths, late: true) is { } step ? [step] : [];

    /// <summary>
    /// Étapes d'ajout pour l'édition courante (cibles Install uniquement) : fonctionnalités (<c>/Enable-Feature /All</c>),
    /// capacités (sauf si elles sont intégrées avant la mise à jour cumulative par <see cref="UpdatePlanner"/>),
    /// puis étapes de mise à jour reportées après l'activation de NetFx3 (nouvelle application de la mise à jour cumulative,
    /// mises à jour .NET).
    /// </summary>
    public static IEnumerable<PlanStep> EnableFeatures(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var target = context.Target;
        if (target is null || target.Kind != ImageTargetKind.Install || context.Preset.Features is not { } options)
        {
            return [];
        }

        var steps = new List<PlanStep>();
        steps.AddRange(FeatureSteps(context, options));
        if (!UpdatePlanner.HandlesCapabilities(context))
        {
            steps.AddRange(CapabilitySteps(context, PlanPhase.EnableFeatures));
        }

        steps.AddRange(UpdatePlanner.DeferredSteps(context));
        steps.AddRange(Sysmon.Start(context));
        return steps;
    }

    /// <summary>
    /// Applications provisionnées de l'édition courante (cibles Install uniquement), après le retrait du contenu système, dont
    /// les motifs ne doivent pas les atteindre.
    /// </summary>
    public static IEnumerable<PlanStep> ProvisionApps(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Target is { Kind: ImageTargetKind.Install } && context.Preset.Features is { } options
            ? AppxSteps(context, options).ToList()
            : [];
    }

    /// <summary>Vrai si les fonctionnalités à activer comprennent .NET Framework 3.5 (<c>NetFx3</c>).</summary>
    public static bool EnablesNetFx3(Preset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        return CatalogMatcher.NormalizePatterns(preset.Features?.EnableFeatures)
            .Any(f => Wildcard.IsMatch("NetFx3", f));
    }

    /// <summary>Des fonctionnalités viennent d'une source choisie par l'utilisateur : leurs fichiers ne sont pas ceux de l'image à jour.</summary>
    internal static bool EnablesFromSource(Preset preset) =>
        HasOwnSource(preset) && CatalogMatcher.NormalizePatterns(preset.Features?.EnableFeatures).Count > 0;

    /// <summary>L'utilisateur a choisi la source des fonctionnalités : ce n'est pas celle du support.</summary>
    internal static bool HasOwnSource(Preset preset) =>
        !string.IsNullOrWhiteSpace(preset.Features?.FeatureSource)
        && !preset.Features.FeatureSource.Trim().Equals(new FeatureOptions().FeatureSource, StringComparison.OrdinalIgnoreCase);

    /// <summary>Capacités à ajouter (identités normalisées, sans doublon), telles que le preset les déclare.</summary>
    internal static IReadOnlyList<string> RequestedCapabilities(Preset preset) =>
        CatalogMatcher.NormalizePatterns(preset.Features?.AddCapabilities);

    /// <summary>
    /// Étape d'ajout des capacités (<c>/Add-Capability</c>) avec la source et <c>/LimitAccess</c> du preset. Utilisée par
    /// <see cref="EnableFeatures"/> et par <see cref="UpdatePlanner"/> (avant la mise à jour cumulative).
    /// </summary>
    internal static IReadOnlyList<PlanStep> CapabilitySteps(PlanContext context, PlanPhase phase)
    {
        var target = context.RequireTarget();
        if (context.Preset.Features is not { } options || options.AddCapabilities is not { Count: > 0 } requested)
        {
            return [];
        }

        var source = PlanningSupport.ExpandPath(context, options.CapabilitySource, out var mediaUnavailable);
        var image = DismImageRef.Offline(target.MountDirectory);
        var names = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < requested.Count; i++)
        {
            var raw = requested[i];
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            var name = raw.Trim();
            var path = $"features.addCapabilities[{i}]";
            if (Wildcard.HasWildcards(name))
            {
                PlanningSupport.AddIssueOnce(
                    context,
                    IssueSeverity.Error,
                    ComponentIssueCodes.CapabilityNameWildcard,
                    $"Capacité {PlanningSupport.QuoteShort(name)} : indiquez l'identité exacte, sans joker.",
                    path,
                    "Exemple : OpenSSH.Server~~~~0.0.1.0.");
                continue;
            }

            if (!name.Contains('~'))
            {
                var entry = CapabilityCatalog.Default.Entries.FirstOrDefault(e =>
                    e.Identity is not null && e.CapabilityName.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (entry?.Identity is null)
                {
                    PlanningSupport.AddIssueOnce(
                        context,
                        IssueSeverity.Error,
                        ComponentIssueCodes.CapabilityIdentityIncomplete,
                        $"Capacité {PlanningSupport.QuoteShort(name)} : identité complète attendue.",
                        path,
                        $"Exemples : {name}~~~~0.0.1.0, ou Language.Basic~~~fr-FR~0.0.1.0 pour une langue.");
                    continue;
                }

                PlanningSupport.AddIssueOnce(
                    context,
                    IssueSeverity.Info,
                    ComponentIssueCodes.CapabilityIdentityCompleted,
                    $"Capacité {PlanningSupport.QuoteShort(name)} ajoutée : {entry.Identity}.",
                    path);
                name = entry.Identity;
            }

            if (FeatureOnDemandCatalog.Find(name) is { System: not null } known && !known.AppliesTo(null, target.Info?.InstallationType))
            {
                PlanningSupport.AddIssueOnce(
                    context,
                    IssueSeverity.Warning,
                    LanguageIssueCodes.CapabilityForOtherSystem,
                    $"{known.Label} : prévue pour {SystemLabel(known.System)}, pas pour cette édition.",
                    path);
            }

            // Ce dont la fonctionnalité dépend passe avant elle ; DISM l'exige pour les composants d'une langue.
            foreach (var item in FeatureOnDemandCatalog.Requirements(name).Append(name).Where(seen.Add))
            {
                names.Add(item);
            }
        }

        if (names.Count == 0)
        {
            return [];
        }

        var script = LanguagePlanner.NeedsScript(context);
        ReportSource(
            context,
            source,
            mediaUnavailable,
            "features.capabilitySource",
            "capacités",
            missingSourceSeverity: script ? null : IssueSeverity.Warning,
            missingSourceCode: ComponentIssueCodes.CapabilityWithoutSource,
            missingSourceMessage: "Les capacités à ajouter n'ont pas de dossier source.",
            missingSourceDetail: "Hors ligne, DISM les prend sur le support « Languages and Optional Features » ; sans lui, l'ajout échoue généralement (0x800F081F).",
            acceptsImage: true);
        if (script)
        {
            return [LanguagePlanner.Capabilities(context, names, phase)];
        }

        if (source is not null)
        {
            LanguagePlanner.Report(context);
        }

        var actions = names.Select(name => DismCommand.Create(
            context,
            DismArgs.AddCapability(image, name, source, options.LimitAccess),
            $"Ajoute la capacité {name}",
            servicing: true)).ToList<PlanAction>();
        return
        [
            new PlanStep
            {
                Id = context.StepId("capabilities-add"),
                Title = $"Ajout de capacités ({Count(actions.Count, "capacité")})",
                Phase = phase,
                TargetLabel = target.Label,
                Actions = actions,
                IsLongRunning = true,
                Report = [.. names.Select(n => new ReportEntry(ReportSections.Features, ReportStatus.Added, FeatureOnDemandCatalog.Find(n)?.Label ?? n) { Detail = source ?? (options.LimitAccess ? "Image" : "Windows Update") })],
            },
        ];
    }

    private static string SystemLabel(string system) => system switch
    {
        "client" => "Windows client",
        "server" => "Windows Server",
        _ => "Server Core",
    };

    private static IReadOnlyList<ProtectedPattern> ProtectedOf(PlanContext context, RemovalList list) =>
        EffectiveRemovals.PatternsOf(context.Preset, list)
            .Where(p => RemovalLists.Of(context.Preset, list).Contains(RemovalPatterns.ToKeep(p.Pattern), StringComparer.OrdinalIgnoreCase))
            .ToList();

    /// <summary>Motifs de la liste, signalés s'ils retirent un composant utile ; vide si rien n'est retiré.</summary>
    private static IReadOnlyList<string> PatternsOf(PlanContext context, ComponentKind kind, List<string>? patterns, string optionPath, int? build)
    {
        var usesWinget = context.Preset.PostSetup?.Software?.Any(s => s is { Enabled: true, Kind: SoftwareKind.Winget }) == true;
        foreach (var notice in RemovalAdvice.ForPatterns(kind, patterns, optionPath, build, usesWinget))
        {
            // Un ensemble a son propre avertissement ; il ne dit pas qu'un logiciel du preset a besoin de ce qu'il retire.
            var fromBundle = BundleExpansion.IsFromBundle(context.Preset, RemovalLists.For(kind), patterns![IndexOf(notice.Path)]);
            if (fromBundle && notice.Reason != RemovalReason.RequiredByWinget)
            {
                continue;
            }

            var code = notice.Reason switch
            {
                RemovalReason.TooBroad => ComponentIssueCodes.PatternTooBroad,
                RemovalReason.Protected => ComponentIssueCodes.ProtectedComponent,
                RemovalReason.RequiredByWinget => ComponentIssueCodes.RequiredByWinget,
                _ => ComponentIssueCodes.RiskyComponent,
            };
            PlanningSupport.AddIssueOnce(context, IssueSeverity.Warning, code, notice.Message, fromBundle ? "components.removeBundles" : notice.Path, notice.Detail);
        }

        var set = RemovalPatterns.Parse(patterns);
        return set.IsEmpty ? [] : RemovalPatterns.Normalize(patterns);
    }

    private static int IndexOf(string path) => int.Parse(path[(path.LastIndexOf('[') + 1)..^1], CultureInfo.InvariantCulture);

    /// <summary>
    /// Fichiers et dossiers à supprimer. Ceux qui contiennent Winre.wim attendent la fin de l'édition si WinRE est traité
    /// (<paramref name="late"/>). Les motifs, et les dossiers dont une partie est conservée, sont résolus à l'exécution.
    /// </summary>
    private static PlanStep? RemovePathsStep(PlanContext context, List<string>? paths, bool late)
    {
        if (paths is not { Count: > 0 })
        {
            return null;
        }

        if (!late)
        {
            foreach (var notice in RemovalAdvice.ForPaths(paths, "components.removePaths"))
            {
                var invalid = notice.Reason == RemovalReason.InvalidPath;
                if (!invalid && BundleExpansion.IsFromBundle(context.Preset, RemovalList.Paths, paths[IndexOf(notice.Path)]))
                {
                    continue;
                }

                PlanningSupport.AddIssueOnce(
                    context,
                    invalid ? IssueSeverity.Error : IssueSeverity.Warning,
                    invalid ? ComponentIssueCodes.InvalidRemovePath : ComponentIssueCodes.CriticalRemovePath,
                    notice.Message,
                    notice.Path,
                    notice.Detail);
            }
        }

        var target = context.RequireTarget();
        var serviceWinRE = context.Preset.BootImage?.ServiceWinRE == true;
        var checks = paths.Select(ImagePathGuard.Check).Where(c => c.IsAllowed).ToList();
        var kept = checks.Where(c => c.IsKept).Select(c => c.RelativePath!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var accepted = checks
            .Where(c => !c.IsKept && late == (serviceWinRE && TouchesWinRE(c.RelativePath!)))
            .DistinctBy(c => c.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (accepted.Count == 0)
        {
            return null;
        }

        if (late)
        {
            PlanningSupport.AddIssueOnce(
                context,
                IssueSeverity.Warning,
                ComponentIssueCodes.WinREPathRemoved,
                "WinRE est personnalisé puis supprimé de l'image.",
                "bootImage.serviceWinRE",
                "Winre.wim est supprimé après son traitement : désactivez ce traitement pour gagner du temps.");
        }

        // Seule l'image nomme les fichiers des services protégés : le script les cherche avant de retirer quoi que ce soit.
        var services = SystemScripts.Protected(context, RemovalList.Services).Value as IReadOnlyList<string> ?? [];
        var actions = new List<PlanAction>();
        var patterns = new List<string>();
        foreach (var check in accepted)
        {
            var relative = check.RelativePath!;
            if (services.Count > 0 || check.HasWildcard || kept.Any(k => ProtectedPaths.Overlap(relative, k)))
            {
                patterns.Add(relative);
                continue;
            }

            actions.Add(new DeletePathAction(context.InImage(relative))
            {
                TakeOwnership = true,
                Recurse = true,
                IgnoreMissing = true,
                Description = $"Supprime {relative} de l'image",
            });
        }

        if (patterns.Count > 0)
        {
            // En premier : ce qu'un motif désigne peut être dans un dossier supprimé en entier.
            actions.Insert(0, new PowerShellAction(SystemScripts.Build(
                context,
                "Paths.ps1",
                ("patterns", patterns.Concat(kept.Select(RemovalPatterns.ToKeep))),
                SystemScripts.Protected(context, RemovalList.Paths),
                ("services", services),
                ("system", SystemScripts.HiveName(OfflineHiveKind.System, null))))
            {
                Description = $"Supprime de l'image : {PlanningSupport.FormatList(patterns, 10)}",
            });
        }

        return RegistryPlanner.BuildHiveStep(
            context,
            target,
            late ? "paths-remove-late" : "paths-remove",
            $"Suppression de fichiers et dossiers de l'image ({Count(accepted.Count, "chemin")})",
            late ? PlanPhase.Cleanup : PlanPhase.RemoveComponents,
            services.Count > 0 ? [OfflineHiveKind.System] : [],
            actions,
            scope: null);
    }

    /// <summary>Vrai si la suppression vise Winre.wim (ou un dossier qui le contient).</summary>
    private static bool TouchesWinRE(string relative)
    {
        var segments = relative.Split('\\');
        var target = ImagePaths.WinRE.Split('\\');
        return segments.Length <= target.Length && segments.Zip(target).All(p => Wildcard.IsMatch(p.Second, p.First));
    }

    private static IEnumerable<PlanStep> FeatureSteps(PlanContext context, FeatureOptions options)
    {
        List<string> requested = [.. options.EnableFeatures ?? [], .. ComponentUpdates.Features(context.Preset)];
        if (requested.Count == 0)
        {
            yield break;
        }

        var target = context.RequireTarget();
        var build = PlanningSupport.ResolveBuild(context);
        var image = DismImageRef.Offline(target.MountDirectory);
        var source = PlanningSupport.ExpandPath(context, options.FeatureSource, out var mediaUnavailable);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var any = false;
        for (var i = 0; i < requested.Count; i++)
        {
            var raw = requested[i];
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            var name = raw.Trim();
            var path = $"features.enableFeatures[{i}]";
            if (Wildcard.HasWildcards(name))
            {
                PlanningSupport.AddIssueOnce(
                    context,
                    IssueSeverity.Error,
                    ComponentIssueCodes.FeatureNameWildcard,
                    $"Fonctionnalité {PlanningSupport.QuoteShort(name)} : indiquez le nom exact, sans joker.",
                    path,
                    "Exemple : NetFx3.");
                continue;
            }

            if (!seen.Add(name))
            {
                continue;
            }

            var isNetFx3 = name.Equals("NetFx3", StringComparison.OrdinalIgnoreCase);
            var failure = FailurePolicy.Abort;
            if (isNetFx3 && LanguagePlanner.NetFx3Installer(context) is not null)
            {
                continue;
            }

            if (isNetFx3 && source is null)
            {
                PlanningSupport.AddIssueOnce(
                    context,
                    IssueSeverity.Error,
                    ComponentIssueCodes.SourceWithoutMedia,
                    ".NET Framework 3.5 demande un dossier source.",
                    path,
                    "Dossier sources\\sxs d'un support de la même build." + (mediaUnavailable ? " " + PlanningSupport.NoMedia : string.Empty));
                continue;
            }

            if (isNetFx3 && build > NetFx3LastFeatureBuild)
            {
                PlanningSupport.AddIssueOnce(
                    context,
                    IssueSeverity.Warning,
                    ComponentIssueCodes.NetFx3NotAFeature,
                    $".NET Framework 3.5 n'est plus une fonctionnalité de la build {build}.",
                    path,
                    "L'activation est tentée, sans interrompre le plan si elle échoue. Depuis Windows 11 26H1, un programme de Microsoft l'installe sur le poste : indiquez-le, ou laissez NTLike le télécharger.");
                failure = FailurePolicy.Continue;
            }

            any = true;
            yield return new PlanStep
            {
                Id = context.StepId("feature-enable"),
                Title = $"Activation de la fonctionnalité {name}",
                Phase = PlanPhase.EnableFeatures,
                TargetLabel = target.Label,
                Actions =
                [
                    DismCommand.Create(
                        context,
                        DismArgs.EnableFeature(image, name, all: true, source: source, limitAccess: options.LimitAccess),
                        $"Active la fonctionnalité {name} et ses fonctionnalités parentes (/All)",
                        servicing: true),
                ],
                OnFailure = failure,
                IsLongRunning = true,
            };
        }

        if (any)
        {
            ReportSource(context, source, mediaUnavailable, "features.featureSource", "fonctionnalités", missingSourceSeverity: null, missingSourceCode: null, missingSourceMessage: null);
        }
    }

    private static IEnumerable<PlanStep> AppxSteps(PlanContext context, FeatureOptions options)
    {
        if (options.AddAppx is not { Count: > 0 } requested)
        {
            yield break;
        }

        var target = context.RequireTarget();
        var image = DismImageRef.Offline(target.MountDirectory);
        for (var i = 0; i < requested.Count; i++)
        {
            var item = requested[i];
            if (item is null || !item.Enabled)
            {
                continue;
            }

            var path = $"features.addAppx[{i}]";
            var package = PlanningSupport.ExpandPath(context, item.PackagePath, out var mediaUnavailable);
            if (package is null)
            {
                PlanningSupport.AddIssueOnce(
                    context,
                    IssueSeverity.Error,
                    mediaUnavailable ? ComponentIssueCodes.AppxFileMissing : ComponentIssueCodes.AppxPathEmpty,
                    mediaUnavailable ? $"Application {PlanningSupport.QuotePath(item.PackagePath)} introuvable." : "Application à ajouter sans fichier.",
                    path + ".packagePath",
                    mediaUnavailable ? PlanningSupport.NoMedia : null);
                continue;
            }

            if (!AppxExtensions.Contains(WinPath.GetExtension(package), StringComparer.OrdinalIgnoreCase))
            {
                PlanningSupport.AddIssueOnce(
                    context,
                    IssueSeverity.Warning,
                    ComponentIssueCodes.AppxUnexpectedExtension,
                    $"{PlanningSupport.QuotePath(package)} n'est pas un paquet d'application.",
                    path + ".packagePath",
                    "Attendu : .appx, .appxbundle, .msix ou .msixbundle.");
            }

            var missing = new List<string>();
            if (PlanningSupport.CanVerify(context, package) && !context.Inputs.FileExists(package))
            {
                missing.Add(package);
            }

            var dependencies = new List<string>();
            foreach (var dependency in item.DependencyPackagePaths ?? [])
            {
                var resolved = PlanningSupport.ExpandPath(context, dependency, out var dependencyWithoutMedia);
                if (resolved is null)
                {
                    if (dependencyWithoutMedia)
                    {
                        missing.Add(dependency);
                    }

                    continue;
                }

                if (PlanningSupport.CanVerify(context, resolved) && !context.Inputs.FileExists(resolved))
                {
                    missing.Add(resolved);
                }

                dependencies.Add(resolved);
            }

            var license = PlanningSupport.ExpandPath(context, item.LicensePath, out var licenseWithoutMedia);
            if (licenseWithoutMedia)
            {
                missing.Add(item.LicensePath!);
            }
            else if (license is not null && PlanningSupport.CanVerify(context, license) && !context.Inputs.FileExists(license))
            {
                missing.Add(license);
            }

            if (missing.Count > 0)
            {
                PlanningSupport.AddIssueOnce(
                    context,
                    IssueSeverity.Error,
                    ComponentIssueCodes.AppxFileMissing,
                    $"Application {PlanningSupport.QuoteShort(WinPath.GetFileName(package))} : {(missing.Count > 1 ? "fichiers introuvables" : "fichier introuvable")}.",
                    path,
                    string.Join("\n", missing));
                continue;
            }

            if (dependencies.Count == 0)
            {
                PlanningSupport.AddIssueOnce(
                    context,
                    IssueSeverity.Info,
                    ComponentIssueCodes.AppxWithoutDependencies,
                    $"Application {PlanningSupport.QuoteShort(WinPath.GetFileName(package))} ajoutée sans dépendance.",
                    path + ".dependencyPackagePaths",
                    "Si elle demande un framework absent de l'image (VCLibs, UI.Xaml…), l'ajout échoue.");
            }

            yield return new PlanStep
            {
                Id = context.StepId("appx-add"),
                Title = $"Provisionnement de l'application {WinPath.GetFileName(package)}",
                Phase = PlanPhase.EnableFeatures,
                TargetLabel = target.Label,
                Actions =
                [
                    DismCommand.Create(
                        context,
                        DismArgs.AddProvisionedAppx(image, package, dependencies, license, item.Regions),
                        $"Provisionne {WinPath.GetFileName(package)}" + (license is null ? " (sans licence : /SkipLicense)" : string.Empty),
                        servicing: true),
                ],
                IsLongRunning = true,
            };
        }
    }

    /// <summary>Signale une source inutilisable : <c>{media}</c> sans support, source absente ou introuvable.</summary>
    private static void ReportSource(
        PlanContext context,
        string? source,
        bool mediaUnavailable,
        string optionPath,
        string what,
        IssueSeverity? missingSourceSeverity,
        string? missingSourceCode,
        string? missingSourceMessage,
        string? missingSourceDetail = null,
        bool acceptsImage = false)
    {
        if (mediaUnavailable)
        {
            PlanningSupport.AddIssueOnce(
                context,
                IssueSeverity.Warning,
                ComponentIssueCodes.SourceWithoutMedia,
                $"Source des {what} indisponible.",
                optionPath,
                PlanningSupport.NoMedia + " Ce qui manque à l'image ne pourra pas être installé.");
            return;
        }

        if (source is null)
        {
            if (missingSourceSeverity is { } severity && missingSourceCode is not null && missingSourceMessage is not null)
            {
                PlanningSupport.AddIssueOnce(context, severity, missingSourceCode, missingSourceMessage, optionPath, missingSourceDetail);
            }

            return;
        }

        if (PlanningSupport.CanVerify(context, source) && !context.Inputs.DirectoryExists(source)
            && !(acceptsImage && LanguageSource.IsImagePath(source) && context.Inputs.FileExists(source)))
        {
            PlanningSupport.AddIssueOnce(
                context,
                IssueSeverity.Warning,
                ComponentIssueCodes.SourceNotFound,
                $"Source des {what} introuvable : {PlanningSupport.QuotePath(source)}.",
                optionPath);
        }
    }

    private static PlanStep RemovalStep(PlanContext context, string name, string title, DismPatternAction action) => new()
    {
        Id = context.StepId(name),
        Title = title,
        Phase = PlanPhase.RemoveComponents,
        TargetLabel = context.RequireTarget().Label,
        Actions = [action],
        IsLongRunning = true,
    };

    private static string Count(int count, string noun) => count + " " + noun + (count > 1 ? "s" : string.Empty);
}
