using Ntlike.Core.Dism;
using Ntlike.Core.Files;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.SecureBoot;
using Ntlike.Core.Security;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Media;

/// <summary>
/// Support d'installation : préparation de la source (espace de travail, ISO monté puis copié, dossier copié ou modifié
/// sur place) et création de l'ISO final (oscdimg de l'ADK, sinon IMAPI2 de Windows).
/// Planificateur pur : aucun accès disque hors de <see cref="PlanContext.Inputs"/> ; tout ce qui dépend du contenu du
/// support (fichiers de démarrage présents, certificat 2023, taille des fichiers) est décidé à l'exécution par les
/// scripts générés.
/// </summary>
public static class MediaPlanner
{
    /// <summary>Taille maximale d'un fichier sur FAT32 (4 Gio − 1 octet).</summary>
    public const long Fat32MaxFileSize = 4L * 1024 * 1024 * 1024 - 1;

    private static readonly string[] InstallImageNames = ["install.wim", "install.esd", "install.swm"];

    /// <summary>
    /// Première étape de tout plan : création de l'arborescence de l'espace de travail puis, selon la source, extraction
    /// de l'ISO (montage, copie miroir dans <c>Media</c>, démontage), copie du dossier de support ou vérification du
    /// dossier modifié sur place. Rien de plus pour un fichier WIM/ESD/SWM.
    /// </summary>
    public static IEnumerable<PlanStep> PrepareSource(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Target is not null)
        {
            return [];
        }

        var steps = new List<PlanStep> { WorkspaceStep(context) };
        var request = context.Request;
        if (string.IsNullOrWhiteSpace(request.SourcePath))
        {
            context.AddIssue(IssueSeverity.Error, MediaIssues.SourceMissing,
                "Aucune source : choisissez un ISO, un dossier de support Windows ou un fichier WIM, ESD ou SWM.");
            return steps;
        }

        if (request.ExistingMountDirectory is not null)
        {
            if (context.MediaRoot is not null)
            {
                context.AddIssue(IssueSeverity.Info, MediaIssues.MediaReused,
                    "Une édition est déjà montée : le support est utilisé tel quel, sans extraction ni copie.",
                    detail: $"Montage : {request.ExistingMountDirectory}. Support : {context.MediaRoot}.");
            }

            return steps;
        }

        switch (context.SourceKind)
        {
            case SourceKind.Iso:
                AddIsoExtraction(context, steps);
                break;
            case SourceKind.MediaFolder:
                AddMediaFolder(context, steps);
                break;
        }

        return steps;
    }

    /// <summary>
    /// Création de l'ISO (<c>Output.CreateIso</c> ou <see cref="BuildRequest.IsoOutputPath"/>) : mise à jour facultative des
    /// fichiers de démarrage « Windows UEFI CA 2023 » depuis boot.wim, puis création par oscdimg (commande BIOS + UEFI de
    /// Microsoft) ou, sans ADK, par IMAPI2. Les fichiers d'amorçage sont choisis à l'exécution parmi des candidats
    /// calculés ici (<see cref="IsoBootFiles.Candidates"/>).
    /// </summary>
    public static IEnumerable<PlanStep> CreateIso(PlanContext context) => CreateIso(context, refresh: true);

    /// <param name="context">Contexte.</param>
    /// <param name="refresh">Avec le certificat 2011, reprendre aussi dans boot.wim le chargeur que les mises à jour y ont apporté (montage, donc administrateur).</param>
    internal static IEnumerable<PlanStep> CreateIso(PlanContext context, bool refresh)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Target is not null)
        {
            return [];
        }

        var output = context.Preset.Output;
        var requested = !string.IsNullOrWhiteSpace(context.Request.IsoOutputPath);
        if (!output.CreateIso && !requested)
        {
            return [];
        }

        // ISO demandé pour cette construction : une impossibilité est une erreur ; option du preset : un avertissement.
        var blocking = requested ? IssueSeverity.Error : IssueSeverity.Warning;
        if (context.Request.ExistingMountDirectory is not null)
        {
            context.AddIssue(blocking, MediaIssues.IsoWithMountedImage,
                "Une édition reste montée : l'ISO n'est pas créé. Démontez-la puis relancez.",
                "output.createIso",
                detail: $"Dossier de montage : {context.Request.ExistingMountDirectory}.");
            return [];
        }

        if (context.MediaRoot is null)
        {
            context.AddIssue(blocking, MediaIssues.IsoWithoutMedia,
                $"Pas d'ISO possible : {ShortText.Cut(WinPath.GetFileName(context.Request.SourcePath))} n'est pas un support Windows complet.",
                "output.createIso",
                detail: "Utilisez un ISO ou un dossier de support.");
            return [];
        }

        var resolution = IsoOutputPath.Resolve(context);
        if (!resolution.IsValid)
        {
            context.AddIssue(IssueSeverity.Error, MediaIssues.InvalidOutputPath,
                $"Chemin de l'ISO non valide : {resolution.Error}.", "output.isoPath");
            return [];
        }

        var isoPath = resolution.Path!;
        var mediaRoot = WinPath.TrimTrailingSeparator(WinPath.Normalize(context.MediaRoot));
        var outputPath = WinPath.ComparisonPath(isoPath);
        if (WinPath.IsUnder(outputPath, WinPath.ComparisonPath(mediaRoot)))
        {
            context.AddIssue(IssueSeverity.Error, MediaIssues.OutputInsideMedia,
                "L'ISO serait créé dans le support lui-même : choisissez un autre dossier.", "output.isoPath", detail: $"ISO : {isoPath}. Support : {mediaRoot}.");
            return [];
        }

        if (context.SourceKind == SourceKind.Iso && WinPath.EqualsPath(outputPath, WinPath.ComparisonPath(context.Request.SourcePath.Trim())))
        {
            context.AddIssue(IssueSeverity.Error, MediaIssues.OutputIsSource,
                "L'ISO créé remplacerait l'ISO source : choisissez un autre nom.", "output.isoPath", detail: $"Fichier : {isoPath}.");
            return [];
        }

        var label = ResolveLabel(context);
        var settings = ResolveBootSettings(context);
        var oscdimg = string.IsNullOrWhiteSpace(context.Tools.OscdimgPath) ? null : context.Tools.OscdimgPath.Trim();
        var imapiLabel = IsoVolumeLabel.ForImapi(label);
        if (oscdimg is null)
        {
            context.Warn(MediaIssues.ImapiFallback,
                "oscdimg est absent : l'ISO sera créé par Windows (IMAPI2), plus lentement.",
                detail: "Il fait partie de l'ADK (« Outils de déploiement ») et évite d'écrire deux fois les fichiers identiques.");
            if (!string.Equals(imapiLabel, label, StringComparison.Ordinal))
            {
                context.Warn(MediaIssues.ImapiLabelAdjusted,
                    $"Étiquette « {label} » adaptée pour IMAPI2 (15 caractères, sans « - ») : « {imapiLabel} ».", "output.isoLabel");
            }
        }

        CheckFat32(context);

        var steps = new List<PlanStep>();
        if (refresh || settings.Certificate != IsoBootCertificate.Pca2011)
        {
            steps.Add(VerifyBootMountStep(context));
            steps.Add(BootFiles2023Step(context, mediaRoot, settings.Certificate));
        }
        else
        {
            steps.Add(new PlanStep
            {
                Id = context.StepId("iso.loader"),
                Title = "Fichiers de démarrage 2011 (depuis boot.wim)",
                Phase = PlanPhase.Iso,
                Actions = [new Restore2011LoaderAction(mediaRoot)],
            });
        }

        steps.Add(CreateIsoStep(context, mediaRoot, isoPath, label, imapiLabel, settings, oscdimg));
        steps.Add(new PlanStep
        {
            Id = context.StepId("iso.secureboot"),
            Title = "Signature des fichiers de démarrage de l'ISO",
            Phase = PlanPhase.Iso,
            Actions = [new VerifyBootFilesAction(isoPath, WinPath.GetFileName(isoPath), settings.Certificate)],
        });
        return steps;
    }

    /// <summary>
    /// Plan autonome de création d'un ISO à partir d'un dossier de support déjà préparé (commande « Créer l'ISO » de
    /// l'interface ou de la ligne de commande) : espace de travail, vérification du dossier (modifié sur place par la mise
    /// à jour des fichiers de démarrage 2023), puis création de l'ISO selon <c>preset.Output</c>.
    /// </summary>
    /// <param name="isoOutputPath">ISO à créer ; null = <c>Output.IsoPath</c>, sinon <c>{output}\&lt;preset&gt;.iso</c>.</param>
    public static BuildPlan BuildIsoPlan(
        Preset preset,
        string mediaFolder,
        string? isoOutputPath = null,
        string workspaceRoot = @"C:\NTLike",
        IToolLocator? tools = null,
        IPlanInputs? inputs = null,
        IReadOnlyList<WimImageInfo>? knownImages = null)
    {
        ArgumentNullException.ThrowIfNull(preset);
        ArgumentException.ThrowIfNullOrWhiteSpace(mediaFolder);
        var request = new BuildRequest
        {
            SourcePath = mediaFolder,
            SourceKind = SourceKind.MediaFolder,
            CopySourceToWorkspace = false,
            WorkspaceRoot = workspaceRoot,
            KnownImages = knownImages?.ToList() ?? [],
            // L'ISO est toujours demandé : chemin explicite, sinon celui du preset, sinon le nom par défaut.
            IsoOutputPath = FirstNonEmpty(isoOutputPath, preset.Output.IsoPath)
                ?? @"{output}\" + IsoOutputPath.DefaultFileName(preset.Name),
        };
        var layout = new WorkspaceLayout(workspaceRoot);
        var context = new PlanContext(preset, request, layout, SecretResolver.Basic, tools, inputs);
        var plan = new BuildPlan
        {
            Title = $"NTLike — ISO de {preset.Name}",
            PresetName = preset.Name,
            Layout = layout,
            CreatedAt = context.Timestamp,
        };
        plan.Steps.AddRange(PrepareSource(context));
        plan.Steps.AddRange(CreateIso(context, refresh: false));
        plan.Issues.AddRange(context.Issues);
        return plan;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Préparation de la source
    // ---------------------------------------------------------------------------------------------------------------

    private static PlanStep WorkspaceStep(PlanContext context)
    {
        var layout = context.Layout;
        (string Path, string Description)[] directories =
        [
            (layout.MediaDirectory, "Support Windows extrait (racine de l'ISO)"),
            (layout.MountDirectoryFor(ImageTargetKind.Install), "Montage des éditions d'install.wim"),
            (layout.MountDirectoryFor(ImageTargetKind.WinRE), "Montage de Winre.wim"),
            (layout.MountDirectoryFor(ImageTargetKind.BootWinPE), "Montage de boot.wim"),
            (layout.MountDirectoryFor(ImageTargetKind.Kit), "Montage de l'image du kit de déploiement"),
            (layout.ScratchDirectory, "Dossier temporaire de DISM (/ScratchDir)"),
            (layout.TempDirectory, "Fichiers temporaires de NTLike"),
            (layout.LogDirectory, "Journaux"),
            (layout.OutputDirectory, "Fichiers produits (ISO, artefacts de déploiement)"),
        ];
        return new PlanStep
        {
            Id = context.StepId("workspace"),
            Title = $"Création de l'espace de travail {layout.Root}",
            Phase = PlanPhase.Prepare,
            Actions = directories.Select(d => (PlanAction)new CreateDirectoryAction(d.Path) { Description = d.Description }).ToList(),
        };
    }

    private static void AddIsoExtraction(PlanContext context, List<PlanStep> steps)
    {
        var iso = WinPath.Normalize(context.Request.SourcePath.Trim());
        var media = context.Layout.MediaDirectory;
        if (!WinPath.IsRooted(iso))
        {
            context.AddIssue(IssueSeverity.Error, MediaIssues.SourcePathNotRooted,
                $"Chemin absolu attendu pour l'ISO source : {ShortText.Path(iso, 70)}");
            return;
        }

        if (WinPath.IsUnder(WinPath.ComparisonPath(iso), WinPath.ComparisonPath(media)))
        {
            context.AddIssue(IssueSeverity.Error, MediaIssues.IsoInsideWorkspaceMedia,
                $"L'ISO source est dans le dossier que son contenu remplacera : déplacez-le.",
                detail: $"ISO : {iso}. Dossier : {media}.");
            return;
        }

        if (context.Inputs.IsAvailable && !context.Inputs.FileExists(iso))
        {
            context.AddIssue(IssueSeverity.Error, MediaIssues.IsoSourceNotFound, $"ISO source introuvable : {ShortText.Path(iso, 80)}");
        }

        steps.Add(new PlanStep
        {
            Id = context.StepId("media.extract"),
            Title = $"Extraction de l'ISO {WinPath.GetFileName(iso)} dans l'espace de travail",
            Phase = PlanPhase.Prepare,
            IsLongRunning = true,
            DiskSpace = [new DiskSpaceNeed(context.Layout.MediaDirectory, DiskSpaceNeed.Media)],
            Actions =
            [
                MediaScripts.Create(
                    $"Montage de {iso}, copie miroir dans {media}, démontage et vérification du support",
                    "extraction de l'ISO source dans l'espace de travail",
                    "ExtractIso.ps1",
                    ("NtlIsoPath", iso),
                    ("NtlMedia", media),
                    ("NtlStagingIso", context.TempPath("source.iso"))) with { Effect = new ReplacedFolderEffect(media) },
            ],
        });
    }

    private static void AddMediaFolder(PlanContext context, List<PlanStep> steps)
    {
        var source = WinPath.TrimTrailingSeparator(WinPath.Normalize(context.Request.SourcePath.Trim()));
        var media = context.Layout.MediaDirectory;
        if (!WinPath.IsRooted(source))
        {
            context.AddIssue(IssueSeverity.Error, MediaIssues.SourcePathNotRooted,
                $"Chemin absolu attendu pour le dossier de support : {ShortText.Path(source, 60)}");
            return;
        }

        CheckMediaFolderInputs(context, source);
        if (!context.Request.CopySourceToWorkspace)
        {
            context.AddIssue(IssueSeverity.Info, MediaIssues.MediaFolderInPlace,
                $"Le dossier de support est modifié sur place : {ShortText.Path(source, 60)}");
            steps.Add(VerifyStep(context, source));
            return;
        }

        var sourcePath = WinPath.ComparisonPath(source);
        var mediaPath = WinPath.ComparisonPath(media);
        if (WinPath.EqualsPath(sourcePath, mediaPath))
        {
            context.AddIssue(IssueSeverity.Info, MediaIssues.SourceIsWorkspaceMedia,
                "La source est déjà dans l'espace de travail : elle est utilisée sur place.",
                detail: $"Dossier : {media}.");
            steps.Add(VerifyStep(context, source));
            return;
        }

        if (WinPath.IsUnder(sourcePath, mediaPath) || WinPath.IsUnder(mediaPath, sourcePath))
        {
            context.AddIssue(IssueSeverity.Error, MediaIssues.SourceOverlapsWorkspace,
                "Le dossier de support et l'espace de travail se recouvrent : la copie est impossible.",
                detail: $"Support : {source}. Copie : {media}. Choisissez un autre espace de travail ou désactivez la copie.");
            return;
        }

        steps.Add(new PlanStep
        {
            Id = context.StepId("media.copy"),
            Title = $"Copie du support {source} dans l'espace de travail",
            Phase = PlanPhase.Prepare,
            IsLongRunning = true,
            DiskSpace = [new DiskSpaceNeed(media, DiskSpaceNeed.Media)],
            Actions =
            [
                MediaScripts.Create(
                    $"Copie miroir de {source} dans {media} (robocopy) et vérification du support",
                    "copie du dossier de support dans l'espace de travail",
                    "CopyMediaFolder.ps1",
                    ("NtlSource", source),
                    ("NtlMedia", media)) with { Effect = new ReplacedFolderEffect(media) },
            ],
        });
    }

    private static PlanStep VerifyStep(PlanContext context, string media) => new()
    {
        Id = context.StepId("media.verify"),
        Title = $"Vérification du support {media}",
        Phase = PlanPhase.Prepare,
        Actions =
        [
            MediaScripts.Create(
                $"Vérification de {media} (sources\\install.*) et retrait de l'attribut lecture seule",
                "vérification du dossier de support modifié sur place",
                "VerifyMedia.ps1",
                ("NtlMedia", media)),
        ],
    };

    private static void CheckMediaFolderInputs(PlanContext context, string source)
    {
        var inputs = context.Inputs;
        if (!inputs.IsAvailable)
        {
            return;
        }

        if (!inputs.DirectoryExists(source))
        {
            context.AddIssue(IssueSeverity.Error, MediaIssues.MediaFolderNotFound, $"Dossier de support introuvable : {ShortText.Path(source, 80)}");
            return;
        }

        var sources = WinPath.Combine(source, "sources");
        var images = InstallImageNames.Where(n => inputs.FileExists(WinPath.Combine(sources, n))).ToList();
        if (images.Count == 0)
        {
            context.AddIssue(IssueSeverity.Error, MediaIssues.InstallImageMissing,
                $"{ShortText.Path(source, 60)} n'est pas un support Windows.",
                detail: $"Ni install.wim, ni install.esd, ni install.swm dans {sources}.");
        }
        else if (images.Count > 1)
        {
            context.Warn(MediaIssues.SeveralInstallImages,
                $"Le support contient plusieurs images d'installation ({string.Join(", ", images)}) : gardez-en une.",
                detail: $"Dossier : {sources}.");
        }

        if (!inputs.FileExists(WinPath.Combine(sources, "boot.wim")))
        {
            context.Warn(MediaIssues.BootImageMissing,
                "Le support n'a pas de boot.wim : il ne pourra pas démarrer, ni l'ISO.",
                detail: $"Dossier : {sources}.");
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Création de l'ISO
    // ---------------------------------------------------------------------------------------------------------------

    private static string ResolveLabel(PlanContext context)
    {
        var raw = context.Preset.Output.IsoLabel;
        var label = IsoVolumeLabel.Sanitize(raw?.Trim());
        if (!string.Equals(label, raw, StringComparison.Ordinal))
        {
            var problem = IsoVolumeLabel.Validate(raw) ?? "espaces en début ou en fin";
            context.Warn(MediaIssues.InvalidLabel,
                $"Étiquette {ShortText.Quote(raw, 34)} remplacée par {ShortText.Quote(label, 34)}.", "output.isoLabel", detail: $"Refusée par oscdimg : {problem}.");
        }

        return label;
    }

    private static IsoBootSettings ResolveBootSettings(PlanContext context)
    {
        var output = context.Preset.Output;
        var mode = output.IsoBootMode;
        if (mode == IsoBootMode.BiosAndUefi && KnownArchitecture(context) == ImageArchitecture.Arm64)
        {
            mode = IsoBootMode.UefiOnly;
            context.AddIssue(IssueSeverity.Info, MediaIssues.Arm64UefiOnly,
                "Support ARM64 : l'ISO est amorçable en UEFI uniquement (pas de démarrage BIOS sur ARM64).", "output.isoBootMode");
        }

        switch (output.IsoBootCertificate)
        {
            case IsoBootCertificate.Auto:
                context.AddIssue(IssueSeverity.Info, MediaIssues.Uefi2023Auto,
                    "Démarrage UEFI : fichiers « Windows UEFI CA 2023 » si boot.wim les contient, sinon PCA 2011.",
                    "output.isoBootCertificate",
                    detail: "Un appareil sans ce certificat refuse un ISO 2023 en Secure Boot : choisissez alors PCA 2011.");
                break;
            case IsoBootCertificate.Both:
                context.AddIssue(IssueSeverity.Info, SecureBootIssues.BothLoaders,
                    "L'ISO démarre avec le chargeur 2023 ; celui de 2011 y est aussi, pour une clé USB.",
                    "output.isoBootCertificate",
                    detail: @"Une ISO n'a qu'un chargeur UEFI. Sur la clé faite avec elle, le micrologiciel peut ouvrir efi\boot2011\bootx64.efi.");
                break;
            case IsoBootCertificate.UefiCa2023:
                context.Warn(MediaIssues.Uefi2023Forced,
                    "Sans les fichiers « Windows UEFI CA 2023 » dans boot.wim, la création de l'ISO échouera.",
                    "output.isoBootCertificate",
                    detail: "Un appareil sans ce certificat refusera cet ISO en Secure Boot.");
                break;
        }

        return new IsoBootSettings(mode, output.IsoNoPrompt, output.IsoBootCertificate);
    }

    private static ImageArchitecture KnownArchitecture(PlanContext context) =>
        context.Request.KnownImages.Select(i => i.Architecture).FirstOrDefault(a => a != ImageArchitecture.Unknown);

    private static void CheckFat32(PlanContext context)
    {
        var output = context.Preset.Output;
        if (output.SplitImage || output.Compression == CompressionKind.Recovery
            || context.SourceKind != SourceKind.MediaFolder || !context.Inputs.IsAvailable)
        {
            return;
        }

        var source = WinPath.TrimTrailingSeparator(WinPath.Normalize(context.Request.SourcePath.Trim()));
        var installWim = WinPath.Combine(source, "sources", "install.wim");
        if (context.Inputs.GetFileSize(installWim) is long size && size > Fat32MaxFileSize)
        {
            context.Warn(MediaIssues.Fat32Limit,
                $"install.wim dépasse 4 Go ({FrenchFormat.Gigabytes(size)}) : découpez-le pour une clé USB en FAT32.",
                "output.splitImage",
                detail: $"L'ISO reste valide. Fichier : {installWim}.");
        }
    }

    /// <summary>
    /// Vérification du dossier de montage de boot.wim, dans une étape à part : une autre image restée montée dans ce dossier
    /// arrête le plan avant <see cref="BootFiles2023Step"/>, dont le démontage final perdrait les modifications de cette image.
    /// </summary>
    private static PlanStep VerifyBootMountStep(PlanContext context)
    {
        var mount = context.Layout.MountDirectoryFor(ImageTargetKind.BootWinPE);
        return new PlanStep
        {
            Id = context.StepId("iso.bootfiles.verify"),
            Title = $"Vérification du dossier de montage {mount}",
            Phase = PlanPhase.Iso,
            Actions =
            [
                MediaScripts.Create(
                    $"Vérification de {mount} : aucune autre image ne doit y être montée",
                    "vérification du dossier de montage de boot.wim",
                    "VerifyBootMount.ps1",
                    ("NtlBootMount", mount)),
            ],
        };
    }

    private static PlanStep BootFiles2023Step(PlanContext context, string mediaRoot, IsoBootCertificate choice)
    {
        var required = choice == IsoBootCertificate.UefiCa2023;
        var bootWim = WinPath.Combine(mediaRoot, "sources", "boot.wim");
        var mount = context.Layout.MountDirectoryFor(ImageTargetKind.BootWinPE);
        return new PlanStep
        {
            Id = context.StepId("iso.bootfiles"),
            Title = choice == IsoBootCertificate.Pca2011 ? "Fichiers de démarrage 2011 (depuis boot.wim)" : "Fichiers de démarrage « Windows UEFI CA 2023 » (depuis boot.wim)",
            Phase = PlanPhase.Iso,
            IsLongRunning = true,
            Actions =
            [
                new CreateDirectoryAction(mount) { Description = "Dossier de montage de boot.wim" },
                DismCommand.Create(context, DismArgs.MountImage(bootWim, 1, mount, readOnly: true),
                        "Montage de boot.wim (index 1) en lecture seule")
                    with { AllowFailure = !required },
                MediaScripts.Create(
                    choice == IsoBootCertificate.Pca2011
                        ? "Copie du gestionnaire de démarrage 2011 de boot.wim dans le support"
                        : required
                        ? "Copie des fichiers de démarrage « Windows UEFI CA 2023 » de boot.wim dans le support (obligatoire)"
                        : "Copie des fichiers de démarrage « Windows UEFI CA 2023 » de boot.wim dans le support, s'ils existent",
                    "fichiers de démarrage UEFI",
                    "UpdateBootFiles2023.ps1",
                    ("NtlMedia", mediaRoot),
                    ("NtlBootMount", mount),
                    ("NtlChoice", choice.ToString()),
                    ("NtlLoaderName", DefaultLoaderName(KnownArchitecture(context)))),
            ],
            Finally =
            [
                DismCommand.Create(context, DismArgs.UnmountImage(mount, commit: false), "Démontage de boot.wim (sans enregistrer)")
                    with { AllowFailure = true },
            ],
        };
    }

    private static PlanStep CreateIsoStep(
        PlanContext context,
        string mediaRoot,
        string isoPath,
        string label,
        string imapiLabel,
        IsoBootSettings settings,
        string? oscdimg)
    {
        var candidates = IsoBootFiles.Candidates(mediaRoot, settings);
        var values = candidates.Select(c => new PsObject(
            ("Certificate", c.Certificate.ToString()),
            ("BootMode", c.BootMode.ToString()),
            ("BiosBootFile", c.BiosBootFile),
            ("UefiBootFile", c.UefiBootFile),
            ("Arguments", OscdimgCommandLine.BuildPrefix(mediaRoot, label, c.BiosBootFile, c.UefiBootFile)),
            ("Notes", c.Notes))).ToList();
        var mode = settings.Mode == IsoBootMode.BiosAndUefi ? "BIOS et UEFI" : "UEFI";
        var tool = oscdimg is null ? "IMAPI2" : "oscdimg";

        // Nom fixe : le reste d'une création interrompue est remplacé par la suivante. Extension .iso gardée pour oscdimg.
        var partial = isoPath + ".partial.iso";
        return new PlanStep
        {
            Id = context.StepId("iso.create"),
            Title = $"Création de l'ISO {WinPath.GetFileName(isoPath)}",
            Phase = PlanPhase.Iso,
            IsLongRunning = true,
            DiskSpace = [new DiskSpaceNeed(isoPath, DiskSpaceNeed.Media)],
            Actions =
            [
                new CreateDirectoryAction(WinPath.GetDirectoryName(isoPath) ?? context.Layout.OutputDirectory)
                {
                    Description = "Dossier de l'ISO",
                },
                MediaScripts.Create(
                    $"Création de {isoPath} avec {tool} (amorçage {mode}, étiquette {(oscdimg is null ? imapiLabel : label)})",
                    "création de l'ISO amorçable",
                    "CreateIso.ps1",
                    ("NtlMedia", mediaRoot),
                    ("NtlIsoPath", isoPath),
                    ("NtlPartialIso", partial),
                    ("NtlSourceIso", context.SourceKind == SourceKind.Iso ? context.Request.SourcePath.Trim() : string.Empty),
                    ("NtlOscdimg", oscdimg ?? string.Empty),
                    ("NtlLabel", label),
                    ("NtlImapiLabel", imapiLabel),
                    ("NtlSplitImage", context.Preset.Output.SplitImage),
                    ("NtlCandidates", values)) with { Reads = [mediaRoot] },
            ],
            Finally = [new DeletePathAction(partial) { Recurse = false, Description = "ISO incomplet" }],
        };
    }

    private static string? FirstNonEmpty(params string?[] values) => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));

    private static string DefaultLoaderName(ImageArchitecture architecture) => architecture switch
    {
        ImageArchitecture.Arm64 => "bootaa64.efi",
        ImageArchitecture.X86 => "bootia32.efi",
        _ => "bootx64.efi",
    };
}
