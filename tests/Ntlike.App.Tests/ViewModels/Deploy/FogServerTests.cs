using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Services.Deploy;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.ViewModels.Deploy;
using Ntlike.App.ViewModels;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Deployment.Disks;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Deployment.Fog.ModelDrivers;
using Ntlike.Core.Downloads.Drivers;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.App.Tests.ViewModels.Deploy;

/// <summary>Connexion de la page « FOG », publication sans construction, entrées du menu et envoi des pilotes.</summary>
public class FogServerTests
{
    [Fact]
    public void Page_HasItsPlace_AndAsksNothingBeforeConnecting()
    {
        using var host = new FogHost();
        var page = host.Page;
        for (var tab = 0; tab < page.Sections.Count; tab++)
        {
            page.SelectedTab = tab;
            page.OnActivatedAsync();
        }

        Assert.Equal(("FOG", NavGroup.Deploy, 10), (page.Title, page.Group, page.Order));
        Assert.Empty(host.Site.Reads);
        Assert.Equal("Non connecté", host.Connection.StateText);
        Assert.True(host.Connection.ConnectCommand.CanExecute(null));
        Assert.False(page.Hosts.RefreshCommand.CanExecute(null));
        Assert.False(page.Hosts.AddCommand.CanExecute(null));
        Assert.False(page.Tasks.RefreshCommand.CanExecute(null));
        Assert.False(page.Menu.AddCommand.CanExecute(null));
        Assert.False(host.Host.Session.IsDirty);
    }

    [Fact]
    public void Connection_ShowsTheServer_AndFillsTheLists() => UiThread.Run(async () =>
    {
        using var host = new FogHost();
        host.Site.AddImage("Windows 11 Accueil");
        host.Site.AddGroup("Salles");
        var page = await host.ConnectAsync(withAccount: true);

        Assert.Equal("Connecté, FOG 1.8.1", host.Connection.StateText);
        Assert.Contains(page.Server.Services, s => s.Setting == "SCHEDULERGLOBALENABLED" && s.Enabled);
        Assert.Contains(page.Server.Services, s => s.Setting == "PINGHOSTGLOBALENABLED" && !s.Enabled);
        var node = Assert.Single(page.Server.Nodes);
        Assert.Equal(("DefaultMember", "En ligne", 56.0), (node.Name, node.State, Math.Round(node.UsedPercent!.Value)));
        Assert.Equal(["Salles"], page.Image.PublishNow.Groups.Suggestions);
        Assert.Contains("Windows 11", page.Image.System.Labels);
        Assert.Equal([FakeFogSite.Url], page.Server.KnownServers);
        Assert.DoesNotContain(FakeFogSite.Token, host.Log, StringComparison.Ordinal);
        Assert.DoesNotContain(FakeFogSite.WebPassword, host.Log, StringComparison.Ordinal);
    });

    [Fact]
    public void RefusedCredentials_AreOneFrenchLine_WithTheDetailApart() => UiThread.Run(async () =>
    {
        using var host = new FogHost();
        host.Fog.ServerUrl = FakeFogSite.Url;
        host.Fog.ApiToken = SecretValue.FromPlain("autre");
        await host.Connection.ConnectAsync();

        Assert.True(host.Connection.IsFailed);
        Assert.Equal("FOG refuse ces identifiants.", host.Connection.Error);
        Assert.Contains("auth.invalid", host.Connection.Detail, StringComparison.Ordinal);
        Assert.False(host.Connection.IsCertificateRefused);
    });

    [Fact]
    public void WrongWebAccount_LeavesTheApiUsable() => UiThread.Run(async () =>
    {
        using var host = new FogHost();
        host.Fog.ServerUrl = FakeFogSite.Url;
        host.Fog.ApiToken = SecretValue.FromPlain(FakeFogSite.Token);
        host.Fog.Publish.UserName = "fog";
        host.Fog.Publish.Password = SecretValue.FromPlain("faux");
        await host.Connection.ConnectAsync();

        Assert.True(host.Connection.IsConnected);
        Assert.NotNull(host.Connection.AccountError);
        Assert.Null(host.Connection.WebSession);
    });

    [Fact]
    public void ChangedAddressOrPreset_ClosesTheConnection() => UiThread.Run(async () =>
    {
        using var host = new FogHost();
        host.Site.AddHost("PC-01", "0a:1b:2c:00:00:01");
        var page = await host.ConnectAsync();
        await page.Hosts.RefreshAsync();
        Assert.Single(page.Hosts.Hosts);

        page.Server.ServerUrl = "https://autre.exemple.fr/fog";
        Assert.False(host.Connection.IsConnected);
        Assert.Empty(page.Hosts.Hosts);
        Assert.Empty(page.Image.StorageGroup.Labels);

        page.Server.ServerUrl = FakeFogSite.Url;
        await host.Connection.ConnectAsync();
        host.Host.Session.LoadPreset(new Preset(), null);
        Assert.False(host.Connection.IsConnected);
    });

    [Fact]
    public void Connection_CanBeAbandoned() => UiThread.Run(async () =>
    {
        using var host = new FogHost();
        host.Fog.ServerUrl = FakeFogSite.Url;
        host.Fog.ApiToken = SecretValue.FromPlain(FakeFogSite.Token);
        host.Site.Delay = static (_, token) => Task.Delay(Timeout.Infinite, token);

        var connecting = host.Connection.ConnectAsync();
        Assert.Equal("Connexion…", host.Connection.StateText);
        Assert.False(host.Connection.ConnectCommand.CanExecute(null));
        host.Connection.DisconnectCommand.Execute(null);
        await connecting;

        Assert.Equal(FogConnectionState.Disconnected, host.Connection.State);
        Assert.Null(host.Connection.Error);
    });

    [Fact]
    public void RefusedCertificate_IsAcceptedInOneClick_ThenTheConnectionResumes() => UiThread.Run(async () =>
    {
        using var host = new FogHost();
        host.Fog.ServerUrl = FakeFogSite.Url;
        host.Fog.ApiToken = SecretValue.FromPlain(FakeFogSite.Token);
        host.Connection.State = FogConnectionState.Failed;
        host.Connection.IsCertificateRefused = true;
        Assert.True(host.Page.Server.CanAcceptCertificate);

        await host.Page.Server.AcceptCertificateCommand.ExecuteAsync(null);

        Assert.Equal(FakeFogAccess.Fingerprint, host.Fog.CaFingerprint);
        Assert.True(host.Connection.IsConnected);
        Assert.StartsWith("FOG Server CA", host.Page.Server.Operation.Result, StringComparison.Ordinal);
    });

    // ----- Publication -----

    [Fact]
    public void Publication_IsPreviewedThenSent_AndASecondPreviewIsIdentical() => UiThread.Run(async () =>
    {
        using var host = new FogHost();
        host.Site.AddGroup("Salles");
        var page = await host.ConnectAsync();
        page.Image.Enabled = true;
        page.Image.ImageName = "Windows 11 Accueil";
        page.Image.PublishNow.Enabled = true;
        page.Image.PublishNow.Groups.Text = "Salles; Accueil";
        var publish = page.Image.PublishNow;
        Assert.False(publish.SendCommand.CanExecute(null));

        await publish.PreviewCommand.ExecuteAsync(null);

        Assert.Null(publish.Operation.Error);
        Assert.Empty(host.Site.Writes);
        Assert.Contains(publish.Lines, l => l.State == "À créer" && l.Title.Contains("Windows 11 Accueil", StringComparison.Ordinal));
        Assert.True(publish.SendCommand.CanExecute(null));

        await publish.SendCommand.ExecuteAsync(null);

        Assert.DoesNotContain(publish.Lines, l => l.IsFailure);
        Assert.Contains(publish.Lines, l => l.State == "Créé");
        Assert.Equal("Windows 11 Accueil", Assert.Single(host.Site.All("image"))["name"]!.ToString());
        Assert.Contains("Windows 11 Accueil", host.Connection.Lists.Images.Select(i => i.Name));
        Assert.False(publish.SendCommand.CanExecute(null));

        await publish.PreviewCommand.ExecuteAsync(null);
        Assert.All(publish.Lines.Where(l => l.Title.StartsWith("Image", StringComparison.Ordinal)), l => Assert.Equal("Identique", l.State));

        Assert.False(publish.SendCommand.CanExecute(null));

        publish.CloseCommand.Execute(null);
        Assert.False(publish.HasReport);

        // FOG ne restitue pas le mot de passe de jonction : il reste à envoyer, même seul.
        host.Site.Add("setting", new JsonObject { ["name"] = "FOG_AD_DEFAULT_DOMAINNAME", ["value"] = "corp.test" });
        host.Site.Add("setting", new JsonObject { ["name"] = "FOG_AD_DEFAULT_OU", ["value"] = "" });
        host.Site.Add("setting", new JsonObject { ["name"] = "FOG_AD_DEFAULT_USER", ["value"] = "jonction" });
        host.Site.Add("setting", new JsonObject { ["name"] = "FOG_AD_DEFAULT_PASSWORD", ["value"] = "" });
        host.Host.Session.Preset.Domain = new DomainJoinOptions { Domain = "corp.test", Username = "jonction", Password = SecretValue.FromPlain("mdp") };
        publish.ActiveDirectoryDefaults = true;
        await publish.PreviewCommand.ExecuteAsync(null);
        Assert.True(publish.SendCommand.CanExecute(null));
    });

    [Fact]
    public void CancelledPublication_KeepsWhatIsDone_AndCanStartAgain() => UiThread.Run(async () =>
    {
        using var host = new FogHost();
        var page = await host.ConnectAsync();
        page.Image.Enabled = true;
        page.Image.ImageName = "Windows 11";
        page.Image.PublishNow.Enabled = true;
        page.Image.PublishNow.Groups.Text = "Salles";
        var publish = page.Image.PublishNow;
        await publish.PreviewCommand.ExecuteAsync(null);
        host.Site.Delay = static (route, token) => route.StartsWith("group", StringComparison.Ordinal) ? Task.Delay(Timeout.Infinite, token) : Task.CompletedTask;

        var sending = publish.SendCommand.ExecuteAsync(null);
        await FogHost.WaitAsync(() => publish.Lines.Count > 0);
        Assert.False(publish.PreviewCommand.CanExecute(null));
        Assert.False(publish.CloseCommand.CanExecute(null));
        publish.Operation.CancelCommand.Execute(null);
        await sending;

        Assert.Single(host.Site.All("image"));
        Assert.Contains(publish.Lines, l => l.State == "Créé");
        Assert.Null(publish.Operation.Error);
        Assert.True(publish.PreviewCommand.CanExecute(null));
    });

    [Fact]
    public void Preview_ConnectsByItself_AndStopsOnAnError() => UiThread.Run(async () =>
    {
        using var host = new FogHost();
        host.Fog.ServerUrl = FakeFogSite.Url;
        host.Fog.ApiToken = SecretValue.FromPlain("autre");
        await host.Page.Image.PublishNow.PreviewCommand.ExecuteAsync(null);
        Assert.Equal("FOG refuse ces identifiants.", host.Connection.Error);

        host.Fog.ApiToken = SecretValue.FromPlain(FakeFogSite.Token);
        await host.Page.Image.PublishNow.PreviewCommand.ExecuteAsync(null);
        Assert.True(host.Connection.IsConnected);
    });

    // ----- Menu PXE -----

    [Fact]
    public void MenuEntries_AreReadCreatedChangedAndDeleted() => UiThread.Run(async () =>
    {
        using var host = new FogHost();
        var page = await host.ConnectAsync();
        page.SelectedTab = 6;
        await page.OnActivatedAsync();
        await FogHost.WaitAsync(() => page.Menu.Entries.Count == 1 && page.Menu.Operation.IsIdle);
        Assert.True(page.Menu.Entries[0].IsBuiltIn);
        Assert.Contains("fog.local", page.Menu.DefaultEntry.Suggestions);

        page.Menu.AddCommand.Execute(null);
        page.Menu.Form!.Name = "mauvais nom";
        await page.Menu.SaveCommand.ExecuteAsync(null);
        Assert.NotNull(page.Menu.Operation.Error);
        Assert.NotNull(page.Menu.Form);
        Assert.Empty(host.Site.Writes);

        page.Menu.Form.Name = "ntlike.depannage";
        page.Menu.Form.Description = "Dépannage";
        page.Menu.Form.Visibility = FogPxeMenuVisibility.Registered;
        page.Menu.Form.Order = 12;
        page.Menu.Form.IsDefault = true;
        page.Menu.Form.Script = "echo a\r\nboot";
        await page.Menu.SaveCommand.ExecuteAsync(null);

        Assert.Null(page.Menu.Form);
        var created = host.Site.Named("pxemenuoptions", "ntlike.depannage");
        Assert.Equal(("echo a\nboot", "1", "true"), (created["params"]!.ToString(), created["regMenu"]!.ToString(), created["default"]!.ToString()));
        Assert.Equal("false", host.Site.Named("pxemenuoptions", "fog.local")["default"]!.ToString());
        var row = page.Menu.Entries.Single(e => e.Name == "ntlike.depannage");
        Assert.Equal(("Postes inscrits", true), (row.Visibility, row.IsDefault));

        page.Menu.SelectedEntry = row;
        page.Menu.EditCommand.Execute(null);
        page.Menu.Form!.Description = "Secours";
        await page.Menu.SaveCommand.ExecuteAsync(null);
        Assert.Equal("Secours", host.Site.Named("pxemenuoptions", "ntlike.depannage")["description"]!.ToString());

        page.Menu.SelectedEntry = page.Menu.Entries.Single(e => e.Name == "ntlike.depannage");
        host.Dialogs.ConfirmAnswer = false;
        await page.Menu.DeleteCommand.ExecuteAsync(null);
        Assert.Equal(2, page.Menu.Entries.Count);
        host.Dialogs.ConfirmAnswer = true;
        await page.Menu.DeleteCommand.ExecuteAsync(null);
        Assert.Single(page.Menu.Entries);
        Assert.False(page.Menu.EditCommand.CanExecute(null));
    });

    // ----- Pilotes -----

    [Fact]
    public void Models_ComeFromThisComputerAndFromTheServer() => UiThread.Run(async () =>
    {
        using var host = new FogHost();
        host.Site.AddHost("PC-01", "0a:1b:2c:00:00:01", "Latitude 5450");
        host.Site.AddHost("PC-02", "0a:1b:2c:00:00:02", "OptiPlex 7020");
        var page = await host.ConnectAsync();
        page.SelectedTab = 8;
        await page.OnActivatedAsync();
        await FogHost.WaitAsync(() => page.Drivers.HasKnownModels);
        Assert.Equal(["Latitude 5450", "OptiPlex 7020"], page.Drivers.KnownModels);

        await page.Drivers.AddThisComputerCommand.ExecuteAsync(null);
        Assert.Equal(["OptiPlex 7020"], page.Drivers.KnownModels);
        page.Drivers.PickedModel = "OptiPlex 7020";
        Assert.Equal(["Latitude 5450", "OptiPlex 7020"], host.Fog.ModelDrivers.Models.Select(m => m.Model));

        // Une seconde demande pour le même modèle complète la ligne.
        page.Drivers.AddModel("latitude 5450", @"D:\Pilotes\5450");
        Assert.Equal(@"D:\Pilotes\5450", host.Fog.ModelDrivers.Models[0].Path);

        host.Dialogs.FoldersToOpen.Enqueue(@"D:\Pilotes\7020");
        page.Drivers.Models[1].BrowseCommand.Execute(null);
        Assert.Equal(@"D:\Pilotes\7020", host.Fog.ModelDrivers.Models[1].Path);

        page.Drivers.RemoveCommand.Execute(page.Drivers.Models[0]);
        Assert.Equal(["OptiPlex 7020"], host.Fog.ModelDrivers.Models.Select(m => m.Model));

        host.Access.Model = null;
        await page.Drivers.AddThisComputerCommand.ExecuteAsync(null);
        Assert.Equal("Modèle de cet ordinateur introuvable.", page.Drivers.Operation.Error);
    });

    [Fact]
    public void Pack_IsChosenInTheDialog_AndReplacesTheFolder() => UiThread.Run(async () =>
    {
        var picker = new Picker { Answer = new DriverPackReference { Manufacturer = "Dell", Model = "Latitude 5450", OsVersion = "11 24H2" } };
        using var host = new FogHost(configure: services => services.AddSingleton<IDriverPackPicker>(picker));
        var drivers = host.Page.Drivers;
        var row = drivers.AddModel("Latitude 5450", @"D:\Pilotes\5450");
        await drivers.PickPackCommand.ExecuteAsync(row);
        Assert.Equal("Latitude 5450", picker.Query!.Model);
        Assert.Same(picker.Answer, host.Fog.ModelDrivers.Models[0].Pack);
        Assert.Equal(string.Empty, host.Fog.ModelDrivers.Models[0].Path);
        Assert.Equal("Pack Dell Latitude 5450, Windows 11 24H2", row.PathPlaceholder);

        // Une boîte fermée sans choix ne change rien ; une ligne vide prend le nom du pack.
        picker.Answer = null;
        await drivers.PickPackCommand.ExecuteAsync(row);
        Assert.True(row.HasPack);
        Assert.Equal("Latitude 5450", picker.Current!.Model);
        row.RemovePackCommand.Execute(null);
        Assert.Null(host.Fog.ModelDrivers.Models[0].Pack);
        Assert.Equal("Dossier des pilotes", row.PathPlaceholder);

        picker.Answer = new DriverPackReference { Manufacturer = "HP", Model = "EliteBook 840" };
        var empty = drivers.AddModel(string.Empty);
        await drivers.PickPackCommand.ExecuteAsync(empty);
        Assert.Equal("EliteBook 840", empty.Model);
    });

    [Fact]
    public void DriverSending_FetchesThePacksFirst() => UiThread.Run(async () =>
    {
        using var host = new FogHost();
        host.Fog.Enabled = true;
        host.Fog.Ssh.Enabled = true;
        var drivers = host.Page.Drivers;
        drivers.Enabled = true;
        drivers.AddModel("Absent 9000").Pack = new DriverPackReference { Manufacturer = "Dell", Model = "Absent 9000" };
        await drivers.SendCommand.ExecuteAsync(null);
        Assert.Contains("Absent 9000", drivers.Operation.Error);
        Assert.Equal([DriverPackRead.Normal], host.Host.DriverPacks.Reads);
    });

    private sealed class Picker : IDriverPackPicker
    {
        public DriverPackReference? Answer { get; set; }

        public DriverPackQuery? Query { get; private set; }

        public DriverPackReference? Current { get; private set; }

        public Task<DriverPackReference?> PickAsync(DriverPackQuery? query, DriverPackReference? current = null)
        {
            (Query, Current) = (query, current);
            return Task.FromResult(Answer);
        }
    }

    [Fact]
    public void ServerKey_IsAcceptedInOneClick() => UiThread.Run(async () =>
    {
        using var host = new FogHost();
        host.Page.Server.ServerUrl = FakeFogSite.Url;
        await host.Page.Drivers.Ssh.AcceptKeyCommand.ExecuteAsync(null);
        Assert.Equal(FakeFogAccess.SshKey, host.Fog.Ssh.HostKeyFingerprint);
        Assert.Equal("fog.exemple.fr", host.Page.Drivers.Ssh.HostPlaceholder);

        host.Access.Failure = new System.Net.Sockets.SocketException(10061);
        await host.Page.Drivers.Ssh.AcceptKeyCommand.ExecuteAsync(null);
        Assert.NotNull(host.Page.Drivers.Operation.Error);
        Assert.Equal(FakeFogAccess.SshKey, host.Fog.Ssh.HostKeyFingerprint);
    });

    [Fact]
    public void DriverSending_SaysWhatIsMissing() => UiThread.Run(async () =>
    {
        using var host = new FogHost();
        await host.Page.Drivers.SendCommand.ExecuteAsync(null);

        Assert.NotNull(host.Page.Drivers.Operation.Error);
        Assert.True(host.Page.Drivers.SendCommand.CanExecute(null));
    });

    [Fact]
    public void Drivers_AreSentWithoutABuild_AndTheResultIsShown() => UiThread.Run(async () =>
    {
        var shell = new FakeSshServer();
        using var host = SendingHost(shell);
        var folder = Directory.CreateDirectory("pilotes-" + Guid.NewGuid().ToString("N"));
        try
        {
            await File.WriteAllTextAsync(Path.Combine(folder.FullName, "reseau.inf"), "[Version]");
            var drivers = Prepare(host, folder.Name);

            await drivers.SendCommand.ExecuteAsync(null);

            Assert.Null(drivers.Operation.Error);
            Assert.Contains("fichiers envoyés", drivers.Operation.Result, StringComparison.Ordinal);
            Assert.Contains(shell.Files, f => f.EndsWith("/reseau.inf", StringComparison.Ordinal));
            Assert.Equal(("fog.exemple.fr", "deploiement", FakeFogAccess.SshKey), (shell.Settings!.Host, shell.Settings.UserName, shell.Settings.HostKeyFingerprint));
            Assert.Equal("mot-de-passe-ssh", shell.Password);
            Assert.DoesNotContain("mot-de-passe-ssh", host.Log, StringComparison.Ordinal);
            Assert.True(drivers.Operation.IsIdle);

            // Un refus du serveur tient sur une ligne et l'envoi peut être relancé.
            shell.Failure = new FogServerShellException("Clé SSH du serveur refusée.");
            await drivers.SendCommand.ExecuteAsync(null);
            Assert.Equal("Clé SSH du serveur refusée.", drivers.Operation.Error);
            Assert.True(drivers.SendCommand.CanExecute(null));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    });

    [Fact]
    public void DriverSending_CanBeCancelled() => UiThread.Run(async () =>
    {
        var shell = new FakeSshServer { Wait = true };
        using var host = SendingHost(shell);
        var folder = Directory.CreateDirectory("pilotes-" + Guid.NewGuid().ToString("N"));
        try
        {
            var drivers = Prepare(host, folder.Name);
            var sending = drivers.SendCommand.ExecuteAsync(null);
            Assert.False(drivers.SendCommand.CanExecute(null));
            drivers.Operation.CancelCommand.Execute(null);
            await sending;

            Assert.Null(drivers.Operation.Error);
            Assert.True(drivers.SendCommand.CanExecute(null));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    });

    /// <summary>L'extension d'inscription passe par l'accès SSH de la page, à la publication.</summary>
    [Fact]
    public void Publication_ReachesTheServerBySsh_ForTheRegistrationPlugin() => UiThread.Run(async () =>
    {
        var shell = new FakeSshServer();
        using var host = SendingHost(shell);
        host.Fog.Enabled = true;
        var page = await host.ConnectAsync();
        page.Image.PublishNow.Enabled = true;
        page.Registration.Enabled = true;
        page.Registration.NameMask.Text = "UC{MAC:12}";
        Assert.Contains(page.Registration.Issues, i => i.Code == "NTL-FOG-223" && i.Detail!.Contains("extension", StringComparison.Ordinal));
        Assert.Equal("Modèle invalide", page.Registration.ExampleName);

        page.Registration.PluginEnabled = true;
        Assert.DoesNotContain(page.Registration.Issues, i => i.Code == "NTL-FOG-223");
        Assert.Equal("UC0A1B2C3D4E5F", page.Registration.ExampleName);
        Assert.Contains("PC-{SERIAL:8}", page.Registration.NameMask.Suggestions);
        Assert.Equal("Choisi par FOG", page.Registration.PrimaryDisk.Placeholder);
        page.Image.PublishNow.TargetDisk.Choice = TargetDiskChoice.Smallest;
        page.Registration.OnVisibleChanged(true);
        Assert.Equal("Le plus petit", page.Registration.PrimaryDisk.Placeholder);
        page.Drivers.Ssh.Enabled = true;
        page.Drivers.Ssh.UserName = "deploiement";
        page.Drivers.Ssh.Password.Input = "mot-de-passe-ssh";
        page.Drivers.Ssh.Fingerprint = FakeFogAccess.SshKey;

        await page.Image.PublishNow.PreviewCommand.ExecuteAsync(null);

        Assert.Equal("deploiement", shell.Settings?.UserName);
        Assert.Contains(page.Image.PublishNow.Lines, l => l.Title.Contains("xtension", StringComparison.Ordinal));
    });

    private static FogHost SendingHost(FakeSshServer shell) => new(configure: services =>
    {
        services.AddSingleton<IFogServerShellFactory>(shell);
        services.AddSingleton<IPlanInputs>(NoPlanInputs.Instance);
    });

    private static FogDriversViewModel Prepare(FogHost host, string folder)
    {
        var page = host.Page;
        page.Server.ServerUrl = FakeFogSite.Url;
        page.Drivers.AddModel("Latitude 5450", folder);
        page.Drivers.Ssh.Enabled = true;
        page.Drivers.Ssh.UserName = "deploiement";
        page.Drivers.Ssh.Password.Input = "mot-de-passe-ssh";
        page.Drivers.Ssh.Fingerprint = FakeFogAccess.SshKey;
        return page.Drivers;
    }

    /// <summary>Serveur FOG joint par SSH, en mémoire.</summary>
    private sealed class FakeSshServer : IFogServerShellFactory, IFogServerShell
    {
        public FogSshSettings? Settings { get; private set; }

        public string? Password { get; private set; }

        public Exception? Failure { get; set; }

        public bool Wait { get; init; }

        public System.Collections.Concurrent.ConcurrentBag<string> Files { get; } = [];

        public async Task<IFogServerShell> ConnectAsync(FogSshSettings settings, ISecretResolver secrets, CancellationToken cancellationToken)
        {
            if (Wait)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            Settings = settings;
            Password = secrets.Resolve(settings.Password, "SSH");
            return Failure is null ? this : throw Failure;
        }

        public Task<IReadOnlyList<FogServerFile>> ListAsync(string directory, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<FogServerFile>>([]);

        public Task CreateDirectoryAsync(string directory, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task UploadAsync(Stream content, string path, DateTime? modifiedUtc, Action<long>? sent, CancellationToken cancellationToken)
        {
            sent?.Invoke(content.Length);
            Files.Add(path);
            return Task.CompletedTask;
        }

        public Task DeleteAsync(string path, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<FogServerCommandResult> RunAsync(string command, string? input, CancellationToken cancellationToken) =>
            Task.FromResult(new FogServerCommandResult(0, command.StartsWith("if [", StringComparison.Ordinal) ? "sudo" : string.Empty));

        public void Dispose()
        {
        }
    }
}
