using Ntlike.App.ViewModels.Linux;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Linux.Software;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Gui.Tests.Infrastructure;

namespace Ntlike.Gui.Tests.Scenarios;

/// <summary>Page « Logiciels » d'une image Linux, remplie.</summary>
internal sealed class LinuxSoftwareScenarios : IGuiScenarioSource
{
    public IReadOnlyList<Type> Pages => [typeof(LinuxSoftwareViewModel)];

    public IEnumerable<GuiScenario> Scenarios =>
    [
        new("linux-logiciels", static (host, _) => LinuxNetworkScenarios.Open(host, Filled())),
    ];

    private static Preset Filled()
    {
        var preset = new Preset { Name = "Serveurs", System = PresetSystem.Linux };
        preset.Linux.Packages.Install.Add("vlc");
        preset.Linux.Software.Items.AddRange(
        [
            new()
            {
                Name = "Agent de supervision", Kind = LinuxSoftwareKind.Installer, Source = "https://telechargement.contoso.fr/agent/agent-4.2.run", Arguments = "--serveur supervision.contoso.fr --cle {secret}",
                SecretArguments = SecretValue.PromptAtBuild("Clé de l'agent"), Moment = LinuxMoment.FirstBoot, RestartAfter = RestartBehavior.WhenRequested, Sha256 = new string('a', 64),
                Conditions = new() { ComputerKinds = [ComputerKind.Laptop], Editions = ["ubuntu-26*"], Manufacturers = ["Dell*"] }, Detection = "command -v agent",
            },
            new() { Name = "Sauvegarde", Kind = LinuxSoftwareKind.AppImage, Source = "https://exemple.fr/sauvegarde.AppImage", Enabled = false },
            new() { Name = "Outil interne", Source = @"C:\Presets\outil_3.1_amd64.deb", Moment = LinuxMoment.Install },
            new() { Name = "Rapports", Kind = LinuxSoftwareKind.Archive, Source = @"C:\Presets\rapports.tar.gz", Destination = "opt/rapports", Arguments = "./install.sh" },
            new() { Name = "VLC", Kind = LinuxSoftwareKind.Flatpak, Source = "flathub:org.videolan.VLC" },
        ]);
        return preset;
    }
}
