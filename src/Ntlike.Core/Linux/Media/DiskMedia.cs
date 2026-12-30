using System.Globalization;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Output;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Linux.Media;

/// <summary>Disque : ses systèmes de fichiers sont modifiés sur place, dans une copie.</summary>
/// <remarks>La racine est trouvée à l'exécution, LVM et LUKS compris : l'image peut n'avoir aucune couche connue.</remarks>
public sealed class DiskMedia : LinuxMedia
{
    private const string Copy = "$NTL_SESSION/disks/image/disk.raw";

    public override IReadOnlyList<LinuxImageKind> Kinds { get; } = [LinuxImageKind.Disk];

    public override IEnumerable<PlanStep> Plan(LinuxPlanContext context, LinuxWork work)
    {
        ArgumentNullException.ThrowIfNull(work);
        var output = context.Options.Output;
        var size = context.Image.Disk?.Size ?? 0;
        yield return Open(context, [.. new[] { "qemu-img", "sfdisk", "jq", "mcopy", "e2fsck" }.Concat(LinuxRootOutputs.Tools(context)).Distinct()], size > 0 ? size + LinuxRootOutputs.Space(context) : null);
        if (work.Targets.FirstOrDefault(t => t.Target.Kind == LinuxTargetKind.Installed) is { } job)
        {
            var source = new Dictionary<string, string> { ["SOURCE"] = context.Common.Request.SourcePath };
            var passphrase = context.Options.Image.Passphrase is { IsEmpty: false } secret
                ? context.Secret(secret, LinuxImageModule.PassphrasePurpose, LinuxImageModule.PassphrasePath) ?? string.Empty
                : null;
            var isCopy = LinuxOutputFiles.IsCopy(context.Image, output);
            var megabytes = isCopy && output.Disk is { Enabled: true, Gigabytes: > 0 and var gigabytes } ? ((long)gigabytes * 1024).ToString(CultureInfo.InvariantCulture) : "''";
            var formats = isCopy ? LinuxOutputFiles.Disks(context.Image, output) : [];
            var space = Math.Min(size, context.Image.Layers.Sum(l => l.Size) is > 0 and var used ? used : size);
            var edits = Edit(context, job).Concat(LinuxRootOutputs.Plan(context, job.Target)).ToList();
            if (formats.Count > 0 && edits.Count == 0 && megabytes == "''" && !output.Generalize)
            {
                // Seul le format change : le disque est copié octet pour octet, sans ouvrir ses partitions.
                yield return Host(context, job.Target, "mount", "Lecture du disque", PlanPhase.Export, context.HostScript("mount", "ntl_image_copy \"$SOURCE\"", source), context.Image.Name ?? job.Target.Name);
                foreach (var step in LinuxRootOutputs.Save(context, job.Target, formats, Copy, space))
                {
                    yield return step;
                }

                yield return Close(context);
                yield break;
            }

            yield return Host(
                context, job.Target, "mount", "Ouverture du disque", PlanPhase.Mount,
                context.HostScript(
                    "mount", $"ntl_image_open \"$SOURCE\" {megabytes}{(passphrase is null ? string.Empty : $" \"${LinuxRootOutputs.Passphrase}\"")}", source,
                    secrets: passphrase is null ? null : new Dictionary<string, string> { [LinuxRootOutputs.Passphrase] = passphrase }),
                [.. context.Image.Disk?.Partitions.Select(p => $"Partition {p.Number.ToString(CultureInfo.InvariantCulture)}, {FrenchFormat.Size(p.Length)}") ?? []]);
            foreach (var step in edits)
            {
                yield return step;
            }

            yield return Host(
                context, job.Target, "pack", "Fermeture du disque", PlanPhase.Export,
                context.HostScript("pack", $"ntl_image_close{LinuxRootOutputs.Keep(context)}{(formats.Count == 0 ? $"\nrm -f -- \"{Copy}\"" : string.Empty)}"),
                context.Image.Name ?? job.Target.Name);
            foreach (var step in LinuxRootOutputs.Save(context, job.Target, formats, Copy, space))
            {
                yield return step;
            }
        }

        yield return Close(context);
    }

    public override IReadOnlyList<(string Label, string Path)> Outputs(LinuxPlanContext context) => LinuxRootOutputs.Describe(context);
}
