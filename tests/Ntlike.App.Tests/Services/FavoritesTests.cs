using Ntlike.App.Services;
using Ntlike.App.Services.Remove;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Linux;
using Ntlike.App.ViewModels.Pages;
using Ntlike.App.ViewModels.Remove;
using Ntlike.App.ViewModels.Shared;

namespace Ntlike.App.Tests.Services;

/// <summary>Étoiles et filtres communs des longues listes.</summary>
public sealed class FavoritesTests
{
    [Fact]
    public void AStar_IsKeptInTheSettingsOfTheUser()
    {
        var folder = Directory.CreateTempSubdirectory("ntlike-favoris-");
        try
        {
            var store = new JsonAppSettingsStore(Path.Combine(folder.FullName, "settings.json"));
            Read()["tweaks"].Set("privacy.telemetry", true);
            Read()["services"].Set("DiagTrack", true);

            var list = Read()["tweaks"];
            var changes = 0;
            list.Changed += (_, _) => changes++;
            Assert.True(list.Contains("Privacy.Telemetry"));
            Assert.False(Read()["services"].Contains("privacy.telemetry"));

            list.Set("privacy.telemetry", true);
            Assert.Equal(0, changes);
            list.Set("privacy.telemetry", false);
            Assert.Equal(1, changes);
            Assert.Equal(["services"], store.Load().Favorites.Keys);

            Favorites Read() => new(store.Load(), store, new ActivityLog(ImmediateDispatcher.Instance));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void TheFavoriteFilter_ShowsTheStars_AndNotThePreset()
    {
        using var host = new TestHost();
        var tweaks = host.Get<TweaksViewModel>();
        var row = tweaks.AllRows[5];
        tweaks.Favorites.Set(row.Id, true);
        tweaks.Filter = TweakFilter.Favorites;
        Assert.Equal([row], tweaks.Rows);

        var components = host.Get<ComponentsViewModel>();
        var component = components.AllRows[3];
        components.Favorites.Set(component.FavoriteId, true);
        components.Filter = ComponentFilter.Favorites;
        Assert.Equal([component], components.Rows);

        var features = host.Get<FeaturesViewModel>().List;
        features.IsGrouped = true;
        features.Favorites.Set(features.AllRows[2].FavoriteId!, true);
        features.Filter = Ntlike.App.ViewModels.Integrate.ContentFilter.Favorites;
        Assert.Equal([null, features.AllRows[2].FavoriteId], features.Rows.Select(r => r.FavoriteId));
        Assert.False(host.Session.IsDirty);
    }

    /// <summary>L'étoile d'une application ou d'une capacité vaut pour toutes ses versions, dans toutes les images.</summary>
    [Theory]
    [InlineData(ComponentGroup.Capability, "App.StepsRecorder~~~~0.0.1.0", "Capability:App.StepsRecorder")]
    [InlineData(ComponentGroup.Capability, "Language.Basic~~~fr-FR~0.0.1.0", "Capability:Language.Basic~fr-FR")]
    [InlineData(ComponentGroup.Capability, "App.StepsRecorder", "Capability:App.StepsRecorder")]
    [InlineData(ComponentGroup.Appx, "Microsoft.BingNews", "Appx:Microsoft.BingNews")]
    public void AStar_DoesNotDependOnTheVersion(ComponentGroup group, string identity, string expected) =>
        Assert.Equal(expected, new ComponentRow(null!, group, "Nom", identity, null!).FavoriteId);

    [Fact]
    public void EveryLongList_HasTheSameThreeFilters()
    {
        using var host = new TestHost();
        var linux = host.Get<LinuxPackagesViewModel>();
        string[][] lists =
        [
            Labels(host.Get<TweaksViewModel>().Filters),
            Labels(host.Get<ServicesViewModel>().Filters),
            Labels(host.Get<TasksViewModel>().Filters),
            Labels(host.Get<ComponentsViewModel>().Filters),
            Labels(host.Get<FeaturesViewModel>().List.Filters),
            Labels(host.Get<LanguagesViewModel>().List.Filters),
            Labels(host.Get<AdditionsViewModel>().Capabilities.List.Filters),
            Labels(host.Get<DriversViewModel>().ThirdParty.List.Filters),
            Labels(host.Get<LinuxSettingsViewModel>().Filters),
            Labels(host.Get<LinuxServicesViewModel>().Filters),
            Labels(linux.Installed.Filters),
            Labels(linux.Groups.Filters),
        ];

        Assert.All(lists, l => Assert.Matches("^Modifi(é|ée)s\\|Favori(s|tes)\\|Différent(e?)s de l'image$", string.Join('|', l[^3..])));
        Assert.All(lists, l => Assert.Equal(l.Length, l.Distinct().Count()));
    }

    private static string[] Labels<T>(IReadOnlyList<Choice<T>> filters) => [.. filters.Select(f => f.Label)];
}
