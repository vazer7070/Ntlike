using Ntlike.App.Services.Unattend;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.ViewModels.Unattend;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.App.Tests.ViewModels.Unattend;

public class DomainViewModelTests
{
    [Fact]
    public void Chaque_reglage_ecrit_le_preset() => UiThread.Run(async () =>
    {
        using var host = new UnattendHost();
        var page = await host.OpenDomainAsync();
        var join = page.Join;

        host.AssertDirty(() => join.Mode = DomainJoinMode.PostSetup);
        join.DomainName.Text = "corp.contoso.local";
        join.Unit.Text = "OU=Postes,DC=corp,DC=contoso,DC=local";
        join.Username.Text = "svc-jonction";
        join.CredentialDomain.Text = "CORP";
        join.Password.Password = "Secret-123";
        join.RetryCount.Text = "7";
        join.RetryDelay.Text = "45";
        host.AssertDirty(() => join.RebootAfterJoin = !join.RebootAfterJoin);
        join.Administrators.NewItem = "CORP\\Support";
        join.Administrators.AddCommand.Execute(null);
        join.Workgroup.Text = "ATELIER";
        join.UnsecureJoin = true;
        join.MachinePassword.Kind = SecretKind.Prompt;
        join.BlobFile.Text = @"{preset}\pc.txt";
        join.BlobMethod = OfflineBlobMethod.RequestOdj;

        var options = host.Domain;
        Assert.Equal(DomainJoinMode.PostSetup, options.Mode);
        Assert.Equal(("corp.contoso.local", "OU=Postes,DC=corp,DC=contoso,DC=local"), (options.Domain, options.OrganizationalUnit));
        Assert.Equal(("svc-jonction", "CORP", SecretStorage.Protected), (options.Username, options.CredentialDomain, options.Password?.Storage));
        Assert.Equal((7, 45, false), (options.RetryCount, options.RetryDelaySeconds, options.RebootAfterJoin));
        Assert.Equal(["CORP\\Support"], options.LocalAdministrators);
        Assert.Equal(("ATELIER", true, SecretStorage.Prompt), (options.Workgroup, options.UnsecureJoin, options.MachinePassword?.Storage));
        Assert.Equal((@"{preset}\pc.txt", OfflineBlobMethod.RequestOdj), (options.OfflineBlobFile, options.BlobMethod));
    });

    [Theory]
    [InlineData(DomainJoinMode.None, false, false, false, false)]
    [InlineData(DomainJoinMode.Workgroup, false, false, false, true)]
    [InlineData(DomainJoinMode.Unattend, true, true, false, false)]
    [InlineData(DomainJoinMode.PostSetup, true, true, false, false)]
    [InlineData(DomainJoinMode.OfflineBlob, true, false, true, false)]
    [InlineData(DomainJoinMode.FogClient, false, false, false, false)]
    public void Seuls_les_reglages_du_mode_sont_affiches(DomainJoinMode mode, bool domain, bool credentials, bool offline, bool workgroup) => UiThread.Run(async () =>
    {
        using var host = new UnattendHost();
        var page = await host.OpenDomainAsync();
        page.Join.Mode = mode;
        Assert.Equal((domain, credentials, offline, workgroup), (page.Join.HasDomain, page.Join.HasCredentials, page.Join.IsOffline, page.Join.Workgroup.IsVisible));
    });

    /// <summary>Avec l'intégration FOG, le domaine du preset est donné au serveur : il se saisit aussi dans ce mode.</summary>
    [Fact]
    public void Le_client_FOG_recoit_le_domaine_du_preset() => UiThread.Run(async () =>
    {
        var preset = new Preset();
        preset.Deployment.Fog.Enabled = true;
        using var host = new UnattendHost(preset);
        var page = await host.OpenDomainAsync();
        page.Join.Mode = DomainJoinMode.FogClient;
        Assert.Equal((true, true, true, false), (page.Join.HasDomain, page.Join.HasCredentials, page.Join.Unit.IsVisible, page.Join.HasAdministrators));
    });

    /// <summary>Sans nom de repli, la jonction du fichier de réponses se fait après l'installation : ses réglages se montrent.</summary>
    [Fact]
    public void Sans_nom_de_repli_la_jonction_montre_ses_tentatives() => UiThread.Run(async () =>
    {
        var preset = new Preset();
        preset.Unattend.Enabled = true;
        using var host = new UnattendHost(preset);
        var page = await host.OpenDomainAsync();
        page.Join.Mode = DomainJoinMode.Unattend;
        page.ComputerName.Mode = ComputerNameMode.Pattern;
        page.ComputerName.Name.Text = "UC{MAC:12}";
        Assert.False(page.Join.IsPostSetup);

        page.ComputerName.Fallback = ComputerNameFallback.None;
        Assert.True(page.Join.IsPostSetup);
        host.AssertDirty(() => page.Join.CheckExistingAccount = true);
        Assert.True(host.Domain.CheckExistingAccount);
    });

    [Fact]
    public void Un_autre_preset_recharge_la_page() => UiThread.Run(async () =>
    {
        using var host = new UnattendHost();
        var page = await host.OpenDomainAsync();
        var preset = new Preset();
        preset.Domain.Mode = DomainJoinMode.PostSetup;
        preset.Domain.Domain = "autre.local";
        preset.Domain.LocalAdministrators.Add("AUTRE\\Support");
        preset.Unattend.ComputerNameMode = ComputerNameMode.Fixed;
        preset.Unattend.ComputerName = "PC-7";

        host.Session.LoadPreset(preset, null);
        await page.Check;

        Assert.Equal((DomainJoinMode.PostSetup, "autre.local"), (page.Join.Mode, page.Join.DomainName.Text));
        Assert.Equal("PC-7", page.ComputerName.Name.Text);
        Assert.Single(page.Join.Administrators.Items);
        Assert.Equal("PC-7", page.Offline.Machine.Text);
        Assert.False(host.Session.IsDirty);
    });

    [Fact]
    public void Le_fichier_de_reponses_necessaire_s_active_d_un_clic() => UiThread.Run(async () =>
    {
        using var host = new UnattendHost();
        host.Domain.Mode = DomainJoinMode.Unattend;
        host.Domain.Domain = "corp.contoso.local";
        var page = await host.OpenDomainAsync();
        Assert.True(page.Join.NeedsAnswerFile);
        Assert.Equal("Le fichier de réponses est désactivé.", page.Join.ModeIssue.Issue?.Message);

        page.Join.EnableAnswerFileCommand.Execute(null);
        await page.Check;

        Assert.True(host.Unattend.Enabled);
        Assert.False(page.Join.NeedsAnswerFile);
        Assert.Null(page.Join.ModeIssue.Issue);
    });

    [Fact]
    public void Les_remarques_sont_sous_leur_champ() => UiThread.Run(async () =>
    {
        using var host = new UnattendHost();
        host.Domain.Mode = DomainJoinMode.PostSetup;
        host.Domain.OrganizationalUnit = "Postes";
        host.Domain.LocalAdministrators.Add("a\\b\\c");
        var page = await host.OpenDomainAsync();

        Assert.Equal("Domaine à indiquer.", page.Join.DomainName.Issue?.Message);
        Assert.NotNull(page.Join.Unit.Issue);
        Assert.Equal("Compte à indiquer.", page.Join.Username.Issue?.Message);
        Assert.Equal("Mot de passe à indiquer.", page.Join.Password.Issue?.Message);
        Assert.NotNull(page.Join.AdministratorsIssue.Issue);
    });

    [Fact]
    public void L_essai_du_controleur_tient_en_une_ligne() => UiThread.Run(async () =>
    {
        using var host = new UnattendHost();
        host.Domain.Mode = DomainJoinMode.PostSetup;
        var page = await host.OpenDomainAsync();
        Assert.False(page.TestCommand.CanExecute(null));
        page.Join.DomainName.Text = "corp.contoso.local";
        Assert.True(page.TestCommand.CanExecute(null));

        page.TestCommand.Execute(null);
        await page.TestCompletion;
        Assert.Equal("_ldap._tcp.dc._msdcs.corp.contoso.local", host.Dns.LastName);
        Assert.Equal((false, "Aucun contrôleur de domaine dans le DNS."), (page.TestOutcome!.IsSuccess, page.TestOutcome.Message));

        host.Dns.Records.AddRange([new(0, 100, 389, "dc1.corp.contoso.local"), new(0, 100, 389, "dc2.corp.contoso.local")]);
        page.TestCommand.Execute(null);
        await page.TestCompletion;
        Assert.Equal("Aucun contrôleur ne répond (port 389).", page.TestOutcome!.Message);

        host.Tcp.Reachable.Add("dc2.corp.contoso.local");
        page.TestCommand.Execute(null);
        await page.TestCompletion;
        Assert.Equal((true, "dc2.corp.contoso.local répond (LDAP, 3 ms)"), (page.TestOutcome!.IsSuccess, page.TestOutcome.Message));

        host.Dns.Failure = new IOException("Aucun serveur DNS ne répond.");
        page.TestCommand.Execute(null);
        await page.TestCompletion;
        Assert.Equal("Aucun serveur DNS ne répond.", page.TestOutcome!.Message);

        // Le résultat ne vaut que pour ce domaine.
        page.Join.DomainName.Text = "autre.local";
        Assert.Null(page.TestOutcome);
    });

    [Fact]
    public void L_essai_s_arrete() => UiThread.Run(async () =>
    {
        using var host = new UnattendHost();
        host.Domain.Mode = DomainJoinMode.PostSetup;
        host.Domain.Domain = "corp.contoso.local";
        host.Dns.Hangs = true;
        var page = await host.OpenDomainAsync();

        page.TestCommand.Execute(null);
        Assert.Equal("Arrêter", page.TestText);
        page.TestCommand.Execute(null);
        await page.TestCompletion;

        Assert.Equal("Tester", page.TestText);
        Assert.Null(page.TestOutcome);
    });

    [Fact]
    public void Creer_le_fichier_de_jonction_remplit_le_preset() => UiThread.Run(async () =>
    {
        using var host = new UnattendHost();
        host.Domain.Mode = DomainJoinMode.OfflineBlob;
        host.Domain.Domain = "corp.contoso.local";
        var page = await host.OpenDomainAsync();
        var offline = page.Offline;
        Assert.False(offline.CreateCommand.CanExecute(null));

        offline.Machine.Text = "PC-0001";
        offline.Unit.Text = "OU=Postes,DC=corp,DC=contoso,DC=local";
        offline.Reuse = true;
        Assert.Equal(
            @"djoin.exe /provision /domain corp.contoso.local /machine PC-0001 /machineou OU=Postes,DC=corp,DC=contoso,DC=local /reuse /savefile D:\Presets\PC-0001.txt",
            offline.CommandText);
        offline.CopyCommand.Execute(null);
        Assert.Equal(offline.CommandText, host.Host.Clipboard.Text);
        await offline.CreateCommand.ExecuteAsync(null);

        Assert.EndsWith("djoin.exe", Assert.Single(host.Processes.Requests).FileName);
        Assert.Equal((@"{preset}\PC-0001.txt", ComputerNameMode.Fixed, "PC-0001"), (host.Domain.OfflineBlobFile, host.Unattend.ComputerNameMode, host.Unattend.ComputerName));
        Assert.Equal(@"{preset}\PC-0001.txt", page.Join.BlobFile.Text);
        Assert.Equal("Compte PC-0001 créé", offline.Success);
        Assert.True(host.Session.IsDirty);
        Assert.False(offline.IsRunning);
    });

    [Theory]
    [InlineData("Computer provisioning failed: 0x8b0.", "Ce compte ordinateur existe déjà : cochez « Reprendre le compte existant ».")]
    [InlineData("failed: 0x54b.", "Domaine introuvable depuis cet ordinateur.")]
    [InlineData("failed: 0x5.", "Accès refusé : droits insuffisants dans l'annuaire.")]
    [InlineData("failed: 0x57.", "Échec de djoin (0x57).")]
    public void Un_echec_de_djoin_ne_change_pas_le_preset(string output, string message) => UiThread.Run(async () =>
    {
        using var host = new UnattendHost();
        host.Domain.Mode = DomainJoinMode.OfflineBlob;
        host.Domain.Domain = "corp.contoso.local";
        host.Processes.When(_ => true, exitCode: 0x57, stdout: output);
        var page = await host.OpenDomainAsync();
        page.Offline.Machine.Text = "PC-0001";

        await page.Offline.CreateCommand.ExecuteAsync(null);

        Assert.Equal((message, output), (page.Offline.Result?.Message, page.Offline.Result?.Detail));
        Assert.Null(host.Domain.OfflineBlobFile);
        Assert.Null(page.Offline.Success);
    });

    [Fact]
    public void Sans_Windows_la_commande_reste_copiable() => UiThread.Run(async () =>
    {
        using var host = new UnattendHost(isWindows: false);
        host.Domain.Mode = DomainJoinMode.OfflineBlob;
        host.Domain.Domain = "corp.contoso.local";
        var page = await host.OpenDomainAsync();
        page.Offline.Machine.Text = "PC-0001";

        Assert.False(page.Offline.CreateCommand.CanExecute(null));
        Assert.Equal("Windows nécessaire", page.Offline.CreateToolTip);
        Assert.True(page.Offline.CopyCommand.CanExecute(null));
    });

    [Fact]
    public void Le_fichier_de_jonction_se_choisit() => UiThread.Run(async () =>
    {
        using var host = new UnattendHost();
        host.Domain.Mode = DomainJoinMode.OfflineBlob;
        host.Dialogs.FilesToOpen.Enqueue(@"D:\Presets\pc.txt");
        host.Dialogs.FilesToSave.Enqueue(@"E:\Blobs\pc.txt");
        var page = await host.OpenDomainAsync();

        page.Join.BlobFile.ActionCommand!.Execute(null);
        page.Offline.File.ActionCommand!.Execute(null);

        Assert.Equal(@"{preset}\pc.txt", host.Domain.OfflineBlobFile);
        Assert.Equal(@"E:\Blobs\pc.txt", page.Offline.File.Text);
    });
}
