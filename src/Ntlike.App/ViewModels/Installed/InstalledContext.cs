using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Finish;
using Ntlike.App.Services.Source;
using Ntlike.Core.Execution;
using Ntlike.Core.Installed;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.App.ViewModels.Installed;

/// <summary>Ce que partagent les onglets de la page « Windows installé » : le Windows ouvert, l'opération en cours, l'exécution d'un plan.</summary>
public sealed partial class InstalledContext : ObservableObject
{
    private readonly IShellService _shell;
    private readonly IProcessRunner _runner;
    private readonly ImageBrowseService _browse;
    private PlanRun? _observed;

    public InstalledContext(
        ProjectSession session,
        IInstalledHost host,
        BuildService build,
        PlanRunService runs,
        PageOperation operation,
        IDialogService dialogs,
        ActivityLog log,
        IShellService shell,
        IProcessRunner runner,
        ImageBrowseService browse)
    {
        _browse = browse;
        Session = session;
        Host = host;
        Build = build;
        Runs = runs;
        Operation = operation;
        Dialogs = dialogs;
        Log = log;
        _shell = shell;
        _runner = runner;
        session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ProjectSession.Mounted))
            {
                OnPropertyChanged(nameof(Windows));
                NotifyChanged();
            }
        };
        operation.IdleChanged += (_, _) => NotifyChanged();
        runs.PropertyChanged += (_, _) => NotifyChanged();
    }

    public ProjectSession Session { get; }

    public IInstalledHost Host { get; }

    public BuildService Build { get; }

    public PlanRunService Runs { get; }

    public PageOperation Operation { get; }

    public IDialogService Dialogs { get; }

    public ActivityLog Log { get; }

    /// <summary>Windows ouvert, ou null.</summary>
    public InstalledWindows? Windows => Session.Mounted?.Installed;

    /// <summary>Un Windows est ouvert et rien ne travaille.</summary>
    public bool IsReady => Windows is not null && IsIdle;

    /// <summary>Le Windows ouvert est celui de cet ordinateur, et rien ne travaille.</summary>
    public bool IsOnlineReady => Windows is { Online: true } && IsIdle;

    public bool IsIdle => Operation.IsIdle && !Runs.IsRunning;

    /// <summary>Une autre page demande un onglet, donné par son rang.</summary>
    public event EventHandler<int>? TabRequested;

    public void ShowTab(int tab) => TabRequested?.Invoke(this, tab);

    /// <summary>L'état des commandes a pu changer.</summary>
    public event EventHandler? Changed;

    /// <summary>Exécution lancée depuis cette page, ou null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsRestart))]
    [NotifyPropertyChangedFor(nameof(RestartText))]
    [NotifyPropertyChangedFor(nameof(ReportFile))]
    private PlanRun? _run;

    /// <summary>Ordinateur de <see cref="Run"/>.</summary>
    private string _computer = string.Empty;

    public bool NeedsRestart => Run is { IsSimulation: false, Result.RebootRequired: true };

    public string RestartText => NeedsRestart ? $"{_computer} doit redémarrer" : string.Empty;

    public string? ReportFile => Run?.Result?.ReportFile;

    /// <summary>
    /// Simule ou exécute un plan sur le Windows ouvert. L'exécution demande d'abord une confirmation qui nomme l'ordinateur.
    /// </summary>
    /// <returns>Vrai si le plan est allé au bout.</returns>
    public async Task<bool> RunAsync(string title, BuildPlan plan, bool whatIf, string? consequence = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var computer = Windows?.Computer ?? plan.Title;
        if (plan.Issues.FirstOrDefault(i => i.Severity == Core.Validation.IssueSeverity.Error) is { } error)
        {
            Dialogs.ShowError(title, error.Detail is null ? error.Message : $"{error.Message}\n{error.Detail}");
            return false;
        }

        if (plan.Steps.Count == 0)
        {
            Dialogs.ShowInfo(title, $"Rien à faire sur {computer}.");
            return false;
        }

        var disk = _browse.InstalledDisk;
        if (!whatIf && !Dialogs.Confirm(title, string.Join('\n', new[] { $"Modifier {computer} ?", consequence ?? Steps(plan), InstalledConfirmation.EditionChange(plan), disk?.Warning }.Where(t => t is not null)), isDanger: true))
        {
            return false;
        }

        // Un disque virtuel n'est ouvert en écriture que le temps de le modifier.
        var write = !whatIf && disk is not null;
        if (write && !await Operation.RunAsync("Ouverture du disque…", title, (_, token) => _browse.ReopenInstalledAsync(write: true, token)).ConfigureAwait(true))
        {
            return false;
        }

        _computer = computer;
        var running = Runs.RunAsync(plan, new PlanRunOptions { WhatIf = whatIf });
        Observe(Runs.Current);
        var run = await running.ConfigureAwait(true);
        if (write)
        {
            await Operation.RunAsync("Fermeture du disque…", title, (_, token) => _browse.ReopenInstalledAsync(write: false, token)).ConfigureAwait(true);
        }

        OnPropertyChanged(nameof(NeedsRestart));
        OnPropertyChanged(nameof(RestartText));
        OnPropertyChanged(nameof(ReportFile));
        if (!whatIf)
        {
            // Ce que montrent les autres pages a pu changer.
            Session.Contents.Invalidate();
        }

        return run.State is PlanRunState.Succeeded or PlanRunState.SucceededWithWarnings or PlanRunState.CompletedWithErrors;
    }

    /// <summary>Demande de plan pour le Windows ouvert et le preset courant.</summary>
    internal BuildRequest PresetRequest(InstalledRequest? installed = null)
    {
        var windows = Windows!;
        var path = Session.PresetPath is { Length: > 0 } file ? file : null;
        return new BuildRequest
        {
            SourcePath = windows.Root,
            WorkspaceRoot = Build.Layout.Root,
            Indexes = [1],
            KnownImages = [windows.ToImageInfo()],
            PresetDirectory = path is null ? null : WinPath.GetDirectoryName(path),
            PresetFile = path,
            Installed = installed,
        };
    }

    /// <summary>Écrit un fichier choisi par l'utilisateur ; un échec est affiché.</summary>
    internal bool WriteFile(string title, string path, string content)
    {
        try
        {
            // Windows PowerShell 5.1 ne lit les accents d'un script qu'avec la marque UTF-8.
            File.WriteAllText(path, content, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: !path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)));
            Log.Success($"{title} : {path}");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Dialogs.ShowError(title, ex.Message);
            return false;
        }
    }

    [RelayCommand]
    private void CancelRun()
    {
        if (Runs.IsRunning && (Run is { IsSimulation: true } || Dialogs.Confirm("Annuler", $"Arrêter ?\nCe qui est déjà fait sur {_computer} reste fait.", isDanger: true)))
        {
            Runs.Cancel();
        }
    }

    [RelayCommand]
    private void OpenFile(string? path)
    {
        if (path is { Length: > 0 })
        {
            Shell(() => _shell.OpenFile(path));
        }
    }

    /// <summary>Redémarre cet ordinateur, après confirmation.</summary>
    [RelayCommand]
    private async Task RestartAsync()
    {
        if (!Dialogs.Confirm("Redémarrer", $"Redémarrer {_computer} maintenant ?\nLe travail non enregistré sera perdu.", isDanger: true))
        {
            return;
        }

        var result = await _runner.RunAsync(new ProcessRequest(HostTools.Find("shutdown.exe"), "/r /t 5")).ConfigureAwait(true);
        if (result.ExitCode != 0)
        {
            Dialogs.ShowError("Redémarrer", $"Windows a refusé (code {result.ExitCode}).");
        }
    }

    private void Shell(Action action)
    {
        try
        {
            action();
        }
        catch (InvalidOperationException ex)
        {
            Dialogs.ShowError("Ouvrir", ex.Message);
        }
    }

    private void Observe(PlanRun? run)
    {
        if (_observed is not null)
        {
            _observed.PropertyChanged -= OnRunChanged;
        }

        (_observed, Run) = (run, run);
        if (run is not null)
        {
            run.PropertyChanged += OnRunChanged;
        }
    }

    private void OnRunChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlanRun.State))
        {
            OnPropertyChanged(nameof(NeedsRestart));
            OnPropertyChanged(nameof(ReportFile));
        }
    }

    private void NotifyChanged()
    {
        OnPropertyChanged(nameof(IsIdle));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static string Steps(BuildPlan plan)
    {
        const int shown = 12;
        var titles = plan.Steps.Select(s => "– " + s.Title).ToList();
        return string.Join('\n', titles.Count <= shown ? titles : [.. titles.Take(shown), $"– et {titles.Count - shown} autres"]);
    }
}
