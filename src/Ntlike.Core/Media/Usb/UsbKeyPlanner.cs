using System.Text;
using Ntlike.Core.Catalog;
using Ntlike.Core.Execution;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Images.Disks;
using Ntlike.Core.Linux.Images.FileSystems;
using Ntlike.Core.Linux.Media;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.SecureBoot;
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

    /// <summary>Le menu de l'image demande déjà de garder les changements.</summary>
    public static bool IsPersistent(LinuxImageInfo? image) => image is not null && LinuxBootMenus.Main(image)?.Parameters.Contains("persistent") == true;

    /// <summary>L'image sait garder ses changements : casper crée lui-même sa partition dans la place libre de la clé.</summary>
    public static bool CanPersist(LinuxImageInfo? image) => image is { Kind: LinuxImageKind.Casper };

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

        var isRaw = request.Layout == UsbKeyLayout.Raw;
        if (request.Persistent && !CanPersist(request.Linux))
        {
            yield return new ValidationIssue(IssueSeverity.Warning, UsbIssues.NoPersistence, "Cette image ne garde pas ses changements sur une clé.");
        }
        else if (request.Persistent && isRaw && !IsPersistent(request.Linux))
        {
            yield return new ValidationIssue(
                IssueSeverity.Warning, UsbIssues.NoPersistence, "La copie brute garde le menu de l'image, sans « persistent ».") { Detail = "Ajoutez ce paramètre du noyau à l'image, ou choisissez une partition FAT32." };
        }

        if (!isRaw && !string.IsNullOrWhiteSpace(request.Label) && UsbVolumeLabel.Validate(request.Label) is { } problem)
        {
            yield return Error(UsbIssues.InvalidLabel, problem);
        }

        if (!request.IsIso && !isRaw && WinPath.IsRooted(source) && ContainsWorkspace(request, source))
        {
            // Racine d'un disque, le plus souvent : inutile d'en lire tous les fichiers.
            yield return Error(UsbIssues.SourceNotFound, "Ce dossier contient l'espace de travail : " + source);
            yield break;
        }

        if (!inputs.IsAvailable || !WinPath.IsRooted(source))
        {
            yield break;
        }

        if (request.IsIso || isRaw)
        {
            if (isRaw && inputs.DirectoryExists(source))
            {
                yield return Error(UsbIssues.RawNeedsFile, "La copie brute demande un fichier ISO.");
                yield break;
            }

            if (inputs.GetFileSize(source) is not { } size)
            {
                yield return Error(UsbIssues.SourceNotFound, "ISO introuvable : " + source);
            }
            else if (size > Capacity(request))
            {
                yield return TooSmall(request, size);
            }
            else if (isRaw && IsVirtualDisk(source))
            {
                yield return new ValidationIssue(IssueSeverity.Warning, UsbIssues.VirtualDisk, "Disque virtuel : une clé copiée ainsi ne démarrera pas.") { Detail = "Prenez un disque au format « raw »." };
            }
            else if (isRaw && request.IsIso && request.Linux is null)
            {
                yield return new ValidationIssue(IssueSeverity.Warning, UsbIssues.NotBootable, "La clé ne démarrera pas : cette ISO n'est pas celle d'un système Linux.");
            }

            yield break;
        }

        var files = Files(source, inputs);
        if (files.Count == 0)
        {
            yield return Error(UsbIssues.SourceNotFound, (inputs.DirectoryExists(source) ? "Dossier vide : " : "Dossier introuvable : ") + source);
            yield break;
        }

        var isLinux = request.Linux is not null || IsLinux(files.Select(f => f.Name));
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
                yield return Error(UsbIssues.FileTooLarge, $"{file.Name} dépasse 4 Go : choisissez {(isLinux ? "la copie brute" : "les partitions FAT32 et NTFS")}.");
            }
        }

        var needed = files.Sum(f => f.Size);
        if (needed > Capacity(request))
        {
            yield return TooSmall(request, needed);
        }

        if (isLinux)
        {
            if (!files.Any(f => f.Name.StartsWith(@"efi\boot\boot", StringComparison.OrdinalIgnoreCase)))
            {
                yield return new ValidationIssue(IssueSeverity.Warning, UsbIssues.NotBootable, @"La clé ne démarrera pas : efi\boot est absent.");
            }
        }
        else if (!files.Any(f => f.Name.Equals(@"sources\boot.wim", StringComparison.OrdinalIgnoreCase)))
        {
            yield return new ValidationIssue(IssueSeverity.Warning, UsbIssues.NotBootable, @"La clé ne démarrera pas : sources\boot.wim est absent.");
        }
    }

    /// <summary>
    /// Le fichier emballe un disque au lieu d'en avoir les octets, d'après son en-tête ; d'après son extension s'il est illisible. Un VHD fixe n'a
    /// qu'un pied, sans effet sur une clé.
    /// </summary>
    internal static bool IsVirtualDisk(string source)
    {
        try
        {
            using var file = new FileSource(source);
            return VirtualDisk.FormatOf(file) switch
            {
                DiskFormat.Raw => false,
                DiskFormat.Vhd => file.Read(0, 8).AsSpan().SequenceEqual("conectix"u8),
                _ => true,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return VirtualDiskExtensions.Contains(WinPath.GetExtension(source), StringComparer.OrdinalIgnoreCase);
        }
    }

    private static readonly string[] VirtualDiskExtensions = [".qcow2", ".vhdx", ".vhd", ".vmdk", ".vdi"];

    private static bool ContainsWorkspace(UsbKeyRequest request, string source) =>
        WinPath.IsUnder(WinPath.ComparisonPath(request.WorkspaceRoot), WinPath.ComparisonPath(source));

    /// <summary>Dossiers des supports Linux.</summary>
    private static bool IsLinux(IEnumerable<string> names) => names.Any(n => LinuxFolders.Any(f => n.StartsWith(f, StringComparison.OrdinalIgnoreCase)));

    private static readonly string[] LinuxFolders = [@"casper\", @"live\", @"LiveOS\", @"arch\", @"boot\grub\", @"isolinux\", @"images\pxeboot\", @"install.amd\"];

    private static IEnumerable<PlanStep> Steps(UsbKeyRequest request, string source, WorkspaceLayout layout, IToolLocator tools, IPlanInputs inputs)
    {
        var disk = request.Disk;
        var temp = WinPath.Combine(layout.TempDirectory, "usb");
        var twoPartitions = request.Layout == UsbKeyLayout.Fat32Ntfs;
        var isLinux = request.Linux is not null || (!request.IsIso && inputs.IsAvailable && WinPath.IsRooted(source) && !ContainsWorkspace(request, source) && IsLinux(Files(source, inputs).Select(f => f.Name)));
        var keepsChanges = request.Persistent && !twoPartitions;
        var label = string.IsNullOrWhiteSpace(request.Label) ? UsbVolumeLabel.Fallback : request.Label.Trim();
        if (isLinux)
        {
            // Le menu de l'image cherche cette étiquette, à la lettre près ; Windows écrit celles de FAT32 en majuscules sans accent.
            label = UsbVolumeLabel.ToAscii(label).ToUpperInvariant();
        }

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

        if (request.Layout == UsbKeyLayout.Raw)
        {
            foreach (var step in RawSteps(request, source, layout, Script))
            {
                yield return step;
            }

            yield break;
        }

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
                    ("NtlPersistent", keepsChanges),
                    ("NtlLinux", isLinux),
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

        if (isLinux)
        {
            // Le menu cherche le support par son étiquette, et demande à la session de garder ses changements.
            yield return new PlanStep
            {
                Id = "usb:menu",
                Title = "Menu de démarrage",
                Phase = PlanPhase.Media,
                Actions = [Script("Adapter le menu à la clé", "LinuxMenu.ps1", ("NtlImageLabel", request.Linux?.Label ?? string.Empty), ("NtlLabel", label), ("NtlPersistent", keepsChanges))],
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
                    ("NtlLinux", isLinux),
                    ("NtlBootsect", BootsectPaths(tools))),
            ],
        };

        if (request.Loader is { } loader && !isLinux)
        {
            yield return new PlanStep
            {
                Id = "usb:secureboot",
                Title = "Chargeur Secure Boot",
                Phase = PlanPhase.Media,
                Actions = [new SwitchBootLoaderAction(WinPath.Combine(temp, "etat.json"), loader)],
            };
        }

        yield return new PlanStep
        {
            Id = "usb:finish",
            Title = "Fin d'écriture",
            Phase = PlanPhase.Media,
            ClosesScope = new ScopeClose(Scope),
            Actions = [Script("Donner son étiquette à la clé", "Finish.ps1", ("NtlLabel", label), ("NtlAsciiLabel", UsbVolumeLabel.ToAscii(label)))],
        };
    }

    /// <summary>Copie brute : rien n'est monté, l'image donne sa table des partitions à la clé.</summary>
    private static IEnumerable<PlanStep> RawSteps(UsbKeyRequest request, string source, WorkspaceLayout layout, Func<string, string, (string, object?)[], PowerShellAction> script)
    {
        var disk = request.Disk;
        yield return new PlanStep
        {
            Id = EraseStepId,
            Title = $"Effacement de {disk.Name} ({disk.SizeText})",
            Phase = PlanPhase.Media,
            Actions =
            [
                script($"Effacer le {disk.Identity}", "RawErase.ps1",
                    [("NtlSource", source), ("NtlId", disk.DiskId ?? string.Empty), ("NtlProtected", new[] { source, layout.Root })]),
            ],
        };
        yield return new PlanStep
        {
            Id = "usb:write",
            Title = "Copie de " + WinPath.GetFileName(source),
            Phase = PlanPhase.Media,
            IsLongRunning = true,
            Actions =
            [
                script("Écrire l'image sur la clé", "RawWrite.ps1",
                    [("NtlSource", source), ("NtlProtected", new[] { source, layout.Root })]) with { OutputKind = ProcessOutputKind.Dism },
            ],
        };
        yield return new PlanStep
        {
            Id = "usb:verify",
            Title = "Relecture de la clé",
            Phase = PlanPhase.Media,
            IsLongRunning = true,
            Actions =
            [
                script("Comparer la clé à l'image", "RawVerify.ps1", [("NtlProtected", new[] { source, layout.Root })]) with { OutputKind = ProcessOutputKind.Dism },
            ],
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

    /// <summary>Fichier dont le démarrage a besoin : un autre, trop grand pour FAT32, n'est que sur la partition NTFS.</summary>
    private static bool IsBootFile(string name) =>
        BootFiles.Any(f => name.StartsWith(f, StringComparison.OrdinalIgnoreCase)) || name.Equals(@"sources\boot.wim", StringComparison.OrdinalIgnoreCase);

    private static readonly string[] BootFiles = [@"boot\", @"efi\", "bootmgr"];

    /// <summary>Place utilisable ; celle d'un disque de taille inconnue est vérifiée à l'exécution.</summary>
    private static long Capacity(UsbKeyRequest request) =>
        request.Disk.SizeBytes <= 0 ? long.MaxValue
        : request.Layout is UsbKeyLayout.Fat32Ntfs or UsbKeyLayout.Raw ? request.Disk.SizeBytes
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
