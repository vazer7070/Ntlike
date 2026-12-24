using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Deployment.Pxe;
using Ntlike.Core.Presets;
using Ntlike.Gui.Tests.Infrastructure;

namespace Ntlike.Gui.Tests.Scenarios;

/// <summary>État de la page « PXE » après un diagnostic et la lecture des fichiers de FOG.</summary>
internal sealed class PxeScenarios : IGuiScenarioSource
{
    public IReadOnlyList<Type> Pages => [typeof(PxeViewModel)];

    public IEnumerable<GuiScenario> Scenarios { get; } =
    [
        new("pxe", static (host, dism) =>
        {
            FogScenarios.Connect(host, dism);
            var options = host.Session.Preset.Deployment.Pxe;
            options.Enabled = true;
            options.ServerAddress = "192.168.1.20";
            options.Subnet = "192.168.1.0";
            options.RangeStart = "192.168.1.100";
            options.RangeEnd = "192.168.1.200";
            options.Gateway = "192.168.1.1";
            options.DnsServers.AddRange(["192.168.1.10", "192.168.1.11"]);
            options.DhcpServers = DhcpServerKinds.Windows | DhcpServerKinds.DnsmasqProxy | DhcpServerKinds.Isc | DhcpServerKinds.Kea;
            options.HttpBootUrl = "http://192.168.1.20/fog/";

            var network = host.Get<FakePxeNetwork>();
            var program = new byte[256 * 1024];
            "MZ"u8.CopyTo(program);
            network.Files[PxeBootFiles.FogUefiX64] = program;
            network.Files[PxeBootFiles.FogBios] = program;
            network.Offer = client => client.Http || client.IsIpxe ? null : FakePxeNetwork.Answer(client, "192.168.1.2", client.Architecture == 0 ? "boot\\x64\\wdsnbp.com" : PxeBootFiles.FogUefiX64, "192.168.1.20");

            var page = host.Get<PxeViewModel>();
            FogScenarios.Wait(page.OnActivatedAsync());
            FogScenarios.Wait(page.ProbeCommand.ExecuteAsync(null));
            FogScenarios.Wait(page.ReadServerFilesCommand.ExecuteAsync(null));
        }),
        new("pxe-wds", static (host, _) =>
        {
            host.Session.LoadPreset(new Preset { Name = "Serveurs", System = PresetSystem.Linux }, null);
            var options = host.Session.Preset.Deployment.Pxe;
            options.Enabled = true;
            options.ServerAddress = "192.168.1.10";
            options.DhcpServers = DhcpServerKinds.Wds;
            options.Linux.Enabled = true;
            options.Linux.Url = "https://wds.exemple.fr/linux";
            options.Wds.Iis = true;
            options.Wds.MenuSeconds = -1;

            FogScenarios.Wait(host.Get<PxeViewModel>().OnActivatedAsync());
        }),
    ];
}
