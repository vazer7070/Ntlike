using System.Globalization;
using System.Text.RegularExpressions;
using Ntlike.Core.Components;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Serialization;
using Ntlike.Core.Updates;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.App.Services.Integrate;

/// <summary>Ce que désigne le chemin d'un paquet de mise à jour sur l'ordinateur.</summary>
public enum UpdatePathState
{
    /// <summary>Chemin vide, ou qui dépend d'un support qui n'est pas ouvert : rien n'a pu être vérifié.</summary>
    Unknown,

    File,

    Folder,

    Missing,
}

/// <summary>Contenu d'un paquet de la liste : fichier classé, ou fichiers trouvés dans le dossier.</summary>
/// <param name="Path">Chemin examiné, ou null si un jeton n'a pas de valeur.</param>
/// <param name="Files">Fichiers .msu et .cab classés (un seul pour un fichier).</param>
/// <param name="Issues">Problèmes propres à ce paquet.</param>
public sealed record UpdatePackageAnalysis(string? Path, UpdatePathState State, IReadOnlyList<UpdateFileInfo> Files, IReadOnlyList<ValidationIssue> Issues);

/// <summary>Étape de l'intégration dans une image, telle qu'elle figurera dans le plan.</summary>
/// <param name="Details">Commandes de l'étape, si le titre ne suffit pas.</param>
/// <param name="IsUpdate">Faux pour les étapes d'autres pages (activation de fonctionnalités, capacités) affichées pour situer l'ordre.</param>
public sealed record UpdateOrderStep(int Number, string Title, IReadOnlyList<string> Details, bool IsUpdate);

/// <summary>Ordre d'intégration dans une image.</summary>
/// <param name="Notice">Avertissement si l'image ne sera pas traitée (réglage de la page « Images de démarrage »), sinon null.</param>
public sealed record UpdateOrderImage(string Title, string? Notice, IReadOnlyList<UpdateOrderStep> Steps);

/// <summary>Résultat de l'analyse de la liste des mises à jour.</summary>
/// <param name="Packages">Un résultat par paquet, dans l'ordre du preset.</param>
/// <param name="Issues">Remarques qui ne concernent pas un paquet précis.</param>
public sealed record UpdateAnalysis(IReadOnlyList<UpdatePackageAnalysis> Packages, IReadOnlyList<UpdateOrderImage> Images, IReadOnlyList<ValidationIssue> Issues)
{
    public static UpdateAnalysis Empty { get; } = new([], [], []);
}

/// <summary>Données d'une analyse, copiées de la session pour être lues hors du fil de l'interface.</summary>
public sealed record UpdateAnalysisRequest
{
    /// <summary>Copie des sections du preset qui déterminent l'ordre (mises à jour, fonctionnalités, images de démarrage).</summary>
    public required Preset Preset { get; init; }

    public required IntegrationPaths Paths { get; init; }

    /// <summary>Source choisie, ou null : un support complet est alors supposé.</summary>
    public string? SourcePath { get; init; }

    public WimImageInfo? Edition { get; init; }

    public static UpdateAnalysisRequest FromSession(ProjectSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        var source = session.Preset;
        var copy = NtlikeJson.Clone(new Preset { Name = source.Name, Updates = source.Updates, Features = source.Features, BootImage = source.BootImage });

        // Les applications sont provisionnées après les mises à jour, sans effet sur leur ordre.
        copy.Features.AddAppx = [];
        return new UpdateAnalysisRequest
        {
            Preset = copy,
            Paths = IntegrationPaths.FromSession(session),
            SourcePath = session.SourcePath,
            Edition = session.SelectedEdition,
        };
    }
}

/// <summary>
/// Analyse de la liste des mises à jour : contenu des dossiers, type de chaque paquet et ordre d'intégration dans chaque
/// image. L'ordre n'est pas recalculé ici : il est obtenu des planificateurs qui produiront le plan
/// (<see cref="UpdatePlanner"/>, <see cref="ComponentPlanner"/>), l'aperçu ne peut donc pas en différer.
/// </summary>
public static partial class UpdateAnalyzer
{
    /// <summary>Nombre de commandes listées par étape.</summary>
    private const int MaxDetails = 15;

    private const string CodePrefix = "NTL-UPD-";

    /// <summary>« Images qui ne seront pas traitées » : remplacé par <see cref="UpdateOrderImage.Notice"/>, plus lisible.</summary>
    private const string UnprocessedTargetsCode = "NTL-UPD-102";

    public static UpdateAnalysis Analyze(UpdateAnalysisRequest request, IPlanInputs inputs, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(inputs);
        var cached = new AnalysisInputs(inputs, cancellationToken);
        var preset = request.Preset;
        var context = CreateContext(request, cached);
        var images = PreviewOrder(context, request.Edition, cancellationToken);
        var issues = PresetValidator.Validate(preset, PresetValidationContexts.FromCatalogs(request.Edition))
            .Where(i => i.Path?.StartsWith("updates", StringComparison.Ordinal) == true)
            .Concat(context.Issues.Where(i => i.Code.StartsWith(CodePrefix, StringComparison.Ordinal)))
            .Where(i => i.Code != UnprocessedTargetsCode)
            .ToList();

        var packages = new List<UpdatePackageAnalysis>();
        for (var i = 0; i < preset.Updates.Packages.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var index = i;
            packages.Add(Inspect(preset.Updates.Packages[i], request.Paths, cached, issues.Where(issue => PackageIndex(issue.Path) == index).ToList()));
        }

        return new UpdateAnalysis(packages, images, issues.Where(i => PackageIndex(i.Path) is null).ToList());
    }

    /// <summary>Fichiers .msu et .cab d'un dossier, comme les trouvera la construction du plan (catalogues WSUSSCAN.cab exclus).</summary>
    private static List<string> EnumeratePackages(IPlanInputs inputs, string directory, bool recurse) =>
        UpdateClassifier.PackageExtensions
            .SelectMany(extension => inputs.EnumerateFiles(directory, "*" + extension, recurse))
            .Where(f => UpdateClassifier.PackageExtensions.Contains(WinPath.GetExtension(f).ToLowerInvariant()))
            .Where(f => !UpdateClassifier.IgnoredFileNames.Contains(WinPath.GetFileName(f).ToLowerInvariant()))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static UpdatePackageAnalysis Inspect(UpdatePackage? package, IntegrationPaths paths, IPlanInputs inputs, IReadOnlyList<ValidationIssue> issues)
    {
        if (package is null || paths.Resolve(package.Path) is not { } path)
        {
            return new UpdatePackageAnalysis(null, UpdatePathState.Unknown, [], issues);
        }

        if (inputs.FileExists(path))
        {
            return new UpdatePackageAnalysis(path, UpdatePathState.File, [UpdateClassifier.Classify(path, package.Kind)], issues);
        }

        if (inputs.DirectoryExists(path))
        {
            var files = EnumeratePackages(inputs, path, package.Recurse).Select(f => UpdateClassifier.Classify(f, package.Kind, path)).ToList();
            return new UpdatePackageAnalysis(path, UpdatePathState.Folder, files, issues);
        }

        return new UpdatePackageAnalysis(path, UpdatePathState.Missing, [], issues);
    }

    private static PlanContext CreateContext(UpdateAnalysisRequest request, IPlanInputs inputs)
    {
        var layout = new WorkspaceLayout(request.Paths.WorkspaceRoot);
        var build = new BuildRequest
        {
            SourcePath = string.IsNullOrWhiteSpace(request.SourcePath) ? layout.MediaDirectory : request.SourcePath,
            WorkspaceRoot = layout.Root,
            PresetDirectory = request.Paths.PresetDirectory,
            Indexes = [request.Edition?.Index ?? 1],
            KnownImages = request.Edition is { } edition ? [edition] : [],
        };
        return new PlanContext(request.Preset, build, layout, SecretResolver.Basic, inputs: inputs);
    }

    private static List<UpdateOrderImage> PreviewOrder(PlanContext context, WimImageInfo? edition, CancellationToken cancellationToken)
    {
        var updates = context.Preset.Updates;
        var targets = updates.Packages.Where(p => p is { Enabled: true }).Aggregate(ImageTargets.None, (all, p) => all | p.Targets);
        if (updates.StartComponentCleanup)
        {
            targets |= ImageTargets.Install;
        }

        var boot = context.Preset.BootImage;
        var result = new List<UpdateOrderImage>();
        Add(ImageTargets.Install, ImageTargetKind.Install, "Image d'installation" + (edition?.Name is { Length: > 0 } name ? $" ({name})" : string.Empty), null);
        Add(ImageTargets.WinRE, ImageTargetKind.WinRE, "Environnement de récupération (WinRE)", boot.ServiceWinRE ? null : "le traitement de WinRE est désactivé");
        Add(ImageTargets.BootWinPE, ImageTargetKind.BootWinPE, "boot.wim, index 1 (Windows PE)", BootNotice(boot.ProcessWinPE));
        Add(ImageTargets.BootSetup, ImageTargetKind.BootSetup, "boot.wim, index 2 (programme d'installation)", BootNotice(boot.ProcessSetup));
        return result;

        string? BootNotice(bool processed) =>
            context.MediaRoot is null ? "la source ne contient pas de boot.wim"
            : !boot.Enabled ? "le traitement de boot.wim est désactivé"
            : !processed ? "le traitement de cet index est désactivé"
            : null;

        void Add(ImageTargets flag, ImageTargetKind kind, string title, string? reason)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if ((targets & flag) == ImageTargets.None)
            {
                return;
            }

            context.BeginEdition(CreateTarget(context, edition, kind));
            var steps = UpdatePlanner.IntegrateUpdates(context).ToList();
            if (kind == ImageTargetKind.Install)
            {
                steps.AddRange(ComponentPlanner.EnableFeatures(context));
                steps.AddRange(UpdatePlanner.Cleanup(context));
            }

            context.EndEdition();

            // La mise à jour cumulative est souvent appliquée plusieurs fois : ses détails ne sont donnés que la première fois.
            var shown = new HashSet<string>(StringComparer.Ordinal);
            result.Add(new UpdateOrderImage(
                title,
                reason is null ? null : $"Ces étapes ne seront pas exécutées : {reason}.",
                steps.Select((s, i) => new UpdateOrderStep(
                    i + 1,
                    IntegrationText.WithoutHash(s.Title),
                    Details(s).Where(shown.Add).ToList(),
                    s.Phase != PlanPhase.EnableFeatures && !s.Id.Contains("capabilit", StringComparison.Ordinal))).ToList()));
        }
    }

    private static ImageTarget CreateTarget(PlanContext context, WimImageInfo? edition, ImageTargetKind kind)
    {
        var architecture = edition?.Architecture is { } known && known != ImageArchitecture.Unknown ? known : ImageArchitecture.Amd64;
        return new ImageTarget
        {
            Kind = kind,
            ImageFile = context.InstallImagePath,
            Index = kind switch
            {
                ImageTargetKind.Install => edition?.Index ?? 1,
                ImageTargetKind.BootSetup => 2,
                _ => 1,
            },
            Name = kind == ImageTargetKind.Install ? edition?.Name : null,
            Info = kind == ImageTargetKind.Install ? edition : null,
            Architecture = architecture,
            Build = kind is ImageTargetKind.Install or ImageTargetKind.WinRE ? edition?.Build : null,
            MountDirectory = context.Layout.MountDirectoryFor(kind),
        };
    }

    /// <summary>Descriptions des commandes d'une étape, sauf si elles ne font que répéter son titre.</summary>
    private static List<string> Details(PlanStep step)
    {
        const string add = "Ajoute ";
        const string capability = "la capacité ";
        var isList = step.Actions.All(a => a.Description?.StartsWith(add, StringComparison.Ordinal) == true);
        var descriptions = step.Actions
            .Select(a => a.Description)
            .OfType<string>()
            .Where(d => !(d.StartsWith(add, StringComparison.Ordinal) && step.Title.Contains(d[add.Length..], StringComparison.Ordinal)))
            .Select(d => d.StartsWith(add + capability, StringComparison.Ordinal) ? d[(add.Length + capability.Length)..]
                : isList && step.Actions.Count > 1 ? d[add.Length..]
                : d)
            .Select(IntegrationText.WithoutHash)
            .ToList();
        if (descriptions.Count > MaxDetails)
        {
            var rest = descriptions.Count - MaxDetails;
            descriptions.RemoveRange(MaxDetails, rest);
            descriptions.Add($"… et {IntegrationText.Count(rest, "autre")}");
        }

        return descriptions;
    }

    /// <summary>Index du paquet désigné par un chemin de propriété (<c>updates.packages[3].path</c>), ou null.</summary>
    private static int? PackageIndex(string? path) =>
        path is not null && PackagePath().Match(path) is { Success: true } match
            ? int.Parse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture)
            : null;

    [GeneratedRegex(@"^updates\.packages\[(\d{1,6})\]")]
    private static partial Regex PackagePath();
}
