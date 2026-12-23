using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Network;

namespace Ntlike.App.ViewModels.Linux;

/// <summary>Réseau Wi-Fi (<c>linux.network.wifi</c>).</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Linux.LinuxWifiView</c>.</remarks>
public sealed class LinuxWifiViewModel : LinuxRowViewModel<LinuxWifi>
{
    private const string AuthorityFilter = "Certificats (*.crt;*.cer;*.pem;*.der)|*.crt;*.cer;*.pem;*.der|" + AdditionServices.AllFiles;
    private const string CertificateFilter = "Certificats avec clé (*.p12;*.pfx)|*.p12;*.pfx|" + AdditionServices.AllFiles;

    public LinuxWifiViewModel(LinuxWifi item, AdditionServices services)
        : base(item, services, "linux.network.wifi")
    {
        // Les espaces de bord font partie du nom d'un réseau.
        Ssid = Track("ssid", new TextFieldViewModel("Nom du réseau (SSID)", () => Item.Ssid, WriteSsid, OnEdited) { Placeholder = "Contoso" });
        Identity = Field("identity", "Identifiant", () => Item.Identity, v => Item.Identity = v, "poste@contoso.com");
        Key = Secret("key", "Clé", () => Item.Key, v => Item.Key = v);
        AuthorityFile = PathField("authorityFile", "Autorité de certification", () => Item.AuthorityFile, v => Item.AuthorityFile = v, () => Browse(AuthorityFile!, AuthorityFilter), @"{preset}\radius.crt");
        CertificateFile = PathField("certificateFile", "Certificat du poste", () => Item.CertificateFile, v => Item.CertificateFile = v, () => Browse(CertificateFile!, CertificateFilter), @"{preset}\poste.p12");
        Update();
    }

    public IReadOnlyList<Choice<LinuxWifiSecurity>> Securities { get; } = Choices.ForEnum<LinuxWifiSecurity>(SecurityName);

    public override string Kind => SecurityName(Item.Security);

    public TextFieldViewModel Ssid { get; }

    public LinuxWifiSecurity Security
    {
        get => Item.Security;
        set => Set(Item.Security, value, v => Item.Security = v);
    }

    public TextFieldViewModel Identity { get; }

    public SecretInputViewModel Key { get; }

    public TextFieldViewModel AuthorityFile { get; }

    public TextFieldViewModel CertificateFile { get; }

    public bool Hidden
    {
        get => Item.Hidden;
        set => Set(Item.Hidden, value, v => Item.Hidden = v);
    }

    public bool AutoConnect
    {
        get => Item.AutoConnect;
        set => Set(Item.AutoConnect, value, v => Item.AutoConnect = v);
    }

    protected override string? NameText => Item.Ssid;

    protected override string? SearchText => Item.Identity;

    protected override IEnumerable<string?> Files => IsEnterprise ? [Item.AuthorityFile, Item.CertificateFile] : [];

    private bool IsEnterprise => Item.Security is LinuxWifiSecurity.Enterprise or LinuxWifiSecurity.EnterpriseCertificate;

    protected override void Put(LinuxOptions options, LinuxWifi item) => options.Network.Wifi.Add(item);

    protected override void OnEdited()
    {
        Update();
        OnPropertyChanged(nameof(Security));
        base.OnEdited();
    }

    private static string SecurityName(LinuxWifiSecurity security) => security switch
    {
        LinuxWifiSecurity.Open => "Ouvert",
        LinuxWifiSecurity.Wpa3 => "WPA3 personnel",
        LinuxWifiSecurity.Enterprise => "Entreprise (PEAP)",
        LinuxWifiSecurity.EnterpriseCertificate => "Entreprise (EAP-TLS)",
        _ => "WPA2 personnel",
    };

    private string? WriteSsid(string text)
    {
        Item.Ssid = text;
        return null;
    }

    /// <summary>Un champ sans objet reste visible tant qu'il est rempli.</summary>
    private void Update()
    {
        Key.IsVisible = Item.Security != LinuxWifiSecurity.Open || Item.Key is not null;
        Key.Label = IsEnterprise ? "Mot de passe" : "Clé";
        Identity.IsVisible = IsEnterprise || Item.Identity is not null;
        AuthorityFile.IsVisible = IsEnterprise || Item.AuthorityFile is not null;
        CertificateFile.IsVisible = Item.Security == LinuxWifiSecurity.EnterpriseCertificate || Item.CertificateFile is not null;
    }

    private void Browse(TextFieldViewModel field, string filter)
    {
        if (Services.OpenFile(field.Label, filter, field.Text) is { } file)
        {
            field.Text = file;
        }
    }
}
