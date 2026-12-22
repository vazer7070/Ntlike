using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.Services.Desktop;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Serialization;

namespace Ntlike.App.ViewModels.Desktop;

/// <summary>Imprimante réseau, ou partagée par un serveur (<c>\\serveur\imprimante</c>).</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Desktop.PrinterView</c>.</remarks>
public sealed partial class PrinterViewModel : AdditionRowViewModel
{
    internal const string Filter = "Pilotes (*.inf)|*.inf|" + AdditionServices.AllFiles;

    private readonly PrinterAddition _item;

    /// <summary>Pilotes annoncés par le fichier .inf.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDrivers))]
    private IReadOnlyList<string> _drivers = [];

    public PrinterViewModel(PrinterAddition item, AdditionServices services)
        : base(services)
    {
        _item = item ?? throw new ArgumentNullException(nameof(item));
        PrinterName = Field("name", "Nom", () => _item.Name, v => _item.Name = v ?? string.Empty, @"Accueil ou \\serveur\imprimante");
        Host = Field("host", "Adresse", () => _item.Host, v => _item.Host = v, "10.0.0.20");
        DriverName = Field("driverName", "Nom du pilote", () => _item.DriverName, v => _item.DriverName = v, "Microsoft IPP Class Driver");
        DriverInf = PathField("driverInf", "Fichier .inf du pilote", () => _item.DriverInf, v => _item.DriverInf = v, Browse, "Pilote déjà dans l'image");
        Update();
    }

    public override object Model => _item;

    public override bool IsEnabled
    {
        get => _item.Enabled;
        set => Set(_item.Enabled, value, v => _item.Enabled = v);
    }

    /// <summary>Le nom désigne une imprimante partagée : le serveur fournit le pilote.</summary>
    public bool IsShared => _item.Name.TrimStart().StartsWith(@"\\", StringComparison.Ordinal);

    public override string Kind => IsShared ? "Partagée" : _item.Host ?? string.Empty;

    public override string Extra => IsShared ? string.Empty : _item.DriverName ?? string.Empty;

    public TextFieldViewModel PrinterName { get; }

    public TextFieldViewModel Host { get; }

    public TextFieldViewModel DriverName { get; }

    public TextFieldViewModel DriverInf { get; }

    public bool HasDrivers => Drivers.Count > 0 && DriverName.IsVisible;

    /// <summary>Pilote choisi dans la liste du .inf.</summary>
    public string? Driver
    {
        get => Drivers.FirstOrDefault(d => string.Equals(d, _item.DriverName, StringComparison.OrdinalIgnoreCase));
        set
        {
            if (value is not null)
            {
                DriverName.Text = value;
            }
        }
    }

    protected override string? NameText => _item.Name;

    protected override string? SearchText => _item.DriverInf;

    public override object CloneModel() => NtlikeJson.Clone(_item);

    internal override AdditionQuery CreateQuery()
    {
        var item = NtlikeJson.Clone(_item);
        item.Enabled = true;
        return new AdditionQuery(new Preset { Additions = { Printers = { item } } }, "additions.printers[0]") { ReadFacts = AdditionFacts.PrinterDrivers };
    }

    protected override void ShowFacts(object? facts)
    {
        Drivers = facts as IReadOnlyList<string> ?? [];
        OnPropertyChanged(nameof(Driver));
        if (Drivers.Count == 1 && string.IsNullOrWhiteSpace(_item.DriverName))
        {
            DriverName.Text = Drivers[0];
        }
    }

    protected override void OnEdited()
    {
        Update();
        OnPropertyChanged(nameof(IsShared));
        OnPropertyChanged(nameof(Driver));
        base.OnEdited();
    }

    /// <summary>Ce qui est ignoré pour une imprimante partagée n'est montré que s'il est rempli.</summary>
    private void Update()
    {
        Host.IsVisible = !IsShared || _item.Host is not null;
        DriverName.IsVisible = !IsShared || _item.DriverName is not null;
        DriverInf.IsVisible = !IsShared || _item.DriverInf is not null;
        OnPropertyChanged(nameof(HasDrivers));
    }

    private void Browse()
    {
        if (Services.OpenFile("Pilote d'imprimante", Filter, _item.DriverInf) is { } file)
        {
            DriverInf.Text = file;
        }
    }
}
