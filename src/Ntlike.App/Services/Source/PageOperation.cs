using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Ntlike.App.Services.Source;

/// <summary>
/// Opération longue d'une page (« Source », « Espace de travail ») : état occupé, progression, annulation, journal et boîte de
/// dialogue en cas d'échec. Une page n'exécute qu'une opération à la fois, et jamais pendant celle d'une autre page.
/// </summary>
/// <remarks>Méthodes et propriétés s'utilisent sur le fil de l'interface ; les rapports d'avancement peuvent venir de n'importe quel fil.</remarks>
public sealed partial class PageOperation : ObservableObject
{
    private readonly BusyService _busy;
    private readonly ActivityLog _log;
    private readonly IDialogService _dialogs;
    private readonly IUiDispatcher _dispatcher;
    private CancellationTokenSource? _current;

    [ObservableProperty]
    private bool _isRunning;

    /// <summary>Vrai si l'opération en cours peut être annulée maintenant (un montage DISM ne s'interrompt pas).</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    private bool _canCancel;

    [ObservableProperty]
    private string? _text;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPercentUnknown))]
    private double? _percent;

    public PageOperation(BusyService busy, ActivityLog log, IDialogService dialogs, IUiDispatcher dispatcher)
    {
        _busy = busy ?? throw new ArgumentNullException(nameof(busy));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _busy.PropertyChanged += OnBusyChanged;
    }

    /// <summary>Vrai si aucune opération n'est en cours, ni sur cette page ni ailleurs dans l'application.</summary>
    public bool IsIdle => !IsRunning && !_busy.IsBusy;

    public bool IsPercentUnknown => Percent is null;

    /// <summary><see cref="IsIdle"/> a pu changer : la page met à jour l'état de ses commandes.</summary>
    public event EventHandler? IdleChanged;

    /// <summary>
    /// Exécute une opération. Une annulation est notée dans le journal ; une erreur attendue
    /// (<see cref="SourceErrors.IsExpected"/>) est journalisée puis affichée.
    /// </summary>
    /// <param name="message">Texte affiché jusqu'au premier rapport d'avancement.</param>
    /// <param name="title">Nom de l'opération, pour le journal et la boîte de dialogue.</param>
    /// <param name="operation">Travail à faire.</param>
    /// <param name="onError">Suite à donner après l'affichage d'une erreur, facultative.</param>
    /// <returns>Vrai si l'opération est allée à son terme.</returns>
    public async Task<bool> RunAsync(
        string message,
        string title,
        Func<IProgress<SourceProgress>, CancellationToken, Task> operation,
        Action<Exception>? onError = null)
    {
        ArgumentNullException.ThrowIfNull(operation);
        if (!IsIdle)
        {
            return false;
        }

        using var cancellation = new CancellationTokenSource();
        _current = cancellation;
        Text = message;
        Percent = null;
        CanCancel = true;
        IsRunning = true;
        var completed = false;
        Exception? failure = null;
        using (_busy.Begin(message))
        {
            try
            {
                await operation(new ImmediateProgress<SourceProgress>(p => Report(p, cancellation)), cancellation.Token).ConfigureAwait(true);
                completed = true;
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                _log.Info($"{title} : opération annulée.");
            }
            catch (Exception ex) when (SourceErrors.IsExpected(ex))
            {
                failure = ex;
            }
            finally
            {
                _current = null;
                CanCancel = false;
                Text = null;
                Percent = null;
                IsRunning = false;
            }
        }

        if (failure is not null)
        {
            _log.Error($"{title} : {SourceErrors.DescribeForLog(failure)}");
            _dialogs.ShowError(title, SourceErrors.Describe(failure));
            onError?.Invoke(failure);
        }

        return completed;
    }

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel()
    {
        CanCancel = false;
        Text = "Annulation…";
        _current?.Cancel();
    }

    /// <summary>
    /// Avancement reçu sur le fil de l'opération, reporté sur celui de l'interface (l'état des commandes y est lié) ; un rapport
    /// qui arrive après la fin de l'opération est ignoré.
    /// </summary>
    private void Report(SourceProgress progress, CancellationTokenSource operation) => _dispatcher.Post(() =>
    {
        if (!ReferenceEquals(_current, operation))
        {
            return;
        }

        var cancelling = operation.IsCancellationRequested;
        Text = cancelling ? "Annulation…" : progress.Message;
        Percent = progress.Percent;
        CanCancel = progress.CanCancel && !cancelling;
        _busy.Report(progress.Percent, progress.Message);
    });

    partial void OnIsRunningChanged(bool value) => IdleChanged?.Invoke(this, EventArgs.Empty);

    private void OnBusyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BusyService.IsBusy))
        {
            IdleChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
