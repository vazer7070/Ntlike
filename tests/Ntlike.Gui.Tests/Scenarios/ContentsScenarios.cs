using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Gui.Tests.Infrastructure;

namespace Ntlike.Gui.Tests.Scenarios;

/// <summary>Image capturée : elle garde un fichier de réponses, qui la met en mode S ; Sysmon, dossiers du menu Démarrer et support.</summary>
internal sealed class ContentsScenarios : IGuiScenarioSource
{
    public IReadOnlyList<Type> Pages => [typeof(UnattendViewModel), typeof(SettingsViewModel), typeof(FeaturesViewModel), typeof(TasksViewModel)];

    public IEnumerable<GuiScenario> Scenarios { get; } =
    [
        new("image-capturee", static (host, dism) =>
        {
            host.Session.LoadPreset(CreatePreset(), @"C:\Presets\capture.ntlike.json");
            SampleImage.Mount(host, dism);
        })
        {
            Services = static services => services.AddSingleton<IPlanInputs>(new InMemoryPlanInputs()
                .AddText(
                    SampleImage.MountDirectory + @"\Windows\Panther\unattend.xml",
                    "<unattend><settings><component name=\"Microsoft-Windows-CodeIntegrity\"><SkuPolicyRequired>1</SkuPolicyRequired></component></settings></unattend>")
                .AddText(SampleImage.MountDirectory + @"\Windows\System32\Sysprep\unattend.xml", "<unattend/>")),
        },
    ];

    private static Preset CreatePreset() => new()
    {
        Name = "Poste capturé",
        Unattend = { RemoveExisting = true },
        Features = { EnableFeatures = { "Sysmon" }, StartSysmon = true, SysmonConfiguration = @"{preset}\sysmon\sysmonconfig.xml" },
        Components =
        {
            EnableTasks = { @"\Microsoft\Windows\Defrag\ScheduledDefrag" },
            DisableTasks = { @"\Microsoft\Windows\Application Experience\StartupAppTask" },
        },
        Settings =
        {
            StartFolders = { StartFolder.Settings, StartFolder.FileExplorer, StartFolder.Downloads },
            Oem = new OemInformation { Manufacturer = "Contoso", Model = "Poste 2026", SupportProvider = "Assistance Contoso", SupportAppUrl = "contoso-aide:" },
        },
    };
}
