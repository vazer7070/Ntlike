using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Installed;
using Ntlike.Core.Presets;
using Ntlike.Gui.Tests.Infrastructure;

namespace Ntlike.Gui.Tests.Scenarios;

/// <summary>Page « Windows installé » : ordinateur ouvert, comparé, corrigé.</summary>
internal sealed class InstalledScenarios : IGuiScenarioSource
{
    public IReadOnlyList<Type> Pages => [typeof(InstalledViewModel), typeof(SourceViewModel)];

    public IEnumerable<GuiScenario> Scenarios { get; } =
    [
        new("installe-ferme", static (host, dism) => Open(host)),
        new("installe-differences", static (host, _) =>
        {
            host.Installed.Comparison = Comparison();
            var page = Open(host);
            page.OpenCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            page.Preset.CompareCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        }),
        new("installe-simulation", static (host, _) =>
        {
            var page = Open(host);
            page.OpenCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            page.Preset.SimulateCommand.Execute(null);
        }),
    ];

    private static InstalledViewModel Open(TestHost host)
    {
        host.Session.LoadPreset(CreatePreset(), @"D:\Presets\poste-comptabilite.ntlike.json");
        var page = host.Get<InstalledViewModel>();
        _ = page.OnActivatedAsync();
        return page;
    }

    internal static Preset CreatePreset()
    {
        var preset = new Preset { Name = "Poste comptabilité" };
        preset.Components.RemoveAppx.AddRange(["Clipchamp.Clipchamp", "Microsoft.BingNews"]);
        preset.Services.Remove.Add("DiagTrack");
        preset.Unattend.Enabled = true;
        return preset;
    }

    internal static InstalledComparison Comparison() => new()
    {
        Kind = "ntlike-installed",
        Preset = "Poste comptabilité",
        Computer = new ComparedComputer { Name = "PC-COMPTA-12", Edition = "Professional", Release = "25H2", Version = "26200.6584" },
        Differences =
        [
            new() { Section = "components", Kind = DifferenceKind.Present, Name = "Clipchamp.Clipchamp" },
            new() { Section = "components", Kind = DifferenceKind.Present, Name = "Microsoft.MicrosoftSolitaireCollection_4.19.3190.0_neutral_~_8wekyb3d8bbwe" },
            new() { Section = "features", Kind = DifferenceKind.Different, Name = "TelnetClient", Expected = "activée", Actual = "désactivée" },
            new() { Section = "services", Kind = DifferenceKind.Different, Name = "Spooler", Expected = "désactivé", Actual = "automatique" },
            new() { Section = "settings", Kind = DifferenceKind.Missing, Name = @"HKLM\SOFTWARE\Policies\Microsoft\Windows\DataCollection\AllowTelemetry" },
        ],
        Notes = ["Présence non vérifiable : Suite bureautique 2027"],
    };
}
