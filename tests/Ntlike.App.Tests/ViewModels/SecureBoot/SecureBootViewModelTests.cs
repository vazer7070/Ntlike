using Ntlike.App.Messages;
using Ntlike.App.Services;
using Ntlike.App.Services.Deploy;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.Tests.ViewModels.Deploy;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.ViewModels.Pages;
using Ntlike.App.ViewModels.SecureBoot;
using Ntlike.Core.Deployment.Reports;
using Ntlike.Core.Execution;
using Ntlike.Core.Presets;
using Ntlike.Core.SecureBoot;
using Ntlike.Tests.Shared;
using CommunityToolkit.Mvvm.Messaging;

namespace Ntlike.App.Tests.ViewModels.SecureBoot;

public sealed class SecureBootViewModelTests : IDisposable
{
    private const string Iso = @"D:\ISO\Win11.iso";

    private readonly TestHost _host = new();

    private SecureBootViewModel Page => _host.Get<SecureBootViewModel>();

    public void Dispose() => _host.Dispose();

    [Fact]
    public async Task Check_ShowsWhatTheBuildWillProduce_ThenWhatWasRead()
    {
        _host.BootAudits.Audits[Iso] = FakeBootAudits.WindowsIso(Iso);
        _host.Session.LoadPreset(new Preset { Output = { CreateIso = true, IsoBootCertificate = IsoBootCertificate.UefiCa2023 } }, null);
        _host.Session.SourcePath = Iso;
        await Page.OnActivatedAsync();
        Assert.Equal(Iso, Page.Source);

        await Page.CheckCommand.ExecuteAsync(null);

        Assert.Equal(["Après construction", "Après construction", Iso, Iso, Iso, Iso, Iso, Iso, Iso], Page.Rows.Select(r => r.Source));
        var iso = Page.Rows[0];
        Assert.Equal(("ISO produite", "Windows UEFI CA 2023", "SVN 7.0"), (iso.Place, iso.SignedBy, iso.Level));
        Assert.Equal((BootStart.Blocked, BootStart.Starts, BootStart.Starts), (iso.Only2011.State, iso.Both.State, iso.Revoked2011.State));
        Assert.Equal(BootStart.Refused, Page.Rows.Last().Only2011.State);
        Assert.Contains("SHA-256 5F0A1C77", iso.Details, StringComparison.Ordinal);

        // Le choix du preset change la prévision sans relire l'image.
        _host.Session.Preset.Output.IsoBootCertificate = IsoBootCertificate.Pca2011;
        await Page.OnActivatedAsync();
        Assert.Equal(BootStart.Starts, Page.Rows[0].Only2011.State);
        Assert.Contains("Après construction · ISO produite · bootmgfw.efi", Page.NotReady);
        Assert.Single(_host.BootAudits.Calls);

        // Une clé lue ensuite n'est pas ce que le preset construit.
        const string Key = @"E:\";
        _host.BootAudits.Audits[Key] = FakeBootAudits.Audit(Key, ("boot", "boot.wim #1 · Windows/Boot/EFI", [FakeBootAudits.File("bootmgfw.efi")], false));
        Page.Source = Key;
        await Page.CheckCommand.ExecuteAsync(null);
        Assert.Equal("Windows Production PCA 2011", Page.Rows[0].SignedBy);
        Assert.Equal(["ISO produite", "Disque des PC"], Page.Rows.Where(r => r.Source == "Après construction").Select(r => r.Place));
        _host.Session.SourcePath = @"D:\ISO\Autre.iso";
        await Page.OnActivatedAsync();
        Assert.DoesNotContain("Après construction", Page.Rows.Select(r => r.Source));

        Page.ClearCommand.Execute(null);
        Assert.Empty(Page.Rows);
        Assert.False(Page.ClearCommand.CanExecute(null));
    }

    [Fact]
    public async Task Server_AndSiteKeys_AreGivenToTheReader()
    {
        _host.Session.Preset.Deployment.Pxe.ServerAddress = "192.0.2.10";
        await Page.OnActivatedAsync();
        Assert.Contains("tftp://192.0.2.10", Page.Sources);
        _host.BootAudits.Audits["tftp://192.0.2.10"] = FakeBootAudits.PxeServer("tftp://192.0.2.10");
        _host.Dialogs.FilesToOpen.Enqueue(@"C:\Cles\dbx.bin");
        Page.BrowseRevocationsCommand.Execute(null);
        Page.Certificates.NewItem = @"C:\Cles\site.cer";
        Page.Certificates.AddCommand.Execute(null);

        Page.Source = "tftp://192.0.2.10";
        await Page.CheckCommand.ExecuteAsync(null);

        Assert.Equal([@"tftp://192.0.2.10 C:\Cles\site.cer C:\Cles\dbx.bin"], _host.BootAudits.Calls);
        Assert.Equal(["tftp://192.0.2.10 · snponly.efi"], Page.NotReady);
        var saved = _host.Get<IAppSettingsStore>().Load();
        Assert.Equal((@"C:\Cles\site.cer", @"C:\Cles\dbx.bin"), (saved.SecureBootCertificates.Single(), saved.SecureBootRevocations));

        // Un échec se dit et garde le tableau.
        _host.BootAudits.FailNext = new IOException("Aucune réponse TFTP de 192.0.2.10.");
        await Page.CheckCommand.ExecuteAsync(null);
        Assert.Contains("Aucune réponse TFTP", Assert.Single(_host.Dialogs.Messages, m => m.Kind == "error").Message, StringComparison.Ordinal);
        Assert.Equal(2, Page.Rows.Count);

        Page.Source = @"E:\vide";
        await Page.CheckCommand.ExecuteAsync(null);
        Assert.Equal([@"E:\vide : aucun fichier de démarrage UEFI"], Page.Problems);
    }

    [Fact]
    public void Steps_AreWrittenOneByOne_AndWarn()
    {
        Assert.Equal((false, false, false), (Page.Deploy2023, Page.Revoke2011, Page.ApplySvn));

        Page.Revoke2011 = true;

        Assert.True(_host.Session.IsDirty);
        Assert.Equal((false, true, false), (_host.Session.Preset.SecureBoot.Deploy2023, _host.Session.Preset.SecureBoot.Revoke2011, _host.Session.Preset.SecureBoot.ApplySvn));
        Assert.Equal(["NTL-SB-104"], Page.Issues.Select(i => i.Code));
        Page.Deploy2023 = true;
        Page.ApplySvn = true;
        Assert.Empty(Page.Issues);

        _host.Session.LoadPreset(new Preset(), null);
        Assert.False(Page.Revoke2011);
        Assert.False(_host.Session.IsDirty);
        _host.Session.LoadPreset(new Preset { System = PresetSystem.Linux }, null);
        Assert.False(Page.IsWindows);
    }

    [Fact]
    public async Task Fleet_AdvisesALoader()
    {
        using var folder = new TemporaryReports(("PC-01", "Latitude 5420", false), ("PC-02", "ThinkPad T14", true));
        Assert.False(Page.ReadFleetCommand.CanExecute(null));
        _host.Session.LoadPreset(new Preset { PostSetup = { Report = { Enabled = true, Folder = folder.Path } } }, null);

        await Page.ReadFleetCommand.ExecuteAsync(null);

        Assert.Equal("1 modèle sur 2 ne fait confiance qu'à 2011", Page.FleetText);
        Assert.Equal("2011 seul : Latitude 5420", Page.FleetModels);
        Assert.Equal("Chargeur conseillé : 2011", Page.LoaderText);
        Page.UseLoaderCommand.Execute(null);
        Assert.Equal((IsoBootCertificate.Pca2011, IsoBootCertificate.Pca2011), (_host.Session.Preset.Output.IsoBootCertificate, _host.Session.Preset.Deployment.Network.BootCertificate));
        Assert.True(_host.Session.IsDirty);
    }

    /// <summary>Un jeton FOG refusé en cours de route se dit comme sur la page FOG ; il arrêtait la lecture par une exception.</summary>
    [Fact]
    public void Fleet_SaysThatTheServerRefuses() => UiThread.Run(async () =>
    {
        using var fog = new FogHost();
        await fog.ConnectAsync();
        var page = fog.Host.Get<SecureBootViewModel>();
        Assert.True(page.ReadFleetCommand.CanExecute(null));
        fog.Site.Intercept = (_, _) => new HttpResponseMessage(System.Net.HttpStatusCode.Unauthorized);

        await page.ReadFleetCommand.ExecuteAsync(null);

        Assert.StartsWith("FOG refuse ces identifiants.", Assert.Single(fog.Dialogs.Messages, m => m.Kind == "error").Message, StringComparison.Ordinal);
        Assert.False(page.Operation.IsRunning);
    });

    [Fact]
    public async Task ThisComputer_IsATabOfTheInstalledPage()
    {
        var installed = _host.Get<InstalledViewModel>();
        string? page = null;
        _host.Messenger.Register<NavigateToPageNamedRequest>(this, (_, m) => page = m.PageTypeName);
        Page.ShowThisComputerCommand.Execute(null);
        Assert.Equal((nameof(InstalledViewModel), 4), (page, installed.SelectedTab));

        await Task.CompletedTask;
    }

    private sealed class TemporaryReports : IDisposable
    {
        public TemporaryReports(params (string Name, string Model, bool Has2023)[] computers)
        {
            foreach (var (name, model, has2023) in computers)
            {
                var state = FakeBootAudits.Computer();
                var report = ComputerReportSamples.Report(name) with
                {
                    SecureBoot = has2023 ? state : state with { Trusted = [state.Trusted[0]] },
                    Computer = new() { Model = model, Serial = name },
                };
                File.WriteAllText(System.IO.Path.Combine(Path, name + ".json"), report.ToJson());
            }
        }

        public string Path { get; } = Directory.CreateTempSubdirectory("ntlike-sb-").FullName;

        public void Dispose() => TestFolder.Delete(Path);
    }
}
