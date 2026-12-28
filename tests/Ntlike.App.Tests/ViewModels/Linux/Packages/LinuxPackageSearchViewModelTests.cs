using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Services.Linux;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.ViewModels.Linux;
using Ntlike.App.ViewModels.Linux.Packages;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Linux.Software;
using Ntlike.Core.Presets;
using Ntlike.Tests.Shared;

namespace Ntlike.App.Tests.ViewModels.Linux.Packages;

/// <summary>Recherche dans les dépôts, depuis « Paquets » et « Logiciels » : lus une fois, puis noms inconnus signalés.</summary>
public sealed class LinuxPackageSearchViewModelTests : IDisposable
{
    private readonly TestHost _host = new(s => s.AddSingleton<ILinuxRootReader>(new FakeLinuxRootReader(_ => LinuxRootSamples.UbuntuDesktop(20))));

    private FakeLinuxRepositories Repositories => _host.Repositories;

    private List<string> Install => _host.Session.Preset.Linux.Packages.Install;

    private List<LinuxSoftwareItem> Software => _host.Session.Preset.Linux.Software.Items;

    public void Dispose() => _host.Dispose();

    [Fact]
    public void The_first_search_reads_the_repositories_and_the_next_ones_do_not() => UiThread.Run(async () =>
    {
        var additions = await OpenPackagesAsync();
        additions.Names.Editor.NewItem = "office";

        await additions.Names.SearchCommand.ExecuteAsync(null);
        await Settle(additions.Search);

        Assert.True(additions.Search.IsOpen);
        Assert.Equal(["libreoffice-writer", "libreoffice-writer2latex"], additions.Search.Rows.Select(r => r.Name));
        Assert.StartsWith("7 paquets, lus le ", additions.Search.Status);
        additions.Search.CloseCommand.Execute(null);
        Assert.False(additions.Search.IsOpen);

        await additions.Names.SearchCommand.ExecuteAsync(null);
        await Settle(additions.Search);
        Assert.Equal(1, Repositories.Sessions);

        Repositories.Packages.Add("office-tools\t1\tmain\t0\ttools");
        await additions.Search.RefreshCommand.ExecuteAsync(null);
        await Settle(additions.Search);
        Assert.Equal(2, Repositories.Sessions);
        Assert.Contains(additions.Search.Rows, r => r is { Name: "office-tools", SizeText: null });
    });

    [Fact]
    public void Checked_packages_are_kept_from_one_search_to_the_next_then_added() => UiThread.Run(async () =>
    {
        var additions = await OpenPackagesAsync("vim");
        var search = additions.Search;
        await additions.Names.SearchCommand.ExecuteAsync(null);
        await Settle(search);
        Assert.Equal(7, search.Rows.Count);
        Assert.True(Row(search, "vim").IsAdded);
        Assert.False(search.AddCommand.CanExecute(null));

        Row(search, "htop").IsChecked = true;
        search.SearchText = "player";
        await Settle(search);
        Assert.Equal(["vlc"], search.Rows.Select(r => r.Name));
        Row(search, "vlc").IsChecked = true;
        Assert.Equal("Ajouter (2)", search.AddText);
        _host.Session.IsDirty = false;
        search.AddCommand.Execute(null);

        Assert.False(search.IsOpen);
        Assert.Equal(["vim", "htop", "vlc"], Install);
        Assert.Equal(["vim", "htop", "vlc"], additions.Names.Rows.Select(r => r.Name));
        Assert.True(_host.Session.IsDirty);

        // Les cases ne restent pas pour la recherche suivante.
        await additions.Names.SearchCommand.ExecuteAsync(null);
        await Settle(search);
        Assert.DoesNotContain(search.Rows, r => r.IsChecked);
        search.AddRowCommand.Execute(Row(search, "nginx"));
        Assert.Equal("nginx", Install[^1]);
    });

    [Fact]
    public void An_unknown_name_is_told_on_its_line_once_the_repositories_are_read() => UiThread.Run(async () =>
    {
        var additions = await OpenPackagesAsync("libreofice-writer", "htop", "nginx=1.28.*");
        Assert.All(additions.Names.Rows, r => Assert.Null(r.Issue));

        await additions.Names.SearchCommand.ExecuteAsync(null);
        await Settle(additions.Search);
        additions.Search.CloseCommand.Execute(null);
        await additions.Names.Checking;

        var unknown = additions.Names.Rows[0];
        Assert.Equal(("Introuvable dans les dépôts", "Utiliser libreoffice-writer"), (unknown.Issue?.Message, unknown.SuggestionText));
        Assert.Contains("Noms proches", unknown.Issue!.Detail);
        Assert.All(additions.Names.Rows.Skip(1), r => Assert.Null(r.Issue));

        additions.Names.UseSuggestionCommand.Execute(unknown);
        await additions.Names.Checking;
        Assert.Equal(["libreoffice-writer", "htop", "nginx=1.28.*"], Install);
        Assert.All(additions.Names.Rows, r => Assert.Null(r.Issue));

        // Saisie libre : signalée, jamais refusée.
        additions.Names.Editor.AddRange(["paquet-interne"]);
        await additions.Names.Checking;
        Assert.Equal("Introuvable dans les dépôts", additions.Names.Rows[^1].Issue?.Message);
        Assert.Null(additions.Names.Rows[^1].SuggestionText);
        additions.Names.Editor.RemoveValue("paquet-interne");
        Assert.Equal(3, additions.Names.Rows.Count);
    });

    [Fact]
    public void A_failure_is_shown_and_a_reading_can_be_cancelled() => UiThread.Run(async () =>
    {
        var additions = await OpenPackagesAsync();
        Repositories.Failure = "E: Failed to fetch http://archive.ubuntu.com/ubuntu";
        await additions.Names.SearchCommand.ExecuteAsync(null);
        await Settle(additions.Search);
        Assert.Contains("Failed to fetch", additions.Search.Source.Error);
        Assert.Equal("Dépôts non lus", additions.Search.EmptyText);
        Assert.Empty(additions.Search.Rows);
        Assert.False(additions.Search.Source.IsReading);

        Repositories.Failure = null;
        var gate = new TaskCompletionSource();
        Repositories.Gate = gate.Task;
        var reading = additions.Search.RefreshCommand.ExecuteAsync(null);
        Assert.True(additions.Search.Source.IsReading);
        Assert.Null(additions.Search.Source.Error);
        Assert.False(additions.Search.RefreshCommand.CanExecute(null));
        additions.Search.CancelReadingCommand.Execute(null);
        await reading;
        Assert.False(additions.Search.Source.IsReading);
        Assert.Null(additions.Search.Source.Error);
        Assert.Null(additions.Search.Status);
        gate.SetResult();
    });

    [Fact]
    public void Without_an_image_nothing_is_read() => UiThread.Run(async () =>
    {
        _host.Session.LoadPreset(new Preset { System = PresetSystem.Linux }, null);
        var page = _host.Main.Pages.OfType<LinuxPackagesViewModel>().Single();
        await page.OnActivatedAsync();
        await page.Additions.Names.SearchCommand.ExecuteAsync(null);
        await Settle(page.Additions.Search);

        Assert.Equal("Aucune image", page.Additions.Search.EmptyText);
        Assert.False(page.Additions.Search.RefreshCommand.CanExecute(null));
        Assert.Equal(0, Repositories.Sessions);
    });

    [Fact]
    public void Software_of_the_repositories_is_searched_typed_and_checked() => UiThread.Run(async () =>
    {
        OpenImage(new Preset { System = PresetSystem.Linux });
        var page = _host.Main.Pages.OfType<LinuxSoftwareViewModel>().Single();
        page.EditDelay = TimeSpan.Zero;
        await page.OnActivatedAsync();

        page.Origin = LinuxSoftwareOrigin.Package;
        Assert.True(page.IsRepositoryOrigin);
        page.NewText = "htop ; viim";
        page.AddTextCommand.Execute(null);
        Assert.Equal([("htop", LinuxSoftwareKind.Package, "htop"), ("viim", LinuxSoftwareKind.Package, "viim")], Software.Select(i => (i.Name, i.Kind, i.Source)));
        await page.Checking;
        var item = (LinuxSoftwareItemViewModel)page.List.Items[1];
        Assert.False(item.LocalSource);
        Assert.False(item.Sha256.IsVisible);
        Assert.Null(item.Source.Issue);
        item.Moment = LinuxMoment.FirstBoot;

        // Depuis l'élément : son paquet est remplacé, les autres s'ajoutent.
        await item.SearchCommand.ExecuteAsync(null);
        await Settle(page.Search);
        await page.Checking;
        Assert.Equal("viim", page.Search.SearchText);
        Assert.Equal("Introuvable dans les dépôts : viim", item.Source.Issue?.Message);
        Assert.Equal("vim", item.Source.Suggestion);
        page.Search.SearchText = string.Empty;
        await Settle(page.Search);
        Assert.True(Row(page.Search, "htop").IsAdded);
        Row(page.Search, "vim").IsChecked = true;
        Row(page.Search, "vlc").IsChecked = true;
        page.Search.AddCommand.Execute(null);
        await page.Checking;

        Assert.Equal([("htop", "htop", LinuxMoment.Image), ("vim", "vim", LinuxMoment.FirstBoot), ("vlc", "vlc", LinuxMoment.FirstBoot)], Software.Select(i => (i.Name, i.Source, i.Moment)));
        Assert.Null(item.Source.Issue);
        Assert.Null(item.Source.Suggestion);
    });

    private async Task<LinuxPackageAdditionsViewModel> OpenPackagesAsync(params string[] names)
    {
        var preset = new Preset { System = PresetSystem.Linux };
        preset.Linux.Packages.Install.AddRange(names);
        OpenImage(preset);
        var page = _host.Main.Pages.OfType<LinuxPackagesViewModel>().Single();
        page.Additions.Names.EditDelay = TimeSpan.Zero;
        await page.OnActivatedAsync();
        await page.Completion;
        return page.Additions;
    }

    private void OpenImage(Preset preset)
    {
        _host.Session.LoadPreset(preset, null);
        _host.Session.LinuxImage = LinuxSamples.UbuntuDesktop();
        _host.Session.SourcePath = "/images/ubuntu.iso";
    }

    private static LinuxAvailablePackageRow Row(LinuxPackageSearchViewModel search, string name) => search.Rows.Single(r => r.Name == name);

    /// <summary>Attend la lecture, puis la recherche qu'elle a lancée.</summary>
    private static async Task Settle(LinuxPackageSearchViewModel search)
    {
        for (var i = 0; i < 3; i++)
        {
            await search.Completion.WaitAsync(TimeSpan.FromSeconds(30));
        }
    }
}
