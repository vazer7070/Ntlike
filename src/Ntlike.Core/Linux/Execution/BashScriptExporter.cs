using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Ntlike.Core.Deployment;
using Ntlike.Core.Execution;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Linux.Execution;

/// <summary>
/// Exporte un plan Linux en script bash autonome. Il contient les mêmes fichiers d'étapes que la session de NTLike et les exécute
/// avec les mêmes fonctions (<c>host.sh</c>) : même résultat, sans NTLike. Aucun secret n'y est écrit : il les demande à son lancement.
/// </summary>
public sealed partial class BashScriptExporter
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

        return new Writer(plan).Write(fileName);
    }

    /// <summary>
    /// Secrets que le script demande : nom de la question, qui est aussi celui du fichier attendu dans le dossier de <c>--secrets</c>, et
    /// contenu.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Secrets(BuildPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var found = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var names = Names(plan);
        foreach (var script in Actions(plan).OfType<LinuxScriptAction>().Select(a => a.Script))
        {
            foreach (var (name, content) in script.Secrets)
            {
                found[names[(script, name)]] = content;
            }
        }

        foreach (var (file, name) in SecretFiles(plan))
        {
            found[name] = file.Content;
        }

        return found;
    }

    /// <summary>
    /// Écrit ces secrets, <b>en clair</b>, dans le dossier à donner à <c>--secrets</c>. Hors de Windows, seul le propriétaire peut les lire ;
    /// sous Windows, un dossier créé ici est réservé aux administrateurs, un autre garde ses droits.
    /// </summary>
    /// <returns>Fichiers écrits.</returns>
    public static IReadOnlyList<string> WriteSecrets(BuildPlan plan, string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        var root = Path.GetFullPath(directory);
        var written = new List<string>();
        foreach (var (name, content) in Secrets(plan))
        {
            WorkspaceFolders.Create(root);
            var path = Path.Combine(root, name);
            var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows())
            {
                File.Delete(path);
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            using var file = new FileStream(path, options);
            file.Write(Encoding.UTF8.GetBytes(content));
            written.Add(path);
        }

        return written;
    }

    private static IEnumerable<PlanAction> Actions(BuildPlan plan) => plan.Steps.SelectMany(s => s.Actions.Concat(s.Finally));

    /// <summary>Nom de chaque secret : sa variable, suivie du nom de l'étape si plusieurs l'emploient, peut-être avec d'autres valeurs.</summary>
    private static Dictionary<(LinuxScript Script, string Name), string> Names(BuildPlan plan) => Actions(plan).OfType<LinuxScriptAction>()
        .SelectMany(a => a.Script.Secrets.Keys.Select(name => (a.Script, Name: name)))
        .Distinct()
        .GroupBy(s => s.Name, StringComparer.Ordinal)
        .SelectMany(g => g.Select(s => (Key: s, Name: g.Count() == 1 ? s.Name : s.Name + "_" + UnsafeVariable().Replace(s.Script.Name, "_"))))
        .ToDictionary(s => s.Key, s => s.Name);

    /// <summary>Fichiers au contenu secret, et leur nom dans le dossier de <c>--secrets</c>.</summary>
    private static Dictionary<WriteTextFileAction, string> SecretFiles(BuildPlan plan)
    {
        var names = new Dictionary<WriteTextFileAction, string>(ReferenceEqualityComparer.Instance);
        foreach (var file in Actions(plan).OfType<WriteTextFileAction>().Where(f => f.Sensitive))
        {
            names[file] = (names.Count + 1).ToString(CultureInfo.InvariantCulture) + "-" + UnsafeName().Replace(WinPath.GetFileName(file.Path), "_");
        }

        return names;
    }

    [GeneratedRegex(@"[^A-Za-z0-9._-]")]
    private static partial Regex UnsafeName();

    [GeneratedRegex("[^A-Za-z0-9_]")]
    private static partial Regex UnsafeVariable();

    /// <summary>Chemin absolu, au format de Windows ou écrit par NTLike sous Linux (<c>\home\x</c>), entre guillemets ou apostrophes.</summary>
    [GeneratedRegex("""(?<=['"])(?:[A-Za-z]:)?\\[^'"\r\n]*""")]
    private static partial Regex QuotedPath();

    private sealed class Writer(BuildPlan plan)
    {
        private readonly StringBuilder _steps = new();
        private readonly List<string> _checks = [];
        private readonly List<string> _asked = [];
        private readonly Dictionary<(LinuxScript Script, string Name), string> _names = Names(plan);
        private readonly Dictionary<WriteTextFileAction, string> _files = SecretFiles(plan);

        /// <summary>Chemins que le plan écrit lui-même : à ne pas chercher au lancement.</summary>
        private readonly HashSet<string> _produced = new(StringComparer.OrdinalIgnoreCase);

        public string Write(string fileName)
        {
            _steps.Append("ntl_files() {\n");
            AppendFile("$NTL_SHARE/common.sh", LinuxShell.Common());
            AppendFile("$NTL_SHARE/host.sh", LinuxShell.Host());
            _steps.Append("}\n\n");
            var list = new StringBuilder();
            var run = new StringBuilder();
            for (var i = 0; i < plan.Steps.Count; i++)
            {
                var step = plan.Steps[i];
                var number = (i + 1).ToString("D3", CultureInfo.InvariantCulture);
                Line(list, $"printf '%s\\n' {LinuxShell.Quote($"{number}  {step.Title}")}");
                Line(run, $"ntl_step {number} {LinuxShell.Quote(step.Title)} {(step.OnFailure == FailurePolicy.Continue ? "continuer" : "arreter")}");
                AppendStep(step, number);
            }

            // Tous les secrets sont demandés avant la première étape, une fois le reste contrôlé.
            var secrets = _asked.Distinct(StringComparer.Ordinal).Select(name => $"    ntl_ask {name} || exit 1\n")
                .Concat(_files.Select(f => $"    ntl_ask_file {f.Value} {LinuxShell.Quote(f.Key.Path)} || exit 1\n"));
            run.Insert(0, string.Concat(secrets));
            var checks = string.Concat(_checks.Distinct(StringComparer.Ordinal).Select(c => $"    {c}\n"));
            var root = plan.Layout.Root;
            return LinuxShell.Template("export.sh")
                .Replace("@@TITLE@@", plan.Title.ReplaceLineEndings(" "), StringComparison.Ordinal)
                .Replace("@@HEADER@@", ScriptText.GeneratedHeader(), StringComparison.Ordinal)
                .Replace("@@FILE@@", fileName, StringComparison.Ordinal)
                .Replace("@@WORKSPACE_HELP@@", root is [_, ':', ..] ? "NTLike, dans le dossier courant" : root.Replace('\\', '/'), StringComparison.Ordinal)
                .Replace("@@WORKSPACE@@", LinuxShell.Quote(root), StringComparison.Ordinal)
                .Replace("@@PRESET@@", LinuxShell.Quote(plan.PresetFile), StringComparison.Ordinal)
                .Replace("@@COUNT@@", plan.Steps.Count.ToString("D3", CultureInfo.InvariantCulture), StringComparison.Ordinal)
                .Replace("@@HOST@@", LinuxShell.Host(), StringComparison.Ordinal)
                .Replace("@@CHECK@@", checks.TrimEnd('\n'), StringComparison.Ordinal)
                .Replace("@@LIST@@", list.ToString().TrimEnd('\n'), StringComparison.Ordinal)
                .Replace("@@RUN@@", run.ToString().TrimEnd('\n'), StringComparison.Ordinal)
                .Replace("@@STEPS@@", _steps.ToString().TrimEnd('\n'), StringComparison.Ordinal);
        }

        private static void Line(StringBuilder text, string line) => text.Append("    ").Append(line).Append('\n');

        private void Line(string line) => Line(_steps, line);

        private void AppendStep(PlanStep step, string number)
        {
            _steps.Append(CultureInfo.InvariantCulture, $"step_{number}() {{\n");
            var start = _steps.Length;
            if (step.Finally.Count > 0)
            {
                // Le rangement a lieu même après un échec, dont le code est gardé.
                Line($"actions_{number}; local code=$?");
                AppendAll(step.Finally, " || true");
                Line("return \"$code\"");
                _steps.Append(CultureInfo.InvariantCulture, $"}}\n\nactions_{number}() {{\n");
                start = _steps.Length;
            }

            AppendAll(step.Actions, " || return 1");
            if (_steps.Length == start)
            {
                Line(":");
            }

            _steps.Append("}\n\n");
        }

        private void AppendAll(IEnumerable<PlanAction> actions, string orElse)
        {
            foreach (var action in actions)
            {
                Append(action, orElse);
            }
        }

        private void Append(PlanAction action, string orElse)
        {
            switch (action)
            {
                case OpenLinuxSessionAction open:
                    _checks.AddRange(open.Tools.Select(t => "ntl_need " + LinuxShell.Quote(t)));
                    break;

                case CloseLinuxSessionAction:
                    // Le script s'exécute déjà dans l'espace privé : tout disparaît à sa fin.
                    break;

                case LinuxScriptAction { Script: var script }:
                    Append(script, orElse);
                    break;

                case CreateDirectoryAction directory:
                    _produced.Add(directory.Path);
                    Line($"mkdir -p -- {LinuxShell.HostPath(directory.Path)}{orElse}");
                    break;

                case WriteTextFileAction file:
                    Append(file, orElse);
                    break;

                case CopyAction copy:
                    NeedPath(copy.Source);
                    _produced.Add(copy.Destination);
                    // Un dossier : son contenu, comme pendant une construction.
                    Line($"source={LinuxShell.HostPath(copy.Source)} target={LinuxShell.HostPath(copy.Destination)}");
                    Line($"if [ -d \"$source\" ]; then mkdir -p -- \"$target\" && cp -R -- \"$source/.\" \"$target\"; else mkdir -p -- \"$(dirname -- \"$target\")\" && cp -- \"$source\" \"$target\"; fi{orElse}");
                    break;

                case LinuxDownloadAction download:
                    _produced.Add(download.Path);
                    Line(download.Bash + orElse);
                    break;

                case DeletePathAction delete:
                    Line($"rm -rf -- {LinuxShell.HostPath(delete.Path)}{orElse}");
                    break;

                case MessageAction message:
                    Line($"printf '%s\\n' {LinuxShell.Quote((message.Level == MessageLevel.Warning ? "##ntlike warning " : string.Empty) + message.Message.ReplaceLineEndings(" "))}");
                    break;

                case PowerShellAction command when !command.Script.Contains("'cmd.exe'", StringComparison.Ordinal):
                    Append(command, orElse);
                    break;

                case PowerShellAction:
                    throw new NotSupportedException($"« {ActionText.Title(action)} » : une commande CMD ne s'exporte pas pour Linux.");

                case HostedAction { Command: { } command } hosted:
                    _checks.Add("ntl_need_ntlike");
                    var words = CommandLine.Split(hosted.CommandOptions is { } options ? command + " " + options : command);
                    Line($"ntl_ntlike {string.Join(' ', words.Select(LinuxShell.Quote))}{orElse}");
                    break;

                default:
                    throw new NotSupportedException($"« {ActionText.Title(action)} » n'a pas d'équivalent en bash.");
            }
        }

        private void Append(LinuxScript script, string orElse)
        {
            foreach (var input in script.Inputs)
            {
                NeedPath(input.HostPath);
                Line($"ntl_input {input.Name} {LinuxShell.Quote(input.HostPath)}{orElse}");
            }

            foreach (var (name, path) in script.HostPaths)
            {
                if (LinuxScript.IsOutput(name))
                {
                    _produced.Add(path);
                }
                else
                {
                    NeedPath(path);
                }
            }

            AppendFile($"$NTL_SHARE/{script.Name}.sh", script.Text());
            _asked.AddRange(script.Secrets.Keys.Select(name => _names[(script, name)]));
            var secrets = script.Secrets.Count == 0 ? string.Empty : $" < <(ntl_send {string.Join(' ', script.Secrets.Keys.Select(name => $"{name}:{_names[(script, name)]}"))})";
            Line($"ntl_run {(script.Place == LinuxPlace.Host ? "host" : "root")} {script.Name}{secrets}{orElse}");
            foreach (var name in script.HostPaths.Keys.Where(LinuxScript.IsOutput))
            {
                Line($"ntl_give {LinuxShell.HostPath(script.HostPaths[name])}");
            }
        }

        private void Append(WriteTextFileAction file, string orElse)
        {
            _produced.Add(file.Path);
            var target = LinuxShell.HostPath(file.Path);
            if (_files.TryGetValue(file, out var name))
            {
                Line($"ntl_write_secret {name} {target}{orElse}");
                return;
            }

            Line($"mkdir -p -- \"$(dirname -- {target})\"{orElse}");
            var text = "printf '%s' " + LinuxShell.Quote(file.Content);
            Line(file.Encoding switch
            {
                TextFileEncoding.Utf8Bom => $"{{ printf '\\xEF\\xBB\\xBF'; {text}; }} >{target}{orElse}",
                TextFileEncoding.Utf16LeBom => $"{{ printf '\\xFF\\xFE'; {text} | iconv -f UTF-8 -t UTF-16LE; }} >{target}{orElse}",
                _ => $"{text} >{target}{orElse}",
            });

            // Texte d'une commande libre, jetons déjà remplacés par les dossiers de l'ordinateur d'origine.
            if (WinPath.IsUnder(file.Path, plan.Layout.TempDirectory))
            {
                var inside = new Regex(Regex.Escape(plan.Layout.Root) + """(?:\\[^'"\s;,|<>()]*)?""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                Translate(target, inside.Matches(file.Content), orElse);
            }

            Line($"ntl_give {target}");
        }

        /// <summary>Commande libre : PowerShell 7 remplace Windows PowerShell.</summary>
        private void Append(PowerShellAction command, string orElse)
        {
            _checks.Add("ntl_need pwsh");
            var script = command.Script.ReplaceLineEndings("\n").Replace("'powershell.exe'", "'pwsh'", StringComparison.Ordinal);
            AppendFile("$NTL_SESSION/command.ps1", "$ErrorActionPreference = 'Stop'\n" + script);
            Translate("\"$NTL_SESSION/command.ps1\"", QuotedPath().Matches(script), orElse);
            var limit = command.TimeoutSeconds is > 0 and var seconds ? $"timeout {seconds.ToString(CultureInfo.InvariantCulture)} " : string.Empty;
            var failed = command.AllowFailure ? $" || printf '##ntlike warning %s\\n' {LinuxShell.Quote("Échec ignoré : " + ActionText.Title(command))}" : orElse;
            Line($"{limit}pwsh -NoProfile -NonInteractive -File \"$NTL_SESSION/command.ps1\"{failed}");
        }

        private void Translate(string file, MatchCollection paths, string orElse)
        {
            // Les plus longs d'abord : l'un peut être le début d'un autre.
            var found = paths.Select(m => m.Value).Distinct(StringComparer.Ordinal).OrderByDescending(p => p.Length).ToList();
            if (found.Count > 0)
            {
                Line($"ntl_translate {file} {string.Join(' ', found.Select(LinuxShell.Quote))}{orElse}");
            }
        }

        private void NeedPath(string path)
        {
            if (!WinPath.IsUnder(path, plan.Layout.Root) && !_produced.Any(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase) || WinPath.IsUnder(path, p)))
            {
                _checks.Add("ntl_need_path " + LinuxShell.Quote(path));
            }
        }

        /// <summary>Écrit un fichier par un document en ligne, dont la marque de fin n'apparaît pas dans le texte.</summary>
        private void AppendFile(string path, string content)
        {
            var end = "NTL_END";
            while (content.Contains(end, StringComparison.Ordinal))
            {
                end += "_";
            }

            Line($"cat >\"{path}\" <<'{end}' || return 1");
            _steps.Append(content).Append(content.EndsWith('\n') ? string.Empty : "\n").Append(end).Append('\n');
        }
    }
}
