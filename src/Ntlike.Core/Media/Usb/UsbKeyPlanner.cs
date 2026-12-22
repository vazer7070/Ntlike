using System.Text;
using Ntlike.Core.Catalog;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Media.Usb;

/// <summary>
/// Plan « clé USB amorçable », selon la méthode de Microsoft : clé effacée, partition FAT32, copie du support, install.wim
/// découpé s'il dépasse 4 Go, <c>bootsect</c> pour les ordinateurs BIOS.
/// </summary>
/// <remarks>
/// La source n'est que lue. Tout ce qui peut empêcher la création (place, taille des fichiers, disque remplacé) est vérifié
/// avant l'effacement. La clé porte l'étiquette <see cref="UsbVolumeLabel.Unfinished"/> jusqu'à la dernière étape.
/// </remarks>
public static class UsbKeyPlanner
{
    /// <summary>Étape qui efface le disque : avant elle, rien n'y est écrit.</summary>
    public const string EraseStepId = "usb:disk";

    /// <summary>Portée ouverte pendant la lecture de l'ISO.</summary>
    private const string Scope = "usb";

    /// <summary>Plus grande partition FAT32 créée : Windows n'en formate pas de plus de 32 Go.</summary>
    private const int MaxFat32Megabytes = 32_000;

    /// <summary>Taille des parties d'un install.wim découpé, celle de la documentation de Microsoft.</summary>
    private const int SplitMegabytes = 3800;

    private const long Megabyte = 1024 * 1024;

    /// <summary>Plan de création de la clé ; ses erreurs (<see cref="BuildPlan.Issues"/>) empêchent son exécution.</summary>
    /// <param name="request">Image, disque et réglages.</param>
    /// <param name="tools">Outils externes (dism.exe, ADK).</param>
    /// <param name="inputs">Lecture de la source, pour les contrôles faits dès maintenant ; sans elle, ils ont lieu à l'exécution.</param>
    public static BuildPlan BuildPlan(UsbKeyRequest request, IToolLocator? tools = null, IPlanInputs? inputs = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        tools ??= DefaultToolLocator.Instance;
        inputs ??= NoPlanInputs.Instance;
        var layout = new WorkspaceLayout(request.WorkspaceRoot);
        var plan = new BuildPlan
        {
            Title = $"Clé USB — {request.Disk.Name}",
            PresetName = "Clé USB",
            Layout = layout,
            CreatedAt = request.Timestamp ?? DateTimeOffset.Now,
        };
        var source = WinPath.Normalize((request.Source ?? string.Empty).Trim());
        plan.Issues.AddRange(Check(request, source, inputs));
        plan.Steps.AddRange(Steps(request, source, layout, tools, inputs));
        return plan;
    }

    /// <summary>Le plan crée une clé USB.</summary>
    public static bool IsUsbPlan(BuildPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return plan.Steps.Any(s => s.Id == EraseStepId);
    }

    private static IEnumerable<ValidationIssue> Check(UsbKeyRequest request, string source, IPlanInputs inputs)
    {
        if (!WinPath.IsRooted(source))
        {
            yield return Error(UsbIssues.SourceNotFound, source.Length == 0 ? "Aucune image choisie." : "Chemin complet attendu : " + source);
        }

        if (request.Disk.FindBlocker(source, request.WorkspaceRoot) is { } blocker)
        {
            yield return Error(UsbIssues.DiskRefused, $"Le disque {request.Disk.Number} ne peut pas être effacé : {blocker}.");
        }
        else if (!request.Disk.IsRemovable)
        {
            yield return new ValidationIssue(IssueSeverity.Warning, UsbIssues.NotRemovable, $"{request.Disk.Name} n'est ni une clé USB ni une carte SD.");
        }

        if (!string.IsNullOrWhiteSpace(request.Label) && UsbVolumeLabel.Validate(request.Label) is { } problem)
        {
            yield return Error(UsbIssues.InvalidLabel, problem);
        }

        if (!inputs.IsAvailable || !WinPath.IsRooted(source))
        {
            yield break;
        }

        if (request.IsIso)
        {
            if (inputs.GetFileSize(source) is not { } size)
            {
                yield return Error(UsbIssues.SourceNotFound, "ISO introuvable : " + source);
            }
            else if (size > Capacity(request))
            {
                yield return TooSmall(request, size);
            }

            yield break;
        }

        if (WinPath.IsUnder(request.WorkspaceRoot, source))
        {
            // Racine d'un disque, le plus souvent : inutile d'en lire tous les fichiers.
            yield return Error(UsbIssues.SourceNotFound, "Ce dossier contient l'espace de travail : " + source);
            yield break;
        }

        var files = Files(source, inputs);
        if (files.Count == 0)
        {
            yield return Error(UsbIssues.SourceNotFound, (inputs.DirectoryExists(source) ? "Dossier vide : " : "Dossier introuvable : ") + source);
            yield break;
        }

        foreach (var file in files.Where(f => f.Size > MediaPlanner.Fat32MaxFileSize))
        {
            if (request.Layout == UsbKeyLayout.Fat32Ntfs)
            {
                if (IsBootFile(file.Name))
                {
                    yield return Error(UsbIssues.FileTooLarge, $"{file.Name} dépasse 4 Go : FAT32 ne peut pas le contenir.");
                }
            }
            else if (!IsInstallWim(file.Name))
            {
                yield return Error(UsbIssues.FileTooLarge, $"{file.Name} dépasse 4 Go : choisissez les partitions FAT32 et NTFS.");
            }
        }

        var needed = files.Sum(f => f.Size);
        if (needed > Capacity(request))
        {
            yield return TooSmall(request, needed);
        }

        if (!files.Any(f => f.Name.Equals(@"sources\boot.wim", StringComparison.OrdinalIgnoreCase)))
        {
            yield return new ValidationIssue(IssueSeverity.Warning, UsbIssues.NotBootable, @"La clé ne démarrera pas : sources\boot.wim est absent.");
        }
    }

    private static IEnumerable<PlanStep> Steps(UsbKeyRequest request, string source, WorkspaceLayout layout, IToolLocator tools, IPlanInputs inputs)
    {
        var disk = request.Disk;
        var temp = WinPath.Combine(layout.TempDirectory, "usb");
        var twoPartitions = request.Layout == UsbKeyLayout.Fat32Ntfs;
        var label = string.IsNullOrWhiteSpace(request.Label) ? UsbVolumeLabel.Fallback : request.Label.Trim();
        (string, object?)[] common =
        [
            ("NtlState", WinPath.Combine(temp, "etat.json")),
            ("NtlNumber", disk.Number),
            ("NtlName", disk.Name),
            ("NtlPath", disk.DevicePath ?? string.Empty),
            ("NtlSize", disk.SizeBytes),
            ("NtlSerial", disk.SerialNumber ?? string.Empty),
        ];

        PowerShellAction Script(string description, string body, params (string, object?)[] variables) =>
            Compose(description, body, [.. common, .. variables]);

        yield return new PlanStep
        {
            Id = "usb:workspace",
            Title = "Espace de travail",
            Phase = PlanPhase.Prepare,
            Actions = [new CreateDirectoryAction(temp), new CreateDirectoryAction(layout.LogDirectory)],
        };

        yield return new PlanStep
        {
            Id = "usb:source",
            Title = "Lecture de " + WinPath.GetFileName(source),
            Phase = PlanPhase.Prepare,
            IsLongRunning = true,
            OpensScope = new ScopeOpen(Scope, [Script("Démontage de l'ISO", "CloseSource.ps1") with { AllowFailure = true }]),
            Actions =
            [
                Script("Contenu de l'image et place nécessaire", "OpenSource.ps1",
                    ("NtlSource", source),
                    ("NtlIsIso", request.IsIso),
                    ("NtlStaging", WinPath.Combine(temp, "source.iso")),
                    ("NtlTwoPartitions", twoPartitions),
                    ("NtlFatMb", MaxFat32Megabytes)),
            ],
        };

        yield return new PlanStep
        {
            Id = EraseStepId,
            Title = $"Effacement et formatage de {disk.Name} ({disk.SizeText})",
            Phase = PlanPhase.Media,
            Actions =
            [
                Script($"Effacer le {disk.Identity}", "PrepareDisk.ps1",
                    ("NtlId", disk.DiskId ?? string.Empty),
                    ("NtlProtected", new[] { source, layout.Root }),
                    ("NtlGpt", request.Layout == UsbKeyLayout.GptFat32),
                    ("NtlTwoPartitions", twoPartitions),
                    ("NtlFatMb", MaxFat32Megabytes),
                    ("NtlUnfinished", UsbVolumeLabel.Unfinished)),
            ],
        };

        yield return new PlanStep
        {
            Id = "usb:copy",
            Title = "Copie des fichiers",
            Phase = PlanPhase.Media,
            IsLongRunning = true,
            Actions = [Script("Copier les fichiers sur la clé", "CopyFiles.ps1", ("NtlTwoPartitions", twoPartitions)) with { OutputKind = ProcessOutputKind.Dism }],
        };

        if (!twoPartitions && MayNeedSplit(request, source, inputs))
        {
            yield return new PlanStep
            {
                Id = "usb:split",
                Title = "Découpage de l'image d'installation",
                Phase = PlanPhase.Media,
                IsLongRunning = true,
                Actions =
                [
                    Script("Découper install.wim s'il dépasse 4 Go", "SplitImage.ps1",
                        ("NtlDism", tools.DismPath),
                        ("NtlLog", layout.DismLogFile),
                        ("NtlPartMb", SplitMegabytes)) with { OutputKind = ProcessOutputKind.Dism },
                ],
            };
        }

        yield return new PlanStep
        {
            Id = "usb:boot",
            Title = "Démarrage",
            Phase = PlanPhase.Media,
            Actions =
            [
                Script("Rendre la clé amorçable", "WriteBoot.ps1",
                    ("NtlBios", request.Layout != UsbKeyLayout.GptFat32),
                    ("NtlBootsect", BootsectPaths(tools))),
            ],
        };

        yield return new PlanStep
        {
            Id = "usb:finish",
            Title = "Fin d'écriture",
            Phase = PlanPhase.Media,
            ClosesScope = new ScopeClose(Scope),
            Actions = [Script("Donner son étiquette à la clé", "Finish.ps1", ("NtlLabel", label), ("NtlAsciiLabel", UsbVolumeLabel.ToAscii(label)))],
        };
    }

    /// <summary>Script : fonctions du support (<c>Media/Common.ps1</c>), de la clé (<c>Media/Usb/Common.ps1</c>), puis corps.</summary>
    private static PowerShellAction Compose(string description, string body, IReadOnlyList<(string Name, object? Value)> variables)
    {
        var builder = new StringBuilder();
        builder.Append("# NTLike : ").Append(description).Append('\n');
        builder.Append("# ").Append(EmbeddedTemplates.ReadText("Common/GeneratedHeader.txt").Trim()).Append('\n');
        builder.Append("#requires -Version 5.1\n$ErrorActionPreference = 'Stop'\n$ProgressPreference = 'SilentlyContinue'\n\n");
        foreach (var (name, value) in variables)
        {
            builder.Append('$').Append(name).Append(" = ").Append(MediaScripts.Value(value)).Append('\n');
        }

        builder.Append('\n').Append(MediaScripts.Template("Common.ps1"));
        builder.Append('\n').Append(MediaScripts.Template("Usb/Common.ps1"));
        builder.Append('\n').Append(MediaScripts.Template("Usb/" + body));
        return new PowerShellAction(MediaScripts.ToCrLf(builder.ToString())) { Description = description };
    }

    /// <summary>Un ISO de 4 Go au plus ne contient pas de fichier plus grand ; d'un dossier, la taille est connue.</summary>
    private static bool MayNeedSplit(UsbKeyRequest request, string source, IPlanInputs inputs) =>
        !inputs.IsAvailable
        || (request.IsIso
            ? inputs.GetFileSize(source) is not { } size || size > MediaPlanner.Fat32MaxFileSize
            : inputs.GetFileSize(WinPath.Combine(source, "sources", "install.wim")) > MediaPlanner.Fat32MaxFileSize);

    private static List<(string Name, long Size)> Files(string source, IPlanInputs inputs)
    {
        var root = WinPath.TrimTrailingSeparator(source);
        var prefix = root.EndsWith(WinPath.Separator) ? root.Length : root.Length + 1;
        return inputs.EnumerateFiles(source, "*", recurse: true)
            .Select(WinPath.Normalize)
            .Where(f => f.Length > prefix)
            .Select(f => (Name: f[prefix..], Size: inputs.GetFileSize(f) ?? 0))
            .Where(f => !f.Name.StartsWith(@"System Volume Information\", StringComparison.OrdinalIgnoreCase) && !f.Name.StartsWith(@"$RECYCLE.BIN\", StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    private static bool IsInstallWim(string name) => name.Equals(@"sources\install.wim", StringComparison.OrdinalIgnoreCase);

    private static bool IsBootFile(string name) =>
        !name.StartsWith(@"sources\", StringComparison.OrdinalIgnoreCase) || name.Equals(@"sources\boot.wim", StringComparison.OrdinalIgnoreCase);

    /// <summary>Place utilisable ; celle d'un disque de taille inconnue est vérifiée à l'exécution.</summary>
    private static long Capacity(UsbKeyRequest request) =>
        request.Disk.SizeBytes <= 0 ? long.MaxValue
        : request.Layout == UsbKeyLayout.Fat32Ntfs ? request.Disk.SizeBytes
        : Math.Min(request.Disk.SizeBytes, MaxFat32Megabytes * Megabyte);

    private static ValidationIssue TooSmall(UsbKeyRequest request, long needed) =>
        Error(UsbIssues.NotEnoughSpace, $"Pas assez de place : {UsbDisk.FormatSize(needed)} nécessaires, {UsbDisk.FormatSize(Capacity(request))} utilisables.");

    /// <summary>bootsect.exe de l'ADK, si le support n'en a pas (support WinPE).</summary>
    private static string[] BootsectPaths(IToolLocator tools)
    {
        var kit = tools.WinPEAddonPath is { } addon ? WinPath.GetDirectoryName(WinPath.TrimTrailingSeparator(addon)) : null;
        return kit is null ? [] : [WinPath.Combine(kit, "Deployment Tools", "amd64", "BCDBoot", "bootsect.exe"), WinPath.Combine(kit, "Deployment Tools", "x86", "BCDBoot", "bootsect.exe")];
    }

    private static ValidationIssue Error(string code, string message) => new(IssueSeverity.Error, code, message);
}
