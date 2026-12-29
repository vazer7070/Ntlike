using Ntlike.Core.Dism;
using Ntlike.Core.Linux.Media;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Media;

namespace Ntlike.Core.Planning;

/// <summary>Fichiers qu'une construction doit produire.</summary>
public static class BuildOutputs
{
    /// <summary>Nom montré et chemin de chaque fichier ; pour Windows, l'image d'installation vient en premier.</summary>
    public static IReadOnlyList<(string Label, string Path)> Of(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Request.LinuxImage is { } linux)
        {
            return LinuxMedia.For(linux.Kind)?.Outputs(new LinuxPlanContext(context, linux)) ?? [];
        }

        var outputs = new List<(string, string)> { ("Image d'installation", ImagePlanner.DescribeFinalInstallImage(context).Path) };
        if ((context.Preset.Output.CreateIso || !string.IsNullOrWhiteSpace(context.Request.IsoOutputPath)) && context.MediaRoot is not null && IsoOutputPath.Resolve(context).Path is { } iso)
        {
            outputs.Add(("ISO", iso));
        }

        if (VirtualDiskPlanner.ResolveDiskPath(context) is { } disk)
        {
            outputs.Add(("Disque virtuel", disk));
        }

        return outputs;
    }
}
