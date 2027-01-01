using Ntlike.Core.Additions;
using Ntlike.Core.Commands;
using Ntlike.Core.Components;
using Ntlike.Core.Components.Protections;
using Ntlike.Core.Components.System;
using Ntlike.Core.Deployment;
using Ntlike.Core.Dism;
using Ntlike.Core.Domain;
using Ntlike.Core.Drivers;
using Ntlike.Core.Execution;
using Ntlike.Core.Files;
using Ntlike.Core.Imaging;
using Ntlike.Core.Installed;
using Ntlike.Core.Languages.Planning;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Media;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Reports;
using Ntlike.Core.SecureBoot;
using Ntlike.Core.Security;
using Ntlike.Core.Unattend;
using Ntlike.Core.Updates;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Planning;

/// <summary>
/// Orchestrateur : transforme un preset et une demande de construction en <see cref="BuildPlan"/> ordonné.
/// L'ordre reproduit celui d'un outil de type NTLite : suppression par DISM → mises à jour → fonctionnalités → pilotes →
/// retrait des fichiers, tâches et services, que la maintenance remettrait → registre → paramètres → fichiers → ajouts → domaine → déploiement → post-installation → unattend → nettoyage →
/// démontage, puis finalisation de install.wim, boot.wim, support (autounattend), ISO et artefacts de déploiement. Les
/// commandes libres du preset s'intercalent aux moments de <see cref="BuildStage"/>.
/// </summary>
public sealed class PlanBuilder
{
    private readonly IToolLocator _tools;
    private readonly IPlanInputs _inputs;

    /// <param name="tools">Outils externes (ADK…).</param>
    /// <param name="inputs">Lecture des fichiers d'entrée du preset ; null = aucune (traitements reportés à l'exécution).</param>
    public PlanBuilder(IToolLocator? tools = null, IPlanInputs? inputs = null)
    {
        _tools = tools ?? DefaultToolLocator.Instance;
        _inputs = inputs ?? NoPlanInputs.Instance;
    }

    public BuildPlan Build(Preset preset, BuildRequest request, ISecretResolver? secrets = null, PresetValidationContext? validationContext = null)
    {
        ArgumentNullException.ThrowIfNull(preset);
        ArgumentNullException.ThrowIfNull(request);

        if (preset.System == PresetSystem.Linux)
        {
            return LinuxPlanBuilder.Build(preset, request, secrets ?? SecretResolver.Basic, _tools, _inputs);
        }

        if (request.Installed is not null)
        {
            return InstalledPlanBuilder.Build(preset, request, secrets ?? SecretResolver.Basic, _tools, _inputs, validationContext);
        }

        var issues = PresetValidator.Validate(preset, validationContext);
        var removals = EffectiveRemovals.Of(preset);
        preset = removals.Preset;

        var languageIssues = new List<ValidationIssue>();
        var chosen = request.Indexes;
        (preset, request, var editionLanguages) = LanguageEditions.Expand(preset, request, languageIssues);
        var layout = new WorkspaceLayout(request.WorkspaceRoot);
        var context = new PlanContext(preset, request, layout, secrets ?? SecretResolver.Basic, _tools, _inputs) { EditionLanguages = editionLanguages };
        context.Issues.AddRange(languageIssues);
        var plan = new BuildPlan
        {
            Title = $"NTLike — {preset.Name}",
            PresetName = preset.Name,
            PresetFile = request.PresetFile,
            Layout = layout,
            CreatedAt = context.Timestamp,
            Identity = context.Identity,
            GivenSecrets = SecretMasker.GivenIn(preset),
        };

        plan.Issues.AddRange(issues);

        void Add(IEnumerable<PlanStep> steps) => plan.Steps.AddRange(steps);

        SecureBootPreparation.Warn(context);

        // 1. Source et image d'installation.
        Add(BuildCommandPlanner.At(context, BuildStage.BeforeBuild));
        Add(MediaPlanner.PrepareSource(context));
        Add(ImagePlanner.PrepareInstallImage(context));
        Add(LanguageEditions.Duplicate(context));
        Add(BuildCommandPlanner.At(context, BuildStage.SourceReady));

        // 2. Éditions d'install.wim.
        var editionsStart = plan.Steps.Count;
        foreach (var edition in ResolveEditions(request))
        {
            var target = new ImageTarget
            {
                Kind = ImageTargetKind.Install,
                ImageFile = context.InstallImagePath,
                Index = edition.Index,
                Name = edition.Info?.Name,
                Info = edition.Info,
                Architecture = edition.Info?.Architecture is { } arch && arch != ImageArchitecture.Unknown ? arch : ImageArchitecture.Amd64,
                Build = edition.Info?.Build,
                MountDirectory = request.ExistingMountDirectory ?? layout.MountDirectoryFor(ImageTargetKind.Install),
                AlreadyMounted = request.ExistingMountDirectory is not null,
            };

            context.BeginEdition(target);
            Add(ImagePlanner.Mount(context));
            var mounted = plan.Steps.Count;
            Add(ImageSnapshotPlanner.Before(context));
            Add(ImagePlanner.SetEdition(context));
            target = context.Target!;
            Add(VerifyProtectionsAction.ReadSource(context));
            Add(BuildCommandPlanner.At(context, BuildStage.ImageMounted));
            Add(RegistryPlanner.UnhidePackages(context));
            Add(ComponentPlanner.RemoveComponents(context));
            Add(LanguagePlanner.BeforeUpdates(context));

            // Un paquet ajouté peut ramener ce qui vient d'être retiré.
            var added = plan.Steps.Count;
            Add(UpdatePlanner.IntegrateUpdates(context));
            if (plan.Steps.Count > added)
            {
                Add(ComponentPlanner.RemoveReturnedFeatures(context));
            }

            Add(LanguagePlanner.Remaining(context));
            Add(ComponentPlanner.EnableFeatures(context));
            Add(UpdatePlanner.ReapplyCumulative(context));
            if (plan.Steps.Count > added)
            {
                Add(ComponentPlanner.RemoveReturned(context));
            }

            Add(DriverPlanner.AddDrivers(context));
            Add(SystemContentPlanner.Remove(context));
            Add(DriverPlanner.RemoveInboxDrivers(context));
            Add(ComponentPlanner.ProvisionApps(context));
            Add(LanguagePlanner.Apps(context));
            Add(SystemContentPlanner.CleanApps(context));
            Add(ServicedImages.Close(context, plan.Steps, mounted));

            // Après l'image gardée : une autre liste de matériel ne la refait pas, et une image reprise est vérifiée aussi.
            Add(DriverPlanner.VerifyHardware(context));
            Add(ComponentUpdates.Apply(context));

            // Winre.wim : traité une seule fois, puis recopié dans les éditions suivantes de même version.
            if (preset.BootImage.ServiceWinRE)
            {
                PlanWinRE(context, target, Add);
            }

            Add(RegistryPlanner.ApplyRegistry(context));
            Add(LanguagePlanner.Finish(context));
            Add(ImagePlanner.ApplySettings(context));
            Add(UnattendPlanner.RemoveExisting(context));
            Add(FilesPlanner.CopyFiles(context));
            Add(AdditionsPlanner.Apply(context));
            Add(DomainPlanner.ApplyOffline(context));
            Add(DeploymentPlanner.ApplyToImage(context));
            FirstStartUpdates.Contribute(context);
            SecureBootPreparation.Contribute(context);
            Add(PostSetupPlanner.Apply(context));
            Add(UnattendPlanner.EmbedInImage(context));
            Add(BuildCommandPlanner.At(context, BuildStage.BeforeUnmount));
            Add(UpdatePlanner.Cleanup(context));
            Add(UpdatePlanner.Verify(context));
            Add(SystemContentPlanner.Finish(context));
            Add(BuildIdentityPlanner.Apply(context));
            Add(ImageSnapshotPlanner.After(context));
            Add(VerifyProtectionsAction.Verify(context, removals.Kept));
            Add(ImagePlanner.Unmount(context));
            Add(ResumePointPlanner.Release(context));
            context.EndEdition();
        }

        plan.Steps.InsertRange(editionsStart, ServicedImages.Restore(context));

        // 3. Finalisation d'install.wim (renommage, éditions, reconstruction, découpage).
        Add(ImagePlanner.FinalizeInstallImage(context));

        // 4. boot.wim (nécessite un support complet).
        if (preset.BootImage.Enabled && context.MediaRoot is not null)
        {
            var bootWim = WinPath.Combine(context.MediaRoot, "sources", "boot.wim");
            var architecture = GuessArchitecture(request);
            foreach (var (kind, index, enabled) in new[]
            {
                (ImageTargetKind.BootWinPE, 1, preset.BootImage.ProcessWinPE),
                (ImageTargetKind.BootSetup, 2, preset.BootImage.ProcessSetup),
            })
            {
                if (!enabled)
                {
                    continue;
                }

                context.BeginEdition(new ImageTarget
                {
                    Kind = kind,
                    ImageFile = bootWim,
                    Index = index,
                    Name = kind == ImageTargetKind.BootWinPE ? "Windows PE" : "Programme d'installation",
                    Architecture = architecture,
                    MountDirectory = layout.MountDirectoryFor(kind),
                });
                Add(ImagePlanner.Mount(context));
                Add(DriverPlanner.AddDrivers(context));
                Add(UpdatePlanner.IntegrateUpdates(context));
                Add(LanguagePlanner.Remaining(context));
                Add(LanguagePlanner.Setup(context));
                Add(DriverPlanner.RemoveInboxDrivers(context));
                Add(DriverPlanner.VerifyHardware(context));
                Add(RegistryPlanner.ApplyBootImageRegistry(context));
                Add(DeploymentPlanner.ApplyToBootImage(context));
                Add(FilesPlanner.CopyFiles(context));
                Add(BuildCommandPlanner.At(context, kind == ImageTargetKind.BootWinPE ? BuildStage.WinPEMounted : BuildStage.SetupMounted));
                Add(ImagePlanner.Unmount(context));
                context.EndEdition();
            }

            Add(ImagePlanner.FinalizeBootImage(context));
        }

        Add(UpdatePlanner.ReleaseCopies(context));

        // 5. Support, ISO et artefacts de déploiement.
        Add(UnattendPlanner.WriteMediaAnswerFile(context));
        Add(MediaContentPlanner.Apply(context));
        Add(BuildCommandPlanner.At(context, BuildStage.MediaReady));
        Add(MediaPlanner.CreateIso(context));
        Add(VirtualDiskPlanner.Create(context));
        plan.PublicationIndex = plan.Steps.Count;
        Add(DeploymentPlanner.CreateArtifacts(context));
        plan.AfterBuildIndex = plan.Steps.Count;
        Add(BuildCommandPlanner.At(context, BuildStage.AfterBuild));

        var editions = ResolveEditions(request);
        plan.Contents = new BuildContents
        {
            SourcePath = request.SourcePath,
            Indexes = [.. chosen],
            Editions = [.. editions.Select(e => e.Info?.Name is { Length: > 0 } name ? name : $"Édition {e.Index}")],
            ImageNames = editions.Any(e => e.Info?.ImageName is not null) ? [.. editions.Select(e => e.Info?.ImageName ?? e.Info?.Name ?? string.Empty)] : [],
            ModifiesSource = request.ExistingMountDirectory is not null
                || (WinPath.IsUnder(ImagePlanner.WorkingInstallImage(context), WinPath.Normalize(request.SourcePath)) && context.SourceKind is not SourceKind.Iso),
            AlreadyMounted = request.ExistingMountDirectory is not null,
            WinREPerEdition = request.ServiceWinREPerEdition,
            Outputs = BuildOutputs.Of(context),
            WritesReport = preset.Build.Report,
        };

        plan.PlanningIssues = context.Issues.ToList();
        var merged = ValidationIssues.Merge(plan.Issues, context.Issues);
        plan.Issues.Clear();
        plan.Issues.AddRange(merged);
        EnsureUniqueIds(plan);
        return plan;
    }

    /// <summary>Éditions à traiter, avec les informations connues.</summary>
    public static IReadOnlyList<(int Index, WimImageInfo? Info)> ResolveEditions(BuildRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var known = new Dictionary<int, WimImageInfo>();
        foreach (var image in request.KnownImages)
        {
            // Index répété (liste assemblée par l'appelant) : les premières informations sont gardées.
            known.TryAdd(image.Index, image);
        }

        IEnumerable<int> indexes = request.Indexes.Count > 0
            ? request.Indexes
            : known.Count > 0 ? known.Keys.Order() : [1];

        if (request.ExistingMountDirectory is not null)
        {
            indexes = indexes.Take(1);
        }

        return indexes.Distinct().Select(i => (i, known.TryGetValue(i, out var info) ? info : null)).ToList();
    }

    /// <summary>
    /// Winre.wim de l'édition montée : pilotes et mises à jour avec la première édition de son groupe
    /// (<see cref="WinREGroup"/>), copie du fichier déjà traité pour les autres.
    /// </summary>
    private static void PlanWinRE(PlanContext context, ImageTarget install, Action<IEnumerable<PlanStep>> add)
    {
        var group = WinREGroup.For(context.Request, install.Index, context.Preset.Updates);
        if (group.ServicedIndex != install.Index)
        {
            add(ImagePlanner.ReuseWinRE(context, group));
            return;
        }

        context.Target = WinRETarget(context, install, group);
        add(ImagePlanner.Mount(context));
        add(DriverPlanner.AddDrivers(context));
        add(UpdatePlanner.IntegrateUpdates(context));
        add(LanguagePlanner.Remaining(context));
        add(DriverPlanner.RemoveInboxDrivers(context));
        add(DriverPlanner.VerifyHardware(context));
        add(FilesPlanner.CopyFiles(context));
        add(BuildCommandPlanner.At(context, BuildStage.WinREMounted));
        add(ImagePlanner.Unmount(context));
        context.Target = install;
    }

    /// <summary>
    /// Cible WinRE d'une édition montée. Les informations de l'édition y sont reprises : son architecture sert à trier les
    /// pilotes et les mises à jour, y compris dans un fichier qui contient des éditions de plusieurs architectures.
    /// </summary>
    internal static ImageTarget WinRETarget(PlanContext context, ImageTarget install, WinREGroup group) => new()
    {
        Kind = ImageTargetKind.WinRE,
        ImageFile = WinPath.InImage(install.MountDirectory, ImagePaths.WinRE),
        Index = 1,
        Name = "Windows RE",
        Info = install.Info,
        Architecture = install.Architecture,
        Build = install.Build,
        MountDirectory = context.Layout.MountDirectoryFor(ImageTargetKind.WinRE),
        SharedImageFile = group.IsShared ? ImagePlanner.SharedWinRE(context, group) : null,
    };

    private static ImageArchitecture GuessArchitecture(BuildRequest request)
    {
        var known = request.KnownImages.Select(i => i.Architecture).FirstOrDefault(a => a != ImageArchitecture.Unknown);
        return known == ImageArchitecture.Unknown ? ImageArchitecture.Amd64 : known;
    }

    internal static void EnsureUniqueIds(BuildPlan plan)
    {
        var duplicates = plan.Steps.GroupBy(s => s.Id, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        foreach (var id in duplicates)
        {
            plan.Issues.Add(new ValidationIssue(IssueSeverity.Error, "NTL-PLAN-001", $"Identifiant d'étape en double : {id}"));
        }
    }
}
