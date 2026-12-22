using Ntlike.App.Services.Remove;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Presets;
using Ntlike.Gui.Tests.Infrastructure;

namespace Ntlike.Gui.Tests.Scenarios;

/// <summary>Pages « Composants », « Tâches planifiées » et « Fichiers » avec des choix de toutes sortes.</summary>
internal sealed class RemoveScenarios : IGuiScenarioSource
{
    public IReadOnlyList<Type> Pages => [typeof(ComponentsViewModel), typeof(FilesViewModel), typeof(TasksViewModel)];

    public IEnumerable<GuiScenario> Scenarios { get; } =
    [
        new("retraits", static (host, dism) =>
        {
            host.Get<RemovalCatalogs>().Bundles = SampleBundles.Create();
            host.Session.LoadPreset(CreatePreset(), @"C:\Presets\retraits.ntlike.json");
            SampleImage.Mount(host, dism);
            var files = host.Get<FilesViewModel>();
            _ = files.OnActivatedAsync();
            foreach (var path in new[] { "ProgramData", "Program Files (x86)", @"Program Files (x86)\Microsoft", "Windows", @"Windows\Web", @"Windows\Web\Wallpaper" })
            {
                files.Explorer.Rows.First(r => r.Path == path).IsExpanded = true;
            }
        }),
        new("retraits-sans-image", static (host, dism) =>
        {
            host.Get<RemovalCatalogs>().Bundles = SampleBundles.Create();
            host.Session.LoadPreset(CreatePreset(), @"C:\Presets\retraits.ntlike.json");
            var page = host.Get<ComponentsViewModel>();
            _ = page.OnActivatedAsync();
            page.Filter = ComponentFilter.Removed;
            foreach (var row in page.Rows.Where(r => r.Identity == "edge" || r.Name == "Actualités"))
            {
                row.IsExpanded = true;
            }
        }),
    ];

    private static Preset CreatePreset() => new()
    {
        Name = "Retraits",
        Components =
        {
            RemoveBundles = { "edge", "consumer", "ensemble-inconnu" },
            RemoveAppx = { "Microsoft.PowerAutomateDesktop", "!Microsoft.BingWeather", "Contoso.*", "*Skype*" },
            RemoveSystemApps = { "Microsoft.Windows.ParentalControls_cw5n1h2txyewy", "ShellExperienceHost_cw5n1h2txyewy" },
            RemoveCapabilities = { "App.StepsRecorder~*", "Language.Speech~*~fr-FR~*" },
            DisableFeatures = { "WindowsMediaPlayer" },
            RemovePackages = { "Microsoft-Windows-TabletPCMath-Package~*" },
            UnhidePackages = true,
            RemovePaths = { @"Windows\Help", @"Windows\WinSxS", @"Windows\Web\Wallpaper\*", @"C:\Temp\absolu.txt", @"!Windows\Web\Wallpaper\Windows" },
            RemoveTasks = { @"\Microsoft\Windows\Application Experience\*", @"!\Microsoft\Windows\Application Experience\StartupAppTask" },
            DisableTasks = { @"\Microsoft\Windows\Defrag\ScheduledDefrag" },
        },
        Settings =
        {
            Files =
            {
                new FileCopy { Source = @"{preset}\fichiers\outils", Destination = @"ProgramData\Contoso\" },
                new FileCopy { Source = @"{preset}\fichiers\explorer.exe", Destination = @"Windows\explorer.exe" },
                new FileCopy { Source = @"\\serveur\partage\guide.pdf", Destination = @"Users\Public\Desktop\", Targets = ImageTargets.Install | ImageTargets.WinRE },
                new FileCopy { Destination = @"Windows\Web\Wallpaper\", Enabled = false },
            },
            OemFolder = @"{preset}\$OEM$",
        },
        Additions =
        {
            Tasks =
            {
                new ScheduledTaskAddition { Name = @"\Contoso\Inventaire", Program = @"C:\Contoso\inventaire.exe", Arguments = "/silencieux", Trigger = TaskTriggerKind.Daily, Time = "07:30" },
                new ScheduledTaskAddition { Name = @"\Contoso\Sauvegarde", XmlFile = @"{preset}\taches\sauvegarde.xml" },
                new ScheduledTaskAddition { Name = @"\Contoso\Incomplète", Enabled = false },
            },
        },
    };
}
