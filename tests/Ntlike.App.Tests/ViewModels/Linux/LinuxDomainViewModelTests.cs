using System.Runtime.CompilerServices;
using Ntlike.App.Services.Unattend;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.Tests.ViewModels.Unattend;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.Linux;
using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Domain;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Validation;

namespace Ntlike.App.Tests.ViewModels.Linux;

public sealed class LinuxDomainViewModelTests : IDisposable
{
    private readonly UnattendHost _host = new();
    private readonly LinuxDomainViewModel _page;

    public LinuxDomainViewModelTests()
    {
        Load(_ => { });
        _page = _host.Host.Get<LinuxDomainViewModel>();
        _page.EditDelay = TimeSpan.Zero;
    }

    private LinuxDomainOptions Model => _host.Session.Preset.Linux.Domain;

    [Fact]
    public void Chaque_reglage_est_ecrit() => UiThread.Run(async () =>
    {
        await OpenAsync();

        Check(() => _page.Directory = _page.Directories[1], l => l.Domain is { Enabled: true, Directory: LinuxDirectory.ActiveDirectory });
        Check(() => _page.When = LinuxDomainTime.Install, l => l.Domain.When == LinuxDomainTime.Install);
        Check(() => _page.DomainName.Text = "contoso.local", l => l.Domain.Domain == "contoso.local");
        Check(() => _page.Account.Text = "jonction", l => l.Domain.Account == "jonction");
        Check(() => _page.Password.Text = "secret", l => l.Domain.Password is { Storage: SecretStorage.Protected });
        Check(() => _page.OrganizationalUnit.Text = "OU=Postes,DC=contoso,DC=local", l => l.Domain.OrganizationalUnit == "OU=Postes,DC=contoso,DC=local");
        Check(() => _page.HostName.Text = "poste-{SERIAL:8}", l => l.Identity.HostName == "poste-{SERIAL:8}");
        Check(() => _page.Allow.AddRange(["dupont", "@Postes Linux"]), l => l.Domain.Allow is ["dupont", "@Postes Linux"]);
        Check(() => _page.Administrators.AddRange(["@Support"]), l => l.Domain.Administrators is ["@Support"]);
        Check(() => _page.PasswordlessSudo = true, l => l.Domain.PasswordlessSudo);
        Check(() => _page.ShortNames = false, l => !l.Domain.ShortNames);
        Check(() => _page.CreateHomes = false, l => !l.Domain.CreateHomes);
        Check(() => _page.OfflineLogin = false, l => !l.Domain.OfflineLogin);
        Check(() => _page.Client = LinuxDomainClient.Winbind, l => l.Domain.Client == LinuxDomainClient.Winbind);
        Check(() => _page.Server.Text = "dc1.contoso.local", l => l.Domain.Server == "dc1.contoso.local");
        Check(() => _page.NetbiosDomain.Text = "CONTOSO", l => l.Domain.NetbiosDomain == "CONTOSO");
        Check(() => _page.DnsServers.AddRange(["192.168.1.10"]), l => l.Domain.DnsServers is ["192.168.1.10"]);
        Check(() => _page.JoinArguments.Text = "--use-ldaps", l => l.Domain.JoinArguments == "--use-ldaps");
        Check(() => _page.RetryCount.Text = "3", l => l.Domain.RetryCount == 3);
        Check(() => _page.RetryDelay.Text = "5", l => l.Domain.RetryDelaySeconds == 5);
        Check(() => _page.HomeFolder.Text = "/home/%d/%u", l => l.Domain.HomeFolder == "/home/%d/%u");
        Check(() => _page.Shell.Text = "/bin/zsh", l => l.Domain.Shell == "/bin/zsh");
        Check(() => _page.ExtraLines.Text = "debug_level = 7\r\n\r\n[nss]", l => l.Domain.ExtraLines is ["debug_level = 7", "[nss]"]);
        Check(() => _page.GroupPolicyAccess = true, l => l.Domain.GroupPolicyAccess);
        Check(() => _page.DirectoryIds = true, l => l.Domain.DirectoryIds);
        Check(() => _page.DynamicDns = false, l => !l.Domain.DynamicDns);
        Check(() => _page.TimeFromDomain = false, l => !l.Domain.TimeFromDomain);
        Check(() => _page.InstallPackages = false, l => !l.Domain.InstallPackages);
        Check(() => _page.KeepPassword = true, l => l.Domain.KeepPassword);
        Check(() => _page.Method = LinuxDomainMethod.Keytab, l => l.Domain.Method == LinuxDomainMethod.Keytab);
        Check(() => _page.KeytabFile.Text = @"{preset}\poste.keytab", l => l.Domain.KeytabFile == @"{preset}\poste.keytab");
        Check(() => _page.Directory = _page.Directories[2], l => l.Domain.Directory == LinuxDirectory.FreeIpa);
        Check(() => _page.IpaServer.Text = "ipa.contoso.local", l => l.Domain.Server == "ipa.contoso.local");
        Check(() => _page.Realm.Text = "CONTOSO.FR", l => l.Domain.Realm == "CONTOSO.FR");
        Check(() => _page.CertificateAuthority.Text = @"{preset}\ac.crt", l => l.Domain.CertificateAuthority == @"{preset}\ac.crt");
        Check(() => _page.AutomountLocation.Text = "default", l => l.Domain.AutomountLocation == "default");
        Check(() => _page.IpaArguments.Text = "--ssh-trust-dns", l => l.Domain.JoinArguments == "--ssh-trust-dns");
        Check(() => _page.SssdLines.Text = "debug_level = 9", l => l.Domain.ExtraLines is ["debug_level = 9"]);
        Check(() => _page.SudoRules = false, l => !l.Domain.SudoRules);
        Check(() => _page.SshKeys = false, l => !l.Domain.SshKeys);
        Check(() => _page.ForceJoin = false, l => !l.Domain.ForceJoin);
        Check(() => _page.Directory = _page.Directories[3], l => l.Domain.Directory == LinuxDirectory.Ldap);
        Check(() => _page.LdapServers.AddRange(["ldaps://ldap1"]), l => l.Domain.Ldap.Servers is ["ldaps://ldap1"]);
        Check(() => _page.SearchBase.Text = "dc=contoso,dc=local", l => l.Domain.Ldap.SearchBase == "dc=contoso,dc=local");
        Check(() => _page.Reader.Text = "cn=lecture,dc=contoso,dc=local", l => l.Domain.Account == "cn=lecture,dc=contoso,dc=local");
        Check(() => _page.Schema = LinuxLdapSchema.Rfc2307bis, l => l.Domain.Ldap.Schema == LinuxLdapSchema.Rfc2307bis);
        Check(() => _page.StartTls = false, l => !l.Domain.Ldap.StartTls);
        Check(() => _page.VerifyCertificate = false, l => !l.Domain.Ldap.VerifyCertificate);
        Check(() => _page.SignIn = LinuxLdapSignIn.Kerberos, l => l.Domain.Ldap.SignIn == LinuxLdapSignIn.Kerberos);
        Check(() => _page.KerberosServer.Text = "kdc.contoso.local", l => l.Domain.Ldap.KerberosServer == "kdc.contoso.local");
        Check(() => _page.AccessFilter.Text = "(uid=a*)", l => l.Domain.Ldap.AccessFilter == "(uid=a*)");

        _page.When = LinuxDomainTime.Install;
        Assert.False(TakeDirty());
    });

    /// <summary>Une propriété ajoutée au preset doit avoir son champ : la page n'en laisse aucune de côté.</summary>
    [Fact]
    public void Chaque_propriete_du_preset_a_son_champ()
    {
        string[] expected =
        [
            "Enabled", "Domain", "NetbiosDomain", "Method", "When", "Account", "Password", "KeytabFile", "KeepPassword", "OrganizationalUnit", "Server", "DnsServers", "Client", "InstallPackages",
            "Allow", "Administrators", "PasswordlessSudo", "ShortNames", "CreateHomes", "HomeFolder", "Shell", "OfflineLogin", "DirectoryIds", "GroupPolicyAccess", "DynamicDns", "TimeFromDomain",
            "ExtraLines", "JoinArguments", "RetryCount", "RetryDelaySeconds", "Directory", "Realm", "CertificateAuthority", "Ldap", "SudoRules", "SshKeys", "AutomountLocation", "ForceJoin",
        ];
        string[] ldap = ["Servers", "SearchBase", "Schema", "StartTls", "VerifyCertificate", "SignIn", "KerberosServer", "AccessFilter"];

        Assert.Equal(expected.Order(), typeof(LinuxDomainOptions).GetProperties().Where(p => p.CanWrite).Select(p => p.Name).Order());
        Assert.Equal(ldap.Order(), typeof(LinuxLdapOptions).GetProperties().Select(p => p.Name).Order());
    }

    [Fact]
    public void Aucun_annuaire_garde_les_reglages() => UiThread.Run(async () =>
    {
        Load(Joined);
        await OpenAsync();
        Assert.True(_page.IsEnabled);

        _page.Directory = _page.Directories[0];

        Assert.False(_page.IsEnabled);
        Assert.False(Model.Enabled);
        Assert.Equal(("contoso.local", "jonction"), (Model.Domain, Model.Account));
        _page.Directory = _page.Directories[1];
        Assert.True(Model.Enabled);
        _page.Method = LinuxDomainMethod.OneTimePassword;
        Assert.Equal("Mot de passe à usage unique", _page.Password.Label);
    });

    /// <summary>Chaque annuaire ne montre que ses champs ; un même champ garde sa valeur de l'un à l'autre.</summary>
    [Fact]
    public void Chaque_annuaire_a_ses_champs() => UiThread.Run(async () =>
    {
        Load(Joined);
        await OpenAsync();
        Assert.Equal((true, false, false, true, false), (_page.IsActiveDirectory, _page.IsFreeIpa, _page.IsLdap, _page.IsJoined, _page.HasRules));
        Assert.True(_page.HasDirectoryIds);

        _page.Server.Text = "srv1.contoso.local";
        _page.Directory = _page.Directories[2];
        Assert.Equal((false, true, false, true, true), (_page.IsActiveDirectory, _page.IsFreeIpa, _page.IsLdap, _page.IsJoined, _page.HasRules));
        Assert.Equal("srv1.contoso.local", _page.IpaServer.Text);
        Assert.Equal("CONTOSO.LOCAL", _page.Realm.Placeholder);
        Assert.False(_page.HasDirectoryIds);
        _page.Method = LinuxDomainMethod.Keytab;
        Assert.Equal((false, true, true), (_page.IsOffline, _page.HasMoment, _page.HostKeys.IsVisible));
        _page.HostKeys.Text = @"{preset}\pc01.keytab";
        _page.Directory = _page.Directories[1];
        Assert.Equal((false, @"{preset}\pc01.keytab"), (_page.HasMoment, _page.KeytabFile.Text));

        _page.Directory = _page.Directories[3];
        Assert.Equal((false, false, true, false, true), (_page.IsActiveDirectory, _page.IsFreeIpa, _page.IsLdap, _page.IsJoined, _page.HasRules));
        Assert.True(_page.ShowsPassword);
        Assert.False(_page.HasMoment);
        Assert.Equal("dc=contoso,dc=local", _page.SearchBase.Placeholder);
        Assert.False(_page.Realm.IsVisible);
        _page.SignIn = LinuxLdapSignIn.Kerberos;
        Assert.True(_page.Realm.IsVisible);
        Assert.True(_page.KerberosServer.IsVisible);
        _page.Schema = LinuxLdapSchema.ActiveDirectory;
        Assert.True(_page.HasDirectoryIds);
    });

    [Fact]
    public void Un_champ_sans_objet_reste_visible_tant_qu_il_est_rempli() => UiThread.Run(async () =>
    {
        Load(Joined);
        await OpenAsync();
        Assert.False(_page.KeytabFile.IsVisible);

        _page.Method = LinuxDomainMethod.Keytab;
        Assert.True(_page.KeytabFile.IsVisible);
        Assert.True(_page.Account.IsVisible);
        Assert.True(_page.OrganizationalUnit.IsVisible);
        Assert.True(_page.ShowsPassword);

        _page.Account.Text = _page.OrganizationalUnit.Text = string.Empty;
        _page.Password.Keeping = SecretKeeping.None;
        Assert.False(_page.Account.IsVisible);
        Assert.False(_page.OrganizationalUnit.IsVisible);
        Assert.False(_page.ShowsPassword);
    });

    [Fact]
    public void Les_remarques_sont_sous_leurs_champs() => UiThread.Run(async () =>
    {
        Load(l =>
        {
            l.Domain.Enabled = true;
            l.Domain.Domain = "contoso local";
            l.Domain.Allow.Add("@");
            l.Domain.DnsServers.Add("dc1");
            l.Identity.HostName = "un-nom-de-poste-bien-trop-long";
        });
        await OpenAsync();

        Assert.Equal(IssueSeverity.Error, _page.DomainName.Issue?.Severity);
        Assert.Equal(IssueSeverity.Error, _page.Account.Issue?.Severity);
        Assert.Equal(IssueSeverity.Error, _page.PasswordIssue.Issue?.Severity);
        Assert.Equal(IssueSeverity.Error, _page.AllowIssue.Issue?.Severity);
        Assert.Equal(IssueSeverity.Error, _page.DnsIssue.Issue?.Severity);
        Assert.Equal(IssueSeverity.Warning, _page.HostName.Issue?.Severity);
        Assert.Null(_page.AdministratorsIssue.Issue);

        _page.DomainName.Text = "contoso.local";
        await _page.Inspection;
        Assert.Null(_page.DomainName.Issue);
    });

    [Fact]
    public void Un_fichier_de_cles_absent_est_signale() => UiThread.Run(async () =>
    {
        Load(l => { Joined(l); l.Domain.Method = LinuxDomainMethod.Keytab; l.Domain.KeytabFile = @"C:\Cles\poste.keytab"; });
        await OpenAsync();
        Assert.Equal(IssueSeverity.Warning, _page.KeytabFile.Issue?.Severity);
        Assert.True(_page.IsOffline);

        _host.Inputs.AddBytes(@"C:\Cles\autre.keytab", [5, 2]);
        _host.Dialogs.FilesToOpen.Enqueue(@"C:\Cles\autre.keytab");
        _page.KeytabFile.ActionCommand!.Execute(null);
        await _page.Inspection;

        Assert.Equal(@"C:\Cles\autre.keytab", Model.KeytabFile);
        Assert.Null(_page.KeytabFile.Issue);
    });

    [Fact]
    public void L_essai_cherche_un_controleur_et_s_efface_quand_le_domaine_change() => UiThread.Run(async () =>
    {
        await OpenAsync();
        Assert.False(_page.TestCommand.CanExecute(null));
        Load(Joined);
        _host.Dns.Records.Add(new SrvRecord(0, 100, 389, "dc1.contoso.local"));
        _host.Tcp.Reachable.Add("dc1.contoso.local");

        _page.TestCommand.Execute(null);
        await _page.TestCompletion;

        Assert.True(_page.TestOutcome?.IsSuccess);
        Assert.Equal("_ldap._tcp.dc._msdcs.contoso.local", _host.Dns.LastName);
        _page.DomainName.Text = "autre.local";
        Assert.Null(_page.TestOutcome);
    });

    [Fact]
    public void L_essai_d_un_annuaire_LDAP_lit_avec_le_compte() => UiThread.Run(async () =>
    {
        Load(l =>
        {
            Joined(l);
            (l.Domain.Directory, l.Domain.Account, l.Domain.CertificateAuthority) = (LinuxDirectory.Ldap, "cn=lecture,dc=contoso,dc=local", @"C:\Cles\absent.crt");
            l.Domain.Ldap.Servers.Add("ldap1");
        });
        await OpenAsync();
        Assert.Equal(IssueSeverity.Warning, _page.CertificateAuthority.Issue?.Severity);
        _host.Ldap.Servers["ldap1"] = "alice";

        await TestAsync();
        Assert.Equal("Certificat de l'autorité illisible.", _page.TestOutcome?.Message);

        _page.CertificateAuthority.Text = string.Empty;
        await TestAsync();
        Assert.Equal((true, "ldap1 répond (chiffré, compte trouvé : alice)"), (_page.TestOutcome?.IsSuccess, _page.TestOutcome?.Message));
        var question = Assert.Single(_host.Ldap.Questions);
        Assert.Equal(("cn=lecture,dc=contoso,dc=local", "AAAA", "dc=contoso,dc=local"), (question.Account, question.Password, question.SearchBase));

        _page.HomeFolder.Text = "/home/%u";
        Assert.NotNull(_page.TestOutcome);
        _page.StartTls = false;
        Assert.Null(_page.TestOutcome);

        async Task TestAsync()
        {
            _page.TestCommand.Execute(null);
            await _page.TestCompletion;
        }
    });

    [Fact]
    public void Le_fichier_de_djoin_reprend_et_remplit_le_preset_linux() => UiThread.Run(async () =>
    {
        Load(l => { Joined(l); l.Domain.Method = LinuxDomainMethod.Keytab; l.Identity.HostName = "poste1.contoso.local"; });
        await OpenAsync();

        Assert.Equal("poste1", _page.Offline.Machine.Text);
        Assert.Contains("/domain contoso.local /machine poste1 /machineou OU=Postes,DC=contoso,DC=local", _page.Offline.CommandText, StringComparison.Ordinal);
        _page.Offline.Machine.Text = "poste2";
        await _page.Offline.CreateCommand.ExecuteAsync(null);

        Assert.EndsWith("djoin.exe", Assert.Single(_host.Processes.Requests).FileName);
        Assert.Equal(("poste2", @"{preset}\poste2.txt"), (_host.Session.Preset.Linux.Identity.HostName, Model.KeytabFile));
        Assert.Equal(("poste2", @"{preset}\poste2.txt"), (_page.HostName.Text, _page.KeytabFile.Text));
        Assert.Null(_host.Session.Preset.Domain.OfflineBlobFile);
        Assert.Null(_host.Session.Preset.Unattend.ComputerName);
    });

    [Fact]
    public void Un_autre_preset_remplace_tout() => UiThread.Run(async () =>
    {
        await OpenAsync();
        Load(Joined);
        await _page.Inspection;

        Assert.Equal("contoso.local", _page.DomainName.Text);
        Assert.Equal(["@Postes Linux"], _page.Allow.Items);
        Assert.Equal(SecretKeeping.Protected, _page.Password.Keeping);
        Assert.False(_host.Session.IsDirty);
    });

    public void Dispose() => _host.Dispose();

    private static void Joined(LinuxOptions options)
    {
        var domain = options.Domain;
        (domain.Enabled, domain.Domain, domain.Account, domain.OrganizationalUnit) = (true, "contoso.local", "jonction", "OU=Postes,DC=contoso,DC=local");
        domain.Password = SecretValue.FromProtected("test", "AAAA");
        domain.Allow.Add("@Postes Linux");
    }

    private async Task OpenAsync()
    {
        await _page.OnActivatedAsync();
        await _page.Inspection;
    }

    private void Load(Action<LinuxOptions> configure)
    {
        var preset = new Preset { Name = "Postes", System = PresetSystem.Linux };
        configure(preset.Linux);
        _host.Session.LoadPreset(preset, @"D:\Presets\postes.ntlike.json");
        _host.Session.IsDirty = false;
    }

    private bool TakeDirty()
    {
        var dirty = _host.Session.IsDirty;
        _host.Session.IsDirty = false;
        return dirty;
    }

    private void Check(Action edit, Func<LinuxOptions, bool> written, [CallerArgumentExpression(nameof(edit))] string? what = null)
    {
        TakeDirty();
        edit();
        Assert.True(written(_host.Session.Preset.Linux), what);
        Assert.True(TakeDirty(), what + " : preset non marqué");
    }
}
