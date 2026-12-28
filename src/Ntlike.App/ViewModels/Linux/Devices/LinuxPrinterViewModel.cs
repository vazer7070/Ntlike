using Ntlike.App.Services.Desktop;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.Linux.Rows;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Devices;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Presets;
using Ntlike.Core.Serialization;

namespace Ntlike.App.ViewModels.Linux.Devices;

/// <summary>Imprimante (<c>linux.printers</c>).</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Linux.Devices.LinuxPrinterView</c>.</remarks>
public sealed class LinuxPrinterViewModel : LinuxRowViewModel<LinuxPrinterOptions>
{
    private const string Filter = "Pilotes (*.ppd;*.ppd.gz)|*.ppd;*.ppd.gz|" + AdditionServices.AllFiles;

    public LinuxPrinterViewModel(LinuxPrinterOptions item, AdditionServices services)
        : base(item, services, "linux.printers")
    {
        PrinterName = Field("name", "Nom", () => Item.Name, v => Item.Name = v ?? string.Empty, "Accueil");
        Address = Field("address", "Adresse", () => Item.Address, v => Item.Address = v ?? string.Empty, "192.168.1.20", toolTip: @"192.168.1.20, ipp://, socket://, lpd://, smb://, usb:// ou \\serveur\imprimante");
        Driver = new RowSuggestion(Field("model", "Pilote", () => Item.Model, v => Item.Model = v, "Automatique (IPP Everywhere)", toolTip: "Nom du modèle, identifiant de « lpinfo -m » ou raw"));
        PpdFile = PathField("ppdFile", "Fichier du pilote (.ppd)", () => Item.PpdFile, v => Item.PpdFile = v, Browse, @"{preset}\imprimante.ppd");
        Packages = new RowNames("Paquets du pilote", () => Item.Packages, OnEdited) { Placeholder = "hplip" };
        Location = Field("location", "Emplacement", () => Item.Location, v => Item.Location = v, "Hall, étage 2");
        Description = Field("description", "Nom affiché", () => Item.Description, v => Item.Description = v);
        PaperSize = new RowSuggestion(Field("paperSize", "Papier", () => Item.PaperSize, v => Item.PaperSize = v, "Celui du pilote")) { Choices = Papers };
        Options = Several("options", "Autres options", () => Item.Options, "InputSlot=Tray2", ';');
        Allow = Several("allow", "Utilisateurs et @groupes autorisés", () => Item.Allow, "Tous", ';', ',');
        Deny = Several("deny", "Utilisateurs et @groupes refusés", () => Item.Deny, "Personne", ';', ',');
        Account = Field("account", "Compte", () => Item.Account, v => Item.Account = v, @"EXEMPLE\impression");
        Password = Secret("password", "Mot de passe", () => Item.Password, v => Item.Password = v);
        SignInIssue = Slot("signIn");
        DefaultIssue = Slot("isDefault");
        SharedIssue = Slot("shared");
        Update();
    }

    /// <summary>Cas courants.</summary>
    public static IReadOnlyList<Choice<Func<object>>> Templates { get; } =
    [
        new(() => new LinuxPrinterOptions(), "Imprimante réseau"),
        new(() => new LinuxPrinterOptions { Model = "Generic PostScript Printer" }, "Imprimante réseau ancienne (port 9100)"),
        new(() => new LinuxPrinterOptions { Address = @"\\", Model = "Generic PostScript Printer", SignIn = LinuxPrinterSignIn.Account }, "Imprimante d'un serveur Windows"),
        new(() => new LinuxPrinterOptions { Address = "ipp://" }, "Imprimante d'un serveur CUPS"),
    ];

    public IReadOnlyList<Choice<LinuxPrinterSides>> Sides { get; } = Choices.ForEnum<LinuxPrinterSides>(s => s switch
    {
        LinuxPrinterSides.OneSided => "Recto",
        LinuxPrinterSides.LongEdge => "Recto-verso, grand côté",
        LinuxPrinterSides.ShortEdge => "Recto-verso, petit côté",
        _ => "Celles du pilote",
    });

    public IReadOnlyList<Choice<bool?>> Colors { get; } = [new(null, "Celles du pilote"), new(true, "Couleur"), new(false, "Noir et blanc")];

    public IReadOnlyList<Choice<LinuxPrinterSignIn>> SignIns { get; } = Choices.ForEnum<LinuxPrinterSignIn>(s => s switch
    {
        LinuxPrinterSignIn.Account => "Compte commun",
        LinuxPrinterSignIn.Ask => "Demandée à l'impression",
        LinuxPrinterSignIn.Kerberos => "Ticket Kerberos de l'utilisateur",
        _ => "Aucune",
    });

    public override string Kind => Item.Address;

    public override string Extra => Item.PpdFile is { Length: > 0 } file ? file[(file.LastIndexOfAny(['\\', '/']) + 1)..] : Item.Model ?? "Automatique";

    public TextFieldViewModel PrinterName { get; }

    public TextFieldViewModel Address { get; }

    public RowSuggestion Driver { get; }

    public TextFieldViewModel PpdFile { get; }

    public RowNames Packages { get; }

    public TextFieldViewModel Location { get; }

    public TextFieldViewModel Description { get; }

    public RowSuggestion PaperSize { get; }

    public LinuxPrinterSides TwoSided
    {
        get => Item.TwoSided;
        set => Set(Item.TwoSided, value, v => Item.TwoSided = v);
    }

    /// <summary>Choix entier : une liste déroulante ne sait pas chercher une valeur null.</summary>
    public Choice<bool?> Color
    {
        get => Colors.First(c => c.Value == Item.Color);
        set => Set(Item.Color, value is null ? Item.Color : value.Value, v => Item.Color = v);
    }

    public TextFieldViewModel Options { get; }

    public bool IsDefault
    {
        get => Item.IsDefault;
        set => Set(Item.IsDefault, value, v => Item.IsDefault = v);
    }

    public bool Shared
    {
        get => Item.Shared;
        set => Set(Item.Shared, value, v => Item.Shared = v);
    }

    public TextFieldViewModel Allow { get; }

    public TextFieldViewModel Deny { get; }

    public LinuxPrinterSignIn SignIn
    {
        get => Item.SignIn;
        set => Set(Item.SignIn, value, v => Item.SignIn = v);
    }

    public TextFieldViewModel Account { get; }

    public SecretInputViewModel Password { get; }

    public IssueSlot SignInIssue { get; }

    public IssueSlot DefaultIssue { get; }

    public IssueSlot SharedIssue { get; }

    protected override string? NameText => Item.Name;

    protected override string? SearchText => string.Join(' ', Item.Location, Item.Description, Item.Model);

    protected override IEnumerable<string?> Files => [Item.PpdFile];

    private static IReadOnlyList<Choice<string>> Papers { get; } = [.. new[] { "A4", "A3", "A5", "A6", "B5", "Letter", "Legal", "Tabloid" }.Select(p => new Choice<string>(p, p))];

    /// <summary>L'imprimante à sa place dans la liste : son nom, le partage et le ticket dépendent du reste du preset.</summary>
    internal override AdditionQuery CreateQuery()
    {
        var linux = Services.Session.Preset.Linux;
        var query = base.CreateQuery();
        var index = linux.Printers.IndexOf(Item);
        if (index < 0)
        {
            return query;
        }

        var options = query.Sections.Linux;
        options.Printers = [.. linux.Printers.Select(NtlikeJson.Clone)];
        options.Domain.Enabled = linux.Domain.HasKerberos;
        options.Security.Firewall = NtlikeJson.Clone(linux.Security.Firewall);
        return query with { ItemPath = FormattableString.Invariant($"linux.printers[{index}]") };
    }

    protected override void Put(LinuxOptions options, LinuxPrinterOptions item) => options.Printers.Add(item);

    protected override void OnEdited()
    {
        Update();
        OnPropertyChanged(nameof(TwoSided));
        OnPropertyChanged(nameof(Color));
        OnPropertyChanged(nameof(SignIn));
        base.OnEdited();
    }

    /// <summary>L'image a pu changer depuis une autre page.</summary>
    protected override void Refresh()
    {
        if (DriverPackages(Services.Session.LinuxImage?.Family) is var packages && !packages.SequenceEqual(Packages.Choices))
        {
            Packages.Choices = packages;
        }

        base.Refresh();
    }

    private TextFieldViewModel Several(string property, string label, Func<List<string>> list, string placeholder, params char[] separators) => Field(
        property,
        label,
        () => string.Join(" ; ", list()),
        text =>
        {
            list().Clear();
            list().AddRange((text ?? string.Empty).Split([.. separators, '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.Ordinal));
        },
        placeholder);

    /// <summary>Un champ sans objet reste visible tant qu'il est rempli.</summary>
    private void Update()
    {
        Description.Placeholder = Item.Name;
        Account.IsVisible = Item.SignIn == LinuxPrinterSignIn.Account || Item.Account is not null;
        Password.IsVisible = Item.SignIn == LinuxPrinterSignIn.Account || Item.Password is not null;
        Deny.IsVisible = Item.Allow.Count == 0 || Item.Deny.Count > 0;
    }

    private void Browse()
    {
        if (Services.OpenFile(PpdFile.Label, Filter, PpdFile.Text) is { } file)
        {
            PpdFile.Text = file;
        }
    }

    /// <summary>Paquets de pilotes des dépôts de chaque famille.</summary>
    private static IReadOnlyList<Choice<string>> DriverPackages(LinuxFamily? family) => family switch
    {
        LinuxFamily.Debian =>
        [
            new("printer-driver-all", "printer-driver-all", "Pilotes libres courants"),
            new("printer-driver-brlaser", "printer-driver-brlaser", "Brother"),
            new("printer-driver-escpr", "printer-driver-escpr", "Epson"),
            new("printer-driver-gutenprint", "printer-driver-gutenprint", "Canon, Epson et autres"),
            new("hplip", "hplip", "HP"),
            new("printer-driver-postscript-hp", "printer-driver-postscript-hp", "HP PostScript"),
            new("printer-driver-splix", "printer-driver-splix", "Samsung, Xerox, Dell"),
            new("printer-driver-foo2zjs", "printer-driver-foo2zjs", "HP et Konica Minolta à bas prix"),
            new("printer-driver-ptouch", "printer-driver-ptouch", "Étiquettes Brother"),
            new("printer-driver-cups-pdf", "printer-driver-cups-pdf", "Imprimante PDF"),
            new("openprinting-ppds", "openprinting-ppds", "Fichiers PostScript des fabricants"),
            new("foomatic-db-compressed-ppds", "foomatic-db-compressed-ppds", "Base Foomatic"),
        ],
        LinuxFamily.RedHat =>
        [
            new("hplip", "hplip", "HP"),
            new("gutenprint-cups", "gutenprint-cups", "Canon, Epson et autres"),
            new("foomatic-db-ppds", "foomatic-db-ppds", "Fichiers PostScript des fabricants"),
        ],
        LinuxFamily.Suse =>
        [
            new("hplip", "hplip", "HP"),
            new("gutenprint", "gutenprint", "Canon, Epson et autres"),
            new("splix", "splix", "Samsung, Xerox, Dell"),
        ],
        LinuxFamily.Arch =>
        [
            new("hplip", "hplip", "HP"),
            new("gutenprint", "gutenprint", "Canon, Epson et autres"),
            new("splix", "splix", "Samsung, Xerox, Dell"),
            new("foomatic-db-ppds", "foomatic-db-ppds", "Fichiers PostScript des fabricants"),
            new("cups-pdf", "cups-pdf", "Imprimante PDF"),
        ],
        _ => [],
    };
}
