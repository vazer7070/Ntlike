using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Ntlike.Core.Commands;
using Ntlike.Core.Components;
using Ntlike.Core.Components.Protections;
using Ntlike.Core.Execution;
using Ntlike.Core.Files;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Reports;
using Ntlike.Core.Unattend;
using Ntlike.Core.Updates;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Dism;

/// <summary>Édition gardée après ses mises à jour, au moment du point de reprise.</summary>
/// <param name="Path">Fichier .wim d'une seule édition.</param>
/// <param name="Bytes">Taille.</param>
/// <param name="Date">Date de la construction qui l'a gardée.</param>
public sealed record ServicedImage(string Path, long Bytes, DateTime Date);

/// <summary>
/// Éditions gardées d'une construction à l'autre (<see cref="UpdateOptions.KeepServicedImage"/>). Retraits, mises à jour, pilotes et
/// applications prennent l'essentiel d'une construction ; si aucun n'a changé, l'édition repart de ce fichier.
/// </summary>
/// <remarks>
/// Le nom du fichier est l'empreinte de tout ce qui a fait l'image : la source, les commandes de l'utilisateur qui la préparent, chaque étape
/// jusqu'au point de reprise, et la taille et la date des fichiers que ces étapes lisent. Le moindre changement donne un autre nom.
/// </remarks>
public static partial class ServicedImages
{
    private const string Format = "2";
    private const string InventoryExtension = ".inventaire.json";
    private const string ProtectionsExtension = ".protections.json";

    /// <summary>Dossier des éditions gardées.</summary>
    public static string FolderOf(string workspaceRoot) => WinPath.Combine(workspaceRoot, "Images", "Gardees");

    /// <summary>Éditions gardées dans un espace de travail.</summary>
    public static IReadOnlyList<ServicedImage> List(string workspaceRoot)
    {
        var folder = Path.Combine(workspaceRoot, "Images", "Gardees");
        return Directory.Exists(folder)
            ? [.. new DirectoryInfo(folder).EnumerateFiles("*.wim").Where(f => Name().IsMatch(f.Name)).Select(f => new ServicedImage(f.FullName, f.Length, f.LastWriteTimeUtc))]
            : [];
    }

    /// <summary>Supprime les éditions gardées avant une date, toutes par défaut.</summary>
    /// <returns>Place libérée.</returns>
    public static long Clear(string workspaceRoot, TimeSpan? age = null, TimeProvider? time = null)
    {
        var limit = age is { } old ? (time ?? TimeProvider.System).GetUtcNow().UtcDateTime - old : DateTime.MaxValue;
        var freed = 0L;
        foreach (var image in List(workspaceRoot).Where(i => i.Date < limit))
        {
            foreach (var file in new[] { image.Path, Path.ChangeExtension(image.Path, InventoryExtension), Path.ChangeExtension(image.Path, ProtectionsExtension) })
            {
                File.Delete(file);
            }

            freed += image.Bytes;
        }

        return freed;
    }

    /// <summary>
    /// Termine la partie d'une édition que le point de reprise enregistre. Si elle a déjà été faite à l'identique, ses étapes sont retirées et
    /// l'édition gardée la remplace (<see cref="Restore"/>) ; sinon, donne le point de reprise, et ce qui garde l'édition.
    /// </summary>
    /// <param name="context">Plan en cours.</param>
    /// <param name="steps">Étapes du plan.</param>
    /// <param name="first">Première étape après le montage de l'édition.</param>
    internal static IReadOnlyList<PlanStep> Close(PlanContext context, List<PlanStep> steps, int first)
    {
        if (context.Preset.Updates?.KeepServicedImage != true || context.Target is not { Kind: ImageTargetKind.Install } target)
        {
            return [.. ResumePointPlanner.Keep(context)];
        }

        if (Obstacle(context, target) is { } obstacle)
        {
            PlanningSupport.AddIssueOnce(
                context, IssueSeverity.Info, UpdateIssueCodes.ServicedImageUnavailable, "Image mise à jour non gardée : " + obstacle, "updates.keepServicedImage");
            return [.. ResumePointPlanner.Keep(context)];
        }

        // La mise à jour du programme d'installation change le support, pas l'image : elle reste toujours à faire.
        var segment = steps.Skip(first).Where(s => s.Phase != PlanPhase.Media).ToList();
        var file = WinPath.Combine(FolderOf(context.Layout.Root), $"{PostSetupNames.Slug(context.Preset.Name, "image")}-{target.Index}-{Key(context, target, segment, [.. steps.Take(first)])}.wim");
        if (context.Inputs.FileExists(file) && !context.Request.ServicedIndexes.Contains(target.Index))
        {
            PlanningSupport.AddIssueOnce(
                context,
                IssueSeverity.Info,
                UpdateIssueCodes.ServicedImageUsed,
                $"{target.Label} : repart de l'image déjà mise à jour ({segment.Count} étapes en moins).",
                "updates.keepServicedImage",
                file);
            steps.RemoveAll(segment.Contains);
            context.ServicedImages.Add((target.Index, file));
            return Companions(context, target, file) is { Count: > 0 } companions
                ? [Step(context, target, "serviced-image.companions", "Inventaire de l'image d'origine", [.. companions.Select(c => new CopyAction(c.Kept, c.Used) { Recurse = false })], FailurePolicy.Continue)]
                : [];
        }

        return [.. ResumePointPlanner.Keep(context, always: true), Keep(context, target, file, segment.FirstOrDefault()?.Id)];
    }

    /// <summary>Met les éditions gardées à leur place dans l'image de travail, avant de la monter ; les autres éditions gardent leur index.</summary>
    internal static IEnumerable<PlanStep> Restore(PlanContext context)
    {
        if (context.ServicedImages.Count == 0)
        {
            yield break;
        }

        var working = ImagePlanner.WorkingInstallImage(context);
        var temporary = WinPath.Combine(context.Layout.TempDirectory, "global", "install-gardee.wim");
        var kept = context.ServicedImages.ToDictionary(i => i.Index, i => i.File);
        yield return new PlanStep
        {
            Id = context.StepId("install.serviced"),
            Title = "Reprise des éditions déjà mises à jour",
            Phase = PlanPhase.Prepare,
            IsLongRunning = true,
            DiskSpace = [new DiskSpaceNeed(temporary, DiskSpaceNeed.Media)],
            Actions =
            [
                new DeletePathAction(temporary) { Recurse = false },
                new CreateDirectoryAction(WinPath.GetDirectoryName(temporary)!),
                .. context.Request.KnownImages.Select(i => i.Index).Distinct().Order().Select(index => DismCommand.Create(
                    context,
                    kept.TryGetValue(index, out var file) ? DismArgs.ExportImage(file, 1, temporary) : DismArgs.ExportImage(working, index, temporary),
                    kept.ContainsKey(index) ? $"Édition {index} : image gardée" : $"Édition {index} : image d'origine")),
                ImagePlanner.MoveFile(context, temporary, working),
            ],
            Finally = [new DeletePathAction(temporary) { Recurse = false }],
            Report = [.. kept.OrderBy(k => k.Key).Select(k => new ReportEntry(ReportSections.Updates, ReportStatus.Info, $"Édition {k.Key}") { Detail = "Image gardée : " + k.Value })],
        };
    }

    private static PlanStep Keep(PlanContext context, ImageTarget target, string file, string? first)
    {
        // install.wim est monté : DISM exporte depuis une copie, celle du point de reprise s'il en garde une.
        var resume = context.Preset.Build.ResumePoint == ResumePointKind.Copy ? ResumePointPlanner.CopyFile(context, target) : null;
        var copy = resume ?? WinPath.Combine(context.Layout.TempDirectory, "global", "install-a-garder.wim");
        var export = WinPath.Combine(context.Layout.TempDirectory, "global", "edition-gardee.wim");
        return Step(
            context,
            target,
            "serviced-image.keep",
            "Conservation de l'image mise à jour",
            [
                new CreateDirectoryAction(WinPath.GetDirectoryName(export)!),
                new DeletePathAction(export) { Recurse = false },
                .. resume is null ? [new CopyAction(target.ImageFile, copy) { Recurse = false }] : (PlanAction[])[],
                DismCommand.Create(context, DismArgs.ExportImage(copy, target.Index, export), $"Export de l'édition {target.Index}"),
                .. Companions(context, target, file, always: true).Select(c => new CopyAction(c.Used, c.Kept) { Recurse = false }),
                ImagePlanner.MoveFile(context, export, file),
                RemoveOthers(file),
            ],
            FailurePolicy.Continue,
            [.. resume is null ? [new DeletePathAction(copy) { Recurse = false }] : (PlanAction[])[], new DeletePathAction(export) { Recurse = false }],
            [new DiskSpaceNeed(copy, (resume is null ? 2 : 1) * DiskSpaceNeed.Media)],
            first);
    }

    /// <summary>Une seule image est gardée par preset et par édition : la précédente ne correspond plus à ce que fait le preset.</summary>
    private static PowerShellAction RemoveOthers(string file)
    {
        var name = WinPath.GetFileNameWithoutExtension(file);
        return new PowerShellAction(PlanningSupport.Script(
        [
            "$ErrorActionPreference = 'Stop'",
            $"$folder = {PlanningSupport.PowerShellLiteral(WinPath.GetDirectoryName(file)!)}",
            $"$name = {PlanningSupport.PowerShellLiteral(name)}",
            $"$prefix = {PlanningSupport.PowerShellLiteral(name[..^KeyLength])}",
            "Get-ChildItem -LiteralPath $folder -File |",
            $"    Where-Object {{ $_.Name.StartsWith($prefix) -and -not $_.Name.StartsWith($name) -and ($_.Name.Substring($prefix.Length) -match '^[0-9a-f]{{{KeyLength.ToString(CultureInfo.InvariantCulture)}}}\\.') }} |",
            "    Remove-Item -Force",
        ]))
        {
            Description = "Supprime l'image gardée précédente",
        };
    }

    private static PlanStep Step(
        PlanContext context, ImageTarget target, string name, string title, List<PlanAction> actions, FailurePolicy onFailure, List<PlanAction>? last = null, IReadOnlyList<DiskSpaceNeed>? space = null, string? cleanSince = null) => new()
        {
            Id = context.StepId(name),
            Title = title,
            Phase = PlanPhase.Cleanup,
            TargetLabel = target.Label,
            OnFailure = onFailure,
            IsLongRunning = true,
            Actions = actions,
            Finally = last ?? [],
            DiskSpace = space ?? [],
            CleanSince = cleanSince,
        };

    /// <summary>Relevés de l'image d'origine : le rapport et le contrôle des fonctions protégées s'y comparent.</summary>
    private static List<(string Used, string Kept)> Companions(PlanContext context, ImageTarget target, string file, bool always = false)
    {
        var companions = new List<(string Used, string Kept)>();
        if (context.Preset.Build.Inventory)
        {
            companions.Add((ImageSnapshotPlanner.File(BuildJournals.FolderOf(context.Layout.Root, context.Identity.Id), target.Index, isAfter: false), InventoryFile(file)));
        }

        if (ProtectionCatalog.Default.Resolve(context.Preset.Components?.Protect).Count > 0)
        {
            companions.Add((ProtectionReport.SourceFileFor(context.Layout, target.Index), ProtectionsFile(file)));
        }

        return [.. companions.Where(c => always || context.Inputs.FileExists(c.Kept))];
    }

    private static string InventoryFile(string file) => WinPath.ChangeExtension(file, InventoryExtension);

    private static string ProtectionsFile(string file) => WinPath.ChangeExtension(file, ProtectionsExtension);

    private static string? Obstacle(PlanContext context, ImageTarget target)
    {
        if (target.AlreadyMounted)
        {
            return "elle est déjà montée.";
        }

        if ((context.SourceKind == SourceKind.Wim && !ImagePlanner.CopiesSource(context)) || (context.SourceKind == SourceKind.MediaFolder && !context.Request.CopySourceToWorkspace))
        {
            return "la source est modifiée sur place.";
        }

        if (!context.Inputs.IsAvailable || context.Request.KnownImages.Count == 0)
        {
            return "la source n'a pas été analysée.";
        }

        return BuildCommandPlanner.At(context, BuildStage.ImageMounted).Any() ? "des commandes de l'utilisateur la modifient à son ouverture." : null;
    }

    private const int KeyLength = 32;

    /// <summary>Éditions qu'une construction a elle-même gardées, ou allait garder.</summary>
    internal static IEnumerable<int> KeptBy(BuildJournal journal) =>
        journal.Steps.Select(s => KeepStep().Match(s.Id)).Where(m => m.Success).Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture));

    /// <summary>Empreinte de tout ce qui fait l'image jusqu'au point de reprise.</summary>
    /// <param name="context">Plan en cours.</param>
    /// <param name="target">Édition.</param>
    /// <param name="segment">Étapes qui changent l'image, depuis son montage.</param>
    /// <param name="before">Étapes qui précèdent son montage.</param>
    internal static string Key(PlanContext context, ImageTarget target, IReadOnlyList<PlanStep> segment, IReadOnlyList<PlanStep> before)
    {
        var text = new StringBuilder();
        void Add(string value) => text.Append(value.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(value).Append('\n');
        void Stamp(string path) => Add(context.Inputs.GetStamp(path) is { } stamp
            ? string.Create(CultureInfo.InvariantCulture, $"{WinPath.GetFileName(path)} {stamp.Bytes} {stamp.Modified:O} {stamp.Files}")
            : WinPath.GetFileName(path) + " absent");

        // Un autre espace de travail ou une autre construction ne changent rien à l'image.
        string Normalize(string value) => value
            .Replace(context.Identity.Id, "{construction}", StringComparison.OrdinalIgnoreCase)
            .Replace(context.Layout.Root, "{travail}", StringComparison.OrdinalIgnoreCase);

        Add(Format);
        Add(target.Index.ToString(CultureInfo.InvariantCulture));
        Add(target.Info is { } info ? $"{info.Name} {info.Version} {info.ServicePackBuild} {info.Architecture}" : string.Empty);
        var source = WinPath.Normalize(context.Request.SourcePath);
        foreach (var file in context.SourceKind == SourceKind.MediaFolder
            ? context.Inputs.EnumerateFiles(WinPath.Combine(source, "sources"), "install*.*", recurse: false)
            : [source])
        {
            Stamp(file);
        }

        // Une commande lancée avant le montage a pu remplacer l'image : elle compte, avec les fichiers qu'elle cite.
        foreach (var step in before.Where(s => s is { Phase: PlanPhase.Commands, TargetLabel: null }))
        {
            Add("commande " + StepFingerprint.Of(step, null, Normalize));
        }

        // Écrite par un fichier que l'empreinte d'une étape ignore ; ses 25 caractères ne s'essaient pas.
        if (context.Preset.Settings?.ProductKey is { } key && !string.IsNullOrWhiteSpace(key))
        {
            Add("clé " + UnattendValidation.NormalizeProductKey(key));
        }

        foreach (var step in segment.Where(s => !s.Actions.TrueForAll(a => a is ImageSnapshotAction or VerifyProtectionsAction)))
        {
            Add(StepFingerprint.Of(step, null, Normalize));
        }

        foreach (var path in segment.SelectMany(s => s.Actions).SelectMany(StepFingerprint.Texts).SelectMany(Paths)
            .Concat(CommandFiles(context))
            .Concat(UpdateScheduler.Compute(context).Operations.Where(o => o.Kind != UpdateOperationKind.SetupDynamicUpdate).SelectMany(o => o.Files.Append(o.Target)).OfType<UpdateFileInfo>().Select(f => f.Path))
            .Where(p => !WinPath.IsUnder(p, context.Layout.MountDirectory) && !WinPath.IsUnder(p, context.Layout.LogDirectory) && !WinPath.IsUnder(p, context.Layout.ScratchDirectory)
                && !WinPath.IsUnder(p, context.Layout.TempDirectory) && !WinPath.IsUnder(p, context.Layout.MediaDirectory)
                && !WinPath.IsUnder(p, context.Layout.OutputDirectory) && !WinPath.IsUnder(context.Layout.Root, p))
            .Select(StepFingerprint.WithItsFiles)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .Where(p => context.Inputs.FileExists(p) || context.Inputs.DirectoryExists(p)))
        {
            Stamp(path);
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())))[..KeyLength];
    }

    /// <summary>Fichiers cités par les commandes lancées avant le montage, et par les scripts qu'elles lancent.</summary>
    private static IEnumerable<string> CommandFiles(PlanContext context)
    {
        foreach (var item in (context.Preset.Commands ?? []).Where(c => c is { Enabled: true, Stage: BuildStage.BeforeBuild or BuildStage.SourceReady }))
        {
            var text = item.Content;
            if (string.IsNullOrWhiteSpace(text) && !string.IsNullOrWhiteSpace(item.Path))
            {
                var script = FilesPlanner.ResolveInputPath(context, item.Path.Trim().Trim('"'));
                yield return script;
                text = context.Inputs.GetFileSize(script) is < 1 << 20 ? context.Inputs.TryReadText(script) : null;
            }

            foreach (var path in Quoted(" " + context.ExpandTokens(text ?? string.Empty) + "\n " + context.ExpandTokens(item.Arguments ?? string.Empty)))
            {
                yield return path;
            }
        }
    }

    /// <summary>Chemins cités par une commande, un script ou une action. Un chemin du plan s'écrit avec « \ » : « /Image:… » commence une commande.</summary>
    private static IEnumerable<string> Paths(string text) =>
        WinPath.IsRooted(text) && text[0] != '/' && !text.Contains('\n', StringComparison.Ordinal)
            ? [WinPath.Normalize(text)]
            : Quoted(text);

    private static IEnumerable<string> Quoted(string text) =>
        QuotedPath().Matches(text).Select(m => WinPath.Normalize(m.Groups[1].Value.Length > 0 ? m.Groups[1].Value : m.Groups[2].Value)).Where(WinPath.IsRooted);

    [GeneratedRegex(@"\Ainstall#(\d+):serviced-image\.keep:", RegexOptions.CultureInvariant)]
    private static partial Regex KeepStep();

    [GeneratedRegex("""["']((?:[A-Za-z]:|\\)\\[^"'|<>*?\r\n]+)["']|(?<=[:\s])((?:[A-Za-z]:|\\)\\[^"'|<>*?\s]+)""", RegexOptions.CultureInvariant)]
    private static partial Regex QuotedPath();

    [GeneratedRegex(@"\A.+-\d+-[0-9a-f]{32}\.wim\z", RegexOptions.CultureInvariant)]
    private static partial Regex Name();
}
