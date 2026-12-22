using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.Services.Desktop;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Presets;
using Ntlike.Core.Serialization;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Desktop;

/// <summary>Profil Wi-Fi : saisi, ou fichier exporté par Windows.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Desktop.WifiProfileView</c>.</remarks>
public sealed partial class WifiProfileViewModel : AdditionRowViewModel
{
    internal const string Filter = "Profils Wi-Fi (*.xml)|*.xml|" + AdditionServices.AllFiles;

    private readonly WifiProfileAddition _item;
    private bool _useFile;

    /// <summary>Contenu du profil exporté.</summary>
    [ObservableProperty]
    private WifiFact? _profile;

    public WifiProfileViewModel(WifiProfileAddition item, AdditionServices services)
        : base(services)
    {
        _item = item ?? throw new ArgumentNullException(nameof(item));
        _useFile = !string.IsNullOrWhiteSpace(item.ProfileFile);
        File = PathField("profileFile", "Fichier XML", () => _item.ProfileFile, v => _item.ProfileFile = v, Browse, @"{preset}\wifi\bureau.xml");
        Ssid = Track("ssid", new TextFieldViewModel("Nom du réseau (SSID)", () => _item.Ssid, WriteSsid, OnEdited) { Placeholder = "Contoso" });
        Key = Secret("key", "Clé", () => _item.Key, v => _item.Key = v);
        Update();
    }

    public static IReadOnlyList<Choice<WifiSecurity>> Securities { get; } = Choices.ForEnum<WifiSecurity>(SecurityName);

    public override object Model => _item;

    public override bool IsEnabled
    {
        get => _item.Enabled;
        set => Set(_item.Enabled, value, v => _item.Enabled = v);
    }

    public override string Kind => UseFile ? Profile?.Security ?? "Fichier XML" : SecurityName(_item.Security) ?? string.Empty;

    /// <summary>Le profil vient d'un fichier : les autres propriétés sont ignorées par le moteur.</summary>
    public bool UseFile
    {
        get => _useFile;
        set
        {
            if (_useFile == value)
            {
                return;
            }

            _useFile = value;
            if (!value && _item.ProfileFile is not null)
            {
                _item.ProfileFile = null;
                File.Reload();
            }

            OnEdited();
        }
    }

    public bool UseForm
    {
        get => !UseFile;
        set => UseFile = !value;
    }

    public TextFieldViewModel File { get; }

    public TextFieldViewModel Ssid { get; }

    public WifiSecurity Security
    {
        get => _item.Security;
        set => Set(_item.Security, value, v => _item.Security = v);
    }

    public SecretInputViewModel Key { get; }

    public bool Hidden
    {
        get => _item.Hidden;
        set => Set(_item.Hidden, value, v => _item.Hidden = v);
    }

    public bool AutoConnect
    {
        get => _item.AutoConnect;
        set => Set(_item.AutoConnect, value, v => _item.AutoConnect = v);
    }

    protected override string? NameText => !UseFile ? _item.Ssid : Profile is { Ssid.Length: > 0 } profile ? profile.Ssid : WinPath.GetFileName(_item.ProfileFile ?? string.Empty);

    protected override string? SearchText => _item.ProfileFile;

    public override object CloneModel() => NtlikeJson.Clone(_item);

    internal override AdditionQuery CreateQuery()
    {
        var item = NtlikeJson.Clone(_item);
        item.Enabled = true;
        return new AdditionQuery(new Preset { Additions = { WifiProfiles = { item } } }, "additions.wifiProfiles[0]") { ReadFacts = AdditionFacts.Wifi };
    }

    protected override void ShowFacts(object? facts)
    {
        Profile = facts as WifiFact;
        FactIssue = !IsEnabled ? null
            : UseFile && string.IsNullOrWhiteSpace(_item.ProfileFile) ? new FieldIssue(IssueSeverity.Warning, "Fichier à indiquer.")
            : Profile is { HasPlainKey: true } ? new FieldIssue(IssueSeverity.Warning, "La clé est lisible dans le fichier XML.")
            : null;
    }

    protected override void OnEdited()
    {
        Update();
        foreach (var property in new[] { nameof(UseFile), nameof(UseForm), nameof(Security), nameof(Hidden), nameof(AutoConnect) })
        {
            OnPropertyChanged(property);
        }

        base.OnEdited();
    }

    private static string? SecurityName(WifiSecurity security) => security switch
    {
        WifiSecurity.Open => "Ouvert",
        WifiSecurity.Wpa2Personal => "WPA2 personnel",
        WifiSecurity.Wpa3Personal => "WPA3 personnel",
        _ => null,
    };

    /// <summary>Les espaces de bord font partie du nom d'un réseau.</summary>
    private string? WriteSsid(string text)
    {
        _item.Ssid = text;
        return null;
    }

    private void Update()
    {
        File.IsVisible = UseFile;
        Ssid.IsVisible = !UseFile;
        Key.IsVisible = !UseFile && (_item.Security != WifiSecurity.Open || _item.Key is not null);
    }

    private void Browse()
    {
        if (Services.OpenFile("Profil Wi-Fi", Filter, _item.ProfileFile) is { } file)
        {
            File.Text = file;
        }
    }
}
