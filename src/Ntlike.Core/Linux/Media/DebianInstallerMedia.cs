using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Install;
using Ntlike.Core.Linux.Packages;
using Ntlike.Core.Linux.Output;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;

namespace Ntlike.Core.Linux.Media;

/// <summary>
/// Installeur Debian (Debian, Ubuntu Server « legacy ») : l'ISO refaite porte les étapes, que l'installeur lance lui-même à la fin de toute
/// installation, même manuelle ; les réponses, chacune dans un petit initrd ; les paquets ajoutés, avec leurs dépendances.
/// </summary>
public sealed class DebianInstallerMedia : InstallerMedia
{
    public override IReadOnlyList<LinuxImageKind> Kinds { get; } = [LinuxImageKind.DebianInstaller];

    public override IEnumerable<PlanStep> Plan(LinuxPlanContext context, LinuxWork work)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(work);
        var content = work.Content;
        List<LinuxStep> steps = [.. work.Targets[0].Steps, .. work.Install];
        steps = [.. steps.OrderBy(s => s.Stage)];
        var pool = Pool(context, content);
        yield return Open(context, ["xorriso", "cpio", "python3", .. pool.Count > 0 ? ["curl"] : Array.Empty<string>(), .. LinuxRootOutputs.Tools(context)]);

        if (IsoOutputs(context).Count == 0)
        {
            yield return Close(context);
            yield break;
        }

        foreach (var step in PlaceContent(context, [.. LinuxBootMenus.Apply(context.Image, content, context.Options.Media), .. content.Files, .. LinuxInstallPayload.Files(context, steps)], content.Remove))
        {
            yield return step;
        }

        var body = new List<string>();
        var lines = new List<string>();
        if (steps.Count > 0)
        {
            var initrds = LinuxBootMenus.Read(context.Image).Where(e => e.StartsImage).SelectMany(e => e.Initrds).Distinct(StringComparer.Ordinal).ToList();
            body.Add($"ntl_installer_hook \"$SOURCE\" {LinuxShell.Quote(LinuxShell.Template("install/hook.sh"))} {string.Join(' ', initrds.Select(LinuxShell.Quote))}");
            lines.AddRange(initrds);
            if (initrds.Count == 0)
            {
                context.Common.AddIssue(Validation.IssueSeverity.Error, "NTL-LINS-001", "Menu de démarrage illisible : l'installeur ne peut pas être modifié.");
            }
        }

        if (content.Files.Any(f => f.Path.StartsWith(PayloadFolder + "/", StringComparison.Ordinal) && f.Path.EndsWith(".cfg", StringComparison.Ordinal)))
        {
            body.Add("ntl_initrd_answers");
        }

        if (body.Count > 0)
        {
            yield return Host(context, null, "initrd", "Installeur", PlanPhase.Media, context.HostScript("initrd", string.Join('\n', body), Source(context)), lines);
        }

        if (pool.Count > 0)
        {
            yield return Host(
                context, null, "pool", "Paquets du support", PlanPhase.Media,
                context.HostScript(
                    "pool", $"ntl_installer_pool \"$SOURCE\" {LinuxShell.Quote(context.Image.Architecture ?? "amd64")} {string.Join(' ', pool.Select(LinuxShell.Quote))}", Source(context)),
                [.. Pairs(pool).Where(p => p.Kind != "source").Select(p => p.Kind == "remove" ? "Retirer " + p.Value : p.Value)]);
        }

        foreach (var step in BuildIso(context))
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

    private static Dictionary<string, string> Source(LinuxPlanContext context) => new() { ["SOURCE"] = context.Common.Request.SourcePath };

    private static IEnumerable<(string Kind, string Value)> Pairs(List<string> arguments) => arguments.Chunk(2).Select(p => (p[0], p[1]));

    /// <summary>Changements du dépôt du support, en couples « source », « package », « remove » ; vide s'il reste tel quel.</summary>
    private static List<string> Pool(LinuxPlanContext context, LinuxMediaContent content)
    {
        var arguments = new List<string>();
        var packages = context.Options.Media.EmbedPackages ? content.Packages.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).Distinct(StringComparer.Ordinal).ToList() : [];
        if (packages.Count > 0)
        {
            LinuxArguments.Add(arguments, "source", LinuxInstallSources.Of(context.Image, context.Options));
            LinuxArguments.Add(arguments, "package", packages);
        }

        LinuxArguments.Add(arguments, "remove", context.Options.Install.RemoveFromMedia.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()));

        // Un paquet retiré du support par son chemin doit aussi quitter les index.
        if (arguments.Count == 0 && content.Remove.Any(r => r.TrimStart('/', '!').StartsWith("pool", StringComparison.Ordinal)))
        {
            arguments.AddRange(["remove", string.Empty]);
        }

        return arguments;
    }
}
