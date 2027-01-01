using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Inventory;
using Ntlike.Core.Presets;
using Ntlike.Gui.Tests.Infrastructure;

namespace Ntlike.Gui.Tests.Scenarios;

/// <summary>Pages « Composants » et « Services » : fonctions protégées, niveau, liens et suites d'un retrait.</summary>
internal sealed class ProtectionScenarios : IGuiScenarioSource
{
    public IReadOnlyList<Type> Pages => [typeof(ComponentsViewModel), typeof(ServicesViewModel)];

    public IEnumerable<GuiScenario> Scenarios { get; } =
    [
        new("protections", static (host, dism) =>
        {
            Load(host, dism, RemovalLevel.Unlimited);
            var page = host.Get<ComponentsViewModel>();
            page.SelectedTab = page.Tabs.Single(t => t.IsProtections);
            page.Protections.Rows.Single(r => r.Id == "domain").IsExpanded = true;
            _ = SelectAsync(host, "BITS");
        })
        {
            Services = AddInventory,
        },
        new("dependances", static (host, dism) =>
        {
            Load(host, dism, RemovalLevel.Unlimited);
            _ = SelectAsync(host, "RpcSs");
        })
        {
            Services = AddInventory,
        },
        new("dependance-a-retirer", static (host, dism) =>
        {
            host.Session.LoadPreset(new Preset { Name = "Poste allégé", Services = { Remove = { "RpcSs" } } }, @"C:\Presets\poste-allege.ntlike.json");
            SampleImage.Mount(host, dism);
            _ = SelectAsync(host, "RpcSs");
        })
        {
            Services = AddInventory,
        },
        new("niveau-natif", static (host, dism) =>
        {
            Load(host, dism, RemovalLevel.Native);
            host.Get<ComponentsViewModel>().Filter = ComponentFilter.All;
        })
        {
            Services = AddInventory,
        },
    ];

    private static void Load(TestHost host, FakeDismService dism, RemovalLevel level)
    {
        var preset = new Preset
        {
            Name = "Poste en domaine",
            Components =
            {
                Level = level,
                Protect = { "domain", "printing", "windows-update" },
                RemoveAppx = { "Microsoft.VCLibs.140.00", "Clipchamp.Clipchamp", "Microsoft.Bing*" },
                RemoveSystemApps = { "Microsoft.AAD.BrokerPlugin_*", "Microsoft.LockApp_*", "Microsoft.XboxGameCallableUI_*" },
                RemovePackages = { "Microsoft-Windows-Printing-*", "Windows-Defender-Client-Package~*" },
                RemoveCapabilities = { "App.StepsRecorder~*" },
                TrimComponentStore = true,
            },
            Services = { Remove = { "Spooler", "RpcSs", "MapsBroker" } },
        };
        host.Session.LoadPreset(preset, @"C:\Presets\poste-en-domaine.ntlike.json");
        SampleImage.Mount(host, dism);
    }

    /// <summary>Choisit une ligne une fois l'image lue.</summary>
    private static async Task SelectAsync(TestHost host, string service)
    {
        var components = host.Get<ComponentsViewModel>();
        await components.OnActivatedAsync();
        components.Selection = [components.Rows.First(r => r.Identities.Any(i => i.StartsWith("Microsoft.VCLibs", StringComparison.Ordinal)))];
        var services = host.Get<ServicesViewModel>();
        await services.OnActivatedAsync();
        services.SelectedRow = services.AllRows.Single(r => r.Name == service);
        services.Selection = [services.SelectedRow];
    }

    private static void AddInventory(IServiceCollection services)
    {
        var inventory = SampleInventory.Create();
        inventory.Services.AddRange(
        [
            new ImageServiceInfo("RpcSs") { DisplayName = "Appel de procédure distante (RPC)", StartMode = ServiceStartMode.Automatic, Dependencies = ["DcomLaunch"] },
            new ImageServiceInfo("DcomLaunch") { DisplayName = "Lanceur de processus serveur DCOM", StartMode = ServiceStartMode.Automatic },
            new ImageServiceInfo("Spooler") { DisplayName = "Spouleur d'impression", StartMode = ServiceStartMode.Automatic, Dependencies = ["RpcSs"] },
        ]);
        for (var i = 0; i < inventory.Services.Count; i++)
        {
            if (inventory.Services[i].Name is "BITS" or "TermService" or "WSearch" or "wuauserv" or "SysMain" or "DiagTrack" or "Fax")
            {
                inventory.Services[i] = inventory.Services[i] with { Dependencies = ["RpcSs"] };
            }
        }

        const string apps = @"Program Files\WindowsApps\";
        inventory.Dependencies = new ImageDependencyFacts
        {
            Apps =
            [
                new ImageAppManifest("Microsoft.VCLibs.140.00", apps + "Microsoft.VCLibs.140.00_14.0.33519.0_x64__8wekyb3d8bbwe") { IsFramework = true, Version = new Version(14, 0, 33519, 0) },
                .. new[] { "Microsoft.WindowsStore", "Microsoft.Paint", "Microsoft.WindowsTerminal", "Microsoft.YourPhone", "Contoso.PosteDeTravail" }.Select(name =>
                    new ImageAppManifest(name, $"{apps}{name}_1.0.0.0_x64__8wekyb3d8bbwe") { Dependencies = [("Microsoft.VCLibs.140.00", new Version(14, 0))] }),
            ],
            Packages = [.. inventory.Packages.Select((p, i) => new ImagePackageManifest(p.Identity) { SizeBytes = 1_250_000L * (i + 1) })],
        };
        services.AddSingleton<IImageInventory>(inventory);
    }
}
