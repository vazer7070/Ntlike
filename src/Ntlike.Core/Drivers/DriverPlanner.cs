using Ntlike.Core.Components;
using Ntlike.Core.Components.System;
using Ntlike.Core.Deployment.Fog.ModelDrivers;
using Ntlike.Core.Dism;
using Ntlike.Core.Downloads;
using Ntlike.Core.Drivers.Hardware;
using Ntlike.Core.Drivers.Signing;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Reports;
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
    /// <summary>Début du titre d'une étape d'ajout ; la source suit.</summary>
    internal const string TitlePrefix = "Pilotes : ";

    private const int ListedSkippedDrivers = 10;

    public static IEnumerable<PlanStep> AddDrivers(PlanContext context) => AddDrivers(context, null);

    /// <param name="context">Plan en cours.</param>
    /// <param name="install">Installe un .inf, ou les pilotes d'un dossier (avec ses sous-dossiers si vrai), sans DISM ; null : DISM les ajoute à l'image.</param>
    internal static IEnumerable<PlanStep> AddDrivers(PlanContext context, Func<string, bool, PlanAction>? install)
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

            if (SourceStep(context, target, options, source, $"drivers.sources[{i}]", forceUnsigned, install) is { } step)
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

    private static PlanStep? SourceStep(
        PlanContext context, ImageTarget target, DriverOptions options, DriverSource source, string optionPath, bool forceUnsigned, Func<string, bool, PlanAction>? install)
    {
        PlanAction Add(DismImageRef image, string path, bool recurse, string description) =>
            install?.Invoke(path, recurse) ?? AddDriver(context, image, path, recurse, forceUnsigned, description);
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

        var label = DriverChoice.LabelOf(source, path);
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
                install is null ? "Le dossier est passé tel quel à DISM, sans aucun tri." : "Le dossier est passé tel quel à pnputil, sans aucun tri.");
            actions.Add(isInf
                ? Add(image, path, recurse: false, $"Ajoute le pilote {WinPath.GetFileName(path)}")
                : Add(image, path, source.Recurse, FolderDescription(path, source.Recurse)));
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
                $"Pilote {PlanningSupport.QuotePath(unreadable.Path)} mal formé : il est laissé à {(install is null ? "DISM" : "pnputil")}.",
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

        var report = new List<ReportEntry>();
        var choice = DriverChoice.For(context);
        var files = choice.Read(path, source.Recurse, label, target).Where(f => kept.Exists(d => d.Path == f.Path)).ToList();
        if (source.OnlyForHardware)
        {
            choice.TellUnreadable();
        }

        if (source.OnlyForHardware && choice.NotNeeded(files, target) is { Count: > 0 } unused)
        {
            LeaveOut(unused, DriverIssueCodes.NotNeeded, "sans usage pour le matériel importé");
            if (kept.Count == 0)
            {
                PlanningSupport.AddIssueOnce(
                    context,
                    IssueSeverity.Warning,
                    DriverIssueCodes.NoneNeeded,
                    $"{PlanningSupport.QuotePath(label)} : aucun pilote pour le matériel importé dans {ImageLabel(target)}.",
                    optionPath);
                return null;
            }
        }

        if (options.SkipDuplicates && choice.Duplicates(target) is { Count: > 0 } duplicates)
        {
            // Le pilote gardé vient peut-être d'une autre source, dont le filtre l'écarte : l'exemplaire en trop reste alors.
            var extra = files.Where(f => kept.Exists(d => d.Path == f.Path) && duplicates.TryGetValue(f.Path, out var skip) && IsAdded(choice, context, target, options, skip.ReplacedBy!.Path)).Select(f => duplicates[f.Path]).ToList();
            if (extra.Count > 0)
            {
                LeaveOut(extra, DriverIssueCodes.DuplicatesSkipped, "déjà dans une version égale ou plus récente");
                if (kept.Count == 0)
                {
                    return new PlanStep { Id = context.StepId("drivers-add"), Title = $"Pilotes : {label}", Phase = PlanPhase.Drivers, TargetLabel = target.Label, Report = report, Actions = [new MessageAction("Tous les pilotes sont déjà dans une autre source.")] };
                }
            }
        }

        if (target.Architecture != ImageArchitecture.X86
            && files.Where(f => kept.Exists(d => d.Path == f.Path) && f.HasModels && f.Signature is { IsValid: false }).ToList() is { Count: > 0 } unsigned)
        {
            TellUnsigned(context, label, unsigned, forceUnsigned ? "." : install is null ? ", que DISM refusera." : ", que Windows refusera.", optionPath);
        }

        if (!scan.IsDirectory)
        {
            actions.Add(Add(image, path, recurse: false, $"Ajoute le pilote {WinPath.GetFileName(path)}"));
        }
        else if (skipped.Count == 0)
        {
            actions.Add(Add(image, path, source.Recurse, FolderDescription(path, source.Recurse)));
        }
        else
        {
            var skippedPaths = new HashSet<string>(skipped.Select(d => d.Path), StringComparer.OrdinalIgnoreCase);
            foreach (var (driverPath, recurse, single) in Cover(path, scan.Drivers.Select(d => d.Path).ToList(), skippedPaths, source.Recurse))
            {
                actions.Add(Add(
                    image,
                    driverPath,
                    recurse,
                    single ? $"Ajoute le pilote {WinPath.GetFileName(driverPath)}" : FolderDescription(driverPath, recurse)));
            }
        }

        return Step(context, target, label, actions, report);

        void LeaveOut(IReadOnlyList<SkippedDriver> drivers, string code, string reason)
        {
            skipped.AddRange(kept.Where(d => drivers.Any(s => s.Driver.Path == d.Path)));
            kept = scan.Drivers.Except(skipped).ToList();
            var size = DriverSelection.SizeOf(context.Inputs, drivers.Select(d => d.Driver), files.Where(f => kept.Exists(d => d.Path == f.Path)));
            var text = $"{drivers.Count} pilote{(drivers.Count > 1 ? "s" : string.Empty)} sur {files.Count} écarté{(drivers.Count > 1 ? "s" : string.Empty)}{(size > 0 ? $" ({DownloadText.Size(size)})" : string.Empty)}";
            var names = string.Join("\n", drivers.Take(ListedSkippedDrivers).Select(d => d.Driver.FileName + (d.ReplacedBy is { } other ? $" {d.Driver.Info.DriverVersion} : {other.Info.DriverVersion} dans {other.Source}" : string.Empty)))
                + (drivers.Count > ListedSkippedDrivers ? $"\n… et {drivers.Count - ListedSkippedDrivers} autres" : string.Empty);
            PlanningSupport.AddIssueOnce(context, IssueSeverity.Info, code, $"{PlanningSupport.QuotePath(label)} : {text} pour {ImageLabel(target)}, {reason}.", optionPath, names);
            report.Add(new ReportEntry(ReportSections.Drivers, ReportStatus.Info, label) { Detail = $"{text}, {reason}" });
        }
    }

    /// <summary>Un pilote est bien ajouté à l'image par une autre source, malgré les filtres de celle-ci.</summary>
    private static bool IsAdded(DriverChoice choice, PlanContext context, ImageTarget target, DriverOptions options, string inf)
    {
        foreach (var source in options.Sources.Where(s => s is { Enabled: true } && (s.Targets & target.AsTargetFlag) != ImageTargets.None && !string.IsNullOrWhiteSpace(s.Path)))
        {
            if (PlanningSupport.ExpandPath(context, source.Path, out _) is { } path && (WinPath.EqualsPath(path, inf) || WinPath.IsUnder(inf, path)))
            {
                var files = choice.Read(path, source.Recurse, DriverChoice.LabelOf(source, path), target);
                if (files.Any(f => WinPath.EqualsPath(f.Path, inf))
                    && (!source.OnlyForHardware || !choice.NotNeeded(files, target).Any(s => WinPath.EqualsPath(s.Driver.Path, inf))))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>Dit les pilotes sans signature valide d'une source.</summary>
    /// <param name="context">Plan en cours.</param>
    /// <param name="label">Source.</param>
    /// <param name="unsigned">Pilotes, un au moins.</param>
    /// <param name="end">Fin de la phrase : leur sort.</param>
    /// <param name="optionPath">Option du preset.</param>
    internal static void TellUnsigned(PlanContext context, string label, IReadOnlyList<DriverFile> unsigned, string end, string optionPath) => PlanningSupport.AddIssueOnce(
        context,
        IssueSeverity.Warning,
        DriverIssueCodes.SignatureInvalid,
        $"{PlanningSupport.QuotePath(label)} : {unsigned.Count} pilote{(unsigned.Count > 1 ? "s" : string.Empty)} sans signature valide{end}",
        optionPath,
        string.Join("\n", unsigned.Take(ListedSkippedDrivers).Select(f => $"{f.FileName} : {f.Signature!.Reason}")
            .Concat(unsigned.Count > ListedSkippedDrivers ? [$"… et {unsigned.Count - ListedSkippedDrivers} autres"] : Array.Empty<string>())
            .Append(unsigned[0].Signature!.SecureBootEffect!)));

    /// <summary>
    /// Contrôle, une fois les pilotes de l'image courante ajoutés et retirés, que chaque périphérique des listes de matériel
    /// (<see cref="DriverOptions.Hardware"/>) y a le sien.
    /// </summary>
    public static IEnumerable<PlanStep> VerifyHardware(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Target is not { } target || context.Preset.Drivers is not { Hardware.Count: > 0 } || DriverChoice.For(context).Hardware is not { } hardware)
        {
            return [];
        }

        foreach (var problem in hardware.Problems.Where(_ => !context.Issues.Exists(i => i.Code == DriverIssueCodes.HardwareUnreadable)))
        {
            PlanningSupport.AddIssueOnce(
                context, IssueSeverity.Warning, DriverIssueCodes.HardwareIgnored, $"Liste de matériel {PlanningSupport.QuotePath(problem.Path)} ignorée.", "drivers.hardware", $"{problem.Path}\n{problem.Text}");
        }

        var computers = hardware.List.For(PlanningSupport.KnownArchitecture(context));
        if (computers.Computers.Count == 0)
        {
            return [];
        }

        var signatures = new DriverSignatureReader(context.Inputs);
        var folders = target.Kind != ImageTargetKind.Install ? [] : FogModelFolder.Of(context.Preset, path => PlanningSupport.ExpandPath(context, path, out _), context.Inputs)
            .Select(f => f.Read(context.Inputs, DriverChoice.PlatformOf(context, target), signatures)).ToList();
        return
        [
            new PlanStep
            {
                Id = context.StepId("drivers-verify"),
                Title = "Vérification des pilotes du matériel importé",
                Phase = PlanPhase.Drivers,
                TargetLabel = target.Label,
                Actions = [new VerifyDriversAction(computers, target.MountDirectory, target.AsTargetFlag) { ImageName = ImageLabel(target), ModelFolders = folders }],
            },
        ];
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

    private static PlanStep Step(PlanContext context, ImageTarget target, string label, List<PlanAction> actions, List<ReportEntry>? report = null) => new()
    {
        Report = report ?? [],
        Id = context.StepId("drivers-add"),
        Title = TitlePrefix + label,
        Phase = PlanPhase.Drivers,
        TargetLabel = target.Label,
        Actions = actions,
        IsLongRunning = true,
    };

    private static string ImageLabel(ImageTarget target) => target.Kind switch
    {
        ImageTargetKind.Install when target is { ImageFile: var root, MountDirectory: var mount } && root == mount => target.Name is { Length: > 0 } name ? name : root,
        ImageTargetKind.Install => "install.wim",
        _ => PlanningSupport.TargetLabel(target),
    };
}
