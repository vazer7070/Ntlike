using System.Globalization;
using Ntlike.Core.Linux.FirstBoot;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Linux.Planning;

/// <summary>
/// Étapes réunies en un dossier autonome, exécuté sans NTLike par <c>run.sh</c> : fin d'une installation, premier démarrage, snapin FOG.
/// Il contient <c>common.sh</c>, une étape par fichier, <c>files/ÉTAPE/</c> (fichiers de l'ordinateur, vus par l'étape sous <c>$NTL_DIR/inputs</c>)
/// et <c>secrets/</c> (0600, effacés après usage).
/// </summary>
/// <remarks>
/// <c>NTL_MOMENT=install|firstboot|snapin bash run.sh [DOSSIER_DES_JOURNAUX]</c> : code 0 si tout a réussi, 1 sinon ; <c>ntlike.log</c>,
/// un journal par étape et <c>results.json</c> dans <c>/var/log/ntlike</c>.
/// </remarks>
public static class LinuxPayload
{
    /// <summary>Fichiers du dossier, avec des chemins relatifs à lui. Les étapes s'exécutent toutes, sans condition.</summary>
    public static IReadOnlyList<LinuxFile> Files(IEnumerable<LinuxScript> scripts)
    {
        ArgumentNullException.ThrowIfNull(scripts);
        return Files(scripts.Select(s => (s, Step(s.Name, s.Name, []))), new LinuxFirstBootOptions());
    }

    /// <summary>Fichiers du dossier, avec les conditions, délais, essais et redémarrages des étapes.</summary>
    /// <param name="context">Contexte du plan.</param>
    /// <param name="steps">Étapes, dans l'ordre.</param>
    /// <param name="options">Délais et redémarrages ; null = ceux du premier démarrage du preset.</param>
    public static IReadOnlyList<LinuxFile> Files(LinuxPlanContext context, IEnumerable<LinuxStep> steps, LinuxFirstBootOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(steps);
        return Files(
            steps.Select(step =>
            {
                var script = context.Script(step);
                return (script, Step(script.Name, step.Title, Options(step)));
            }),
            options ?? context.Options.FirstBoot);
    }

    private static List<LinuxFile> Files(IEnumerable<(LinuxScript Script, string Line)> steps, LinuxFirstBootOptions options)
    {
        var list = steps.ToList();
        var run = LinuxShell.Template("payload.sh")
            .Replace("@@RESTARTS@@", options.MaximumRestarts.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("@@RESTART@@", options.RestartWhenDone ? "1" : "0", StringComparison.Ordinal)
            .Replace("@@NETWORK@@", options.NetworkTimeoutSeconds.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("@@STEPS@@", string.Join('\n', list.Select(s => s.Line)), StringComparison.Ordinal);
        var files = new List<LinuxFile>
        {
            new() { Path = "run.sh", Content = run, Mode = "0755" },
            new() { Path = "common.sh", Content = LinuxShell.Common() },
        };
        foreach (var (script, _) in list)
        {
            files.Add(new LinuxFile { Path = script.Name + ".sh", Content = script.Text() });
            files.AddRange(script.Inputs.Select(i => new LinuxFile { Path = $"files/{script.Name}/{i.Name}", Source = i.HostPath }));
            if (script.Secrets.Count > 0)
            {
                files.Add(new LinuxFile { Path = "secrets/" + script.Name, Content = LinuxSecretFile.Write(script.Secrets), Mode = "0600", Sensitive = true });
            }
        }

        return files;
    }

    private static string Step(string name, string title, IEnumerable<string> options) =>
        "    step " + string.Join(' ', new[] { LinuxShell.Quote(name), LinuxShell.Quote(title.ReplaceLineEndings(" ")) }.Concat(options));

    private static IEnumerable<string> Options(LinuxStep step)
    {
        if (step.SkipWhenInstalled)
        {
            yield return "installed";
        }

        // Un logiciel ou un script de l'utilisateur en échec arrête ceux qui le suivent ; une modification de NTLike, jamais.
        if (step is { ContinueOnError: false, Stage: LinuxStage.Software or LinuxStage.Scripts })
        {
            yield return "stop";
        }

        if (step.NeedsNetwork)
        {
            yield return "network";
        }

        if (step.Restart != RestartBehavior.AtEnd)
        {
            yield return step.Restart == RestartBehavior.Always ? "restart=always" : "restart=requested";
        }

        if (step.TimeoutMinutes > 0)
        {
            yield return "timeout=" + step.TimeoutMinutes.ToString(CultureInfo.InvariantCulture);
        }

        if (step.Attempts > 1)
        {
            yield return "attempts=" + step.Attempts.ToString(CultureInfo.InvariantCulture);
        }

        foreach (var condition in LinuxConditions.Arguments(step.Conditions))
        {
            yield return LinuxShell.Quote(condition);
        }
    }
}
