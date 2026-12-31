using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Ntlike.Core.Deployment;
using Ntlike.Core.Execution;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Linux.Execution;

/// <summary>
/// Exporte un plan Linux en script bash autonome. Il contient les mêmes fichiers d'étapes que la session de NTLike et les exécute
/// avec les mêmes fonctions (<c>host.sh</c>) : même résultat, sans NTLike. Aucun secret n'y est écrit : il les demande à son lancement.
/// </summary>
/// <remarks>
/// Avec un plan fait par <see cref="DeferredSecretResolver"/>, chaque secret du preset est une question, à son nom : le script garde le modèle des
/// textes qui en contiennent, et calcule les empreintes. Avec un plan aux secrets résolus, les questions sont les variables des étapes ; il
/// sert avec les fichiers de <see cref="WriteSecrets"/>.
/// </remarks>
public sealed partial class BashScriptExporter
{
    public const string FileExtension = ".sh";

    /// <exception cref="ArgumentException">Le plan n'est pas un plan Linux.</exception>
    /// <exception cref="NotSupportedException">Une action n'a pas d'équivalent en bash.</exception>
    /// <param name="plan">Plan.</param>
    /// <param name="fileName">Nom du script, pour son aide.</param>
    /// <param name="secrets">Résolveur qui a fait ce plan ; null : les secrets du plan sont résolus.</param>
    public string Export(BuildPlan plan, string fileName = "construction.sh", DeferredSecretResolver? secrets = null) => Write(plan, fileName, secrets, isForWindows: false).Script;

    /// <param name="plan">Plan.</param>
    /// <param name="fileName">Nom du script.</param>
    /// <param name="secrets">Résolveur qui a fait ce plan, ou null.</param>
    /// <param name="isForWindows">Les opérations de NTLike sont laissées au script PowerShell qui lance celui-ci.</param>
    internal static ExportedBash Write(BuildPlan plan, string fileName, DeferredSecretResolver? secrets, bool isForWindows)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.System != PresetSystem.Linux)
        {
            throw new ArgumentException("Plan Windows : export en PowerShell.", nameof(plan));
        }

        var script = new Writer(plan, secrets, isForWindows).Write(fileName);
        return DeferredSecret.RemainsIn(script.Script) ? throw NotAsked(null) : script;
    }

    /// <summary>Questions du script d'un plan fait par <see cref="DeferredSecretResolver"/> : nom du fichier attendu par <c>--secrets</c>, et question.</summary>
    /// <exception cref="NotSupportedException">Une action n'a pas d'équivalent en bash, ou un secret ne peut pas être demandé.</exception>
    public static IReadOnlyList<(string Name, string Label)> Questions(BuildPlan plan, DeferredSecretResolver secrets)
    {
        ArgumentNullException.ThrowIfNull(secrets);
        var script = Write(plan, "construction.sh", secrets, isForWindows: false);
        return [.. script.Questions.Select(q => (q.Name, q.Label))];
    }

    /// <summary>
    /// Le plan fait pour l'export n'a pas d'autre erreur que le plan ordinaire : une marque refusée là où un vrai secret serait accepté donnerait
    /// un script incomplet.
    /// </summary>
    /// <param name="plan">Plan ordinaire, dont l'utilisateur voit les erreurs.</param>
    /// <param name="deferred">Même plan, fait par <see cref="DeferredSecretResolver"/>.</param>
    /// <exception cref="NotSupportedException">Une erreur de plus.</exception>
    public static void Compare(BuildPlan plan, BuildPlan deferred)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(deferred);
        if (deferred.Issues.Any(i => i.Severity == IssueSeverity.Error && !plan.Issues.Any(k => k.Severity == IssueSeverity.Error && k.Code == i.Code && k.Path == i.Path)))
        {
            throw NotAsked(null);
        }
    }

    private static NotSupportedException NotAsked(string? title) =>
        new($"{(title is null ? "Un secret" : $"« {title} » : un secret")} ne peut pas être demandé au lancement ; exportez les secrets dans un dossier (--sensitive-dir).");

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

        foreach (var secret in Actions(plan).OfType<HostedAction>().SelectMany(a => a.CommandSecrets).Where(s => s.IsAsked))
        {
            found[NameOf(secret.Secret, secret.Path)] = secret.Value();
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

    /// <summary>Nom d'une question : la variable d'environnement du secret, ou son chemin dans le preset.</summary>
    private static string NameOf(SecretValue secret, string path) =>
        VariableOf(secret) ?? (PresetSecrets.Name(path) is { Length: > 0 } name ? name : "SECRET");

    /// <summary>Variable d'environnement qui contient le secret ; null s'il est ailleurs.</summary>
    private static string? VariableOf(SecretValue secret) =>
        secret.Storage == SecretStorage.Environment && secret.Data?.Trim() is { } name && Variable().IsMatch(name) ? name : null;

    [GeneratedRegex(@"\A[A-Za-z_][A-Za-z0-9_]*\z")]
    private static partial Regex Variable();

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

    private sealed class Writer(BuildPlan plan, DeferredSecretResolver? secrets, bool isForWindows)
    {
        private readonly StringBuilder _steps = new();
        private readonly List<string> _checks = [];

        private readonly List<ExportedQuestion> _questions = [];

        /// <summary>Textes qui contiennent des secrets, et fichiers secrets de l'ordinateur : contenu, numéro.</summary>
        private readonly Dictionary<string, string> _texts = new(StringComparer.Ordinal);
        private readonly StringBuilder _textFunctions = new();

        /// <summary>Calculs à faire une fois les secrets connus.</summary>
        private readonly List<string> _composed = [];
        private readonly List<ExportedOperation> _operations = [];
        private (int Number, string Title, bool IsOptional) _step;
        private readonly Dictionary<(LinuxScript Script, string Name), string> _names = Names(plan);
        private readonly Dictionary<WriteTextFileAction, List<(string? Variable, string Question, string Content)>> _files =
            Files(plan).ToDictionary<(WriteTextFileAction File, List<(string?, string, string)> Questions), WriteTextFileAction, List<(string?, string, string)>>(f => f.File, f => f.Questions, ReferenceEqualityComparer.Instance);

        /// <summary>Chemins que le plan écrit lui-même : à ne pas chercher au lancement.</summary>
        private readonly HashSet<string> _produced = new(StringComparer.OrdinalIgnoreCase);

        public ExportedBash Write(string fileName)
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
                _step = (i + 1, title, step.OnFailure == FailurePolicy.Continue);
                Line(run, $"ntl_step {number} {LinuxShell.Quote(title)} {(step.OnFailure == FailurePolicy.Continue ? "continuer" : "arreter")}");
                AppendStep(step, number);
            }

            // Tous les secrets sont demandés avant la première étape, une fois le reste contrôlé.
            NameQuestions();
            var questions = _questions.Where(q => !isForWindows || q.IsInBash).ToList();
            run.Insert(0, string.Concat(questions.Select(q => $"    ntl_ask {q.Id} {q.Name} {LinuxShell.Quote(q.Label)} {q.Kind}{Optional(q.Variable)} || exit 1\n")
                .Concat(_composed.Select(c => $"    {c} || exit 1\n"))));
            if (questions.Count > 0)
            {
                _checks.AddRange(questions.Select(q => $"ntl_need_secret {q.Name} {LinuxShell.Quote(q.Label)}{Optional(q.Variable)}"));
                Line(list, "printf '\\nSecrets demandés :\\n'");
                foreach (var question in questions)
                {
                    Line(list, $"printf '%s\\n' {LinuxShell.Quote($"  {question.Name}  {question.Label}")}");
                }
            }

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
                ["OPTION"] = isForWindows ? "-" : "--",
                ["TEXTS"] = _textFunctions.ToString(),
                ["STEPS"] = _steps.ToString().TrimEnd('\n'),
            };

            // En une passe : une marque écrite dans un titre reste du texte.
            return new ExportedBash(Mark().Replace(LinuxShell.Template("export.sh"), m => values[m.Groups[1].Value]), _questions, _operations);

            static string Optional(string? variable) => variable is null ? string.Empty : " " + variable;
        }

        /// <summary>Deux secrets différents n'ont ni le même nom, ni la même question.</summary>
        private void NameQuestions()
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var question in _questions)
            {
                var name = question.Name;
                for (var n = 2; !names.Add(question.Name); n++)
                {
                    question.Name = string.Create(CultureInfo.InvariantCulture, $"{name}_{n}");
                }
            }

            foreach (var group in _questions.GroupBy(q => q.Label, StringComparer.CurrentCultureIgnoreCase).Where(g => g.Count() > 1).ToList())
            {
                var isPurposeEnough = group.Select(q => q.Purpose).Where(p => p != group.Key).Distinct(StringComparer.CurrentCultureIgnoreCase).Count() == group.Count();
                foreach (var question in group.ToList())
                {
                    question.Label += $" ({(isPurposeEnough ? question.Purpose : question.Name)})";
                }
            }
        }

        /// <summary>Question d'un secret du preset, la même partout où il sert.</summary>
        private ExportedQuestion Ask(SecretValue secret, string purpose, string? path)
        {
            if (_questions.Find(q => ReferenceEquals(q.Secret, secret) || (q.Secret is not null && path is not null && string.Equals(q.Path, path, StringComparison.OrdinalIgnoreCase))) is { } known)
            {
                return known;
            }

            var title = Capital(purpose);
            var question = new ExportedQuestion(Number('Q', _questions.Count), NameOf(secret, path ?? purpose), secret.Storage == SecretStorage.Prompt && !string.IsNullOrWhiteSpace(secret.Data) ? Capital(secret.Data) : title)
            {
                Secret = secret, Purpose = title, Path = path, Variable = VariableOf(secret),
            };
            _questions.Add(question);
            return question;

            static string Capital(string text)
            {
                var label = text.ReplaceLineEndings(" ").Trim().TrimEnd(':').TrimEnd();
                return label.Length == 0 ? "Secret" : char.ToUpper(label[0], CultureInfo.InvariantCulture) + label[1..];
            }
        }

        /// <summary>Question d'un contenu, pour un plan aux secrets résolus : le même nom désigne le même contenu.</summary>
        private string Ask(string name, string content, bool isFile)
        {
            var question = _questions.Find(q => q.Secret is null && q.Name == name);
            if (question is null)
            {
                _questions.Add(question = new ExportedQuestion(Number('Q', _questions.Count), name, name)
                {
                    IsFile = isFile || content.TrimEnd('\n').Contains('\n', StringComparison.Ordinal), IsInBash = true,
                });
            }

            return question.Id;
        }

        private static string Number(char kind, int count) => string.Create(CultureInfo.InvariantCulture, $"{kind}{count + 1}");

        /// <summary>
        /// Numéro du secret donné à une étape, ou du texte qui en contient ; vide s'il est vide.
        /// </summary>
        /// <param name="content">Valeur du plan.</param>
        /// <param name="isWritten">Fichier écrit par NTLike : sans marque, il ne contient aucun secret.</param>
        private string Value(string content, bool isWritten)
        {
            if (content.Length == 0 && !isWritten)
            {
                return string.Empty;
            }

            if (_texts.TryGetValue(content, out var known))
            {
                return known;
            }

            if (secrets!.TryGetFile(content, out var path))
            {
                NeedPath(path);
                var file = _texts[content] = Number('F', _texts.Count);
                _composed.Add($"ntl_read_secret {file} {LinuxShell.Quote(path)}");
                return file;
            }

            var parts = DeferredText.Split(content, secrets.Secrets) ?? throw NotAsked(_step.Title);
            if (parts.All(p => p.Secret is null) && !isWritten && !(Uri.TryCreate(content, UriKind.Absolute, out _) && !LinuxPlanContext.HasUser(content)))
            {
                throw NotAsked(_step.Title);
            }

            if (parts is [{ Secret: not null } only] && (only.IsHash || content.Length == only.Secret.Marker.Length))
            {
                return Id(only);
            }

            var text = _texts[content] = Number('T', _texts.Count);
            _textFunctions.Append("text_").Append(text).Append("() {\n");
            foreach (var part in parts)
            {
                Line(_textFunctions, part.Secret is null ? "printf '%s' " + LinuxShell.Quote(part.Text)
                    : part.IsHash ? "ntl_value " + Id(part)
                    : string.Join(' ', part.Written.SelectMany(w => new[] { LinuxShell.Quote(w.Character.ToString()), LinuxShell.Quote(w.Written) }).Prepend("ntl_insert " + Id(part, isInText: true))));
            }

            if (parts.Count == 0)
            {
                Line(_textFunctions, ":");
            }

            _textFunctions.Append("}\n");
            _composed.Add("ntl_compose " + text);
            return text;
        }

        private string Id(DeferredPart part, bool isInText = false)
        {
            var question = Ask(part.Secret!.Secret, part.Secret.Purpose, part.Secret.Path);
            question.IsInBash = true;
            question.IsInText |= isInText;
            if (!part.IsHash)
            {
                return question.Id;
            }

            var hash = "ntl_hash " + question.Id;
            if (!_composed.Contains(hash))
            {
                _checks.Add("ntl_need openssl");

                // Avant les textes, qui l'emploient.
                _composed.Insert(0, hash);
            }

            return question.Id + "h";
        }

        /// <summary>Commande qui écrit un texte du plan, secrets compris.</summary>
        private string Print(string content) =>
            secrets is not null && DeferredSecret.RemainsIn(content) ? "ntl_value " + Value(content, isWritten: true) : "printf '%s' " + LinuxShell.Quote(content);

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

                case LinuxPictureAction picture:
                    NeedPath(picture.Source);
                    _produced.Add(picture.Target);
                    Line(picture.Bash);
                    break;

                case DeletePathAction delete:
                    Line($"rm -rf -- {LinuxShell.HostPath(delete.Path)}"
                        + (delete.AllowFailure ? $" || printf '##ntlike warning %s\\n' {LinuxShell.Quote(delete.Path + " n'a pas pu être supprimé.")}" : string.Empty));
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
                    Append(hosted, command);
                    break;

                default:
                    throw new NotSupportedException($"« {ActionText.Title(action)} » n'a pas d'équivalent en bash.");
            }
        }

        private void Append(HostedAction hosted, string command)
        {
            var words = CommandLine.Split(hosted.CommandOptions is { } options ? command + " " + options : command);
            var given = new List<(string Variable, ExportedQuestion Question)>();
            foreach (var secret in hosted.CommandSecrets.Where(s => s.IsAsked).DistinctBy(s => s.Variable, StringComparer.OrdinalIgnoreCase))
            {
                var known = secrets?.Find(secret.Secret, secret.Purpose, secret.Path);
                given.Add((secret.Variable, Ask(known?.Secret ?? secret.Secret, known?.Purpose ?? secret.Purpose, known?.Path ?? secret.Path)));
            }

            if (isForWindows)
            {
                _operations.Add(new ExportedOperation(_step.Number, _step.Title, _step.IsOptional, words, given, hosted.AsksConfirmation));
                return;
            }

            _checks.Add("ntl_need_ntlike");
            Line($"ntl_ntlike {(hosted.AsksConfirmation ? string.Empty : "--no-yes ")}{string.Concat(given.Select(g => $"{g.Variable}:{g.Question.Id} "))}-- {string.Join(' ', words.Select(LinuxShell.Quote))}");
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
            var given = script.Secrets.Select(s => $"{s.Key}:{(secrets is null ? Ask(_names[(script, s.Key)], s.Value, isFile: false) : Value(s.Value, s.Key.StartsWith(LinuxFileScript.WholeFile, StringComparison.Ordinal)))}").ToList();
            Line(script.Call + (given.Count == 0 ? string.Empty : $" < <(ntl_send {string.Join(' ', given)})"));
            foreach (var name in script.HostPaths.Keys.Where(LinuxScript.IsOutput))
            {
                Line($"ntl_give {LinuxShell.HostPath(script.HostPaths[name])}");
            }
        }

        private void Append(WriteTextFileAction file)
        {
            _produced.Add(file.Path);
            var target = LinuxShell.HostPath(file.Path);
            if (file.Sensitive && secrets is not null)
            {
                Line(LinuxSecretFile.Read(file.Content) is { } values
                    ? $"ntl_write_step_secrets {target} {string.Join(' ', values.Select(v => $"{v.Key}:{Value(v.Value, isWritten: false)}"))}"
                    : $"ntl_write_secret {Value(file.Content, isWritten: true)} {target}");
                return;
            }

            if (_files.TryGetValue(file, out var questions))
            {
                Line(questions is [(null, var question, var content)]
                    ? $"ntl_write_secret {Ask(question, content, isFile: true)} {target}"
                    : $"ntl_write_step_secrets {target} {string.Join(' ', questions.Select(q => $"{q.Variable}:{Ask(q.Question, q.Content, isFile: false)}"))}");
                return;
            }

            Line($"mkdir -p -- \"$(dirname -- {target})\"");
            var text = Print(file.Content);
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
            if (secrets is not null && DeferredSecret.RemainsIn(content))
            {
                Line($"{Print(content)} >\"{path}\"");
                return;
            }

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

/// <summary>Script bash exporté, et ce dont le script PowerShell qui le contient a besoin.</summary>
/// <param name="Script">Texte.</param>
/// <param name="Questions">Secrets à demander.</param>
/// <param name="Operations">Opérations de NTLike laissées à Windows.</param>
internal sealed record ExportedBash(string Script, IReadOnlyList<ExportedQuestion> Questions, IReadOnlyList<ExportedOperation> Operations);

/// <summary>Secret demandé par un script exporté.</summary>
internal sealed class ExportedQuestion(string id, string name, string label)
{
    /// <summary>Numéro dans le script.</summary>
    public string Id { get; } = id;

    /// <summary>Nom du fichier attendu dans le dossier de <c>--secrets</c>.</summary>
    public string Name { get; set; } = name;

    /// <summary>Question.</summary>
    public string Label { get; set; } = label;

    public string Purpose { get; init; } = label;

    /// <summary>Secret du preset ; null pour un contenu résolu.</summary>
    public SecretValue? Secret { get; init; }

    public string? Path { get; init; }

    /// <summary>Variable d'environnement qui évite la question.</summary>
    public string? Variable { get; init; }

    /// <summary>Contenu à prendre dans un fichier.</summary>
    public bool IsFile { get; init; }

    /// <summary>Il entre dans un fichier de configuration : aucun caractère de contrôle.</summary>
    public bool IsInText { get; set; }

    /// <summary>Le script bash l'emploie ; faux si seule une opération de NTLike en a besoin.</summary>
    public bool IsInBash { get; set; }

    public string Kind => IsFile ? "fichier" : IsInText ? "texte" : "ligne";
}

/// <summary>Opération de NTLike d'un script exporté.</summary>
/// <param name="Step">Numéro de l'étape.</param>
/// <param name="Title">Titre de l'étape.</param>
/// <param name="IsOptional">Son échec n'arrête pas les suivantes.</param>
/// <param name="Words">Commande de <c>ntlike</c>, sans le preset.</param>
/// <param name="Secrets">Variables d'environnement à définir.</param>
/// <param name="AsksConfirmation">Elle a l'option <c>--yes</c>.</param>
internal sealed record ExportedOperation(
    int Step, string Title, bool IsOptional, IReadOnlyList<string> Words, IReadOnlyList<(string Variable, ExportedQuestion Question)> Secrets, bool AsksConfirmation);
