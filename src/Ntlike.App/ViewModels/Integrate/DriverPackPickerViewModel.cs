using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.Core.Downloads.Drivers;
using Ntlike.Core.Presets;

namespace Ntlike.App.ViewModels.Integrate;

/// <summary>Boîte « Pack de pilotes ».</summary>
public sealed partial class DriverPackPickerViewModel : ObservableObject
{
    /// <summary>Cherche un pack plus récent à chaque construction, même si celui-ci est déjà téléchargé.</summary>
    [ObservableProperty]
    private bool _latest;

    public DriverPackPickerViewModel(DriverPackSearchViewModel search)
    {
        ArgumentNullException.ThrowIfNull(search);
        Search = search;
        search.FreeChosen = Close;
        search.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(DriverPackSearchViewModel.SelectedRow))
            {
                ChooseCommand.NotifyCanExecuteChanged();
            }
        };
    }

    public DriverPackSearchViewModel Search { get; }

    /// <summary>Pack choisi ; null tant qu'il ne l'est pas.</summary>
    public DriverPackReference? Result { get; private set; }

    /// <summary>Un pack est choisi : la boîte se ferme.</summary>
    public event EventHandler? Chosen;

    /// <summary>Prépare la boîte et lit les catalogues.</summary>
    public async Task LoadAsync(DriverPackQuery? query, DriverPackReference? current)
    {
        Latest = current?.Latest ?? false;
        if (!string.IsNullOrWhiteSpace(current?.Address))
        {
            Search.Free.Fill(current);
        }

        var wanted = current is null || !string.IsNullOrWhiteSpace(current.Address) ? query : DriverPackResolver.QueryOf(current);
        await Search.ActivateAsync();
        Search.SelectSystem(current?.OsVersion);
        if (wanted is not null && (wanted.Identifiers.Count > 0 || !string.IsNullOrWhiteSpace(wanted.Model)))
        {
            Search.Show(wanted, string.IsNullOrWhiteSpace(wanted.Model) ? wanted.Identifiers[0] : wanted.Model);
        }
    }

    private bool HasRow => Search.SelectedRow is not null;

    [RelayCommand(CanExecute = nameof(HasRow))]
    private void Choose()
    {
        if (Search.SelectedRow is { } row)
        {
            Close(Search.Reference(row));
        }
    }

    private void Close(DriverPackReference reference)
    {
        reference.Latest = Latest;
        Result = reference;
        Chosen?.Invoke(this, EventArgs.Empty);
    }
}
