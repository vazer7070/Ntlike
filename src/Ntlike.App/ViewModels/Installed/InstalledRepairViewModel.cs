using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services.Source;
using Ntlike.Core.Installed;
using Ntlike.Core.Planning;

namespace Ntlike.App.ViewModels.Installed;

/// <summary>Une étape de réparation : choix et dernier résultat.</summary>
public sealed partial class RepairRow(RepairKind kind) : ObservableObject
{
    [ObservableProperty]
    private bool _isSelected = true;

    /// <summary>Faux sur un Windows éteint, pour ce qui demande un Windows démarré.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Hint))]
    private bool _isAvailable = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Text))]
    [NotifyPropertyChangedFor(nameof(Details))]
    [NotifyPropertyChangedFor(nameof(NeedsRepair))]
    [NotifyPropertyChangedFor(nameof(IsHealthy))]
    private RepairResult? _result;

    public RepairKind Kind { get; } = kind;

    public string Title => InstalledRepair.Title(Kind);

    public string? Hint => IsAvailable ? InstalledRepair.Consequence(Kind) : "Seulement sur un Windows démarré";

    public string? Text => Result?.Text;

    public string? Details => Result is { Details.Count: > 0 } result ? string.Join('\n', result.Details) : null;

    public bool NeedsRepair => Result is { State: RepairState.Damaged or RepairState.Failed };

    public bool IsHealthy => Result is { State: RepairState.Healthy };
}

/// <summary>Onglet « Réparer » : vérifier puis réparer le Windows ouvert, étape par étape.</summary>
public sealed partial class InstalledRepairViewModel : ObservableObject
{
    private readonly InstalledContext _context;

    /// <summary>Image du même Windows où prendre les fichiers ; vide = Windows Update.</summary>
    [ObservableProperty]
    private string _source = string.Empty;

    [ObservableProperty]
    private bool _limitAccess;

    public InstalledRepairViewModel(InstalledContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        foreach (var row in Rows)
        {
            row.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(RepairRow.IsSelected))
                {
                    Notify();
                }
            };
        }

        context.Changed += (_, _) => Notify();
        context.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(InstalledContext.Windows))
            {
                foreach (var row in Rows)
                {
                    row.Result = null;
                    row.IsAvailable = context.Windows is not { } windows || InstalledRepair.AppliesTo(row.Kind, windows);
                }
            }
        };
    }

    public InstalledContext Context => _context;

    public IReadOnlyList<RepairRow> Rows { get; } = [.. InstalledRepair.All.Select(k => new RepairRow(k))];

    private IReadOnlyList<RepairRow> Selected => [.. Rows.Where(r => r is { IsSelected: true, IsAvailable: true })];

    private bool CanRun => _context.IsReady && Selected.Count > 0;

    [RelayCommand(CanExecute = nameof(CanRun))]
    private Task CheckAsync() => _context.Operation.RunAsync("Vérification…", "Vérifier", async (progress, token) =>
    {
        var windows = _context.Windows!;
        foreach (var row in Selected)
        {
            progress.Report(new SourceProgress($"{row.Title}…"));
            row.Result = null;
            row.Result = await _context.Host.InspectAsync(row.Kind, windows, _context.Build.Layout, token).ConfigureAwait(true);
        }
    });

    [RelayCommand(CanExecute = nameof(CanRun))]
    private Task SimulateAsync() => RunAsync("Simuler", whatIf: true);

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task RepairAsync()
    {
        var rows = Selected;
        if (await RunAsync("Réparer", whatIf: false).ConfigureAwait(true))
        {
            // Un résultat d'avant la réparation ne dit plus rien.
            foreach (var row in rows)
            {
                row.Result = null;
            }
        }
    }

    [RelayCommand]
    private void ChooseSource()
    {
        if (_context.Dialogs.OpenFile("Image du même Windows", "Images (*.wim;*.esd;*.iso)|*.wim;*.esd;*.iso") is { } path)
        {
            Source = path;
        }
    }

    private Task<bool> RunAsync(string title, bool whatIf)
    {
        var rows = Selected;

        // Tout est coché : ce qui est sain est laissé tel quel.
        var everything = rows.Count == Rows.Count(r => r.IsAvailable);
        var plan = InstalledRepair.Plan(
            _context.Windows!,
            rows.Select(r => r.Kind),
            new RepairOptions { Source = string.IsNullOrWhiteSpace(Source) ? null : Source.Trim(), LimitAccess = LimitAccess, IfNeeded = everything },
            new BuildRequest { WorkspaceRoot = _context.Build.Layout.Root },
            _context.Build.Tools);
        var consequences = rows.Select(r => InstalledRepair.Consequence(r.Kind, everything)).OfType<string>().ToList();
        return _context.RunAsync(title, plan, whatIf, string.Join('\n', consequences.Prepend(string.Join(", ", rows.Select(r => r.Title)))));
    }

    private void Notify()
    {
        CheckCommand.NotifyCanExecuteChanged();
        SimulateCommand.NotifyCanExecuteChanged();
        RepairCommand.NotifyCanExecuteChanged();
    }
}
