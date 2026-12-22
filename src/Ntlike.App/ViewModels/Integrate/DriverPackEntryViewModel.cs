using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Integrate;

/// <summary>Saisie d'un pack hors catalogue : nom, adresse et empreinte.</summary>
/// <param name="add">Reçoit le pack saisi.</param>
public sealed partial class DriverPackEntryViewModel(Action<DriverPackReference> add) : ObservableObject
{
    [ObservableProperty]
    private bool _isOpen;

    [ObservableProperty]
    private string _manufacturer = string.Empty;

    [ObservableProperty]
    private string _model = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddCommand))]
    private string _address = string.Empty;

    [ObservableProperty]
    private string _sha256 = string.Empty;

    [ObservableProperty]
    private string? _error;

    partial void OnAddressChanged(string value) => Error = null;

    partial void OnSha256Changed(string value) => Error = null;

    private bool HasAddress => !string.IsNullOrWhiteSpace(Address);

    /// <summary>Remplit les champs avec un pack existant.</summary>
    internal void Fill(DriverPackReference reference)
    {
        Manufacturer = reference.Manufacturer ?? string.Empty;
        Model = reference.Model;
        Address = reference.Address ?? string.Empty;
        Sha256 = reference.Sha256 ?? string.Empty;
        IsOpen = true;
    }

    [RelayCommand(CanExecute = nameof(HasAddress))]
    private void Add()
    {
        var reference = new DriverPackReference { Manufacturer = Text(Manufacturer), Model = Model.Trim(), Address = Address.Trim(), Sha256 = Text(Sha256) };
        var preset = new Preset();
        preset.Drivers.Packs.Add(reference);
        Error = PresetValidator.Validate(preset).FirstOrDefault(i => i.Severity == IssueSeverity.Error && i.Path?.StartsWith("drivers.packs", StringComparison.Ordinal) == true)?.Message;
        if (Error is null)
        {
            add(reference);
            (Manufacturer, Model, Address, Sha256) = (string.Empty, string.Empty, string.Empty, string.Empty);
        }
    }

    private static string? Text(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
