using Ntlike.App.Services.Desktop;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Serialization;

namespace Ntlike.App.ViewModels.Desktop;

/// <summary>Ligne ajoutée au fichier <c>hosts</c>.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Desktop.HostsEntryView</c>.</remarks>
public sealed class HostsEntryViewModel : AdditionRowViewModel
{
    private readonly HostsEntry _item;

    public HostsEntryViewModel(HostsEntry item, AdditionServices services)
        : base(services)
    {
        _item = item ?? throw new ArgumentNullException(nameof(item));
        Address = Field("address", "Adresse", () => _item.Address, v => _item.Address = v ?? string.Empty, "10.0.0.5");
        Names = Field("names", "Noms", () => string.Join(' ', _item.Names), v => _item.Names = HostsText.SplitNames(v ?? string.Empty).ToList(), "intranet intranet.contoso.com");
    }

    public override object Model => _item;

    public override bool IsEnabled
    {
        get => _item.Enabled;
        set => Set(_item.Enabled, value, v => _item.Enabled = v);
    }

    public override string Kind => string.Join(' ', _item.Names);

    public TextFieldViewModel Address { get; }

    public TextFieldViewModel Names { get; }

    protected override string? NameText => _item.Address;

    public override object CloneModel() => NtlikeJson.Clone(_item);

    internal override AdditionQuery CreateQuery()
    {
        var item = NtlikeJson.Clone(_item);
        item.Enabled = true;
        return new AdditionQuery(new Preset { Additions = { Hosts = { item } } }, "additions.hosts[0]");
    }
}
