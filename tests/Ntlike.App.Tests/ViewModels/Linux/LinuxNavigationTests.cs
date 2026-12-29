using Ntlike.App.Services.Linux;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.ViewModels;
using Ntlike.App.ViewModels.Linux;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Presets;

namespace Ntlike.App.Tests.ViewModels.Linux;

/// <summary>Le système du preset décide des pages montrées.</summary>
public sealed class LinuxNavigationTests : IDisposable
{
    private readonly TestHost _host = new();

    public void Dispose() => _host.Dispose();

    [Fact]
    public void Windows_shows_every_page_it_had()
    {
        Assert.Equal(_host.Main.Pages.Where(p => p.Systems != PageSystems.Linux), _host.Main.VisiblePages);
        Assert.DoesNotContain(_host.Main.VisiblePages, p => p is LinuxPackagesViewModel);
    }

    [Fact]
    public void Linux_shows_its_pages_and_the_common_ones_in_order()
    {
        _host.Session.LoadPreset(new Preset { System = PresetSystem.Linux }, null);

        Assert.Equal(
            [
                "Accueil", "Source", "Télécharger", "Espace de travail", "Paquets", "Fichiers", "Dépôts", "Noyau et pilotes", "Logiciels", "Système",
                "Réglages", "Services", "Bureau", "Réseau et sécurité", "Installation", "Domaine", "Scripts", "Commandes", "FOG", "PXE", "Secure Boot",
                "Support", "Sortie", "Appliquer", "Essai",
            ],
            _host.Main.VisiblePages.Select(p => p.Title));
        Assert.IsType<HomeViewModel>(_host.Main.SelectedPage);

        _host.Session.LoadPreset(new Preset(), null);
        Assert.Equal(_host.Main.Pages.Where(p => p.Systems != PageSystems.Linux), _host.Main.VisiblePages);
    }

    [Fact]
    public void A_common_page_stays_selected_and_a_hidden_one_gives_way()
    {
        var main = _host.Main;
        main.SelectedPage = main.Pages.OfType<SourceViewModel>().Single();
        _host.Session.LoadPreset(new Preset { System = PresetSystem.Linux }, null);
        Assert.IsType<SourceViewModel>(main.SelectedPage);

        main.SelectedPage = main.Pages.OfType<LinuxPackagesViewModel>().Single();
        var removed = new List<PageViewModel?>();
        main.VisiblePages.CollectionChanged += (_, e) => removed.AddRange(e.OldItems?.Cast<PageViewModel>().Where(p => p == main.SelectedPage) ?? []);
        _host.Session.LoadPreset(new Preset(), null);

        Assert.IsType<HomeViewModel>(main.SelectedPage);
        Assert.Empty(removed);
    }

    [Fact]
    public void Package_names_keep_their_case()
    {
        _host.Session.LoadPreset(new Preset { System = PresetSystem.Linux }, null);
        var page = _host.Get<LinuxPackagesViewModel>();

        Assert.Equal(2, page.Lists.Removed.Editor.AddRange(["libX11", "libx11"]));
        Assert.Equal(["libX11", "libx11"], _host.Session.Preset.Linux.Packages.Remove);
        Assert.True(_host.Session.IsDirty);
    }

    /// <summary>NTLIKE_LINUX_ISO désigne une image réelle.</summary>
    [Fact]
    public void Opening_a_linux_image_changes_the_preset_and_the_pages() => UiThread.Run(async () =>
    {
        if (Environment.GetEnvironmentVariable("NTLIKE_LINUX_ISO") is not { Length: > 0 } iso)
        {
            return;
        }

        var opened = await _host.Get<LinuxSource>().TryOpenAsync(iso);

        Assert.True(opened);
        Assert.Equal(PresetSystem.Linux, _host.Session.Preset.System);
        Assert.Contains(_host.Main.VisiblePages, p => p is LinuxPackagesViewModel);
        Assert.Equal(_host.Session.LinuxImage!.HasRoot, _host.Session.LinuxImage.Layers.Count > 0);
        Assert.False(await _host.Get<LinuxSource>().TryOpenAsync(typeof(LinuxNavigationTests).Assembly.Location));
    });
}
