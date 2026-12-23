using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.Linux;
using Ntlike.App.Services.Unattend;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Shared;
using Ntlike.App.ViewModels.Unattend;
using Ntlike.Core.Linux.Domain;
using Ntlike.Core.Linux.Identity;
using IssueSlot = Ntlike.App.ViewModels.Desktop.IssueSlot;

namespace Ntlike.App.ViewModels.Linux;

/// <summary>Jonction au domaine (<c>linux.domain</c>).</summary>
public sealed partial class LinuxDomainViewModel : AdditionPageViewModel
{
    private const string KeyFilter = "Clés et fichiers de jonction (*.keytab;*.txt)|*.keytab;*.txt|" + AdditionServices.AllFiles;

    private readonly AdditionServices _services;
    private readonly DomainControllerTester _tester;
    private readonly LinuxSectionCheck _check;
    private readonly LatestTask _test = new();
    private readonly List<TextFieldViewModel> _fields = [];
    private string? _tested;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TestText))]
    private bool _isTesting;

    /// <summary>Résultat du dernier essai, effacé dès que le domaine change.</summary>
    [ObservableProperty]
    private TestOutcome? _testOutcome;

    /// <summary>Mot de passe du compte, ou à usage unique ; jamais affiché.</summary>
    [ObservableProperty]
    private SecretInputViewModel _password;

    public LinuxDomainViewModel(
        AdditionServices services,
        LinuxSectionChecker checker,
        DomainControllerTester tester,
        OfflineJoinService offlineJoin,
        IClipboardService clipboard,
        IHostEnvironment host,
        BusyService busy)
        : base(services.Session)
    {
        _services = services;
        _tester = tester ?? throw new ArgumentNullException(nameof(tester));
        _check = new LinuxSectionCheck(services.Session, checker);
        DomainName = Field("domain", "Domaine", () => Model.Domain, v => Model.Domain = v ?? string.Empty, "contoso.local");
        Account = Field("account", "Compte de jonction", () => Model.Account, v => Model.Account = v, @"CONTOSO\jonction");
        KeytabFile = Track("keytabFile", new TextFieldViewModel("Fichier de clés ou de djoin", () => Model.KeytabFile, TextFieldViewModel.Free(v => Model.KeytabFile = v), OnChanged)
        {
            Placeholder = @"{preset}\poste.keytab",
            ActionText = "Parcourir…",
            ActionCommand = new RelayCommand(BrowseKeytab),
        });
        OrganizationalUnit = Field("organizationalUnit", "Unité d'organisation", () => Model.OrganizationalUnit, v => Model.OrganizationalUnit = v, "OU=Postes,DC=contoso,DC=local");
        HostName = Field("linux.identity.hostName", "Nom de l'ordinateur", () => Identity.HostName, v => Identity.HostName = v, "poste-{SERIAL:8}");
        Server = Field("server", "Contrôleur de domaine", () => Model.Server, v => Model.Server = v, "Trouvé par le DNS");
        NetbiosDomain = Field("netbiosDomain", "Nom court du domaine", () => Model.NetbiosDomain, v => Model.NetbiosDomain = v, "Demandé au contrôleur");
        HomeFolder = Field("homeFolder", "Dossier personnel", () => Model.HomeFolder, v => Model.HomeFolder = v, "/home/%u", "%u : utilisateur, %d : domaine");
        Shell = Field("shell", "Interpréteur de commandes", () => Model.Shell, v => Model.Shell = v, "/bin/bash");
        ExtraLines = Track("extraLines", new TextFieldViewModel(
            "Lignes de sssd.conf ou smb.conf", () => string.Join('\n', Model.ExtraLines), TextFieldViewModel.Free(t => LinuxText.Replace(Model.ExtraLines, LinuxText.Lines(t))), OnChanged)
        {
            Placeholder = "ldap_search_base = OU=Siège,DC=contoso,DC=local",
            ToolTip = "Une ligne [section] ouvre une autre section",
        });
        JoinArguments = Field("joinArguments", "Arguments de jonction", () => Model.JoinArguments, v => Model.JoinArguments = v, "--use-ldaps", "Ajoutés à adcli, ou à net ads join");
        RetryCount = Number("retryCount", "Tentatives", () => Model.RetryCount, v => Model.RetryCount = v);
        RetryDelay = Number("retryDelaySeconds", "Attente (secondes)", () => Model.RetryDelaySeconds, v => Model.RetryDelaySeconds = v);
        _password = CreatePassword();

        Allow = Names("Utilisateurs et @groupes acceptés", () => Model.Allow, "Tous");
        Administrators = Names("Administrateurs : utilisateurs et @groupes", () => Model.Administrators, "Aucun");
        DnsServers = Names("Serveurs DNS du domaine", () => Model.DnsServers, "Ceux du réseau");
        AllowIssue = _check.Slot("linux.domain.allow");
        AdministratorsIssue = _check.Slot("linux.domain.administrators");
        DnsIssue = _check.Slot("linux.domain.dnsServers");
        WhenIssue = _check.Slot("linux.domain.when");
        ClientIssue = _check.Slot("linux.domain.client");
        PolicyIssue = _check.Slot("linux.domain.groupPolicyAccess");
        PasswordIssue = _check.Slot("linux.domain.password");
        Offline = new OfflineJoinViewModel(services.Session, offlineJoin, services.Dialogs, clipboard, host, busy, OnOfflineJoinCreated, new OfflineJoinTarget(
            () => Model.Domain,
            () => LinuxAccounts.HasToken(Identity.HostName) ? null : Identity.HostName?.Split('.')[0],
            () => Model.OrganizationalUnit,
            (machine, file) => (Identity.HostName, Model.KeytabFile) = (machine, file)));
        Load();
    }

    public override string Title => "Domaine";

    public override string Glyph => "\uE902";

    public override NavGroup Group => NavGroup.Configure;

    public override int Order => 80;

    public override PageSystems Systems => PageSystems.Linux;

    /// <summary>« Aucune » garde les réglages sans les appliquer.</summary>
    public IReadOnlyList<Choice<LinuxDomainMethod?>> Methods { get; } =
    [
        new(null, "Aucune"),
        new(LinuxDomainMethod.Account, "Avec un compte du domaine"),
        new(LinuxDomainMethod.OneTimePassword, "Avec un mot de passe à usage unique"),
        new(LinuxDomainMethod.Keytab, "Hors ligne, avec un fichier"),
    ];

    public Choice<LinuxDomainMethod?> Method
    {
        get => Methods.First(m => m.Value == (Model.Enabled ? Model.Method : null));
        set => Set(Method, value ?? Method, v =>
        {
            Model.Enabled = v.Value is not null;
            Model.Method = v.Value ?? Model.Method;
        });
    }

    public bool IsJoined => Model.Enabled;

    public bool IsOnline => Model.Method != LinuxDomainMethod.Keytab;

    public bool ShowsPassword => IsOnline || Model.Password is not null;

    public bool IsOffline => !IsOnline;

    private bool IsWithAccount => Model.Method == LinuxDomainMethod.Account;

    public IReadOnlyList<Choice<LinuxDomainTime>> Times { get; } = Choices.ForEnum<LinuxDomainTime>(t => t switch
    {
        LinuxDomainTime.Install => "À la fin de l'installation",
        LinuxDomainTime.Build => "À la construction, pour un seul poste",
        _ => "Au premier démarrage",
    });

    public LinuxDomainTime When
    {
        get => Model.When;
        set => Set(Model.When, value, v => Model.When = v);
    }

    public IReadOnlyList<Choice<LinuxDomainClient>> Clients { get; } = Choices.ForEnum<LinuxDomainClient>(c => c == LinuxDomainClient.Winbind ? "Winbind (Samba)" : "SSSD");

    public LinuxDomainClient Client
    {
        get => Model.Client;
        set => Set(Model.Client, value, v => Model.Client = v);
    }

    public TextFieldViewModel DomainName { get; }

    public TextFieldViewModel Account { get; }

    public TextFieldViewModel KeytabFile { get; }

    public TextFieldViewModel OrganizationalUnit { get; }

    /// <summary>Le même que celui de la page « Système » (<c>linux.identity.hostName</c>).</summary>
    public TextFieldViewModel HostName { get; }

    public TextFieldViewModel Server { get; }

    public TextFieldViewModel NetbiosDomain { get; }

    public TextFieldViewModel HomeFolder { get; }

    public TextFieldViewModel Shell { get; }

    public TextFieldViewModel ExtraLines { get; }

    public TextFieldViewModel JoinArguments { get; }

    public TextFieldViewModel RetryCount { get; }

    public TextFieldViewModel RetryDelay { get; }

    public StringListEditorViewModel Allow { get; }

    public StringListEditorViewModel Administrators { get; }

    public StringListEditorViewModel DnsServers { get; }

    public OfflineJoinViewModel Offline { get; }

    public bool PasswordlessSudo
    {
        get => Model.PasswordlessSudo;
        set => Set(Model.PasswordlessSudo, value, v => Model.PasswordlessSudo = v);
    }

    public bool ShortNames
    {
        get => Model.ShortNames;
        set => Set(Model.ShortNames, value, v => Model.ShortNames = v);
    }

    public bool CreateHomes
    {
        get => Model.CreateHomes;
        set => Set(Model.CreateHomes, value, v => Model.CreateHomes = v);
    }

    public bool OfflineLogin
    {
        get => Model.OfflineLogin;
        set => Set(Model.OfflineLogin, value, v => Model.OfflineLogin = v);
    }

    public bool GroupPolicyAccess
    {
        get => Model.GroupPolicyAccess;
        set => Set(Model.GroupPolicyAccess, value, v => Model.GroupPolicyAccess = v);
    }

    public bool DirectoryIds
    {
        get => Model.DirectoryIds;
        set => Set(Model.DirectoryIds, value, v => Model.DirectoryIds = v);
    }

    public bool DynamicDns
    {
        get => Model.DynamicDns;
        set => Set(Model.DynamicDns, value, v => Model.DynamicDns = v);
    }

    public bool TimeFromDomain
    {
        get => Model.TimeFromDomain;
        set => Set(Model.TimeFromDomain, value, v => Model.TimeFromDomain = v);
    }

    public bool InstallPackages
    {
        get => Model.InstallPackages;
        set => Set(Model.InstallPackages, value, v => Model.InstallPackages = v);
    }

    public bool KeepPassword
    {
        get => Model.KeepPassword;
        set => Set(Model.KeepPassword, value, v => Model.KeepPassword = v);
    }

    public IssueSlot AllowIssue { get; }

    public IssueSlot AdministratorsIssue { get; }

    public IssueSlot DnsIssue { get; }

    public IssueSlot WhenIssue { get; }

    public IssueSlot ClientIssue { get; }

    public IssueSlot PolicyIssue { get; }

    public IssueSlot PasswordIssue { get; }

    public string TestText => IsTesting ? "Arrêter" : "Tester";

    /// <summary>Fin de l'essai en cours.</summary>
    internal Task TestCompletion => _test.Completion;

    internal override Task Inspection => Task.WhenAll(base.Inspection, _check.Completion);

    protected override IReadOnlyList<AdditionListViewModel> Lists => [];

    private LinuxDomainOptions Model => Session.Preset.Linux.Domain;

    private LinuxIdentityOptions Identity => Session.Preset.Linux.Identity;

    private bool CanTest => Model.Domain.Trim().Length > 0;

    public override void OnDeactivated()
    {
        base.OnDeactivated();
        _check.Cancel();
        _test.Cancel();
    }

    protected override void Load()
    {
        base.Load();
        _fields.ForEach(f => f.Reload());
        Allow.Reload();
        Administrators.Reload();
        DnsServers.Reload();
        Password = CreatePassword();
        Offline.Load();
        Refresh();
        if (IsActive)
        {
            _ = _check.Start(TimeSpan.Zero);
        }
    }

    protected override void OnChanged()
    {
        base.OnChanged();
        Refresh();
        if (IsActive)
        {
            _ = _check.Start(EditDelay);
        }
    }

    /// <summary>Cherche un contrôleur du domaine et vérifie qu'il répond, depuis cet ordinateur. Pendant l'essai, l'arrête.</summary>
    [RelayCommand(CanExecute = nameof(CanTest))]
    private void Test()
    {
        if (IsTesting)
        {
            _test.Cancel();
            return;
        }

        var domain = Model.Domain.Trim();
        _tested = domain;
        TestOutcome = null;
        _ = _test.Start(async token =>
        {
            IsTesting = true;
            try
            {
                var outcome = await _tester.TestAsync(domain, token);
                token.ThrowIfCancellationRequested();
                TestOutcome = outcome;
            }
            finally
            {
                IsTesting = false;
            }
        });
    }

    private void OnOfflineJoinCreated()
    {
        KeytabFile.Reload();
        HostName.Reload();
        OnChanged();
    }

    private void Refresh()
    {
        TestCommand.NotifyCanExecuteChanged();
        if (_tested is not null && _tested != Model.Domain.Trim())
        {
            _tested = null;
            _test.Cancel();
            TestOutcome = null;
        }

        // Un champ sans objet reste visible tant qu'il est rempli.
        Account.IsVisible = IsWithAccount || Model.Account is not null;
        KeytabFile.IsVisible = IsOffline || Model.KeytabFile is not null;
        OrganizationalUnit.IsVisible = IsWithAccount || Model.OrganizationalUnit is not null;
        HomeFolder.Placeholder = Model.ShortNames ? "/home/%u" : "/home/%u@%d";
        Password.Label = Model.Method == LinuxDomainMethod.OneTimePassword ? "Mot de passe à usage unique" : "Mot de passe";
        Offline.Refresh();
        OnPropertyChanged(string.Empty);
    }

    private void Set<T>(T current, T value, Action<T> write)
    {
        if (!EqualityComparer<T>.Default.Equals(current, value))
        {
            write(value);
            OnChanged();
        }
    }

    private void BrowseKeytab()
    {
        if (_services.OpenFile(KeytabFile.Label, KeyFilter, KeytabFile.Text) is { } file)
        {
            KeytabFile.Text = file;
        }
    }

    private SecretInputViewModel CreatePassword() => new("Mot de passe", _services.Secrets, () => Model.Password, v => Model.Password = v, OnChanged);

    private TextFieldViewModel Field(string property, string label, Func<string?> read, Action<string?> write, string? placeholder = null, string? toolTip = null) =>
        Track(property, new TextFieldViewModel(label, read, TextFieldViewModel.Free(write), OnChanged) { Placeholder = placeholder, ToolTip = toolTip });

    private TextFieldViewModel Number(string property, string label, Func<int> read, Action<int> write) =>
        Track(property, new TextFieldViewModel(label, () => read().ToString(CultureInfo.InvariantCulture), TextFieldViewModel.Number(write), OnChanged));

    private TextFieldViewModel Track(string property, TextFieldViewModel field)
    {
        _fields.Add(field);
        return _check.Track(property.StartsWith("linux.", StringComparison.Ordinal) ? property : "linux.domain." + property, field);
    }

    private StringListEditorViewModel Names(string header, Func<List<string>> list, string empty) => new(list, OnChanged, ignoreCase: false) { Header = header, EmptyText = empty };
}
