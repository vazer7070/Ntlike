using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services.Deploy;
using Ntlike.App.Services.Finish;
using Ntlike.Core.Deployment.Fog.Publishing;
using Ntlike.Core.Deployment.Fog.Registration;
using Ntlike.Core.Presets;

namespace Ntlike.App.ViewModels.Deploy;

/// <summary>Hôte comparé au preset, avec ce qui lui manque.</summary>
public sealed partial class FogSyncRow(FogHostSyncRow row) : ObservableObject
{
    /// <summary>Corrigé seulement s'il est coché.</summary>
    [ObservableProperty]
    private bool _isChecked = row.State == FogHostSyncState.ToUpdate;

    public FogHostSyncRow Row { get; private set; } = row;

    public string Name => Row.Name;

    /// <summary>Un écart par ligne : valeur du serveur, puis celle du preset.</summary>
    public string Changes => string.Join(Environment.NewLine, Row.Changes.Select(c =>
        string.IsNullOrEmpty(c.Before) ? $"{Label(c.Label)} : {c.After}" : $"{Label(c.Label)} : {c.Before} → {c.After}"));

    public string Notes => string.Join(Environment.NewLine, Row.Notes);

    public string State => Row.State switch
    {
        FogHostSyncState.ToUpdate => "À corriger",
        FogHostSyncState.Updated => "Corrigé",
        FogHostSyncState.Failed => "Échec",
        _ => "Conforme",
    };

    public bool CanBeChecked => Row.State == FogHostSyncState.ToUpdate;

    public bool IsProblem => Row.State == FogHostSyncState.Failed;

    public bool IsDone => Row.State == FogHostSyncState.Updated;

    internal void Show(FogHostSyncRow result)
    {
        Row = result;
        IsChecked = false;
        OnPropertyChanged(string.Empty);
    }

    private static string Label(string text) => char.ToUpperInvariant(text[0]) + text[1..];
}

/// <summary>« Appliquer aux postes » : hôtes des groupes du preset qui diffèrent de ce qu'il demande, puis leur correction.</summary>
public sealed partial class FogHostSyncViewModel : ObservableObject
{
    private readonly FogContext _context;
    private readonly FogHostsViewModel _owner;

    /// <summary>Preset et choix de la dernière vérification : la correction écrit ce qui a été montré.</summary>
    private FogHostSync? _sync;

    private int _unchanged;

    [ObservableProperty]
    private bool _rename;

    [ObservableProperty]
    private bool _sendPassword;

    internal FogHostSyncViewModel(FogContext context, FogHostsViewModel owner)
    {
        _context = context;
        _owner = owner;
        Operation = context.CreateOperation();
        Operation.RunningChanged += (_, _) => RefreshCommands();
        NamePattern = FogHostSync.NameRule(Preset)?.Pattern;
    }

    private Preset Preset => _context.Session.Preset;

    public FogOperation Operation { get; }

    /// <summary>Modèle des noms ; null si le preset n'en a pas.</summary>
    public string? NamePattern { get; }

    public bool CanRename => NamePattern is not null;

    public string RenameText => NamePattern is null ? "Renommer (aucun modèle de nom)" : "Renommer : " + NamePattern;

    public bool HasPassword => Preset.Domain.Password is { IsEmpty: false };

    /// <summary>Hôtes qui diffèrent, ou qui demandent une décision.</summary>
    public ObservableCollection<FogSyncRow> Rows { get; } = [];

    /// <summary>Le résultat affiché vient d'une vérification faite avec les choix actuels.</summary>
    public bool IsChecked => _sync is not null;

    public string? Summary => _sync is not { } sync
        ? null
        : Counts + (sync.MissingGroups.Count == 0 ? string.Empty : $", {(sync.MissingGroups.Count > 1 ? "groupes absents" : "groupe absent")} du serveur : {string.Join(", ", sync.MissingGroups)}");

    private string Counts => string.Join(", ", new[]
        {
            (Count: Rows.Count(r => r.CanBeChecked), Text: "à corriger"),
            (Count: Rows.Count(r => r.IsDone), Text: "corrigé(s)"),
            (Count: Rows.Count(r => r.IsProblem), Text: "en échec"),
            (Count: _unchanged, Text: "conforme(s)"),
        }.Where(p => p.Count > 0).Select(p => $"{p.Count} {p.Text}")) is { Length: > 0 } text ? text : "Aucun poste dans ces groupes";

    private bool CanCheck => Operation.IsIdle && _context.Connection.IsConnected;

    /// <summary>Compare les hôtes et le preset ; rien n'est écrit.</summary>
    [RelayCommand(CanExecute = nameof(CanCheck))]
    public async Task CheckAsync()
    {
        var preset = PresetSerializer.Load(PresetSerializer.Save(Preset)).Preset;
        IReadOnlyList<FogHostSyncRow> rows = [];
        FogHostSync? sync = null;
        var done = await Operation.RunAsync("Vérification", async (_, token) =>
        {
            sync = new FogHostSync(_context.Connection.Require(), preset, new FogPublishInputs(), new FogHostSyncOptions { Rename = Rename && CanRename, SendPassword = SendPassword });
            rows = await sync.CheckAsync(token);
        });
        Clear();
        if (done)
        {
            _sync = sync;
            _unchanged = rows.Count(r => r.State == FogHostSyncState.Unchanged);
            foreach (var row in rows.Where(r => r.State != FogHostSyncState.Unchanged || r.Notes.Count > 0))
            {
                var line = new FogSyncRow(row);
                line.PropertyChanged += (_, _) => RefreshCommands();
                Rows.Add(line);
            }
        }

        OnRowsChanged();
    }

    private bool CanApply => CanCheck && _sync is not null && Rows.Any(r => r is { CanBeChecked: true, IsChecked: true });

    /// <summary>Corrige les hôtes cochés, puis les relit.</summary>
    [RelayCommand(CanExecute = nameof(CanApply))]
    private async Task ApplyAsync()
    {
        var chosen = Rows.Where(r => r is { CanBeChecked: true, IsChecked: true }).ToDictionary(r => r.Row.Id);
        var finished = 0;
        IReadOnlyList<FogHostSyncRow> results = [];
        await Operation.RunAsync("Correction", async (progress, token) =>
        {
            var relay = new FogRelay<FogHostSyncRow>(r =>
            {
                progress.Report(new FogProgress("Correction : " + r.Name, 100.0 * Interlocked.Increment(ref finished) / chosen.Count));
                _context.Dispatcher.Post(() =>
                {
                    chosen[r.Id].Show(r);
                    OnPropertyChanged(nameof(Summary));
                });
            });
            results = await _sync!.ApplyAsync([.. chosen.Values.Select(r => r.Row)], relay, token);
        });
        foreach (var result in results)
        {
            chosen[result.Id].Show(result);
        }

        var failures = results.Where(r => r.State == FogHostSyncState.Failed).ToList();
        if (results.Count > failures.Count)
        {
            _context.Log.Success("Postes FOG corrigés : " + (results.Count - failures.Count));
        }

        if (failures.Count > 0)
        {
            Operation.Fail("Correction", new FogError(
                FinishText.Count(failures.Count, "poste") + " en échec.",
                string.Join(Environment.NewLine, failures.Select(f => $"{f.Name} : {string.Join(" ", f.Notes)}"))));
        }

        OnRowsChanged();
        await _owner.ReloadBehindAsync();
    }

    partial void OnRenameChanged(bool value) => Outdate();

    partial void OnSendPasswordChanged(bool value) => Outdate();

    /// <summary>La vérification affichée ne correspond plus aux choix.</summary>
    private void Outdate()
    {
        Clear();
        OnRowsChanged();
    }

    private void Clear()
    {
        _sync = null;
        _unchanged = 0;
        Rows.Clear();
    }

    private void OnRowsChanged()
    {
        OnPropertyChanged(nameof(IsChecked));
        OnPropertyChanged(nameof(Summary));
        RefreshCommands();
    }

    private void RefreshCommands()
    {
        CheckCommand.NotifyCanExecuteChanged();
        ApplyCommand.NotifyCanExecuteChanged();
    }
}
