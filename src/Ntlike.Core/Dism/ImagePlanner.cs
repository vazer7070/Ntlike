using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Ntlike.Core.Catalog;
using Ntlike.Core.Files;
using Ntlike.Core.Imaging;
using Ntlike.Core.Languages.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Dism;

/// <summary>Format du fichier d'installation final.</summary>
public enum InstallImageFormat
{
    /// <summary>install.wim (compression LZX ou celle choisie).</summary>
    Wim,

    /// <summary>install.esd (compression « recovery », non montable).</summary>
    Esd,

    /// <summary>install.swm, install2.swm… (fichiers découpés).</summary>
    Swm,
}

/// <summary>Édition de l'image finale.</summary>
/// <param name="SourceIndex">Index dans l'image source (celui des presets et de la demande).</param>
/// <param name="FinalIndex">Index dans l'image finale (différent si des éditions ont été supprimées).</param>
/// <param name="Name">Nom final (renommage, sinon nom connu), ou null s'il est inconnu.</param>
public sealed record FinalEdition(int SourceIndex, int FinalIndex, string? Name);

/// <summary>Image d'installation produite par <see cref="ImagePlanner.FinalizeInstallImage"/>.</summary>
/// <param name="Path">Fichier final (install.wim, install.esd ou premier fichier .swm).</param>
/// <param name="Format">Format final.</param>
/// <param name="Editions">Éditions de l'image finale, par index final croissant.</param>
public sealed record FinalInstallImage(string Path, InstallImageFormat Format, IReadOnlyList<FinalEdition> Editions)
{
    /// <summary>Image servie pendant la construction (avant export, compression ou découpage).</summary>
    public string WorkingImagePath { get; init; } = string.Empty;

    /// <summary>Faux si seules les éditions traitées sont connues (informations de l'image absentes de la demande).</summary>
    public bool EditionsComplete { get; init; }

    /// <summary>Toutes les éditions de la source sont conservées (pas de suppression des éditions non traitées).</summary>
    public bool KeepsAllEditions { get; init; }

    /// <summary>La finalisation est ignorée : l'image reste montée (<see cref="BuildRequest.ExistingMountDirectory"/>).</summary>
    public bool Skipped { get; init; }

    /// <summary>Des éditions changent d'index (suppression des éditions non traitées).</summary>
    public bool IsRenumbered => Editions.Any(e => e.SourceIndex != e.FinalIndex);

    /// <summary>Index final d'une édition source, ou null si elle est supprimée (ou inconnue).</summary>
    public int? FinalIndexOf(int sourceIndex) =>
        Editions.FirstOrDefault(e => e.SourceIndex == sourceIndex)?.FinalIndex ?? (KeepsAllEditions && !EditionsComplete ? sourceIndex : null);
}

/// <summary>
/// Étapes de gestion d'image : préparation d'install.wim (conversion ESD/SWM), montage/démontage (portées),
/// paramètres internationaux et associations, finalisation (renommage, suppression d'éditions, reconstruction, découpage)
/// et reconstruction de boot.wim. Planificateur pur : aucun accès au disque ni au système ; les vérifications qui
/// dépendent de l'état réel (format du support, dossier de montage vide, volume NTFS…) sont faites à l'exécution par
/// des scripts Windows PowerShell 5.1 (<c>Templates/Dism</c>).
/// </summary>
public static partial class ImagePlanner
{
    private const string WinReWorkName = "winre";

    private static readonly ConcurrentDictionary<string, string> TemplateCache = new(StringComparer.OrdinalIgnoreCase);

    // ===================================================================================================
    // Préparation
    // ===================================================================================================

    /// <summary>
    /// Avant les éditions : dossiers de travail, nettoyage des points de montage orphelins, puis préparation de
    /// l'image d'installation — support (ISO, dossier) : install.esd ou install*.swm converti à l'exécution en
    /// install.wim ; fichier .esd/.swm : conversion vers <c>Output\&lt;nom&gt;.wim</c> (qui devient
    /// <see cref="PlanContext.InstallImagePath"/>) ; fichier .wim : servi sur place. Avec une copie de travail nommée
    /// (<see cref="BuildRequest.WorkingImagePath"/>), le fichier y est converti, ou copié pour un .wim, et la source n'est pas écrite.
    /// </summary>
    public static IEnumerable<PlanStep> PrepareInstallImage(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var request = context.Request;
        var layout = context.Layout;
        ValidateEditions(context);
        CheckDismVersion(context);

        // Winre.wim traité d'une construction interrompue : il ne doit pas servir si celui de l'édition est absent cette fois.
        var staleWinRE = context.Preset.BootImage?.ServiceWinRE == true
            ? WinREGroup.Create(request, context.Preset.Updates).Where(g => g.IsShared).Select(g => WinPath.GetDirectoryName(SharedWinRE(context, g))!)
            : [];
        var steps = new List<PlanStep>
        {
            new()
            {
                Id = context.StepId("dism.workspace"),
                Title = "Préparation de l'espace de travail DISM",
                Phase = PlanPhase.Prepare,
                Actions =
                [
                    new CreateDirectoryAction(layout.LogDirectory) { Description = "Dossier des journaux" },
                    new CreateDirectoryAction(layout.ScratchDirectory) { Description = "Dossier temporaire de DISM (/ScratchDir)" },
                    new CreateDirectoryAction(layout.TempDirectory) { Description = "Dossier temporaire de NTLike" },
                    new CreateDirectoryAction(layout.MountDirectory) { Description = "Dossier des montages" },
                    .. staleWinRE.Select(d => new DeletePathAction(d) { Description = "Ancienne copie de Winre.wim" }),
                    .. RecoverySizeFile(context) is { } size ? [new DeletePathAction(size) { Description = "Ancienne taille de la partition de récupération" }] : (DeletePathAction[])[],
                ],
            },
        };

        // Image déjà montée par l'utilisateur : ni nettoyage des points de montage ni préparation de l'image.
        if (request.ExistingMountDirectory is not null)
        {
            return steps;
        }

        // Points de montage orphelins (interruption précédente) : facultatif, un échec n'empêche pas la suite.
        steps.Add(new PlanStep
        {
            Id = context.StepId("dism.cleanup"),
            Title = "Nettoyage des points de montage DISM orphelins",
            Phase = PlanPhase.Prepare,
            OnFailure = FailurePolicy.Continue,
            Actions =
            [
                DismCommand.Create(context, DismArgs.CleanupMountpoints(), "Nettoyage des points de montage DISM orphelins (/Cleanup-Mountpoints)")
                    with { AllowFailure = true },
            ],
        });

        var working = WorkingInstallImage(context);
        switch (context.SourceKind)
        {
            case SourceKind.Iso:
            case SourceKind.MediaFolder:
                // Dossier de support modifié sur place : signalé par MediaPlanner (NTL-MEDIA-004).
                steps.Add(PrepareMediaStep(context));
                break;
            case SourceKind.Esd:
            case SourceKind.Swm:
                steps.Add(ConvertSourceStep(context, working));
                AddIssueOnce(context, IssueSeverity.Info, "NTL-DISM-005",
                    $"{WinPath.GetFileName(request.SourcePath)} est converti en {ShortText.Path(working)} ; la source n'est pas modifiée.");
                break;
            case SourceKind.Wim when NamedWorkingImage(context) is not null:
                steps.Add(CopySourceStep(context, working));
                AddIssueOnce(context, IssueSeverity.Info, "NTL-DISM-005",
                    $"{WinPath.GetFileName(request.SourcePath)} est copié en {ShortText.Path(working)} ; la source n'est pas modifiée.");
                break;
            default:
                AddIssueOnce(context, IssueSeverity.Info, "NTL-DISM-006",
                    $"Le fichier {working} est modifié sur place.");
                break;
        }

        context.InstallImagePath = working;
        return steps;
    }

    private static void ValidateEditions(PlanContext context)
    {
        var request = context.Request;
        var known = request.KnownImages.Select(i => i.Index).Where(i => i > 0).Distinct().Order().ToList();
        var requested = request.Indexes.Distinct().ToList();
        foreach (var index in requested)
        {
            if (index < 1)
            {
                AddIssueOnce(context, IssueSeverity.Error, "NTL-DISM-003",
                    $"Index d'édition invalide : {index} (les éditions sont numérotées à partir de 1).");
            }
            else if (known.Count > 0 && !known.Contains(index))
            {
                AddIssueOnce(context, IssueSeverity.Error, "NTL-DISM-001",
                    $"L'édition {index} n'existe pas dans l'image source.", detail: $"Éditions disponibles : {string.Join(", ", known)}.");
            }
        }

        if (requested.Count == 0 && known.Count == 0 && request.ExistingMountDirectory is null)
        {
            AddIssueOnce(context, IssueSeverity.Info, "NTL-DISM-002",
                "Éditions de l'image inconnues : seule l'édition 1 sera traitée.");
        }

        if (request.ExistingMountDirectory is not null && requested.Count > 1)
        {
            AddIssueOnce(context, IssueSeverity.Warning, "NTL-DISM-004",
                $"Une image déjà montée est utilisée : seule l'édition {requested[0]} est traitée.");
        }
    }

    /// <summary>
    /// Avertit si une édition traitée est plus récente que ce que le dism.exe retenu prend en charge (versions connues
    /// seulement ; les versions livrées par paquet d'activation sont ramenées à leur build de base).
    /// </summary>
    private static void CheckDismVersion(PlanContext context)
    {
        var dism = context.Tools.DismVersion;
        var unsupported = PlanBuilder.ResolveEditions(context.Request)
            .Select(e => (e.Index, Build: DismCompatibility.BuildOf(e.Info)))
            .Where(e => DismCompatibility.Supports(dism, e.Build) == false)
            .OrderByDescending(e => e.Build)
            .ToList();
        if (dism is null || unsupported.Count == 0)
        {
            return;
        }

        var build = unsupported[0].Build!.Value;
        var baseBuild = DismCompatibility.ServicingBaseBuild(build);
        AddIssueOnce(context, IssueSeverity.Warning, "NTL-DISM-035",
            $"DISM {dism} est plus ancien que l'image (build {build.ToString(CultureInfo.InvariantCulture)}).",
            detail: $"Mises à jour, fonctionnalités et pilotes peuvent échouer ou abîmer l'image. Installez l'ADK de la build {baseBuild.ToString(CultureInfo.InvariantCulture)} ou plus récent. "
                + $"DISM utilisé : {context.Tools.DismPath}.");
    }

    private static PlanStep PrepareMediaStep(PlanContext context)
    {
        var sources = MediaSourcesDirectory(context);
        var work = GlobalTemp(context, "install-convert.wim");
        return new PlanStep
        {
            Id = context.StepId("install.prepare"),
            Title = "Préparation de install.wim (conversion de install.esd ou install.swm si nécessaire)",
            Phase = PlanPhase.Prepare,
            IsLongRunning = true,
            Actions =
            [
                DismScript(
                    context,
                    "Détection de l'image d'installation du support et conversion en install.wim",
                    "préparation de l'image d'installation du support",
                    Template("PrepareMedia.ps1"),
                    ("NtlSources", sources),
                    ("NtlWim", WinPath.Combine(sources, "install.wim")),
                    ("NtlEsd", WinPath.Combine(sources, "install.esd")),
                    ("NtlSwm", WinPath.Combine(sources, "install.swm")),
                    ("NtlSwmPattern", WinPath.Combine(sources, "install*.swm")),
                    ("NtlSwmFilter", "install*.swm"),
                    ("NtlWorkFile", work)),
            ],
            Finally = [new DeletePathAction(work) { Description = "Suppression de la conversion inachevée", Recurse = false }],
        };
    }

    /// <summary>Un .wim est déjà modifiable : une copie suffit, sans la recompression d'un export.</summary>
    private static PlanStep CopySourceStep(PlanContext context, string destination)
    {
        var source = WinPath.Normalize(context.Request.SourcePath);
        return new PlanStep
        {
            Id = context.StepId("install.copy"),
            Title = $"Copie de {WinPath.GetFileName(source)} dans l'espace de travail",
            Phase = PlanPhase.Prepare,
            IsLongRunning = true,
            DiskSpace = [new DiskSpaceNeed(destination, DiskSpaceNeed.Export)],
            Actions =
            [
                new CreateDirectoryAction(WinPath.GetDirectoryName(destination) ?? context.Layout.TempDirectory) { Description = "Dossier de la copie de travail" },
                new CopyAction(source, destination) { Description = $"Copie de {WinPath.GetFileName(source)} vers {destination}" },
            ],
        };
    }

    private static PlanStep ConvertSourceStep(PlanContext context, string destination)
    {
        var source = WinPath.Normalize(context.Request.SourcePath);
        var work = GlobalTemp(context, "install-convert.wim");
        var swmPattern = context.SourceKind == SourceKind.Swm
            ? WinPath.Combine(WinPath.GetDirectoryName(source) ?? string.Empty, WinPath.GetFileNameWithoutExtension(source) + "*.swm")
            : null;
        return new PlanStep
        {
            Id = context.StepId("install.convert"),
            Title = $"Conversion de {WinPath.GetFileName(source)} en {WinPath.GetFileName(destination)}",
            Phase = PlanPhase.Prepare,
            IsLongRunning = true,
            DiskSpace = [new DiskSpaceNeed(work, DiskSpaceNeed.Export)],
            Actions =
            [
                new CreateDirectoryAction(WinPath.GetDirectoryName(destination) ?? context.Layout.OutputDirectory) { Description = "Dossier de l'image convertie" },
                DismScript(
                    context,
                    $"Export de toutes les éditions de {WinPath.GetFileName(source)} vers {destination} (compression maximale)",
                    "conversion de l'image source en WIM",
                    """
                    Assert-NtlikeImageFile -Path $NtlSource
                    Convert-NtlikeInstallImage -Source $NtlSource -SwmPattern $NtlSwmPattern -Destination $NtlDestination -WorkFile $NtlWorkFile
                    """,
                    ("NtlSource", source),
                    ("NtlSwmPattern", swmPattern),
                    ("NtlDestination", destination),
                    ("NtlWorkFile", work)),
            ],
            Finally = [new DeletePathAction(work) { Description = "Suppression de la conversion inachevée", Recurse = false }],
        };
    }

    // ===================================================================================================
    // Montage et démontage
    // ===================================================================================================

    /// <summary>
    /// Monte <see cref="PlanContext.Target"/> (ouvre une portée dont le retour arrière démonte sans enregistrer puis
    /// nettoie les points de montage). Une étape précédente, sans portée, vérifie à l'exécution le fichier image (attribut
    /// lecture seule retiré) et le dossier de montage (local, NTFS, vide). WinRE : Winre.wim est d'abord copié hors de
    /// l'édition montée, puis la copie est montée. Image déjà montée : vérification (remontage si DISM l'exige, refus si
    /// elle est invalide ou en lecture seule), sans portée.
    /// </summary>
    public static IEnumerable<PlanStep> Mount(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var target = context.Target;
        if (target is null)
        {
            return [];
        }

        if (target.AlreadyMounted)
        {
            return [CheckMountedStep(context, target)];
        }

        return
        [
            VerifyMountStep(context, target),
            target.Kind == ImageTargetKind.WinRE ? MountWinReStep(context, target) : MountStep(context, target),
        ];
    }

    /// <summary>
    /// Enregistre <see cref="PlanContext.Target"/>, puis la démonte (ferme la portée). WinRE : au démontage, export
    /// (réduction de taille) puis remise en place de Winre.wim avec ses attributs, et conservation du fichier traité pour
    /// les autres éditions (<see cref="ImageTarget.SharedImageFile"/>). Image déjà montée : enregistrement seul.
    /// </summary>
    /// <remarks>
    /// Deux étapes, et non <c>/Unmount-Image /Commit</c> : si un programme garde ouvert un fichier de l'image, cette commande l'enregistre, ne la
    /// démonte qu'à moitié, puis DISM la refuse à chaque nouvel essai (0xC142011D).
    /// </remarks>
    public static IEnumerable<PlanStep> Unmount(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var target = context.Target;
        if (target is null)
        {
            return [];
        }

        return target.AlreadyMounted
            ? [CommitStep(context, target)]
            : [CommitStep(context, target), target.Kind == ImageTargetKind.WinRE ? UnmountWinReStep(context, target) : UnmountStep(context, target)];
    }

    /// <summary>
    /// Vérifications avant montage, dans une étape à part qui n'ouvre pas la portée : un dossier de montage occupé par une
    /// autre image arrête le plan sans déclencher le retour arrière de la portée, qui démonterait cette image sans
    /// enregistrer ses modifications.
    /// </summary>
    /// <param name="phase">Phase de l'étape (celle du montage : <see cref="PlanPhase.Artifacts"/> pour l'image du kit réseau).</param>
    internal static PlanStep VerifyMountStep(PlanContext context, ImageTarget target, PlanPhase phase = PlanPhase.Mount) => new()
    {
        Id = context.StepId("mount.verify"),
        Title = $"Vérifications avant le montage de {target.Label}",
        Phase = phase,
        TargetLabel = target.Label,
        Actions =
        [
            new CreateDirectoryAction(target.MountDirectory) { Description = "Dossier de montage" },

            // Winre.wim, dans l'édition montée, est vérifié par le script qui le copie.
            target.Kind == ImageTargetKind.WinRE
                ? Script(
                    context,
                    "Vérification du dossier de montage (local, NTFS, vide)",
                    "vérifications avant montage",
                    "Assert-NtlikeMountDirectory -Path $NtlMountDir",
                    ("NtlMountDir", target.MountDirectory))
                : Script(
                    context,
                    "Vérification du fichier image et du dossier de montage (local, NTFS, vide)",
                    "vérifications avant montage",
                    """
                    Assert-NtlikeImageFile -Path $NtlImageFile
                    Assert-NtlikeMountDirectory -Path $NtlMountDir
                    """,
                    ("NtlImageFile", target.ImageFile),
                    ("NtlMountDir", target.MountDirectory)),
        ],
    };

    private static PlanStep MountStep(PlanContext context, ImageTarget target) => new()
    {
        Id = context.StepId("mount"),
        Title = $"Montage de {target.Label}",
        Phase = PlanPhase.Mount,
        TargetLabel = target.Label,
        IsLongRunning = true,
        DiskSpace = target.Kind == ImageTargetKind.Install && context.IsFirstEdition ? [new DiskSpaceNeed(target.MountDirectory, DiskSpaceNeed.Mount)] : [],
        Actions = [DismCommand.Create(context, DismArgs.MountImage(target.ImageFile, target.Index, target.MountDirectory), $"Montage de {target.Label}")],
        OpensScope = new ScopeOpen(target.ScopeId, Rollback(context, target, null)) { MountDirectory = target.MountDirectory, ImageFile = target.ImageFile },
    };

    private static PlanStep MountWinReStep(PlanContext context, ImageTarget target)
    {
        var work = context.TempPath(WinReWorkName);
        var copy = WinPath.Combine(work, "winre.wim");
        return new PlanStep
        {
            Id = context.StepId("mount"),
            Title = $"Montage de {target.Label} (copie de travail)",
            Phase = PlanPhase.Mount,
            TargetLabel = target.Label,
            IsLongRunning = true,
            Actions =
            [
                Script(
                    context,
                    "Copie de Winre.wim hors de l'édition montée",
                    "copie de travail de Winre.wim",
                    Template("WinReCopyOut.ps1"),
                    ("NtlWinRe", target.ImageFile),
                    ("NtlWorkDir", work),
                    ("NtlWorkCopy", copy),
                    ("NtlShared", target.SharedImageFile)),
                DismCommand.Create(context, DismArgs.MountImage(copy, target.Index, target.MountDirectory), $"Montage de la copie de {target.Label}"),
            ],
            OpensScope = new ScopeOpen(target.ScopeId, Rollback(context, target, work)) { RequiredFile = target.ImageFile, MountDirectory = target.MountDirectory, ImageFile = copy },
        };
    }

    private static PlanStep UnmountStep(PlanContext context, ImageTarget target) => new()
    {
        Id = context.StepId("unmount"),
        Title = $"Démontage de {target.Label}",
        Phase = PlanPhase.Unmount,
        TargetLabel = target.Label,
        IsLongRunning = true,
        Actions = [Release(context, target)],
        ClosesScope = new ScopeClose(target.ScopeId),
    };

    private static PlanStep UnmountWinReStep(PlanContext context, ImageTarget target)
    {
        var work = context.TempPath(WinReWorkName);
        var copy = WinPath.Combine(work, "winre.wim");
        var export = WinPath.Combine(work, "winre-export.wim");
        return new PlanStep
        {
            Id = context.StepId("unmount"),
            Title = $"Démontage, réduction et remise en place de {target.Label}",
            Phase = PlanPhase.Unmount,
            TargetLabel = target.Label,
            IsLongRunning = true,
            Actions =
            [
                Release(context, target),
                new DeletePathAction(export) { Description = "Suppression d'un export précédent", Recurse = false },
                DismCommand.Create(
                    context,
                    DismArgs.ExportImage(copy, target.Index, export, CompressionKind.Maximum),
                    "Export de Winre.wim (récupération de l'espace libéré)"),
                Script(
                    context,
                    "Remise en place de Winre.wim dans l'édition montée (attributs conservés)",
                    "remise en place de Winre.wim",
                    Template("WinReCopyBack.ps1"),
                    ("NtlExport", export),
                    ("NtlWinRe", target.ImageFile),
                    ("NtlWorkDir", work),
                    ("NtlShared", target.SharedImageFile)),
                .. CheckRecoveryPartition(context, target),
            ],
            ClosesScope = new ScopeClose(target.ScopeId),
        };
    }

    /// <summary>Place libre que Microsoft demande à côté de Winre.wim pour ses mises à jour (« Add an update to Windows RE »).</summary>
    internal const int RecoveryFreeMb = 250;

    /// <summary>Taille de partition que Winre.wim traité demande, lue par les disques virtuels (<c>output.virtualDisk</c>, captures FOG) ; null s'il n'est pas traité.</summary>
    internal static string? RecoverySizeFile(PlanContext context) =>
        context.Preset.BootImage is { ServiceWinRE: true } ? GlobalTemp(context, "recovery-size.txt") : null;

    /// <summary>
    /// Winre.wim grossit avec ses pilotes, ses mises à jour et ses langues, et sa taille n'est connue qu'ici : la partition demandée par le fichier de réponses
    /// ou le kit réseau est comparée avec elle, et le disque virtuel la prend (<see cref="RecoverySizeFile"/>).
    /// </summary>
    private static List<PlanAction> CheckRecoveryPartition(PlanContext context, ImageTarget target)
    {
        static bool Has(DiskLayoutKind layout) => layout is DiskLayoutKind.UefiGptWithRecovery or DiskLayoutKind.BiosMbrWithRecovery;
        var places = new List<string>();
        if (context.Preset.Unattend is { Enabled: true } answers && Has(answers.DiskLayout))
        {
            places.Add("fichier de réponses");
        }

        if (context.Preset.Deployment?.Network is { Enabled: true } network && Has(network.DiskLayout))
        {
            places.Add("kit réseau");
        }

        var sizeFile = RecoverySizeFile(context);
        if (places.Count == 0 && sizeFile is null)
        {
            return [];
        }

        var size = places.Count == 0 ? 0 : context.Preset.Unattend.RecoveryPartitionSizeMb;
        return
        [
            Script(
                context,
                "Comparaison de Winre.wim avec la partition de récupération",
                "partition de récupération",
                Template("RecoverySize.ps1"),
                ("NtlWinRe", target.ImageFile),
                ("NtlFreeMb", RecoveryFreeMb),
                ("NtlPartitionMb", size),
                ("NtlPlaces", string.Join(", ", places)),
                ("NtlSizeFile", sizeFile)),
        ];
    }

    /// <summary>Winre.wim traité avec la première édition d'un groupe, conservé le temps de traiter les autres.</summary>
    internal static string SharedWinRE(PlanContext context, WinREGroup group) =>
        GlobalTemp(context, WinPath.Combine($"winre-{group.ServicedIndex.ToString(CultureInfo.InvariantCulture)}", "winre.wim"));

    /// <summary>
    /// Pour les éditions d'un groupe autres que la première : recopie du Winre.wim déjà traité dans l'édition montée
    /// (<see cref="PlanContext.Target"/>), avec les attributs du fichier remplacé. À l'exécution, une édition dont le
    /// Winre.wim d'origine est différent garde le sien (avertissement).
    /// </summary>
    internal static IEnumerable<PlanStep> ReuseWinRE(PlanContext context, WinREGroup group)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(group);
        var target = context.RequireTarget();
        AddIssueOnce(context, IssueSeverity.Info, "NTL-DISM-036",
            "WinRE est traité une fois, avec l'édition " + group.ServicedIndex + ", puis recopié dans "
            + (group.ReusedBy.Count > 1 ? $"les éditions {string.Join(", ", group.ReusedBy)}." : $"l'édition {group.ReusedBy[0]}."),
            "bootImage.serviceWinRE",
            detail: "Une édition dont le Winre.wim d'origine est différent garde le sien.");
        return
        [
            new PlanStep
            {
                Id = context.StepId("winre.copy"),
                Title = $"Copie de Winre.wim déjà traité avec l'édition {group.ServicedIndex}",
                Phase = PlanPhase.Unmount,
                TargetLabel = target.Label,
                Actions =
                [
                    Script(
                        context,
                        "Remplacement de Winre.wim par la version déjà traitée, si l'original est identique (attributs conservés)",
                        "copie du Winre.wim déjà traité",
                        Template("WinReReuse.ps1"),
                        ("NtlShared", SharedWinRE(context, group)),
                        ("NtlWinRe", WinPath.InImage(target.MountDirectory, ImagePaths.WinRE)),
                        ("NtlServicedEdition", group.ServicedIndex),
                        ("NtlLastUse", group.IsLastUse(target.Index))),
                ],
            },
        ];
    }

    private static PlanStep CheckMountedStep(PlanContext context, ImageTarget target) => new()
    {
        Id = context.StepId("mount.check"),
        Title = $"Vérification de l'image déjà montée ({target.MountDirectory})",
        Phase = PlanPhase.Mount,
        TargetLabel = target.Label,
        Actions =
        [
            DismScript(
                context,
                "Vérification de l'image montée (état DISM, remontage si nécessaire, registre SOFTWARE présent)",
                "vérification de l'image déjà montée",
                Template("CheckMounted.ps1"),
                ("NtlMountDir", target.MountDirectory),
                ("NtlHive", WinPath.InImage(target.MountDirectory, @"Windows\System32\config\SOFTWARE"))),
        ],
    };

    private static PlanStep CommitStep(PlanContext context, ImageTarget target) => new()
    {
        Id = context.StepId("commit"),
        Title = $"Enregistrement de {target.Label}" + (target.AlreadyMounted ? " (l'image reste montée)" : string.Empty),
        Phase = PlanPhase.Unmount,
        TargetLabel = target.Label,
        IsLongRunning = true,
        Actions = [Save(context, target)],

        // Winre.wim est monté dans une copie de travail, qu'une reprise refait depuis l'édition : ce qui y est enregistré ne compte qu'une fois remis en place.
        Commits = target.AlreadyMounted || target.Kind == ImageTargetKind.WinRE ? null : new ScopeCommit(target.ScopeId),
    };

    /// <summary>Enregistre l'image sans la démonter.</summary>
    internal static RunProcessAction Save(PlanContext context, ImageTarget target) =>
        DismCommand.Create(context, DismArgs.CommitImage(target.MountDirectory), $"Enregistrement de {target.Label}")
            with { Retries = 2, RetryDelaySeconds = 15 };

    /// <summary>Démonte l'image, déjà enregistrée ; recommencé tant qu'un programme y garde un fichier ouvert, une minute au plus.</summary>
    internal static RunProcessAction Release(PlanContext context, ImageTarget target) =>
        DismCommand.Create(context, DismArgs.UnmountImage(target.MountDirectory, commit: false), $"Démontage de {target.Label} (déjà enregistré)")
            with { Retries = 4, RetryDelaySeconds = 15 };

    /// <summary>Retour arrière d'un montage : démontage sans enregistrer, nettoyage des points de montage (échecs tolérés).</summary>
    private static List<PlanAction> Rollback(PlanContext context, ImageTarget target, string? workDirectory)
    {
        var actions = new List<PlanAction>
        {
            DismCommand.Create(context, DismArgs.UnmountImage(target.MountDirectory, commit: false), $"Démontage sans enregistrer de {target.Label}")
                with { AllowFailure = true, Retries = 2, RetryDelaySeconds = 10 },
            DismCommand.Create(context, DismArgs.CleanupMountpoints(), "Nettoyage des points de montage DISM") with { AllowFailure = true },
        };
        if (workDirectory is not null)
        {
            actions.Add(new DeletePathAction(workDirectory) { Description = "Suppression de la copie de travail de Winre.wim" });
        }

        return actions;
    }

    // ===================================================================================================
    // Paramètres hors ligne
    // ===================================================================================================

    /// <summary>
    /// Paramètres hors ligne de l'édition d'installation : <c>/Set-AllIntl</c>, <c>/Set-UILang</c>,
    /// <c>/Set-SysLocale</c>, <c>/Set-UserLocale</c>, <c>/Set-InputLocale</c>, <c>/Set-TimeZone</c>, puis
    /// <c>/Import-DefaultAppAssociations</c>. Les valeurs sont validées (erreurs de plan sinon).
    /// </summary>
    public static IEnumerable<PlanStep> ApplySettings(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var target = context.Target;
        if (target is null || target.Kind != ImageTargetKind.Install)
        {
            return [];
        }

        var settings = context.Preset.Settings;
        var image = DismImageRef.Offline(target.MountDirectory);
        var actions = new List<PlanAction>();

        void Locale(string? raw, string property, string label, Func<DismImageRef, string, string> arguments)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return;
            }

            var value = raw.Trim();
            if (!LocaleNameRegex().IsMatch(value))
            {
                AddIssueOnce(context, IssueSeverity.Error, "NTL-DISM-010",
                    $"{label} invalide : {ShortText.Quote(value)} (ex. fr-FR).", "settings." + property);
                return;
            }

            actions.Add(DismCommand.Create(context, arguments(image, value), $"{label} : {value}", servicing: true));
        }

        Locale(settings.AllIntl, "allIntl", "Langue et paramètres régionaux (Set-AllIntl)", DismArgs.SetAllIntl);
        Locale(settings.UILanguage, "uiLanguage", "Langue d'interface (Set-UILang)", DismArgs.SetUILang);
        Locale(settings.SystemLocale, "systemLocale", "Langue des programmes non Unicode (Set-SysLocale)", DismArgs.SetSysLocale);
        Locale(settings.UserLocale, "userLocale", "Formats régionaux (Set-UserLocale)", DismArgs.SetUserLocale);

        if (!string.IsNullOrWhiteSpace(settings.InputLocale))
        {
            // Sans guillemets, une espace après « ; » ferait du clavier suivant un argument à part.
            var value = string.Join(';', settings.InputLocale.Split(';', StringSplitOptions.TrimEntries));
            if (IsValidInputLocale(value))
            {
                actions.Add(DismCommand.Create(context, DismArgs.SetInputLocale(image, value), $"Disposition du clavier (Set-InputLocale) : {value}", servicing: true));
            }
            else
            {
                AddIssueOnce(context, IssueSeverity.Error, "NTL-DISM-011",
                    $"Clavier invalide : {ShortText.Quote(value)} (ex. 040c:0000040c).",
                    "settings.inputLocale",
                    detail: "Un nom de langue (fr-FR) convient aussi. Séparez plusieurs claviers par « ; ».");
            }
        }

        if (!string.IsNullOrWhiteSpace(settings.TimeZone))
        {
            var value = settings.TimeZone.Trim();
            if (TimeZoneRegex().IsMatch(value))
            {
                actions.Add(DismCommand.Create(context, DismArgs.SetTimeZone(image, value), $"Fuseau horaire (Set-TimeZone) : {value}", servicing: true));
            }
            else
            {
                AddIssueOnce(context, IssueSeverity.Error, "NTL-DISM-012",
                    $"Fuseau horaire invalide : {ShortText.Quote(value)} (ex. Romance Standard Time).", "settings.timeZone");
            }
        }

        CheckUiLanguage(context, target, settings.UILanguage);

        var steps = new List<PlanStep>();
        if (actions.Count > 0)
        {
            steps.Add(new PlanStep
            {
                Id = context.StepId("settings.intl"),
                Title = "Paramètres régionaux, langue et fuseau horaire",
                Phase = PlanPhase.Settings,
                TargetLabel = target.Label,
                Actions = actions,
            });
        }

        if (!string.IsNullOrWhiteSpace(settings.DefaultAppAssociations))
        {
            var path = ResolveInputPath(context, settings.DefaultAppAssociations.Trim());
            CheckAssociationsFile(context, path);
            steps.Add(new PlanStep
            {
                Id = context.StepId("settings.associations"),
                Title = "Associations d'applications par défaut",
                Phase = PlanPhase.Settings,
                TargetLabel = target.Label,
                Actions =
                [
                    DismCommand.Create(context, DismArgs.ImportDefaultAppAssociations(image, path), $"Import des associations par défaut : {path}", servicing: true),
                ],
            });
        }

        return steps;
    }

    /// <summary>Valeur acceptée par <c>/Set-InputLocale</c> : paires <c>langue:clavier</c>, profils TIP ou noms de langue, séparés par « ; ».</summary>
    internal static bool IsValidInputLocale(string value)
    {
        var parts = value.Split(';');
        return parts.Length > 0 && parts.All(p => InputLocaleRegex().IsMatch(p.Trim()) || LocaleNameRegex().IsMatch(p.Trim()));
    }

    private static void CheckUiLanguage(PlanContext context, ImageTarget target, string? uiLanguage)
    {
        if (string.IsNullOrWhiteSpace(uiLanguage) || target.Info is not { Languages.Count: > 0 } info)
        {
            return;
        }

        var language = uiLanguage.Trim();
        if (LocaleNameRegex().IsMatch(language) && !info.Languages.Contains(language, StringComparer.OrdinalIgnoreCase)
            && !LanguageRequest.Of(context).Final.Contains(language, StringComparer.OrdinalIgnoreCase))
        {
            AddIssueOnce(context, IssueSeverity.Warning, "NTL-DISM-015",
                $"La langue d'affichage {language} n'est pas dans l'édition {target.Index} : ajoutez son module linguistique.",
                "settings.uiLanguage",
                detail: $"Langues de l'édition : {string.Join(", ", info.Languages)}.");
        }
    }

    private static void CheckAssociationsFile(PlanContext context, string path)
    {
        if (!context.Inputs.IsAvailable)
        {
            return;
        }

        if (!context.Inputs.FileExists(path))
        {
            AddIssueOnce(context, IssueSeverity.Error, "NTL-DISM-013",
                $"Associations d'applications introuvables : {ShortText.Path(path, 70)}", "settings.defaultAppAssociations");
            return;
        }

        var text = context.Inputs.TryReadText(path);
        if (!WinPath.GetExtension(path).Equals(".xml", StringComparison.OrdinalIgnoreCase)
            || text is null
            || !text.Contains("<DefaultAssociations", StringComparison.OrdinalIgnoreCase))
        {
            AddIssueOnce(context, IssueSeverity.Warning, "NTL-DISM-014",
                $"{ShortText.Cut(WinPath.GetFileName(path))} n'est pas un export d'associations d'applications.",
                "settings.defaultAppAssociations",
                detail: "Fichier XML attendu, produit par « dism /Online /Export-DefaultAppAssociations ».");
        }
    }

    // ===================================================================================================
    // Finalisation d'install.wim
    // ===================================================================================================

    /// <summary>
    /// Après les éditions : renommage (NAME, DISPLAYNAME, descriptions via wimgapi, plus <c>/DestinationName</c>),
    /// export des éditions conservées vers un nouveau fichier qui remplace l'original (reconstruction, suppression des
    /// éditions non traitées, compression ; install.esd avec la compression « recovery »), puis découpage en .swm.
    /// Met à jour <see cref="PlanContext.InstallImagePath"/> avec le fichier final (voir
    /// <see cref="DescribeFinalInstallImage"/>).
    /// </summary>
    public static IEnumerable<PlanStep> FinalizeInstallImage(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var output = context.Preset.Output;

        // Mémorisée avant la mise à jour d'InstallImagePath : DescribeFinalInstallImage répond ensuite la même chose.
        context.FinalInstallImage = ComputeFinalInstallImage(context);
        if (context.Request.ExistingMountDirectory is not null)
        {
            ReportSkippedFinalization(context);
            return [];
        }

        var layout = ResolveOutput(context);
        var processed = ProcessedIndexes(context.Request);
        var known = KnownIndexes(context.Request);
        ValidateOutput(context, layout);
        var renames = ValidateRenames(context, processed, known);
        var plan = ComputeFinalization(context, layout, processed, known);

        var steps = new List<PlanStep>();
        var changes = renames.Values.Where(r => plan.Keeps(r.Index)).OrderBy(r => r.Index).ToList();
        if (changes.Count > 0)
        {
            steps.Add(RenameStep(context, layout.WorkingImage, changes));
            AddIssueOnce(context, IssueSeverity.Info, "NTL-DISM-034",
                "Si Windows refuse le nouveau nom affiché d'une édition, la construction continue.",
                "output.renames",
                detail: plan.NeedsExport
                    ? "Seul le nom interne serait alors changé, par l'export."
                    : "L'édition garderait alors son nom et sa description.");
        }

        if (plan.NeedsExport)
        {
            steps.Add(ExportStep(context, layout, plan, renames));
        }
        else if (output.Compression is CompressionKind.None or CompressionKind.Fast)
        {
            AddIssueOnce(context, IssueSeverity.Warning, "NTL-DISM-032",
                "La compression choisie n'est appliquée que lors d'une reconstruction : activez « Reconstruire l'image ».", "output.compression");
        }

        if (layout.Format == InstallImageFormat.Swm)
        {
            steps.Add(SplitStep(context, layout));
        }

        ReportFinalLayout(context, layout, plan);
        context.InstallImagePath = layout.FinalImage;
        return steps;
    }

    /// <summary>
    /// Description de l'image d'installation finale (chemin, format, correspondance des index après suppression
    /// d'éditions, noms), calculée sans effet de bord à partir du preset et de la demande. Utile aux modules qui
    /// référencent l'image finale (fichier de réponses <c>/IMAGE/INDEX</c>, ISO, déploiement).
    /// <para>
    /// La réponse est la même avant et après <see cref="FinalizeInstallImage"/>, qui remplace pourtant
    /// <see cref="PlanContext.InstallImagePath"/> par le fichier final : le calcul ne lit pas cette propriété, et la
    /// finalisation mémorise son résultat (<see cref="PlanContext.FinalInstallImage"/>). Pour connaître l'image finale,
    /// utiliser cette méthode plutôt que d'interpréter <see cref="PlanContext.InstallImagePath"/>.
    /// </para>
    /// </summary>
    public static FinalInstallImage DescribeFinalInstallImage(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.FinalInstallImage ?? ComputeFinalInstallImage(context);
    }

    private static FinalInstallImage ComputeFinalInstallImage(PlanContext context)
    {
        var layout = ResolveOutput(context);
        var processed = ProcessedIndexes(context.Request);
        var known = KnownIndexes(context.Request);
        var renames = EffectiveRenames(context.Preset.Output);
        if (context.Request.ExistingMountDirectory is not null)
        {
            return new FinalInstallImage(
                layout.WorkingImage,
                FormatOf(layout.WorkingImage),
                processed.Select(i => new FinalEdition(i, i, NameOf(context, renames, i))).ToList())
            {
                WorkingImagePath = layout.WorkingImage,
                KeepsAllEditions = true,
                Skipped = true,
            };
        }

        var plan = ComputeFinalization(context, layout, processed, known);
        return new FinalInstallImage(
            layout.FinalImage,
            layout.Format,
            plan.Editions.Select(e => e with { Name = NameOf(context, renames, e.SourceIndex) }).ToList())
        {
            WorkingImagePath = layout.WorkingImage,
            EditionsComplete = plan.EditionsComplete,
            KeepsAllEditions = !context.Preset.Output.RemoveOtherEditions,
        };
    }

    private static void ReportSkippedFinalization(PlanContext context)
    {
        var output = context.Preset.Output;
        var requested = new List<string>();
        if (output.RemoveOtherEditions)
        {
            requested.Add("suppression des autres éditions");
        }

        if (output.Renames.Count > 0)
        {
            requested.Add("renommage");
        }

        if (output.Compression == CompressionKind.Recovery)
        {
            requested.Add("compression ESD");
        }

        if (output.SplitImage)
        {
            requested.Add("découpage");
        }

        if (requested.Count > 0)
        {
            AddIssueOnce(context, IssueSeverity.Warning, "NTL-DISM-007",
                $"L'image reste montée : {string.Join(", ", requested)} sans effet. Démontez-la puis relancez.",
                detail: $"Dossier de montage : {context.Request.ExistingMountDirectory}.");
        }
        else if (output.RebuildImage)
        {
            AddIssueOnce(context, IssueSeverity.Info, "NTL-DISM-007",
                "L'image reste montée : elle est enregistrée, mais pas reconstruite.",
                detail: $"Dossier de montage : {context.Request.ExistingMountDirectory}.");
        }
    }

    private static void ValidateOutput(PlanContext context, OutputLayout layout)
    {
        var output = context.Preset.Output;
        if (output.SplitImage && output.Compression == CompressionKind.Recovery)
        {
            AddIssueOnce(context, IssueSeverity.Error, "NTL-DISM-020",
                "Un ESD ne se découpe pas en fichiers .swm : choisissez l'un ou l'autre.", "output.splitImage");
        }

        if (output.SplitImage && output.SplitSizeMb <= 0)
        {
            AddIssueOnce(context, IssueSeverity.Error, "NTL-DISM-021",
                $"Taille de découpage invalide : {output.SplitSizeMb} Mo.", "output.splitSizeMb");
        }
        else if (output.SplitImage && output.SplitSizeMb > 4095)
        {
            AddIssueOnce(context, IssueSeverity.Warning, "NTL-DISM-022",
                $"Fichiers .swm de {output.SplitSizeMb} Mo : au-delà de 4095 Mo, ils ne tiennent pas sur une clé FAT32.", "output.splitSizeMb");
        }

        if (context.SourceKind is SourceKind.Esd or SourceKind.Swm
            && layout.Format != InstallImageFormat.Wim
            && WinPath.EqualsPath(WinPath.ComparisonPath(layout.FinalImage), WinPath.ComparisonPath(context.Request.SourcePath.Trim())))
        {
            AddIssueOnce(context, IssueSeverity.Error, "NTL-DISM-031",
                "L'image finale remplacerait la source : déplacez la source hors du dossier de sortie.",
                detail: $"Fichier : {layout.FinalImage}.");
        }
    }

    private static Dictionary<int, EditionRename> ValidateRenames(PlanContext context, IReadOnlyList<int> processed, IReadOnlyList<int> known)
    {
        var output = context.Preset.Output;
        var result = new Dictionary<int, EditionRename>();
        for (var i = 0; i < output.Renames.Count; i++)
        {
            var rename = output.Renames[i];
            var path = $"output.renames[{i}]";
            if (rename is null)
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(rename.Name) && string.IsNullOrWhiteSpace(rename.Description))
            {
                AddIssueOnce(context, IssueSeverity.Warning, "NTL-DISM-028", $"Renommage de l'édition {rename.Index} sans nom ni description : ignoré.", path);
                continue;
            }

            if (HasInvalidText(rename.Name) || HasInvalidText(rename.Description))
            {
                AddIssueOnce(context, IssueSeverity.Error, "NTL-DISM-026",
                    $"Nom ou description de l'édition {rename.Index} : guillemets et caractères de contrôle interdits.", path);
                continue;
            }

            if (rename.Index < 1 || (known.Count > 0 && !known.Contains(rename.Index)))
            {
                AddIssueOnce(context, IssueSeverity.Warning, "NTL-DISM-023",
                    $"Renommage ignoré : l'édition {rename.Index} n'existe pas dans l'image.", path);
                continue;
            }

            if (output.RemoveOtherEditions && !processed.Contains(rename.Index))
            {
                AddIssueOnce(context, IssueSeverity.Warning, "NTL-DISM-024",
                    $"Renommage ignoré : l'édition {rename.Index} n'est pas traitée et sera supprimée.", path);
                continue;
            }

            if (result.ContainsKey(rename.Index))
            {
                AddIssueOnce(context, IssueSeverity.Warning, "NTL-DISM-025",
                    $"Plusieurs renommages pour l'édition {rename.Index} : le dernier est appliqué.", path);
            }

            result[rename.Index] = Normalize(rename);
        }

        // Noms finaux en double (affichage ambigu dans le programme d'installation).
        var kept = output.RemoveOtherEditions ? processed : known;
        var names = kept
            .Select(index => NameOf(context, result, index))
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .GroupBy(n => n!, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToList();
        foreach (var name in names)
        {
            AddIssueOnce(context, IssueSeverity.Warning, "NTL-DISM-027",
                $"Plusieurs éditions s'appellent {ShortText.Quote(name, 50)} : l'installation ne permettra pas de les distinguer.", "output.renames");
        }

        return result;
    }

    private static EditionRename Normalize(EditionRename rename) => new()
    {
        Index = rename.Index,
        Name = string.IsNullOrWhiteSpace(rename.Name) ? null : rename.Name.Trim(),
        Description = string.IsNullOrWhiteSpace(rename.Description) ? null : rename.Description.Trim(),
    };

    /// <summary>Renommages applicables sans validation (dernier par index), pour la description de l'image finale.</summary>
    private static Dictionary<int, EditionRename> EffectiveRenames(OutputOptions output)
    {
        var result = new Dictionary<int, EditionRename>();
        foreach (var rename in output.Renames)
        {
            if (rename is null || rename.Index < 1 || HasInvalidText(rename.Name) || HasInvalidText(rename.Description)
                || (string.IsNullOrWhiteSpace(rename.Name) && string.IsNullOrWhiteSpace(rename.Description)))
            {
                continue;
            }

            result[rename.Index] = Normalize(rename);
        }

        return result;
    }

    private static bool HasInvalidText(string? value) => value is not null && value.Any(c => c == '"' || char.IsControl(c));

    private static string? NameOf(PlanContext context, IReadOnlyDictionary<int, EditionRename> renames, int index) =>
        renames.TryGetValue(index, out var rename) && rename.Name is not null
            ? rename.Name
            : context.Request.KnownImages.FirstOrDefault(i => i.Index == index)?.Name is { Length: > 0 } name ? name : null;

    private static FinalizationPlan ComputeFinalization(PlanContext context, OutputLayout layout, IReadOnlyList<int> processed, IReadOnlyList<int> known)
    {
        var output = context.Preset.Output;
        var needsExport = output.RebuildImage || output.RemoveOtherEditions || layout.Format == InstallImageFormat.Esd;
        IReadOnlyList<int>? exportIndexes;
        bool complete;
        if (output.RemoveOtherEditions)
        {
            exportIndexes = processed.Order().ToList();
            complete = true;
        }
        else if (known.Count > 0)
        {
            exportIndexes = known;
            complete = true;
        }
        else
        {
            exportIndexes = null;
            complete = false;
        }

        List<FinalEdition> editions;
        if (exportIndexes is not null)
        {
            editions = exportIndexes
                .Select((index, position) => new FinalEdition(index, needsExport ? position + 1 : index, null))
                .ToList();
        }
        else
        {
            editions = processed.Order().Select(index => new FinalEdition(index, index, null)).ToList();
        }

        return new FinalizationPlan(needsExport, exportIndexes, !output.RemoveOtherEditions && known.Count > 0, complete, editions, output.RemoveOtherEditions);
    }

    private static PlanStep RenameStep(PlanContext context, string image, IReadOnlyList<EditionRename> changes)
    {
        var source = Template("WimInformation.txt");
        if (source.Split('\n').Any(l => l.StartsWith("'@", StringComparison.Ordinal)))
        {
            throw new InvalidOperationException("Le modèle WimInformation.txt ne peut pas être inclus dans une chaîne PowerShell.");
        }

        var literal = "@(" + string.Join(", ", changes.Select(c =>
            $"@{{ Index = {c.Index.ToString(CultureInfo.InvariantCulture)}; Name = {PowerShellValue(c.Name)}; Description = {PowerShellValue(c.Description)} }}")) + ")";
        var summary = string.Join(", ", changes.Select(c => $"{c.Index} → {c.Name ?? "(nom inchangé)"}"));
        return new PlanStep
        {
            Id = context.StepId("install.rename"),
            Title = "Renommage des éditions (nom affiché par le programme d'installation)",
            Phase = PlanPhase.Export,
            OnFailure = FailurePolicy.Continue,
            Actions =
            [
                Script(
                    context,
                    $"Nom et description des éditions (wimgapi) : {summary}",
                    "renommage des éditions",
                    "$NtlWimInformationSource = @'\n" + source.TrimEnd() + "\n'@\n" + Template("SetImageInformation.ps1"),
                    ("NtlImageFile", image),
                    ("NtlWimTemp", GlobalTemp(context, "wimgapi")),
                    ("NtlChanges", new PowerShellRaw(literal))),
            ],
        };
    }

    private static PlanStep ExportStep(PlanContext context, OutputLayout layout, FinalizationPlan plan, IReadOnlyDictionary<int, EditionRename> renames)
    {
        var output = context.Preset.Output;
        var esd = layout.Format == InstallImageFormat.Esd;
        var compression = esd ? CompressionKind.Recovery : output.Compression;
        var work = GlobalTemp(context, esd ? "install-export.esd" : "install-export.wim");
        var destination = esd ? layout.FinalImage : layout.WorkingImage;
        string[] removeAfter = esd && layout.WorkingOwned ? [layout.WorkingImage] : [];
        var names = renames.Values
            .Where(r => r.Name is not null && plan.Keeps(r.Index))
            .ToDictionary(r => r.Index, r => r.Name!);

        var actions = new List<PlanAction>();
        if (plan.ExportIndexes is { } indexes)
        {
            if (plan.VerifyIndexes)
            {
                actions.Add(DismScript(
                    context,
                    $"Vérification des éditions de {WinPath.GetFileName(layout.WorkingImage)} ({string.Join(", ", indexes)})",
                    "vérification des éditions avant export",
                    "Assert-NtlikeImageIndexes -ImageFile $NtlImageFile -Expected $NtlExpected\n",
                    ("NtlImageFile", layout.WorkingImage),
                    ("NtlExpected", indexes)));
            }

            actions.Add(new DeletePathAction(work) { Description = "Suppression d'un export précédent", Recurse = false });
            actions.Add(new CreateDirectoryAction(WinPath.GetDirectoryName(work)!) { Description = "Dossier temporaire de l'export" });
            foreach (var index in indexes)
            {
                actions.Add(DismCommand.Create(
                    context,
                    DismArgs.ExportImage(layout.WorkingImage, index, work, compression, names.GetValueOrDefault(index)),
                    $"Export de l'édition {index}" + (names.TryGetValue(index, out var name) ? $" ({name})" : string.Empty)));
            }
        }
        else
        {
            actions.Add(DismScript(
                context,
                $"Export de toutes les éditions de {WinPath.GetFileName(layout.WorkingImage)}",
                "export de toutes les éditions",
                """
                $indexes = @(Get-NtlikeImageIndexes -ImageFile $NtlSource)
                Export-NtlikeImages -Source $NtlSource -Destination $NtlWorkFile -Compression $NtlCompression -Indexes $indexes -Names $NtlNames
                """,
                ("NtlSource", layout.WorkingImage),
                ("NtlWorkFile", work),
                ("NtlCompression", CompressionKeyword(compression)),
                ("NtlNames", names)));
        }

        actions.Add(Script(
            context,
            $"Remplacement de {destination} par l'image exportée",
            "remplacement de l'image par l'export",
            """
            Move-NtlikeFile -Source $NtlWorkFile -Destination $NtlDestination
            foreach ($path in $NtlRemoveAfter) {
                Remove-NtlikeFile -Path $path
            }
            Write-Host ('Image finale : ' + $NtlDestination + ' (' + (Format-NtlikeSize -Path $NtlDestination) + ')')
            """,
            ("NtlWorkFile", work),
            ("NtlDestination", destination),
            ("NtlRemoveAfter", removeAfter)));

        var title = esd
            ? $"Compression de l'image en {WinPath.GetFileName(layout.FinalImage)} (compression ESD)"
            : output.RemoveOtherEditions
                ? $"Reconstruction de {WinPath.GetFileName(layout.WorkingImage)} (éditions conservées : {string.Join(", ", plan.ExportIndexes ?? [])})"
                : $"Reconstruction de {WinPath.GetFileName(layout.WorkingImage)} (export des éditions)";
        return new PlanStep
        {
            Id = context.StepId("install.export"),
            Title = title,
            Phase = PlanPhase.Export,
            IsLongRunning = true,

            // Toutes les éditions vont dans le même fichier, effacé au début : elles sont refaites ensemble.
            RestartOnCrash = esd,
            DiskSpace = [new DiskSpaceNeed(work, DiskSpaceNeed.Export)],
            Actions = actions,
            Finally = [new DeletePathAction(work) { Description = "Suppression de l'export temporaire", Recurse = false }],
            Proof = removeAfter.Length > 0 ? new StepProof(layout.WorkingImage, destination) : null,
        };
    }

    /// <summary>Met un fichier à sa place finale, à la place de celui qui y est.</summary>
    internal static PlanAction MoveFile(PlanContext context, string source, string destination) => Script(
        context,
        $"Remplacement de {destination}",
        "remplacement d'une image",
        """
        $null = New-Item -ItemType Directory -Force -Path (Split-Path -Parent $NtlDestination)
        Move-NtlikeFile -Source $NtlSource -Destination $NtlDestination
        """,
        ("NtlSource", source),
        ("NtlDestination", destination));

    private static PlanStep SplitStep(PlanContext context, OutputLayout layout)
    {
        var directory = WinPath.GetDirectoryName(layout.FinalImage) ?? context.Layout.OutputDirectory;
        var stem = WinPath.GetFileNameWithoutExtension(layout.FinalImage);
        var actions = new List<PlanAction>
        {
            Script(
                context,
                $"Suppression des parties d'un découpage précédent ({stem}.swm, {stem}2.swm…)",
                "suppression des anciens fichiers découpés",
                """
                New-NtlikeDirectory -Path $NtlDirectory
                foreach ($part in @(Get-ChildItem -LiteralPath $NtlDirectory -Filter $NtlFilter -File -Force)) {
                    if ($part.Name -notmatch $NtlPartPattern) {
                        Write-Warning ('Fichier d''une autre image conservé : ' + $part.FullName + '. Le motif ' + $NtlFilter + ' de l''image découpée le désigne aussi : déplacez-le avant de déployer cette image.')
                        continue
                    }
                    $part.IsReadOnly = $false
                    Remove-Item -LiteralPath $part.FullName -Force
                }
                """,
                ("NtlDirectory", directory),
                ("NtlFilter", stem + "*.swm"),
                ("NtlPartPattern", "^" + Regex.Escape(stem) + @"[0-9]*\.swm$")),
            DismScript(
                context,
                $"Découpage en fichiers de {context.Preset.Output.SplitSizeMb} Mo",
                "découpage de l'image",
                """
                if ((Get-Item -LiteralPath $NtlImageFile -Force).Length -gt [long]$NtlSizeMb * 1MB) {
                    Invoke-NtlikeDism -Arguments ('/Split-Image ' + (Format-NtlikeDismOption -Name 'ImageFile' -Value $NtlImageFile) + ' ' + (Format-NtlikeDismOption -Name 'SWMFile' -Value $NtlFirstPart) + ' /FileSize:' + $NtlSizeMb)
                }
                else {
                    # DISM refuse (code 87) de découper une image qui tient dans un seul fichier : elle est ce fichier.
                    if ($NtlOwned) {
                        Move-NtlikeFile -Source $NtlImageFile -Destination $NtlFirstPart
                    }
                    else {
                        Copy-Item -LiteralPath $NtlImageFile -Destination $NtlFirstPart
                        Clear-NtlikeReadOnly -Path $NtlFirstPart
                    }
                    Write-Host ('Un seul fichier : ' + $NtlFirstPart + ' (' + (Format-NtlikeSize -Path $NtlFirstPart) + ')')
                }
                """,
                ("NtlImageFile", layout.WorkingImage),
                ("NtlFirstPart", layout.FinalImage),
                ("NtlSizeMb", Math.Max(1, context.Preset.Output.SplitSizeMb)),
                ("NtlOwned", layout.WorkingOwned)),
        };
        if (layout.WorkingOwned)
        {
            actions.Add(new DeletePathAction(layout.WorkingImage) { Description = $"Suppression de {WinPath.GetFileName(layout.WorkingImage)} (remplacé par les fichiers .swm)", Recurse = false });
        }

        return new PlanStep
        {
            Id = context.StepId("install.split"),
            Title = $"Découpage de {WinPath.GetFileName(layout.WorkingImage)} en fichiers .swm ({context.Preset.Output.SplitSizeMb} Mo)",
            Phase = PlanPhase.Export,
            IsLongRunning = true,
            Actions = actions,
            Proof = layout.WorkingOwned ? new StepProof(layout.WorkingImage, layout.FinalImage) : null,
        };
    }

    private static void ReportFinalLayout(PlanContext context, OutputLayout layout, FinalizationPlan plan)
    {
        var renumbered = plan.Editions.Where(e => e.SourceIndex != e.FinalIndex).ToList();
        if (plan.NeedsExport && renumbered.Count > 0)
        {
            AddIssueOnce(context, IssueSeverity.Info, "NTL-DISM-029",
                "Les éditions conservées sont renumérotées : " + string.Join(", ", renumbered.Select(e => $"{e.SourceIndex} → {e.FinalIndex}")) + ".");
        }

        if (layout.Format == InstallImageFormat.Esd)
        {
            AddIssueOnce(context, IssueSeverity.Info, "NTL-DISM-030",
                "L'image finale sera un ESD : plus petite, mais plus longue à produire et impossible à monter.",
                detail: $"Fichier : {layout.FinalImage}.");
        }
        else if (layout.Format == InstallImageFormat.Swm && !layout.IsMedia)
        {
            AddIssueOnce(context, IssueSeverity.Info, "NTL-DISM-033",
                $"Fichiers découpés écrits dans {WinPath.GetDirectoryName(layout.FinalImage)} ({WinPath.GetFileName(layout.FinalImage)}, …).");
        }
    }

    // ===================================================================================================
    // boot.wim
    // ===================================================================================================

    /// <summary>
    /// Après boot.wim : reconstruction (export de chaque édition en compression maximale, l'édition amorçable gardant
    /// <c>/Bootable</c>) pour récupérer l'espace, si <see cref="OutputOptions.RebuildImage"/> est actif et qu'une
    /// édition de boot.wim a été traitée. Étape facultative : un échec laisse boot.wim tel quel.
    /// </summary>
    public static IEnumerable<PlanStep> FinalizeBootImage(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var preset = context.Preset;
        if (!preset.BootImage.Enabled
            || context.MediaRoot is null
            || !(preset.BootImage.ProcessWinPE || preset.BootImage.ProcessSetup)
            || !preset.Output.RebuildImage)
        {
            return [];
        }

        var bootWim = WinPath.Combine(context.MediaRoot, "sources", "boot.wim");
        var work = GlobalTemp(context, "boot-export.wim");
        return
        [
            new PlanStep
            {
                Id = context.StepId("boot.rebuild"),
                Title = "Reconstruction de boot.wim (récupération de l'espace)",
                Phase = PlanPhase.BootImage,
                IsLongRunning = true,
                OnFailure = FailurePolicy.Continue,
                Actions =
                [
                    DismScript(
                        context,
                        "Export de chaque édition de boot.wim et remplacement de l'original",
                        "reconstruction de boot.wim",
                        Template("RebuildBootImage.ps1"),
                        ("NtlBootWim", bootWim),
                        ("NtlWorkFile", work)),
                ],
                Finally = [new DeletePathAction(work) { Description = "Suppression de l'export temporaire", Recurse = false }],
            },
        ];
    }

    // ===================================================================================================
    // Chemins
    // ===================================================================================================

    /// <summary>
    /// Image servie pendant la construction (avant finalisation). Une image déjà montée n'est jamais convertie : son
    /// fichier reste celui de la demande.
    /// </summary>
    internal static string WorkingInstallImage(PlanContext context) => context.SourceKind switch
    {
        SourceKind.Iso or SourceKind.MediaFolder => WinPath.Combine(MediaSourcesDirectory(context), "install.wim"),
        SourceKind.Wim or SourceKind.Esd or SourceKind.Swm when NamedWorkingImage(context) is { } named => named,
        SourceKind.Esd or SourceKind.Swm when context.Request.ExistingMountDirectory is null => WinPath.Combine(
            context.Layout.OutputDirectory,
            WinPath.GetFileNameWithoutExtension(context.Request.SourcePath) + ".wim"),
        _ => WinPath.Normalize(context.Request.SourcePath),
    };

    /// <summary>
    /// Copie de travail que la demande nomme pour un fichier .wim, .esd ou .swm (<see cref="BuildRequest.WorkingImagePath"/>) ; null si elle
    /// n'en nomme pas, si c'est la source elle-même, ou si l'image est déjà montée.
    /// </summary>
    private static string? NamedWorkingImage(PlanContext context) =>
        context.Request is { ExistingMountDirectory: null, WorkingImagePath: { } path } && !string.IsNullOrWhiteSpace(path)
            && WinPath.Normalize(path.Trim()) is var named && !WinPath.EqualsPath(WinPath.ComparisonPath(named), WinPath.ComparisonPath(context.Request.SourcePath.Trim()))
            ? named
            : null;

    /// <summary>La demande nomme une copie de travail : la source, même .wim, n'est pas modifiée sur place.</summary>
    internal static bool CopiesSource(PlanContext context) => NamedWorkingImage(context) is not null;

    private static InstallImageFormat FormatOf(string imageFile) => WinPath.GetExtension(imageFile).ToLowerInvariant() switch
    {
        ".esd" => InstallImageFormat.Esd,
        ".swm" => InstallImageFormat.Swm,
        _ => InstallImageFormat.Wim,
    };

    private static string MediaSourcesDirectory(PlanContext context) =>
        WinPath.Combine(context.MediaRoot ?? context.Layout.MediaDirectory, "sources");

    private static string GlobalTemp(PlanContext context, string name) => WinPath.Combine(context.Layout.TempDirectory, "global", name);

    private static string ResolveInputPath(PlanContext context, string value)
    {
        var expanded = context.ExpandTokens(value);
        if (WinPath.IsRooted(expanded))
        {
            return WinPath.Normalize(expanded);
        }

        var presetDirectory = string.IsNullOrWhiteSpace(context.Request.PresetDirectory)
            ? context.Layout.Root
            : WinPath.TrimTrailingSeparator(WinPath.Normalize(context.Request.PresetDirectory));
        return WinPath.Combine(presetDirectory, WinPath.Normalize(expanded));
    }

    private static OutputLayout ResolveOutput(PlanContext context)
    {
        var output = context.Preset.Output;
        var working = WorkingInstallImage(context);
        var isMedia = context.SourceKind is SourceKind.Iso or SourceKind.MediaFolder;
        var isNamed = !isMedia && NamedWorkingImage(context) is not null;
        var owned = isMedia || isNamed || context.SourceKind is SourceKind.Esd or SourceKind.Swm;
        var format = output.Compression == CompressionKind.Recovery
            ? InstallImageFormat.Esd
            : output.SplitImage ? InstallImageFormat.Swm : InstallImageFormat.Wim;

        // Une copie de travail nommée garde l'image finale à côté d'elle : rien n'est écrit dans Output sous le nom de la source.
        var directory = isMedia || isNamed || format == InstallImageFormat.Wim
            ? WinPath.GetDirectoryName(working) ?? context.Layout.OutputDirectory
            : context.Layout.OutputDirectory;
        var stem = isMedia ? "install" : WinPath.GetFileNameWithoutExtension(working);
        var final = format switch
        {
            InstallImageFormat.Esd => WinPath.Combine(directory, stem + ".esd"),
            InstallImageFormat.Swm => WinPath.Combine(directory, stem + ".swm"),
            _ => working,
        };
        return new OutputLayout(working, final, format, isMedia, owned);
    }

    private static IReadOnlyList<int> ProcessedIndexes(BuildRequest request) =>
        PlanBuilder.ResolveEditions(request).Select(e => e.Index).Where(i => i > 0).Distinct().ToList();

    private static IReadOnlyList<int> KnownIndexes(BuildRequest request) =>
        request.KnownImages.Select(i => i.Index).Where(i => i > 0).Distinct().Order().ToList();

    private static string CompressionKeyword(CompressionKind kind) => kind switch
    {
        CompressionKind.None => "none",
        CompressionKind.Fast => "fast",
        CompressionKind.Recovery => "recovery",
        _ => "max",
    };

    // ===================================================================================================
    // Scripts PowerShell
    // ===================================================================================================

    /// <summary>
    /// <see cref="Script"/> qui lance dism.exe : la sortie du script est analysée comme celle de DISM (progression en
    /// pourcentage, ligne « Error: … »), car dism.exe hérite de la sortie standard de powershell.exe.
    /// </summary>
    private static PowerShellAction DismScript(PlanContext context, string description, string purpose, string body, params (string Name, object? Value)[] variables) =>
        Script(context, description, purpose, body, variables) with { OutputKind = ProcessOutputKind.Dism };

    /// <summary>
    /// Script Windows PowerShell 5.1 : variables (littéraux entre apostrophes), fonctions communes
    /// (<c>Templates/Dism/Common.ps1</c>) puis corps. Fins de ligne CRLF.
    /// </summary>
    private static PowerShellAction Script(PlanContext context, string description, string purpose, string body, params (string Name, object? Value)[] variables)
    {
        var builder = new StringBuilder();
        builder.Append("# NTLike : ").Append(purpose).Append('\n');
        builder.Append("$NtlDism = ").Append(PowerShellLiteral(context.Tools.DismPath)).Append('\n');
        builder.Append("$NtlDismLog = ").Append(PowerShellLiteral(context.Layout.DismLogFile)).Append('\n');
        foreach (var (name, value) in variables)
        {
            builder.Append('$').Append(name).Append(" = ").Append(PowerShellValue(value)).Append('\n');
        }

        builder.Append('\n').Append(Template("Common.ps1").TrimEnd()).Append("\n\n").Append(body.TrimEnd()).Append('\n');
        return new PowerShellAction(ToCrLf(builder.ToString())) { Description = description };
    }

    /// <summary>Littéral PowerShell entre apostrophes (les apostrophes, y compris typographiques, sont doublées).</summary>
    internal static string PowerShellLiteral(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var builder = new StringBuilder(value.Length + 2).Append('\'');
        foreach (var c in value)
        {
            if (c is '\'' or '\u2018' or '\u2019' or '\u201A' or '\u201B')
            {
                builder.Append(c);
            }

            builder.Append(c);
        }

        return builder.Append('\'').ToString();
    }

    /// <summary>Valeur PowerShell : chaîne, booléen, entier, tableau d'entiers ou de chaînes, table entier → chaîne.</summary>
    internal static string PowerShellValue(object? value) => value switch
    {
        null => "$null",
        PowerShellRaw raw => raw.Text,
        string text => PowerShellLiteral(text),
        bool flag => flag ? "$true" : "$false",
        int number => number.ToString(CultureInfo.InvariantCulture),
        IReadOnlyDictionary<int, string> map => map.Count == 0
            ? "@{}"
            : "@{ " + string.Join("; ", map.OrderBy(p => p.Key).Select(p => $"{p.Key.ToString(CultureInfo.InvariantCulture)} = {PowerShellLiteral(p.Value)}")) + " }",
        IEnumerable<int> numbers => "@(" + string.Join(", ", numbers.Select(n => n.ToString(CultureInfo.InvariantCulture))) + ")",
        IEnumerable<string> texts => "@(" + string.Join(", ", texts.Select(PowerShellLiteral)) + ")",
        _ => throw new ArgumentException($"Type de valeur PowerShell non pris en charge : {value.GetType().Name}", nameof(value)),
    };

    private static string ToCrLf(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Replace("\n", "\r\n", StringComparison.Ordinal);

    private static string Template(string name) =>
        TemplateCache.GetOrAdd(name, n => EmbeddedTemplates.ReadText("Dism/" + n).Replace("\r\n", "\n", StringComparison.Ordinal));

    // ===================================================================================================
    // Divers
    // ===================================================================================================

    /// <summary>Ajoute un problème sauf s'il existe déjà (même code, message et chemin) : les planificateurs par édition sont appelés plusieurs fois.</summary>
    private static void AddIssueOnce(PlanContext context, IssueSeverity severity, string code, string message, string? path = null, string? detail = null)
    {
        var issue = ShortText.Fit(new ValidationIssue(severity, code, message) { Path = path, Detail = detail });
        if (!context.Issues.Contains(issue))
        {
            context.Issues.Add(issue);
        }
    }

    [GeneratedRegex(@"^[A-Za-z]{2,3}(-[A-Za-z0-9]{2,8})*(_[A-Za-z0-9]+)?$", RegexOptions.CultureInvariant)]
    private static partial Regex LocaleNameRegex();

    [GeneratedRegex(@"^[0-9A-Fa-f]{4}:([0-9A-Fa-f]{8}|\{[0-9A-Fa-f]{8}(-[0-9A-Fa-f]{4}){3}-[0-9A-Fa-f]{12}\}\{[0-9A-Fa-f]{8}(-[0-9A-Fa-f]{4}){3}-[0-9A-Fa-f]{12}\})$", RegexOptions.CultureInvariant)]
    private static partial Regex InputLocaleRegex();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9 .()+\-_]{0,127}$", RegexOptions.CultureInvariant)]
    private static partial Regex TimeZoneRegex();

    /// <summary>Fragment PowerShell déjà formé (inséré tel quel).</summary>
    private sealed record PowerShellRaw(string Text);

    private sealed record OutputLayout(string WorkingImage, string FinalImage, InstallImageFormat Format, bool IsMedia, bool WorkingOwned);

    private sealed record FinalizationPlan(
        bool NeedsExport,
        IReadOnlyList<int>? ExportIndexes,
        bool VerifyIndexes,
        bool EditionsComplete,
        IReadOnlyList<FinalEdition> Editions,
        bool RemovesOtherEditions)
    {
        /// <summary>L'édition source fait partie de l'image finale.</summary>
        public bool Keeps(int index) => !RemovesOtherEditions || Editions.Any(e => e.SourceIndex == index);
    }
}
