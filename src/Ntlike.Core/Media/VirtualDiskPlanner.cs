using Ntlike.Core.Deployment;
using Ntlike.Core.Dism;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Unattend;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Media;

/// <summary>Disque virtuel à construire à partir de l'image d'installation finale.</summary>
/// <param name="Path">Fichier .vhdx (ou .vhd) produit.</param>
/// <param name="SizeGb">Taille vue par la machine.</param>
/// <param name="Index">Édition, par index dans l'image produite.</param>
internal sealed record VirtualDiskRequest(string Path, int SizeGb, int Index)
{
    public bool FixedSize { get; init; }

    public bool RecoveryPartition { get; init; } = true;

    /// <summary>Code des problèmes du fichier de réponses.</summary>
    public string AnswerFileIssueCode { get; init; } = "NTL-VHD-004";

    public string StepName { get; init; } = "virtual-disk";

    public PlanPhase Phase { get; init; } = PlanPhase.Artifacts;
}

/// <summary>
/// Disque virtuel amorçable (<c>output.virtualDisk</c>) produit à partir de l'image d'installation finale : partitions EFI,
/// MSR, Windows et récupération, sans Hyper-V. Le premier démarrage reprend l'installation (specialize puis OOBE).
/// </summary>
public static class VirtualDiskPlanner
{
    /// <summary>Taille maximale d'un disque VHDX.</summary>
    public const int MaximumSizeGb = 64 * 1024;

    /// <summary>Taille maximale d'un disque VHD.</summary>
    public const int MaximumVhdSizeGb = 2040;

    private const int RecoverySizeMb = 1024;

    public static IEnumerable<PlanStep> Create(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var options = context.Preset.Output.VirtualDisk;
        if (!options.Enabled || context.Target is not null)
        {
            return [];
        }

        const string Property = "output.virtualDisk";
        var final = ImagePlanner.DescribeFinalInstallImage(context);
        if (final.Skipped)
        {
            context.Warn("NTL-VHD-001", "Une édition reste montée : le disque virtuel n'est pas créé.", Property);
            return [];
        }

        if (!TryResolvePath(context, options.Path, out var path, out var problem))
        {
            context.AddIssue(IssueSeverity.Error, "NTL-VHD-002", $"Chemin du disque virtuel non valide : {problem}.", Property + ".path");
            return [];
        }

        var index = options.EditionIndex ?? DefaultIndex(context, final);
        DeploymentSupport.CheckProducedIndex(context, final, index, "NTL-VHD-003", Property + ".editionIndex");
        return [CreateDisk(context, new VirtualDiskRequest(path, options.SizeGb, index) { FixedSize = options.FixedSize, RecoveryPartition = options.RecoveryPartition })];
    }

    /// <summary>Première édition traitée, par index dans l'image produite.</summary>
    internal static int DefaultIndex(PlanContext context, FinalInstallImage final)
    {
        var processed = DeploymentSupport.ProcessedIndexes(context);
        return final.Editions.FirstOrDefault(e => processed.Contains(e.SourceIndex))?.FinalIndex ?? 1;
    }

    /// <summary>Étape qui construit un disque virtuel ; un disque incomplet est détaché et supprimé.</summary>
    internal static PlanStep CreateDisk(PlanContext context, VirtualDiskRequest request)
    {
        var final = ImagePlanner.DescribeFinalInstallImage(context);
        var extension = WinPath.GetExtension(request.Path);
        var work = request.Path[..^extension.Length] + ".ntlike" + extension;
        var answer = CreateAnswerFile(context, request);
        var answerPath = answer is null ? null : WinPath.Combine(context.Layout.TempDirectory, request.StepName + "-unattend.xml");
        var split = final.Format == InstallImageFormat.Swm;
        var name = final.Editions.FirstOrDefault(e => e.FinalIndex == request.Index) is { } edition ? DeploymentSupport.Describe(edition) : ScriptText.Int(request.Index);

        var actions = new List<PlanAction> { RemoveAction(work) };
        if (answer is not null)
        {
            actions.Add(answer.ToAction(answerPath!, "Fichier de réponses du disque virtuel"));
        }

        actions.Add(MediaScripts.Create(
            $"{WinPath.GetFileName(request.Path)} : {ScriptText.Int(request.SizeGb)} Go, édition {name}",
            "disque virtuel amorçable",
            "CreateVirtualDisk.ps1",
            ("NtlDiskPath", request.Path),
            ("NtlWorkPath", work),
            ("NtlSizeMb", request.SizeGb * 1024),
            ("NtlFixed", request.FixedSize),
            ("NtlRecoveryMb", request.RecoveryPartition ? RecoverySizeMb : 0),
            ("NtlRecoverySizeFile", request.RecoveryPartition ? ImagePlanner.RecoverySizeFile(context) : null),
            ("NtlImage", final.Path),
            ("NtlSwmPattern", split ? final.Path[..^WinPath.GetExtension(final.Path).Length] + "*.swm" : null),
            ("NtlIndex", request.Index),
            ("NtlAnswerFile", answerPath),
            ("NtlDism", context.Tools.DismPath),
            ("NtlLog", context.Layout.DismLogFile)) with { OutputKind = ProcessOutputKind.Dism });

        var cleanup = new List<PlanAction> { RemoveAction(work) };
        if (answerPath is not null)
        {
            cleanup.Add(new DeletePathAction(answerPath) { Description = "Fichier de réponses provisoire" });
        }

        return new PlanStep
        {
            Id = context.StepId(request.StepName),
            Title = $"Disque virtuel {WinPath.GetFileName(request.Path)}",
            Phase = request.Phase,
            Actions = actions,
            Finally = cleanup,
            IsLongRunning = true,
            DiskSpace = [new DiskSpaceNeed(request.Path, DiskSize(context, request, final))],
        };
    }

    /// <summary>
    /// Fichier du disque virtuel que le preset produit, tel que le plan l'écrit, ou null : disque non demandé ou chemin
    /// inutilisable (le plan le signale, <c>NTL-VHD-002</c>).
    /// </summary>
    public static string? ResolveDiskPath(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var options = context.Preset.Output.VirtualDisk;
        return options.Enabled && TryResolvePath(context, options.Path, out var path, out _) ? path : null;
    }

    private static bool TryResolvePath(PlanContext context, string? value, out string path, out string? problem)
    {
        path = string.Empty;
        if (value?.Contains("{mount}", StringComparison.OrdinalIgnoreCase) == true)
        {
            problem = "{mount} n'existe plus à cette étape";
            return false;
        }

        path = ResolvePath(context, value);
        problem = FindPathProblem(path);
        return problem is null;
    }

    /// <summary>Chemin du disque : absolu, relatif au dossier de sortie, ou <c>{output}\&lt;preset&gt;.vhdx</c>.</summary>
    internal static string ResolvePath(PlanContext context, string? value)
    {
        var name = IsoOutputPath.SanitizeFileName(context.Preset.Name) + ".vhdx";
        var path = value?.Trim().Trim('"').Trim();
        if (string.IsNullOrEmpty(path))
        {
            return WinPath.Combine(context.Layout.OutputDirectory, name);
        }

        var folder = path[^1] is '\\' or '/';
        path = WinPath.Normalize(context.ExpandTokens(path));
        path = WinPath.IsRooted(path) ? path : WinPath.Combine(context.Layout.OutputDirectory, path);
        path = folder ? WinPath.Combine(path, name) : path;
        return IsDiskExtension(WinPath.GetExtension(path)) ? path : path + ".vhdx";
    }

    /// <summary>Raison pour laquelle Windows refuserait ce chemin, ou null.</summary>
    internal static string? FindPathProblem(string path)
    {
        var body = WinPath.IsUnc(path) ? path[2..] : path.Length >= 2 && path[1] == ':' ? path[2..] : path;
        var invalid = body.FirstOrDefault(c => char.IsControl(c) || c is '<' or '>' or ':' or '"' or '|' or '?' or '*');
        if (invalid != default)
        {
            return char.IsControl(invalid) ? "caractère de contrôle" : $"caractère « {invalid} »";
        }

        var stem = WinPath.GetFileNameWithoutExtension(path);
        return stem.Length == 0 || IsoOutputPath.SanitizeFileName(stem.Split('.')[0]) is var safe && safe.EndsWith('_') && !stem.Contains('_', StringComparison.Ordinal)
            ? $"nom « {WinPath.GetFileName(path)} »"
            : null;
    }

    internal static bool IsDiskExtension(string extension) =>
        extension.Equals(".vhdx", StringComparison.OrdinalIgnoreCase) || extension.Equals(".vhd", StringComparison.OrdinalIgnoreCase);

    private static PlanAction RemoveAction(string work) =>
        MediaScripts.Create("Disque virtuel incomplet", "nettoyage d'un disque virtuel incomplet", "RemoveVirtualDisk.ps1", ("NtlWorkPath", work));

    /// <summary>Place du fichier : toute sa taille, ou celle de Windows s'il grandit à l'usage.</summary>
    private static long DiskSize(PlanContext context, VirtualDiskRequest request, FinalInstallImage final)
    {
        var size = DiskSpaceNeed.Gigabytes(request.SizeGb);
        var source = final.Editions.FirstOrDefault(e => e.FinalIndex == request.Index)?.SourceIndex;
        var windows = context.Request.KnownImages.FirstOrDefault(i => i.Index == source)?.SizeBytes is > 0 and var bytes ? bytes : DiskSpaceNeed.Windows;
        return request.FixedSize ? size : Math.Min(size, windows);
    }

    /// <summary>Fichier de réponses à placer dans <c>Windows\Panther</c>, sauf s'il est déjà dans l'image.</summary>
    private static AnswerFile? CreateAnswerFile(PlanContext context, VirtualDiskRequest request)
    {
        var unattend = context.Preset.Unattend;
        return unattend.EmbedInImage || (!unattend.Enabled && string.IsNullOrWhiteSpace(unattend.CustomAnswerFile))
            ? null
            : DeploymentSupport.CreateAnswerFile(
                context, UnattendScenario.ImageEmbedded, request.AnswerFileIssueCode, includeContributions: true, DeploymentSupport.DeployedEdition(context, request.Index));
    }
}
