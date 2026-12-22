using System.Text.RegularExpressions;
using Ntlike.Core.Catalog;
using Ntlike.Core.Dism;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Updates;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Components;

/// <summary>
/// Suppression (Appx, capacités, fonctionnalités, paquets, fichiers) et ajouts (fonctionnalités, capacités, Appx) dans une
/// édition d'install.wim. Les suppressions sont des actions DISM dynamiques (<see cref="DismPatternAction"/>) résolues à
/// l'exécution contre le contenu réel de l'image ; le planificateur refuse les motifs qui désignent un composant protégé du
/// catalogue et signale ceux qui touchent un composant risqué.
/// </summary>
public static class ComponentPlanner
{
    /// <summary>Build à partir de laquelle .NET Framework 3.5 n'est plus une fonctionnalité facultative (confiance moyenne).</summary>
    public const int NetFx3LastFeatureBuild = 27964;

    private static readonly string[] AppxExtensions = [".appx", ".appxbundle", ".msix", ".msixbundle"];

    /// <summary>
    /// Étapes de suppression pour l'édition courante (cibles Install uniquement), dans l'ordre : applications, capacités,
    /// fonctionnalités, paquets, fichiers.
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

        var appx = CheckRemovalPatterns(context, ComponentKind.Appx, options.RemoveAppx, "components.removeAppx", build);
        if (appx.Count > 0)
        {
            steps.Add(RemovalStep(
                context,
                "appx-remove",
                $"Suppression des applications provisionnées ({Count(appx.Count, "motif")})",
                new RemoveProvisionedAppxAction(image, appx) { Description = $"Supprime les applications provisionnées : {PlanningSupport.FormatList(appx, 10)}" }));
        }

        var capabilities = CheckRemovalPatterns(context, ComponentKind.Capability, options.RemoveCapabilities, "components.removeCapabilities", build);
        if (capabilities.Count > 0)
        {
            steps.Add(RemovalStep(
                context,
                "capabilities-remove",
                $"Suppression des capacités ({Count(capabilities.Count, "motif")})",
                new RemoveCapabilitiesAction(image, capabilities) { Description = $"Supprime les capacités : {PlanningSupport.FormatList(capabilities, 10)}" }));
        }

        var features = CheckRemovalPatterns(context, ComponentKind.Feature, options.DisableFeatures, "components.disableFeatures", build);
        if (features.Count > 0)
        {
            steps.Add(RemovalStep(
                context,
                "features-disable",
                $"Désactivation des fonctionnalités ({Count(features.Count, "motif")})" + (options.RemoveFeaturePayload ? ", charge utile supprimée" : string.Empty),
                new DisableFeaturesAction(image, features)
                {
                    RemovePayload = options.RemoveFeaturePayload,
                    Description = $"Désactive les fonctionnalités : {PlanningSupport.FormatList(features, 10)}"
                        + (options.RemoveFeaturePayload ? " (avec /Remove)" : string.Empty),
                }));
        }

        var packages = CheckRemovalPatterns(context, ComponentKind.Package, options.RemovePackages, "components.removePackages", build);
        if (packages.Count > 0)
        {
            steps.Add(RemovalStep(
                context,
                "packages-remove",
                $"Suppression de paquets du magasin de composants ({Count(packages.Count, "motif")})",
                new RemovePackagesAction(image, packages) { Description = $"Supprime les paquets : {PlanningSupport.FormatList(packages, 10)}" }));
        }

        if (RemovePathsStep(context, options.RemovePaths) is { } pathsStep)
        {
            steps.Add(pathsStep);
        }

        return steps;
    }

    /// <summary>
    /// Étapes d'ajout pour l'édition courante (cibles Install uniquement) : fonctionnalités (<c>/Enable-Feature /All</c>),
    /// capacités (sauf si elles sont intégrées avant la mise à jour cumulative par <see cref="UpdatePlanner"/>),
    /// étapes de mise à jour reportées après l'activation de NetFx3 (nouvelle application de la mise à jour cumulative,
    /// mises à jour .NET), puis applications provisionnées.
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
        steps.AddRange(AppxSteps(context, options));
        return steps;
    }

    /// <summary>Vrai si les fonctionnalités à activer comprennent .NET Framework 3.5 (<c>NetFx3</c>).</summary>
    public static bool EnablesNetFx3(Preset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        return CatalogMatcher.NormalizePatterns(preset.Features?.EnableFeatures)
            .Any(f => Wildcard.IsMatch("NetFx3", f));
    }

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
        var actions = new List<PlanAction>();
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
                    $"Capacité à ajouter {PlanningSupport.Quote(name)} : les jokers ne sont pas acceptés, indiquez l'identité exacte (ex. OpenSSH.Server~~~~0.0.1.0).",
                    path);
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
                        $"Capacité à ajouter {PlanningSupport.Quote(name)} : identité complète attendue (ex. {name}~~~~0.0.1.0, ou Language.Basic~~~fr-FR~0.0.1.0 pour une langue).",
                        path);
                    continue;
                }

                PlanningSupport.AddIssueOnce(
                    context,
                    IssueSeverity.Info,
                    ComponentIssueCodes.CapabilityIdentityCompleted,
                    $"Capacité {PlanningSupport.Quote(name)} : identité complétée d'après le catalogue ({entry.Identity}).",
                    path);
                name = entry.Identity;
            }

            if (!seen.Add(name))
            {
                continue;
            }

            actions.Add(DismCommand.Create(
                context,
                DismArgs.AddCapability(image, name, source, options.LimitAccess),
                $"Ajoute la capacité {name}",
                servicing: true));
        }

        if (actions.Count == 0)
        {
            return [];
        }

        ReportSource(
            context,
            source,
            mediaUnavailable,
            "features.capabilitySource",
            "capacités",
            missingSourceSeverity: IssueSeverity.Warning,
            missingSourceCode: ComponentIssueCodes.CapabilityWithoutSource,
            missingSourceMessage: "Capacités ajoutées sans source (« capabilitySource ») : hors ligne, DISM a besoin du contenu du support « Languages and Optional Features » ; "
                + "sans lui l'ajout échoue généralement (0x800F081F).");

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
            },
        ];
    }

    private static List<string> CheckRemovalPatterns(PlanContext context, ComponentKind kind, List<string>? patterns, string optionPath, int? build)
    {
        var result = new List<string>();
        if (patterns is not { Count: > 0 })
        {
            return result;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var usesWinget = context.Preset.PostSetup?.Software?.Any(s => s is { Enabled: true, Kind: SoftwareKind.Winget }) == true;
        for (var i = 0; i < patterns.Count; i++)
        {
            var raw = patterns[i];
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            var pattern = raw.Trim();
            if (!seen.Add(pattern))
            {
                continue;
            }

            var path = $"{optionPath}[{i}]";
            if (CatalogMatcher.IsTooBroad(pattern))
            {
                PlanningSupport.AddIssueOnce(
                    context,
                    IssueSeverity.Error,
                    ComponentIssueCodes.PatternTooBroad,
                    $"Motif {PlanningSupport.Quote(pattern)} refusé : sans aucune partie fixe, il désignerait toutes les {KindLabel(kind)} de l'image.",
                    path);
                continue;
            }

            var conflicts = CatalogMatcher.FindProtectedConflicts(kind, [pattern]);
            if (conflicts.Count > 0)
            {
                PlanningSupport.AddIssueOnce(
                    context,
                    IssueSeverity.Error,
                    ComponentIssueCodes.ProtectedComponent,
                    $"Motif {PlanningSupport.Quote(pattern)} refusé : il désigne des composants protégés à ne jamais supprimer ({PlanningSupport.FormatList(conflicts.Select(c => Describe(c.Entry)), 3)}).",
                    path);
                continue;
            }

            var hits = CatalogMatcher.FindEntries(ComponentCatalogs.EntriesFor(kind), pattern)
                .Where(e => !e.Protected && e.AppliesToBuild(build))
                .ToList();
            var wingetHits = hits.OfType<AppxCatalogEntry>().Where(e => e.RequiredByWinget).ToList();
            if (usesWinget && wingetHits.Count > 0)
            {
                PlanningSupport.AddIssueOnce(
                    context,
                    IssueSeverity.Error,
                    ComponentIssueCodes.RequiredByWinget,
                    $"Motif {PlanningSupport.Quote(pattern)} refusé : il supprime {PlanningSupport.FormatList(wingetHits.Select(Describe), 3)}, requis par les logiciels installés avec winget en post-installation.",
                    path);
                continue;
            }

            foreach (var entry in hits.Where(e => e.WarnsOnRemoval))
            {
                PlanningSupport.AddIssueOnce(
                    context,
                    IssueSeverity.Warning,
                    ComponentIssueCodes.RiskyComponent,
                    $"Le motif {PlanningSupport.Quote(pattern)} supprime {Describe(entry)} (risque {RiskLabel(entry.Risk)})"
                        + (string.IsNullOrWhiteSpace(entry.Notes) ? "." : $" : {entry.Notes}"),
                    path);
            }

            result.Add(pattern);
        }

        return result;
    }

    private static PlanStep? RemovePathsStep(PlanContext context, List<string>? paths)
    {
        if (paths is not { Count: > 0 })
        {
            return null;
        }

        var target = context.RequireTarget();
        var serviceWinRE = context.Preset.BootImage?.ServiceWinRE == true;
        var accepted = new List<ImagePathCheck>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < paths.Count; i++)
        {
            var raw = paths[i];
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            var path = $"components.removePaths[{i}]";
            var check = ImagePathGuard.Check(raw);
            if (!check.IsAllowed)
            {
                PlanningSupport.AddIssueOnce(
                    context,
                    IssueSeverity.Error,
                    check.Verdict == ImagePathVerdict.Critical ? ComponentIssueCodes.CriticalRemovePath : ComponentIssueCodes.InvalidRemovePath,
                    $"Chemin à supprimer {PlanningSupport.Quote(raw.Trim())} refusé : {check.Problem}.",
                    path);
                continue;
            }

            var relative = check.RelativePath!;
            if (serviceWinRE && TouchesWinRE(relative))
            {
                PlanningSupport.AddIssueOnce(
                    context,
                    IssueSeverity.Error,
                    ComponentIssueCodes.WinREPathRemoved,
                    $"Chemin à supprimer {PlanningSupport.Quote(raw.Trim())} refusé : Winre.wim est servi plus loin dans le plan (bootImage.serviceWinRE).",
                    path);
                continue;
            }

            if (seen.Add(relative))
            {
                accepted.Add(check);
            }
        }

        if (accepted.Count == 0)
        {
            return null;
        }

        PlanningSupport.AddIssueOnce(
            context,
            IssueSeverity.Warning,
            ComponentIssueCodes.RemovePathsDanger,
            $"Suppression de {Count(accepted.Count, "chemin")} dans l'image sans contrôle de dépendances : la vérification des fichiers système ou une mise à jour "
                + "peut les restaurer ou échouer. Testez l'image avant de la déployer.",
            "components.removePaths");

        var actions = new List<PlanAction>();
        foreach (var check in accepted)
        {
            var relative = check.RelativePath!;
            if (check.HasWildcard)
            {
                actions.Add(WildcardDeleteAction(context, relative));
            }
            else
            {
                actions.Add(new DeletePathAction(context.InImage(relative))
                {
                    TakeOwnership = true,
                    Recurse = true,
                    IgnoreMissing = true,
                    Description = $"Supprime {relative} de l'image",
                });
            }
        }

        return new PlanStep
        {
            Id = context.StepId("paths-remove"),
            Title = $"Suppression de fichiers et dossiers de l'image ({Count(accepted.Count, "chemin")})",
            Phase = PlanPhase.RemoveComponents,
            TargetLabel = target.Label,
            Actions = actions,
        };
    }

    /// <summary>Vrai si la suppression vise Winre.wim (ou un dossier qui le contient).</summary>
    private static bool TouchesWinRE(string relative)
    {
        if (!Wildcard.HasWildcards(relative))
        {
            return WinPath.IsUnder(ImagePaths.WinRE, relative);
        }

        var separator = relative.LastIndexOf('\\');
        var parent = separator < 0 ? string.Empty : relative[..separator];
        var leaf = separator < 0 ? relative : relative[(separator + 1)..];
        var rest = parent.Length == 0
            ? ImagePaths.WinRE
            : ImagePaths.WinRE.StartsWith(parent + "\\", StringComparison.OrdinalIgnoreCase) ? ImagePaths.WinRE[(parent.Length + 1)..] : null;
        if (rest is null)
        {
            return false;
        }

        var child = rest.Split('\\')[0];
        return Wildcard.IsMatch(child, leaf);
    }

    /// <summary>
    /// Suppression d'un motif (joker dans le dernier élément) résolu à l'exécution : prise de possession par le groupe
    /// Administrateurs (SID, indépendant de la langue) puis suppression, pour chaque élément du dossier parent. D'un lien
    /// (jonction, lien symbolique), seul le lien est modifié et supprimé : sa cible peut être un dossier de l'ordinateur.
    /// </summary>
    private static PowerShellAction WildcardDeleteAction(PlanContext context, string relative)
    {
        var separator = relative.LastIndexOf('\\');
        var parent = separator < 0 ? context.RequireTarget().MountDirectory : context.InImage(relative[..separator]);
        var leaf = separator < 0 ? relative : relative[(separator + 1)..];
        var regex = "^" + string.Concat(leaf.Select(c => c switch
        {
            '*' => ".*",
            '?' => ".",
            _ => Regex.Escape(c.ToString()),
        })) + "$";

        var script = PlanningSupport.Script(
        [
            "$ErrorActionPreference = 'Stop'",
            $"$parent = {PlanningSupport.PowerShellLiteral(parent)}",
            $"$pattern = {PlanningSupport.PowerShellLiteral(regex)}",
            $"$icacls = {PlanningSupport.PowerShellLiteral(context.Tools.IcaclsPath)}",
            "if (-not (Test-Path -LiteralPath $parent -PathType Container)) {",
            "    Write-Output ('Dossier absent : ' + $parent)",
            "    return",
            "}",
            "$items = @(Get-ChildItem -LiteralPath $parent -Force | Where-Object { $_.Name -match $pattern })",
            "if ($items.Count -eq 0) {",
            $"    Write-Output ({PlanningSupport.PowerShellLiteral($"Aucun élément ne correspond à {leaf} dans ")} + $parent)",
            "    return",
            "}",
            "foreach ($item in $items) {",
            "    $path = $item.FullName",
            "    # Lien (jonction, lien symbolique) : seul le lien est modifié (/L) et supprimé, jamais sa cible, qui peut être hors de l'image.",
            "    $isLink = [bool]($item.Attributes -band [System.IO.FileAttributes]::ReparsePoint)",
            "    $options = @('/L', '/C', '/Q')",
            "    if ($item.PSIsContainer -and -not $isLink) { $options += '/T' }",
            "    # Sortie d'erreur d'icacls ignorée sans erreur bloquante (Windows PowerShell 5.1 avec sortie redirigée).",
            "    $ErrorActionPreference = 'Continue'",
            "    & $icacls $path /setowner '*S-1-5-32-544' $options 2>&1 | Out-Null",
            "    & $icacls $path /grant '*S-1-5-32-544:F' $options 2>&1 | Out-Null",
            "    $ErrorActionPreference = 'Stop'",
            "    if ($item.PSIsContainer -and $isLink) {",
            "        [System.IO.Directory]::Delete($path)",
            "    }",
            "    else {",
            "        Remove-Item -LiteralPath $path -Recurse -Force",
            "    }",
            "    Write-Output ('Supprimé : ' + $path)",
            "}",
        ]);

        return new PowerShellAction(script) { Description = $"Supprime les éléments {relative} de l'image" };
    }

    private static IEnumerable<PlanStep> FeatureSteps(PlanContext context, FeatureOptions options)
    {
        if (options.EnableFeatures is not { Count: > 0 } requested)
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
                    $"Fonctionnalité à activer {PlanningSupport.Quote(name)} : les jokers ne sont pas acceptés, indiquez le nom exact (ex. NetFx3).",
                    path);
                continue;
            }

            if (!seen.Add(name))
            {
                continue;
            }

            var isNetFx3 = name.Equals("NetFx3", StringComparison.OrdinalIgnoreCase);
            var failure = FailurePolicy.Abort;
            if (isNetFx3 && source is null)
            {
                PlanningSupport.AddIssueOnce(
                    context,
                    IssueSeverity.Error,
                    ComponentIssueCodes.SourceWithoutMedia,
                    mediaUnavailable
                        ? ".NET Framework 3.5 (NetFx3) ne peut pas être activé : la source « {media}\\sources\\sxs » n'existe pas pour une source sans support. "
                          + "Indiquez « featureSource » (dossier sources\\sxs d'un support de la même build)."
                        : ".NET Framework 3.5 (NetFx3) ne peut pas être activé hors ligne sans source : indiquez « featureSource » (dossier sources\\sxs du support).",
                    path);
                continue;
            }

            if (isNetFx3 && build > NetFx3LastFeatureBuild)
            {
                PlanningSupport.AddIssueOnce(
                    context,
                    IssueSeverity.Warning,
                    ComponentIssueCodes.NetFx3NotAFeature,
                    $"Build {build} : .NET Framework 3.5 n'est plus une fonctionnalité facultative à partir de la build {NetFx3LastFeatureBuild + 1} (à confirmer) ; "
                        + "l'activation est tentée sans interrompre le plan en cas d'échec. Sur ces builds, .NET Framework 3.5 s'installe après le déploiement "
                        + "(programme d'installation autonome, à confirmer).",
                    path);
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
                    mediaUnavailable
                        ? $"Application à provisionner {PlanningSupport.Quote(item.PackagePath)} : « {{media}} » n'existe pas pour une source sans support."
                        : "Application à provisionner sans chemin de paquet (« packagePath »).",
                    path + ".packagePath");
                continue;
            }

            if (!AppxExtensions.Contains(WinPath.GetExtension(package), StringComparer.OrdinalIgnoreCase))
            {
                PlanningSupport.AddIssueOnce(
                    context,
                    IssueSeverity.Warning,
                    ComponentIssueCodes.AppxUnexpectedExtension,
                    $"Application à provisionner {PlanningSupport.Quote(package)} : extension inattendue (attendu : .appx, .appxbundle, .msix ou .msixbundle).",
                    path + ".packagePath");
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
                    $"Application à provisionner {PlanningSupport.Quote(WinPath.GetFileName(package))} : fichier(s) introuvable(s) : {PlanningSupport.FormatList(missing)}.",
                    path);
                continue;
            }

            if (dependencies.Count == 0)
            {
                PlanningSupport.AddIssueOnce(
                    context,
                    IssueSeverity.Info,
                    ComponentIssueCodes.AppxWithoutDependencies,
                    $"Application {PlanningSupport.Quote(WinPath.GetFileName(package))} provisionnée sans dépendance déclarée : si elle dépend de frameworks "
                        + "absents de l'image (VCLibs, UI.Xaml…), le provisionnement échouera.",
                    path + ".dependencyPackagePaths");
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
        string? missingSourceMessage)
    {
        if (mediaUnavailable)
        {
            PlanningSupport.AddIssueOnce(
                context,
                IssueSeverity.Warning,
                ComponentIssueCodes.SourceWithoutMedia,
                $"Source des {what} : « {{media}} » n'existe pas pour une source sans support ; /Source est omis et les charges utiles absentes de l'image ne pourront pas être installées.",
                optionPath);
            return;
        }

        if (source is null)
        {
            if (missingSourceSeverity is { } severity && missingSourceCode is not null && missingSourceMessage is not null)
            {
                PlanningSupport.AddIssueOnce(context, severity, missingSourceCode, missingSourceMessage, optionPath);
            }

            return;
        }

        if (PlanningSupport.CanVerify(context, source) && !context.Inputs.DirectoryExists(source))
        {
            PlanningSupport.AddIssueOnce(
                context,
                IssueSeverity.Warning,
                ComponentIssueCodes.SourceNotFound,
                $"Source des {what} {PlanningSupport.Quote(source)} introuvable sur l'ordinateur de construction.",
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

    private static string Describe(ComponentCatalogEntry entry) =>
        string.Equals(entry.Name, entry.PrimaryName, StringComparison.OrdinalIgnoreCase) ? entry.Name : $"{entry.Name} ({entry.PrimaryName})";

    private static string KindLabel(ComponentKind kind) => kind switch
    {
        ComponentKind.Appx => "applications provisionnées",
        ComponentKind.Capability => "capacités",
        ComponentKind.Feature => "fonctionnalités",
        _ => "paquets",
    };

    private static string RiskLabel(RiskLevel risk) => risk switch
    {
        RiskLevel.Dangerous => "dangereux",
        RiskLevel.Risky => "élevé",
        RiskLevel.Caution => "modéré",
        _ => "faible",
    };

    private static string Count(int count, string noun) => count + " " + noun + (count > 1 ? "s" : string.Empty);
}
