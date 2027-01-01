using System.Globalization;
using Ntlike.Core.Deployment;
using Ntlike.Core.Dism;
using Ntlike.Core.Imaging;
using Ntlike.Core.Media;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Conversion;

/// <summary>
/// Plan d'une conversion, sans preset : images converties, éditions modifiées, sources réunies, disque capturé. Le résultat est écrit à côté de
/// sa destination, relu, puis mis en place ; une source n'est jamais modifiée sur place.
/// </summary>
/// <remarks>Le plan s'exécute, se simule, s'annule et s'exporte comme une construction.</remarks>
public static partial class ConversionPlanner
{
    private const string Scope = "convert";
    private const string Prefix = "convert:";

    /// <summary>Plan de la conversion ; ses erreurs (<see cref="BuildPlan.Issues"/>) empêchent son exécution.</summary>
    /// <param name="request">Sources lues, éditions et résultat.</param>
    /// <param name="tools">Outils externes (dism.exe, ADK).</param>
    /// <param name="inputs">Lecture de la destination, pour les contrôles faits dès maintenant ; sans elle, ils ont lieu à l'exécution.</param>
    public static BuildPlan BuildPlan(ConversionRequest request, IToolLocator? tools = null, IPlanInputs? inputs = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        tools ??= DefaultToolLocator.Instance;
        inputs ??= NoPlanInputs.Instance;
        var job = Job.Create(request);
        var plan = new BuildPlan
        {
            Title = $"Conversion : {WinPath.GetFileName(job.Destination)}",
            PresetName = "Conversion",
            Layout = new WorkspaceLayout(request.WorkspaceRoot),
            CreatedAt = request.Timestamp ?? DateTimeOffset.Now,
        };
        plan.Issues.AddRange(Check(job, inputs));
        if (!plan.HasErrors)
        {
            plan.Steps.AddRange(Steps(job, plan.Layout, tools, inputs, plan.Issues));
        }

        return plan;
    }

    /// <summary>Le plan est une conversion.</summary>
    public static bool IsConversion(BuildPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return plan.Steps.Any(s => s.Id.StartsWith(Prefix, StringComparison.Ordinal));
    }

    /// <summary>Source dont vient le support, ou null si aucune n'en est un.</summary>
    public static int? ChooseMedia(ConversionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.MediaSource is { } chosen)
        {
            return chosen >= 0 && chosen < request.Sources.Count && request.Sources[chosen].IsMedia ? chosen : null;
        }

        var used = ConversionNames.Resolve(request).Select(e => e.Edition.Source).ToHashSet();
        return request.Sources.Select((source, number) => (source, number)).Where(s => s.source.IsMedia)
            .OrderByDescending(s => used.Contains(s.number)).ThenByDescending(s => s.source.Setup?.Build ?? 0).ThenByDescending(s => s.source.Setup?.Revision ?? 0)
            .Select(s => (int?)s.number).FirstOrDefault();
    }

    /// <summary>
    /// Fichiers d'une autre image que les parties d'un résultat .swm peuvent remplacer (<c>install2.swm</c>…), sans compter celles du jeu qu'il remplace.
    /// </summary>
    public static IReadOnlyList<string> FindForeignParts(ConversionRequest request, IPlanInputs inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        var job = Job.Create(request);
        if (!inputs.IsAvailable || job.Format != InstallImageFormat.Swm || !(job.InPlace || request.Result == ConversionResult.Image) || WinPath.GetDirectoryName(job.Destination) is not { Length: > 0 } parent)
        {
            return [];
        }

        var (folder, stem) = job.InPlace ? (WinPath.Combine(job.Destination, "sources"), "install") : (parent, WinPath.GetFileNameWithoutExtension(job.Destination));
        var files = inputs.EnumerateFiles(folder, "*.swm", recurse: false).Where(IsNextPart).ToList();
        var own = files.Count > 0 ? inputs.ReadImageId(WinPath.Combine(folder, ConversionNames.PartName(stem, 1))) : null;
        return files.Where(f => own is null || inputs.ReadImageId(f) != own).ToList();

        bool IsNextPart(string file)
        {
            var name = WinPath.GetFileName(file);
            return name.Length > stem.Length + 4 && int.TryParse(name[stem.Length..^4], NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 1
                && name.Equals(ConversionNames.PartName(stem, number), StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>Étiquette de l'ISO : celle qui est choisie, sinon celle du support, sinon celle de NTLike.</summary>
    public static string LabelOf(ConversionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return !string.IsNullOrWhiteSpace(request.IsoLabel) ? request.IsoLabel.Trim()
            : ChooseMedia(request) is { } media && request.Sources[media].Label is { } label && IsoVolumeLabel.IsValid(label) ? label
            : new OutputOptions().IsoLabel;
    }

    /// <summary>Format de l'image d'installation du résultat.</summary>
    public static InstallImageFormat FormatOf(ConversionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request.Format ?? (request.Sources is [{ Format: { } format }] ? format : InstallImageFormat.Wim);
    }

    /// <summary>Demande et ce qui s'en déduit.</summary>
    private sealed record Job(ConversionRequest Request, string Destination, InstallImageFormat Format, IReadOnlyList<ConvertedEdition> Editions)
    {
        public bool IsFolder => Request.Result == ConversionResult.Folder;

        public bool HasMedia => Request.Result is ConversionResult.Folder or ConversionResult.Iso;

        /// <summary>Le support de la source garde sa place : seule son image d'installation est remplacée.</summary>
        public bool InPlace { get; private init; }

        /// <summary>Toutes les éditions d'une seule source, dans leur ordre.</summary>
        public bool TakesAll { get; private init; }

        /// <summary>L'image sort telle qu'elle est entrée, aux noms près.</summary>
        public bool CanCopy { get; private init; }

        public ConversionSource Only => Request.Sources[Editions[0].Edition.Source];

        public CompressionKind Compression => Request.Compression is { } chosen and not CompressionKind.Recovery ? chosen : CompressionKind.Maximum;

        public static Job Create(ConversionRequest request)
        {
            var destination = WinPath.TrimTrailingSeparator(WinPath.Normalize((request.Destination ?? string.Empty).Trim().Trim('"').Trim()));
            var editions = ConversionNames.Resolve(request);
            var format = FormatOf(request);
            var source = editions.Count > 0 ? request.Sources[editions[0].Edition.Source] : null;
            var all = source is not null && editions.All(e => e.Edition.Source == editions[0].Edition.Source)
                && editions.Select(e => e.Edition.Index).SequenceEqual(source.Images.Select(i => i.Info.Index));
            return new Job(request, destination, format, editions)
            {
                InPlace = request.Result == ConversionResult.Folder && request.Sources.Any(s => s.Kind == ConversionSourceKind.MediaFolder && WinPath.EqualsPath(WinPath.ComparisonPath(s.Path), WinPath.ComparisonPath(destination))),
                TakesAll = all,
                CanCopy = all && source!.Format == format && format != InstallImageFormat.Swm && (request.Compression is null || format == InstallImageFormat.Esd),
            };
        }
    }

    private static IEnumerable<PlanStep> Steps(Job job, WorkspaceLayout layout, IToolLocator tools, IPlanInputs inputs, List<ValidationIssue> issues)
    {
        var request = job.Request;
        var temp = WinPath.Combine(layout.TempDirectory, "conversion");
        var scripts = new ConversionScripts(tools, layout, WinPath.Combine(temp, "etat"));

        // Le résultat naît à côté de sa destination, sur le même volume : sa mise en place est un simple changement de nom.
        var work = request.Result == ConversionResult.Iso ? WinPath.Combine(temp, "support") : job.Destination + ".ntlike";
        var media = job.HasMedia && !job.InPlace ? work : null;

        // Ce que le résultat remplace attend à côté de lui ; un ISO et un disque remplacent l'ancien d'un seul geste.
        var place = request.Result is ConversionResult.Image or ConversionResult.Folder ? job.Destination : null;
        var parent = WinPath.GetDirectoryName(job.Destination) ?? job.Destination;
        var used = job.Editions.Select(e => e.Edition.Source).ToHashSet();
        var mediaSource = job.HasMedia ? ChooseMedia(request) : null;
        if (mediaSource is { } number)
        {
            used.Add(number);
        }

        // Support : image dans « sources » ; sinon dossier de travail, qui ne contient qu'elle.
        var stem = job.HasMedia ? "install" : WinPath.GetFileNameWithoutExtension(job.Destination);
        var images = media is not null ? WinPath.Combine(media, "sources") : work;
        var target = WinPath.Combine(images, stem + ConversionNames.ExtensionOf(job.Format));
        var final = job.InPlace ? WinPath.Combine(job.Destination, "sources", stem + ConversionNames.ExtensionOf(job.Format)) : job.Destination;

        yield return new PlanStep
        {
            Id = Prefix + "sources",
            Title = used.Count == 1 ? "Lecture de " + request.Sources[used.First()].Name : $"Lecture de {used.Count} sources",
            Phase = PlanPhase.Prepare,
            OpensScope = new ScopeOpen(Scope, Cleanup(scripts, place, work, temp)),
            Actions =
            [
                new CreateDirectoryAction(layout.LogDirectory) { Description = "Journaux" },
                Close(scripts) with { Description = "Fermer les sources d'une conversion interrompue" },
                .. Recover(scripts, place),
                new DeletePathAction(work) { Description = "Reste d'une conversion interrompue" },
                new DeletePathAction(temp) { Description = "Reste d'une conversion interrompue" },
                new CreateDirectoryAction(temp) { Description = "Fichiers temporaires" },
                scripts.Create(
                    "Ouvrir les sources en lecture seule", ConversionScripts.Library.Media, "OpenSources.ps1",
                    ("NtlSources", used.Order().Select(n => Describe(request.Sources[n], n)).ToList()),
                    ("NtlDestination", job.Destination),
                    ("NtlDestinationIsFolder", job.IsFolder),
                    ("NtlOverwrite", request.Overwrite)),
                new CreateDirectoryAction(parent) { Description = "Dossier du résultat" },
            ],
        };

        if (request.Result == ConversionResult.VirtualDisk)
        {
            foreach (var step in DiskSteps(job, tools, layout, scripts, work, temp))
            {
                yield return step;
            }

            yield break;
        }

        // Le support garde son image d'installation quand rien n'y change.
        var keepsImage = media is not null && mediaSource == job.Editions[0].Edition.Source && job.TakesAll && !job.Editions.Any(e => e.HasChanges)
            && job.Only.Format == job.Format && request.Compression is null;
        if (media is not null)
        {
            var source = request.Sources[mediaSource!.Value];
            yield return new PlanStep
            {
                Id = Prefix + "media",
                Title = "Copie du support " + source.Name,
                Phase = PlanPhase.Media,
                IsLongRunning = true,
                DiskSpace = [new DiskSpaceNeed(media, source.OtherBytes + (keepsImage ? source.ImageBytes : 0))],
                Actions =
                [
                    scripts.Create(
                        $"Copier {source.Name}{(keepsImage ? string.Empty : ", sans son image d'installation")}", ConversionScripts.Library.Media, "CopyMedia.ps1",
                        ("NtlSource", mediaSource.Value),
                        ("NtlPath", source.Kind == ConversionSourceKind.MediaFolder ? source.Path : string.Empty),
                        ("NtlTarget", media),
                        ("NtlExclude", keepsImage ? [] : source.Parts.Select(p => WinPath.GetFileName(WinPath.Normalize(p))).ToArray())),
                    .. EditionFileActions(job, source, media),
                ],
            };
        }

        if (!keepsImage)
        {
            foreach (var step in ImageSteps(job, scripts, target))
            {
                yield return step;
            }
        }

        // Une image gardée d'un support est relue aussi : elle vient d'être copiée.
        yield return new PlanStep
        {
            Id = Prefix + "verify",
            Title = "Relecture du résultat",
            Phase = PlanPhase.Export,
            IsLongRunning = request.CheckIntegrity,
            Actions =
            [
                scripts.Create(
                    "Relire les éditions" + (request.CheckIntegrity ? " et l'intégrité" : string.Empty), ConversionScripts.Library.Dism, "Verify.ps1",
                    ("NtlTarget", target),
                    ("NtlCheckIntegrity", request.CheckIntegrity),
                    ("NtlEditions", job.Editions.Select(Expected).ToList())),
            ],
        };

        if (request.Result == ConversionResult.Iso)
        {
            foreach (var step in IsoSteps(job, media!, layout, tools, inputs, issues))
            {
                yield return step;
            }
        }

        var closing = new List<PlanAction> { Close(scripts) };
        var removed = new List<string>();
        if (job.InPlace && mediaSource is { } own)
        {
            // Avec l'image : tout prend sa place, ou rien.
            var (config, removesKey) = EditionFileChanges(job, request.Sources[own]);
            if (config is not null)
            {
                closing.Add(WriteEditionConfig(work, config));
            }

            if (removesKey)
            {
                removed.Add(WinPath.Combine(job.Destination, "sources", "PID.txt"));
            }
        }

        if (job.InPlace || request.Result == ConversionResult.Image)
        {
            var old = request.Sources.FirstOrDefault(s => s.Kind == ConversionSourceKind.MediaFolder && job.InPlace && WinPath.EqualsPath(WinPath.ComparisonPath(s.Path), WinPath.ComparisonPath(job.Destination)));
            closing.Add(scripts.Create(
                "Mettre en place " + WinPath.GetFileName(final), ConversionScripts.Library.Dism, "Replace.ps1",
                ("NtlPlace", job.Destination),
                ("NtlWork", work),
                ("NtlDestination", final),
                ("NtlOverwrite", request.Overwrite),
                ("NtlRemove", (old?.Parts ?? []).Select(p => WinPath.Combine(job.Destination, "sources", p)).Concat(removed).ToArray())));
        }
        else if (job.IsFolder)
        {
            closing.Add(scripts.Create("Mettre en place " + job.Destination, ConversionScripts.Library.Dism, "ReplaceFolder.ps1", ("NtlWork", work), ("NtlDestination", job.Destination))
                with { Effect = request.Overwrite ? new ReplacedFolderEffect(job.Destination) : null });
        }

        closing.Add(new DeletePathAction(temp) { Description = "Fichiers temporaires" });
        yield return new PlanStep
        {
            Id = Prefix + "finish",
            Title = request.Result == ConversionResult.Iso ? "Nettoyage" : "Mise en place",
            Phase = PlanPhase.Export,
            ClosesScope = new ScopeClose(Scope),
            Actions = closing,
        };
    }

    private static List<PlanAction> Cleanup(ConversionScripts scripts, string? place, string work, string temp) =>
    [
        Close(scripts) with { AllowFailure = true },
        .. Recover(scripts, place),
        new DeletePathAction(work) { Description = "Résultat incomplet" },
        new DeletePathAction(temp) { Description = "Fichiers temporaires" },
    ];

    private static PowerShellAction Close(ConversionScripts scripts) => scripts.Create("Fermer les sources", ConversionScripts.Library.Media, "CloseSources.ps1");

    /// <summary>Remet ce qu'une mise en place inachevée a déplacé : toujours avant d'effacer le dossier de travail, qui dit ce qui a bougé.</summary>
    private static IEnumerable<PlanAction> Recover(ConversionScripts scripts, string? place) =>
        place is null ? [] : [scripts.Create("Remettre l'original d'une mise en place interrompue", ConversionScripts.Library.Dism, "Recover.ps1", ("NtlPlace", place))];

    /// <summary>Image d'installation : copie, export édition par édition ou capture, puis noms et découpage.</summary>
    private static IEnumerable<PlanStep> ImageSteps(Job job, ConversionScripts scripts, string target)
    {
        var request = job.Request;
        var split = job.Format == InstallImageFormat.Swm;
        var changes = job.Editions.Any(e => e.HasChanges);
        var source = job.Only;
        if (split && job.TakesAll && !changes && source.Format == InstallImageFormat.Wim && request.Compression is null)
        {
            // Un WIM se découpe sans passer par une copie ; celui qui tient dans une partie, que DISM refuse de découper, est cette partie.
            yield return source.ImageBytes > (long)request.PartSizeMb << 20
                ? SplitStep(job, scripts, job.Editions[0].Edition.Source, ImageOf(source), target, source.ImageBytes, delete: false)
                : CopyStep(job, scripts, source, target);
            yield break;
        }

        var image = split ? WinPath.Combine(WinPath.GetDirectoryName(target)!, "ntlike-provisoire.wim") : target;
        var needs = Needs(job);
        var placeholders = new HashSet<int>();
        if (job.CanCopy)
        {
            yield return CopyStep(job, scripts, source, image);
        }
        else
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // DISM ne garde la marque de démarrage (boot.wim, Winre.wim) que si on la lui demande, pour une seule édition ; un ESD ne démarre pas.
            var boot = job.Format == InstallImageFormat.Esd ? 0 : job.Editions.FirstOrDefault(e => request.Sources[e.Edition.Source] is { Kind: not ConversionSourceKind.VirtualDisk, BootIndex: > 0 } from && from.BootIndex == e.Edition.Index)?.Index ?? 0;
            foreach (var edition in job.Editions)
            {
                var origin = request.Sources[edition.Edition.Source];
                var first = edition.Index == 1;
                if (origin.Kind == ConversionSourceKind.VirtualDisk)
                {
                    // DISM ne capture pas en ESD, et n'ajoute une capture qu'à une image existante par une autre commande : elle passe par un WIM.
                    var direct = job.Editions.Count == 1 && job.Format != InstallImageFormat.Esd;
                    var wim = direct ? image : $"{WinPath.GetDirectoryName(image)}\\capture-{ScriptText.Int(edition.Index)}.wim";
                    yield return new PlanStep
                    {
                        Id = Prefix + $"capture-{ScriptText.Int(edition.Index)}",
                        Title = "Capture de " + origin.Name,
                        Phase = PlanPhase.Export,
                        IsLongRunning = true,
                        Actions =
                        [
                            scripts.Create(
                                "Capturer le Windows de " + origin.Name, ConversionScripts.Library.Dism, "Capture.ps1",
                                ("NtlSource", edition.Edition.Source),
                                ("NtlTarget", wim),
                                ("NtlTemporaryName", Placeholder(edition)),
                                ("NtlCompression", Keyword(job.Compression)),
                                ("NtlCheckIntegrity", request.CheckIntegrity)),
                        ],
                    };
                    if (!direct)
                    {
                        yield return ExportStep(job, scripts, edition, -1, wim, null, 1, image, null, first, bootable: false, 0, new DeletePathAction(wim) { Description = "Capture provisoire" });
                    }

                    continue;
                }

                // Un nom que l'image contient déjà, que certains DISM acceptent, n'est jamais demandé : le vrai nom vient ensuite.
                var temporary = names.Add(edition.Image.Info.Name) ? null : Placeholder(edition);
                if (temporary is not null)
                {
                    placeholders.Add(edition.Index);
                }

                yield return ExportStep(job, scripts, edition, edition.Edition.Source, ImageOf(origin), PatternOf(origin), edition.Edition.Index, image, temporary, first, edition.Index == boot, needs);
            }
        }

        if (changes || placeholders.Count > 0)
        {
            yield return new PlanStep
            {
                Id = Prefix + "information",
                Title = "Noms et descriptions",
                Phase = PlanPhase.Export,
                Actions =
                [
                    scripts.Create(
                        "Écrire les noms et descriptions", ConversionScripts.Library.Dism, "Information.ps1",
                        ("NtlTarget", image),
                        ("NtlEditions", job.Editions.Where(e => e.HasChanges || placeholders.Contains(e.Index)).Select(e => new PsObject(
                            ("Index", e.Index),
                            ("Values", Values(e, placeholders.Contains(e.Index))))).ToList())),
                ],
            };
        }

        if (split)
        {
            yield return SplitStep(job, scripts, -1, image, target, needs, delete: true);
        }

        static object?[] Values(ConvertedEdition edition, bool hasPlaceholder)
        {
            // Avec un nom provisoire, DISM efface aussi le nom que montre le programme d'installation.
            var values = edition.Changes.Cast<object?>().ToArray();
            values[0] ??= hasPlaceholder ? edition.Name : null;
            values[2] ??= hasPlaceholder ? edition.DisplayName : null;
            return values;
        }
    }

    private static PlanStep CopyStep(Job job, ConversionScripts scripts, ConversionSource source, string target) => new()
    {
        Id = Prefix + "copy",
        Title = "Copie de " + source.Name,
        Phase = PlanPhase.Export,
        IsLongRunning = true,
        DiskSpace = [new DiskSpaceNeed(target, source.ImageBytes)],
        Actions = [scripts.Create("Copier l'image", ConversionScripts.Library.Dism, "CopyImage.ps1", ("NtlSource", job.Editions[0].Edition.Source), ("NtlImage", ImageOf(source)), ("NtlTarget", target))],
    };

    private static string Placeholder(ConvertedEdition edition) => "NTLike-" + ScriptText.Int(edition.Index);

    private static PlanStep ExportStep(
        Job job, ConversionScripts scripts, ConvertedEdition edition, int source, string image, string? pattern, int index, string target, string? temporary, bool first, bool bootable, long needs,
        PlanAction? after = null) => new()
    {
        Id = Prefix + $"edition-{ScriptText.Int(edition.Index)}",
        Title = $"Édition {ScriptText.Int(edition.Index)} sur {ScriptText.Int(job.Editions.Count)} : {edition.ShownName}",
        Phase = PlanPhase.Export,
        IsLongRunning = true,

        // Les éditions suivantes s'ajoutent au même fichier : seule la première peut être refaite seule.
        RestartOnCrash = first && job.Format == InstallImageFormat.Esd,
        DiskSpace = first && needs > 0 ? [new DiskSpaceNeed(target, needs)] : [],
        Actions =
        [
            scripts.Create(
                $"Exporter {edition.ShownName}", ConversionScripts.Library.Dism, "Export.ps1",
                ("NtlSource", source),
                ("NtlImage", image),
                ("NtlSwmPattern", pattern),
                ("NtlIndex", index),
                ("NtlTarget", target),
                ("NtlTemporaryName", temporary),
                ("NtlCompression", job.Format == InstallImageFormat.Esd ? "recovery" : Keyword(job.Compression)),
                ("NtlBootable", bootable),
                ("NtlCheckIntegrity", job.Request.CheckIntegrity),
                ("NtlFirst", first)),
            .. after is null ? Array.Empty<PlanAction>() : [after],
        ],
    };

    private static PlanStep SplitStep(Job job, ConversionScripts scripts, int source, string image, string target, long bytes, bool delete) => new()
    {
        Id = Prefix + "split",
        Title = "Découpage de l'image",
        Phase = PlanPhase.Export,
        IsLongRunning = true,
        DiskSpace = bytes > 0 ? [new DiskSpaceNeed(target, bytes)] : [],
        Actions =
        [
            scripts.Create(
                $"Découper en parties de {ScriptText.Int(job.Request.PartSizeMb)} Mo", ConversionScripts.Library.Dism, "Split.ps1",
                ("NtlSource", source),
                ("NtlImage", image),
                ("NtlTarget", target),
                ("NtlPartMb", job.Request.PartSizeMb),
                ("NtlCheckIntegrity", job.Request.CheckIntegrity),
                ("NtlDelete", delete)),
        ],
    };

    private static IEnumerable<PlanStep> DiskSteps(Job job, IToolLocator tools, WorkspaceLayout layout, ConversionScripts scripts, string work, string temp)
    {
        var request = job.Request;
        var edition = job.Editions[0];
        var extension = WinPath.GetExtension(job.Destination);
        var disk = work + extension;
        var remove = MediaScripts.Create("Disque virtuel incomplet", "nettoyage d'un disque virtuel incomplet", "RemoveVirtualDisk.ps1", ("NtlWorkPath", disk));
        yield return new PlanStep
        {
            Id = Prefix + "disk",
            Title = "Disque virtuel " + WinPath.GetFileName(job.Destination),
            Phase = PlanPhase.Artifacts,
            IsLongRunning = true,
            DiskSpace = [new DiskSpaceNeed(job.Destination, request.FixedSizeDisk ? DiskSpaceNeed.Gigabytes(request.DiskSizeGb) : Math.Min(DiskSpaceNeed.Gigabytes(request.DiskSizeGb), edition.Image.Info.SizeBytes))],
            Actions =
            [
                remove,
                scripts.CreateDisk(
                    $"{WinPath.GetFileName(job.Destination)} : {ScriptText.Int(request.DiskSizeGb)} Go, {edition.ShownName}", edition.Edition.Source, ImageOf(job.Only), PatternOf(job.Only),
                    ("NtlDiskPath", job.Destination),
                    ("NtlWorkPath", disk),
                    ("NtlSizeMb", request.DiskSizeGb * 1024),
                    ("NtlFixed", request.FixedSizeDisk),
                    ("NtlRecoveryMb", request.RecoveryPartition ? 1024 : 0),
                    ("NtlRecoverySizeFile", null),
                    ("NtlIndex", edition.Edition.Index),
                    ("NtlAnswerFile", null),
                    ("NtlLog", layout.DismLogFile)),
            ],
            Finally = [remove],
        };
        yield return new PlanStep
        {
            Id = Prefix + "finish",
            Title = "Nettoyage",
            Phase = PlanPhase.Artifacts,
            ClosesScope = new ScopeClose(Scope),
            Actions = [Close(scripts), new DeletePathAction(temp) { Description = "Fichiers temporaires" }],
        };
    }

    private static List<PlanStep> IsoSteps(Job job, string media, WorkspaceLayout layout, IToolLocator tools, IPlanInputs inputs, List<ValidationIssue> issues)
    {
        var request = job.Request;
        var preset = new Preset { Name = WinPath.GetFileNameWithoutExtension(job.Destination) };
        preset.Output.IsoLabel = LabelOf(request);
        preset.Output.IsoBootMode = request.IsoBootMode;
        preset.Output.IsoNoPrompt = request.IsoNoPrompt;
        preset.Output.IsoBootCertificate = request.IsoBootCertificate;
        preset.Output.SplitImage = job.Format == InstallImageFormat.Swm;
        var context = new PlanContext(
            preset,
            new BuildRequest
            {
                SourcePath = media,
                SourceKind = SourceKind.MediaFolder,
                CopySourceToWorkspace = false,
                WorkspaceRoot = layout.Root,
                IsoOutputPath = job.Destination,
                KnownImages = job.Editions.Select(e => e.Image.Info).ToList(),
            },
            layout,
            SecretResolver.Basic,
            tools,
            inputs);
        var steps = MediaPlanner.CreateIso(context, refresh: false).ToList();
        issues.AddRange(context.Issues);
        return steps;
    }

    private static PsObject Describe(ConversionSource source, int number)
    {
        return new PsObject(
            ("Number", number),
            ("Path", WinPath.Normalize(source.Path)),
            ("Kind", source.Kind.ToString()),
            ("Image", source.Kind == ConversionSourceKind.VirtualDisk ? string.Empty : ImageOf(source)),
            ("Id", source.ImageId.ToString()),
            ("Count", source.Images.Count));
    }

    /// <summary>Image de la source : chemin complet, ou chemin dans l'ISO.</summary>
    private static string ImageOf(ConversionSource source) => source.Kind switch
    {
        ConversionSourceKind.Iso => WinPath.Combine("sources", source.MediaImage!),
        ConversionSourceKind.MediaFolder => WinPath.Combine(source.Path, "sources", source.MediaImage!),
        _ => WinPath.Normalize(source.Path),
    };

    /// <summary>Motif des parties suivantes d'un jeu .swm, ou null.</summary>
    private static string? PatternOf(ConversionSource source)
    {
        if (source.Format != InstallImageFormat.Swm)
        {
            return null;
        }

        var image = ImageOf(source);
        return image[..^WinPath.GetExtension(image).Length] + "*.swm";
    }

    private static PsObject Expected(ConvertedEdition edition)
    {
        var isDisk = edition.Image.Info.Architecture == ImageArchitecture.Unknown;
        return new PsObject(
            ("Name", edition.Name),
            ("DisplayName", edition.Changes[2]),
            ("Flags", edition.Changes[4]),
            ("Architecture", isDisk ? null : edition.Image.Info.Architecture switch { ImageArchitecture.X86 => 0, ImageArchitecture.Arm64 => 12, _ => 9 }),
            ("Build", edition.Image.Info.Build),
            ("Bytes", edition.Image.Info.SizeBytes > 0 ? edition.Image.Info.SizeBytes : null));
    }

    private static string Keyword(CompressionKind compression) => compression switch
    {
        CompressionKind.None => "none",
        CompressionKind.Fast => "fast",
        _ => "max",
    };

    /// <summary>Place du résultat, au plus bas : la part des éditions gardées dans la taille des sources.</summary>
    private static long Needs(Job job) => job.Editions.GroupBy(e => e.Edition.Source).Sum(group =>
    {
        var source = job.Request.Sources[group.Key];
        var all = source.Images.Sum(i => i.Info.SizeBytes);
        var kept = group.Select(e => e.Image).Distinct().Sum(i => i.Info.SizeBytes);
        return source.Kind == ConversionSourceKind.VirtualDisk || job.Format == InstallImageFormat.Esd ? 0 : all == 0 ? source.ImageBytes : (long)(source.ImageBytes * ((double)kept / all));
    });
}
