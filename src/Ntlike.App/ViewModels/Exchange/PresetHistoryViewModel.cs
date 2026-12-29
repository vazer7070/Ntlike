using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.Core.Import;
using Ntlike.Core.Presets;
using Ntlike.Core.Reports;

namespace Ntlike.App.ViewModels.Exchange;

/// <summary>Version gardée d'un preset.</summary>
public sealed class VersionRow(PresetVersion version)
{
    internal PresetVersion Version => version;

    public string Date { get; } = version.Date.LocalDateTime.ToString("d MMMM yyyy, HH:mm", CultureInfo.GetCultureInfo("fr-FR"));

    /// <summary>Dernière construction qui a employé la version ; null s'il n'y en a pas.</summary>
    public string? Built { get; } = version.Builds.Count == 0 ? null : BuildIdentity.DateOf(version.Builds.Max(StringComparer.Ordinal)!) is { } date
        ? string.Create(CultureInfo.InvariantCulture, $"Construite le {date:dd/MM/yyyy} à {date:HH:mm}")
        : "Construite";

    /// <summary>Identifiants des constructions, un par ligne.</summary>
    public string Builds { get; } = string.Join('\n', version.Builds);
}

/// <summary>Fenêtre « Versions » : versions précédentes du preset et ce qui a changé depuis.</summary>
public sealed partial class PresetHistoryViewModel : ExchangeWindowViewModel
{
    private readonly Preset _current;
    private readonly IDialogService _dialogs;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RestoreCommand))]
    private VersionRow? _selected;

    public PresetHistoryViewModel(IReadOnlyList<PresetVersion> versions, Preset current, string path, IDialogService dialogs)
    {
        ArgumentNullException.ThrowIfNull(versions);
        _current = current ?? throw new ArgumentNullException(nameof(current));
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        Source = path;
        Versions = versions.Select(v => new VersionRow(v)).ToList();
        Selected = Versions.FirstOrDefault();
    }

    public override string Title => "Versions";

    public override string? Source { get; }

    public IReadOnlyList<VersionRow> Versions { get; }

    public DifferencesViewModel Differences { get; } = new() { BeforeTitle = "Cette version", AfterTitle = "Preset actuel" };

    /// <summary>Version choisie, lue ; null si son fichier est abîmé.</summary>
    public Preset? Result { get; private set; }

    partial void OnSelectedChanged(VersionRow? value)
    {
        Result = null;
        if (value is not null)
        {
            try
            {
                Result = PresetHistory.Load(value.Version);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PresetFormatException)
            {
                _dialogs.ShowError("Versions", ex.Message);
            }
        }

        Differences.Show(Result is null ? [] : PresetComparison.Compare(Result, _current));
    }

    private bool CanRestore() => Selected is not null && Result is not null;

    [RelayCommand(CanExecute = nameof(CanRestore))]
    private void Restore() => Accept();
}
