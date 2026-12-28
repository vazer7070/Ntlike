using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services.Desktop;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Presets;
using Ntlike.Core.Serialization;

namespace Ntlike.App.ViewModels.Desktop;

/// <summary>Proxy de Windows (<c>additions.proxy</c>).</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Desktop.ProxyView</c>.</remarks>
public sealed partial class ProxyViewModel : InspectedViewModel
{
    private readonly ILocalNetwork _computer;

    public ProxyViewModel(AdditionServices services, ILocalNetwork computer)
        : base(services)
    {
        _computer = computer ?? throw new ArgumentNullException(nameof(computer));
        Server = Field("server", "Adresse", () => Item.Server, v => Item.Server = v, "proxy:3128", toolTip: "Une adresse par protocole : http=proxy:3128;https=proxy:3129");
        AutoConfigUrl = Field("autoConfigUrl", "Script de configuration", () => Item.AutoConfigUrl, v => Item.AutoConfigUrl = v, "http://proxy/proxy.pac");
        Exceptions = new StringListEditorViewModel(() => Item.Exceptions, OnEdited) { Header = "Sans proxy", EmptyText = "Aucun" };
        ExceptionsIssue = Slot("exceptions");
    }

    public IReadOnlyList<Choice<ProxyScope>> Scopes { get; } = Choices.ForEnum<ProxyScope>(s => s == ProxyScope.NewAccounts ? "Nouveaux comptes, modifiable" : "Tous les comptes et les services");

    public TextFieldViewModel Server { get; }

    public TextFieldViewModel AutoConfigUrl { get; }

    /// <summary>Adresses jointes directement.</summary>
    public StringListEditorViewModel Exceptions { get; }

    public IssueSlot ExceptionsIssue { get; }

    public ProxyScope Scope
    {
        get => Item.Scope;
        set => Set(Item.Scope, value, v => Item.Scope = v);
    }

    /// <summary>Noms sans point joints directement (<c>&lt;local&gt;</c>).</summary>
    public bool BypassLocal
    {
        get => Item.Exceptions.Contains(LocalNames, StringComparer.OrdinalIgnoreCase);
        set
        {
            if (value != BypassLocal)
            {
                if (value)
                {
                    Item.Exceptions.Add(LocalNames);
                }
                else
                {
                    Item.Exceptions.RemoveAll(e => e.Equals(LocalNames, StringComparison.OrdinalIgnoreCase));
                }

                Exceptions.Reload();
                OnEdited();
            }
        }
    }

    public string Title => "Proxy";

    /// <summary>1 quand le proxy est réglé.</summary>
    public int Count => string.IsNullOrWhiteSpace(Item.Server) && string.IsNullOrWhiteSpace(Item.AutoConfigUrl) ? 0 : 1;

    /// <summary>Titre de l'onglet.</summary>
    public string Header => Count == 0 ? Title : $"{Title} ({Count})";

    private const string LocalNames = "<local>";

    private ProxyAddition Item => Services.Session.Preset.Additions.Proxy;

    /// <summary>Relit le preset.</summary>
    internal void Load()
    {
        Server.Reload();
        AutoConfigUrl.Reload();
        Exceptions.Reload();
        Refresh();
    }

    internal override AdditionQuery CreateQuery() => new(new Preset { Additions = { Proxy = NtlikeJson.Clone(Item) } }, "additions.proxy");

    protected override void Refresh()
    {
        OnPropertyChanged(nameof(Scope));
        OnPropertyChanged(nameof(BypassLocal));
        OnPropertyChanged(nameof(Count));
        OnPropertyChanged(nameof(Header));
        base.Refresh();
    }

    /// <summary>Reprend le proxy de l'ordinateur qui exécute NTLike.</summary>
    [RelayCommand]
    private void UseThisComputer()
    {
        if (_computer.ReadProxy() is not { } proxy)
        {
            Services.Dialogs.ShowError("Proxy", "Cet ordinateur n'a pas de proxy.");
            return;
        }

        proxy.Scope = Item.Scope;
        Services.Session.Preset.Additions.Proxy = proxy;
        Load();
        OnEdited();
    }
}
