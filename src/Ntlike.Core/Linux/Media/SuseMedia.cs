using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Install;
using Ntlike.Core.Linux.Output;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;

namespace Ntlike.Core.Linux.Media;

/// <summary>openSUSE et SLES : profils AutoYaST ou Agama, étapes jointes au support, paquets ajoutés avec leurs dépendances.</summary>
public sealed class SuseMedia : LinuxMedia
{
    /// <summary>Script qui joint les étapes à une installation faite à la main avec Agama.</summary>
    private const string Manual = "manual.sh";

    public override IReadOnlyList<LinuxImageKind> Kinds { get; } = [LinuxImageKind.SuseInstaller];

    public override IEnumerable<PlanStep> Plan(LinuxPlanContext context, LinuxWork work)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(work);
        var content = work.Content;
        List<LinuxStep> steps = [.. work.Targets[0].Steps, .. work.Install];
        steps = [.. steps.OrderBy(s => s.Stage)];
        var isAgama = context.Image.Installer == LinuxInstaller.Agama;
        var pool = RpmMediaPool.Of(context, content, ["pattern() = base", .. AgamaWriter.Patterns(context.Options.Install.Variant).Select(p => "pattern() = " + p)]);
        yield return Open(context, [.. new[] { "xorriso", "python3", "mcopy", "cpio" }.Concat(pool is null ? [] : ["dnf", "createrepo_c"]).Concat(LinuxRootOutputs.Tools(context)).Distinct()]);

        if (IsoOutputs(context).Count == 0)
        {
            yield return Close(context);
            yield break;
        }

        if (LiveMedia.Initrd(context, work) is { } initrd)
        {
            yield return initrd;
        }

        var files = new List<LinuxFile>();
        if (steps.Count > 0 && isAgama)
        {
            files.Add(new LinuxFile { Path = $"{LinuxMedia.PayloadFolder}/{Manual}", Mode = "0755", Content = ManualScript });
            content.KernelParameters.Add($"inst.script=file://{AgamaWriter.Medium}/{LinuxMedia.PayloadFolder}/{Manual}");
        }
        else if (steps.Count > 0 && !context.Options.Install.Enabled)
        {
            context.Common.Warn(
                "NTL-LMED-007", "YaST ne fait les modifications que pendant une installation préparée.", "linux.install.enabled",
                "Activez linux.install ; avec « unattended : false », l'installeur montre ses choix et attend votre accord.");
        }

        var label = MediaLabel.Of(context.Image, context.Options);
        if (isAgama && label != (context.Image.Label ?? string.Empty))
        {
            // L'initrd d'Agama cherche le support par le nom qu'il avait.
            content.KernelParameters.Add("root=live:LABEL=" + MediaLabel.Escape(label));
        }

        var tasks = new List<(string Name, string Title, LinuxScript Script, IReadOnlyList<string> Lines)>();
        if (pool is not null)
        {
            tasks.Add(("pool", "Paquets du support", pool.Script(context), pool.Packages));
        }

        foreach (var step in AnacondaMedia.Rebuild(
            context, [.. LinuxBootMenus.Apply(context.Image, content, context.Options.Media), .. content.Files, .. files, .. LinuxInstallPayload.Files(context, steps)], content.Remove, tasks, string.Empty, string.Empty))
        {
            yield return step;
        }

        yield return Close(context);
    }

    public override IReadOnlyList<(string Label, string Path)> Outputs(LinuxPlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return IsoOutputs(context);
    }

    private static string ManualScript =>
        "#!/bin/bash\n# Joint les étapes de NTLike à une installation faite à la main.\nmkdir -p /run/ntlike\ncat >/run/ntlike/hook.sh <<'NTLIKE_HOOK'\n#!/bin/bash\n" + AgamaWriter.Hook
        + "NTLIKE_HOOK\njq -n --rawfile hook /run/ntlike/hook.sh '{scripts: {post: [{name: \"ntlike.sh\", content: $hook, chroot: false}]}}' | agama config load\n";
}
