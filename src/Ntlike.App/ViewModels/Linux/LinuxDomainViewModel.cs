using System.Globalization;
using System.Text.Json;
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
using Ntlike.Core.Planning;
using Ntlike.Core.Security;
using Ntlike.Core.Serialization;
using IssueSlot = Ntlike.App.ViewModels.Desktop.IssueSlot;

namespace Ntlike.App.ViewModels.Linux;

/// <summary>Active Directory, FreeIPA ou LDAP (<c>linux.domain</c>).</summary>
public sealed partial class LinuxDomainViewModel : AdditionPageViewModel
{
    private const string KeyFilter = "Clés et fichiers de jonction (*.keytab;*.txt)|*.keytab;*.txt|" + AdditionServices.AllFiles;

    private const string AuthorityFilter = "Certificats (*.crt;*.cer;*.pem;*.der;*.p7b)|*.crt;*.cer;*.pem;*.der;*.p7b|" + AdditionServices.AllFiles;

    private readonly AdditionServices _services;
    private readonly LinuxDirectoryTester _tester;
    private readonly ISecretResolver _secrets;
    private readonly IPlanInputs _inputs;
    private readonly LinuxSectionCheck _check;
    private readonly LatestTask _test = new();
    private readonly List<TextFieldViewModel> _fields = [];
    private string? _tested;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TestText))]
    private bool _isTesting;

    /// <summary>Résultat du dernier essai, effacé dès que ce qu'il a lu change.</summary>
    [ObservableProperty]
    private TestOutcome? _testOutcome;

    /// <summary>Mot de passe du compte, ou à usage unique ; jamais affiché.</summary>
    [ObservableProperty]
    private SecretInputViewModel _password;

    public LinuxDomainViewModel(
        AdditionServices services,
        LinuxSectionChecker checker,
        LinuxDirectoryTester tester,
        ISecretResolver secrets,
        IPlanInputs inputs,
        OfflineJoinService offlineJoin,
        IClipboardService clipboard,
        IHostEnvironment host,
        BusyService busy)
        : base(services.Session)
    {
        _services = services;
        _tester = tester ?? throw new ArgumentNullException(nameof(tester));
        _secrets = secrets ?? throw new ArgumentNullException(nameof(secrets));
        _inputs = inputs ?? throw new ArgumentNullException(nameof(inputs));
        _check = new LinuxSectionCheck(services.Session, checker);
        DomainName = Field("domain", "Domaine", () => Model.Domain, v => Model.Domain = v ?? string.Empty, "contoso.local");
        Account = Field("account", "Compte de jonction", () => Model.Account, v => Model.Account = v, @"CONTOSO\jonction");
        Reader = Field("account", "Compte de lecture", () => Model.Account, v => Model.Account = v, "Anonyme", "Nom complet : cn=lecture,dc=contoso,dc=local");
        KeytabFile = File("keytabFile", "Fichier de clés ou de djoin", () => Model.KeytabFile, v => Model.KeytabFile = v, KeyFilter, @"{preset}\poste.keytab");
        HostKeys = File("keytabFile", "Fichier de clés", () => Model.KeytabFile, v => Model.KeytabFile = v, KeyFilter, @"{preset}\poste.keytab");
        CertificateAuthority = File("certificateAuthority", "Certificat de l'autorité", () => Model.CertificateAuthority, v => Model.CertificateAuthority = v, AuthorityFilter);
        Realm = Field("realm", "Domaine Kerberos", () => Model.Realm, v => Model.Realm = v);
        SearchBase = Field("ldap.searchBase", "Base de recherche", () => Ldap.SearchBase, v => Ldap.SearchBase = v);
        KerberosServer = Field("ldap.kerberosServer", "Serveur Kerberos", () => Ldap.KerberosServer, v => Ldap.KerberosServer = v, "Trouvé par le DNS");
        AccessFilter = Field("ldap.accessFilter", "Filtre LDAP des comptes acceptés", () => Ldap.AccessFilter, v => Ldap.AccessFilter = v, "(memberOf=cn=postes,ou=groups,dc=contoso,dc=local)");
        AutomountLocation = Field("automountLocation", "Emplacement des dossiers montés", () => Model.AutomountLocation, v => Model.AutomountLocation = v, "Aucun", "Automontage de FreeIPA : default, par exemple");
        OrganizationalUnit = Field("organizationalUnit", "Unité d'organisation", () => Model.OrganizationalUnit, v => Model.OrganizationalUnit = v, "OU=Postes,DC=contoso,DC=local");
        HostName = Field("linux.identity.hostName", "Nom de l'ordinateur", () => Identity.HostName, v => Identity.HostName = v, "poste-{SERIAL:8}");
        Server = Field("server", "Contrôleur de domaine", () => Model.Server, v => Model.Server = v, "Trouvé par le DNS");
        IpaServer = Field("server", "Serveur FreeIPA", () => Model.Server, v => Model.Server = v, "Trouvé par le DNS");
        NetbiosDomain = Field("netbiosDomain", "Nom court du domaine", () => Model.NetbiosDomain, v => Model.NetbiosDomain = v, "Demandé au contrôleur");
        HomeFolder = Field("homeFolder", "Dossier personnel", () => Model.HomeFolder, v => Model.HomeFolder = v, "/home/%u", "%u : utilisateur, %d : domaine");
        Shell = Field("shell", "Interpréteur de commandes", () => Model.Shell, v => Model.Shell = v, "/bin/bash");
        ExtraLines = Lines("Lignes de sssd.conf ou smb.conf", "ldap_search_base = OU=Siège,DC=contoso,DC=local");
        SssdLines = Lines("Lignes de sssd.conf", "entry_cache_timeout = 600");
        JoinArguments = Field("joinArguments", "Arguments de jonction", () => Model.JoinArguments, v => Model.JoinArguments = v, "--use-ldaps", "Ajoutés à adcli, ou à net ads join");
        IpaArguments = Field("joinArguments", "Arguments de jonction", () => Model.JoinArguments, v => Model.JoinArguments = v, "--ssh-trust-dns", "Ajoutés à ipa-client-install");
        RetryCount = Number("retryCount", "Tentatives", () => Model.RetryCount, v => Model.RetryCount = v);
        RetryDelay = Number("retryDelaySeconds", "Attente (secondes)", () => Model.RetryDelaySeconds, v => Model.RetryDelaySeconds = v);
        _password = CreatePassword();

        Allow = Names("Utilisateurs et @groupes acceptés", () => Model.Allow, "Tous");
        Administrators = Names("Administrateurs : utilisateurs et @groupes", () => Model.Administrators, "Aucun");
        DnsServers = Names("Serveurs DNS du domaine", () => Model.DnsServers, "Ceux du réseau");
        LdapServers = Names("Serveurs", () => Ldap.Servers, "Trouvés par le DNS");
        DirectoryIssue = _check.Slot("linux.domain.directory");
        LdapServersIssue = _check.Slot("linux.domain.ldap.servers");
        StartTlsIssue = _check.Slot("linux.domain.ldap.startTls");
        CertificateIssue = _check.Slot("linux.domain.ldap.verifyCertificate");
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

    /// <summary>« Aucun » garde les réglages sans les appliquer.</summary>
    public IReadOnlyList<Choice<LinuxDirectory?>> Directories { get; } =
    [
        new(null, "Aucun"),
        new(LinuxDirectory.ActiveDirectory, "Active Directory"),
        new(LinuxDirectory.FreeIpa, "FreeIPA"),
        new(LinuxDirectory.Ldap, "LDAP"),
    ];

    public Choice<LinuxDirectory?> Directory
    {
        get => Directories.First(d => d.Value == (Model.Enabled ? Model.Directory : null));
        set => Set(Directory, value ?? Directory, v =>
        {
            Model.Enabled = v.Value is not null;
            Model.Directory = v.Value ?? Model.Directory;

            // Deux champs peuvent écrire la même propriété.
            _fields.ForEach(f => f.Reload());
        });
    }

    public bool IsEnabled => Model.Enabled;

    public bool IsActiveDirectory => Model.Directory == LinuxDirectory.ActiveDirectory;

    public bool IsFreeIpa => Model.Directory == LinuxDirectory.FreeIpa;

    public bool IsLdap => Model.Directory == LinuxDirectory.Ldap;

    /// <summary>Le poste a un compte dans l'annuaire.</summary>
    public bool IsJoined => !IsLdap;

    /// <summary>FreeIPA et LDAP donnent leurs règles sudo et leurs clés SSH.</summary>
    public bool HasRules => !IsActiveDirectory;

    public bool IsKerberos => IsLdap && Ldap.SignIn == LinuxLdapSignIn.Kerberos;

    public bool HasDirectoryIds => IsActiveDirectory || (IsLdap && (Ldap.Schema == LinuxLdapSchema.ActiveDirectory || Model.DirectoryIds));

    public IReadOnlyList<Choice<LinuxDomainMethod>> Methods { get; } = Choices.ForEnum<LinuxDomainMethod>(m => m switch
    {
        LinuxDomainMethod.OneTimePassword => "Avec un mot de passe à usage unique",
        LinuxDomainMethod.Keytab => "Hors ligne, avec un fichier",
        _ => "Avec un compte du domaine",
    });

    /// <summary>Avec FreeIPA, un poste qui a ses clés s'inscrit tout de même auprès du serveur.</summary>
    public IReadOnlyList<Choice<LinuxDomainMethod>> IpaMethods { get; } = Choices.ForEnum<LinuxDomainMethod>(m => m switch
    {
        LinuxDomainMethod.OneTimePassword => "Avec un mot de passe à usage unique",
        LinuxDomainMethod.Keytab => "Avec les clés de l'ordinateur",
        _ => "Avec un compte du domaine",
    });

    public LinuxDomainMethod Method
    {
        get => Model.Method;
        set => Set(Model.Method, value, v => Model.Method = v);
    }

    public bool IsOnline => IsJoined && Model.Method != LinuxDomainMethod.Keytab;

    /// <summary>Les clés d'Active Directory sont posées à la construction, sans autre moment possible.</summary>
    public bool HasMoment => IsOnline || IsFreeIpa;

    public bool ShowsPassword => IsLdap || IsOnline || Model.Password is not null;

    /// <summary><c>djoin</c> n'existe que pour Active Directory.</summary>
    public bool IsOffline => IsActiveDirectory && Model.Method == LinuxDomainMethod.Keytab;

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

    public IReadOnlyList<Choice<LinuxLdapSchema>> Schemas { get; } = Choices.ForEnum<LinuxLdapSchema>(s => s switch
    {
        LinuxLdapSchema.Rfc2307bis => "RFC 2307bis (member)",
        LinuxLdapSchema.ActiveDirectory => "Active Directory",
        _ => "RFC 2307 (memberUid)",
    });

    public LinuxLdapSchema Schema
    {
        get => Ldap.Schema;
        set => Set(Ldap.Schema, value, v => Ldap.Schema = v);
    }

    public IReadOnlyList<Choice<LinuxLdapSignIn>> SignIns { get; } = Choices.ForEnum<LinuxLdapSignIn>(s => s == LinuxLdapSignIn.Kerberos ? "Kerberos" : "L'annuaire");

    public LinuxLdapSignIn SignIn
    {
        get => Ldap.SignIn;
        set => Set(Ldap.SignIn, value, v => Ldap.SignIn = v);
    }

    public bool StartTls
    {
        get => Ldap.StartTls;
        set => Set(Ldap.StartTls, value, v => Ldap.StartTls = v);
    }

    public bool VerifyCertificate
    {
        get => Ldap.VerifyCertificate;
        set => Set(Ldap.VerifyCertificate, value, v => Ldap.VerifyCertificate = v);
    }

    public TextFieldViewModel DomainName { get; }

    public TextFieldViewModel Account { get; }

    /// <summary>Compte de lecture de LDAP : la même propriété que <see cref="Account"/>.</summary>
    public TextFieldViewModel Reader { get; }

    public TextFieldViewModel KeytabFile { get; }

    /// <summary>La même propriété que <see cref="KeytabFile"/>, sans djoin.</summary>
    public TextFieldViewModel HostKeys { get; }

    public TextFieldViewModel CertificateAuthority { get; }

    public TextFieldViewModel Realm { get; }

    public TextFieldViewModel SearchBase { get; }

    public TextFieldViewModel KerberosServer { get; }

    public TextFieldViewModel AccessFilter { get; }

    public TextFieldViewModel AutomountLocation { get; }

    public TextFieldViewModel OrganizationalUnit { get; }

    /// <summary>Le même que celui de la page « Système » (<c>linux.identity.hostName</c>).</summary>
    public TextFieldViewModel HostName { get; }

    public TextFieldViewModel Server { get; }

    /// <summary>La même propriété que <see cref="Server"/>.</summary>
    public TextFieldViewModel IpaServer { get; }

    public TextFieldViewModel NetbiosDomain { get; }

    public TextFieldViewModel HomeFolder { get; }

    public TextFieldViewModel Shell { get; }

    public TextFieldViewModel ExtraLines { get; }

    /// <summary>La même propriété que <see cref="ExtraLines"/>, sans smb.conf.</summary>
    public TextFieldViewModel SssdLines { get; }

    public TextFieldViewModel JoinArguments { get; }

    /// <summary>La même propriété que <see cref="JoinArguments"/>.</summary>
    public TextFieldViewModel IpaArguments { get; }

    public TextFieldViewModel RetryCount { get; }

    public TextFieldViewModel RetryDelay { get; }

    public StringListEditorViewModel Allow { get; }

    public StringListEditorViewModel Administrators { get; }

    public StringListEditorViewModel DnsServers { get; }

    public StringListEditorViewModel LdapServers { get; }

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

    public bool SudoRules
    {
        get => Model.SudoRules;
        set => Set(Model.SudoRules, value, v => Model.SudoRules = v);
    }

    public bool SshKeys
    {
        get => Model.SshKeys;
        set => Set(Model.SshKeys, value, v => Model.SshKeys = v);
    }

    public bool ForceJoin
    {
        get => Model.ForceJoin;
        set => Set(Model.ForceJoin, value, v => Model.ForceJoin = v);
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

    public IssueSlot DirectoryIssue { get; }

    public IssueSlot LdapServersIssue { get; }

    public IssueSlot StartTlsIssue { get; }

    public IssueSlot CertificateIssue { get; }

    public IssueSlot AllowIssue { get; }

    public IssueSlot AdministratorsIssue { get; }

    public IssueSlot DnsIssue { get; }

    public IssueSlot WhenIssue { get; }

    public IssueSlot ClientIssue { get; }

    public IssueSlot PolicyIssue { get; }

    public IssueSlot PasswordIssue { get; }

    public string TestText => IsTesting ? "Arrêter" : "Tester";

    public string TestTip => Model.Directory switch
    {
        LinuxDirectory.FreeIpa => "Cherche un serveur dans le DNS et lit son certificat",
        LinuxDirectory.Ldap => "Ouvre une session de lecture et cherche un compte",
        _ => "Cherche un contrôleur dans le DNS et ouvre sa connexion LDAP",
    };

    /// <summary>Fin de l'essai en cours.</summary>
    internal Task TestCompletion => _test.Completion;

    internal override Task Inspection => Task.WhenAll(base.Inspection, _check.Completion);

    protected override IReadOnlyList<AdditionListViewModel> Lists => [];

    private LinuxDomainOptions Model => Session.Preset.Linux.Domain;

    private LinuxIdentityOptions Identity => Session.Preset.Linux.Identity;

    private LinuxLdapOptions Ldap => Model.Ldap;

    private bool CanTest => IsLdap
        ? LinuxLdapDirectory.SearchBase(Model).Length > 0 && (LinuxLdapDirectory.Servers(Model).Count > 0 || LinuxLdapDirectory.Domain(Model) is not null)
        : Model.Domain.Trim().Length > 0;

    /// <summary>Ce que l'essai lit : un autre choix ne périme pas son résultat.</summary>
    private string Tested => IsActiveDirectory ? Model.Domain.Trim() : JsonSerializer.Serialize(
        new object?[] { Model.Directory, Model.Domain.Trim(), Model.Server, Model.Realm, Model.CertificateAuthority, IsLdap ? Model.Account : null, IsLdap ? Model.Password : null, IsLdap ? Ldap : null });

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
        LdapServers.Reload();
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

    /// <summary>Cherche un serveur de l'annuaire et l'interroge, depuis cet ordinateur. Pendant l'essai, l'arrête.</summary>
    [RelayCommand(CanExecute = nameof(CanTest))]
    private void Test()
    {
        if (IsTesting)
        {
            _test.Cancel();
            return;
        }

        _tested = Tested;
        TestOutcome = null;
        string? password = null;
        if (IsLdap && !string.IsNullOrWhiteSpace(Model.Account) && Model.Password is { IsEmpty: false } secret)
        {
            try
            {
                password = _secrets.Resolve(secret, $"Compte de lecture « {Model.Account.Trim()} »");
            }
            catch (SecretResolutionException ex)
            {
                TestOutcome = new TestOutcome(false, ex.Message);
                return;
            }

            if (string.IsNullOrEmpty(password))
            {
                return;
            }
        }

        var options = NtlikeJson.Clone(Model);
        var authority = IsLdap && Model.CertificateAuthority?.Trim() is { Length: > 0 } file ? IntegrationPaths.FromSession(Session).Resolve(file) : null;
        _ = _test.Start(async token =>
        {
            IsTesting = true;
            try
            {
                var certificate = authority is null ? null : await Task.Run(() => _inputs.TryReadBytes(authority) ?? [], token);
                var outcome = await _tester.TestAsync(options, password, certificate, token);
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
        if (_tested is not null && _tested != Tested)
        {
            _tested = null;
            _test.Cancel();
            TestOutcome = null;
        }

        // Un champ sans objet reste visible tant qu'il est rempli.
        Account.IsVisible = IsWithAccount || Model.Account is not null;
        KeytabFile.IsVisible = HostKeys.IsVisible = Model.Method == LinuxDomainMethod.Keytab || Model.KeytabFile is not null;
        OrganizationalUnit.IsVisible = IsWithAccount || Model.OrganizationalUnit is not null;
        Realm.IsVisible = IsFreeIpa || IsKerberos || Model.Realm is not null;
        KerberosServer.IsVisible = IsKerberos || Ldap.KerberosServer is not null;
        var name = LinuxLdapDirectory.Domain(Model) ?? string.Empty;
        DomainName.Placeholder = IsLdap && Model.Domain.Length == 0 && name.Length > 0 ? name : "contoso.local";
        Realm.Placeholder = name.Length > 0 ? name.ToUpperInvariant() : "CONTOSO.LOCAL";
        SearchBase.Placeholder = Ldap.SearchBase is null && LinuxLdapDirectory.SearchBase(Model) is { Length: > 0 } root ? root : "dc=contoso,dc=local";
        CertificateAuthority.Placeholder = IsFreeIpa ? "Donné par le serveur" : "Autorités du système";
        HomeFolder.Placeholder = IsActiveDirectory ? Model.ShortNames ? "/home/%u" : "/home/%u@%d" : "Celui de l'annuaire";
        Shell.Placeholder = IsActiveDirectory ? "/bin/bash" : "Celui de l'annuaire";
        Password.Label = IsJoined && Model.Method == LinuxDomainMethod.OneTimePassword ? "Mot de passe à usage unique" : "Mot de passe";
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

    private SecretInputViewModel CreatePassword() => new("Mot de passe", _services.Secrets, () => Model.Password, v => Model.Password = v, OnChanged);

    private TextFieldViewModel Field(string property, string label, Func<string?> read, Action<string?> write, string? placeholder = null, string? toolTip = null) =>
        Track(property, new TextFieldViewModel(label, read, TextFieldViewModel.Free(write), OnChanged) { Placeholder = placeholder, ToolTip = toolTip });

    private TextFieldViewModel File(string property, string label, Func<string?> read, Action<string?> write, string filter, string? placeholder = null)
    {
        TextFieldViewModel? field = null;
        field = new TextFieldViewModel(label, read, TextFieldViewModel.Free(write), OnChanged)
        {
            Placeholder = placeholder,
            ActionText = "Parcourir…",
            ActionCommand = new RelayCommand(() =>
            {
                if (_services.OpenFile(label, filter, field!.Text) is { } file)
                {
                    field.Text = file;
                }
            }),
        };
        return Track(property, field);
    }

    private TextFieldViewModel Lines(string label, string placeholder) => Track("extraLines", new TextFieldViewModel(
        label, () => string.Join('\n', Model.ExtraLines), TextFieldViewModel.Free(t => LinuxText.Replace(Model.ExtraLines, LinuxText.Lines(t))), OnChanged)
    {
        Placeholder = placeholder,
        ToolTip = "Une ligne [section] ouvre une autre section",
    });

    private TextFieldViewModel Number(string property, string label, Func<int> read, Action<int> write) =>
        Track(property, new TextFieldViewModel(label, () => read().ToString(CultureInfo.InvariantCulture), TextFieldViewModel.Number(write), OnChanged));

    private TextFieldViewModel Track(string property, TextFieldViewModel field)
    {
        _fields.Add(field);
        return _check.Track(property.StartsWith("linux.", StringComparison.Ordinal) ? property : "linux.domain." + property, field);
    }

    private StringListEditorViewModel Names(string header, Func<List<string>> list, string empty) => new(list, OnChanged, ignoreCase: false) { Header = header, EmptyText = empty };
}
