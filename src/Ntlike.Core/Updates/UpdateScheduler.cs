using Ntlike.Core.Components;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Updates;

/// <summary>Nature d'une opération du calendrier d'intégration.</summary>
internal enum UpdateOperationKind
{
    /// <summary>Un <c>/Add-Package</c> par fichier, dans l'ordre.</summary>
    Packages,

    /// <summary>Mise à jour cumulative : procédure des points de contrôle (copie éventuelle puis paquet cible) ou ajouts un à un.</summary>
    Cumulative,

    /// <summary>Dossier non parcouru, ajouté tel quel.</summary>
    Folder,

    /// <summary>Capacités ajoutées avant la mise à jour cumulative (<see cref="ComponentPlanner"/>).</summary>
    Capabilities,

    /// <summary><c>/Cleanup-Image /StartComponentCleanup</c>.</summary>
    Cleanup,

    /// <summary>Développement du Setup DU dans <c>sources</c> du support.</summary>
    SetupDynamicUpdate,

    /// <summary>Copie de setup.exe et setuphost.exe de boot.wim #2 dans <c>sources</c> du support.</summary>
    SetupFiles,
}

/// <summary>Moment où une opération est rendue en étapes.</summary>
internal enum UpdateTiming
{
    /// <summary>Par <see cref="UpdatePlanner.IntegrateUpdates"/>.</summary>
    Integrate,

    /// <summary>Par <see cref="ComponentPlanner.EnableFeatures"/>, après l'activation des fonctionnalités (mises à jour .NET).</summary>
    AfterFeatures,

    /// <summary>Par <see cref="UpdatePlanner.Cleanup"/>, en fin d'édition.</summary>
    Final,
}

/// <summary>Opération planifiée (une étape du plan).</summary>
internal sealed class UpdateOperation
{
    public required UpdateOperationKind Kind { get; init; }

    /// <summary>Nom court de l'identifiant d'étape.</summary>
    public required string Name { get; init; }

    public required string Title { get; init; }

    /// <summary>Fichiers ajoutés un à un, dans l'ordre (ou le dossier pour <see cref="UpdateOperationKind.Folder"/>).</summary>
    public IReadOnlyList<UpdateFileInfo> Files { get; init; } = [];

    /// <summary>Procédure des points de contrôle : seul <see cref="Target"/> est passé à DISM.</summary>
    public bool CheckpointProcedure { get; init; }

    /// <summary>Mise à jour cumulative cible (procédure des points de contrôle).</summary>
    public UpdateFileInfo? Target { get; init; }

    /// <summary>Dossier dédié où copier <see cref="StagedFiles"/> avant l'ajout, ou null pour un ajout sur place.</summary>
    public string? StagingDirectory { get; init; }

    public IReadOnlyList<UpdateFileInfo> StagedFiles { get; init; } = [];

    /// <summary>Tolère 0x8007007E ou 126 (partie cumulative d'un paquet combiné non applicable à WinRE/WinPE).</summary>
    public bool Tolerant { get; init; }

    public FailurePolicy OnFailure { get; init; } = FailurePolicy.Abort;

    public UpdateTiming Timing { get; init; } = UpdateTiming.Integrate;

    public PlanPhase Phase { get; init; } = PlanPhase.Updates;
}

/// <summary>Calendrier d'intégration d'une image : opérations ordonnées et problèmes relevés.</summary>
internal sealed class UpdateSchedule
{
    public List<UpdateOperation> Operations { get; } = new();

    public List<ValidationIssue> Issues { get; } = new();

    /// <summary>Les capacités du preset sont ajoutées par le calendrier (avant la mise à jour cumulative).</summary>
    public bool HandlesCapabilities { get; set; }
}

/// <summary>
/// Calcul pur du calendrier d'intégration pour <see cref="PlanContext.Target"/> : lecture du preset, de la cible et des
/// entrées, sans effet de bord (les problèmes sont collectés, les identifiants d'étape ne sont pas consommés). Le même
/// calcul sert à <see cref="UpdatePlanner.IntegrateUpdates"/>, à l'étape reportée des mises à jour .NET et au nettoyage.
/// </summary>
internal static class UpdateScheduler
{
    private const int RankServicingStack = 10;
    private const int RankLanguagePack = 30;
    private const int RankFeatureOnDemand = 40;
    private const int RankCheckpoint = 45;
    private const int RankCumulative = 50;
    private const int RankWinPE = 55;
    private const int RankSafeOS = 60;
    private const int RankOther = 70;
    private const int RankDotNet = 80;

    public static UpdateSchedule Compute(PlanContext context)
    {
        var schedule = new UpdateSchedule();
        var target = context.Target;
        if (target is null || context.Preset.Updates is not { } options)
        {
            return schedule;
        }

        var files = Resolve(context, options, schedule.Issues);
        var candidates = files
            .Where(f => f.Kind != UpdateKind.SetupDynamicUpdate && (f.Targets & target.AsTargetFlag) != ImageTargets.None)
            .ToList();
        var applicable = FilterForTarget(context, target, candidates, schedule.Issues);
        var manual = !options.AutoOrder || applicable.Any(f => f.Order is not null);

        switch (target.Kind)
        {
            case ImageTargetKind.Install:
                PlanInstall(context, options, applicable, manual, schedule);

                // La mise à jour du support n'est faite qu'une fois, avec la première édition traitée.
                if (context.IsFirstEdition)
                {
                    PlanSetupDynamicUpdate(context, files, schedule);
                }

                break;
            case ImageTargetKind.WinRE:
                PlanWinRE(context, options, files, applicable, manual, schedule);
                break;
            case ImageTargetKind.BootWinPE or ImageTargetKind.BootSetup or ImageTargetKind.Kit:
                PlanBoot(context, options, files, applicable, manual, schedule);
                break;
        }

        return schedule;
    }

    // ----- Résolution des paquets -----

    private static List<UpdateFileInfo> Resolve(PlanContext context, UpdateOptions options, List<ValidationIssue> issues)
    {
        var result = new List<UpdateFileInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var packages = options.Packages ?? [];
        for (var i = 0; i < packages.Count; i++)
        {
            var package = packages[i];
            if (package is null || !package.Enabled)
            {
                continue;
            }

            var optionPath = $"updates.packages[{i}]";
            if (string.IsNullOrWhiteSpace(package.Path))
            {
                issues.Add(Issue(IssueSeverity.Error, UpdateIssueCodes.PathEmpty, "Paquet de mise à jour sans chemin (« path »).", optionPath + ".path"));
                continue;
            }

            var path = PlanningSupport.ExpandPath(context, package.Path, out _);
            if (path is null)
            {
                issues.Add(Issue(
                    IssueSeverity.Error,
                    UpdateIssueCodes.NotFound,
                    $"Paquet de mise à jour {PlanningSupport.Quote(package.Path.Trim())} : « {{media}} » n'existe pas pour une source sans support.",
                    optionPath + ".path"));
                continue;
            }

            var entries = ResolveEntries(context, package, path, optionPath, issues);
            foreach (var entry in entries)
            {
                if (!seen.Add(entry.Path))
                {
                    continue;
                }

                var file = entry with { PresetIndex = i, Order = package.Order, Targets = package.Targets };
                if (file.Kind == UpdateKind.SetupDynamicUpdate && (file.IsFolder || file.Extension != ".cab"))
                {
                    issues.Add(Issue(
                        IssueSeverity.Error,
                        UpdateIssueCodes.UnsupportedExtension,
                        $"Mise à jour dynamique du programme d'installation {PlanningSupport.Quote(file.FileName)} : un fichier .cab est attendu (il est développé par expand.exe dans « sources » du support).",
                        optionPath));
                    continue;
                }

                if (file is { KindSource: UpdateKindSource.Default, Kind: UpdateKind.Other, IsFolder: false })
                {
                    issues.Add(Issue(
                        IssueSeverity.Warning,
                        UpdateIssueCodes.UnknownKind,
                        $"Type du paquet {PlanningSupport.Quote(file.FileName)} non reconnu : il est intégré après la mise à jour cumulative. "
                            + "Précisez « kind » (ServicingStack, SafeOS, SetupDynamicUpdate, LanguagePack…) s'il doit être traité autrement.",
                        optionPath));
                }

                result.Add(file);
            }
        }

        return result;
    }

    private static IReadOnlyList<UpdateFileInfo> ResolveEntries(PlanContext context, UpdatePackage package, string path, string optionPath, List<ValidationIssue> issues)
    {
        var extension = WinPath.GetExtension(path).ToLowerInvariant();
        var isPackageFile = UpdateClassifier.PackageExtensions.Contains(extension);
        if (PlanningSupport.CanVerify(context, path))
        {
            if (context.Inputs.FileExists(path))
            {
                if (!isPackageFile)
                {
                    issues.Add(Issue(
                        IssueSeverity.Error,
                        UpdateIssueCodes.UnsupportedExtension,
                        $"Paquet de mise à jour {PlanningSupport.Quote(path)} : extension « {extension} » non prise en charge (.msu ou .cab attendu).",
                        optionPath + ".path"));
                    return [];
                }

                return [UpdateClassifier.Classify(path, package.Kind)];
            }

            if (context.Inputs.DirectoryExists(path))
            {
                var found = EnumeratePackages(context, path, package.Recurse);
                if (found.Count == 0)
                {
                    issues.Add(Issue(
                        IssueSeverity.Warning,
                        UpdateIssueCodes.EmptyFolder,
                        $"Dossier de mises à jour {PlanningSupport.Quote(path)} : aucun fichier .msu ou .cab"
                            + (package.Recurse ? "." : " (sous-dossiers non parcourus : « recurse » est désactivé)."),
                        optionPath + ".path"));
                    return [];
                }

                return found.Select(f => UpdateClassifier.Classify(f, package.Kind, path)).ToList();
            }

            issues.Add(Issue(
                IssueSeverity.Error,
                UpdateIssueCodes.NotFound,
                $"Paquet de mise à jour {PlanningSupport.Quote(path)} introuvable sur l'ordinateur de construction.",
                optionPath + ".path"));
            return [];
        }

        if (isPackageFile)
        {
            return [UpdateClassifier.Classify(path, package.Kind)];
        }

        if (extension.Length > 0)
        {
            issues.Add(Issue(
                IssueSeverity.Warning,
                UpdateIssueCodes.UnsupportedExtension,
                $"Paquet de mise à jour {PlanningSupport.Quote(path)} : extension « {extension} » inattendue (.msu ou .cab attendu) ; le chemin est traité comme un dossier.",
                optionPath + ".path"));
        }

        issues.Add(Issue(
            IssueSeverity.Info,
            UpdateIssueCodes.FolderAddedAsIs,
            $"Dossier de mises à jour {PlanningSupport.Quote(path)} non parcouru à la planification : il est passé tel quel à DISM, qui intègre dans son propre ordre "
                + "les .msu et .cab de sa racine et, seulement s'il en contient, ceux de ses sous-dossiers ; l'ordre automatique, la procédure des points de contrôle "
                + "et l'option « recurse » ne s'appliquent pas à son contenu.",
            optionPath + ".path"));
        return [UpdateClassifier.ClassifyFolder(path, package.Kind)];
    }

    /// <summary>Fichiers .msu et .cab d'un dossier (triés, catalogues WSUSSCAN.cab exclus).</summary>
    private static List<string> EnumeratePackages(PlanContext context, string directory, bool recurse) =>
        context.Inputs.EnumerateFiles(directory, "*.msu", recurse)
            .Concat(context.Inputs.EnumerateFiles(directory, "*.cab", recurse))
            .Where(f => UpdateClassifier.PackageExtensions.Contains(WinPath.GetExtension(f).ToLowerInvariant()))
            .Where(f => !UpdateClassifier.IgnoredFileNames.Contains(WinPath.GetFileName(f).ToLowerInvariant()))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();

    // ----- Applicabilité -----

    private static List<UpdateFileInfo> FilterForTarget(PlanContext context, ImageTarget target, List<UpdateFileInfo> candidates, List<ValidationIssue> issues)
    {
        var applicable = new List<UpdateFileInfo>();
        var skipped = new List<UpdateFileInfo>();
        var architecture = PlanningSupport.KnownArchitecture(context);
        var image = ImageLabel(target.Kind);
        foreach (var file in candidates)
        {
            if (!UpdateClassifier.AppliesTo(file.Kind, target.Kind))
            {
                skipped.Add(file);
                if ((file.Targets & UpdateClassifier.ApplicableTargets(file.Kind)) == ImageTargets.None)
                {
                    issues.Add(Issue(
                        IssueSeverity.Warning,
                        UpdateIssueCodes.NotApplicable,
                        $"{Capitalize(UpdateClassifier.KindLabel(file.Kind))} {PlanningSupport.Quote(file.FileName)} : ne s'applique à aucune des images ciblées, "
                            + $"il ne sera jamais intégré. {Hint(file.Kind)}",
                        $"updates.packages[{file.PresetIndex}].targets"));
                }

                continue;
            }

            if (IsOtherArchitecture(file, architecture))
            {
                issues.Add(ArchitectureIssue(file, architecture, image));
                continue;
            }

            applicable.Add(file);
        }

        if (skipped.Count > 0)
        {
            issues.Add(Issue(
                IssueSeverity.Info,
                UpdateIssueCodes.NotApplicable,
                $"{image} : {Count(skipped.Count, "paquet non applicable", "paquets non applicables")} ignoré{(skipped.Count > 1 ? "s" : string.Empty)} "
                    + $"({PlanningSupport.FormatList(skipped.Select(f => $"{f.FileName} : {UpdateClassifier.KindLabel(f.Kind)}"))}).",
                "updates.packages"));
        }

        return applicable;
    }

    /// <summary>Vrai si l'architecture du paquet et celle de l'image sont connues et différentes.</summary>
    private static bool IsOtherArchitecture(UpdateFileInfo file, ImageArchitecture architecture) =>
        architecture != ImageArchitecture.Unknown && file.Architecture != ImageArchitecture.Unknown && file.Architecture != architecture;

    private static ValidationIssue ArchitectureIssue(UpdateFileInfo file, ImageArchitecture architecture, string image) => Issue(
        IssueSeverity.Warning,
        UpdateIssueCodes.ArchitectureMismatch,
        $"Paquet {PlanningSupport.Quote(file.FileName)} ({PlanningSupport.ArchitectureLabel(file.Architecture)}) ignoré pour {image} "
            + $"({PlanningSupport.ArchitectureLabel(architecture)}) : architecture différente.",
        $"updates.packages[{file.PresetIndex}]");

    private static string Hint(UpdateKind kind) => kind switch
    {
        UpdateKind.SafeOS => "Ciblez WinRE (et activez « bootImage.serviceWinRE »).",
        UpdateKind.WinPEComponent => "Ciblez WinRE ou boot.wim.",
        UpdateKind.DotNet or UpdateKind.LanguagePack or UpdateKind.FeatureOnDemand => "Ciblez install.wim.",
        UpdateKind.Checkpoint => "Ciblez install.wim ou boot.wim.",
        _ => string.Empty,
    };

    // ----- install.wim -----

    private static void PlanInstall(PlanContext context, UpdateOptions options, List<UpdateFileInfo> applicable, bool manual, UpdateSchedule schedule)
    {
        var ops = schedule.Operations;
        var capabilitiesRequested = ComponentPlanner.RequestedCapabilities(context.Preset).Count > 0;
        var hasCumulative = applicable.Any(f => IsCumulative(f.Kind));
        schedule.HandlesCapabilities = capabilitiesRequested && hasCumulative;
        var enablesNetFx3 = ComponentPlanner.EnablesNetFx3(context.Preset);
        var deferDotNet = enablesNetFx3 && applicable.Any(f => f.Kind == UpdateKind.DotNet);

        if (manual)
        {
            PlanManual(context, options, applicable, schedule, deferDotNet, reapplyCumulative: enablesNetFx3);
        }
        else
        {
            var files = applicable.Where(f => !f.IsFolder).ToList();
            var folders = applicable.Where(f => f.IsFolder).ToList();
            var build = PlanningSupport.ResolveBuild(context);

            AddPackages(ops, "updates-ssu", "Pile de maintenance", Sorted(files, UpdateKind.ServicingStack));
            AddFolders(ops, folders, UpdateKind.ServicingStack);

            var cumulative = PlanCumulative(context, files.Where(f => IsCumulative(f.Kind)).ToList(), build, schedule.Issues);
            var languagePacks = Sorted(files, UpdateKind.LanguagePack);
            var featuresOnDemand = Sorted(files, UpdateKind.FeatureOnDemand);
            var beforeCumulative = languagePacks.Count > 0 || featuresOnDemand.Count > 0 || schedule.HandlesCapabilities
                || folders.Any(f => f.Kind is UpdateKind.LanguagePack or UpdateKind.FeatureOnDemand);
            if (cumulative is not null && beforeCumulative)
            {
                ops.Add(cumulative.FullPass(
                    "updates-cu-ssu",
                    $"{cumulative.Describe()} : première passe (pile de maintenance avant les modules linguistiques et fonctionnalités à la demande)"));
            }

            AddPackages(ops, "updates-lp", "Modules linguistiques", languagePacks);
            AddFolders(ops, folders, UpdateKind.LanguagePack);
            AddPackages(ops, "updates-fod", "Fonctionnalités à la demande (.cab)", featuresOnDemand);
            AddFolders(ops, folders, UpdateKind.FeatureOnDemand);
            if (schedule.HandlesCapabilities)
            {
                ops.Add(new UpdateOperation { Kind = UpdateOperationKind.Capabilities, Name = "capabilities-add", Title = "Capacités" });
            }

            if (cumulative is not null)
            {
                ops.Add(beforeCumulative
                    ? cumulative.TargetPass("updates-cu", cumulative.Describe() + " : seconde passe")
                    : cumulative.FullPass("updates-cu", cumulative.Describe()));
            }

            AddFolders(ops, folders, UpdateKind.Checkpoint);
            AddFolders(ops, folders, UpdateKind.Cumulative);
            AddPackages(ops, "updates-other", "Autres paquets", Sorted(files, UpdateKind.Other));
            AddFolders(ops, folders, UpdateKind.Other);
            if (cumulative is not null && enablesNetFx3)
            {
                ops.Add(cumulative.TargetPass(ReapplyName, cumulative.Describe() + ReapplyTitle, UpdateTiming.AfterFeatures));
                schedule.Issues.Add(ReapplyIssue(cumulative.Target));
            }

            var timing = deferDotNet ? UpdateTiming.AfterFeatures : UpdateTiming.Integrate;
            AddPackages(ops, "updates-dotnet", "Mises à jour .NET Framework", Sorted(files, UpdateKind.DotNet), timing);
            AddFolders(ops, folders, UpdateKind.DotNet, timing);
        }

        if (schedule.HandlesCapabilities)
        {
            schedule.Issues.Add(Issue(
                IssueSeverity.Info,
                UpdateIssueCodes.CapabilitiesBeforeCumulative,
                "Les capacités (« features.addCapabilities ») sont ajoutées avant la mise à jour cumulative, comme les fonctionnalités à la demande : "
                    + "la mise à jour cumulative les actualise ensuite.",
                "features.addCapabilities"));
        }

        if (deferDotNet)
        {
            schedule.Issues.Add(Issue(
                IssueSeverity.Info,
                UpdateIssueCodes.DotNetDeferred,
                "Les mises à jour .NET Framework sont intégrées après l'activation de .NET Framework 3.5 (NetFx3), qu'elles doivent aussi mettre à jour.",
                "updates.packages"));
        }

        if (options.StartComponentCleanup)
        {
            var addsLater = CatalogMatcher.NormalizePatterns(context.Preset.Features?.EnableFeatures).Count > 0
                || (capabilitiesRequested && !schedule.HandlesCapabilities)
                || deferDotNet;
            ops.Add(CleanupOperation(options, addsLater ? UpdateTiming.Integrate : UpdateTiming.Final));
            if (addsLater)
            {
                schedule.Issues.Add(Issue(
                    IssueSeverity.Info,
                    UpdateIssueCodes.EarlyCleanup,
                    "Le nettoyage du magasin de composants est effectué après les mises à jour et avant l'activation des fonctionnalités et capacités : "
                        + "leurs opérations en attente le feraient échouer (0x800F0806).",
                    "updates.startComponentCleanup"));
            }

            if (options.ResetBase)
            {
                schedule.Issues.Add(Issue(
                    IssueSeverity.Warning,
                    UpdateIssueCodes.ResetBase,
                    "/ResetBase : les mises à jour intégrées ne pourront plus être désinstallées de l'image ni des postes installés avec elle.",
                    "updates.resetBase"));
            }
        }
    }

    // ----- WinRE -----

    private static void PlanWinRE(PlanContext context, UpdateOptions options, List<UpdateFileInfo> all, List<UpdateFileInfo> applicable, bool manual, UpdateSchedule schedule)
    {
        var ops = schedule.Operations;
        var cumulatives = applicable.Where(f => f.Kind == UpdateKind.Cumulative && !f.IsFolder).ToList();
        var target = SelectTarget(cumulatives, schedule.Issues);
        var ignored = cumulatives.Where(f => !ReferenceEquals(f, target)).ToList();
        var kept = applicable.Where(f => !ignored.Contains(f)).ToList();
        var isolated = target is null ? null : WinREIsolationDirectory(context, target, all);
        if (target is not null)
        {
            schedule.Issues.Add(Issue(
                IssueSeverity.Info,
                UpdateIssueCodes.WinRECumulative,
                $"WinRE : la mise à jour cumulative {target.Display} n'est ajoutée que pour sa pile de maintenance ; l'échec 0x8007007E de sa partie cumulative, "
                    + "non applicable à WinRE, est toléré" + (ignored.Count > 0 ? $" et les autres mises à jour cumulatives ({PlanningSupport.FormatList(ignored.Select(f => f.FileName))}) sont ignorées" : string.Empty)
                    + (isolated is null ? string.Empty : $". Le paquet est ajouté depuis {PlanningSupport.Quote(isolated)}, où il est seul : DISM y chercherait des points de contrôle, qui ne s'appliquent pas à WinRE")
                    + ". La mise à jour dynamique Safe OS actualise WinRE.",
                "updates.packages"));
        }

        if (manual)
        {
            PlanManual(context, options, kept, schedule, deferDotNet: false, reapplyCumulative: false, winREIsolation: isolated);
        }
        else
        {
            var files = kept.Where(f => !f.IsFolder).ToList();
            var folders = kept.Where(f => f.IsFolder).ToList();
            AddPackages(ops, "updates-ssu", "Pile de maintenance", Sorted(files, UpdateKind.ServicingStack));
            AddFolders(ops, folders, UpdateKind.ServicingStack);
            if (target is not null)
            {
                ops.Add(WinRECumulative(target, isolated, "updates-cu-ssu", $"Pile de maintenance de la mise à jour cumulative {target.Display}"));
            }

            AddFolders(ops, folders, UpdateKind.Cumulative);
            AddPackages(ops, "updates-winpe", "Composants et langues Windows PE", UpdateClassifier.OrderWinPEComponents(files.Where(f => f.Kind == UpdateKind.WinPEComponent)));
            AddFolders(ops, folders, UpdateKind.WinPEComponent);
            AddPackages(ops, "updates-safeos", "Mise à jour dynamique Safe OS", Sorted(files, UpdateKind.SafeOS));
            AddFolders(ops, folders, UpdateKind.SafeOS);
            AddPackages(ops, "updates-other", "Autres paquets", Sorted(files, UpdateKind.Other));
            AddFolders(ops, folders, UpdateKind.Other);
        }

        AddImageCleanup(options, schedule);
    }

    /// <summary>
    /// WinRE : ajout du seul paquet cible, sur place ou depuis le dossier où il est isolé, en tolérant l'échec de sa partie
    /// cumulative.
    /// </summary>
    private static UpdateOperation WinRECumulative(UpdateFileInfo target, string? isolationDirectory, string name, string title) => new()
    {
        Kind = UpdateOperationKind.Cumulative,
        Name = name,
        Title = title,
        Files = isolationDirectory is null ? [target] : [],
        CheckpointProcedure = isolationDirectory is not null,
        Target = target,
        StagingDirectory = isolationDirectory,
        StagedFiles = isolationDirectory is null ? [] : [target],
        Tolerant = true,
        OnFailure = FailurePolicy.Continue,
    };

    /// <summary>
    /// Dossier où isoler le paquet cible pour WinRE, ou null s'il peut être ajouté sur place. À partir de Windows 11 24H2,
    /// DISM cherche les points de contrôle dans le dossier du paquet, or ils ne s'appliquent pas à WinRE : le paquet n'est
    /// ajouté sur place que si son dossier, vérifié, ne contient que lui (ou si l'image est antérieure).
    /// </summary>
    private static string? WinREIsolationDirectory(PlanContext context, UpdateFileInfo target, List<UpdateFileInfo> all)
    {
        if (target.Extension != ".msu" || PlanningSupport.ResolveBuild(context) is { } build && build < UpdateClassifier.CheckpointFirstBuild)
        {
            return null;
        }

        var folder = WinPath.GetDirectoryName(target.Path);
        if (folder is not null && PlanningSupport.CanVerify(context, folder) && HoldsOnly(context, folder, [target]))
        {
            return null;
        }

        // Sans autre mise à jour cumulative dans le preset, le dossier préparé pour install.wim ne contient aussi que ce
        // paquet : le même nom évite de copier une seconde fois un fichier de plusieurs gigaoctets.
        var alone = !all.Any(f => !f.IsFolder && IsCumulative(f.Kind) && !WinPath.EqualsPath(f.Path, target.Path));
        return WinPath.Combine(context.Layout.TempDirectory, "Updates", StagingName(target) + (alone ? string.Empty : "-WinRE"));
    }

    // ----- boot.wim -----

    private static void PlanBoot(PlanContext context, UpdateOptions options, List<UpdateFileInfo> all, List<UpdateFileInfo> applicable, bool manual, UpdateSchedule schedule)
    {
        var ops = schedule.Operations;
        if (manual)
        {
            PlanManual(context, options, applicable, schedule, deferDotNet: false, reapplyCumulative: false);
        }
        else
        {
            var files = applicable.Where(f => !f.IsFolder).ToList();
            var folders = applicable.Where(f => f.IsFolder).ToList();
            AddPackages(ops, "updates-ssu", "Pile de maintenance", Sorted(files, UpdateKind.ServicingStack));
            AddFolders(ops, folders, UpdateKind.ServicingStack);
            var cumulative = PlanCumulative(context, files.Where(f => IsCumulative(f.Kind)).ToList(), PlanningSupport.ResolveBuild(context), schedule.Issues);
            if (cumulative is not null)
            {
                // Procédure de l'exemple Microsoft pour WinPE : le paquet combiné est ajouté une première fois pour sa pile de
                // maintenance (échec 0x8007007E toléré), puis à nouveau après les composants et langues.
                ops.Add(cumulative.FullPass("updates-cu-ssu", cumulative.Describe() + " : première passe (pile de maintenance)", tolerant: true));
            }

            AddPackages(ops, "updates-winpe", "Composants et langues Windows PE", UpdateClassifier.OrderWinPEComponents(files.Where(f => f.Kind == UpdateKind.WinPEComponent)));
            AddFolders(ops, folders, UpdateKind.WinPEComponent);
            if (cumulative is not null)
            {
                ops.Add(cumulative.TargetPass("updates-cu", cumulative.Describe() + " : seconde passe"));
            }

            AddFolders(ops, folders, UpdateKind.Checkpoint);
            AddFolders(ops, folders, UpdateKind.Cumulative);
            AddPackages(ops, "updates-other", "Autres paquets", Sorted(files, UpdateKind.Other));
            AddFolders(ops, folders, UpdateKind.Other);
        }

        AddImageCleanup(options, schedule);

        // setup.exe et setuphost.exe du support doivent rester ceux de boot.wim #2, sinon l'installation peut se bloquer : ils y
        // sont repris quand boot.wim a reçu une mise à jour cumulative, ou quand la mise à jour dynamique du programme
        // d'installation, développée plus tôt dans le support, a pu les remplacer.
        if (context.RequireTarget().Kind == ImageTargetKind.BootSetup
            && context.MediaRoot is not null
            && (applicable.Any(f => IsCumulative(f.Kind)) || SetupUpdates(context, all).Count > 0))
        {
            ops.Add(new UpdateOperation
            {
                Kind = UpdateOperationKind.SetupFiles,
                Name = "setup-files",
                Title = "Programme d'installation du support : setup.exe et setuphost.exe de boot.wim",
                Phase = PlanPhase.Media,
            });
        }
    }

    /// <summary>Nettoyage de WinRE ou de boot.wim, en fin d'intégration, si quelque chose y a été intégré.</summary>
    private static void AddImageCleanup(UpdateOptions options, UpdateSchedule schedule)
    {
        if (options.StartComponentCleanup && schedule.Operations.Count > 0)
        {
            schedule.Operations.Add(CleanupOperation(options, UpdateTiming.Integrate));
        }
    }

    // ----- Ordre manuel -----

    /// <summary>
    /// Ordre manuel (<c>order</c> renseigné ou <c>autoOrder</c> désactivé) : chaque fichier est ajouté individuellement,
    /// sans procédure des points de contrôle (repli documenté : le point de contrôle d'abord). Les fichiers consécutifs de
    /// même type forment une étape. Avec <paramref name="reapplyCumulative"/>, la mise à jour cumulative la plus récente est
    /// ajoutée de nouveau après l'activation des fonctionnalités. <paramref name="winREIsolation"/> : dossier où isoler la
    /// mise à jour cumulative ajoutée à WinRE.
    /// </summary>
    private static void PlanManual(
        PlanContext context,
        UpdateOptions options,
        List<UpdateFileInfo> applicable,
        UpdateSchedule schedule,
        bool deferDotNet,
        bool reapplyCumulative,
        string? winREIsolation = null)
    {
        var target = context.RequireTarget();
        IEnumerable<UpdateFileInfo> ordered = options.AutoOrder
            ? applicable
                .OrderBy(f => f.Order ?? int.MaxValue)
                .ThenBy(f => AutoRank(f.Kind))
                .ThenBy(f => f.KbNumber ?? int.MaxValue)
                .ThenBy(f => f.PresetIndex)
                .ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
            : applicable
                .OrderBy(f => f.Order ?? int.MaxValue)
                .ThenBy(f => f.PresetIndex)
                .ThenBy(f => f.KbNumber ?? int.MaxValue)
                .ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase);
        var sequence = ordered.ToList();
        var deferred = deferDotNet ? sequence.Where(f => f.Kind == UpdateKind.DotNet).ToList() : [];
        sequence.RemoveAll(deferred.Contains);

        var ops = schedule.Operations;
        var capabilitiesPending = schedule.HandlesCapabilities;
        var run = new List<UpdateFileInfo>();
        void Flush()
        {
            if (run.Count == 0)
            {
                return;
            }

            var kind = run[0].Kind;
            var title = $"{Capitalize(UpdateClassifier.KindLabel(kind))} ({Count(run.Count, "paquet", "paquets")}, ordre manuel)";

            // WinRE : une seule mise à jour cumulative est conservée, pour sa pile de maintenance.
            ops.Add(target.Kind == ImageTargetKind.WinRE && kind == UpdateKind.Cumulative
                ? WinRECumulative(run[0], winREIsolation, "updates-manual", title)
                : new UpdateOperation
                {
                    Kind = UpdateOperationKind.Packages,
                    Name = "updates-manual",
                    Title = title,
                    Files = run.ToList(),
                });
            run.Clear();
        }

        foreach (var file in sequence)
        {
            if (capabilitiesPending && IsCumulative(file.Kind))
            {
                Flush();
                ops.Add(new UpdateOperation { Kind = UpdateOperationKind.Capabilities, Name = "capabilities-add", Title = "Capacités" });
                capabilitiesPending = false;
            }

            if (file.IsFolder)
            {
                Flush();
                ops.Add(FolderOperation(file, UpdateTiming.Integrate));
                continue;
            }

            if (run.Count > 0 && run[0].Kind != file.Kind)
            {
                Flush();
            }

            run.Add(file);
        }

        Flush();
        var cumulatives = sequence.Where(f => !f.IsFolder && f.Kind == UpdateKind.Cumulative).ToList();
        if (reapplyCumulative && (cumulatives.Count > 0 ? cumulatives : sequence.Where(f => !f.IsFolder && f.Kind == UpdateKind.Checkpoint).ToList()) is { Count: > 0 } pool)
        {
            var latest = pool
                .OrderByDescending(f => f.KbNumber ?? -1)
                .ThenByDescending(f => f.PresetIndex)
                .ThenByDescending(f => f.Path, StringComparer.OrdinalIgnoreCase)
                .First();
            ops.Add(new UpdateOperation
            {
                Kind = UpdateOperationKind.Packages,
                Name = ReapplyName,
                Title = $"Mise à jour cumulative {latest.Display}{ReapplyTitle}",
                Files = [latest],
                Timing = UpdateTiming.AfterFeatures,
            });
            schedule.Issues.Add(ReapplyIssue(latest));
        }

        if (deferred.Count > 0)
        {
            AddPackages(ops, "updates-dotnet", "Mises à jour .NET Framework", deferred.Where(f => !f.IsFolder).ToList(), UpdateTiming.AfterFeatures);
            foreach (var folder in deferred.Where(f => f.IsFolder))
            {
                ops.Add(FolderOperation(folder, UpdateTiming.AfterFeatures));
            }
        }
    }

    private static int AutoRank(UpdateKind kind) => kind switch
    {
        UpdateKind.ServicingStack => RankServicingStack,
        UpdateKind.LanguagePack => RankLanguagePack,
        UpdateKind.FeatureOnDemand => RankFeatureOnDemand,
        UpdateKind.Checkpoint => RankCheckpoint,
        UpdateKind.Cumulative => RankCumulative,
        UpdateKind.WinPEComponent => RankWinPE,
        UpdateKind.SafeOS => RankSafeOS,
        UpdateKind.DotNet => RankDotNet,
        _ => RankOther,
    };

    // ----- Mise à jour cumulative et points de contrôle -----

    /// <summary>Plan d'une mise à jour cumulative : cible, fichiers par ordre croissant, procédure et dossier dédié éventuel.</summary>
    private sealed record CumulativePlan(UpdateFileInfo Target, IReadOnlyList<UpdateFileInfo> Ascending, bool Procedure, string? StagingDirectory)
    {
        public string Describe()
        {
            var checkpoints = Ascending.Count - 1;
            var label = $"Mise à jour cumulative {Target.Display}";
            if (checkpoints <= 0)
            {
                return label;
            }

            return Procedure
                ? label + $" avec {Count(checkpoints, "point de contrôle", "points de contrôle")}"
                : label + $" et {Count(checkpoints, "mise à jour antérieure", "mises à jour antérieures")}";
        }

        /// <summary>Tous les fichiers : paquet cible seul avec la procédure (DISM ajoute les points de contrôle), sinon un à un.</summary>
        public UpdateOperation FullPass(string name, string title, bool tolerant = false) => new()
        {
            Kind = UpdateOperationKind.Cumulative,
            Name = name,
            Title = title,
            Files = Procedure ? [] : Ascending,
            CheckpointProcedure = Procedure,
            Target = Target,
            StagingDirectory = StagingDirectory,
            StagedFiles = StagingDirectory is null ? [] : Ascending,
            Tolerant = tolerant,
            OnFailure = tolerant ? FailurePolicy.Continue : FailurePolicy.Abort,
        };

        /// <summary>Seconde passe : le paquet cible seul (les fichiers antérieurs ont été ajoutés par la première passe).</summary>
        public UpdateOperation TargetPass(string name, string title, UpdateTiming timing = UpdateTiming.Integrate) => new()
        {
            Kind = UpdateOperationKind.Cumulative,
            Name = name,
            Title = title,
            Files = Procedure ? [] : [Target],
            CheckpointProcedure = Procedure,
            Target = Target,
            StagingDirectory = StagingDirectory,
            StagedFiles = StagingDirectory is null ? [] : Ascending,
            Timing = timing,
        };
    }

    private static CumulativePlan? PlanCumulative(PlanContext context, List<UpdateFileInfo> group, int? build, List<ValidationIssue> issues)
    {
        var pool = group.Where(f => f.Kind == UpdateKind.Cumulative).ToList();
        var target = SelectTarget(pool.Count > 0 ? pool : group, issues);
        if (target is null)
        {
            return null;
        }

        var ascending = group
            .Where(f => !ReferenceEquals(f, target))
            .OrderBy(f => f.KbNumber ?? 0)
            .ThenBy(f => f.PresetIndex)
            .ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
            .Append(target)
            .ToList();

        var checkpointsApply = build is null || build >= UpdateClassifier.CheckpointFirstBuild;
        if (target.Extension != ".msu" || !checkpointsApply)
        {
            if (ascending.Count > 1 && !checkpointsApply)
            {
                issues.Add(Issue(
                    IssueSeverity.Warning,
                    UpdateIssueCodes.MultipleCumulative,
                    $"{Count(ascending.Count, "mise à jour cumulative", "mises à jour cumulatives")} pour la build {build}, antérieure à Windows 11 24H2 (sans points de contrôle) : "
                        + "elles sont ajoutées une à une par ordre croissant de KB ; seule la plus récente est en principe nécessaire.",
                    "updates.packages"));
            }

            return new CumulativePlan(target, ascending, Procedure: false, StagingDirectory: null);
        }

        var folder = WinPath.GetDirectoryName(target.Path);
        var inPlace = folder is not null
            && group.All(f => WinPath.EqualsPath(WinPath.GetDirectoryName(f.Path), folder))
            && PlanningSupport.CanVerify(context, folder)
            && HoldsOnly(context, folder, group);
        var stagingRequired = ascending.Count > 1 || build is not null;
        if (inPlace || !stagingRequired)
        {
            return new CumulativePlan(target, ascending, Procedure: true, StagingDirectory: null);
        }

        var staging = WinPath.Combine(context.Layout.TempDirectory, "Updates", StagingName(target));
        issues.Add(Issue(
            IssueSeverity.Info,
            UpdateIssueCodes.CheckpointStaging,
            $"{target.Display}" + (ascending.Count > 1 ? $" et {Count(ascending.Count - 1, "point de contrôle", "points de contrôle")}" : string.Empty)
                + $" sont copiés dans {PlanningSupport.Quote(staging)} : le dossier du paquet cible ne doit contenir que lui et ses points de contrôle (procédure Windows 11 24H2).",
            "updates.packages"));
        return new CumulativePlan(target, ascending, Procedure: true, StagingDirectory: staging);
    }

    /// <summary>Mise à jour cumulative cible : numéro KB le plus élevé, puis la dernière déclarée.</summary>
    private static UpdateFileInfo? SelectTarget(List<UpdateFileInfo> pool, List<ValidationIssue> issues)
    {
        if (pool.Count == 0)
        {
            return null;
        }

        var target = pool
            .OrderByDescending(f => f.KbNumber ?? -1)
            .ThenByDescending(f => f.PresetIndex)
            .ThenByDescending(f => f.Path, StringComparer.OrdinalIgnoreCase)
            .First();
        if (pool.Count > 1 && (target.KbNumber is null || pool.Count(f => f.KbNumber == target.KbNumber) > 1))
        {
            issues.Add(Issue(
                IssueSeverity.Warning,
                UpdateIssueCodes.AmbiguousTarget,
                $"Mise à jour cumulative cible ambiguë ({PlanningSupport.FormatList(pool.Select(f => f.FileName))}) : {PlanningSupport.Quote(target.FileName)} est retenue "
                    + "(numéro KB le plus élevé, puis dernière déclarée). Indiquez « kind » = Checkpoint pour les points de contrôle.",
                "updates.packages"));
        }

        return target;
    }

    /// <summary>Vrai si le dossier (sous-dossiers compris) ne contient aucun autre .msu ou .cab que ceux du groupe.</summary>
    private static bool HoldsOnly(PlanContext context, string folder, List<UpdateFileInfo> group)
    {
        var present = EnumeratePackages(context, folder, recurse: true);
        return present.Count == group.Count
            && present.All(p => group.Any(f => WinPath.EqualsPath(f.Path, p)));
    }

    private static string StagingName(UpdateFileInfo target)
    {
        var name = target.KbNumber is { } kb
            ? "CU-KB" + kb.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : "CU-" + new string(WinPath.GetFileNameWithoutExtension(target.FileName).Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_').Take(40).ToArray());
        return target.Architecture switch
        {
            ImageArchitecture.Amd64 => name + "-x64",
            ImageArchitecture.X86 => name + "-x86",
            ImageArchitecture.Arm64 => name + "-arm64",
            _ => name,
        };
    }

    // ----- Setup DU -----

    /// <summary>
    /// Mises à jour dynamiques du programme d'installation à développer dans le support ; celles d'une autre architecture
    /// sont écartées (elles en remplaceraient les fichiers) et signalées dans <paramref name="issues"/>. Une image qui réunit
    /// plusieurs architectures ne dit pas celle du programme d'installation : rien n'est alors écarté.
    /// </summary>
    private static List<UpdateFileInfo> SetupUpdates(PlanContext context, List<UpdateFileInfo> files, List<ValidationIssue>? issues = null)
    {
        var several = context.Request.KnownImages.Select(i => i.Architecture).Where(a => a != ImageArchitecture.Unknown).Distinct().Count() > 1;
        var architecture = several ? ImageArchitecture.Unknown : PlanningSupport.KnownArchitecture(context);
        var kept = new List<UpdateFileInfo>();
        foreach (var file in files.Where(f => f.Kind == UpdateKind.SetupDynamicUpdate))
        {
            if (IsOtherArchitecture(file, architecture))
            {
                issues?.Add(ArchitectureIssue(file, architecture, "le support"));
                continue;
            }

            kept.Add(file);
        }

        return kept;
    }

    private static void PlanSetupDynamicUpdate(PlanContext context, List<UpdateFileInfo> files, UpdateSchedule schedule)
    {
        var setupUpdates = SetupUpdates(context, files, schedule.Issues);
        if (setupUpdates.Count == 0)
        {
            return;
        }

        if (context.MediaRoot is null)
        {
            schedule.Issues.Add(Issue(
                IssueSeverity.Warning,
                UpdateIssueCodes.SetupUpdateWithoutMedia,
                $"Mise à jour dynamique du programme d'installation ignorée ({PlanningSupport.FormatList(setupUpdates.Select(f => f.FileName))}) : la source n'a pas de support (dossier « sources »).",
                "updates.packages"));
            return;
        }

        if (context.Preset.BootImage is not { Enabled: true, ProcessSetup: true })
        {
            schedule.Issues.Add(Issue(
                IssueSeverity.Warning,
                UpdateIssueCodes.SetupUpdateWithoutBootImage,
                "La mise à jour dynamique du programme d'installation peut remplacer setup.exe et setuphost.exe dans « sources » du support, alors que boot.wim (index 2) n'est pas traité : "
                    + "si ces fichiers ne sont plus les mêmes que dans boot.wim, l'installation lancée depuis le support peut échouer. "
                    + "Activez « bootImage.enabled » et « bootImage.processSetup » (ils sont alors repris de boot.wim) et ajoutez de préférence la mise à jour cumulative à boot.wim.",
                context.Preset.BootImage is { Enabled: true } ? "bootImage.processSetup" : "bootImage.enabled"));
        }

        schedule.Operations.Add(new UpdateOperation
        {
            Kind = UpdateOperationKind.SetupDynamicUpdate,
            Name = "setup-du",
            Title = "Mise à jour dynamique du programme d'installation (support)",
            Files = setupUpdates.OrderBy(f => f.KbNumber ?? 0).ThenBy(f => f.PresetIndex).ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList(),
            Phase = PlanPhase.Media,
        });
    }

    // ----- Aides -----

    private const string ReapplyName = "updates-cu-netfx3";

    private const string ReapplyTitle = " : nouvelle application après l'activation de .NET Framework 3.5";

    /// <summary>
    /// La charge utile de NetFx3 provient du support d'origine : la mise à jour cumulative est appliquée de nouveau pour
    /// mettre ses composants à niveau (l'exemple Microsoft de mise à jour dynamique le signale comme possiblement
    /// nécessaire, et W10UI le fait systématiquement).
    /// </summary>
    private static ValidationIssue ReapplyIssue(UpdateFileInfo cumulative) => Issue(
        IssueSeverity.Info,
        UpdateIssueCodes.CumulativeReapplied,
        $"La mise à jour cumulative {cumulative.Display} est appliquée une seconde fois après l'activation de .NET Framework 3.5 (NetFx3) : "
            + "la charge utile de NetFx3 provient du support d'origine et ses composants sont ainsi mis à niveau.",
        "features.enableFeatures");

    private static bool IsCumulative(UpdateKind kind) => kind is UpdateKind.Cumulative or UpdateKind.Checkpoint;

    private static List<UpdateFileInfo> Sorted(List<UpdateFileInfo> files, UpdateKind kind) =>
        files.Where(f => f.Kind == kind)
            .OrderBy(f => f.KbNumber ?? 0)
            .ThenBy(f => f.PresetIndex)
            .ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static void AddPackages(List<UpdateOperation> ops, string name, string title, IReadOnlyList<UpdateFileInfo> files, UpdateTiming timing = UpdateTiming.Integrate)
    {
        if (files.Count == 0)
        {
            return;
        }

        ops.Add(new UpdateOperation
        {
            Kind = UpdateOperationKind.Packages,
            Name = name,
            Title = files.Count == 1 ? $"{title} : {files[0].Display}" : $"{title} ({Count(files.Count, "paquet", "paquets")})",
            Files = files,
            Timing = timing,
        });
    }

    private static void AddFolders(List<UpdateOperation> ops, List<UpdateFileInfo> folders, UpdateKind kind, UpdateTiming timing = UpdateTiming.Integrate)
    {
        foreach (var folder in folders.Where(f => f.Kind == kind))
        {
            ops.Add(FolderOperation(folder, timing));
        }
    }

    private static UpdateOperation FolderOperation(UpdateFileInfo folder, UpdateTiming timing) => new()
    {
        Kind = UpdateOperationKind.Folder,
        Name = "updates-folder",
        Title = $"Paquets du dossier {folder.Path}",
        Files = [folder],
        Timing = timing,
    };

    private static UpdateOperation CleanupOperation(UpdateOptions options, UpdateTiming timing) => new()
    {
        Kind = UpdateOperationKind.Cleanup,
        Name = "updates-cleanup",
        Title = "Nettoyage du magasin de composants" + (options.ResetBase ? " (/ResetBase)" : string.Empty),
        Timing = timing,
        Phase = timing == UpdateTiming.Final ? PlanPhase.Cleanup : PlanPhase.Updates,
    };

    private static string ImageLabel(ImageTargetKind kind) => kind switch
    {
        ImageTargetKind.Install => "install.wim",
        ImageTargetKind.WinRE => "WinRE",
        ImageTargetKind.BootWinPE => "boot.wim #1 (WinPE)",
        ImageTargetKind.BootSetup => "boot.wim #2 (installation)",
        _ => "WinPE du kit de déploiement",
    };

    private static string Count(int count, string singular, string plural) => $"{count} {(count > 1 ? plural : singular)}";

    private static string Capitalize(string value) => value.Length == 0 ? value : char.ToUpperInvariant(value[0]) + value[1..];

    private static ValidationIssue Issue(IssueSeverity severity, string code, string message, string? path) =>
        new(severity, code, message) { Path = path };
}
