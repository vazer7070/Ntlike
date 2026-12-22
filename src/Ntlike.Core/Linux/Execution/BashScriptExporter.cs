using System.Globalization;
using System.Text;
using Ntlike.Core.Deployment;
using Ntlike.Core.Execution;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Linux.Execution;

/// <summary>
/// Exporte un plan Linux en script bash autonome. Il contient les mêmes fichiers d'étapes que la session de NTLike et les exécute
/// avec les mêmes fonctions (<c>host.sh</c>) : même résultat, sans NTLike.
/// </summary>
public sealed class BashScriptExporter
{
    public const string FileExtension = ".sh";

    /// <exception cref="ArgumentException">Le plan n'est pas un plan Linux.</exception>
    /// <exception cref="NotSupportedException">Une action n'a pas d'équivalent en bash.</exception>
    public string Export(BuildPlan plan, string fileName = "construction.sh")
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.System != PresetSystem.Linux)
        {
            throw new ArgumentException("Plan Windows : export en PowerShell.", nameof(plan));
        }

        var steps = new StringBuilder("ntl_files() {\n");
        AppendFile(steps, "common.sh", LinuxShell.Common());
        AppendFile(steps, "host.sh", LinuxShell.Host());
        steps.Append("}\n\n");
        var list = new StringBuilder();
        var run = new StringBuilder();
        var asked = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < plan.Steps.Count; i++)
        {
            var step = plan.Steps[i];
            var number = (i + 1).ToString("D3", CultureInfo.InvariantCulture);
            list.Append(CultureInfo.InvariantCulture, $"    printf '%s\\n' {LinuxShell.Quote($"{number}  {step.Title}")}\n");
            run.Append(CultureInfo.InvariantCulture, $"    ntl_step {number} {LinuxShell.Quote(step.Title)} {(step.OnFailure == FailurePolicy.Continue ? "continuer" : "arreter")}\n");
            steps.Append(CultureInfo.InvariantCulture, $"step_{number}() {{\n");
            var lines = steps.Length;
            foreach (var action in step.Actions.Concat(step.Finally))
            {
                AppendAction(steps, action, asked);
            }

            steps.Append(steps.Length == lines ? "    :\n}\n\n" : "}\n\n");
        }

        // Tous les secrets sont demandés avant la première étape.
        run.Insert(0, string.Concat(asked.Select(name => $"    ntl_ask {name} || exit 1\n")));
        return LinuxShell.Template("export.sh")
            .Replace("@@TITLE@@", plan.Title.ReplaceLineEndings(" "), StringComparison.Ordinal)
            .Replace("@@HEADER@@", ScriptText.GeneratedHeader(), StringComparison.Ordinal)
            .Replace("@@FILE@@", fileName, StringComparison.Ordinal)
            .Replace("@@LIST@@", list.ToString().TrimEnd('\n'), StringComparison.Ordinal)
            .Replace("@@RUN@@", run.ToString().TrimEnd('\n'), StringComparison.Ordinal)
            .Replace("@@HOST@@", LinuxShell.Host(), StringComparison.Ordinal)
            .Replace("@@STEPS@@", steps.ToString().TrimEnd('\n'), StringComparison.Ordinal);
    }

    private static void AppendAction(StringBuilder text, PlanAction action, HashSet<string> asked)
    {
        switch (action)
        {
            case OpenLinuxSessionAction open:
                foreach (var tool in open.Tools)
                {
                    text.Append(CultureInfo.InvariantCulture, $"    command -v {tool} >/dev/null || {{ echo 'Programme absent : {tool}' >&2; return 1; }}\n");
                }

                break;

            case CloseLinuxSessionAction:
                // Le script s'exécute déjà dans l'espace privé : tout disparaît à sa fin.
                break;

            case LinuxScriptAction { Script: var script }:
                foreach (var input in script.Inputs)
                {
                    text.Append(CultureInfo.InvariantCulture, $"    ntl_input {input.Name} {LinuxShell.Quote(input.HostPath)} || return 1\n");
                }

                AppendFile(text, $"{script.Name}.sh", script.Text());
                var secrets = script.Secrets.Count == 0 ? "</dev/null" : $"< <(ntl_send {string.Join(' ', script.Secrets.Keys)})";
                asked.UnionWith(script.Secrets.Keys);
                text.Append(CultureInfo.InvariantCulture, $"    ntl_run {(script.Place == LinuxPlace.Host ? "host" : "root")} {script.Name} {secrets} || return 1\n");
                break;

            case CreateDirectoryAction directory:
                text.Append(CultureInfo.InvariantCulture, $"    mkdir -p -- {LinuxShell.HostPath(directory.Path)} || return 1\n");
                break;

            case WriteTextFileAction { Sensitive: false } file:
                text.Append(CultureInfo.InvariantCulture, $"    mkdir -p -- \"$(dirname -- {LinuxShell.HostPath(file.Path)})\" || return 1\n");
                text.Append(CultureInfo.InvariantCulture, $"    printf '%s' {LinuxShell.Quote(file.Content)} >{LinuxShell.HostPath(file.Path)} || return 1\n");
                break;

            case CopyAction copy:
                text.Append(CultureInfo.InvariantCulture, $"    mkdir -p -- \"$(dirname -- {LinuxShell.HostPath(copy.Destination)})\" && cp -R -- {LinuxShell.HostPath(copy.Source)} {LinuxShell.HostPath(copy.Destination)} || return 1\n");
                break;

            case LinuxDownloadAction download:
                text.Append(CultureInfo.InvariantCulture, $"    {download.Bash} || return 1\n");
                break;

            case HostedAction { Command: { } command }:
                // Prototype : le fichier du preset et --workspace restent à ajouter, comme dans Invoke-NtlHosted.
                text.Append(CultureInfo.InvariantCulture, $"    ntlike {command} --yes || return 1\n");
                break;

            default:
                throw new NotSupportedException($"« {ActionText.Title(action)} » n'a pas d'équivalent en bash.");
        }
    }

    /// <summary>Écrit un fichier de la session par un document en ligne, dont la marque de fin n'apparaît pas dans le texte.</summary>
    private static void AppendFile(StringBuilder text, string path, string content)
    {
        var end = "NTL_FIN";
        while (content.Contains(end, StringComparison.Ordinal))
        {
            end += "_";
        }

        text.Append(CultureInfo.InvariantCulture, $"    cat >\"$NTL_SHARE/{path}\" <<'{end}' || return 1\n{content}{(content.EndsWith('\n') ? string.Empty : "\n")}{end}\n");
    }
}
