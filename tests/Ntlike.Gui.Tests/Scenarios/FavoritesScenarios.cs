using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Presets;
using Ntlike.Gui.Tests.Infrastructure;

namespace Ntlike.Gui.Tests.Scenarios;

/// <summary>Étoiles dans les longues listes.</summary>
internal sealed class FavoritesScenarios : IGuiScenarioSource
{
    public IReadOnlyList<Type> Pages =>
    [
        typeof(TweaksViewModel), typeof(ServicesViewModel), typeof(TasksViewModel), typeof(ComponentsViewModel),
        typeof(FeaturesViewModel), typeof(LanguagesViewModel), typeof(AdditionsViewModel), typeof(DriversViewModel),
    ];

    public IEnumerable<GuiScenario> Scenarios { get; } =
    [
        new("favoris", static (host, dism) =>
        {
            host.Session.LoadPreset(PresetTemplates.Create("windows11-pro-allege"), @"C:\Presets\windows11-pro-allege.ntlike.json");
            SampleImage.Mount(host, dism);
            Star(host, "tweaks", "privacy.disable-telemetry", "privacy.disable-advertising-id");
            Star(host, "services", "DiagTrack", "BITS");
            Star(host, "components", "Appx:Microsoft.BingNews", "Appx:Microsoft.Paint");
            Star(host, "tasks", @"\Microsoft\Windows\Application Experience\Microsoft Compatibility Appraiser");
            Star(host, "features", "NetFx3", "SMB1Protocol");
            Star(host, "languages", "fr-FR");
            Star(host, "capabilities", "OpenSSH.Server~~~~0.0.1.0");
            Star(host, "drivers", "hpdskflt.inf");
        }),
    ];

    internal static void Star(TestHost host, string list, params string[] ids)
    {
        foreach (var id in ids)
        {
            host.Session.Favorites[list].Set(id, isFavorite: true);
        }
    }
}
