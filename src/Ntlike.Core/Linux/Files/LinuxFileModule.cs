using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Linux.Files;

/// <summary>Fichiers écrits, copiés et retirés.</summary>
public sealed class LinuxFileModule : LinuxModule
{
    public override string Section => "files";

    public override IEnumerable<string> Describe(LinuxOptions options) =>
    [
        .. LinuxModules.Count(options.Files.Remove.Count, "chemin retiré", "chemins retirés"),
        .. LinuxModules.Count(options.Files.Write.Count + options.Files.Copy.Count, "élément ajouté", "éléments ajoutés"),
    ];

    public override void Check(LinuxCheckContext context)
    {
        var options = context.Options.Files;
        for (var i = 0; i < options.Write.Count; i++)
        {
            CheckPath(context, options.Write[i].Path, PresetPath.Index("linux.files.write", i) + ".path");
        }

        for (var i = 0; i < options.Copy.Count; i++)
        {
            CheckPath(context, options.Copy[i].Path, PresetPath.Index("linux.files.copy", i) + ".path");
        }

        for (var i = 0; i < options.Remove.Count; i++)
        {
            CheckPath(context, options.Remove[i], PresetPath.Index("linux.files.remove", i));
        }
    }

    public override IEnumerable<LinuxStep> Plan(LinuxPlanContext context)
    {
        var options = context.Options.Files;
        if (options.Write.Count + options.Copy.Count + options.Remove.Count == 0)
        {
            yield break;
        }

        var body = new List<string>();
        var inputs = new List<LinuxInput>();
        foreach (var path in options.Remove)
        {
            body.Add($"rm -rf --one-file-system -- \"$NTL_TARGET\"{LinuxShell.Quote(path)}");
        }

        foreach (var file in options.Write)
        {
            body.Add($"ntl_write {LinuxShell.Quote(file.Path)} {LinuxShell.Quote(file.Mode)} {LinuxShell.Quote(file.Content)}");
        }

        foreach (var (copy, index) in options.Copy.Select((c, i) => (c, i)))
        {
            var name = $"copie-{index + 1}";
            inputs.Add(new LinuxInput(name, context.HostPath(copy.Source)));
            body.Add($"ntl_copy {LinuxShell.Quote(name)} {LinuxShell.Quote(copy.Path)}");
        }

        yield return new LinuxStep
        {
            Name = "files",
            Title = "Fichiers",
            Phase = PlanPhase.Files,
            Stage = LinuxStage.Files,
            Lines = [.. options.Remove.Select(p => "Retirer " + p), .. options.Write.Select(f => "Écrire " + f.Path), .. options.Copy.Select(c => $"Copier {c.Source} vers {c.Path}")],
            Body = string.Join('\n', body),
            Inputs = inputs,
        };
    }

    private static void CheckPath(LinuxCheckContext context, string? value, string path)
    {
        if (LinuxPath.Problem(value) is { } problem)
        {
            context.Error("NTL-LFIC-101", path, $"Chemin « {value} » : {problem}.");
        }
    }
}
