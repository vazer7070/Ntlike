using Ntlike.Core.Components;
using Ntlike.Core.Dism;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Imaging;
using Ntlike.Core.Languages.Planning;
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

    /// <summary>Langues et leurs composants (<see cref="LanguagePlanner"/>).</summary>
    Languages,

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

    /// <summary>Seule la pile de maintenance du paquet combiné s'applique (WinRE).</summary>
    public bool IsServicingStackOnly { get; init; }

    /// <summary>
    /// Un paquet que l'image a déjà n'est pas ajouté de nouveau. Faux après l'ajout d'une langue ou d'une fonctionnalité : ses fichiers ne sont pas
    /// à jour, et c'est ce nouvel ajout qui les actualise.
    /// </summary>
    public bool CanSkip { get; init; } = true;

    public FailurePolicy OnFailure { get; init; } = FailurePolicy.Abort;

    public UpdateTiming Timing { get; init; } = UpdateTiming.Integrate;

    public PlanPhase Phase { get; init; } = PlanPhase.Updates;
}

/// <summary>Calendrier d'intégration d'une image : opérations ordonnées et problèmes relevés.</summary>
internal sealed class UpdateSchedule
{
    public List<UpdateOperation> Operations { get; } = new();

    public List<ValidationIssue> Issues { get; } = new();

    /// <summary>Programmes copiés dans l'édition et lancés au premier démarrage.</summary>
    public List<UpdateFileInfo> Installers { get; } = new();

    /// <summary>Les capacités du preset sont ajoutées par le calendrier (avant la mise à jour cumulative).</summary>
    public bool HandlesCapabilities { get; set; }

    /// <summary>Les langues du preset sont ajoutées par le calendrier.</summary>
    public bool HandlesLanguages { get; set; }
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
    private const int RankEnablement = 65;
    private const int RankOther = 70;
    private const int RankOobe = 75;
    private const int RankDotNet = 80;

    public static UpdateSchedule Compute(PlanContext context)
    {
        var schedule = new UpdateSchedule();
        var target = context.Target;
        if (target is null || context.Preset.Updates is not { } options)
        {
            return schedule;
        }

        var files = SeparateSmallPackages(context, Resolve(context, options, schedule.Issues), schedule.Issues);
        if (target.IsBootImage)
        {
            files = ForMedia(context, files, target.AsTargetFlag, ImageLabel(target.Kind), schedule.Issues);
        }

        var candidates = ForEdition(context, target, files
            .Where(f => f.Kind is not (UpdateKind.SetupDynamicUpdate or UpdateKind.WindowsSecurity) && (f.Targets & target.AsTargetFlag) != ImageTargets.None));
        var applicable = FilterForTarget(context, target, candidates, schedule.Issues);
        var manual = !options.AutoOrder || applicable.Any(f => f.Order is not null);

        switch (target.Kind)
        {
            case ImageTargetKind.Install:
                PlanInstall(context, options, applicable, manual, schedule);
                schedule.Installers.AddRange(ForEdition(context, target, files.Where(f => f.Kind == UpdateKind.WindowsSecurity && f.Targets.HasFlag(ImageTargets.Install)))
                    .Where(f => !IsOtherArchitecture(f, PlanningSupport.KnownArchitecture(context))));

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
        var seen = new Dictionary<string, List<(ImageTargets Targets, IReadOnlyList<string> Editions)>>(StringComparer.OrdinalIgnoreCase);
        var images = PlanBuilder.ResolveEditions(context.Request);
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
                issues.Add(Issue(IssueSeverity.Error, UpdateIssueCodes.PathEmpty, "Mise à jour sans chemin.", optionPath + ".path"));
                continue;
            }

            var path = PlanningSupport.ExpandPath(context, package.Path, out _);
            if (path is null)
            {
                issues.Add(Issue(
                    IssueSeverity.Error,
                    UpdateIssueCodes.NotFound,
                    $"Mise à jour {PlanningSupport.QuotePath(package.Path.Trim())} introuvable.",
                    optionPath + ".path",
                    PlanningSupport.NoMedia));
                continue;
            }

            string[] editions = [.. (package.Editions ?? []).Where(e => !string.IsNullOrWhiteSpace(e)).Select(e => e.Trim())];
            if (EditionSelector.Unmatched(editions, images) is { Count: > 0 } unmatched)
            {
                issues.Add(Issue(
                    IssueSeverity.Warning,
                    UpdateIssueCodes.UnknownEdition,
                    $"{PlanningSupport.QuotePath(path)} : aucune édition traitée ne correspond à {PlanningSupport.FormatList(unmatched)}.",
                    optionPath + ".editions",
                    images.All(e => e.Info is null) ? "Les éditions de la source n'ont pas été lues : seul un index peut être reconnu." : null));
            }

            var entries = ResolveEntries(context, package, path, optionPath, issues);
            foreach (var entry in entries)
            {
                // Un dossier et un fichier explicite peuvent désigner le même paquet pour des images différentes.
                var uses = seen.TryGetValue(entry.Path, out var known) ? known : seen[entry.Path] = [];
                var previous = uses.Where(u => u.Editions.Count == 0 || u.Editions.SequenceEqual(editions, StringComparer.OrdinalIgnoreCase)).Aggregate(ImageTargets.None, (all, u) => all | u.Targets);
                var targets = package.Targets & ~previous;
                if (targets == ImageTargets.None || (entry.Kind == UpdateKind.SetupDynamicUpdate && uses.Count > 0))
                {
                    continue;
                }

                var file = entry with { PresetIndex = i, Order = package.Order, Targets = targets, Editions = editions };
                if (file.Kind == UpdateKind.SetupDynamicUpdate && (file.IsFolder || file.Extension != ".cab"))
                {
                    issues.Add(Issue(
                        IssueSeverity.Error,
                        UpdateIssueCodes.UnsupportedExtension,
                        $"{PlanningSupport.QuoteShort(file.FileName)} : un fichier .cab est attendu.",
                        optionPath,
                        "Une mise à jour du programme d'installation est développée dans « sources » du support."));
                    continue;
                }

                if (file is { KindSource: UpdateKindSource.Default, Kind: UpdateKind.Other, IsFolder: false })
                {
                    issues.Add(UnknownKindIssue(file));
                }

                uses.Add((targets, editions));
                result.Add(file);
            }
        }

        return result;
    }

    /// <summary>
    /// Procédure des points de contrôle : DISM n'ajoute que la cible et ses prérequis. Un .msu trop petit pour en être un,
    /// placé à côté, resterait sans effet : il devient un paquet à part, ajouté après la mise à jour cumulative.
    /// </summary>
    private static List<UpdateFileInfo> SeparateSmallPackages(PlanContext context, List<UpdateFileInfo> files, List<ValidationIssue> issues)
    {
        static bool IsSmall(UpdateFileInfo file) =>
            file is { Kind: UpdateKind.Cumulative, KindSource: UpdateKindSource.Default, Extension: ".msu", Size: < UpdateClassifier.CumulativeMinimumSize };

        if (PlanningSupport.ResolveBuild(context) is < UpdateClassifier.CheckpointFirstBuild || !files.Any(f => f.Kind == UpdateKind.Cumulative && !IsSmall(f)))
        {
            return files;
        }

        for (var i = 0; i < files.Count; i++)
        {
            if (IsSmall(files[i]))
            {
                files[i] = files[i] with { Kind = UpdateKind.Other };
                issues.Add(UnknownKindIssue(files[i]));
            }
        }

        return files;
    }

    private static ValidationIssue UnknownKindIssue(UpdateFileInfo file) => Issue(
        IssueSeverity.Warning,
        UpdateIssueCodes.UnknownKind,
        $"{PlanningSupport.QuoteShort(file.FileName)} : type inconnu, intégré après la mise à jour cumulative.",
        $"updates.packages[{file.PresetIndex}]",
        "Pour le traiter autrement, précisez « kind » : ServicingStack, SafeOS, SetupDynamicUpdate, LanguagePack…");

    private static IReadOnlyList<UpdateFileInfo> ResolveEntries(PlanContext context, UpdatePackage package, string path, string optionPath, List<ValidationIssue> issues)
    {
        var extension = WinPath.GetExtension(path).ToLowerInvariant();
        var isPackageFile = UpdateClassifier.PackageExtensions.Contains(extension) || UpdateClassifier.IsInstaller(path, package.Kind);
        if (PlanningSupport.CanVerify(context, path))
        {
            if (context.Inputs.FileExists(path))
            {
                if (!isPackageFile)
                {
                    issues.Add(Issue(
                        IssueSeverity.Error,
                        UpdateIssueCodes.UnsupportedExtension,
                        $"{PlanningSupport.QuotePath(path)} n'est ni un .msu, ni un .cab.",
                        optionPath + ".path"));
                    return [];
                }

                return [UpdateClassifier.Classify(path, package.Kind, size: context.Inputs.GetFileSize(path))];
            }

            if (context.Inputs.DirectoryExists(path))
            {
                var found = EnumeratePackages(context, path, package.Recurse);
                if (found.Count == 0)
                {
                    issues.Add(Issue(
                        IssueSeverity.Warning,
                        UpdateIssueCodes.EmptyFolder,
                        $"Aucune mise à jour dans {PlanningSupport.QuotePath(path)}.",
                        optionPath + ".path",
                        package.Recurse ? null : PlanningSupport.NotRecursive));
                    return [];
                }

                return found.Select(f => UpdateClassifier.Classify(f, package.Kind, path, context.Inputs.GetFileSize(f))).ToList();
            }

            issues.Add(Issue(
                IssueSeverity.Error,
                UpdateIssueCodes.NotFound,
                $"Mise à jour {PlanningSupport.QuotePath(path)} introuvable.",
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
                $"{PlanningSupport.QuotePath(path)} n'est ni un .msu, ni un .cab : traité comme un dossier.",
                optionPath + ".path"));
        }

        issues.Add(Issue(
            IssueSeverity.Info,
            UpdateIssueCodes.FolderAddedAsIs,
            $"Le dossier {PlanningSupport.QuotePath(path)} est passé tel quel à DISM.",
            optionPath + ".path",
            "DISM intègre dans son propre ordre les .msu et .cab de sa racine et, s'il y en a, ceux de ses sous-dossiers. "
                + "L'ordre automatique, les points de contrôle et « recurse » ne s'y appliquent pas."));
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

    /// <summary>
    /// Fichiers de l'édition en cours, sans doublon. WinRE suit l'édition d'où il vient (<see cref="WinREGroup"/>) ; boot.wim n'a qu'une
    /// version (<see cref="ForMedia"/>).
    /// </summary>
    private static List<UpdateFileInfo> ForEdition(PlanContext context, ImageTarget target, IEnumerable<UpdateFileInfo> files)
    {
        if (!target.IsBootImage)
        {
            var editions = PlanBuilder.ResolveEditions(context.Request);
            var index = target.Kind == ImageTargetKind.Install || context.EditionOrdinal == 0 || context.EditionOrdinal > editions.Count ? target.Index : editions[context.EditionOrdinal - 1].Index;
            var info = editions.FirstOrDefault(e => e.Index == index).Info ?? (index == target.Index ? target.Info : null);
            files = files.Where(f => EditionSelector.Matches(f.Editions, index, info));
        }

        return [.. files.DistinctBy(f => f.Path, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    /// boot.wim et le programme d'installation n'ont qu'une version : dans une source qui en réunit plusieurs, ce qui est réservé aux éditions
    /// d'une autre ne va pas avec eux.
    /// </summary>
    private static List<UpdateFileInfo> ForMedia(PlanContext context, List<UpdateFileInfo> files, ImageTargets concerned, string image, List<ValidationIssue>? issues)
    {
        if (UpdateGroup.OfMedia(context.Request.KnownImages, context.Request.Indexes) is not { } versions)
        {
            return files;
        }

        var (media, groups) = versions;
        bool Serves(UpdateGroup group, UpdateFileInfo file) =>
            context.Request.KnownImages.Any(i => group.Indexes.Contains(i.Index) && EditionSelector.Matches(file.Editions, i.Index, i));

        // Deux éditions dont le support ne finit pas le même jour (LTSC) ont les mêmes mises à jour.
        var same = groups.Where(g => g.Target.Architecture == media.Target.Architecture
            && UpdateAdvisor.ServicedAs(g.Target.Release) == UpdateAdvisor.ServicedAs(media.Target.Release)).ToList();
        var others = files.Where(f => f.Editions.Count > 0 && !same.Exists(g => Serves(g, f)) && groups.Any(g => Serves(g, f))).ToList();
        if (others.Where(f => (f.Targets & concerned) != ImageTargets.None).Select(f => f.FileName).ToList() is { Count: > 0 } names)
        {
            issues?.Add(Issue(
                IssueSeverity.Info,
                UpdateIssueCodes.NotApplicable,
                $"{image} : {Count(names.Count, "mise à jour d'une autre version de Windows, ignorée", "mises à jour d'une autre version de Windows, ignorées")}.",
                "updates.packages",
                $"{image} : {media.Target.Name}.\n" + string.Join('\n', names)));
        }

        return [.. files.Where(f => !others.Contains(f))];
    }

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
                        $"{PlanningSupport.QuoteShort(file.FileName)} ne s'applique à aucune image ciblée.",
                        $"updates.packages[{file.PresetIndex}].targets",
                        $"{Capitalize(UpdateClassifier.KindLabel(file.Kind))}. {Hint(file.Kind)}"));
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
                $"{image} : {Count(skipped.Count, "mise à jour non applicable, ignorée", "mises à jour non applicables, ignorées")}.",
                "updates.packages",
                string.Join("\n", skipped.Select(f => $"{f.FileName} : {UpdateClassifier.KindLabel(f.Kind)}"))));
        }

        return applicable;
    }

    /// <summary>Vrai si l'architecture du paquet et celle de l'image sont connues et différentes.</summary>
    private static bool IsOtherArchitecture(UpdateFileInfo file, ImageArchitecture architecture) =>
        architecture != ImageArchitecture.Unknown && file.Architecture != ImageArchitecture.Unknown && file.Architecture != architecture;

    private static ValidationIssue ArchitectureIssue(UpdateFileInfo file, ImageArchitecture architecture, string image) => Issue(
        IssueSeverity.Warning,
        UpdateIssueCodes.ArchitectureMismatch,
        $"{PlanningSupport.QuoteShort(file.FileName)} ({PlanningSupport.ArchitectureLabel(file.Architecture)}) ignoré pour {image} "
            + $"({PlanningSupport.ArchitectureLabel(architecture)}).",
        $"updates.packages[{file.PresetIndex}]");

    private static string Hint(UpdateKind kind) => kind switch
    {
        UpdateKind.SafeOS => "Ciblez WinRE et activez son traitement.",
        UpdateKind.WinPEComponent => "Ciblez WinRE ou boot.wim.",
        UpdateKind.Enablement or UpdateKind.DotNet or UpdateKind.LanguagePack or UpdateKind.FeatureOnDemand or UpdateKind.Oobe => "Ciblez install.wim.",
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
        var addsLanguages = LanguagePlanner.AddsPackages(context);

        // Une langue par défaut, ou le retrait de l'ancienne, attend le module qu'une mise à jour apporte.
        var changesLanguages = !addsLanguages && applicable.Any(f => f.Kind == UpdateKind.LanguagePack) && LanguagePlanner.ChangesOnly(context);
        schedule.HandlesLanguages = (addsLanguages && hasCumulative) || changesLanguages;
        var enablesNetFx3 = ComponentPlanner.EnablesNetFx3(context.Preset);
        var addsPayload = enablesNetFx3 || ComponentPlanner.EnablesFromSource(context.Preset);
        var deferDotNet = enablesNetFx3 && applicable.Any(f => f.Kind == UpdateKind.DotNet);

        if (manual)
        {
            PlanManual(context, options, applicable, schedule, deferDotNet, reapplyCumulative: addsPayload);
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
            var beforeCumulative = languagePacks.Count > 0 || featuresOnDemand.Count > 0 || schedule.HandlesCapabilities || schedule.HandlesLanguages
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
            if (schedule.HandlesLanguages)
            {
                ops.Add(LanguageOperation());
            }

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
            AddPackages(ops, "updates-enablement", "Paquet d'activation", Sorted(files, UpdateKind.Enablement));
            AddFolders(ops, folders, UpdateKind.Enablement);
            AddPackages(ops, "updates-other", "Autres paquets", Sorted(files, UpdateKind.Other));
            AddFolders(ops, folders, UpdateKind.Other);
            AddPackages(ops, "updates-oobe", "Mise à jour du premier démarrage (OOBE)", Sorted(files, UpdateKind.Oobe));
            if (cumulative is not null && addsPayload)
            {
                ops.Add(cumulative.TargetPass(ReapplyName, cumulative.Describe() + ReapplyTitle, UpdateTiming.AfterFeatures));
                schedule.Issues.Add(ReapplyIssue(cumulative.Target));
            }

            var timing = deferDotNet ? UpdateTiming.AfterFeatures : UpdateTiming.Integrate;
            AddPackages(ops, "updates-dotnet", "Mises à jour .NET Framework", Sorted(files, UpdateKind.DotNet), timing);
            AddFolders(ops, folders, UpdateKind.DotNet, timing);
        }

        if (!hasCumulative && !applicable.Any(f => f.IsFolder && f.Kind is UpdateKind.Cumulative or UpdateKind.Checkpoint or UpdateKind.Other)
            && WhatNeedsCumulative(context, applicable) is { Count: > 0 } added
            && MissingCumulative(context, PlanningSupport.FormatList(added, 3)) is { } missing)
        {
            schedule.Issues.Add(missing);
        }

        if (schedule.HandlesCapabilities)
        {
            schedule.Issues.Add(Issue(
                IssueSeverity.Info,
                UpdateIssueCodes.CapabilitiesBeforeCumulative,
                "Les capacités sont ajoutées avant la mise à jour cumulative, qui les actualise.",
                "features.addCapabilities"));
        }

        if (deferDotNet)
        {
            schedule.Issues.Add(Issue(
                IssueSeverity.Info,
                UpdateIssueCodes.DotNetDeferred,
                "Les mises à jour .NET sont intégrées après l'activation de .NET Framework 3.5.",
                "updates.packages"));
        }

        if (options.StartComponentCleanup)
        {
            var addsLater = CatalogMatcher.NormalizePatterns(context.Preset.Features?.EnableFeatures).Count > 0
                || ComponentUpdates.Features(context.Preset).Count > 0
                || (capabilitiesRequested && !schedule.HandlesCapabilities)
                || (addsLanguages && !schedule.HandlesLanguages)
                || deferDotNet;
            ops.Add(CleanupOperation(options, addsLater ? UpdateTiming.Integrate : UpdateTiming.Final));
            if (addsLater)
            {
                schedule.Issues.Add(Issue(
                    IssueSeverity.Info,
                    UpdateIssueCodes.EarlyCleanup,
                    "Le magasin de composants est nettoyé avant l'ajout des fonctionnalités et capacités.",
                    "updates.startComponentCleanup",
                    "Leurs opérations en attente feraient échouer le nettoyage (0x800F0806)."));
            }

        }

        if (options.ResetBaseAtFirstStart || options is { StartComponentCleanup: true, ResetBase: true })
        {
            schedule.Issues.Add(Issue(
                IssueSeverity.Warning,
                UpdateIssueCodes.ResetBase,
                "Les mises à jour intégrées ne pourront plus être désinstallées.",
                options.ResetBaseAtFirstStart ? "updates.resetBaseAtFirstStart" : "updates.resetBase"));
        }
    }

    /// <summary>Ce que le preset ajoute et que seule la mise à jour cumulative met au niveau de l'image.</summary>
    internal static IReadOnlyList<string> WhatNeedsCumulative(Preset preset) =>
    [
        .. ComponentPlanner.EnablesNetFx3(preset) ? [".NET Framework 3.5"] : (string[])[],
        .. preset.Languages is { Add.Count: > 0 } || (preset.Updates?.Packages ?? []).Any(p => p is { Enabled: true, Kind: UpdateKind.LanguagePack or UpdateKind.FeatureOnDemand }) ? ["les langues"] : (string[])[],
        .. ComponentPlanner.RequestedCapabilities(preset).Count > 0 ? ["les capacités"] : (string[])[],
    ];

    private static List<string> WhatNeedsCumulative(PlanContext context, List<UpdateFileInfo> applicable) =>
    [
        .. WhatNeedsCumulative(context.Preset)
            .Concat(applicable.Any(f => f.Kind is UpdateKind.LanguagePack or UpdateKind.FeatureOnDemand) ? ["les langues"] : [])
            .Distinct(StringComparer.Ordinal),
    ];

    /// <summary>L'image est déjà à jour, mais pas ce qui lui est ajouté.</summary>
    internal static ValidationIssue? MissingCumulative(PlanContext context, string what) =>
        context.Target?.Info is { Build: { } build, ServicePackBuild: > 1 and var revision }
            ? Issue(
                IssueSeverity.Info,
                UpdateIssueCodes.CumulativeNeeded,
                $"Image à jour ({build}.{revision}) : ajoutez de nouveau sa mise à jour cumulative après {what}.",
                "updates.packages",
                "Ce qui est ajouté vient du support d'origine et reste sans correctif jusqu'à la prochaine mise à jour du poste.")
            : null;

    /// <summary>Mise à jour cumulative à ajouter de nouveau après d'autres paquets ; null si le preset n'en a pas pour cette image.</summary>
    internal static UpdateOperation? Reapplication(PlanContext context, string what)
    {
        var operations = Compute(context).Operations;
        var last = operations.FindLast(o => o.Kind == UpdateOperationKind.Cumulative)
            ?? operations.FindLast(o => o.Kind == UpdateOperationKind.Packages && o.Files.Any(f => f.Kind == UpdateKind.Cumulative));
        if (last is null)
        {
            return null;
        }

        var target = last.Target ?? last.Files.Where(f => f.Kind == UpdateKind.Cumulative).OrderByDescending(f => f.KbNumber ?? -1).First();
        return new UpdateOperation
        {
            Kind = last.Kind,
            Name = "updates-cu-again",
            Title = $"Mise à jour cumulative {target.Display} : nouvelle application après {what}",
            Files = last.CheckpointProcedure ? [] : [target],
            CheckpointProcedure = last.CheckpointProcedure,
            Target = last.Target,
            StagingDirectory = last.StagingDirectory,
            StagedFiles = last.StagedFiles,
            CanSkip = false,
        };
    }

    // ----- WinRE -----

    private static void PlanWinRE(PlanContext context, UpdateOptions options, List<UpdateFileInfo> all, List<UpdateFileInfo> applicable, bool manual, UpdateSchedule schedule)
    {
        var ops = schedule.Operations;
        if (context.Request.Installed is not null)
        {
            // WinRE de l'ordinateur : sa partition est petite, et Windows Update n'y met lui aussi que la mise à jour Safe OS.
            applicable = [.. applicable.Where(f => f.Kind != UpdateKind.Cumulative)];
        }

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
                $"WinRE ne reçoit que la pile de maintenance de {PlanningSupport.QuoteShort(target.Display)}.",
                "updates.packages",
                "Sa partie cumulative ne s'applique pas à WinRE : l'échec 0x8007007E est toléré. La mise à jour dynamique Safe OS actualise WinRE."
                    + (ignored.Count > 0 ? $"\nIgnorées : {PlanningSupport.FormatList(ignored.Select(f => f.FileName))}." : string.Empty)
                    + (isolated is null ? string.Empty : $"\nLe paquet est ajouté depuis {PlanningSupport.Quote(isolated)}, où il est seul : DISM chercherait à côté de lui des points de contrôle.")));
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
            AddLanguages(context, schedule);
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
        IsServicingStackOnly = true,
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
        return WinPath.Combine(CopiesDirectory(context), StagingName(target) + (alone ? string.Empty : "-WinRE"));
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

            AddLanguages(context, schedule);
            AddPackages(ops, "updates-winpe", "Composants et langues Windows PE", UpdateClassifier.OrderWinPEComponents(files.Where(f => f.Kind == UpdateKind.WinPEComponent)));
            AddFolders(ops, folders, UpdateKind.WinPEComponent);
            if (cumulative is not null)
            {
                // Sans composant ajouté entre les deux passes, une image que la première a mise à jour n'a pas besoin de la seconde.
                ops.Add(cumulative.TargetPass("updates-cu", cumulative.Describe() + " : seconde passe", canSkip: !schedule.HandlesLanguages && !applicable.Any(f => f.Kind == UpdateKind.WinPEComponent)));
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

    private static UpdateOperation LanguageOperation() => new() { Kind = UpdateOperationKind.Languages, Name = "languages-add", Title = "Langues" };

    /// <summary>Langues de WinRE ou de boot.wim : après la pile de maintenance, avant les autres composants et la dernière mise à jour.</summary>
    private static void AddLanguages(PlanContext context, UpdateSchedule schedule)
    {
        schedule.HandlesLanguages = LanguagePlanner.AddsPackages(context);
        if (schedule.HandlesLanguages)
        {
            schedule.Operations.Add(LanguageOperation());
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

        // WinRE : la mise à jour cumulative n'y pose que sa pile de maintenance, et c'est Safe OS qui met les langues à jour.
        var languagesBefore = target.Kind == ImageTargetKind.WinRE ? UpdateKind.SafeOS : UpdateKind.Cumulative;
        var languagePack = target.Kind == ImageTargetKind.Install && LanguagePlanner.ChangesOnly(context) ? sequence.FindLastIndex(f => f.Kind == UpdateKind.LanguagePack) : -1;
        schedule.HandlesLanguages = languagePack >= 0 || LanguagePlanner.AddsPackages(context) && sequence.Exists(f => f.Kind == languagesBefore || (languagesBefore == UpdateKind.Cumulative && IsCumulative(f.Kind)));
        var languagesPending = schedule.HandlesLanguages && languagePack < 0;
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

        for (var i = 0; i < sequence.Count; i++)
        {
            var file = sequence[i];
            if (languagePack >= 0 && i == languagePack + 1)
            {
                Flush();
                ops.Add(LanguageOperation());
            }

            if (languagesPending && (file.Kind == languagesBefore || (languagesBefore == UpdateKind.Cumulative && IsCumulative(file.Kind))))
            {
                Flush();
                ops.Add(LanguageOperation());
                languagesPending = false;
            }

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
        if (languagePack >= 0 && languagePack == sequence.Count - 1)
        {
            ops.Add(LanguageOperation());
        }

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
                CanSkip = false,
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
        UpdateKind.Enablement => RankEnablement,
        UpdateKind.Oobe => RankOobe,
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
        public UpdateOperation TargetPass(string name, string title, UpdateTiming timing = UpdateTiming.Integrate, bool canSkip = false) => new()
        {
            CanSkip = canSkip,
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
                    $"{ascending.Count} mises à jour cumulatives : en principe, seule la plus récente est nécessaire.",
                    "updates.packages",
                    $"La build {build}, antérieure à Windows 11 24H2, n'a pas de points de contrôle : elles sont ajoutées par ordre croissant de KB."));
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

        var staging = WinPath.Combine(CopiesDirectory(context), StagingName(target));
        issues.Add(Issue(
            IssueSeverity.Info,
            UpdateIssueCodes.CheckpointStaging,
            $"{PlanningSupport.QuoteShort(target.Display)} est copiée dans un dossier à part.",
            "updates.packages",
            $"{PlanningSupport.Quote(staging)} ne doit contenir qu'elle"
                + (ascending.Count > 1 ? $" et {Count(ascending.Count - 1, "point de contrôle", "points de contrôle")}" : string.Empty)
                + " (procédure Windows 11 24H2)."));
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
                $"Plusieurs mises à jour cumulatives : {PlanningSupport.QuoteShort(target.FileName)} est la cible.",
                "updates.packages",
                $"Parmi {PlanningSupport.FormatList(pool.Select(f => f.FileName))}, elle a le numéro KB le plus élevé ou est déclarée en dernier. "
                    + "Indiquez « kind » = Checkpoint pour les points de contrôle."));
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

    /// <summary>Dossier des copies que le plan isole, un sous-dossier par mise à jour cumulative.</summary>
    internal static string CopiesDirectory(PlanContext context) => WinPath.Combine(context.Layout.TempDirectory, "Updates");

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
        foreach (var file in ForMedia(context, [.. files.Where(f => f.Kind == UpdateKind.SetupDynamicUpdate)], (ImageTargets)~0, "Programme d'installation", issues))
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
                "Mise à jour du programme d'installation ignorée : la source n'a pas de support.",
                "updates.packages",
                PlanningSupport.FormatList(setupUpdates.Select(f => f.FileName))));
            return;
        }

        if (context.Preset.BootImage is not { Enabled: true, ProcessSetup: true })
        {
            schedule.Issues.Add(Issue(
                IssueSeverity.Warning,
                UpdateIssueCodes.SetupUpdateWithoutBootImage,
                "L'installation depuis le support peut échouer si boot.wim n'est pas traité lui aussi.",
                context.Preset.BootImage is { Enabled: true } ? "bootImage.processSetup" : "bootImage.enabled",
                "La mise à jour peut remplacer setup.exe et setuphost.exe dans « sources » : ils doivent rester les mêmes que dans boot.wim. "
                    + "Traitez le programme d'installation (page « Images de démarrage ») et ajoutez de préférence la mise à jour cumulative à boot.wim."));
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
        $"{PlanningSupport.QuoteShort(cumulative.Display)} est appliquée une seconde fois, après .NET Framework 3.5.",
        "features.enableFeatures",
        "Elle met à niveau ses composants, qui viennent du support d'origine.");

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

    private static ValidationIssue Issue(IssueSeverity severity, string code, string message, string? path, string? detail = null) =>
        new(severity, code, message) { Path = path, Detail = detail };
}
