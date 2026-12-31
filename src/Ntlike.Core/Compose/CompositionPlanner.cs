using Ntlike.Core.Imaging;
using Ntlike.Core.Downloads.Linux;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Files;
using Ntlike.Core.Linux.Packages;
using Ntlike.Core.Media;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Reports;
using Ntlike.Core.Security;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Compose;

/// <summary>Un fichier ou un dossier, construit à côté de sa place puis renommé.</summary>
/// <param name="Staged">Où la construction l'écrit.</param>
/// <param name="Final">Sa place, celle de l'image précédente.</param>
public sealed record StagedOutput(string Staged, string Final);

/// <summary>Dossier où une image se construit.</summary>
/// <param name="Folder">Dossier, à côté de la place de l'image.</param>
/// <param name="Places">Place que le preset donne à ses autres fichiers (ISO, disque virtuel), par chemin dans ce dossier.</param>
internal sealed record Staging(string Folder, IReadOnlyDictionary<string, string> Places);

/// <summary>
/// Adapte un preset à une composition, puis complète son plan : l'image se construit à côté de celle qu'elle remplace, elle est contrôlée,
/// essayée si demandé, publiée, et prend enfin sa place.
/// </summary>
public static class CompositionPlanner
{
    internal const string CopyId = "compose:copy", CheckId = "compose:check", TrialId = "compose:trial", PlaceId = "compose:place", ReleaseId = "compose:release";

    /// <summary>
    /// Le build que le preset fige (<c>updates.online.build</c>) vaut pour une composition qui n'en choisit pas : elle s'y arrête, comme si elle
    /// l'avait demandé. Celle qui choisit (un build, ou aucune mise à jour) garde son choix.
    /// </summary>
    internal static Composition WithPresetBuild(Composition composition, Preset? preset) =>
        composition is { System: PresetSystem.Windows, Updates: CompositionUpdates.Latest } && FrozenBuild(preset) is { } build
            ? composition with { Updates = CompositionUpdates.Build, Build = build }
            : composition;

    /// <summary>Ce que devient le build du preset : gardé (information), ou écarté par le choix de la composition (avertissement) ; null sinon.</summary>
    internal static ValidationIssue? PresetBuildIssue(Composition composition, Preset? preset)
    {
        if (composition.System != PresetSystem.Windows || FrozenBuild(preset) is not { } build)
        {
            return null;
        }

        var chosen = composition.Updates switch { CompositionUpdates.Build => composition.Build?.Trim() ?? string.Empty, CompositionUpdates.AsPublished => "aucune mise à jour", _ => null };
        return chosen is null ? new ValidationIssue(IssueSeverity.Info, ComposeIssueCodes.PresetBuild, $"Mises à jour arrêtées au build du preset : {build}.") { Path = "updates" }
            : chosen.Equals(build, StringComparison.OrdinalIgnoreCase) ? null
            : new ValidationIssue(IssueSeverity.Warning, ComposeIssueCodes.PresetBuild, $"Le preset demande le build {build} ; la composition garde son choix : {ShortText.Cut(chosen, 30)}.") { Path = "updates" };
    }

    private static string? FrozenBuild(Preset? preset) =>
        preset?.Updates.Online.Build?.Trim() is { Length: > 0 } build && UpdateChoice.Parse(build) is not null ? ShortText.Cut(build, 20) : null;

    /// <summary>Preset de la construction : celui de la composition, ou un preset vide, avec les langues et les mises à jour demandées.</summary>
    /// <param name="composition">Composition.</param>
    /// <param name="preset">Preset de l'utilisateur, déjà lu ; null = aucun. Il n'est pas modifié.</param>
    /// <param name="media">Éditions du support, avec leurs langues ; vide si elles ne sont pas connues.</param>
    public static Preset Adapt(Composition composition, Preset? preset, IReadOnlyCollection<WimImageInfo> media)
    {
        ArgumentNullException.ThrowIfNull(composition);
        ArgumentNullException.ThrowIfNull(media);
        composition = WithPresetBuild(composition, preset);
        var result = preset is null ? new Preset { Name = composition.Name, System = composition.System } : PresetSerializer.Load(PresetSerializer.Save(preset)).Preset;
        if (composition.System == PresetSystem.Linux)
        {
            if (composition.Updates == CompositionUpdates.Latest)
            {
                result.Linux.Packages.Upgrade = LinuxUpgrade.All;
            }

            return result;
        }

        result.Updates.Online.Enabled = composition.Updates != CompositionUpdates.AsPublished;
        result.Updates.Online.Build = composition.Updates == CompositionUpdates.Build ? composition.Build?.Trim() : null;
        if (composition.Updates == CompositionUpdates.Build && composition.Build != FrozenBuild(preset) && result.Updates.Online.Kinds?.Contains(UpdateKind.Cumulative) != true)
        {
            // Le build demandé ne s'atteint qu'avec la mise à jour cumulative, même si le preset n'en cherche pas.
            result.Updates.Online.Kinds = [UpdateKind.Cumulative, .. result.Updates.Online.Kinds ?? []];
        }

        if (composition.Updates != CompositionUpdates.AsPublished)
        {
            // Une cumulative dans install.wim seul laisse un programme d'installation et un WinRE d'un autre niveau.
            (result.BootImage.Enabled, result.BootImage.ProcessWinPE, result.BootImage.ProcessSetup, result.BootImage.ServiceWinRE) = (true, true, true, true);
        }

        if (composition.Editions.Count > 0)
        {
            result.Output.RemoveOtherEditions = true;
        }

        if (composition.Result == CompositionResult.Iso)
        {
            result.Output.CreateIso = true;
        }
        else if (composition.Result == CompositionResult.Wim)
        {
            // Un seul fichier est demandé : d'une image découpée, seul le premier morceau serait copié, et DISM les veut tous.
            result.Output.SplitImage = false;
        }

        AddLanguages(composition, result, media);
        return result;
    }

    private static void AddLanguages(Composition composition, Preset preset, IReadOnlyCollection<WimImageInfo> media)
    {
        var present = media.SelectMany(i => i.Languages).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (present.Count == 0)
        {
            return;
        }

        // Sans langue demandée, l'image du disque garde les siennes.
        if (composition.Language is not { } language)
        {
            return;
        }

        var missing = composition.AddedLanguages.Prepend(language).Where(l => !present.Contains(l, StringComparer.OrdinalIgnoreCase)).ToList();
        var added = missing.Where(l => !preset.Languages.Add.Contains(l, StringComparer.OrdinalIgnoreCase)).ToList();
        preset.Languages.Add.AddRange(added);
        preset.Languages.Download |= added.Count > 0;
        if (missing.Contains(language))
        {
            // Le support n'existe pas dans cette langue : elle devient aussi celle de l'installation et de la récupération.
            (preset.Languages.Default, preset.Languages.Setup, preset.Languages.Recovery) = (preset.Languages.Default ?? language, true, true);
        }
    }

    /// <summary>Emplacement du résultat, sur l'ordinateur ; un dossier (« \ » à la fin) reçoit le nom de la composition.</summary>
    /// <param name="composition">Composition.</param>
    /// <param name="workspace">Espace de travail.</param>
    /// <param name="extension">Extension du fichier ; vide pour un dossier.</param>
    public static string OutputOf(Composition composition, string workspace, string extension)
    {
        ArgumentNullException.ThrowIfNull(composition);
        var layout = new WorkspaceLayout(workspace);
        var name = IsoOutputPath.SanitizeFileName(composition.Name) + extension;
        if (string.IsNullOrWhiteSpace(composition.Output))
        {
            return WinPath.Combine(layout.OutputDirectory, name);
        }

        var path = composition.Output.Trim().Trim('"')
            .Replace("{workspace}", layout.Root, StringComparison.OrdinalIgnoreCase)
            .Replace("{output}", layout.OutputDirectory, StringComparison.OrdinalIgnoreCase);
        path = WinPath.Normalize(path);
        path = WinPath.IsRooted(path) ? path : WinPath.Combine(layout.OutputDirectory, path);
        return path.EndsWith(WinPath.Separator) ? path + name
            : extension.Length == 0 || WinPath.GetExtension(path).Equals(extension, StringComparison.OrdinalIgnoreCase) ? path
            : path + extension;
    }

    /// <summary>L'image gardée est là où la composition la demande aujourd'hui, quelle que soit l'extension que le plan lui a donnée.</summary>
    internal static bool IsAt(Composition composition, string workspace, string kept)
    {
        var isLinux = composition.System == PresetSystem.Linux;
        var wanted = OutputOf(composition, workspace, isLinux ? string.Empty : composition.Result switch { CompositionResult.Iso => ".iso", CompositionResult.Wim => ".wim", _ => string.Empty });
        if (WinPath.EqualsPath(wanted, kept))
        {
            return true;
        }

        // Un WIM compressé ou découpé s'appelle .esd ou .swm ; une image Linux prend l'extension de son type, son contenu « -contenu ».
        var name = WinPath.GetFileName(wanted);
        var stem = isLinux ? LinuxFileNames.IsImage(name) ? name[..^LinuxFileNames.ExtensionOf(name).Length] : name
            : composition.Result == CompositionResult.Wim ? name[..^".wim".Length] : null;
        var file = WinPath.GetFileName(kept);
        return stem is not null && WinPath.EqualsPath(WinPath.GetDirectoryName(wanted), WinPath.GetDirectoryName(kept)) && file.StartsWith(stem, StringComparison.OrdinalIgnoreCase)
            && (file.Length == stem.Length || file[stem.Length] == '.' || (isLinux && file[stem.Length..] == "-contenu"));
    }

    /// <summary>Dossier où l'image se construit : à côté de sa place, donc sur le même volume, pour que la remplacer ne soit qu'un renommage.</summary>
    internal static string StagingOf(string final) => final + ".nouveau";

    /// <summary>Fait écrire les fichiers produits à côté de leur place. À appeler avant la planification.</summary>
    /// <returns>Dossier où ils se construisent.</returns>
    internal static Staging Stage(Composition composition, Preset preset, BuildRequest request)
    {
        var places = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (composition.System == PresetSystem.Linux)
        {
            // Le type du résultat est celui de l'image : chaque fichier prend ce nom et sa propre extension.
            var target = OutputOf(composition, request.WorkspaceRoot, string.Empty);
            var name = WinPath.GetFileName(target);
            var stem = LinuxFileNames.IsImage(name) ? name[..^LinuxFileNames.ExtensionOf(name).Length] : name;
            var folder = StagingOf(target);
            var output = preset.Linux.Output;
            output.Iso.Path = output.Disk.Path = output.Archive.Path = WinPath.Combine(folder, stem);
            output.Content.Path = WinPath.Combine(folder, stem + "-contenu");
            return new Staging(folder, places);
        }

        var extension = composition.Result switch { CompositionResult.Iso => ".iso", CompositionResult.Wim => ".wim", _ => string.Empty };
        var final = OutputOf(composition, request.WorkspaceRoot, extension);
        var staging = StagingOf(final);
        var context = new PlanContext(preset, request, new WorkspaceLayout(request.WorkspaceRoot), SecretResolver.Basic);
        if (composition.Result == CompositionResult.Iso)
        {
            request.IsoOutputPath = WinPath.Combine(staging, WinPath.GetFileName(final));
        }
        else if (preset.Output.CreateIso && IsoOutputPath.Resolve(context).Path is { } iso)
        {
            // L'ISO du preset attend le contrôle et l'essai comme l'image : écrite à sa place, elle remplacerait la précédente avant eux.
            request.IsoOutputPath = Keep(iso);
        }

        if (preset.Output.VirtualDisk is { Enabled: true } disk)
        {
            try
            {
                disk.Path = disk.Path is { Length: > 0 } path ? Keep(VirtualDiskPlanner.ResolvePath(context, path)) : WinPath.Combine(staging, IsoOutputPath.SanitizeFileName(composition.Name) + ".vhdx");
            }
            catch (InvalidOperationException)
            {
                // Chemin que le plan refuse : il le dit lui-même.
            }
        }

        return new Staging(staging, places);

        string Keep(string place)
        {
            var staged = WinPath.Combine(staging, WinPath.GetFileName(place));
            places[staged] = place;
            return staged;
        }
    }

    /// <summary>Complète le plan : copie du résultat, contrôle, essai, puis mise en place après la publication.</summary>
    /// <param name="composition">Composition.</param>
    /// <param name="plan">Plan de <see cref="PlanBuilder"/>.</param>
    /// <param name="staged">Dossier rendu par <see cref="Stage"/>.</param>
    /// <param name="report">Lignes du rapport : image de départ, mises à jour.</param>
    /// <param name="trial">Essai demandé ; null = aucun.</param>
    /// <param name="updates">Mises à jour choisies par la composition (<c>KB5072033</c>), qui doivent être dans l'image.</param>
    /// <param name="expected">Ce que la nouvelle image Windows doit être ; null = elle n'est pas relue.</param>
    /// <returns>Fichiers produits, l'image d'abord.</returns>
    internal static IReadOnlyList<StagedOutput> Complete(Composition composition, BuildPlan plan, Staging staged, IReadOnlyList<ReportEntry> report, CompositionTrialGate? trial, IReadOnlyList<string> updates, CompositionExpectation? expected = null)
    {
        var staging = staged.Folder;
        if (plan.Contents is not { } contents)
        {
            return [];
        }

        var outputs = new List<StagedOutput>();
        var steps = new List<PlanStep>();
        var folder = WinPath.GetDirectoryName(staging) ?? staging;
        var named = contents.Outputs.ToList();
        if (plan.System == PresetSystem.Windows && composition.Result != CompositionResult.Iso && named.Count > 0)
        {
            var source = composition.Result == CompositionResult.Folder ? plan.Layout.MediaDirectory : named[0].Path;
            var extension = composition.Result == CompositionResult.Folder ? string.Empty : WinPath.GetExtension(source);
            var final = OutputOf(composition, plan.Layout.Root, composition.Result == CompositionResult.Folder ? string.Empty : ".wim");
            if (extension.Length > 0 && !extension.Equals(".wim", StringComparison.OrdinalIgnoreCase))
            {
                final = final[..^".wim".Length] + extension;
            }

            var output = new StagedOutput(WinPath.Combine(staging, WinPath.GetFileName(final)), final);
            outputs.Add(output);
            steps.Add(new PlanStep
            {
                Id = CopyId,
                Title = composition.Result == CompositionResult.Folder ? "Copier le support" : "Copier l'image d'installation",
                Phase = PlanPhase.Media,
                IsLongRunning = true,
                DiskSpace = [new DiskSpaceNeed(output.Staged, composition.Result == CompositionResult.Folder ? DiskSpaceNeed.Media : DiskSpaceNeed.Export)],
                Actions =
                [
                    new DeletePathAction(output.Staged),
                    new CopyAction(source, output.Staged),
                ],
            });
        }

        foreach (var (_, path) in named.Where(o => WinPath.IsUnder(o.Path, staging)))
        {
            outputs.Add(new StagedOutput(path, staged.Places.GetValueOrDefault(path) ?? WinPath.Combine(folder, WinPath.GetFileName(WinPath.TrimTrailingSeparator(path)))));
        }

        if (outputs.Count == 0)
        {
            return [];
        }

        var finals = outputs.Select(o => (named.Find(n => n.Path == o.Staged).Label ?? (composition.Result == CompositionResult.Folder ? "Support d'installation" : "Image d'installation"), o.Final)).ToList();
        // Deux compositions peuvent partager un preset : chacune garde son rapport, à côté de son image.
        plan.Contents = contents with { Outputs = [.. finals.OrderBy(f => f.Item1 is "ISO" or "Support d'installation" ? 0 : 1)], ReportName = composition.Name, Composition = composition.Name };

        steps.Add(new PlanStep
        {
            Id = CheckId,
            Title = "Contrôler l'image avant de remplacer la précédente",
            Phase = PlanPhase.Media,
            Report = report,
            Actions =
            [
                new CheckCompositionAction(plan.Layout.Root, plan.Identity?.Id ?? string.Empty, [.. outputs.Select(o => o.Staged)])
                {
                    Tolerated = [.. plan.Steps.Take(plan.PublicationIndex).Where(s => s.OnFailure == FailurePolicy.Continue).Select(s => s.Id)],
                    Updates = updates,
                    Expected = expected is null ? null : expected with { Image = outputs[0].Staged },
                },
            ],
        });
        if (trial is not null)
        {
            var image = plan.System == PresetSystem.Windows && composition.Result == CompositionResult.Folder ? WinPath.Combine(outputs[0].Staged, "sources", WinPath.GetFileName(named[0].Path)) : outputs[0].Staged;
            steps.Add(new PlanStep { Id = TrialId, Title = "Essayer l'image dans une machine virtuelle", Phase = PlanPhase.Media, IsLongRunning = true, Actions = [new TryCompositionAction(image, trial)] });
        }

        var publication = plan.Steps.Take(plan.AfterBuildIndex).Skip(plan.PublicationIndex)
            .Where(s => s.OnFailure == FailurePolicy.Continue && OutsideEffects.LeavesWorkspace(s, plan.Layout)).Select(s => s.Id).ToList();

        // La plus lointaine d'abord : l'autre rang ne bouge pas.
        plan.Steps.Insert(plan.AfterBuildIndex, new PlanStep
        {
            Id = PlaceId,
            Title = "Mettre l'image à la place de la précédente",
            Phase = PlanPhase.Publish,
            Actions = [new PlaceCompositionAction(outputs, staging) { Publication = publication.Count == 0 ? null : new CompositionPublication(plan.Layout.Root, plan.Identity?.Id ?? string.Empty, publication) }],
        });
        plan.Steps.InsertRange(plan.PublicationIndex, steps);

        // L'image d'un fichier du disque a été modifiée dans une copie : une fois l'image en place, elle ne sert plus qu'au script d'import WDS,
        // à lancer plus tard, qui la nomme.
        var working = WinPath.Combine(plan.Layout.TempDirectory, Composer.WorkingFolder);
        if (named.Exists(o => WinPath.IsUnder(o.Path, working))
            && !plan.Steps.Exists(s => s.Actions.Exists(a => a is WriteTextFileAction file && file.Content.Contains(working, StringComparison.OrdinalIgnoreCase))))
        {
            plan.Steps.Add(new PlanStep
            {
                Id = ReleaseId,
                Title = "Suppression de la copie de travail",
                Phase = PlanPhase.Cleanup,
                Actions = [new DeletePathAction(working) { AllowFailure = true }],
            });
        }

        return outputs;
    }
}
