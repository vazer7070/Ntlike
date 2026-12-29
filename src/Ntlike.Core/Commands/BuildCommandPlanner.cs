using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Ntlike.Core.Dism;
using Ntlike.Core.Files;
using Ntlike.Core.Media;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Commands;

/// <summary>
/// Commandes libres du preset (<c>commands</c>), exécutées sur l'ordinateur de construction, une étape par commande et dans
/// l'ordre du preset.
/// <list type="bullet">
/// <item>PowerShell et Cmd : le contenu en ligne est écrit dans le dossier temporaire, puis lancé dans un processus séparé
/// avec les variables de <see cref="Variables"/> ; un code de sortie absent de <see cref="BuildCommandItem.SuccessExitCodes"/>
/// est un échec.</item>
/// <item>Dism : un appel de dism.exe par ligne ; <c>/Image</c> est ajouté quand une image est montée (sauf pour les commandes
/// de fichiers image et <c>/Online</c>).</item>
/// </list>
/// </summary>
public static partial class BuildCommandPlanner
{
    /// <summary>Modèle du script qui lance une commande.</summary>
    public const string RunTemplate = "Commands/RunCommand.ps1";

    /// <summary>Ruches toujours chargées pour <see cref="BuildStage.RegistryLoaded"/>.</summary>
    internal static readonly IReadOnlyList<OfflineHiveKind> CommandHives =
        [OfflineHiveKind.Software, OfflineHiveKind.System, OfflineHiveKind.Default, OfflineHiveKind.DefaultUser];

    /// <summary>Commandes dism.exe qui portent sur un fichier image ou un dossier monté, et refusent donc <c>/Image</c>.</summary>
    private static readonly string[] ImageFileCommands =
    [
        "Append-Image", "Apply-CustomDataImage", "Apply-Ffu", "Apply-Image", "Apply-SiloedPackage", "Capture-CustomImage", "Capture-Ffu",
        "Capture-Image", "Cleanup-Mountpoints", "Cleanup-Wim", "Commit-Image", "Commit-Wim", "Delete-Image", "Export-Image", "Get-ImageInfo", "Get-WimInfo",
        "Get-MountedImageInfo", "Get-MountedWimInfo", "Get-WIMBootEntry", "List-Image", "Mount-Image", "Mount-Wim", "Remount-Image", "Remount-Wim",
        "Split-Ffu", "Split-Image", "Unmount-Image", "Unmount-Wim", "Update-WIMBootEntry", "Optimize-Ffu", "Get-Help", "?",
    ];

    private static readonly string[] PathTokens = ["{media}", "{workspace}", "{output}", "{temp}", "{preset}"];

    private const string BuildToken = "{build}";

    private static readonly string[] ImageTokens = ["{mount}", "{index}", "{edition}", "{architecture}", BuildToken];

    /// <summary>
    /// Étapes des commandes du moment indiqué, pour l'image montée ou l'ensemble de la construction.
    /// <see cref="BuildStage.RegistryLoaded"/> est traité par le planificateur du registre (<see cref="Actions"/>), ruches chargées.
    /// </summary>
    public static IEnumerable<PlanStep> At(PlanContext context, BuildStage stage)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (stage == BuildStage.BeforeBuild)
        {
            WarnUnreachableStages(context);
        }

        if (stage == BuildStage.RegistryLoaded)
        {
            return [];
        }

        var steps = new List<PlanStep>();
        foreach (var (index, item) in Select(context, stage))
        {
            var plan = Plan(context, index, item);
            if (plan is null)
            {
                continue;
            }

            steps.Add(new PlanStep
            {
                Id = context.StepId("command"),
                Title = plan.Title,
                Phase = PlanPhase.Commands,
                TargetLabel = context.Target?.Label,
                Actions = plan.Actions.ToList(),
                Finally = plan.Cleanup.ToList(),
            });
        }

        return steps;
    }

    /// <summary>
    /// Actions des commandes du moment indiqué, à placer dans une étape existante. Pour <see cref="BuildStage.RegistryLoaded"/>,
    /// l'étape doit charger <see cref="CommandHives"/>.
    /// </summary>
    public static IReadOnlyList<PlanAction> Actions(PlanContext context, BuildStage stage)
    {
        ArgumentNullException.ThrowIfNull(context);
        var actions = new List<PlanAction>();
        foreach (var (index, item) in Select(context, stage))
        {
            if (Plan(context, index, item) is { } plan)
            {
                actions.AddRange(plan.Actions);
                actions.AddRange(plan.Cleanup);
            }
        }

        return actions;
    }

    /// <summary>Variables d'environnement données à une commande, dans l'ordre d'écriture.</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> Variables(PlanContext context, BuildStage stage)
    {
        ArgumentNullException.ThrowIfNull(context);
        var variables = new List<KeyValuePair<string, string>>();
        void Add(string name, string? value)
        {
            if (!string.IsNullOrEmpty(value))
            {
                variables.Add(new("NTLIKE_" + name, value));
            }
        }

        Add("STAGE", stage.ToString());
        Add("WORKSPACE", context.Layout.Root);
        Add("TEMP", context.Layout.TempDirectory);
        Add("OUTPUT", context.Layout.OutputDirectory);
        Add("MEDIA", context.MediaRoot);
        Add("PRESET", context.ExpandTokens("{preset}"));
        Add("INSTALL_IMAGE", context.InstallImagePath);
        if (context.Target is { } target)
        {
            Add("MOUNT", target.MountDirectory);
            Add("IMAGE_FILE", target.ImageFile);
            Add("INDEX", target.Index.ToString(CultureInfo.InvariantCulture));
            Add("EDITION", target.Name);
            Add("EDITION_ID", target.Info?.EditionId);
            Add("ARCHITECTURE", Architecture(target));
            Add("BUILD", target.Build?.ToString(CultureInfo.InvariantCulture));
        }

        if (stage == BuildStage.RegistryLoaded)
        {
            Add("HIVE_SOFTWARE", OfflineHives.MountedRoot(OfflineHiveKind.Software));
            Add("HIVE_SYSTEM", OfflineHives.MountedRoot(OfflineHiveKind.System));
            Add("HIVE_DEFAULT", OfflineHives.MountedRoot(OfflineHiveKind.Default));
            Add("HIVE_DEFAULTUSER", OfflineHives.MountedRoot(OfflineHiveKind.DefaultUser));
        }

        return variables;
    }

    /// <summary>Jetons remplacés dans le texte, le chemin et les arguments d'une commande de ce moment.</summary>
    public static IReadOnlyList<string> Tokens(BuildStage stage) => stage is BuildStage.BeforeBuild or BuildStage.SourceReady or BuildStage.MediaReady or BuildStage.AfterBuild
        ? PathTokens
        : [.. ImageTokens, .. PathTokens];

    /// <summary>
    /// Commande telle que la construction l'exécute, jetons remplacés, pour l'essayer seule. L'image montée est
    /// <see cref="PlanContext.Target"/> ; <see cref="BuildStage.RegistryLoaded"/> suppose les ruches déjà chargées.
    /// </summary>
    /// <returns>Null si elle ne peut pas être exécutée : la raison est ajoutée à <see cref="PlanContext.Issues"/>.</returns>
    public static PreparedBuildCommand? Prepare(PlanContext context, BuildCommandItem item)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(item);
        return Prepare(context, Math.Max(0, context.Preset.Commands?.IndexOf(item) ?? 0), item);
    }

    private static IEnumerable<(int Index, BuildCommandItem Item)> Select(PlanContext context, BuildStage stage)
    {
        var commands = context.Preset.Commands ?? [];
        for (var i = 0; i < commands.Count; i++)
        {
            if (commands[i] is { Enabled: true } item && item.Stage == stage)
            {
                yield return (i, item);
            }
        }
    }

    private static CommandPlan? Plan(PlanContext context, int index, BuildCommandItem item)
    {
        if (Prepare(context, index, item) is not { } command)
        {
            return null;
        }

        var actions = new List<PlanAction>();
        if (item.Kind == BuildCommandKind.Dism)
        {
            actions.AddRange(command.Calls.Select(c => context.Target is { Build: null } && c.Arguments.Contains(BuildToken, StringComparison.OrdinalIgnoreCase)
                ? Launch(context, item, command, c)
                : (PlanAction)new RunProcessAction(c.Program, c.Arguments)
                {
                    Description = command.Name,
                    SuccessExitCodes = c.SuccessExitCodes,
                    OutputKind = ProcessOutputKind.Dism,
                    AllowFailure = item.ContinueOnError,
                    TimeoutSeconds = command.TimeoutSeconds,
                    Effect = Effect(command, item),
                }));
            return new CommandPlan(command.Name, actions, []);
        }

        var cleanup = new List<PlanAction>();
        if (command.Script is { } script)
        {
            actions.Add(new WriteTextFileAction(script.Path, script.Content)
            {
                Description = $"Écrire la commande « {command.Name} »",
                Encoding = script.Encoding,
            });
            cleanup.Add(new DeletePathAction(script.Path) { Description = "Supprimer le fichier temporaire", IgnoreMissing = true });
        }

        actions.Add(Launch(context, item, command, command.Calls[0]));
        return new CommandPlan(command.Name, actions, cleanup);
    }

    /// <summary>Lancement par le modèle. La build d'une image dont les informations ne sont pas connues (boot.wim) y est lue une fois l'image montée.</summary>
    private static PowerShellAction Launch(PlanContext context, BuildCommandItem item, PreparedBuildCommand command, BuildCommandCall call) => ImageScripts.Create(
        command.Name,
        RunTemplate,
        ("NtlName", command.Name),
        ("NtlVariables", command.Variables.Select(v => new PsObject(("Name", v.Key), ("Value", v.Value))).ToList()),
        ("NtlSystemHive", item.Stage == BuildStage.RegistryLoaded ? OfflineHives.MountedRoot(OfflineHiveKind.System) : null),
        ("NtlImage", context.Target is { Build: null } target ? target.MountDirectory : null),
        ("NtlDism", context.Tools.DismPath),
        ("NtlScript", command.Script?.Path),
        ("NtlProgram", call.Program),
        ("NtlArguments", call.Arguments),
        ("NtlWorkingDirectory", command.WorkingDirectory),
        ("NtlSuccessCodes", call.SuccessExitCodes.ToList())) with
    {
        AllowFailure = item.ContinueOnError,
        TimeoutSeconds = command.TimeoutSeconds,
        Reads = command.SourceFile is { } file ? [file] : [],
        Effect = Effect(command, item),
    };

    private static UserProgramEffect Effect(PreparedBuildCommand command, BuildCommandItem item)
    {
        var inline = !string.IsNullOrWhiteSpace(item.Content);
        return new UserProgramEffect(string.IsNullOrWhiteSpace(item.Name) ? command.Name : item.Name, item.Kind.ToString(), inline ? item.Content! : command.SourceFile ?? item.Path ?? string.Empty, !inline, item.Arguments);
    }

    private static PreparedBuildCommand? Prepare(PlanContext context, int index, BuildCommandItem item)
    {
        var path = $"commands[{index}]";
        var name = string.IsNullOrWhiteSpace(item.Name) ? $"Commande {index + 1}" : ShortText.Cut(item.Name, 80);
        var inline = !string.IsNullOrWhiteSpace(item.Content);
        if (!inline && string.IsNullOrWhiteSpace(item.Path))
        {
            context.AddOnce(IssueSeverity.Error, CommandIssues.Empty, $"Commande vide : {ShortText.Quote(name, 60)}", path);
            return null;
        }

        // Le contenu en ligne l'emporte : les autres champs ne sont alors pas lus.
        string?[] used = inline ? [item.Content, item.Arguments] : [item.Path, item.Arguments];
        if (context.Target is null && used.Any(v => v?.Contains("{mount}", StringComparison.OrdinalIgnoreCase) == true))
        {
            context.AddOnce(
                IssueSeverity.Error,
                CommandIssues.NoMountedImage,
                $"{ShortText.Quote(name, 40)} utilise {{mount}} alors qu'aucune image n'est montée.",
                path,
                "Choisissez un moment où l'image est montée (BeforeUnmount par exemple).");
            return null;
        }

        return item.Kind == BuildCommandKind.Dism ? PrepareDism(context, path, name, item, inline) : PrepareScript(context, index, path, name, item, inline);
    }

    private static PreparedBuildCommand? PrepareScript(PlanContext context, int index, string path, string name, BuildCommandItem item, bool inline)
    {
        var powerShell = item.Kind == BuildCommandKind.PowerShell;
        string file;
        PreparedScript? script = null;
        if (inline)
        {
            file = context.TempPath("Commands", $"{index + 1:D3}{(powerShell ? ".ps1" : ".cmd")}");
            var content = Expand(context, item.Content!).ReplaceLineEndings("\r\n");
            var ascii = Ascii(content);
            if (!powerShell && !ascii)
            {
                // cmd.exe lit un fichier dans la page de code de la console : l'UTF-8 doit être annoncé.
                content = "@chcp 65001 >nul\r\n" + content;
            }

            script = new PreparedScript(file, content, powerShell ? TextFileEncoding.Utf8Bom : ascii ? TextFileEncoding.Ascii : TextFileEncoding.Utf8);
        }
        else
        {
            file = ResolveScript(context, item);
            if (!CheckScript(context, item.Path!, file, path))
            {
                return null;
            }
        }

        var arguments = string.IsNullOrWhiteSpace(item.Arguments) ? string.Empty : " " + Expand(context, item.Arguments.Trim());
        var call = new BuildCommandCall(
            powerShell ? "powershell.exe" : "cmd.exe",
            powerShell
                ? $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File {CommandLine.QuoteAlways(file)}{arguments}"
                : $"/d /s /c \"\"{file}\"{arguments}\"",
            SuccessCodes(item));
        return new PreparedBuildCommand(name, [call], Variables(context, item.Stage))
        {
            Script = script,
            SourceFile = inline ? null : file,
            WorkingDirectory = inline ? context.Layout.Root : WinPath.GetDirectoryName(file),
            TimeoutSeconds = Timeout(item),
        };
    }

    private static PreparedBuildCommand? PrepareDism(PlanContext context, string path, string name, BuildCommandItem item, bool inline)
    {
        var content = item.Content;
        if (!inline)
        {
            var file = ResolveScript(context, item);
            content = context.Inputs.IsAvailable ? context.Inputs.TryReadText(file) : null;
            if (content is null)
            {
                context.AddOnce(IssueSeverity.Error, CommandIssues.ScriptMissing, $"Liste de commandes DISM illisible : {ShortText.Path(file, 80)}", path, file);
                return null;
            }
        }

        var calls = new List<BuildCommandCall>();
        foreach (var line in Expand(context, content!).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var arguments = DismProgram().Replace(line, string.Empty).Trim();
            if (arguments.Length == 0 || arguments.StartsWith('#') || arguments.StartsWith("::", StringComparison.Ordinal))
            {
                continue;
            }

            var servicing = context.Target is not null && !HasOption(arguments, "Image") && !HasOption(arguments, "Online") && !ImageFileCommands.Any(c => HasOption(arguments, c));
            if (servicing)
            {
                arguments = CommandLine.Option("Image", context.Target!.MountDirectory) + " " + arguments;
            }

            var command = DismCommand.Create(context, arguments, name, servicing);
            calls.Add(new BuildCommandCall(command.FileName, command.Arguments, command.SuccessExitCodes.Union(item.SuccessExitCodes ?? []).ToList()));
        }

        if (calls.Count == 0)
        {
            context.AddOnce(IssueSeverity.Error, CommandIssues.Empty, $"Commande vide : {ShortText.Quote(name, 60)}", path);
            return null;
        }

        return new PreparedBuildCommand(name, calls, Variables(context, item.Stage)) { TimeoutSeconds = Timeout(item) };
    }

    /// <summary>
    /// Jetons des chemins, plus <c>{index}</c>, <c>{edition}</c>, <c>{architecture}</c> et <c>{build}</c> pour une image montée. Une build
    /// inconnue reste à remplacer : le modèle la lit dans l'image (<see cref="Launch"/>).
    /// </summary>
    private static string Expand(PlanContext context, string value)
    {
        if (context.Target is { } target)
        {
            value = value
                .Replace("{index}", target.Index.ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
                .Replace("{edition}", target.Info?.EditionId ?? target.Name ?? string.Empty, StringComparison.OrdinalIgnoreCase)
                .Replace("{architecture}", Architecture(target), StringComparison.OrdinalIgnoreCase);
            if (target.Build is { } build)
            {
                value = value.Replace(BuildToken, build.ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase);
            }
        }

        return context.ExpandTokens(value);
    }

    private static string ResolveScript(PlanContext context, BuildCommandItem item)
    {
        var trimmed = item.Path!.Trim().Trim('"');

        // Pour cmd, un nom sans dossier peut être un programme du PATH (robocopy, reg.exe…) s'il n'existe pas à côté du preset.
        var resolved = FilesPlanner.ResolveInputPath(context, trimmed);
        return item.Kind == BuildCommandKind.Cmd && trimmed.IndexOfAny(['\\', '/', '{']) < 0 && !(context.Inputs.IsAvailable && context.Inputs.FileExists(resolved)) ? trimmed : resolved;
    }

    private static bool CheckScript(PlanContext context, string raw, string file, string path)
    {
        // Un fichier de l'espace de travail peut être créé par la construction ; un nom seul est cherché dans le PATH.
        var produced = WinPath.IsUnder(file, context.Layout.Root) || (context.MediaRoot is { } media && WinPath.IsUnder(file, media));
        if (!WinPath.IsRooted(file) || produced || file.Contains('%') || !context.Inputs.IsAvailable || context.Inputs.FileExists(file))
        {
            return true;
        }

        context.AddOnce(IssueSeverity.Error, CommandIssues.ScriptMissing, $"Script introuvable : {ShortText.Path(raw, 90)}", path, file);
        return false;
    }

    /// <summary>Signale les commandes d'une image que le plan ne monte jamais.</summary>
    private static void WarnUnreachableStages(PlanContext context)
    {
        if (context.Preset.System == PresetSystem.Linux)
        {
            // Le validateur l'a déjà dit : ces moments sont propres aux images Windows.
            return;
        }

        var commands = context.Preset.Commands ?? [];
        for (var i = 0; i < commands.Count; i++)
        {
            if (commands[i] is { Enabled: true, Stage: BuildStage.WinPEMounted or BuildStage.SetupMounted } item && context.MediaRoot is null)
            {
                context.AddOnce(
                    IssueSeverity.Warning,
                    CommandIssues.StageNotReached,
                    $"{ShortText.Quote(string.IsNullOrWhiteSpace(item.Name) ? $"Commande {i + 1}" : item.Name, 50)} ne s'exécutera pas : la source n'a pas de boot.wim.",
                    $"commands[{i}].stage");
            }
        }
    }

    private static List<int> SuccessCodes(BuildCommandItem item) => item.SuccessExitCodes is { Count: > 0 } codes ? codes.Distinct().ToList() : [0];

    private static int Timeout(BuildCommandItem item) => item.TimeoutMinutes <= 0 ? 0 : (int)Math.Min(int.MaxValue / 1000, item.TimeoutMinutes * 60L);

    private static string Architecture(ImageTarget target) => target.Architecture.ToString().ToLowerInvariant();

    private static bool HasOption(string arguments, string name) =>
        Regex.IsMatch(arguments, $@"(^|\s)[/-]{Regex.Escape(name)}(?=$|[\s:])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static bool Ascii(string text) => System.Text.Ascii.IsValid(text);

    [GeneratedRegex("""^("[^"]*dism(\.exe)?"|(\S*\\)?dism(\.exe)?)(?=\s|$)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DismProgram();

    private sealed record CommandPlan(string Title, IReadOnlyList<PlanAction> Actions, IReadOnlyList<PlanAction> Cleanup);
}
