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

        foreach (var file in Files(plan))
        {
            foreach (var (_, name, content) in file.Questions)
            {
                found[name] = content;
            }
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

    /// <summary>Nom de chaque secret : sa variable, suivie du nom de l'étape si plusieurs l'emploient avec des valeurs différentes.</summary>
    private static Dictionary<(LinuxScript Script, string Name), string> Names(BuildPlan plan) => Actions(plan).OfType<LinuxScriptAction>()
        .SelectMany(a => a.Script.Secrets.Keys.Select(name => (a.Script, Name: name)))
        .Distinct()
        .GroupBy(s => s.Name, StringComparer.Ordinal)
        .SelectMany(g =>
        {
            var isShared = g.Select(s => s.Script.Secrets[s.Name]).Distinct(StringComparer.Ordinal).Count() == 1;
            return g.Select(s => (Key: s, Name: isShared ? s.Name : s.Name + "_" + UnsafeVariable().Replace(s.Script.Name, "_")));
        })
        .ToDictionary(s => s.Key, s => s.Name);

    /// <summary>
    /// Fichiers au contenu secret : une question par secret pour ceux d'une étape jointe à un support (<see cref="LinuxSecretFile"/>), une
    /// seule, sans variable, pour le contenu des autres.
    /// </summary>
    private static List<(WriteTextFileAction File, List<(string? Variable, string Question, string Content)> Questions)> Files(BuildPlan plan)
    {
        var taken = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var ((script, variable), name) in Names(plan))
        {
            taken[name] = script.Secrets[variable];
        }

        var files = new List<(WriteTextFileAction, List<(string?, string, string)>)>();
        foreach (var file in Actions(plan).OfType<WriteTextFileAction>().Where(f => f.Sensitive).Distinct<WriteTextFileAction>(ReferenceEqualityComparer.Instance))
        {
            var name = WinPath.GetFileName(file.Path);
            files.Add((file, LinuxSecretFile.Read(file.Content) is { } secrets
                ? secrets.Select((string?, string, string) (s) => (s.Key, Take(LinuxSecretFile.Question(s.Key, name), s.Value), s.Value)).ToList()
                : [(null, (files.Count + 1).ToString(CultureInfo.InvariantCulture) + "-" + UnsafeName().Replace(name, "_"), file.Content)]));
        }

        return files;

        string Take(string name, string value)
        {
            var found = name;
            for (var n = 2; taken.TryGetValue(found, out var known) && known != value; n++)
            {
                found = string.Create(CultureInfo.InvariantCulture, $"{name}_{n}");
            }

            taken[found] = value;
            return found;
        }
    }

    [GeneratedRegex(@"[^A-Za-z0-9._-]")]
    private static partial Regex UnsafeName();

    /// <summary>Marque du modèle <c>export.sh</c>.</summary>
    [GeneratedRegex("@@([A-Z_]+)@@")]
    private static partial Regex Mark();

    [GeneratedRegex("[^A-Za-z0-9_]")]
    private static partial Regex UnsafeVariable();

    /// <summary>Chemin absolu, au format de Windows ou écrit par NTLike sous Linux (<c>\home\x</c>), entre guillemets ou apostrophes.</summary>
    [GeneratedRegex("""(?<=['"])(?:[A-Za-z]:)?\\[^'"\r\n]*""")]
    private static partial Regex QuotedPath();

    private sealed class Writer(BuildPlan plan)
    {
        private readonly StringBuilder _steps = new();
        private readonly List<string> _checks = [];

        /// <summary>Secrets demandés ; vrai : sur plusieurs lignes, donc dans un fichier.</summary>
        private readonly Dictionary<string, bool> _asked = new(StringComparer.Ordinal);
        private readonly Dictionary<(LinuxScript Script, string Name), string> _names = Names(plan);
        private readonly Dictionary<WriteTextFileAction, List<(string? Variable, string Question, string Content)>> _files =
            Files(plan).ToDictionary<(WriteTextFileAction File, List<(string?, string, string)> Questions), WriteTextFileAction, List<(string?, string, string)>>(f => f.File, f => f.Questions, ReferenceEqualityComparer.Instance);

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
            var titles = SecretMasker.Default.WithLocalPaths(plan);
            for (var i = 0; i < plan.Steps.Count; i++)
            {
                var step = plan.Steps[i];
                var number = (i + 1).ToString("D3", CultureInfo.InvariantCulture);
                var title = titles.Apply(step.Title);
                Line(list, $"printf '%s\\n' {LinuxShell.Quote($"{number}  {title}")}");
                Line(run, $"ntl_step {number} {LinuxShell.Quote(title)} {(step.OnFailure == FailurePolicy.Continue ? "continuer" : "arreter")}");
                AppendStep(step, number);
            }

            // Tous les secrets sont demandés avant la première étape, une fois le reste contrôlé.
            foreach (var (_, question, content) in _files.Values.SelectMany(q => q).Where(q => q.Variable is not null))
            {
                Ask(question, content);
            }

            var secrets = _asked.Select(a => $"    ntl_ask {a.Key}{(a.Value ? " fichier" : string.Empty)} || exit 1\n")
                .Concat(_files.SelectMany(f => f.Value.Where(q => q.Variable is null).Select(q => $"    ntl_ask_file {q.Question} {LinuxShell.Quote(f.Key.Path)} || exit 1\n")));
            run.Insert(0, string.Concat(secrets));
            var checks = string.Concat(_checks.Distinct(StringComparer.Ordinal).Select(c => $"    {c}\n"));
            var root = plan.Layout.Root;
            var values = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["TITLE"] = plan.Title.ReplaceLineEndings(" "),
                ["HEADER"] = ScriptText.GeneratedHeader(),
                ["FILE"] = fileName.ReplaceLineEndings(" "),
                ["WORKSPACE_HELP"] = root is [_, ':', ..] ? "NTLike, dans le dossier courant" : root.Replace('\\', '/').ReplaceLineEndings(" "),
                ["WORKSPACE"] = LinuxShell.Quote(root),
                ["PRESET"] = LinuxShell.Quote(plan.PresetFile),
                ["COUNT"] = plan.Steps.Count.ToString("D3", CultureInfo.InvariantCulture),
                ["HOST"] = LinuxShell.Host(),
                ["SECRETS_HEADER"] = LinuxSecretFile.Header,
                ["CHECK"] = checks.TrimEnd('\n'),
                ["LIST"] = list.ToString().TrimEnd('\n'),
                ["RUN"] = run.ToString().TrimEnd('\n'),
                ["STEPS"] = _steps.ToString().TrimEnd('\n'),
            };

            // En une passe : une marque écrite dans un titre reste du texte.
            return Mark().Replace(LinuxShell.Template("export.sh"), m => values[m.Groups[1].Value]);
        }

        private void Ask(string question, string content) => _asked[question] = content.TrimEnd('\n').Contains('\n', StringComparison.Ordinal);

        private static void Line(StringBuilder text, string line) => text.Append("    ").Append(line).Append('\n');

        private void Line(string line) => Line(_steps, line);

        private void AppendStep(PlanStep step, string number)
        {
            _steps.Append(CultureInfo.InvariantCulture, $"step_{number}() {{\n");
            if (step.Finally.Count > 0)
            {
                // Le rangement a lieu même après un échec, dont le code est gardé ; son propre échec compte aussi.
                Line("local code");
                Line("set +e");
                Line($"(set -e; actions_{number}); code=$?");
                foreach (var action in step.Finally)
                {
                    Line("(set -e");
                    Append(action);
                    Line("); [ \"$?\" = 0 ] || code=$((code ? code : 1))");
                }

                Line("return \"$code\"");
                _steps.Append(CultureInfo.InvariantCulture, $"}}\n\nactions_{number}() {{\n");
            }

            var start = _steps.Length;
            foreach (var action in step.Actions)
            {
                Append(action);
            }

            if (_steps.Length == start)
            {
                Line(":");
            }

            _steps.Append("}\n\n");
        }

        private void Append(PlanAction action)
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
                    Append(script);
                    break;

                case CreateDirectoryAction directory:
                    _produced.Add(directory.Path);
                    Line($"mkdir -p -- {LinuxShell.HostPath(directory.Path)}");
                    break;

                case WriteTextFileAction file:
                    Append(file);
                    break;

                case CopyAction copy:
                    NeedPath(copy.Source);
                    _produced.Add(copy.Destination);
                    // Un dossier : son contenu, comme pendant une construction.
                    Line($"source={LinuxShell.HostPath(copy.Source)} target={LinuxShell.HostPath(copy.Destination)}");
                    Line($"if [ -d \"$source\" ]; then mkdir -p -- \"$target\"; cp -R -- \"$source/.\" \"$target\"; else mkdir -p -- \"$(dirname -- \"$target\")\"; cp -- \"$source\" \"$target\"; fi");
                    break;

                case LinuxDownloadAction download:
                    _produced.Add(download.Path);
                    Line(download.Bash);
                    break;

                case DeletePathAction delete:
                    Line($"rm -rf -- {LinuxShell.HostPath(delete.Path)}");
                    break;

                case MessageAction message:
                    Line($"printf '%s\\n' {LinuxShell.Quote((message.Level == MessageLevel.Warning ? "##ntlike warning " : string.Empty) + message.Message.ReplaceLineEndings(" "))}");
                    break;

                case PowerShellAction command when !command.Script.Contains("'cmd.exe'", StringComparison.Ordinal):
                    Append(command);
                    break;

                case PowerShellAction:
                    throw new NotSupportedException($"« {ActionText.Title(action)} » : une commande CMD ne s'exporte pas pour Linux.");

                case HostedAction { Command: { } command } hosted:
                    _checks.Add("ntl_need_ntlike");
                    var words = CommandLine.Split(hosted.CommandOptions is { } options ? command + " " + options : command);
                    Line($"ntl_ntlike {string.Join(' ', words.Select(LinuxShell.Quote))}");
                    break;

                default:
                    throw new NotSupportedException($"« {ActionText.Title(action)} » n'a pas d'équivalent en bash.");
            }
        }

        private void Append(LinuxScript script)
        {
            foreach (var input in script.Inputs)
            {
                NeedPath(input.HostPath);
                Line(input.Call);
            }

            foreach (var (name, path) in script.HostPaths)
            {
                if (LinuxScript.IsOutput(name))
                {
                    _produced.Add(path);
                    if (!WinPath.IsUnder(path, plan.Layout.Root) && (path is [_, ':', ..] || WinPath.IsUnc(path)))
                    {
                        _checks.Add("ntl_need_place " + LinuxShell.Quote(path));
                    }
                }
                else
                {
                    NeedPath(path);
                }
            }

            AppendFile($"$NTL_SHARE/{script.Name}.sh", script.Text());
            foreach (var (name, content) in script.Secrets)
            {
                Ask(_names[(script, name)], content);
            }

            var secrets = script.Secrets.Count == 0 ? string.Empty : $" < <(ntl_send {string.Join(' ', script.Secrets.Keys.Select(name => $"{name}:{_names[(script, name)]}"))})";
            Line($"{script.Call}{secrets}");
            foreach (var name in script.HostPaths.Keys.Where(LinuxScript.IsOutput))
            {
                Line($"ntl_give {LinuxShell.HostPath(script.HostPaths[name])}");
            }
        }

        private void Append(WriteTextFileAction file)
        {
            _produced.Add(file.Path);
            var target = LinuxShell.HostPath(file.Path);
            if (_files.TryGetValue(file, out var questions))
            {
                Line(questions is [(null, var question, _)]
                    ? $"ntl_write_secret {question} {target}"
                    : $"ntl_write_step_secrets {target} {string.Join(' ', questions.Select(q => $"{q.Variable}:{q.Question}"))}");
                return;
            }

            Line($"mkdir -p -- \"$(dirname -- {target})\"");
            var text = "printf '%s' " + LinuxShell.Quote(file.Content);
            Line(file.Encoding switch
            {
                TextFileEncoding.Utf8Bom => $"{{ printf '\\xEF\\xBB\\xBF'; {text}; }} >{target}",
                TextFileEncoding.Utf16LeBom => $"{{ printf '\\xFF\\xFE'; {text} | iconv -f UTF-8 -t UTF-16LE; }} >{target}",
                _ => $"{text} >{target}",
            });

            // Texte d'une commande libre, jetons déjà remplacés par les dossiers de l'ordinateur d'origine.
            if (WinPath.IsUnder(file.Path, plan.Layout.TempDirectory))
            {
                var inside = new Regex(Regex.Escape(plan.Layout.Root) + """(?:\\[^'"\s;,|<>()]*)?""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                Translate(target, inside.Matches(file.Content));
            }

            Line($"ntl_give {target}");
        }

        /// <summary>Commande libre : PowerShell 7 remplace Windows PowerShell.</summary>
        private void Append(PowerShellAction command)
        {
            _checks.Add("ntl_need pwsh");
            var script = command.Script.ReplaceLineEndings("\n").Replace("'powershell.exe'", "'pwsh'", StringComparison.Ordinal);
            AppendFile("$NTL_SESSION/command.ps1", "$ErrorActionPreference = 'Stop'\n" + script);
            Translate("\"$NTL_SESSION/command.ps1\"", QuotedPath().Matches(script));
            var limit = command.TimeoutSeconds is > 0 and var seconds ? $"timeout {seconds.ToString(CultureInfo.InvariantCulture)} " : string.Empty;
            var failed = command.AllowFailure ? $" || printf '##ntlike warning %s\\n' {LinuxShell.Quote("Échec ignoré : " + ActionText.Title(command))}" : string.Empty;
            Line($"{limit}pwsh -NoProfile -NonInteractive -File \"$NTL_SESSION/command.ps1\"{failed}");
        }

        private void Translate(string file, MatchCollection paths)
        {
            // Les plus longs d'abord : l'un peut être le début d'un autre.
            var found = paths.Select(m => m.Value).Distinct(StringComparer.Ordinal).OrderByDescending(p => p.Length).ToList();
            if (found.Count > 0)
            {
                Line($"ntl_translate {file} {string.Join(' ', found.Select(LinuxShell.Quote))}");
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

            Line($"cat >\"{path}\" <<'{end}'");
            _steps.Append(content).Append(content.EndsWith('\n') ? string.Empty : "\n").Append(end).Append('\n');
        }
    }
}
