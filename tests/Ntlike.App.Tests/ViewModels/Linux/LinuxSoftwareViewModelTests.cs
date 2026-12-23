using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.Tests.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Linux;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Linux.Software;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Validation;

namespace Ntlike.App.Tests.ViewModels.Linux;

public class LinuxSoftwareViewModelTests
{
    private const string Folder = @"D:\Presets\";

    private static LinuxImageInfo Ubuntu => new() { Kind = LinuxImageKind.Casper, Family = LinuxFamily.Debian, Distribution = "ubuntu", Version = "26.04.1", Architecture = "amd64" };

    private static Preset With(params LinuxSoftwareItem[] items)
    {
        var preset = new Preset { System = PresetSystem.Linux };
        preset.Linux.Software.Items.AddRange(items);
        return preset;
    }

    private static async Task<LinuxSoftwareViewModel> OpenAsync(PostSetupHost host)
    {
        host.Session.LinuxImage = Ubuntu;
        var page = host.Host.Main.Pages.OfType<LinuxSoftwareViewModel>().Single();
        page.EditDelay = TimeSpan.Zero;
        await page.OnActivatedAsync();
        await page.Checking;
        host.Session.IsDirty = false;
        return page;
    }

    private static List<LinuxSoftwareItem> Items(PostSetupHost host) => host.Preset.Linux.Software.Items;

    private static LinuxSoftwareItemViewModel Detail(LinuxSoftwareViewModel page, int index)
    {
        page.List.Selected = page.List.Items[index];
        return Assert.IsType<LinuxSoftwareItemViewModel>(page.List.Selected);
    }

    private static void Check(PostSetupHost host, Action edit, Func<LinuxSoftwareItem, bool> written, [CallerArgumentExpression(nameof(edit))] string? what = null)
    {
        host.Session.IsDirty = false;
        edit();
        Assert.True(written(Items(host)[0]), what);
        Assert.True(host.Session.IsDirty, what + " : preset non marqué");
    }

    [Fact]
    public void Les_fichiers_et_les_dossiers_deviennent_des_logiciels() => UiThread.Run(async () =>
    {
        using var host = new PostSetupHost(With());
        host.Inputs.AddBytes(Folder + "code_1.93.1_amd64.deb", [1]).AddBytes(Folder + @"outils\agent.run", [1]).AddBytes(Folder + @"outils\lisezmoi.txt", [1]).AddBytes(Folder + @"outils\sous\Editeur-x86_64.AppImage", [1])
            .AddBytes(Folder + @"vide\notes.txt", [1]);
        var page = await OpenAsync(host);

        host.Dialogs.FilesToOpen.Enqueue(Folder + "code_1.93.1_amd64.deb");
        await page.BrowseFilesCommand.ExecuteAsync(null);
        host.Dialogs.FoldersToOpen.Enqueue(Folder + "outils");
        await page.BrowseFolderCommand.ExecuteAsync(null);

        Assert.Equal([("code", LinuxSoftwareKind.Package), ("agent", LinuxSoftwareKind.Installer), ("Editeur", LinuxSoftwareKind.AppImage)], Items(host).Select(i => (i.Name, i.Kind)));
        Assert.True(host.Session.IsDirty);
        await page.Checking;
        Assert.All(page.List.Items, i => Assert.Null(i.Attention));

        await page.AddFilesAsync([Folder + "vide"]);
        Assert.Equal("Aucun logiciel dans ce dossier.", Assert.Single(host.Dialogs.Messages).Message);
        Assert.Equal(3, Items(host).Count);
    });

    [Fact]
    public void Une_adresse_et_un_identifiant_s_ajoutent_au_clavier() => UiThread.Run(async () =>
    {
        using var host = new PostSetupHost(With());
        var page = await OpenAsync(host);
        Assert.False(page.AddTextCommand.CanExecute(null));

        page.NewText = "https://exemple.fr/outil_2.0_amd64.deb?a=1 ; /srv/partage/outil.tar.gz";
        page.AddTextCommand.Execute(null);
        page.Origin = LinuxSoftwareOrigin.Flatpak;
        page.NewText = "org.videolan.VLC; monremote:org.gimp.GIMP";
        page.AddTextCommand.Execute(null);
        page.Origin = LinuxSoftwareOrigin.Snap;
        page.NewText = "code";
        page.AddTextCommand.Execute(null);

        Assert.Equal(string.Empty, page.NewText);
        Assert.Equal([LinuxSoftwareKind.Package, LinuxSoftwareKind.Archive, LinuxSoftwareKind.Flatpak, LinuxSoftwareKind.Flatpak, LinuxSoftwareKind.Snap], Items(host).Select(i => i.Kind));
        Assert.Equal(["flathub:org.videolan.VLC", "monremote:org.gimp.GIMP", "code"], Items(host).Skip(2).Select(i => i.Source));
        Assert.Equal(LinuxMoment.FirstBoot, Items(host)[4].Moment);
    });

    [Fact]
    public void Chaque_propriete_est_ecrite() => UiThread.Run(async () =>
    {
        using var host = new PostSetupHost(With(new LinuxSoftwareItem { Name = "Outil", Source = "https://exemple.fr/outil.deb" }));
        host.Inputs.AddBytes(Folder + "outil.run", [1]);
        var page = await OpenAsync(host);
        var item = Detail(page, 0);
        Assert.True(item.RemoteSource);

        Check(host, () => item.NameField.Text = "Agent", i => i.Name == "Agent");
        Check(host, () => item.Embed = !item.Embed, i => !i.Embed);
        Check(host, () => item.Kind = LinuxSoftwareKind.Installer, i => i.Kind == LinuxSoftwareKind.Installer);
        Check(host, () => item.Source.Text = "outil.run", i => i.Source == "outil.run");
        Assert.True(item.LocalSource);
        Check(host, () => item.CopyWholeFolder = true, i => i.CopyWholeFolder);
        Check(host, () => item.Arguments.Text = "--cle {secret}", i => i.Arguments == "--cle {secret}");
        Check(host, () => item.Destination.Text = "/opt/agent", i => i.Destination == "/opt/agent");
        Check(host, () => item.Detection.Text = "command -v agent", i => i.Detection == "command -v agent");
        Check(host, () => item.SuccessExitCodes.Text = "0 ; 3", i => i.SuccessExitCodes is [0, 3]);
        Check(host, () => item.Timeout.Text = "5", i => i.TimeoutMinutes == 5);
        Check(host, () => item.Sha256.Text = new string('a', 64), i => i.Sha256?.Length == 64);
        Check(host, () => item.CatalogId.Text = "agent", i => i.CatalogId == "agent");
        Check(host, () => item.ContinueOnError = !item.ContinueOnError, i => !i.ContinueOnError);
        Check(host, () => item.Enabled = false, i => !i.Enabled);
        Check(host, () => item.Moment = LinuxMoment.FirstBoot, i => i.Moment == LinuxMoment.FirstBoot);
        Assert.True(item.ShowRestart);
        Check(host, () => item.RestartAfter = RestartBehavior.Always, i => i.RestartAfter == RestartBehavior.Always);
        Check(host, () => item.Conditions.ComputerKinds[0].IsChecked = true, i => i.Conditions is { ComputerKinds: [ComputerKind.Laptop] });
        Check(host, () => item.SecretArguments.Mode = SecretMode.Prompt, i => i.SecretArguments is { Storage: SecretStorage.Prompt });
    });

    [Fact]
    public void Un_secret_ecrit_ne_se_relit_pas() => UiThread.Run(async () =>
    {
        using var host = new PostSetupHost(With(new LinuxSoftwareItem { Name = "Agent", Kind = LinuxSoftwareKind.Installer, Source = "https://exemple.fr/a.run", SecretArguments = SecretValue.FromPlain("tres-secret") }));
        var page = await OpenAsync(host);
        var item = Detail(page, 0);

        Assert.Equal(string.Empty, item.SecretArguments.Password);
        Assert.True(item.SecretArguments.IsStored);
        Assert.DoesNotContain("tres-secret", item.Summary, StringComparison.Ordinal);
        Assert.False(host.Session.IsDirty);
    });

    [Fact]
    public void L_empreinte_se_calcule_s_annule_et_echoue_sans_bruit() => UiThread.Run(async () =>
    {
        using var host = new PostSetupHost(With(new LinuxSoftwareItem { Name = "Outil", Source = "outil.deb" }));
        byte[] content = [1, 2, 3];
        host.Inputs.AddBytes(Folder + "outil.deb", content);
        var page = await OpenAsync(host);
        var item = Detail(page, 0);
        var compute = Assert.IsAssignableFrom<CommunityToolkit.Mvvm.Input.IAsyncRelayCommand>(item.Sha256.ActionCommand);

        await compute.ExecuteAsync(null);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(content)), Items(host)[0].Sha256, ignoreCase: true);
        Assert.False(page.IsHashing);
        Assert.Empty(host.Dialogs.Messages);

        item.Sha256.Text = string.Empty;
        var running = compute.ExecuteAsync(null);
        page.CancelHashCommand.Execute(null);
        await running;
        Assert.False(page.IsHashing);

        host.ReadFailure = new IOException("disque retiré");
        await compute.ExecuteAsync(null);
        Assert.Contains("disque retiré", Assert.Single(host.Dialogs.Messages).Message, StringComparison.Ordinal);
        Assert.False(page.IsHashing);
    });

    [Fact]
    public void Les_problemes_sont_sur_leur_logiciel() => UiThread.Run(async () =>
    {
        using var host = new PostSetupHost(With(
            new LinuxSoftwareItem { Name = "Absent", Source = "absent.deb" },
            new LinuxSoftwareItem { Name = "Sans fichier", Source = string.Empty },
            new LinuxSoftwareItem { Name = "Bon", Source = "https://exemple.fr/bon.deb" }));
        var page = await OpenAsync(host);

        Assert.Equal([IssueSeverity.Warning, IssueSeverity.Error, null], page.List.Items.Select(i => i.Attention?.Severity));

        Detail(page, 1).Source.Text = "https://exemple.fr/autre.deb";
        await page.Checking;
        Assert.Null(page.List.Items[1].Attention);
    });

    [Fact]
    public void Le_catalogue_ajoute_selon_l_image_et_la_methode() => UiThread.Run(async () =>
    {
        using var host = new PostSetupHost(With());
        var page = await OpenAsync(host);
        Assert.False(page.Catalog.AddCommand.CanExecute(null));

        page.Catalog.Search = "vlc";
        var vlc = Assert.Single(page.Catalog.Items, i => i.Name.Contains("VLC", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(vlc.Methods, m => m.Value == LinuxSoftwareMethod.Distribution);
        vlc.IsChecked = true;
        page.Catalog.AddCommand.Execute(null);
        Assert.Contains("vlc", host.Preset.Linux.Packages.Install);
        Assert.True(vlc.IsAdded);
        Assert.True(host.Session.IsDirty);

        vlc.Method = LinuxSoftwareMethod.Flatpak;
        vlc.IsChecked = true;
        page.Catalog.AddCommand.Execute(null);
        Assert.Equal(LinuxSoftwareKind.Flatpak, Assert.Single(Items(host)).Kind);
        Assert.Single(page.List.Items);

        page.Catalog.Search = "rien de tel";
        Assert.Empty(page.Catalog.Items);
    });

    [Fact]
    public void Le_premier_demarrage_se_regle_et_un_autre_preset_remplace_tout() => UiThread.Run(async () =>
    {
        using var host = new PostSetupHost(With(new LinuxSoftwareItem { Name = "Outil", Source = "https://exemple.fr/outil.deb" }));
        var page = await OpenAsync(host);

        page.HoldLogin = false;
        page.RestartWhenDone = true;
        page.NetworkTimeout.Text = "60";
        page.MaximumRestarts.Text = "3";
        var options = host.Preset.Linux.FirstBoot;
        Assert.Equal((false, true, 60, 3), (options.HoldLogin, options.RestartWhenDone, options.NetworkTimeoutSeconds, options.MaximumRestarts));
        Assert.True(host.Session.IsDirty);

        host.Session.LoadPreset(With(), null);
        await page.Checking;
        Assert.Empty(page.List.Items);
        Assert.True(page.HoldLogin);
        Assert.Equal("300", page.NetworkTimeout.Text);
        Assert.False(host.Session.IsDirty);
    });
}
