using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services.Deploy;
using Ntlike.App.Services.Finish;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Utilities;

namespace Ntlike.App.ViewModels.Deploy;

/// <summary>Liste montrée par la section « Tâches ».</summary>
public enum FogTaskView
{
    Active,
    Multicast,
    Scheduled,
    History,
}

/// <summary>Ligne d'une des listes de tâches.</summary>
public sealed partial class FogTaskRow : ObservableObject
{
    public required int Id { get; init; }

    /// <summary>Poste, groupe ou session.</summary>
    public required string Target { get; init; }

    public string Type { get; init; } = string.Empty;

    public string Image { get; init; } = string.Empty;

    /// <summary>Début, planification ou date de l'événement.</summary>
    public string When { get; init; } = string.Empty;

    /// <summary>La même date, si FOG en donne une ; null pour une planification répétée.</summary>
    public DateTimeOffset? Start { get; init; }

    /// <summary>Ordre de la colonne « Date ».</summary>
    public NaturalText? WhenOrder => NaturalText.Of(Start?.UtcDateTime.ToString("s", CultureInfo.InvariantCulture) ?? When);

    public bool IsFailed { get; init; }

    [ObservableProperty]
    private string _state = string.Empty;

    /// <summary>Progression réelle ; null tant que FOG n'en donne pas.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPercent), nameof(PercentText))]
    private double? _percent;

    /// <summary>Débit, volume et temps restant annoncés par FOG.</summary>
    [ObservableProperty]
    private string _detail = string.Empty;

    [ObservableProperty]
    private bool _isChecked;

    public bool HasPercent => Percent is not null;

    public string PercentText => Percent is { } percent ? percent.ToString("0", FrenchFormat.Culture) + " %" : string.Empty;

    /// <summary>Reprend l'avancement d'une lecture plus récente de la même tâche.</summary>
    internal bool TryUpdate(FogTaskRow newer)
    {
        if (newer.Id != Id || newer.Target != Target || newer.Type != Type || newer.Image != Image || newer.When != When || newer.IsFailed != IsFailed)
        {
            return false;
        }

        State = newer.State;
        Percent = newer.Percent;
        Detail = newer.Detail;
        return true;
    }
}

/// <summary>
/// Section « Tâches » : tâches en cours, sessions multicast, tâches planifiées et historique. Les listes en cours sont relues
/// toutes les quelques secondes, seulement tant que la section est visible.
/// </summary>
public sealed partial class FogTasksViewModel : FogSectionViewModel
{
    private const int HistoryLength = 200;
    /// <summary>Noms des postes des tâches planifiées, lus un par un.</summary>
    private readonly ConcurrentDictionary<int, string> _hostNames = new();

    private CancellationTokenSource? _polling;
    private bool _isVisible;

    /// <summary>Erreur de la dernière lecture ; la suivante l'efface.</summary>
    [ObservableProperty]
    private string? _readError;

    [ObservableProperty]
    private string? _readDetail;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCancelRows), nameof(HasProgress))]
    [NotifyCanExecuteChangedFor(nameof(CancelTasksCommand))]
    private FogTaskView _view;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelTasksCommand))]
    private FogTaskRow? _selected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    private bool _isLoaded;

    public FogTasksViewModel(FogContext context)
        : base(context)
    {
    }

    /// <summary>Attente entre deux lectures ; plus courte dans les tests.</summary>
    internal TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(3);

    public IReadOnlyList<Choice<FogTaskView>> Views { get; } =
    [
        new(FogTaskView.Active, "En cours"),
        new(FogTaskView.Multicast, "Multicast"),
        new(FogTaskView.Scheduled, "Planifiées"),
        new(FogTaskView.History, "Historique"),
    ];

    public ObservableCollection<FogTaskRow> Rows { get; } = [];

    public bool IsEmpty => IsLoaded && Rows.Count == 0;

    public bool IsOffline => !Connection.IsConnected;

    public bool CanCancelRows => View != FogTaskView.History;

    public bool HasProgress => View is FogTaskView.Active or FogTaskView.Multicast;

    /// <summary>Relit la liste montrée.</summary>
    [RelayCommand(CanExecute = nameof(CanRefresh))]
    public async Task RefreshAsync()
    {
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        await ReadAsync(cancellation.Token);
    }

    private bool CanRefresh => Connection.IsConnected;

    private bool CanCancelTasks => CanCancelRows && Connection.IsConnected && Operation.IsIdle && Targets.Count > 0;

    private IReadOnlyList<FogTaskRow> Targets =>
        Rows.Where(r => r.IsChecked).ToList() is { Count: > 0 } picked ? picked : Selected is { } row ? [row] : [];

    /// <summary>Annule les tâches cochées, sinon la tâche sélectionnée.</summary>
    [RelayCommand(CanExecute = nameof(CanCancelTasks))]
    private async Task CancelTasksAsync()
    {
        var targets = Targets;
        var view = View;
        var question = targets.Count == 1 ? $"Annuler « {targets[0].Type} » de {targets[0].Target} ?" : $"Annuler {targets.Count} tâches ?";
        if (!Context.Dialogs.Confirm("Tâches", question, isDanger: true))
        {
            return;
        }

        await Operation.RunAsync("Annulation", async (progress, token) =>
        {
            var client = Connection.Require();
            foreach (var row in targets)
            {
                progress.Report(new FogProgress("Annulation : " + row.Target));

                // Une tâche finie entre-temps n'est pas une erreur.
                _ = view switch
                {
                    FogTaskView.Multicast => await client.CancelMulticastSessionAsync(row.Id, token),
                    FogTaskView.Scheduled => await client.CancelScheduledTaskAsync(row.Id, token),
                    _ => await client.CancelTaskAsync(row.Id, token),
                };
            }
        });
        await RefreshAsync();
    }

    public override void OnVisibleChanged(bool isVisible)
    {
        _isVisible = isVisible;
        Poll();
    }

    public override void OnConnectionChanged()
    {
        if (!Connection.IsConnected)
        {
            _hostNames.Clear();
            Clear();
            Poll();
        }

        OnPropertyChanged(nameof(IsOffline));
        base.OnConnectionChanged();
    }

    protected override void RefreshCommands()
    {
        RefreshCommand.NotifyCanExecuteChanged();
        CancelTasksCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Lecture en cours ; attendue par les tests.</summary>
    internal Task Polling { get; private set; } = Task.CompletedTask;

    partial void OnViewChanged(FogTaskView value)
    {
        Clear();
        Poll();
    }

    private void Clear()
    {
        Rows.Clear();
        Selected = null;
        IsLoaded = false;
        ReadError = null;
        ReadDetail = null;
        OnPropertyChanged(nameof(IsEmpty));
    }

    /// <summary>(Re)démarre la lecture répétée, ou l'arrête si la section n'est plus visible.</summary>
    private void Poll()
    {
        _polling?.Cancel();
        _polling = null;
        if (_isVisible && Connection.IsConnected)
        {
            var cancellation = new CancellationTokenSource();
            _polling = cancellation;
            Polling = PollAsync(cancellation);
        }
    }

    private async Task PollAsync(CancellationTokenSource cancellation)
    {
        using (cancellation)
        {
            var token = cancellation.Token;
            try
            {
                while (!token.IsCancellationRequested)
                {
                    await ReadAsync(token);
                    if (View == FogTaskView.History)
                    {
                        return;
                    }

                    await Task.Delay(Interval, token);
                }
            }
            catch (OperationCanceledException)
            {
                // Section quittée ou autre liste choisie.
            }
            finally
            {
                // Terminée d'elle-même (historique) : elle n'est plus à annuler.
                if (ReferenceEquals(_polling, cancellation))
                {
                    _polling = null;
                }
            }
        }
    }

    private async Task ReadAsync(CancellationToken token)
    {
        if (Connection.Client is not { } client)
        {
            return;
        }

        var view = View;
        try
        {
            var rows = await Task.Run(() => ReadRowsAsync(client, view, token), token);
            if (view == View && ReferenceEquals(client, Connection.Client) && !token.IsCancellationRequested)
            {
                Show(rows);
                ReadError = null;
                ReadDetail = null;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Remplacée par une autre lecture.
        }
        catch (Exception ex) when (FogErrors.IsExpected(ex))
        {
            if (view == View && !token.IsCancellationRequested)
            {
                var error = FogErrors.Describe(ex);
                ReadError = error.Message;
                ReadDetail = error.Detail;
            }
        }
    }

    private async Task<IReadOnlyList<FogTaskRow>> ReadRowsAsync(FogApiClient client, FogTaskView view, CancellationToken token)
    {
        var lists = Connection.Lists;
        switch (view)
        {
            case FogTaskView.Multicast:
                return (await client.ListMulticastSessionsAsync(token).ConfigureAwait(false)).Select(s => new FogTaskRow
                {
                    Id = s.Id ?? 0,
                    Target = SessionName(s),
                    Type = "Multicast",
                    Image = FogInventory.Number(s.Extra, "image") is { } image ? NameOf(lists.Images, image) : string.Empty,
                    When = Date(s.StartTime),
                    Start = s.StartTime,
                    State = Capitalize(FogTaskStates.Describe(s.StateId)),
                    Percent = s.Percent is >= 0 and <= 100 ? s.Percent : null,
                    Detail = s.Clients is { } clients ? FinishText.Count(clients, "poste") : string.Empty,
                }).ToList();

            case FogTaskView.Scheduled:
                var planned = await client.ListScheduledTasksAsync(token).ConfigureAwait(false);
                foreach (var id in planned.Where(t => t.IsGroupTask != true).Select(t => t.TargetId).OfType<int>().Distinct().Where(id => !_hostNames.ContainsKey(id)))
                {
                    // FOG ne donne que le numéro du poste.
                    _hostNames[id] = (await client.GetHostAsync(id, token).ConfigureAwait(false))?.Name ?? "Poste n° " + id;
                }

                return planned.Select(t => new FogTaskRow
                {
                    Id = t.Id ?? 0,
                    Target = t.IsGroupTask == true
                        ? "Groupe " + NameOf(lists.Groups, t.TargetId ?? 0)
                        : _hostNames.GetValueOrDefault(t.TargetId ?? 0, "Poste n° " + t.TargetId),
                    Type = TypeName(lists, t.TaskTypeId, t.TaskTypeName),
                    Image = t.ImageId is > 0 and var image ? NameOf(lists.Images, image) : string.Empty,
                    When = t.Schedule,
                    State = t.IsRecurring ? "Répétée" : "Une fois",
                }).ToList();

            case FogTaskView.History:
                return (await client.ListTaskHistoryAsync(HistoryLength, token).ConfigureAwait(false)).Select(t => new FogTaskRow
                {
                    Id = t.Id ?? 0,
                    Target = t.HostName ?? (t.HostId is { } host ? "Poste n° " + host : string.Empty),
                    Type = FrenchType(t.TaskTypeName),
                    Image = t.ImageName ?? string.Empty,
                    When = Date(t.CreatedTime),
                    Start = t.CreatedTime,
                    State = Capitalize(FogTaskStates.Describe(t.StateId)),
                    IsFailed = t.StateId == FogTaskStates.Failed,
                }).ToList();

            default:
                return (await client.ListActiveTasksAsync(token).ConfigureAwait(false)).Select(t => new FogTaskRow
                {
                    Id = t.Id ?? 0,
                    Target = t.HostName ?? "Poste n° " + t.HostId,
                    Type = TypeName(lists, t.TypeId, t.Name),
                    Image = t.ImageName ?? string.Empty,
                    When = Date(t.CreatedTime),
                    Start = t.CreatedTime,
                    State = Capitalize(FogTaskStates.Describe(t.StateId)),
                    Percent = Progress(t),
                    Detail = Transfer(t),
                }).ToList();
        }
    }

    private void Show(IReadOnlyList<FogTaskRow> rows)
    {
        // Même liste qu'avant : seules les progressions changent, la sélection et le défilement restent en place.
        var same = rows.Count == Rows.Count && rows.Zip(Rows).All(p => p.Second.TryUpdate(p.First));
        if (!same)
        {
            var picked = Rows.Where(r => r.IsChecked).Select(r => r.Id).ToHashSet();
            var selected = Selected?.Id;
            Rows.Clear();
            foreach (var row in rows)
            {
                row.IsChecked = picked.Contains(row.Id);
                row.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(FogTaskRow.IsChecked))
                    {
                        CancelTasksCommand.NotifyCanExecuteChanged();
                    }
                };
                Rows.Add(row);
            }

            Selected = Rows.FirstOrDefault(r => r.Id == selected);
        }

        IsLoaded = true;
        OnPropertyChanged(nameof(IsEmpty));
        CancelTasksCommand.NotifyCanExecuteChanged();
    }

    /// <summary>FOG ne donne un pourcentage qu'à une tâche en cours ; avant, il vaut 0 et n'apprend rien.</summary>
    private static double? Progress(FogTask task)
    {
        if (task.StateId != FogTaskStates.InProgress)
        {
            return null;
        }

        return double.TryParse(task.Percent?.Trim().TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out var exact) && exact is >= 0 and <= 100
            ? exact
            : task.Pct is >= 0 and <= 100 ? task.Pct : null;
    }

    private static string Transfer(FogTask task)
    {
        var volume = Known(task.DataCopied) is { } copied ? Known(task.DataTotal) is { } total ? $"{copied} sur {total}" : copied : null;
        var left = Known(task.TimeRemaining) is { } remaining ? "reste " + remaining : null;
        return string.Join(", ", new[] { volume, Known(task.Bpm), left }.Where(p => p is not null));
    }

    private static string? Known(string? text) => string.IsNullOrWhiteSpace(text) || text.Trim() is "0" or "0%" ? null : text.Trim();

    /// <summary>Le nom d'une session lancée par l'API est vide : FOG range celui de la tâche dans <c>logpath</c>.</summary>
    private static string SessionName(FogMulticastSession session) =>
        (Known(session.Name) ?? FogInventory.Text(session.Extra, "logpath"))?.TrimStart(' ', '-') ?? "Session n° " + session.Id;

    private static string NameOf(IReadOnlyList<FogNamed> items, int id) => items.FirstOrDefault(i => i.Id == id)?.Name ?? "n° " + id.ToString(CultureInfo.InvariantCulture);

    private static string TypeName(FogServerLists lists, int? type, string? fallback)
    {
        if (type is not { } id)
        {
            return fallback ?? string.Empty;
        }

        return FogHostTaskViewModel.TypeLabel(new FogNamed(id, lists.TaskTypes.FirstOrDefault(t => t.Id == id)?.Name ?? fallback ?? FogTaskTypes.Describe(id)));
    }

    /// <summary>L'historique ne donne que le nom anglais du type.</summary>
    private string FrenchType(string? name) =>
        Connection.Lists.TaskTypes.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)) is { } type
            ? FogHostTaskViewModel.TypeLabel(type)
            : name ?? string.Empty;

    private static string Date(DateTimeOffset? date) => date is { Year: > 2000 } known ? FrenchFormat.DateAndTime(known) : string.Empty;

    private static string Capitalize(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
}
