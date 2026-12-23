using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Services;
using Ntlike.App.Services.Finish;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Tests.Shared;

namespace Ntlike.App.Tests.ViewModels.Finish;

/// <summary>Hôte de test des pages « Finaliser » : ordinateur Windows élevé, aucun processus ni fichier réel.</summary>
internal sealed class FinishHost : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "ntlike-finish-" + Guid.NewGuid().ToString("N"));

    public FinishHost(Action<IServiceCollection>? configure = null, bool useQueue = false)
    {
        Directory.CreateDirectory(_folder);
        Host = new TestHost(services =>
        {
            services.AddSingleton<IProcessRunner>(Runner);
            services.AddSingleton<IFileSystem>(Files);
            services.AddSingleton<IDismService>(Dism);
            services.AddSingleton<IHostEnvironment>(Environment);
            services.AddSingleton<IShellService>(Shell);
            services.AddSingleton<IFreeSpaceProbe>(Space);
            services.AddSingleton<IPlanInputs>(NoPlanInputs.Instance);
            if (useQueue)
            {
                services.AddSingleton<IUiDispatcher>(Queue);
            }

            configure?.Invoke(services);
        });

        // Le journal d'exécution est écrit pour de vrai : l'espace de travail doit être un dossier temporaire.
        Host.Session.Settings.WorkspaceRoot = _folder;
    }

    public TestHost Host { get; }

    public GateProcessRunner Runner { get; } = new();

    public FakeFileSystem Files { get; } = new();

    public FakeDismService Dism { get; } = new();

    public FakeHostEnvironment Environment { get; } = new();

    public FakeShell Shell { get; } = new();

    public FakeFreeSpace Space { get; } = new();

    public QueueDispatcher Queue { get; } = new();

    public ProjectSession Session => Host.Session;

    public FakeDialogService Dialogs => Host.Dialogs;

    public string Workspace => _folder;

    public T Get<T>()
        where T : notnull => Host.Get<T>();

    /// <summary>Messages de ce type envoyés à partir de maintenant.</summary>
    public List<T> Capture<T>()
        where T : class
    {
        var messages = new List<T>();
        Host.Messenger.Register<List<T>, T>(messages, static (list, message) => list.Add(message));
        return messages;
    }

    /// <summary>Source ISO dont les éditions sont connues (1 Famille, 2 Professionnel, 3 Éducation).</summary>
    public void OpenSource(string path = @"D:\ISO\Win11.iso", params int[] selected)
    {
        Session.SourcePath = path;
        foreach (var (index, name) in new[] { (1, "Windows 11 Famille"), (2, "Windows 11 Professionnel"), (3, "Windows 11 Éducation") })
        {
            Session.Editions.Add(new WimImageInfo { Index = index, Name = name, Description = name, Build = 26100, Architecture = ImageArchitecture.Amd64 });
        }

        foreach (var index in selected)
        {
            Session.SelectedIndexes.Add(index);
        }
    }

    public void Dispose()
    {
        // Hors de Windows, « \ » n'est pas un séparateur : les journaux ne sont pas dans le dossier temporaire.
        var logs = Get<PlanRunService>().History.Select(h => h.LogFile).OfType<string>().ToList();
        Host.Dispose();
        foreach (var log in logs.Where(File.Exists))
        {
            File.Delete(log);
        }

        TestFolder.Delete(_folder);
    }
}

internal sealed class FakeHostEnvironment : IHostEnvironment
{
    public bool IsWindows { get; set; } = true;

    public bool IsElevated { get; set; } = true;

    public string OsDescription => "Test";

    public Architecture OsArchitecture => Architecture.X64;
}

internal sealed class FakeFreeSpace : IFreeSpaceProbe
{
    public long? FreeBytes { get; set; }

    public long? GetFreeBytes(string path) => FreeBytes;
}

internal sealed class FakeShell : IShellService
{
    public List<string> Opened { get; } = new();

    public string? Error { get; set; }

    public void OpenFolder(string path) => Open("dossier " + path);

    public void ShowInFolder(string filePath) => Open("fichier " + filePath);

    public void OpenFile(string path) => Open("ouvrir " + path);

    public void OpenUrl(string url) => Open("url " + url);

    private void Open(string what)
    {
        if (Error is { } error)
        {
            throw new InvalidOperationException(error);
        }

        Opened.Add(what);
    }
}

/// <summary>
/// Lanceur de processus dont les commandes peuvent attendre le test : <see cref="Hold"/> bloque les commandes dont les
/// arguments contiennent un texte jusqu'à <see cref="Gate.Release"/> (ou l'annulation, comme un vrai processus arrêté).
/// </summary>
internal sealed class GateProcessRunner : IProcessRunner
{
    private readonly List<Gate> _gates = new();
    private readonly List<(string Text, int ExitCode, string[] Lines)> _answers = new();

    public ConcurrentQueue<string> Commands { get; } = new();

    public Gate Hold(string argumentText)
    {
        var gate = new Gate(argumentText);
        _gates.Add(gate);
        return gate;
    }

    public void Answer(string argumentText, int exitCode, params string[] lines) => _answers.Add((argumentText, exitCode, lines));

    /// <summary>Toutes les commandes réussissent de nouveau.</summary>
    public void ClearAnswers() => _answers.Clear();

    public async Task<ProcessResult> RunAsync(ProcessRequest request, Action<string>? outputLine = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Commands.Enqueue(request.Arguments);
        if (_gates.FirstOrDefault(g => request.Arguments.Contains(g.Text, StringComparison.Ordinal)) is { } gate)
        {
            await gate.PassAsync(cancellationToken);
        }

        var answer = _answers.FirstOrDefault(a => request.Arguments.Contains(a.Text, StringComparison.Ordinal));
        foreach (var line in answer.Lines ?? [])
        {
            outputLine?.Invoke(line);
        }

        return new ProcessResult(answer.ExitCode, string.Empty, string.Empty, TimeSpan.FromMilliseconds(1));
    }
}

internal sealed class Gate(string text)
{
    private readonly TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public string Text { get; } = text;

    /// <summary>La commande a démarré.</summary>
    public Task Reached => _reached.Task.WaitAsync(TimeSpan.FromSeconds(30));

    /// <summary>La commande a été interrompue par l'annulation.</summary>
    public bool WasKilled { get; private set; }

    public void Release() => _released.TrySetResult();

    public async Task PassAsync(CancellationToken cancellationToken)
    {
        _reached.TrySetResult();
        try
        {
            await _released.Task.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            WasKilled = true;
            throw;
        }
    }
}

/// <summary>Répartiteur dont la file est vidée par le test, comme le ferait le thread de l'interface.</summary>
internal sealed class QueueDispatcher : IUiDispatcher
{
    private readonly ConcurrentQueue<Action> _queue = new();
    private readonly SemaphoreSlim _available = new(0);

    public int Pending => _queue.Count;

    public bool CheckAccess() => false;

    public void Post(Action action)
    {
        _queue.Enqueue(action);
        _available.Release();
    }

    public Task InvokeAsync(Action action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(() =>
        {
            action();
            done.SetResult();
        });
        return done.Task;
    }

    /// <summary>Traite les messages jusqu'à la fin de la tâche.</summary>
    public async Task PumpUntilAsync(Task task)
    {
        while (!task.IsCompleted)
        {
            await Task.WhenAny(task, _available.WaitAsync(TimeSpan.FromSeconds(30)));
            Drain();
        }

        Drain();
        await task;
    }

    public void Drain()
    {
        while (_queue.TryDequeue(out var action))
        {
            action();
        }
    }
}

/// <summary>Plans de quelques étapes, sans passer par les planificateurs.</summary>
internal static class SamplePlans
{
    public const string Target = "install.wim #5";

    /// <summary>Montage (portée), modification, démontage, export : la forme d'un vrai plan.</summary>
    public static BuildPlan Edition(string workspace, params PlanStep[] insideMount) => new()
    {
        Title = "NTLike — Poste standard",
        PresetName = "Poste standard",
        Layout = new WorkspaceLayout(workspace),
        Steps =
        [
            Step("prepare", "Préparation", Dism("/Cleanup-Mountpoints")),
            new PlanStep
            {
                Id = "mount",
                Title = "Montage de l'édition",
                Phase = PlanPhase.Mount,
                TargetLabel = Target,
                IsLongRunning = true,
                Actions = [Dism(@"/Mount-Image /ImageFile:install.wim /Index:5 /MountDir:C:\M")],
                OpensScope = new ScopeOpen("install", [Dism(@"/Unmount-Image /MountDir:C:\M /Discard")]),
            },
            .. insideMount,
            new PlanStep
            {
                Id = "unmount",
                Title = "Enregistrement et démontage",
                Phase = PlanPhase.Unmount,
                TargetLabel = Target,
                Actions = [Dism(@"/Unmount-Image /MountDir:C:\M /Commit")],
                ClosesScope = new ScopeClose("install"),
            },
            Step("export", "Reconstruction", Dism("/Export-Image")),
        ],
    };

    public static PlanStep Step(string id, string title, params PlanAction[] actions) =>
        new() { Id = id, Title = title, Phase = PlanPhase.RemoveComponents, Actions = [.. actions] };

    public static RunProcessAction Dism(string arguments) =>
        new("dism.exe", arguments) { OutputKind = ProcessOutputKind.Dism, Description = "DISM " + arguments.Split(' ')[0] };
}
