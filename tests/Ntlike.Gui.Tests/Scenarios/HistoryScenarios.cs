using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Presets;
using Ntlike.Gui.Tests.Infrastructure;

namespace Ntlike.Gui.Tests.Scenarios;

/// <summary>Barre de titre : une modification à annuler, une recherche ouverte.</summary>
internal sealed class HistoryScenarios : IGuiScenarioSource
{
    public IReadOnlyList<Type> Pages => [typeof(HomeViewModel)];

    public IEnumerable<GuiScenario> Scenarios { get; } =
    [
        new("recherche", static (host, dism) =>
        {
            Open(host, dism);
            Find(host, "bing");
        }),
        new("recherche-rien", static (host, dism) =>
        {
            Open(host, dism);
            Find(host, "zzzz");
        }),
    ];

    private static void Open(TestHost host, FakeDismService dism)
    {
        host.Session.LoadPreset(PresetTemplates.Create("windows11-pro-allege"), @"C:\Presets\windows11-pro-allege.ntlike.json");
        SampleImage.Mount(host, dism);
        host.Session.Preset.Components.RemoveAppx.Add("Microsoft.BingNews");
        host.Session.MarkDirty();
        host.Main.Undo.Commit();
    }

    private static void Find(TestHost host, string text)
    {
        host.Main.Search.Text = text;
        while (!host.Main.Search.Searching.IsCompleted)
        {
            WpfHost.Pump(TimeSpan.FromMilliseconds(50));
        }
    }
}
