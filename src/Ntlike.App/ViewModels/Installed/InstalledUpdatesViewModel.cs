using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.Core.Installed;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.App.ViewModels.Installed;

/// <summary>Mise à jour que l'agent Windows Update propose.</summary>
public sealed partial class AvailableUpdateRow(AvailableUpdate update) : ObservableObject
{
    /// <summary>Un pilote ou une mise à jour facultative se choisit.</summary>
    [ObservableProperty]
    private bool _isSelected = update is { Driver: false, Optional: false };

    public AvailableUpdate Update { get; } = update;

    public string Description { get; } = string.Join(" · ", new[] { update.Category, update.Driver && update.Category.Length == 0 ? "pilote" : string.Empty, update.Optional ? "facultative" : string.Empty, update.Size > 0 ? FrenchFormat.Size(update.Size) : string.Empty }.Where(t => t.Length > 0));
}

/// <summary>Ligne de l'historique.</summary>
public sealed record UpdateHistoryRow(string Date, string Title, string State, bool IsFailure);

/// <summary>Onglet « Mettre à jour » : Windows Update, mises à jour du preset, historique, et retraits refaits après.</summary>
public sealed partial class InstalledUpdatesViewModel : ObservableObject
{
    private readonly InstalledContext _context;

    /// <summary>« Windows est à jour », après une recherche sans résultat.</summary>
    [ObservableProperty]
    private bool _isUpToDate;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KeepText))]
    [NotifyCanExecuteChangedFor(nameof(StopKeepingCommand))]
    private KeepState? _keep;

    public InstalledUpdatesViewModel(InstalledContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        context.Changed += (_, _) => Notify();
        context.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(InstalledContext.Windows))
            {
                Available.Clear();
                History.Clear();
                IsUpToDate = false;
                Keep = null;
                OnPropertyChanged(nameof(SupportText));
            }
        };
    }

    public InstalledContext Context => _context;

    public ObservableCollection<AvailableUpdateRow> Available { get; } = [];

    public ObservableCollection<UpdateHistoryRow> History { get; } = [];

    /// <summary>Support terminé de ce Windows ; null tant qu'il dure.</summary>
    public string? SupportText => _context.Windows is { } windows ? InstalledUpdates.SupportText(windows, DateOnly.FromDateTime(Time.GetLocalNow().Date)) : null;

    /// <summary>Date du jour, pour la fin du support.</summary>
    internal TimeProvider Time { get; set; } = TimeProvider.System;

    /// <summary>État de la tâche des retraits, ou null avant sa lecture.</summary>
    public string? KeepText => Keep switch
    {
        null => null,
        { Registered: false } => "Aucune tâche",
        { Written: { } written } state => $"« {state.Preset} », {state.Removed} retraits refaits le {written.ToLocalTime().ToString("d", CultureInfo.GetCultureInfo("fr-FR"))}{(state.Failed > 0 ? $", {state.Failed} échecs" : string.Empty)}",
        { } state => $"« {state.Preset} »",
    };

    private bool CanSearch => _context.IsOnlineReady;

    private bool CanInstall => CanSearch && Available.Any(u => u.IsSelected);

    private bool CanInstallPreset => _context.IsReady;

    private bool CanStopKeeping => CanSearch && Keep is { Registered: true };

    [RelayCommand(CanExecute = nameof(CanSearch))]
    private Task SearchAsync() => _context.Operation.RunAsync("Recherche…", "Windows Update", async (_, token) =>
    {
        var found = await _context.Host.SearchUpdatesAsync(_context.Build.Layout, token).ConfigureAwait(true);
        Available.Clear();
        foreach (var update in found)
        {
            var row = new AvailableUpdateRow(update);
            row.PropertyChanged += (_, _) => InstallCommand.NotifyCanExecuteChanged();
            Available.Add(row);
        }

        IsUpToDate = found.Count == 0;
        InstallCommand.NotifyCanExecuteChanged();
    });

    [RelayCommand(CanExecute = nameof(CanInstall))]
    private async Task InstallAsync()
    {
        var chosen = Available.Where(u => u.IsSelected).Select(u => u.Update).ToList();
        var plan = InstalledUpdates.Plan(_context.Windows!, chosen, Request(), _context.Build.Tools);
        if (await _context.RunAsync("Installer", plan, whatIf: false, string.Join('\n', chosen.Take(12).Select(u => "– " + u.Title))).ConfigureAwait(true))
        {
            Available.Clear();
            InstallCommand.NotifyCanExecuteChanged();
        }
    }

    [RelayCommand(CanExecute = nameof(CanSearch))]
    private Task ReadHistoryAsync() => _context.Operation.RunAsync("Lecture de l'historique…", "Historique", async (_, token) =>
    {
        var entries = await _context.Host.ReadUpdateHistoryAsync(_context.Build.Layout, token).ConfigureAwait(true);
        History.Clear();
        foreach (var entry in entries)
        {
            History.Add(new UpdateHistoryRow(entry.Date.ToLocalTime().ToString("g", CultureInfo.GetCultureInfo("fr-FR")), entry.Title, entry.StateText, entry.State is UpdateHistoryState.Failed or UpdateHistoryState.Partial));
        }
    });

    [RelayCommand(CanExecute = nameof(CanInstallPreset))]
    private Task SimulatePresetAsync() => InstallPresetCoreAsync(whatIf: true);

    /// <summary>Mises à jour du preset, fichiers et catalogue, installées avec DISM.</summary>
    [RelayCommand(CanExecute = nameof(CanInstallPreset))]
    private Task InstallPresetAsync() => InstallPresetCoreAsync(whatIf: false);

    [RelayCommand(CanExecute = nameof(CanSearch))]
    private Task ReadKeepAsync() => _context.Operation.RunAsync("Lecture de la tâche…", "Retraits", (_, token) => ReadKeepCoreAsync(token));

    /// <summary>Met en place la tâche qui refait les retraits du preset.</summary>
    [RelayCommand(CanExecute = nameof(CanSearch))]
    private Task StartKeepingAsync() => ChangeKeepAsync("Refaire les retraits", remove: false, "Une tâche refera les retraits de ce preset après chaque mise à jour.");

    [RelayCommand(CanExecute = nameof(CanStopKeeping))]
    private Task StopKeepingAsync() => ChangeKeepAsync("Arrêter les retraits", remove: true, "Ce que Windows Update remettra ne sera plus retiré.");

    private async Task ChangeKeepAsync(string title, bool remove, string consequence)
    {
        var plan = InstalledKeep.Plan(_context.Windows!, _context.Session.Preset, remove, _context.PresetRequest(), _context.Build.Tools);
        if (await _context.RunAsync(title, plan, whatIf: false, consequence).ConfigureAwait(true))
        {
            await _context.Operation.RunAsync("Lecture de la tâche…", "Retraits", (_, token) => ReadKeepCoreAsync(token)).ConfigureAwait(true);
        }
    }

    private async Task ReadKeepCoreAsync(CancellationToken cancellationToken) =>
        Keep = await _context.Host.ReadKeepAsync(_context.Session.Preset, _context.Build.Layout, cancellationToken).ConfigureAwait(true);

    private async Task InstallPresetCoreAsync(bool whatIf)
    {
        var request = _context.PresetRequest(new InstalledRequest { Windows = _context.Windows!, UpdatesOnly = true });
        BuildPlan? plan = null;
        var title = whatIf ? "Simuler" : "Installer";
        if (await _context.Operation.RunAsync("Préparation…", title, async (_, token) => plan = await _context.Build.CreatePlanAsync(request, preview: whatIf, token).ConfigureAwait(true)).ConfigureAwait(true)
            && plan is not null)
        {
            await _context.RunAsync(title, plan, whatIf).ConfigureAwait(true);
        }
    }

    private BuildRequest Request() => new() { WorkspaceRoot = _context.Build.Layout.Root };

    private void Notify()
    {
        SearchCommand.NotifyCanExecuteChanged();
        InstallCommand.NotifyCanExecuteChanged();
        ReadHistoryCommand.NotifyCanExecuteChanged();
        SimulatePresetCommand.NotifyCanExecuteChanged();
        InstallPresetCommand.NotifyCanExecuteChanged();
        ReadKeepCommand.NotifyCanExecuteChanged();
        StartKeepingCommand.NotifyCanExecuteChanged();
        StopKeepingCommand.NotifyCanExecuteChanged();
    }
}
