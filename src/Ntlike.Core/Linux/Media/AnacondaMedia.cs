using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Install;
using Ntlike.Core.Linux.Output;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;

namespace Ntlike.Core.Linux.Media;

/// <summary>
/// Installeur Anaconda (Fedora, RHEL et dérivées) : l'ISO refaite porte les étapes, que l'installeur lance lui-même à la fin de toute
/// installation, même manuelle, par son <c>images/product.img</c> ; les kickstarts ; les paquets ajoutés, avec leurs dépendances.
/// </summary>
public sealed class AnacondaMedia : LinuxMedia
{
    /// <summary>Section de kickstart qui lance les étapes jointes au support.</summary>
    private static string Section => "%post --nochroot --interpreter=/bin/bash --log=/mnt/sysimage/var/log/ntlike-install.log\nexport NTL_ROOT=/mnt/sysimage\n"
        + LinuxShell.Template("install/media.sh").TrimEnd('\n') + "\n%end\n";

    public override IReadOnlyList<LinuxImageKind> Kinds { get; } = [LinuxImageKind.Anaconda];

    public override IEnumerable<PlanStep> Plan(LinuxPlanContext context, LinuxWork work)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(work);
        var content = work.Content;
        List<LinuxStep> steps = [.. work.Targets[0].Steps, .. work.Install];
        steps = [.. steps.OrderBy(s => s.Stage)];
        var pool = RpmMediaPool.Of(context, content, KickstartWriter.Selections(context.Options.Install.Variant));
        yield return Open(context, [.. new[] { "xorriso", "python3", "mcopy", "cpio", "implantisomd5" }.Concat(pool is null ? [] : ["dnf", "createrepo_c"]).Concat(LinuxRootOutputs.Tools(context)).Distinct()]);

        if (IsoOutputs(context).Count == 0)
        {
            yield return Close(context);
            yield break;
        }

        if (LiveMedia.Initrd(context, work) is { } initrd)
        {
            yield return initrd;
        }

        var tasks = new List<(string Name, string Title, LinuxScript Script, IReadOnlyList<string> Lines)>();
        if (pool is not null)
        {
            tasks.Add(("pool", "Paquets du support", pool.Script(context), pool.Packages));
        }

        var body = steps.Count > 0 ? "ntl_anaconda_hook \"$SOURCE\" " + LinuxShell.Quote(Section) + "\n" : string.Empty;
        foreach (var step in Rebuild(context, [.. LinuxBootMenus.Apply(context.Image, content, context.Options.Media), .. content.Files, .. LinuxInstallPayload.Files(context, steps)], content.Remove, tasks, body, "ntl_treeinfo \"$SOURCE\""))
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

    /// <summary>
    /// Refait l'ISO d'une distribution rpm ou d'Arch : contenu, menus de la partition EFI, nom du volume, somme inscrite dans l'image.
    /// </summary>
    /// <param name="context">Contexte du plan.</param>
    /// <param name="files">Fichiers du support.</param>
    /// <param name="remove">Chemins et motifs retirés.</param>
    /// <param name="tasks">Étapes placées après la copie des fichiers.</param>
    /// <param name="before">Instructions exécutées avant les menus.</param>
    /// <param name="after">Instructions exécutées une fois tous les fichiers en place.</param>
    internal static IEnumerable<PlanStep> Rebuild(
        LinuxPlanContext context, IEnumerable<LinuxFile> files, IEnumerable<string> remove,
        IReadOnlyList<(string Name, string Title, LinuxScript Script, IReadOnlyList<string> Lines)> tasks, string before, string after)
    {
        if (IsoOutputs(context).Count == 0)
        {
            yield break;
        }

        var (old, label) = (context.Image.Label ?? string.Empty, MediaLabel.Of(context.Image, context.Options));
        foreach (var step in PlaceContent(context, files, remove, "mkdir -p -- \"$NTL_SESSION/media\""))
        {
            yield return step;
        }

        foreach (var (name, title, script, lines) in tasks)
        {
            yield return Host(context, null, name, title, PlanPhase.Media, script, lines);
        }

        var source = new Dictionary<string, string> { ["SOURCE"] = context.Common.Request.SourcePath };
        var names = $"{LinuxShell.Quote(old)} {LinuxShell.Quote(label)}";
        yield return Host(
            context, null, "boot", "Démarrage du support", PlanPhase.Media,
            context.HostScript("boot", $"{(before.Length == 0 || before.EndsWith('\n') ? before : before + "\n")}ntl_media_list \"$SOURCE\"\nntl_media_label \"$SOURCE\" {names}\nntl_efi_menus \"$SOURCE\" {names}\n{after}", source),
            label == old ? [] : ["Nom du volume : " + label]);
        foreach (var step in BuildIso(context, label.Length > 0 ? label : null, "ntl_media_sum \"$SOURCE\""))
        {
            yield return step;
        }
    }
}
