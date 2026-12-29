using Ntlike.App.Services.Integrate;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Commands;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.App.Services.PostSetup;

/// <summary>Résultat d'un essai.</summary>
/// <param name="Succeeded">Le code de sortie fait partie des codes de réussite de la commande.</param>
public sealed record CommandTestResult(bool Succeeded, int ExitCode, bool TimedOut);

/// <summary>
/// Essai d'une commande de construction, tout de suite, telle que <see cref="BuildCommandPlanner"/> la prépare, avec les chemins
/// de la session : support ouvert et image montée par l'interface. Rien n'est écrit dans le journal, qui pourrait recevoir un
/// secret affiché par la commande.
/// </summary>
public sealed class CommandTester
{
    /// <summary>Jetons et variables qui n'existent que pour une image montée.</summary>
    private static readonly string[] ImageNames =
        ["{mount}", "{index}", "{edition}", "{architecture}", "{build}", "NTLIKE_MOUNT", "NTLIKE_INDEX", "NTLIKE_EDITION", "NTLIKE_ARCHITECTURE", "NTLIKE_BUILD", "NTLIKE_IMAGE_FILE"];

    private readonly ProjectSession _session;
    private readonly BuildService _build;
    private readonly IProcessRunner _processes;
    private readonly IFileSystem _files;
    private readonly IHostEnvironment _host;
    private readonly IPlanInputs _inputs;

    public CommandTester(ProjectSession session, BuildService build, IProcessRunner processes, IFileSystem files, IHostEnvironment host, IPlanInputs inputs)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _build = build ?? throw new ArgumentNullException(nameof(build));
        _processes = processes ?? throw new ArgumentNullException(nameof(processes));
        _files = files ?? throw new ArgumentNullException(nameof(files));
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _inputs = inputs ?? throw new ArgumentNullException(nameof(inputs));
    }

    /// <summary>
    /// Ce que la construction fournit à une commande, dans l'écriture de son type : variables d'environnement, ou jetons pour DISM.
    /// </summary>
    public static IReadOnlyList<Choice<string>> VariablesOf(BuildCommandKind kind, BuildStage stage)
    {
        if (kind == BuildCommandKind.Dism)
        {
            return BuildCommandPlanner.Tokens(stage).Select(t => new Choice<string>(t, PostSetupText.VariableLabel(t.Trim('{', '}')))).ToList();
        }

        var layout = new WorkspaceLayout(@"C:\NTLike");
        var context = new PlanContext(new Preset(), new BuildRequest { SourcePath = layout.MediaDirectory, WorkspaceRoot = layout.Root, Indexes = [1] }, layout, SecretResolver.Basic);
        if (TargetOf(stage) is { } target)
        {
            // Toutes les variables d'une image, quelles que soient leurs valeurs.
            var info = new WimImageInfo { Index = 1, Name = "Windows", EditionId = "Professional", Architecture = ImageArchitecture.Amd64, Build = 26200 };
            context.Target = CreateTarget(target, context.InstallImagePath, 1, layout.MountDirectoryFor(target), info);
        }

        return BuildCommandPlanner.Variables(context, stage)
            .Select(v => new Choice<string>(kind == BuildCommandKind.Cmd ? $"%{v.Key}%" : "$env:" + v.Key, PostSetupText.VariableLabel(v.Key["NTLIKE_".Length..])))
            .ToList();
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
    /// <returns>Résultat du dernier programme lancé : le premier échec arrête l'essai.</returns>
    /// <exception cref="InvalidOperationException">Commande impossible à préparer, ou programme impossible à démarrer.</exception>
    public async Task<CommandTestResult> RunAsync(BuildCommandItem command, Action<string> output, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(output);
        var context = CreateContext(command);
        var prepared = await Task.Run(() => BuildCommandPlanner.Prepare(context, command), cancellationToken);
        if (prepared is null)
        {
            throw new InvalidOperationException(context.Issues.FirstOrDefault(i => i.Severity == IssueSeverity.Error)?.Message ?? "commande inutilisable.");
        }

        try
        {
            if (prepared.Script is { } script)
            {
                _files.CreateDirectory(WinPath.GetDirectoryName(script.Path)!);
                _files.WriteAllText(script.Path, script.Content, script.Encoding);
            }

            var last = new CommandTestResult(true, 0, false);
            foreach (var call in prepared.Calls)
            {
                var request = new ProcessRequest(call.Program, call.Arguments)
                {
                    WorkingDirectory = prepared.WorkingDirectory is { } folder && _files.DirectoryExists(folder) ? folder : null,
                    Timeout = prepared.TimeoutSeconds > 0 ? TimeSpan.FromSeconds(prepared.TimeoutSeconds) : null,
                    Environment = prepared.Variables.ToDictionary(v => v.Key, v => v.Value),
                    OutputKind = command.Kind == BuildCommandKind.Dism ? ProcessOutputKind.Dism : default,
                };
                var result = await _processes.RunAsync(request, output, cancellationToken);
                last = new CommandTestResult(!result.TimedOut && call.SuccessExitCodes.Contains(result.ExitCode), result.ExitCode, result.TimedOut);
                if (!last.Succeeded)
                {
                    break;
                }
            }

            return last;
        }
        finally
        {
            if (prepared.Script is { } written)
            {
                DeleteScript(written.Path);
            }
        }
    }

    /// <summary>Chemins de la session, et image montée si la commande s'exécute à un moment où il y en a une.</summary>
    private PlanContext CreateContext(BuildCommandItem command)
    {
        var layout = _build.Layout;
        var media = string.IsNullOrWhiteSpace(_session.MediaRoot) ? layout.MediaDirectory : _session.MediaRoot;
        var request = new BuildRequest
        {
            SourcePath = media,
            WorkspaceRoot = layout.Root,
            PresetDirectory = IntegrationPaths.FromSession(_session).PresetDirectory,
            Indexes = [_session.Mounted?.Index ?? _session.SelectedEdition?.Index ?? 1],
        };
        var preset = new Preset();
        preset.Commands.Add(command);
        var context = new PlanContext(preset, request, layout, SecretResolver.Basic, _build.Tools, _inputs) { MediaRoot = media };
        if (TargetOf(command.Stage) is { } kind && _session.Mounted is { } mounted && IsMounted(kind))
        {
            context.Target = CreateTarget(kind, mounted.ImageFile, mounted.Index, mounted.MountDirectory, mounted.Info);
        }

        return context;
    }

    private static ImageTarget CreateTarget(ImageTargetKind kind, string imageFile, int index, string mountDirectory, WimImageInfo? info) => new()
    {
        Kind = kind,
        ImageFile = imageFile,
        Index = index,
        MountDirectory = mountDirectory,
        Name = info?.Name,
        Info = info,
        Architecture = info?.Architecture is { } known && known != ImageArchitecture.Unknown ? known : ImageArchitecture.Amd64,
        Build = info?.Build,
        AlreadyMounted = true,
    };

    private void DeleteScript(string path)
    {
        try
        {
            if (_files.FileExists(path))
            {
                _files.Delete(path, recurse: false);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Dossier temporaire de l'espace de travail : vidé avec lui.
        }
    }

    private static bool UsesMount(BuildCommandItem command) =>
        command.Kind == BuildCommandKind.Dism
        || new[] { command.Content, command.Path, command.Arguments }.Any(t => t is not null && ImageNames.Any(n => t.Contains(n, StringComparison.OrdinalIgnoreCase)));

    private bool IsMounted(ImageTargetKind target)
    {
        // Un Windows installé n'est pas une image : une commande de construction n'y est jamais essayée.
        if (_session.Mounted is not { Installed: null } mounted)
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
}
