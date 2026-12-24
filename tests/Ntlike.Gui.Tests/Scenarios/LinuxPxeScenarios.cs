using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Gui.Tests.Infrastructure;
using Ntlike.Tests.Shared;

namespace Ntlike.Gui.Tests.Scenarios;

/// <summary>Pages « FOG » et « PXE » d'une image Linux : image faite directement, installation par le réseau, erreurs.</summary>
internal sealed class LinuxPxeScenarios : IGuiScenarioSource
{
    public IReadOnlyList<Type> Pages => [typeof(FogViewModel), typeof(PxeViewModel)];

    public IEnumerable<GuiScenario> Scenarios { get; } =
    [
        new("linux-pxe", static (host, _) => Open(host, static p =>
        {
            p.Deployment.Fog.Capture.Ssh.Enabled = true;
            p.Deployment.Fog.Capture.Ssh.Host = "192.168.1.31";
            p.Deployment.Fog.Capture.Ssh.UserName = "deploiement";
            p.Deployment.Fog.Capture.Ssh.Password = SecretValue.PromptAtBuild();
            p.Deployment.Pxe.Linux.Machines.AddRange([new() { Mac = "52:54:00:12:34:56", Name = "srv-web-01" }, new() { Mac = "52:54:00:12:34:57", Name = "srv-web-02", Entry = "Ubuntu Server with the HWE kernel", KernelParameters = ["nomodeset", "console=ttyS0"] }]);
        })),
        new("linux-pxe-erreurs", static (host, _) => Open(host, static p =>
        {
            var linux = p.Deployment.Pxe.Linux;
            linux.Url = "ftp://serveur/ubuntu";
            linux.NfsPath = "/images/ubuntu";
            linux.MenuSeconds = 0;
            linux.Machines.AddRange([new() { Mac = "52:54" }, new() { Mac = "52:54:00:12:34:57", Name = "poste web" }]);
            p.Deployment.Fog.Capture.Method = FogCaptureMethod.Machine;
            p.Deployment.Fog.Capture.FileSystem = "zfs";
            p.Deployment.Fog.Capture.SwapMb = -1;
            p.Deployment.Fog.Capture.MemoryMb = 512;
        })),
    ];

    private static void Open(TestHost host, Action<Preset> change)
    {
        var preset = new Preset { Name = "Serveurs", System = PresetSystem.Linux };
        var fog = preset.Deployment.Fog;
        fog.Enabled = true;
        fog.ServerUrl = "https://fog.exemple.fr/fog";
        fog.Capture.Enabled = true;
        fog.Capture.SwapMb = 2048;
        fog.Publish.Enabled = true;
        fog.GenerateIpxeMenu = true;
        fog.InstallClient = true;
        fog.ClientMsiPath = @"D:\Logiciels\FOG\fog-agent-linux-amd64";
        fog.Ssh.Enabled = true;
        fog.Ssh.UserName = "deploiement";
        fog.Ssh.Password = SecretValue.PromptAtBuild();
        var pxe = preset.Deployment.Pxe;
        pxe.Enabled = true;
        pxe.ServerAddress = "192.168.1.20";
        pxe.Linux.Enabled = true;
        pxe.Linux.Source = LinuxNetworkSource.Nfs;
        change(preset);
        host.Session.LoadPreset(preset, @"C:\Presets\serveurs.ntlike.json");
        host.Session.LinuxImage = LinuxSamples.UbuntuServer();
        host.Session.SourcePath = @"D:\ISO\ubuntu-26.04.1-live-server-amd64.iso";
        FogScenarios.Wait(host.Get<PxeViewModel>().OnActivatedAsync());
    }
}
