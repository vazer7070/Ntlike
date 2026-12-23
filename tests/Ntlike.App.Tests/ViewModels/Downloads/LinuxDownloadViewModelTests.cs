using Ntlike.App.Services;
using Ntlike.App.Services.Downloads;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Downloads;
using Ntlike.App.ViewModels.Pages;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Downloads;
using Ntlike.Core.Imaging;

namespace Ntlike.App.Tests.ViewModels.Downloads;

/// <summary>Distributions Linux sur la page « Télécharger ».</summary>
public sealed class LinuxDownloadViewModelTests
{
    [Fact]
    public void Windows_and_linux_share_one_list() => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop);
        var page = bench.Page;
        Assert.Equal(["Windows 11", "Windows 10", "Windows Server", "Ubuntu", "Debian", "Red Hat Enterprise Linux"], page.SystemChoices.Select(s => s.Label));
        await page.OnActivatedAsync();
        Assert.Equal(("Windows 11", false, "Page Microsoft"), (page.SelectedSystem!.Label, page.IsLinux, page.PageText));
        Assert.Empty(bench.Linux.Reads);

        await ChooseAsync(bench, "Ubuntu");
        Assert.Equal((true, "Page officielle", "Télécharger"), (page.IsLinux, page.PageText, page.ActionText));
        Assert.Equal("6,0 Go", page.SizeText);
        Assert.Equal("Liste du 01/12/2026 · Maintenance jusqu'au 29/05/2099", page.DateText);
        Assert.Null(page.Notice);

        await ChooseAsync(bench, "Windows 10");
        Assert.Equal((false, WindowsFamily.Windows10), (page.IsLinux, page.Choice.SelectedFamily!.Value));
        Assert.Equal(page.Choice.SizeText, page.SizeText);

        page.Choice.SelectedFamily = page.Choice.Families[2];
        Assert.Equal("Windows Server", page.SelectedSystem!.Label);
    });

    [Fact]
    public void Last_long_term_desktop_is_proposed_and_choices_are_kept() => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop);
        var choice = await ChooseAsync(bench, "Ubuntu");
        Assert.Equal(["26.10", "26.04 LTS", "4.10"], choice.Versions.Select(v => v.Label));
        Assert.Equal("26.04 LTS | amd64 | Bureau | ubuntu-26.04.1-desktop-amd64.iso", Texts(choice));
        Assert.Equal(["amd64", "arm64", "riscv64"], choice.Architectures.Select(a => a.Label));
        Assert.Equal(2, choice.Files.Count);

        choice.SelectedArchitecture = choice.Architectures[1];
        Assert.Equal("26.04 LTS | arm64 | Bureau | ubuntu-26.04.1-desktop-arm64.iso", Texts(choice));
        choice.SelectedArchitecture = choice.Architectures[0];
        choice.SelectedEdition = choice.Editions.Single(e => e.Label == "Serveur");
        await SelectVersionAsync(bench, "26.10");
        Assert.Equal("26.10 | amd64 | Serveur | ubuntu-26.10-live-server-amd64.iso", Texts(choice));
        await SelectVersionAsync(bench, "4.10");
        Assert.Equal("4.10 | i386 | Installeur texte | warty-release-install-i386.iso", Texts(choice));
        Assert.EndsWith("Maintenance terminée le 30/04/2006", choice.DateText, StringComparison.Ordinal);

        // L'architecture voulue revient dès qu'elle existe.
        await SelectVersionAsync(bench, "26.04");
        Assert.Equal("26.04 LTS | amd64 | Serveur | ubuntu-26.04.1-live-server-amd64.iso", Texts(choice));
        Assert.Equal(["ubuntu", "ubuntu 26.04", "ubuntu 26.10", "ubuntu 4.10"], bench.Linux.Reads);
    });

    [Fact]
    public void Emptied_drop_down_does_not_change_the_choice() => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop);
        var choice = bench.Page.LinuxChoice;
        choice.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(choice.Versions): choice.SelectedVersion = null; break;
                case nameof(choice.Architectures): choice.SelectedArchitecture = null; break;
                case nameof(choice.Editions): choice.SelectedEdition = null; break;
                case nameof(choice.Files): choice.SelectedFile = null; break;
            }
        };
        await ChooseAsync(bench, "Ubuntu");
        choice.SelectedFile = choice.Files[1];
        Assert.Equal("26.04 LTS | amd64 | Bureau | ubuntu-26.04-desktop-amd64.iso", Texts(choice));
    });

    [Fact]
    public void Silent_site_and_missing_checksum_are_told() => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop);
        var choice = await ChooseAsync(bench, "Ubuntu");
        choice.SelectedArchitecture = choice.Architectures[2];
        Assert.Equal("Sans empreinte publiée : fichier non vérifiable.", bench.Page.Notice);

        bench.Linux.Errors.Add("cdimage.ubuntu.com : Le serveur ne répond pas.");
        await bench.Page.RefreshCommand.ExecuteAsync(null);
        Assert.Equal("cdimage.ubuntu.com : Le serveur ne répond pas.", bench.Page.Notice);
        Assert.Equal("ubuntu 26.04+", bench.Linux.Reads[^1]);

        await ChooseAsync(bench, "Debian");
        Assert.Equal(("cdimage.ubuntu.com : Le serveur ne répond pas.", "Ouvrir la page officielle"), (bench.Page.Notice, bench.Page.ActionText));
        bench.Linux.Before = _ => throw new DownloadException(DownloadErrorKind.Network, "Serveur injoignable.");
        await bench.Page.RefreshCommand.ExecuteAsync(null);
        Assert.Equal("Serveur injoignable.", bench.Page.Notice);
    });

    [Fact]
    public void Publisher_with_an_account_only_opens_its_page() => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop);
        await ChooseAsync(bench, "Red Hat Enterprise Linux");
        Assert.Equal(("Ouvrir la page officielle", false, null), (bench.Page.ActionText, bench.Page.ShowsPageLink, bench.Page.Notice));
        Assert.Equal((true, false, false), (bench.Page.IsLinux, bench.Page.HasLists, bench.Page.HasLinuxLists));
        await bench.Page.StartCommand.ExecuteAsync(null);
        Assert.Equal(["adresse " + FakeLinuxCatalogs.RedHat.Page], bench.Source.Shell.Calls);
        Assert.Empty(bench.Linux.Reads);
    });

    [Fact]
    public void Late_answer_does_not_replace_the_current_system() => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop);
        var release = new TaskCompletionSource();
        bench.Linux.Before = _ => release.Task;
        bench.Page.SelectedSystem = System(bench, "Ubuntu");
        Assert.True(bench.Page.IsBusy);
        await ChooseAsync(bench, "Windows 11");
        release.SetResult();
        await Task.Delay(20);
        Assert.False(bench.Page.IsLinux);
        Assert.Empty(bench.Page.LinuxChoice.Versions);
        Assert.False(bench.Page.IsBusy);
    });

    [Fact]
    public void Chosen_file_is_downloaded_verified_and_listed() => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop);
        var address = bench.Serve("ubuntu.iso");
        bench.Linux.Resolve = f => f with { Address = address, Size = bench.Server.Files[address].Length, Checksum = Sha512(bench.Server.Files[address]) };
        await bench.Page.OnActivatedAsync();
        await ChooseAsync(bench, "Ubuntu");
        await bench.Page.StartCommand.ExecuteAsync(null);
        await bench.Queue.WhenIdleAsync();
        await UiLoop.UntilAsync(() => bench.Page.Images.Count == 1);

        var row = Assert.Single(bench.Page.Images);
        Assert.Equal(("Ubuntu 26.04 LTS", true, false, false), (row.Title, row.IsReady, row.CanCreateUsbKey, row.CanCreateIso));
        Assert.StartsWith("Bureau · amd64 · ubuntu-26.04.1-desktop-amd64.iso · ", row.Details, StringComparison.Ordinal);
        Assert.True(row.Item.Entry!.IsVerified);
        Assert.Contains("Image prête : Ubuntu 26.04 LTS.", bench.LogText, StringComparison.Ordinal);
        Assert.IsType<DownloadViewModel>(bench.Page);
    });

    [Fact]
    public void Withdrawn_file_is_told() => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop);
        bench.Linux.Resolve = _ => throw new DownloadException(DownloadErrorKind.NotFound, "Fichier retiré par l'éditeur.");
        await ChooseAsync(bench, "Ubuntu");
        await bench.Page.StartCommand.ExecuteAsync(null);
        Assert.Contains("Fichier retiré par l'éditeur.", Assert.Single(bench.Source.Dialogs.Messages).ToString(), StringComparison.Ordinal);
        Assert.Empty(bench.Page.Downloads);
        Assert.False(bench.Page.IsBusy);
    });

    [Fact]
    public void Image_can_open_as_the_source_when_it_is_ready() => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop);
        var main = bench.Source.Host.Main;
        bench.Page.Address = bench.Serve("a.iso");
        await bench.Page.AddAddressCommand.ExecuteAsync(null);
        await bench.Queue.WhenIdleAsync();
        Assert.IsNotType<SourceViewModel>(main.SelectedPage);

        bench.Page.OpenWhenDone = true;
        Assert.True(bench.Source.Host.Get<IAppSettingsStore>().Load().OpenDownloadedImage);
        bench.Page.Address = bench.Serve("b.iso", seed: 2);
        await bench.Page.AddAddressCommand.ExecuteAsync(null);
        await bench.Queue.WhenIdleAsync();
        await UiLoop.UntilAsync(() => main.SelectedPage is SourceViewModel);
    });

    private static Choice<DownloadSystem> System(DownloadBench bench, string label) => bench.Page.SystemChoices.Single(s => s.Label == label);

    private static async Task<LinuxDownloadChoiceViewModel> ChooseAsync(DownloadBench bench, string label)
    {
        bench.Page.SelectedSystem = System(bench, label);
        await UiLoop.UntilAsync(() => !bench.Page.IsBusy);
        return bench.Page.LinuxChoice;
    }

    private static async Task SelectVersionAsync(DownloadBench bench, string version)
    {
        var choice = bench.Page.LinuxChoice;
        choice.SelectedVersion = choice.Versions.Single(v => v.Value.Version == version);
        await UiLoop.UntilAsync(() => !choice.IsLoading);
    }

    private static string Texts(LinuxDownloadChoiceViewModel choice) =>
        string.Join(" | ", choice.SelectedVersion?.Label, choice.SelectedArchitecture?.Label, choice.SelectedEdition?.Label, choice.SelectedFile?.Label);

    private static string Sha512(byte[] data) => Convert.ToHexStringLower(global::System.Security.Cryptography.SHA512.HashData(data));
}
