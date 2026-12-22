using Ntlike.App.Services.Integrate;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.App.Services.PostSetup;

/// <summary>Chemin fourni à une commande de construction.</summary>
/// <param name="Token">Jeton remplacé dans le texte et les arguments (<c>{mount}</c>).</param>
/// <param name="Variable">Variable d'environnement (<c>NTLIKE_MOUNT</c>).</param>
public sealed record CommandVariable(string Token, string Variable, string Label)
{
    public static readonly CommandVariable Mount = new("{mount}", "NTLIKE_MOUNT", "Image montée");

    public static IReadOnlyList<CommandVariable> All { get; } =
    [
        Mount,
        new("{media}", "NTLIKE_MEDIA", "Support"),
        new("{workspace}", "NTLIKE_WORKSPACE", "Espace de travail"),
        new("{output}", "NTLIKE_OUTPUT", "Dossier de sortie"),
        new("{temp}", "NTLIKE_TEMP", "Fichiers temporaires"),
        new("{preset}", "NTLIKE_PRESET", "Dossier du preset"),
    ];

    /// <summary>Écriture à insérer dans une commande de ce type.</summary>
    public string For(BuildCommandKind kind) => kind switch
    {
        BuildCommandKind.PowerShell => "$env:" + Variable,
        BuildCommandKind.Cmd => "%" + Variable + "%",
        _ => Token,
    };
}

/// <summary>
/// Essai d'une commande de construction, tout de suite, avec les chemins de la session : support ouvert et image montée par
/// l'interface. Rien n'est écrit dans le journal, qui pourrait recevoir un secret affiché par la commande.
/// </summary>
public sealed class CommandTester
{
    /// <summary>Mêmes options que le moteur d'exécution.</summary>
    private const string PowerShellArguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File";

    private readonly ProjectSession _session;
    private readonly BuildService _build;
    private readonly IProcessRunner _processes;
    private readonly IFileSystem _files;
    private readonly IHostEnvironment _host;

    public CommandTester(ProjectSession session, BuildService build, IProcessRunner processes, IFileSystem files, IHostEnvironment host)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _build = build ?? throw new ArgumentNullException(nameof(build));
        _processes = processes ?? throw new ArgumentNullException(nameof(processes));
        _files = files ?? throw new ArgumentNullException(nameof(files));
        _host = host ?? throw new ArgumentNullException(nameof(host));
    }

    /// <summary>Image attendue par un moment de la construction ; null si aucune n'est montée.</summary>
    public static ImageTargetKind? TargetOf(BuildStage stage) => stage switch
    {
        BuildStage.ImageMounted or BuildStage.RegistryLoaded or BuildStage.BeforeUnmount => ImageTargetKind.Install,
        BuildStage.WinREMounted => ImageTargetKind.WinRE,
        BuildStage.WinPEMounted => ImageTargetKind.BootWinPE,
        BuildStage.SetupMounted => ImageTargetKind.BootSetup,
        _ => null,
    };

    /// <summary>Ce qui empêche l'essai maintenant, ou null.</summary>
    public string? WhyUnavailable(BuildCommandItem command)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (string.IsNullOrWhiteSpace(command.Content) && string.IsNullOrWhiteSpace(command.Path))
        {
            return "Commande vide.";
        }

        if (!_host.IsWindows)
        {
            return "Windows est nécessaire.";
        }

        if (command.Stage == BuildStage.RegistryLoaded)
        {
            return "Le registre de l'image n'est chargé que pendant la construction.";
        }

        return TargetOf(command.Stage) is { } target && UsesMount(command) && !IsMounted(target)
            ? "Montez d'abord cette image depuis la page Source."
            : null;
    }

    /// <summary>Exécute la commande ; chaque ligne de sa sortie est transmise dès qu'elle est écrite.</summary>
    /// <returns>Résultat du dernier processus lancé.</returns>
    /// <exception cref="InvalidOperationException">Programme impossible à démarrer.</exception>
    public async Task<ProcessResult> RunAsync(BuildCommandItem command, Action<string> output, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(output);
        var values = Values(command);
        var folder = WinPath.Combine(_build.Layout.TempDirectory, "Essai-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            if (command.Kind == BuildCommandKind.Dism)
            {
                return await RunDismAsync(command, values, output, cancellationToken);
            }

            var script = string.IsNullOrWhiteSpace(command.Content) ? ResolvePath(command.Path!, values) : WriteScript(command, folder, values);
            var arguments = string.IsNullOrWhiteSpace(command.Content) && !string.IsNullOrWhiteSpace(command.Arguments)
                ? " " + Expand(command.Arguments.Trim(), values)
                : string.Empty;
            var request = command.Kind == BuildCommandKind.Cmd
                ? new ProcessRequest("cmd.exe", $"/d /s /c \"{CommandLine.QuoteAlways(script)}{arguments}\"")
                : new ProcessRequest(_build.Tools.PowerShellPath, $"{PowerShellArguments} {CommandLine.QuoteAlways(script)}{arguments}");
            return await _processes.RunAsync(Complete(request, command, values), output, cancellationToken);
        }
        finally
        {
            DeleteFolder(folder);
        }
    }

    /// <summary>Une ligne = un appel ; le premier échec arrête l'essai.</summary>
    private async Task<ProcessResult> RunDismAsync(BuildCommandItem command, IReadOnlyList<(CommandVariable Variable, string Value)> values, Action<string> output, CancellationToken cancellationToken)
    {
        var text = string.IsNullOrWhiteSpace(command.Content) ? _files.ReadAllText(ResolvePath(command.Path!, values)) : command.Content;
        var image = TargetOf(command.Stage) is not null && _session.Mounted is { } mounted ? "/Image:" + CommandLine.QuoteAlways(mounted.MountDirectory) + " " : string.Empty;
        var result = new ProcessResult(0, string.Empty, string.Empty, TimeSpan.Zero);
        foreach (var line in text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var arguments = Expand(line, values);
            var prefix = arguments.Contains("/Image:", StringComparison.OrdinalIgnoreCase) || arguments.Contains("/Online", StringComparison.OrdinalIgnoreCase) ? string.Empty : image;
            var request = new ProcessRequest(_build.Tools.DismPath, prefix + arguments) { OutputKind = ProcessOutputKind.Dism };
            result = await _processes.RunAsync(Complete(request, command, values), output, cancellationToken);
            if (result.ExitCode != 0)
            {
                break;
            }
        }

        return result;
    }

    private ProcessRequest Complete(ProcessRequest request, BuildCommandItem command, IReadOnlyList<(CommandVariable Variable, string Value)> values) => request with
    {
        Timeout = command.TimeoutMinutes > 0 ? TimeSpan.FromMinutes(command.TimeoutMinutes) : null,
        Environment = values.ToDictionary(v => v.Variable.Variable, v => v.Value),
    };

    private string WriteScript(BuildCommandItem command, string folder, IReadOnlyList<(CommandVariable Variable, string Value)> values)
    {
        var content = Expand(command.Content!, values).ReplaceLineEndings("\r\n");
        _files.CreateDirectory(folder);
        if (command.Kind == BuildCommandKind.PowerShell)
        {
            var path = WinPath.Combine(folder, "commande.ps1");
            _files.WriteAllText(path, content, TextFileEncoding.Utf8Bom);
            return path;
        }

        // cmd.exe lit la page de codes de la console : UTF-8 seulement si le texte n'est pas ASCII.
        var ascii = content.All(char.IsAscii);
        var script = WinPath.Combine(folder, "commande.cmd");
        _files.WriteAllText(script, ascii ? content : "@chcp 65001 >nul\r\n" + content, ascii ? TextFileEncoding.Ascii : TextFileEncoding.Utf8);
        return script;
    }

    private void DeleteFolder(string folder)
    {
        try
        {
            if (_files.DirectoryExists(folder))
            {
                _files.Delete(folder, recurse: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Dossier temporaire de l'espace de travail : vidé avec lui.
        }
    }

    private static bool UsesMount(BuildCommandItem command) =>
        command.Kind == BuildCommandKind.Dism
        || new[] { command.Content, command.Path, command.Arguments }.Any(t =>
            t is not null && (t.Contains(CommandVariable.Mount.Token, StringComparison.OrdinalIgnoreCase) || t.Contains(CommandVariable.Mount.Variable, StringComparison.OrdinalIgnoreCase)));

    private bool IsMounted(ImageTargetKind target)
    {
        if (_session.Mounted is not { } mounted)
        {
            return false;
        }

        var file = WinPath.GetFileName(mounted.ImageFile);
        var isBoot = file.Equals("boot.wim", StringComparison.OrdinalIgnoreCase);
        var isRecovery = file.Equals("winre.wim", StringComparison.OrdinalIgnoreCase);
        return target switch
        {
            ImageTargetKind.BootWinPE => isBoot && mounted.Index == 1,
            ImageTargetKind.BootSetup => isBoot && mounted.Index == 2,
            ImageTargetKind.WinRE => isRecovery,
            _ => !isBoot && !isRecovery,
        };
    }

    private List<(CommandVariable Variable, string Value)> Values(BuildCommandItem command)
    {
        var layout = _build.Layout;
        var values = new List<(CommandVariable, string)>();
        foreach (var variable in CommandVariable.All)
        {
            var value = variable.Variable switch
            {
                "NTLIKE_MOUNT" => TargetOf(command.Stage) is null ? null : _session.Mounted?.MountDirectory,
                "NTLIKE_MEDIA" => string.IsNullOrWhiteSpace(_session.MediaRoot) ? layout.MediaDirectory : _session.MediaRoot,
                "NTLIKE_WORKSPACE" => layout.Root,
                "NTLIKE_OUTPUT" => layout.OutputDirectory,
                "NTLIKE_TEMP" => layout.TempDirectory,
                _ => IntegrationPaths.FromSession(_session).PresetDirectory ?? layout.Root,
            };
            if (value is not null)
            {
                values.Add((variable, value));
            }
        }

        return values;
    }

    private static string Expand(string text, IReadOnlyList<(CommandVariable Variable, string Value)> values) =>
        values.Aggregate(text, (current, v) => current.Replace(v.Variable.Token, v.Value, StringComparison.OrdinalIgnoreCase));

    private static string ResolvePath(string path, IReadOnlyList<(CommandVariable Variable, string Value)> values)
    {
        var expanded = WinPath.Normalize(Expand(IntegrationPaths.Clean(path), values));
        return WinPath.IsRooted(expanded) ? expanded : WinPath.Combine(values.First(v => v.Variable.Variable == "NTLIKE_PRESET").Value, expanded);
    }
}
