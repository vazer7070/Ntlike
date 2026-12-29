using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Ntlike.App.Services.Downloads;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Installed;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Serialization;
using Ntlike.Core.Trials;
using Ntlike.Core.Utilities;

namespace Ntlike.App.Services.Finish;

/// <summary>Services de la page « Essai ».</summary>
[AppServiceModule]
public static class TrialServiceModule
{
    public static void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<ITrialDiskReader, TrialDiskReader>();
        services.TryAddSingleton<HyperVTrialHost>();
        services.TryAddSingleton<QemuTrialHost>();
        services.TryAddSingleton<ITrialHost>(sp => OperatingSystem.IsWindows() ? sp.GetRequiredService<HyperVTrialHost>() : sp.GetRequiredService<QemuTrialHost>());
        services.TryAddSingleton<TrialStore>();
        services.TryAddSingleton<TrialRunner>();
        services.TryAddSingleton<TrialService>();
    }
}

/// <summary>Image et compte choisis pour un essai ; ils ne sont pas dans le preset.</summary>
/// <param name="Image">Image ; vide pour un démarrage par le réseau.</param>
/// <param name="Index">Édition d'un .wim, ou d'une ISO sans fichier de réponses ; null = celle du preset.</param>
/// <param name="User">Compte d'administrateur de la machine, ou null.</param>
/// <param name="Password">Son mot de passe.</param>
public sealed record TrialChoice(string Image, int? Index = null, string? User = null, string? Password = null)
{
    public override string ToString() => Image;
}

/// <summary>Essais d'images : prévus d'après le preset de la session, faits un par un, relus dans l'espace de travail.</summary>
public sealed class TrialService
{
    private readonly ProjectSession _session;
    private readonly BuildService _build;
    private readonly ISecretResolver _secrets;
    private readonly IPlanInputs _inputs;
    private readonly ITrialHost _host;
    private readonly TrialRunner _runner;
    private readonly TrialStore _store;
    private readonly ISleepBlocker _sleep;
    private readonly IDialogService _dialogs;
    private CancellationTokenSource? _closing;
    private Task _running = Task.CompletedTask;

    public TrialService(ProjectSession session, BuildService build, ISecretResolver secrets, IPlanInputs inputs, ITrialHost host, TrialRunner runner, TrialStore store, ISleepBlocker sleep, IDialogService dialogs, AppLifetime lifetime)
    {
        ArgumentNullException.ThrowIfNull(lifetime);
        (_session, _build, _secrets, _inputs, _host, _runner, _store, _sleep, _dialogs) = (session, build, secrets, inputs, host, runner, store, sleep, dialogs);
        lifetime.AddCloseGuard(ConfirmClose);
        lifetime.AddShutdownTask("Fin de l'essai en cours", token => _running.WaitAsync(token));
    }

    /// <summary>Un essai a été fait ou effacé.</summary>
    public event EventHandler? Changed;

    /// <summary>Image qu'une autre page propose d'essayer ; la page « Essai » la prend quand elle s'ouvre.</summary>
    public string? Suggested { get; set; }

    public WorkspaceLayout Layout => _build.Layout;

    public TrialEngine Engine => _host.Engine;

    public Task<TrialHostStatus> ReadStatusAsync(CancellationToken cancellationToken = default) => Task.Run(() => _host.ReadStatusAsync(Layout, cancellationToken), cancellationToken);

    /// <summary>Active Hyper-V ; vrai si l'ordinateur doit redémarrer.</summary>
    public Task<bool> EnableAsync(Action<string> output, CancellationToken cancellationToken) => Task.Run(() => _host.EnableAsync(Layout, output, cancellationToken), cancellationToken);

    /// <summary>Images des constructions de l'espace de travail, la plus récente d'abord, et celle de la dernière construction de ce preset.</summary>
    public Task<(IReadOnlyList<string> Images, string? Last)> ReadImagesAsync()
    {
        var (root, name, file) = (Layout.Root, _session.Preset.Name, _session.PresetPath);
        return Task.Run<(IReadOnlyList<string>, string?)>(() =>
        {
            var journals = _build.Journals.List(root);
            return ([.. journals.Select(TrialSource.Of).OfType<TrialSource>().Select(s => s.Path).Distinct(StringComparer.OrdinalIgnoreCase)], TrialSource.Last(journals, name, string.IsNullOrEmpty(file) ? null : file)?.Path);
        });
    }

    /// <summary>Prévoit l'essai, d'après une copie du preset : il peut être modifié pendant ce temps.</summary>
    public Task<TrialPlan> PlanAsync(TrialChoice choice, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(choice);
        var preset = PresetSerializer.Load(PresetSerializer.Save(_session.Preset)).Preset;
        var layout = Layout;
        var file = string.IsNullOrEmpty(_session.PresetPath) ? null : _session.PresetPath;
        var directory = _session.PresetPath is { Length: > 0 } path ? WinPath.GetDirectoryName(path) : null;
        return Task.Run(
            () => TrialPlanner.Create(
                new TrialRequest
                {
                    Image = choice.Image,
                    Index = choice.Index,
                    Build = choice.Image.Length == 0 ? TrialSource.LastBuild(_build.Journals.List(layout.Root), preset.Name, file) : TrialSource.BuildOf(_build.Journals.List(layout.Root), choice.Image),
                    Preset = preset,
                    PresetDirectory = directory,
                    Engine = _host.Engine,
                    User = string.IsNullOrWhiteSpace(choice.User) ? null : choice.User,
                    Password = string.IsNullOrWhiteSpace(choice.User) || string.IsNullOrEmpty(choice.Password) ? null : SecretValue.FromPlain(choice.Password),
                    Layout = layout,
                },
                _inputs),
            cancellationToken);
    }

    /// <summary>Fait l'essai. À appeler sur le fil de l'interface, où les mots de passe à saisir sont demandés.</summary>
    public async Task<StoredTrial?> RunAsync(TrialPlan plan, Action<TrialProgress> progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var secrets = plan.Resolve(_secrets);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var closing = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        (_closing, _running) = (closing, finished.Task);
        try
        {
            using (_sleep.Begin())
            {
                var report = await Task.Run(() => _runner.RunAsync(plan, secrets, _inputs, progress, closing.Token), CancellationToken.None).ConfigureAwait(true);
                return await Task.Run(() => _store.Find(report.Id, plan.Request.Layout), CancellationToken.None).ConfigureAwait(true);
            }
        }
        finally
        {
            _closing = null;
            finished.SetResult();
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    public Task<IReadOnlyList<StoredTrial>> ListAsync()
    {
        var layout = Layout;
        return Task.Run(() => _store.List(layout));
    }

    public string Page(StoredTrial trial) => _store.Page(trial);

    public async Task DeleteAsync(StoredTrial trial)
    {
        await Task.Run(() => _store.Delete(trial)).ConfigureAwait(true);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Machines gardées, ou restées d'un essai coupé.</summary>
    public Task<IReadOnlyList<TrialLeftover>> FindMachinesAsync() => Task.Run(() => _host.FindAsync(Layout));

    public Task RemoveMachineAsync(TrialLeftover machine, CancellationToken cancellationToken) => Task.Run(() => _runner.RemoveAsync(machine, Layout, cancellationToken), cancellationToken);

    /// <summary>Un essai arrêté efface sa machine avant que NTLike se ferme.</summary>
    private bool ConfirmClose()
    {
        if (_closing is not { } closing)
        {
            return true;
        }

        if (!_dialogs.Confirm("Quitter", "Un essai est en cours. L'arrêter et effacer sa machine ?", isDanger: true))
        {
            return false;
        }

        closing.Cancel();
        return true;
    }
}
