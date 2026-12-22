using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.Services.Desktop;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Presets;
using Ntlike.Core.Serialization;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Desktop;

/// <summary>Certificat importé dans un magasin de l'ordinateur.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Desktop.CertificateView</c>.</remarks>
public sealed partial class CertificateViewModel : AdditionRowViewModel
{
    internal const string Filter = "Certificats (*.cer;*.crt;*.der;*.pem;*.p7b;*.p7c;*.pfx;*.p12)|*.cer;*.crt;*.der;*.pem;*.p7b;*.p7c;*.pfx;*.p12|" + AdditionServices.AllFiles;

    private readonly CertificateAddition _item;

    /// <summary>Certificats du fichier.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCertificates))]
    private IReadOnlyList<CertificateFact> _certificates = [];

    public CertificateViewModel(CertificateAddition item, AdditionServices services)
        : base(services)
    {
        _item = item ?? throw new ArgumentNullException(nameof(item));
        File = PathField("path", "Fichier", () => _item.Path, v => _item.Path = v ?? string.Empty, Browse, @"{preset}\certificats\racine.cer");
        StoreIssue = Slot("store");
        Password = Secret("password", "Mot de passe", () => _item.Password, v => _item.Password = v);
        UpdatePassword();
    }

    public static IReadOnlyList<Choice<CertificateStoreKind>> Stores { get; } = Choices.ForEnum<CertificateStoreKind>(StoreName);

    public override object Model => _item;

    public override bool IsEnabled
    {
        get => _item.Enabled;
        set => Set(_item.Enabled, value, v => _item.Enabled = v);
    }

    public override string Kind => StoreName(_item.Store) ?? string.Empty;

    /// <summary>Fin de validité du certificat qui expire le premier.</summary>
    public override string Extra => Certificates.Count == 0 ? string.Empty : $"{Certificates.Min(c => c.ValidUntil):dd/MM/yyyy}";

    public TextFieldViewModel File { get; }

    public CertificateStoreKind Store
    {
        get => _item.Store;
        set => Set(_item.Store, value, v => _item.Store = v);
    }

    public IssueSlot StoreIssue { get; }

    public SecretInputViewModel Password { get; }

    public bool HasCertificates => Certificates.Count > 0;

    protected override string? NameText => Certificates.Count switch
    {
        0 => WinPath.GetFileName(_item.Path),
        1 => Certificates[0].Name,
        _ => $"{Certificates[0].Name} (+{Certificates.Count - 1})",
    };

    protected override string? SearchText => _item.Path + " " + string.Join(' ', Certificates.Select(c => c.Subject + " " + c.Thumbprint));

    public override object CloneModel() => NtlikeJson.Clone(_item);

    internal override AdditionQuery CreateQuery()
    {
        var item = NtlikeJson.Clone(_item);
        item.Enabled = true;
        return new AdditionQuery(new Preset { Additions = { Certificates = { item } } }, "additions.certificates[0]") { ReadFacts = CertificateFacts.Read };
    }

    protected override void ShowFacts(object? facts)
    {
        Certificates = facts as IReadOnlyList<CertificateFact> ?? [];
        var now = DateTime.Now;
        FactIssue = !IsEnabled ? null
            : Certificates.FirstOrDefault(c => c.ValidUntil < now) is { } expired ? new FieldIssue(IssueSeverity.Warning, $"Expiré le {expired.ValidUntil:dd/MM/yyyy}.", expired.Subject)
            : Certificates.FirstOrDefault(c => c.ValidFrom > now) is { } future ? new FieldIssue(IssueSeverity.Warning, $"Valable à partir du {future.ValidFrom:dd/MM/yyyy}.", future.Subject)
            : null;
    }

    protected override void OnEdited()
    {
        UpdatePassword();
        OnPropertyChanged(nameof(Store));
        base.OnEdited();
    }

    private static string? StoreName(CertificateStoreKind store) => store switch
    {
        CertificateStoreKind.Root => "Racines de confiance",
        CertificateStoreKind.IntermediateAuthority => "Autorités intermédiaires",
        CertificateStoreKind.TrustedPublisher => "Éditeurs approuvés",
        CertificateStoreKind.TrustedPeople => "Personnes autorisées",
        CertificateStoreKind.Disallowed => "Non autorisés",
        CertificateStoreKind.Personal => "Personnel",
        _ => null,
    };

    private void UpdatePassword() => Password.IsVisible = CertificateFacts.IsPfx(_item.Path) || _item.Password is not null;

    private void Browse()
    {
        if (Services.OpenFile("Certificat", Filter, _item.Path) is { } file)
        {
            File.Text = file;
        }
    }
}
