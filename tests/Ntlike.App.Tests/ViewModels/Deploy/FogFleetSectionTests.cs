using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;

namespace Ntlike.App.Tests.ViewModels.Deploy;

/// <summary>Comparaison des postes de FOG aux pilotes par modèle.</summary>
public class FogFleetSectionTests
{
    [Fact]
    public void Fleet_ListsTheModelsWithoutDrivers_AndAddsThem() => UiThread.Run(async () =>
    {
        var inputs = new InMemoryPlanInputs()
            .AddText(@"D:\parc.json", DriverSamples.Json(DriverSamples.Latitude))
            .AddText(@"D:\Pilotes\iaStorVD.inf", DriverSamples.Inf(DriverSamples.StorageId, "SCSIAdapter"));
        using var host = new FogHost(configure: s => s.AddSingleton<IPlanInputs>(inputs));
        host.Site.AddHost("PC-1", "0a:1b:2c:00:00:01", "OptiPlex 7020");
        host.Site.AddHost("PC-2", "0a:1b:2c:00:00:02", "OptiPlex 7020");
        host.Site.AddHost("PC-3", "0a:1b:2c:00:00:03", "Latitude 5450");
        host.Site.AddHost("PC-4", "0a:1b:2c:00:00:04");
        Assert.False(host.Page.Drivers.CompareFleetCommand.CanExecute(null));
        var page = (await host.ConnectAsync()).Drivers;
        var preset = host.Host.Session.Preset;
        preset.Drivers.ForceUnsigned = true;
        preset.Drivers.Hardware.Add(@"D:\parc.json");
        page.AddModel("Latitude 5450", @"D:\Pilotes");

        await page.CompareFleetCommand.ExecuteAsync(null);

        Assert.Null(page.Operation.Error);
        Assert.Equal(
            [("OptiPlex 7020", 2, "Aucun dossier de pilotes", IssueSeverity.Warning, true), ("Latitude 5450", 1, "À vérifier avec une image", IssueSeverity.Info, false)],
            page.Fleet.Select(f => (f.Name, f.Count, f.State, f.Severity!.Value, f.CanAdd)));
        Assert.Equal("PC-1, PC-2", page.Fleet[0].Hosts);
        Assert.Equal("1 poste sans inventaire", page.FleetNote);

        page.AddFleetModelCommand.Execute(page.Fleet[0]);
        Assert.Equal(["Latitude 5450", "OptiPlex 7020"], preset.Deployment.Fog.ModelDrivers.Models.Select(m => m.Model));
    });
}
