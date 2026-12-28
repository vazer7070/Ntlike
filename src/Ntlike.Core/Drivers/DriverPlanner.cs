using Ntlike.Core.Components;
using Ntlike.Core.Components.System;
using Ntlike.Core.Dism;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Drivers;

/// <summary>
/// Intégration des pilotes dans l'image courante (<see cref="PlanContext.Target"/>, selon <see cref="DriverSource.Targets"/>)
/// et suppression de pilotes tiers (<see cref="DriverOptions.RemoveDrivers"/>, selon <see cref="DriverOptions.RemoveDriverTargets"/>).
/// <para>
/// Les sources sont inspectées par <see cref="PlanContext.Inputs"/> : les .inf qui ne déclarent pas l'architecture de
/// l'image sont écartés (<see cref="DriverOptions.SkipArchitectureMismatch"/>). Sans rien à écarter, un seul
/// <c>/Add-Driver</c> couvre la source ; sinon les commandes couvrent les sous-dossiers sains (<c>/Recurse</c>) et les .inf
/// retenus restants, un par un.
/// </para>
/// </summary>
public static class DriverPlanner
{
    private const int ListedSkippedDrivers = 10;

    public static IEnumerable<PlanStep> AddDrivers(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var target = context.Target;
        if (target is null || context.Preset.Drivers is not { } options)
        {
            return [];
        }

        var steps = new List<PlanStep>();
        if (RemovalStep(context, target, options) is { } removal)
        {
            steps.Add(removal);
        }

        var forceUnsigned = options.ForceUnsigned;
        var sources = options.Sources ?? [];
        for (var i = 0; i < sources.Count; i++)
        {
            var source = sources[i];
            if (source is null || !source.Enabled || (source.Targets & target.AsTargetFlag) == ImageTargets.None)
            {
                continue;
            }

            if (forceUnsigned && target.Architecture != ImageArchitecture.Amd64)
            {
                PlanningSupport.AddIssueOnce(
                    context,
                    IssueSeverity.Warning,
                    DriverIssueCodes.ForceUnsignedIgnored,
                    $"Accepter les pilotes non signés est sans effet sur {ImageLabel(target)}.",
                    "drivers.forceUnsigned",
                    $"L'option ne concerne que les images x64 ; celle-ci est {PlanningSupport.ArchitectureLabel(target.Architecture)}.");
                forceUnsigned = false;
            }

            if (SourceStep(context, target, options, source, $"drivers.sources[{i}]", forceUnsigned) is { } step)
            {
                steps.Add(step);
            }
        }

        return steps;
    }

    /// <summary>
    /// Pilotes fournis avec Windows à retirer de l'image courante (<see cref="DriverOptions.RemoveInboxDrivers"/>), après ses
    /// mises à jour, qui les remettraient.
    /// </summary>
    public static IEnumerable<PlanStep> RemoveInboxDrivers(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Target is { } target && context.Preset.Drivers is { } options && InboxRemovalStep(context, target, options) is { } step ? [step] : [];
    }

    /// <summary>Vrai si le motif désigne tous les pilotes tiers : aucune lettre ni chiffre hors de l'extension .inf.</summary>
    internal static bool IsBroad(string pattern)
    {
        var name = pattern.Trim();
        name = name.EndsWith(".inf", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
        return name.Contains('*') && !RemovalPatterns.IsKeep(name) && !name.Any(char.IsLetterOrDigit);
    }

    internal static string BroadMessage(string pattern) => $"{RemovalAdvice.Quote(pattern.Trim())} retire tous les pilotes tiers de l'image.";

    private static PlanStep? RemovalStep(PlanContext context, ImageTarget target, DriverOptions options)
    {
        var patterns = RemovalPatterns.Normalize(options.RemoveDrivers);
        if ((options.RemoveDriverTargets & target.AsTargetFlag) == ImageTargets.None || RemovalPatterns.Parse(patterns).IsEmpty)
        {
            return null;
        }

        for (var i = 0; i < options.RemoveDrivers.Count; i++)
        {
            if (options.RemoveDrivers[i] is { } pattern && IsBroad(pattern))
            {
                PlanningSupport.AddIssueOnce(
                    context,
                    IssueSeverity.Warning,
                    DriverIssueCodes.RemovePatternTooBroad,
                    BroadMessage(pattern),
                    $"drivers.removeDrivers[{i}]");
            }
        }

        return new PlanStep
        {
            Id = context.StepId("drivers-remove"),
            Title = $"Suppression de pilotes tiers ({patterns.Count} motif{(patterns.Count > 1 ? "s" : string.Empty)})",
            Phase = PlanPhase.Drivers,
            TargetLabel = target.Label,
            Actions =
            [
                new RemoveDriversAction(target.MountDirectory, patterns)
                {
                    Description = $"Supprime les pilotes tiers : {PlanningSupport.FormatList(patterns, 10)}",
                },
            ],
            IsLongRunning = true,
        };
    }

    /// <summary>
    /// Pilotes fournis avec Windows (<see cref="DriverOptions.RemoveInboxDrivers"/>), que DISM ne retire pas : dossier du magasin
    /// de pilotes, fichiers de <c>Windows\INF</c> et base de pilotes (ruches DRIVERS et SYSTEM).
    /// </summary>
    private static PlanStep? InboxRemovalStep(PlanContext context, ImageTarget target, DriverOptions options)
    {
        var patterns = RemovalPatterns.Normalize(options.RemoveInboxDrivers);
        if ((options.RemoveDriverTargets & target.AsTargetFlag) == ImageTargets.None || RemovalPatterns.Parse(patterns).IsEmpty)
        {
            return null;
        }

        var scope = target.Kind == ImageTargetKind.Install ? null : RegistryPlanner.BootImageHiveScope;
        OfflineHiveKind[] hives = [OfflineHiveKind.System, OfflineHiveKind.Drivers];
        return RegistryPlanner.BuildHiveStep(
            context,
            target,
            "drivers-inbox-remove",
            "Suppression : pilotes fournis avec Windows",
            PlanPhase.Drivers,
            hives,
            [
                new PowerShellAction(SystemScripts.Build(
                    context,
                    "InboxDrivers.ps1",
                    ("patterns", patterns),
                    SystemScripts.Protected(context, RemovalList.InboxDrivers),
                    ("databases", hives.Select(h => SystemScripts.HiveName(h, scope) + @"\DriverDatabase"))))
                {
                    Description = $"Supprime les pilotes fournis avec Windows : {PlanningSupport.FormatList(patterns, 10)}",
                },
            ],
            scope);
    }

    private static PlanStep? SourceStep(PlanContext context, ImageTarget target, DriverOptions options, DriverSource source, string optionPath, bool forceUnsigned)
    {
        if (string.IsNullOrWhiteSpace(source.Path))
        {
            PlanningSupport.AddIssueOnce(context, IssueSeverity.Error, DriverIssueCodes.PathEmpty, "Dossier de pilotes sans chemin.", optionPath + ".path");
            return null;
        }

        var path = PlanningSupport.ExpandPath(context, source.Path, out _);
        if (path is null)
        {
            PlanningSupport.AddIssueOnce(
                context,
                IssueSeverity.Error,
                DriverIssueCodes.NotFound,
                $"Dossier de pilotes {PlanningSupport.QuotePath(source.Path.Trim())} introuvable.",
                optionPath + ".path",
                PlanningSupport.NoMedia);
            return null;
        }

        var label = string.IsNullOrWhiteSpace(source.Label) ? path : source.Label.Trim();
        var image = DismImageRef.Offline(target.MountDirectory);
        var isInf = WinPath.GetExtension(path).Equals(".inf", StringComparison.OrdinalIgnoreCase);
        var actions = new List<PlanAction>();
        if (!PlanningSupport.CanVerify(context, path))
        {
            PlanningSupport.AddIssueOnce(
                context,
                IssueSeverity.Info,
                DriverIssueCodes.NotInspected,
                $"Les pilotes de {PlanningSupport.QuotePath(path)} ne sont pas vérifiés.",
                optionPath + ".path",
                "Le dossier est passé tel quel à DISM, sans tri par architecture.");
            actions.Add(isInf
                ? AddDriver(context, image, path, recurse: false, forceUnsigned, $"Ajoute le pilote {WinPath.GetFileName(path)}")
                : AddDriver(context, image, path, source.Recurse, forceUnsigned, FolderDescription(path, source.Recurse)));
            return Step(context, target, label, actions);
        }

        var scan = DriverScanner.Scan(context.Inputs, path, source.Recurse);
        if (!scan.Exists)
        {
            PlanningSupport.AddIssueOnce(
                context,
                IssueSeverity.Error,
                DriverIssueCodes.NotFound,
                $"Dossier de pilotes {PlanningSupport.QuotePath(path)} introuvable.",
                optionPath + ".path");
            return null;
        }

        if (!scan.IsDirectory && !isInf)
        {
            PlanningSupport.AddIssueOnce(
                context,
                IssueSeverity.Error,
                DriverIssueCodes.NotAnInf,
                $"{PlanningSupport.QuotePath(path)} n'est ni un dossier, ni un fichier .inf.",
                optionPath + ".path");
            return null;
        }

        if (scan.Drivers.Count == 0)
        {
            PlanningSupport.AddIssueOnce(
                context,
                IssueSeverity.Warning,
                DriverIssueCodes.NoInf,
                $"Aucun fichier .inf dans {PlanningSupport.QuotePath(path)}.",
                optionPath + ".path",
                source.Recurse ? null : PlanningSupport.NotRecursive);
            return null;
        }

        foreach (var unreadable in scan.Drivers.Where(d => !d.IsReadable))
        {
            PlanningSupport.AddIssueOnce(
                context,
                IssueSeverity.Warning,
                DriverIssueCodes.InfUnreadable,
                $"Pilote {PlanningSupport.QuotePath(unreadable.Path)} mal formé : il est laissé à DISM.",
                optionPath,
                $"{unreadable.Path} : {string.Join(", ", unreadable.Problems)}.");
        }

        var architecture = PlanningSupport.KnownArchitecture(context);
        var skipped = options.SkipArchitectureMismatch
            ? scan.Drivers.Where(d => d.SupportsArchitecture(architecture) == false).ToList()
            : [];
        var kept = scan.Drivers.Except(skipped).ToList();
        if (skipped.Count > 0)
        {
            var listed = skipped.Take(ListedSkippedDrivers).Select(d => $"{WinPath.GetFileName(d.Path)} ({string.Join("/", d.Architectures.Select(PlanningSupport.ArchitectureLabel))})");
            var more = skipped.Count > ListedSkippedDrivers ? $" … et {skipped.Count - ListedSkippedDrivers} autres" : string.Empty;
            PlanningSupport.AddIssueOnce(
                context,
                IssueSeverity.Warning,
                DriverIssueCodes.ArchitectureSkipped,
                $"{PlanningSupport.QuotePath(label)} : {skipped.Count} pilote{(skipped.Count > 1 ? "s" : string.Empty)} ignoré{(skipped.Count > 1 ? "s" : string.Empty)} pour {ImageLabel(target)} "
                    + $"({PlanningSupport.ArchitectureLabel(architecture)}).",
                optionPath,
                $"Autre architecture : {string.Join(", ", listed)}{more}.");
        }

        if (kept.Count == 0)
        {
            PlanningSupport.AddIssueOnce(
                context,
                IssueSeverity.Warning,
                DriverIssueCodes.AllSkipped,
                $"{PlanningSupport.QuotePath(label)} : aucun pilote pour {ImageLabel(target)} ({PlanningSupport.ArchitectureLabel(architecture)}).",
                optionPath);
            return null;
        }

        if (!scan.IsDirectory)
        {
            actions.Add(AddDriver(context, image, path, recurse: false, forceUnsigned, $"Ajoute le pilote {WinPath.GetFileName(path)}"));
        }
        else if (skipped.Count == 0)
        {
            actions.Add(AddDriver(context, image, path, source.Recurse, forceUnsigned, FolderDescription(path, source.Recurse)));
        }
        else
        {
            var skippedPaths = new HashSet<string>(skipped.Select(d => d.Path), StringComparer.OrdinalIgnoreCase);
            foreach (var (driverPath, recurse, single) in Cover(path, scan.Drivers.Select(d => d.Path).ToList(), skippedPaths, source.Recurse))
            {
                actions.Add(AddDriver(
                    context,
                    image,
                    driverPath,
                    recurse,
                    forceUnsigned,
                    single ? $"Ajoute le pilote {WinPath.GetFileName(driverPath)}" : FolderDescription(driverPath, recurse)));
            }
        }

        return Step(context, target, label, actions);
    }

    /// <summary>
    /// Commandes couvrant exactement les .inf retenus : un sous-dossier sans .inf écarté est ajouté d'un bloc
    /// (<c>/Recurse</c>), les .inf d'un dossier sans .inf écarté à son niveau par le dossier seul, les autres un par un.
    /// </summary>
    internal static IReadOnlyList<(string Path, bool Recurse, bool Single)> Cover(string root, IReadOnlyList<string> infs, IReadOnlySet<string> skipped, bool recurse)
    {
        var result = new List<(string, bool, bool)>();
        void Visit(string directory, List<string> files)
        {
            var direct = files.Where(f => WinPath.EqualsPath(WinPath.GetDirectoryName(f), directory)).ToList();
            var keptDirect = direct.Where(f => !skipped.Contains(f)).ToList();
            if (recurse && files.All(f => !skipped.Contains(f)))
            {
                result.Add((directory, true, false));
                return;
            }

            if (keptDirect.Count > 0 && keptDirect.Count == direct.Count)
            {
                result.Add((directory, false, false));
            }
            else
            {
                result.AddRange(keptDirect.Select(f => (f, false, true)));
            }

            if (!recurse)
            {
                return;
            }

            var prefix = WinPath.DirectoryPrefix(directory);
            var children = files.Except(direct)
                .GroupBy(f => ChildDirectory(prefix, f), StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase);
            foreach (var child in children)
            {
                Visit(child.Key, child.ToList());
            }
        }

        var normalizedRoot = WinPath.TrimTrailingSeparator(WinPath.Normalize(root));
        Visit(normalizedRoot, infs.Where(f => recurse || WinPath.EqualsPath(WinPath.GetDirectoryName(f), normalizedRoot)).ToList());
        return result;
    }

    /// <summary>Sous-dossier direct de <paramref name="prefix"/> qui contient <paramref name="file"/>.</summary>
    private static string ChildDirectory(string prefix, string file)
    {
        var relative = file[prefix.Length..];
        var separator = relative.IndexOf('\\');
        return WinPath.Combine(prefix, relative[..separator]);
    }

    private static RunProcessAction AddDriver(PlanContext context, DismImageRef image, string path, bool recurse, bool forceUnsigned, string description) =>
        DismCommand.Create(
            context,
            DismArgs.AddDriver(image, path, recurse, forceUnsigned),
            description + (forceUnsigned ? " (signature non exigée : /ForceUnsigned)" : string.Empty),
            servicing: true);

    private static string FolderDescription(string path, bool recurse) =>
        recurse ? $"Ajoute les pilotes de {path} (sous-dossiers compris)" : $"Ajoute les pilotes de {path}";

    private static PlanStep Step(PlanContext context, ImageTarget target, string label, List<PlanAction> actions) => new()
    {
        Id = context.StepId("drivers-add"),
        Title = $"Pilotes : {label}",
        Phase = PlanPhase.Drivers,
        TargetLabel = target.Label,
        Actions = actions,
        IsLongRunning = true,
    };

    private static string ImageLabel(ImageTarget target) => target.Kind switch
    {
        ImageTargetKind.Install => "install.wim",
        _ => PlanningSupport.TargetLabel(target),
    };
}
