using System.Xml;
using System.Xml.Linq;
using Ntlike.Core.Dism;
using Ntlike.Core.Domain;
using Ntlike.Core.Files;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Unattend;

/// <summary>Édition sélectionnée par le fichier de réponses du support.</summary>
/// <param name="FinalIndex">Index dans install.wim final (<c>/IMAGE/INDEX</c>), ou null (aucune sélection).</param>
/// <param name="SourceIndex">Index dans l'image source.</param>
/// <param name="Info">Informations connues sur l'édition.</param>
public sealed record MediaEditionSelection(int? FinalIndex, int? SourceIndex, WimImageInfo? Info);

/// <summary>
/// Placement des fichiers de réponses (planificateur pur : aucun accès au disque, fichier personnalisé et blob de jonction
/// lus par <see cref="PlanContext.Inputs"/>).
/// </summary>
/// <remarks>
/// <para>
/// <see cref="EmbedInImage"/> écrit <c>Windows\Panther\unattend.xml</c> (passes specialize et oobeSystem) dans chaque édition
/// montée ; <see cref="WriteMediaAnswerFile"/> écrit <c>autounattend.xml</c> (toutes les passes) à la racine du support, ou
/// dans le dossier de sortie quand la source est un simple fichier WIM. Les fichiers générés (texte ASCII déclaré
/// <c>utf-8</c>, écrit sans BOM : <see cref="UnattendDocument.FileEncoding"/>) sont marqués sensibles s'ils contiennent un
/// secret.
/// </para>
/// <para>
/// Un fichier personnalisé (<see cref="UnattendOptions.CustomAnswerFile"/>) est vérifié (XML bien formé, racine
/// <c>unattend</c> de l'espace de noms <c>urn:schemas-microsoft-com:unattend</c>) puis copié tel quel, à la place du
/// fichier généré.
/// </para>
/// </remarks>
public static class UnattendPlanner
{
    /// <summary>Nom du fichier de réponses lu par le programme d'installation à la racine d'un support.</summary>
    public const string MediaAnswerFileName = "autounattend.xml";

    /// <summary>
    /// Supprime les fichiers de réponses déjà dans l'édition montée : tous si <c>Unattend.RemoveExisting</c>, sinon ceux que Windows
    /// lirait à la place du fichier intégré.
    /// </summary>
    public static IEnumerable<PlanStep> RemoveExisting(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var options = context.Preset.Unattend;
        if (context.Target is not { Kind: ImageTargetKind.Install } target)
        {
            return [];
        }

        var embeds = options.Enabled && options.EmbedInImage;
        var files = options.RemoveExisting ? ImageAnswerFiles.Locations
            : embeds ? [.. ImageAnswerFiles.Locations.Where(l => WinPath.IsUnder(l, ImageAnswerFiles.FirstFolder))]
            : [];
        return files.Count == 0 ? [] :
        [
            new PlanStep
            {
                Id = context.StepId("unattend.remove"),
                Title = "Suppression de l'ancien fichier de réponses de l'image",
                Phase = PlanPhase.Files,
                TargetLabel = target.Label,
                Actions = [.. files.Select(f => new DeletePathAction(context.InImage(f)) { Recurse = false, TakeOwnership = true, Description = $"Supprime {f} de l'image" })],
            },
        ];
    }

    /// <summary>Écrit <c>Windows\Panther\unattend.xml</c> dans l'édition montée si <c>Unattend.EmbedInImage</c>.</summary>
    public static IEnumerable<PlanStep> EmbedInImage(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var options = context.Preset.Unattend;
        var target = context.Target;
        if (!options.Enabled || !options.EmbedInImage || target is null || target.Kind != ImageTargetKind.Install)
        {
            return [];
        }

        if (options.WriteToMedia)
        {
            PlanIssues.AddOnce(
                context,
                IssueSeverity.Warning,
                UnattendIssueCodes.EmbeddedAndMedia,
                "Depuis le support, autounattend.xml remplacera le fichier de réponses intégré à l'image.",
                "unattend.embedInImage",
                detail: "Le même fichier est écrit aux deux endroits.");
        }

        var destination = context.InImage(ImagePaths.PantherUnattend);
        if (!string.IsNullOrWhiteSpace(options.CustomAnswerFile))
        {
            return CustomAnswerFile(context, destination, media: false, context.Contributions);
        }

        var request = new UnattendRequest
        {
            Scenario = UnattendScenario.ImageEmbedded,
            Options = options,
            Domain = context.Preset.Domain,
            Architecture = target.Architecture,
            Build = target.Build,
            TargetImage = target.Info,
            HasNameScript = true,
            Secrets = context.Secrets,
            OfflineDomainBlob = ReadBlob(context, out var blobReported),
            ExtraSpecializeCommands = context.Contributions.SpecializeCommands.ToList(),
            NetworkAdapters = context.Preset.Additions.NetworkAdapters,
            ExtraFirstLogonCommands = context.Contributions.FirstLogonCommands.ToList(),
            FirstLogonCommandsInImage = context.Contributions.RunsFirstLogonCommands,
        };
        var document = Generate(context, request, blobReported);
        return
        [
            new PlanStep
            {
                Id = context.StepId("unattend.embed"),
                Title = "Fichier de réponses intégré (Windows\\Panther\\unattend.xml)",
                Phase = PlanPhase.Unattend,
                TargetLabel = target.Label,
                Actions =
                [
                    new WriteTextFileAction(destination, document.Text)
                    {
                        Encoding = UnattendDocument.FileEncoding,
                        Overwrite = true,
                        Sensitive = document.ContainsSecrets,
                    },
                ],
            },
        ];
    }

    /// <summary>Écrit <c>autounattend.xml</c> à la racine du support si <c>Unattend.WriteToMedia</c>.</summary>
    public static IEnumerable<PlanStep> WriteMediaAnswerFile(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var options = context.Preset.Unattend;
        if (!options.Enabled || !options.WriteToMedia)
        {
            return [];
        }

        string destination;
        if (context.MediaRoot is { } media)
        {
            destination = WinPath.Combine(media, MediaAnswerFileName);
        }
        else
        {
            destination = WinPath.Combine(context.Layout.OutputDirectory, MediaAnswerFileName);
            PlanIssues.AddOnce(
                context,
                IssueSeverity.Info,
                UnattendIssueCodes.MediaFileInOutput,
                "autounattend.xml est écrit à part : copiez-le à la racine de la clé USB ou de l'ISO.",
                "unattend.writeToMedia",
                detail: $"La source n'est pas un support Windows complet. Fichier : {destination}.");
        }

        var contributions = context.LastEditionContributions ?? new PlanContributions();
        if (!string.IsNullOrWhiteSpace(options.CustomAnswerFile))
        {
            return CustomAnswerFile(context, destination, media: true, contributions);
        }

        var selection = SelectMediaEdition(context);
        var editions = PlanBuilder.ResolveEditions(context.Request);
        var builds = editions.Select(e => e.Info?.Build).Distinct().ToList();
        var request = new UnattendRequest
        {
            Scenario = UnattendScenario.MediaInstall,
            Options = options,
            Domain = context.Preset.Domain,
            Architecture = selection.Info?.Architecture is { } architecture && architecture != ImageArchitecture.Unknown
                ? architecture
                : GuessArchitecture(context.Request),
            Build = selection.Info?.Build ?? (builds.Count == 1 ? builds[0] : null),
            TargetImage = selection.Info,
            HasNameScript = true,
            Secrets = context.Secrets,
            OfflineDomainBlob = ReadBlob(context, out var blobReported),
            InstallImageIndex = selection.FinalIndex,
            UseResolvedEdition = true,
            Media = context.MediaRoot is null ? null : context.Preset.Media,
            ExtraWinPECommands = contributions.WinPECommands.ToList(),
            ExtraSpecializeCommands = contributions.SpecializeCommands.ToList(),
            NetworkAdapters = context.Preset.Additions.NetworkAdapters,
            ExtraFirstLogonCommands = contributions.FirstLogonCommands.ToList(),
            FirstLogonCommandsInImage = contributions.RunsFirstLogonCommands,
        };
        var document = Generate(context, request, blobReported);
        return
        [
            new PlanStep
            {
                Id = context.StepId("unattend.media"),
                Title = "Fichier de réponses du support (autounattend.xml)",
                Phase = PlanPhase.Media,
                Actions =
                [
                    new WriteTextFileAction(destination, document.Text)
                    {
                        Encoding = UnattendDocument.FileEncoding,
                        Overwrite = true,
                        Sensitive = document.ContainsSecrets,
                    },
                ],
            },
        ];
    }

    /// <summary>
    /// Édition installée par <c>autounattend.xml</c> : <c>EditionIndex</c>, sinon <c>EditionName</c> (nom dans l'image finale,
    /// sinon nom d'origine), sinon l'unique édition traitée. L'index final et les noms viennent de
    /// <see cref="ImagePlanner.DescribeFinalInstallImage"/>, qui renumérote les éditions quand d'autres sont supprimées
    /// (<c>Output.RemoveOtherEditions</c>).
    /// </summary>
    public static MediaEditionSelection SelectMediaEdition(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var options = context.Preset.Unattend;
        var final = ImagePlanner.DescribeFinalInstallImage(context);
        var processed = PlanBuilder.ResolveEditions(context.Request);
        var known = context.Request.KnownImages;
        var none = new MediaEditionSelection(null, null, null);

        int? requested = null;
        if (options.EditionIndex is { } index)
        {
            if (!string.IsNullOrWhiteSpace(options.EditionName))
            {
                PlanIssues.AddOnce(
                    context,
                    IssueSeverity.Warning,
                    UnattendIssueCodes.EditionIndexAndName,
                    "L'édition est indiquée par index et par nom : l'index est utilisé.",
                    "unattend.editionName");
            }

            if (index < 1)
            {
                PlanIssues.AddOnce(
                    context,
                    IssueSeverity.Error,
                    UnattendIssueCodes.EditionIndexInvalid,
                    $"Édition n° {index} : 1 ou plus attendu. L'installation demandera l'édition.",
                    "unattend.editionIndex");
                return none;
            }

            requested = index;
        }
        else if (!string.IsNullOrWhiteSpace(options.EditionName))
        {
            var name = options.EditionName.Trim();
            requested = final.Editions.FirstOrDefault(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase))?.SourceIndex
                ?? known.FirstOrDefault(i => i.IsNamed(name))?.Index;
            if (requested is null)
            {
                PlanIssues.AddOnce(
                    context,
                    IssueSeverity.Warning,
                    UnattendIssueCodes.EditionUnknown,
                    known.Count == 0
                        ? $"Édition {ShortText.Quote(name)} non vérifiable : l'installation demandera l'édition."
                        : $"Aucune édition ne s'appelle {ShortText.Quote(name)} : l'installation demandera l'édition.",
                    "unattend.editionName");
                return none;
            }
        }

        if (requested is { } selected)
        {
            var info = processed.FirstOrDefault(e => e.Index == selected).Info ?? known.FirstOrDefault(i => i.Index == selected);
            var finalIndex = final.FinalIndexOf(selected);
            if (known.Count > 0 && info is null)
            {
                PlanIssues.AddOnce(
                    context,
                    IssueSeverity.Warning,
                    UnattendIssueCodes.EditionUnknown,
                    $"L'image n'a pas d'édition n° {selected} : l'installation demandera l'édition.",
                    "unattend.editionIndex",
                    detail: $"Éditions : {string.Join(", ", known.Select(i => i.Index).Order())}.");
                return none;
            }

            if (processed.Any(e => e.Index == selected))
            {
                return new MediaEditionSelection(finalIndex, selected, info);
            }

            if (finalIndex is null)
            {
                PlanIssues.AddOnce(
                    context,
                    IssueSeverity.Error,
                    UnattendIssueCodes.EditionNotProcessed,
                    $"L'édition n° {selected} à installer sera supprimée de l'image : l'installation demandera l'édition.",
                    "unattend.editionIndex",
                    detail: "Les éditions non traitées sont supprimées.");
                return none;
            }

            PlanIssues.AddOnce(
                context,
                IssueSeverity.Warning,
                UnattendIssueCodes.EditionNotProcessed,
                $"L'édition n° {selected} à installer n'est pas traitée par ce preset : elle sera d'origine.",
                "unattend.editionIndex");
            return new MediaEditionSelection(finalIndex, selected, info);
        }

        // Aucune sélection demandée : l'unique édition traitée est retenue si elle est connue avec certitude.
        var certain = context.Request.Indexes.Count > 0 || known.Count > 0 || context.Preset.Output.RemoveOtherEditions;
        if (processed.Count == 1 && certain && final.FinalIndexOf(processed[0].Index) is { } onlyIndex)
        {
            var only = processed[0];
            PlanIssues.AddOnce(
                context,
                IssueSeverity.Info,
                UnattendIssueCodes.EditionSelection,
                $"L'édition n° {only.Index} sera installée : c'est la seule traitée.",
                "unattend.editionIndex",
                detail: $"{(only.Info?.Name is { Length: > 0 } n ? n + ", i" : "I")}ndex {onlyIndex} dans l'image finale.");
            return new MediaEditionSelection(onlyIndex, only.Index, only.Info);
        }

        PlanIssues.AddOnce(
            context,
            IssueSeverity.Info,
            UnattendIssueCodes.EditionSelection,
            "L'installation demandera l'édition.",
            "unattend.editionIndex");
        return none;
    }

    private static ImageArchitecture GuessArchitecture(BuildRequest request)
    {
        var known = request.KnownImages.Select(i => i.Architecture).FirstOrDefault(a => a != ImageArchitecture.Unknown);
        return known == ImageArchitecture.Unknown ? ImageArchitecture.Amd64 : known;
    }

    /// <summary>Blob de jonction hors ligne à insérer dans le fichier (méthode Unattend), lu par <see cref="DomainBlobInput"/>.</summary>
    internal static string? ReadBlob(PlanContext context, out bool reported)
    {
        reported = false;
        var domain = context.Preset.Domain;
        if (domain.Mode != DomainJoinMode.OfflineBlob || domain.BlobMethod != OfflineBlobMethod.Unattend)
        {
            return null;
        }

        var read = DomainBlobInput.Read(context);
        if (read.State == DomainBlobState.Unchecked)
        {
            PlanIssues.AddOnce(context, DomainBlobInput.Unavailable(read));
        }

        // Toute autre raison d'absence est déjà signalée (fichier non indiqué, introuvable ou invalide).
        reported = read.State != DomainBlobState.Valid;
        return read.Blob;
    }

    /// <summary>Génère un fichier de réponses et consigne ses problèmes, une seule fois chacun.</summary>
    /// <param name="context">Contexte de planification.</param>
    /// <param name="request">Demande de génération.</param>
    /// <param name="blobReported">L'absence du blob de jonction est déjà signalée (voir <see cref="ReadBlob"/>).</param>
    /// <param name="ignoredCodes">Codes que l'appelant signale déjà en d'autres termes.</param>
    internal static UnattendDocument Generate(PlanContext context, UnattendRequest request, bool blobReported, IReadOnlyCollection<string>? ignoredCodes = null)
    {
        var document = new UnattendGenerator().GenerateDocument(request);
        PlanIssues.AddOnce(
            context,
            document.Issues.Where(i => !(blobReported && i.Code == DomainIssueCodes.BlobNotProvided) && ignoredCodes?.Contains(i.Code) != true));
        return document;
    }

    /// <summary>Copie d'un fichier de réponses personnalisé, vérifié quand les entrées sont lisibles.</summary>
    private static IEnumerable<PlanStep> CustomAnswerFile(PlanContext context, string destination, bool media, PlanContributions contributions)
    {
        var options = context.Preset.Unattend;
        var source = context.ExpandTokens(options.CustomAnswerFile!.Trim());
        var secrets = AnswerFileSecrets.Unverified;
        if (context.Inputs.IsAvailable)
        {
            if (!context.Inputs.FileExists(source))
            {
                PlanIssues.AddOnce(
                    context,
                    IssueSeverity.Error,
                    UnattendIssueCodes.CustomFileMissing,
                    $"Fichier de réponses personnalisé introuvable : {source}.",
                    "unattend.customAnswerFile");
                return [];
            }

            var bytes = context.Inputs.TryReadBytes(source);
            var hasWindowsPE = false;
            var error = bytes is null ? "fichier illisible" : CheckCustomAnswerFile(bytes, out hasWindowsPE);
            if (bytes is null || error is not null)
            {
                PlanIssues.AddOnce(
                    context,
                    IssueSeverity.Error,
                    UnattendIssueCodes.CustomFileInvalid,
                    $"Fichier de réponses personnalisé invalide : {error}.",
                    "unattend.customAnswerFile");
                return [];
            }

            var text = PlanInputText.Decode(bytes);
            secrets = AnswerFileSecretScan.Find(text);
            if (SMode.IsRequiredBy(text))
            {
                PlanIssues.AddOnce(
                    context,
                    IssueSeverity.Warning,
                    UnattendIssueCodes.SModeRequired,
                    "Le fichier de réponses personnalisé met Windows en mode S.",
                    "unattend.customAnswerFile",
                    "Seules les applications du Microsoft Store s'ouvriront.");
            }
            if (media && !hasWindowsPE)
            {
                PlanIssues.AddOnce(
                    context,
                    IssueSeverity.Warning,
                    UnattendIssueCodes.CustomFileWithoutWindowsPE,
                    "Fichier de réponses sans passe windowsPE : le programme d'installation ne le copie pas dans Windows.",
                    "unattend.customAnswerFile",
                    detail: "Intégrez-le à l'image, ou placez-le dans sources\\$OEM$\\$$\\Panther\\unattend.xml.");
            }
        }
        else
        {
            PlanIssues.AddOnce(
                context,
                IssueSeverity.Warning,
                UnattendIssueCodes.CustomFileUnchecked,
                $"Fichier de réponses non vérifié, copié tel quel : {ShortText.Path(source, 60)}",
                "unattend.customAnswerFile");
        }

        PlanIssues.AddOnce(
            context,
            IssueSeverity.Info,
            UnattendIssueCodes.CustomFileIgnoresSettings,
            "Fichier de réponses personnalisé copié tel quel : les autres réglages de la page ne s'appliquent pas.",
            "unattend.customAnswerFile");
        if (contributions.WinPECommands.Count + contributions.SpecializeCommands.Count + contributions.FirstLogonCommands.Count > 0)
        {
            PlanIssues.AddOnce(
                context,
                IssueSeverity.Warning,
                UnattendIssueCodes.CustomFileIgnoresSettings,
                "Les commandes du déploiement et de la post-installation ne sont pas ajoutées au fichier personnalisé.",
                "unattend.customAnswerFile");
        }

        var copy = new CopyAction(source, destination) { Recurse = false, Overwrite = true, Sensitive = secrets != AnswerFileSecrets.None };
        return
        [
            new PlanStep
            {
                Id = context.StepId(media ? "unattend.media-custom" : "unattend.embed-custom"),
                Title = media ? "Fichier de réponses personnalisé du support (autounattend.xml)" : "Fichier de réponses personnalisé intégré (Windows\\Panther\\unattend.xml)",
                Phase = media ? PlanPhase.Media : PlanPhase.Unattend,
                TargetLabel = context.Target?.Label,
                Actions = WinPath.GetDirectoryName(destination) is { } parent ? [new CreateDirectoryAction(parent), copy] : [copy],
            },
        ];
    }

    /// <summary>
    /// Vérifie un fichier de réponses : XML bien formé (DTD refusée), racine <c>unattend</c> de l'espace de noms
    /// <c>urn:schemas-microsoft-com:unattend</c>. Retourne la raison de l'invalidité, ou null.
    /// </summary>
    /// <param name="bytes">Contenu du fichier.</param>
    /// <param name="hasWindowsPE">Le fichier contient une passe <c>windowsPE</c>.</param>
    public static string? CheckCustomAnswerFile(byte[] bytes, out bool hasWindowsPE)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        hasWindowsPE = false;
        XDocument document;
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            using var reader = XmlReader.Create(stream, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                IgnoreComments = true,
            });
            document = XDocument.Load(reader);
        }
        catch (XmlException ex)
        {
            return $"XML mal formé (ligne {ex.LineNumber}, colonne {ex.LinePosition})";
        }

        var root = document.Root;
        if (root is null || root.Name != UnattendXml.Ns + "unattend")
        {
            return "la racine n'est pas un élément « unattend » de Windows";
        }

        hasWindowsPE = root.Elements(UnattendXml.Ns + "settings")
            .Any(s => string.Equals((string?)s.Attribute("pass"), "windowsPE", StringComparison.Ordinal));
        return null;
    }
}
