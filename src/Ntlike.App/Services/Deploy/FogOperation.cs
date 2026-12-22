using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Ntlike.App.Services.Deploy;

/// <summary>Avancement d'une opération : texte de l'étape et pourcentage s'il est connu.</summary>
public sealed record FogProgress(string Text, double? Percent = null);

/// <summary>
/// Opération d'une section des pages « FOG » et « PXE » : progression, annulation, erreur d'une ligne et son détail. Elle
/// n'occupe que sa section, le reste de l'application reste utilisable.
/// </summary>
/// <remarks>S'utilise sur le fil de l'interface ; l'avancement peut venir de n'importe quel fil.</remarks>
public sealed partial class FogOperation : ObservableObject
{
    private readonly ActivityLog _log;
    private readonly IUiDispatcher _dispatcher;
    private CancellationTokenSource? _current;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    private bool _isRunning;

    [ObservableProperty]
    private string? _text;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPercentUnknown))]
    private double? _percent;

    /// <summary>Dernière erreur, en une ligne ; effacée par l'opération suivante.</summary>
    [ObservableProperty]
    private string? _error;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDetail))]
    private string? _detail;

    /// <summary>Bilan de la dernière opération réussie, quand il apprend quelque chose.</summary>
    [ObservableProperty]
    private string? _result;

    public FogOperation(ActivityLog log, IUiDispatcher dispatcher)
    {
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    public bool IsIdle => !IsRunning;

    public bool IsPercentUnknown => Percent is null;

    public bool HasDetail => !string.IsNullOrWhiteSpace(Detail);

    /// <summary>Début ou fin d'une opération : la section met à jour ses commandes.</summary>
    public event EventHandler? RunningChanged;

    /// <summary>Exécute une opération.</summary>
    /// <param name="title">Nom de l'opération, montré pendant qu'elle dure et écrit au journal.</param>
    /// <param name="work">Travail, commencé sur le fil appelant.</param>
    /// <returns>Vrai si l'opération est allée à son terme.</returns>
    public async Task<bool> RunAsync(string title, Func<IProgress<FogProgress>, CancellationToken, Task> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (IsRunning)
        {
            return false;
        }

        using var cancellation = new CancellationTokenSource();
        _current = cancellation;
        Clear();
        Text = title;
        Percent = null;
        IsRunning = true;
        try
        {
            await work(new Relay(p => Report(p, cancellation)), cancellation.Token).ConfigureAwait(true);
            return true;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            _log.Info(title + " : annulé.");
            return false;
        }
        catch (Exception ex) when (FogErrors.IsExpected(ex))
        {
            Fail(title, FogErrors.Describe(ex));
            return false;
        }
        finally
        {
            _current = null;
            IsRunning = false;
            Text = null;
            Percent = null;
        }
    }

    /// <summary>Montre une erreur trouvée hors d'une opération, ou un échec partiel.</summary>
    public void Fail(string title, FogError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        Error = error.Message;
        Detail = error.Detail;
        _log.Error($"{title} : {error.Message}");
    }

    /// <summary>Efface l'erreur et le bilan.</summary>
    [RelayCommand]
    public void Clear()
    {
        Error = null;
        Detail = null;
        Result = null;
    }

    [RelayCommand(CanExecute = nameof(IsRunning))]
    private void Cancel()
    {
        Text = "Annulation…";
        _current?.Cancel();
    }

    partial void OnIsRunningChanged(bool value) => RunningChanged?.Invoke(this, EventArgs.Empty);

    private void Report(FogProgress progress, CancellationTokenSource operation) => _dispatcher.Post(() =>
    {
        if (ReferenceEquals(_current, operation) && !operation.IsCancellationRequested)
        {
            Text = progress.Text;
            Percent = progress.Percent;
        }
    });

    private sealed class Relay(Action<FogProgress> report) : IProgress<FogProgress>
    {
        public void Report(FogProgress value) => report(value);
    }
}

/// <summary>Avancement transmis tout de suite, sur le fil qui l'envoie.</summary>
internal sealed class FogRelay<T>(Action<T> report) : IProgress<T>
{
    public void Report(T value) => report(value);
}
