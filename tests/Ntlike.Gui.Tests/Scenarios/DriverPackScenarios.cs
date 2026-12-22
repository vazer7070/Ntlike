using Ntlike.App.Services.Downloads;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Downloads;
using Ntlike.Core.Downloads.Drivers;
using Ntlike.Core.Presets;
using Ntlike.Gui.Tests.Infrastructure;

namespace Ntlike.Gui.Tests.Scenarios;

/// <summary>États de l'onglet « Par modèle » que les scénarios communs ne montrent pas, et pack d'un modèle de FOG ; aucun octet n'est transféré.</summary>
internal sealed class DriverPackScenarios : IGuiScenarioSource
{
    public IReadOnlyList<Type> Pages => [typeof(DriversViewModel), typeof(FogViewModel)];

    public IEnumerable<GuiScenario> Scenarios { get; } =
    [
        // Packs dans le preset, téléchargements dans chaque état, modèle de FOG avec son pack.
        new("packs", static (host, dism) =>
        {
            SampleImage.Mount(host, dism);
            var preset = host.Session.Preset;
            preset.Drivers.Packs.Add(new DriverPackReference { Manufacturer = "Dell", Model = "Latitude 5450", Identifiers = ["0CB1", "0CB2"], Targets = ImageTargets.All });
            preset.Drivers.Packs.Add(new DriverPackReference { Manufacturer = "HP", Model = "HP EliteBook 840 14 inch G11 Notebook PC", OsVersion = "11 23H2" });
            preset.Drivers.Packs.Add(new DriverPackReference { Enabled = false });
            preset.Deployment.Fog.ModelDrivers.Enabled = true;
            preset.Deployment.Fog.ModelDrivers.Models.Add(new FogModelDrivers
            {
                Model = "HP EliteBook 840 14 inch G11 Notebook PC",
                Pack = new DriverPackReference { Manufacturer = "HP", Model = "HP EliteBook 840 14 inch G11 Notebook PC", OsVersion = "11 24H2" },
            });
            preset.Deployment.Fog.ModelDrivers.Models.Add(new FogModelDrivers { Model = "Latitude 5450", Path = @"D:\Pilotes\Latitude 5450" });
            host.Session.LoadPreset(preset, null);
            var packs = host.DriverPacks.Packs;
            Add(host, packs[0]).Report(new DownloadProgress(DownloadStage.Download, 1_213_851_290, 2_912_000_000, 54_525_952, TimeSpan.FromSeconds(31)));
            var failed = Add(host, packs[4]);
            failed.State = DownloadItemState.Failed;
            failed.Message = "La signature du programme n'est pas celle de HP : il n'est pas lancé.";
        }),

        // Un catalogue injoignable, pack hors catalogue refusé.
        new("packs-panne", static (host, dism) =>
        {
            SampleImage.Mount(host, dism);
            host.DriverPacks.Failure = "hpia.hpcloud.hp.com ne répond pas : vérifiez la connexion ou le proxy.";
            var free = host.Get<DriversViewModel>().Packs.Search.Free;
            free.IsOpen = true;
            (free.Manufacturer, free.Model, free.Address) = ("Fujitsu", "Lifebook U7413", "http://pilotes.exemple.fr/lifebook-u7413-windows-11.zip");
            free.AddCommand.Execute(null);
        }),
    ];

    private static DownloadItem Add(TestHost host, DriverPack pack)
    {
        var item = new DownloadItem(new DriverPackDownload(host.Get<DriverPackStore>(), "Pilotes", pack, static () => { }));
        host.Get<DownloadQueue>().Items.Add(item);
        return item;
    }
}
