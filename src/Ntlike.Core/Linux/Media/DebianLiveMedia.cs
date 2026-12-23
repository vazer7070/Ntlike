using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Planning;

namespace Ntlike.Core.Linux.Media;

/// <summary>Debian live et dérivées (<c>live/</c>).</summary>
/// <remarks>Les installeurs, Calamares et celui de Debian, copient <c>filesystem.squashfs</c> et rien d'autre : il est refait. C'est aussi la session live.</remarks>
public sealed class DebianLiveMedia : LiveMedia
{
    private const string System = "filesystem";

    public override IReadOnlyList<LinuxImageKind> Kinds { get; } = [LinuxImageKind.DebianLive];

    private protected override void Systems(LinuxPlanContext context, LinuxWork work, Arrangement arrangement, bool isRepositoryChanged)
    {
        if (work.Targets.FirstOrDefault(t => t.Target.Kind == LinuxTargetKind.Installed) is not { Target.Layers.Count: > 0 } part || (part.Steps.Count == 0 && !isRepositoryChanged))
        {
            return;
        }

        var layer = part.Target.Layers.FirstOrDefault(l => l.Name == System) ?? part.Target.Layers[0];
        var path = layer.Path is { Length: > 0 } full ? full[..^Path.GetExtension(full).Length] : "live/" + layer.Name;
        var id = Folder(part.Target);
        var name = LinuxShell.Quote(path);
        var job = new LayerJob(part, $"ntl_pack_root {id} {Compression(context.Options.Output.Compression)}\nntl_casper_place {id} \"$SOURCE\" {name} {name} --full")
        {
            Layers = [layer],
            IsWhole = true,
            Lines = [$"/{path}.squashfs"],
        };
        Kernel(context, job);
        arrangement.Jobs.Add(job);
    }

    /// <summary>Commandes au démarrage, sur le support.</summary>
    internal const string StartHook = "live/config-hooks/0900-ntlike";

    /// <summary>live-config exécute à chaque démarrage les programmes que le support range dans <c>live/config-hooks</c>.</summary>
    private protected override void Start(LinuxWork work, Arrangement arrangement, string commands)
    {
        arrangement.Files.Add(new LinuxFile { Path = StartHook, Content = commands, Mode = "0755" });
        work.Content.KernelParameters.Add("hooks=medium");
    }
}
