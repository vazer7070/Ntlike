using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.Linux;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Registration;
using Ntlike.Core.Security;

namespace Ntlike.App.ViewModels.Linux;

/// <summary>Services, dépôts ou modules activés ou désactivés, avec les noms usuels de l'éditeur.</summary>
public sealed class LinuxSubscriptionItemsViewModel
{
    internal LinuxSubscriptionItemsViewModel(string header, string emptyText, Func<List<string>> list, Action changed, IReadOnlyList<Choice<string>> known)
    {
        Known = known;
        Editor = new StringListEditorViewModel(list, changed, ignoreCase: false) { Header = header, EmptyText = emptyText };
    }

    public StringListEditorViewModel Editor { get; }

    /// <summary>Noms usuels ; vide sans éditeur connu.</summary>
    public IReadOnlyList<Choice<string>> Known { get; }

    public bool HasKnown => Known.Count > 0;

    public bool IsVisible { get; internal init; } = true;

    public IssueSlot Issue { get; internal init; } = new();
}

/// <summary>Abonnement à l'éditeur de la distribution (<c>linux.registration</c>) : Ubuntu Pro, Red Hat, SUSE.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Linux.LinuxRegistrationView</c>.</remarks>
public sealed partial class LinuxRegistrationViewModel : ObservableObject
{
    private const string Root = "linux.registration";
    private readonly AdditionServices _services;
    private readonly LinuxSectionChecker _checker;
    private readonly IReadOnlyList<ISecretProtector> _protectors;
    private LinuxSectionCheck _check;
    private LinuxPublisher _chosen;
    private LinuxPublisher? _shown;
    private bool _isActive;

    internal LinuxRegistrationViewModel(AdditionServices services, LinuxSectionChecker checker, IEnumerable<ISecretProtector> protectors)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _checker = checker ?? throw new ArgumentNullException(nameof(checker));
        _protectors = [.. protectors];
        _chosen = Guess();
        Build();
        services.Session.PresetReplaced += (_, _) =>
        {
            _chosen = Guess();
            Build();
        };
        services.Session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ProjectSession.LinuxImage))
            {
                Build();
            }
        };
    }

    /// <summary>L'image a un éditeur, ou le preset contient un abonnement.</summary>
    [ObservableProperty]
    private bool _isVisible;

    /// <summary>Sans image, l'éditeur dont les champs s'affichent est à choisir.</summary>
    public bool ShowPublishers => Image is null;

    public IReadOnlyList<Choice<LinuxPublisher>> Publishers { get; } = Choices.ForEnum<LinuxPublisher>(LinuxRegistration.Name);

    public LinuxPublisher Publisher
    {
        get => _chosen;
        set
        {
            if (_chosen != value)
            {
                _chosen = value;
                Build();
            }
        }
    }

    public SecretFieldViewModel Key { get; private set; }

    /// <summary>L'image a un éditeur, ou le preset a une clé.</summary>
    public bool ShowKey { get; private set; }

    /// <summary>L'image a un éditeur : le moment est à choisir.</summary>
    public bool ShowWhen { get; private set; }

    public TextFieldViewModel Organization { get; private set; }

    public TextFieldViewModel Account { get; private set; }

    public SecretFieldViewModel Password { get; private set; }

    /// <summary>Le compte est utile à cet éditeur, ou rempli.</summary>
    public bool ShowPassword { get; private set; }

    public TextFieldViewModel Email { get; private set; }

    public TextFieldViewModel Server { get; private set; }

    public TextFieldViewModel ServerCertificate { get; private set; }

    public LinuxSubscriptionItemsViewModel Enabled { get; private set; }

    public LinuxSubscriptionItemsViewModel Disabled { get; private set; }

    public IReadOnlyList<Choice<LinuxRegistrationTime>> Times { get; } =
        Choices.ForEnum<LinuxRegistrationTime>(t => t == LinuxRegistrationTime.Install ? "Fin de l'installation" : "Premier démarrage");

    public LinuxRegistrationTime When
    {
        get => Options.When;
        set
        {
            if (Options.When != value)
            {
                Options.When = value;
                OnPropertyChanged();
                OnEdited();
            }
        }
    }

    /// <summary>Remarque sur l'abonnement entier.</summary>
    public IssueSlot Issue { get; private set; }

    public IssueSlot KeyIssue { get; private set; }

    public IssueSlot PasswordIssue { get; private set; }

    public IssueSlot WhenIssue { get; private set; }

    /// <summary>Délai avant un contrôle pendant une saisie (nul dans les tests).</summary>
    internal TimeSpan EditDelay { get; set; } = TimeSpan.FromMilliseconds(300);

    /// <summary>Fin du contrôle en cours.</summary>
    internal Task Checking => _check.Completion;

    private LinuxImageInfo? Image => _services.Session.LinuxImage;

    private LinuxRegistrationOptions Options => _services.Session.Preset.Linux.Registration;

    internal Task ActivateAsync()
    {
        _isActive = true;
        return Check(TimeSpan.Zero);
    }

    internal void Deactivate()
    {
        _isActive = false;
        _check.Cancel();
    }

    /// <summary>Le preset a changé dans un autre onglet.</summary>
    internal void OnOptionsChanged() => Check(EditDelay);

    /// <summary>Éditeur dont les champs s'affichent ; null si l'image n'en a pas. Satellite et Foreman servent toute la famille Red Hat.</summary>
    private LinuxPublisher? Find() => Image is not { } image ? _chosen
        : LinuxRegistration.Of(image, Options) ?? (image.Family == LinuxFamily.RedHat ? LinuxPublisher.RedHat : null);

    /// <summary>Éditeur que le contenu du preset désigne, faute d'image.</summary>
    private LinuxPublisher Guess() => Has(Options.Organization) || Has(Options.Account) || Options.Password is not null ? LinuxPublisher.RedHat
        : Has(Options.Email) ? LinuxPublisher.Suse
        : LinuxPublisher.Ubuntu;

    /// <summary>Refait les champs : leurs noms sont ceux de l'éditeur.</summary>
    [System.Diagnostics.CodeAnalysis.MemberNotNull(nameof(_check), nameof(Key), nameof(Organization), nameof(Account), nameof(Password), nameof(Email), nameof(Server))]
    [System.Diagnostics.CodeAnalysis.MemberNotNull(nameof(ServerCertificate), nameof(Enabled), nameof(Disabled), nameof(Issue), nameof(KeyIssue), nameof(PasswordIssue), nameof(WhenIssue))]
    private void Build()
    {
        _check?.Cancel();
        _check = new LinuxSectionCheck(_services.Session, _checker);
        var publisher = Find();
        _shown = publisher;
        var isRedHat = publisher == LinuxPublisher.RedHat;
        Issue = _check.Slot(Root, items: false);
        KeyIssue = _check.Slot(Root + ".key");
        PasswordIssue = _check.Slot(Root + ".password");
        WhenIssue = _check.Slot(Root + ".when");
        Key = new(publisher is { } known ? LinuxRegistration.KeyName(known) : "Clé", () => Options.Key, v => Options.Key = v, _protectors, OnEdited);
        (ShowKey, ShowWhen) = (publisher is not null || Options.Key is not null, publisher is not null);
        Organization = Text("organization", "Organisation", o => o.Organization, (o, v) => o.Organization = v, isRedHat);
        Account = Text("account", "Compte", o => o.Account, (o, v) => o.Account = v, isRedHat);
        Password = new("Mot de passe", () => Options.Password, v => Options.Password = v, _protectors, OnEdited);
        ShowPassword = isRedHat || Options.Password is not null;
        Email = Text("email", "Adresse électronique", o => o.Email, (o, v) => o.Email = v, publisher == LinuxPublisher.Suse);
        Server = Text(
            "server",
            publisher switch { LinuxPublisher.RedHat => "Serveur Satellite ou Foreman", LinuxPublisher.Suse => "Serveur RMT", LinuxPublisher.Ubuntu => "Serveur de contrats", _ => "Serveur" },
            o => o.Server,
            (o, v) => o.Server = v,
            publisher is not null);
        Server.Placeholder = publisher switch { LinuxPublisher.RedHat => "satellite.exemple.fr", LinuxPublisher.Suse => "https://rmt.exemple.fr", _ => "https://contrats.exemple.fr" };
        ServerCertificate = _check.Track(Root + ".serverCertificate", new(
            "Autorité de certification du serveur", () => Options.ServerCertificate, TextFieldViewModel.Free(v => Options.ServerCertificate = v), OnEdited)
        {
            ActionText = "Parcourir…",
            ActionCommand = new RelayCommand(BrowseCertificate),
            IsVisible = publisher is not null || Has(Options.ServerCertificate),
        });
        var names = Names(publisher, Image);
        var (enabled, disabled, none) = publisher switch
        {
            LinuxPublisher.Ubuntu => ("Services activés", "Services désactivés", "Aucun service"),
            LinuxPublisher.Suse => ("Modules et extensions activés", "Modules et extensions désactivés", "Aucun module"),
            _ => ("Dépôts activés", "Dépôts désactivés", "Aucun dépôt"),
        };
        Enabled = new(enabled, none, () => Options.Enable, OnEdited, names) { Issue = _check.Slot(Root + ".enable"), IsVisible = publisher is not null || Options.Enable.Count > 0 };
        Disabled = new(disabled, none, () => Options.Disable, OnEdited, names) { Issue = _check.Slot(Root + ".disable"), IsVisible = publisher is not null || Options.Disable.Count > 0 };
        IsVisible = publisher is not null || Options.HasContent;
        OnPropertyChanged(string.Empty);
        Check(TimeSpan.Zero);
    }

    private TextFieldViewModel Text(string property, string label, Func<LinuxRegistrationOptions, string?> read, Action<LinuxRegistrationOptions, string?> write, bool isUsed) =>
        _check.Track($"{Root}.{property}", new(label, () => read(Options), TextFieldViewModel.Free(v => write(Options, v)), OnEdited) { IsVisible = isUsed || Has(read(Options)) });

    private void BrowseCertificate()
    {
        if (_services.OpenFile("Autorité de certification", "Certificats (*.pem;*.crt;*.cer)|*.pem;*.crt;*.cer|" + AdditionServices.AllFiles, Options.ServerCertificate) is { } file)
        {
            ServerCertificate.Text = file;
        }
    }

    private void OnEdited()
    {
        _services.Session.MarkDirty();
        if (Find() != _shown)
        {
            // Le serveur du site décide de l'éditeur d'une distribution proche de RHEL.
            Build();
        }
        else
        {
            Check(EditDelay);
        }
    }

    private Task Check(TimeSpan delay) => _isActive ? _check.Start(delay) : Task.CompletedTask;

    /// <summary>Noms usuels de l'éditeur, écrits pour la version et l'architecture de l'image.</summary>
    private static IReadOnlyList<Choice<string>> Names(LinuxPublisher? publisher, LinuxImageInfo? image)
    {
        switch (publisher)
        {
            case LinuxPublisher.Ubuntu:
                return
                [
                    new("esm-infra", "Correctifs étendus du système (esm-infra)"), new("esm-apps", "Correctifs étendus des applications (esm-apps)"),
                    new("livepatch", "Correctifs du noyau sans redémarrage (livepatch)"), new("usg", "Durcissement CIS et DISA (usg)"),
                    new("fips-updates", "Chiffrement FIPS à jour (fips-updates)"), new("landscape", "Gestion Landscape (landscape)"),
                    new("realtime-kernel", "Noyau temps réel (realtime-kernel)"), new("ros", "Correctifs ROS (ros)"),
                ];
            case LinuxPublisher.RedHat:
                var major = image?.Version?.Split('.')[0] is { Length: > 0 } version ? version : "10";
                var machine = image?.Architecture switch { null or "" or "amd64" => "x86_64", "arm64" => "aarch64", var other => other };
                return
                [
                    new($"codeready-builder-for-rhel-{major}-{machine}-rpms", "CodeReady Builder"),
                    new($"rhel-{major}-for-{machine}-supplementary-rpms", "Supplementary"),
                    new($"rhel-{major}-for-{machine}-highavailability-rpms", "High Availability"),
                    new($"rhel-{major}-for-{machine}-nfv-rpms", "Real Time (NFV)"),
                    new($"rhel-{major}-for-{machine}-appstream-rpms", "AppStream"),
                ];
            case LinuxPublisher.Suse when image?.Version?.StartsWith("16", StringComparison.Ordinal) != true:
                return
                [
                    new("sle-module-desktop-applications", "Desktop Applications"), new("sle-module-development-tools", "Development Tools"),
                    new("sle-module-containers", "Containers"), new("sle-module-server-applications", "Server Applications"),
                    new("sle-module-web-scripting", "Web and Scripting"), new("sle-module-python3", "Python 3"), new("PackageHub", "Package Hub"),
                ];
            case LinuxPublisher.Suse:
                return [new("PackageHub", "Package Hub")];
            default:
                return [];
        }
    }

    private static bool Has(string? value) => !string.IsNullOrWhiteSpace(value);
}
