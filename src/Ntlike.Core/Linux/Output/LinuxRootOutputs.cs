using System.Globalization;
using Ntlike.Core.Deployment.Fog.Capture;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Install;
using Ntlike.Core.Linux.Media;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;

namespace Ntlike.Core.Linux.Output;

/// <summary>Disques et archives faits à partir d'un système racine modifié, pendant qu'il est ouvert (<c>$NTL_ROOT</c>).</summary>
public static class LinuxRootOutputs
{
    /// <summary>Secret du script d'ouverture ou de chiffrement d'un disque.</summary>
    internal const string Passphrase = "PASSPHRASE";

    private const string Recovery = "RECOVERY";
    private const long Gigabyte = 1L << 30;

    /// <summary>Étapes à placer après les modifications du système <paramref name="target"/> et avant sa fermeture.</summary>
    public static IEnumerable<PlanStep> Plan(LinuxPlanContext context, LinuxTarget target)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(target);
        if (LinuxOutputFiles.Targets(context).Contains(target))
        {
            var output = context.Options.Output;
            if (!LinuxOutputFiles.IsCopy(context.Image, output) && LinuxOutputFiles.Disks(context.Image, output) is { Count: > 0 } disks)
            {
                foreach (var step in Disk(context, target, disks))
                {
                    yield return step;
                }
            }

            var archives = LinuxOutputFiles.Archives(context.Image, output, context.Common.Request.SourcePath);
            foreach (var step in Archive(context, target, "archive", archives.Where(f => f != LinuxArchiveFormat.Wsl).ToList())
                .Concat(Archive(context, target, "wsl", archives.Where(f => f == LinuxArchiveFormat.Wsl).ToList())))
            {
                yield return step;
            }
        }

        foreach (var step in FogDirectImagePlanner.Plan(context, target))
        {
            yield return step;
        }
    }

    /// <summary>Fichiers produits : nom montré, chemin sur l'ordinateur.</summary>
    public static IReadOnlyList<(string Label, string Path)> Describe(LinuxPlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var output = context.Options.Output;
        var targets = LinuxOutputFiles.Targets(context);
        return
        [
            .. targets.SelectMany(t => LinuxOutputFiles.Disks(context.Image, output).Select(f => (Label("Disque", t), LinuxOutputFiles.DiskPath(context, t, f)))),
            .. targets.SelectMany(t => LinuxOutputFiles.Archives(context.Image, output, context.Common.Request.SourcePath)
                .Select(f => (Label(f == LinuxArchiveFormat.Wsl ? "Distribution WSL" : "Archive", t), LinuxOutputFiles.ArchivePath(context, t, f)))),
        ];

        string Label(string kind, LinuxTarget target) => targets.Count > 1 ? $"{kind}, {target.Name}" : kind;
    }

    /// <summary>Résultats demandés qu'une clé USB peut recevoir tels quels, l'ISO d'abord : chemins sur l'ordinateur, présents ou non.</summary>
    public static IReadOnlyList<string> KeySources(LinuxPlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var output = context.Options.Output;
        return
        [
            .. context.HasIso ? [LinuxMedia.IsoPath(context)] : Array.Empty<string>(),
            .. output.Disk.Enabled && output.Disk.Formats.Contains(LinuxDiskFormat.Raw)
                ? LinuxOutputFiles.Targets(context).Select(t => LinuxOutputFiles.DiskPath(context, t, LinuxDiskFormat.Raw)) : [],
        ];
    }

    /// <summary>Programmes nécessaires sur le système qui construit, image FOG comprise.</summary>
    public static IReadOnlyList<string> Tools(LinuxPlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return [.. Tools(context.Options.Output), .. FogDirectImagePlanner.Tools(context.Preset)];
    }

    /// <summary>Programmes nécessaires aux seuls résultats de <c>linux.output</c>.</summary>
    public static IReadOnlyList<string> Tools(LinuxOutputOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var tools = new List<string>();
        if (options.Disk.Enabled)
        {
            tools.AddRange(["qemu-img", "sfdisk", "jq", "mkfs.vfat", "mcopy", "mkfs.ext4"]);
            tools.AddRange(options.Disk.Partitions == LinuxDiskPartitions.Install ? ["mkfs.xfs", "mkfs.btrfs", "lvm", "cryptsetup"]
                : LinuxDiskScheme.FileSystemOf(options.Disk.FileSystem) switch { "xfs" => ["mkfs.xfs"], "btrfs" => ["mkfs.btrfs"], _ => [] });
        }

        if (options.Archive.Enabled)
        {
            foreach (var format in options.Archive.Formats)
            {
                tools.AddRange(Tools(format));
            }
        }

        if (options.Content.Enabled)
        {
            tools.AddRange(["xorriso", "rsync"]);
            tools.AddRange(options.Content.Format switch { LinuxContentFormat.TarZst => ["zstd"], LinuxContentFormat.Zip => ["zip"], _ => [] });
        }

        return [.. tools.Distinct()];
    }

    internal static IReadOnlyList<string> Tools(LinuxArchiveFormat format) => format switch
    {
        LinuxArchiveFormat.SquashFs => ["mksquashfs"],
        LinuxArchiveFormat.Folder => ["rsync"],
        LinuxArchiveFormat.TarXz => ["pv", "xz"],
        LinuxArchiveFormat.TarZst => ["pv", "zstd"],
        _ => ["pv"],
    };

    /// <summary>Place que ces résultats prennent dans la session, en plus du reste, en octets.</summary>
    internal static long Space(LinuxPlanContext context)
    {
        var output = context.Options.Output;
        var disk = output.Disk.Enabled && !LinuxOutputFiles.IsCopy(context.Image, output);
        var scheme = disk ? LinuxDiskScheme.Of(context.Options) : null;

        // Les disques sont faits l'un après l'autre ; chiffré, un disque occupe toute sa taille.
        return disk ? LinuxOutputFiles.Targets(context).Select(t => scheme!.IsEncrypted ? DiskSize(context, t, scheme) : SystemSize(t) + (2 * Gigabyte)).DefaultIfEmpty().Max() : 0;
    }

    /// <summary>Taille du système une fois déplié : celle qu'annonce l'image, sinon d'après ses couches.</summary>
    private static long SystemSize(LinuxTarget target) => target.Variant?.Size ?? (target.Layers.Sum(l => l.Size) * 5 / 2);

    private static long DiskSize(LinuxPlanContext context, LinuxTarget target, LinuxDiskScheme scheme) => context.Options.Output.Disk.Gigabytes is > 0 and var size
        ? size * Gigabyte
        : (SystemSize(target) * 14 / 10) + (4 * Gigabyte) + ((long)scheme.FixedMegabytes << 20);

    private static IEnumerable<PlanStep> Disk(LinuxPlanContext context, LinuxTarget target, IReadOnlyList<LinuxDiskFormat> formats)
    {
        const string Name = "disk";
        var output = context.Options.Output;
        var scheme = LinuxDiskScheme.Of(context.Options);
        var size = output.Disk.Gigabytes is > 0 and var gigabytes ? ((long)gigabytes * 1024).ToString(CultureInfo.InvariantCulture) : "''";
        var options = string.Concat(new[] { scheme.Group is { } group ? " vg=" + group : string.Empty, scheme.IsEncrypted ? " crypt=1" : string.Empty, output.Disk.Grow ? " grow=1" : string.Empty });
        var kernel = context.Image.Kind == LinuxImageKind.Casper ? LinuxBootMenus.Main(context.Image)?.Kernel : null;
        yield return Step(
            context, target, "disk", "Disque", context.HostScript(
                "output-disk",
                $"ntl_disk_make {Name} '' {size}{options} <<<{LinuxShell.Quote(string.Join('\n', scheme.Lines))}\n" + (kernel is null ? string.Empty : $"ntl_disk_live_kernel {Name} \"$SOURCE\" {LinuxShell.Quote(kernel)}\n") + $"ntl_disk_prepare {Name}",
                kernel is null ? null : LiveMedia.Source(context)),
            [.. scheme.Lines.Select(Text)]);
        foreach (var step in Install(context, target, Name))
        {
            yield return step;
        }

        yield return Step(context, target, "boot", "Démarrage du disque", context.HostScript("output-boot", $"ntl_disk_close {Name}{Keep(context)}"), output.Disk.Boot switch
        {
            LinuxDiskBoot.Uefi => "GRUB, UEFI", LinuxDiskBoot.Bios => "GRUB, BIOS", _ => "GRUB, BIOS et UEFI",
        });
        if (scheme.IsEncrypted)
        {
            var install = context.Options.Install;
            var secrets = new Dictionary<string, string> { [Passphrase] = context.Secret(install.DiskPassphrase, LinuxInstallModule.PassphrasePurpose, "linux.install.diskPassphrase") ?? string.Empty };
            if (install.RecoveryPassphrase is { IsEmpty: false } recovery)
            {
                secrets[Recovery] = context.Secret(recovery, LinuxInstallModule.RecoveryPurpose, "linux.install.recoveryPassphrase") ?? string.Empty;
            }

            yield return Step(
                context, target, "encrypt", "Chiffrement du disque",
                context.HostScript("output-encrypt", $"ntl_disk_encrypt {Name} \"${Passphrase}\"{(secrets.ContainsKey(Recovery) ? $" \"${Recovery}\"" : string.Empty)}", secrets: secrets), "LUKS2");
        }

        foreach (var step in Save(context, target, formats, $"$NTL_SESSION/disks/{Name}/disk.raw", scheme.IsEncrypted ? DiskSize(context, target, scheme) : SystemSize(target)))
        {
            yield return step;
        }
    }

    /// <summary>Copies d'un disque brut, qui est ensuite effacé.</summary>
    /// <param name="disk">Chemin dans le système qui construit, variables bash admises.</param>
    /// <param name="size">Place prise par chaque fichier, en octets.</param>
    internal static IEnumerable<PlanStep> Save(LinuxPlanContext context, LinuxTarget target, IReadOnlyList<LinuxDiskFormat> formats, string disk, long size)
    {
        for (var i = 0; i < formats.Count; i++)
        {
            var path = LinuxOutputFiles.DiskPath(context, target, formats[i]);
            var body = $"ntl_disk_save \"{disk}\" {formats[i].ToString().ToLowerInvariant()} \"$OUTPUT\" \"$SOURCE\"{(i == formats.Count - 1 ? $"\nrm -f -- \"{disk}\"" : string.Empty)}";
            yield return Step(
                context, target, "convert", "Disque " + LinuxOutputModule.NameOf(formats[i]),
                context.HostScript("output-convert", body, Paths(context, path)), [path], new DiskSpaceNeed(path, size));
        }
    }

    private static IEnumerable<PlanStep> Archive(LinuxPlanContext context, LinuxTarget target, string name, IReadOnlyList<LinuxArchiveFormat> formats)
    {
        if (formats.Count == 0)
        {
            yield break;
        }

        var isWsl = name == "wsl";
        var body = $"ntl_archive_open {name}";
        IReadOnlyList<LinuxInput> inputs = [];
        if (isWsl)
        {
            var wsl = context.Options.Output.Archive.Wsl;
            inputs = string.IsNullOrWhiteSpace(wsl.Icon) ? [] : [new LinuxInput("wsl-icon", context.HostPath(wsl.Icon.Trim()))];
            var arguments = new[] { wsl.Name?.Trim(), wsl.User?.Trim(), wsl.AskAccount ? "1" : "0", wsl.Systemd is { } systemd ? systemd ? "true" : "false" : null, inputs.Count > 0 ? "1" : null };
            body += $"\nntl_disk_do {name} <<<{LinuxShell.Quote("ntl_wsl_system " + string.Join(' ', arguments.Select(LinuxShell.Quote)))}";
        }

        yield return Step(context, target, name, isWsl ? "Distribution WSL" : "Archive", context.HostScript("output-" + name, body, inputs: inputs), target.Name);
        foreach (var step in Install(context, target, name))
        {
            yield return step;
        }

        for (var i = 0; i < formats.Count; i++)
        {
            var format = formats[i];
            var path = LinuxOutputFiles.ArchivePath(context, target, format);
            var compression = format == LinuxArchiveFormat.SquashFs ? $" $(ntl_archive_compression {CompressionOf(context)})" : string.Empty;
            var save = string.Join('\n', new[]
            {
                i == 0 ? $"ntl_archive_close {name}{Keep(context)}" : string.Empty,
                $"ntl_archive_save {name} {format.ToString().ToLowerInvariant()} \"$OUTPUT\" \"$SOURCE\"{compression}",
                i == formats.Count - 1 ? $"ntl_archive_drop {name}" : string.Empty,
            }.Where(l => l.Length > 0));
            yield return Step(
                context, target, "save", LinuxOutputModule.NameOf(format), context.HostScript("output-save", save, Paths(context, path)), [path],
                new DiskSpaceNeed(path, format is LinuxArchiveFormat.Folder or LinuxArchiveFormat.Tar ? SystemSize(target) : SystemSize(target) * 2 / 5));
        }
    }

    private static string CompressionOf(LinuxPlanContext context) => context.Options.Output.Compression.ToString().ToLowerInvariant();

    /// <summary>Étapes de fin d'installation, dans la racine d'un disque ou d'une archive.</summary>
    private static IEnumerable<PlanStep> Install(LinuxPlanContext context, LinuxTarget target, string name)
    {
        if (context.InstallSteps.Count == 0)
        {
            yield break;
        }

        var files = LinuxFileScript.For(LinuxPayload.Files(context, context.InstallSteps), "/run/ntlike-install", "output-" + name);
        yield return Step(
            context, target, "install", "Fin de l'installation",
            context.HostScript("output-install", $"NTL_TARGET=$NTL_SESSION/disks/{name}/root\n{files.Body}\nntl_disk_install {name}", inputs: files.Inputs, secrets: files.Secrets),
            [.. context.InstallSteps.Select(s => s.Title)]);
    }

    internal static string Keep(LinuxPlanContext context) => context.Options.Output.Generalize ? string.Empty : " keep";

    private static Dictionary<string, string> Paths(LinuxPlanContext context, string output) => new() { ["SOURCE"] = context.Common.Request.SourcePath, ["OUTPUT"] = output };

    /// <summary>« /boot, 1024 Mo, ext4 ».</summary>
    private static string Text(string line)
    {
        var fields = line.Split('|');
        var name = fields[0] == "bios" ? "Démarrage BIOS" : fields[3] == "swap" ? "Échange" : fields[3];
        return string.Join(", ", new[] { name, fields[1].Length > 0 ? fields[1] + " Mo" : "le reste", fields[2] is "swap" ? string.Empty : fields[2] }.Where(f => f.Length > 0));
    }

    private static PlanStep Step(LinuxPlanContext context, LinuxTarget target, string name, string title, LinuxScript script, params IReadOnlyList<string> lines) => Step(context, target, name, title, script, lines, null);

    private static PlanStep Step(LinuxPlanContext context, LinuxTarget target, string name, string title, LinuxScript script, IReadOnlyList<string> lines, DiskSpaceNeed? space) => new()
    {
        Id = context.Common.StepId("linux-output-" + name),
        Title = title,
        Phase = PlanPhase.Export,
        TargetLabel = target.Name,
        IsLongRunning = true,
        Actions = [new LinuxScriptAction(script) { Description = title, Lines = lines }],
        DiskSpace = space is null ? [] : [space],
    };
}
