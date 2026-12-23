using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Linux;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Output;
using Ntlike.Core.Presets;
using Ntlike.Gui.Tests.Infrastructure;
using Ntlike.Tests.Shared;

namespace Ntlike.Gui.Tests.Scenarios;

/// <summary>Page « Sortie » d'une image Linux : tout produire d'une ISO, et modifier un disque chiffré.</summary>
internal sealed class LinuxOutputScenarios : IGuiScenarioSource
{
    public IReadOnlyList<Type> Pages => [typeof(LinuxOutputViewModel)];

    public IEnumerable<GuiScenario> Scenarios { get; } =
    [
        new("linux-sortie", static (host, _) =>
        {
            var preset = LinuxSystemSample.Preset();
            var output = preset.Linux.Output;
            output.Iso.Label = "Étiquette";
            output.Compact = true;
            output.Disk = new() { Enabled = true, MoreFormats = [LinuxDiskFormat.Vhdx, LinuxDiskFormat.Vmdk], Gigabytes = 1, SwapMegabytes = 2048, Path = @"{output}\poste" };
            output.Archive = new() { Enabled = true, MoreFormats = [LinuxArchiveFormat.Wsl], Wsl = new() { Name = "Poste d'entreprise", Icon = @"{preset}\logo.png" } };
            output.Content = new() { Enabled = true, SplitMegabytes = 4000, NetworkOnly = true };
            output.Variants.AddRange(["ubuntu-server", "absente"]);
            Open(host, preset, LinuxSamples.UbuntuServer(), @"D:\ISO\ubuntu-26.04.1-live-server-amd64.iso");
        }),
        new("linux-sortie-contenu", static (host, _) =>
        {
            var preset = LinuxSystemSample.Preset();
            preset.Linux.Output.Iso.Enabled = false;
            preset.Linux.Output.Content = new() { Enabled = true, SplitMegabytes = 4000, NetworkOnly = true };
            preset.Linux.Output.Variants.AddRange(["ubuntu-server", "absente"]);
            preset.Deployment.Fog.Enabled = true;
            Open(host, preset, LinuxSamples.UbuntuServer(), @"D:\ISO\ubuntu-26.04.1-live-server-amd64.iso");
        }),
        new("linux-sortie-disque", static (host, _) =>
        {
            var preset = LinuxSystemSample.Preset();
            preset.Linux.Output.Disk = new() { Enabled = true, Gigabytes = 40 };
            preset.Linux.Output.Content.Enabled = true;
            Open(host, preset, LinuxSamples.UbuntuServer() with { Kind = LinuxImageKind.Disk, Variants = [] }, @"D:\Disques\serveur.qcow2");
        }),
    ];

    private static void Open(TestHost host, Preset preset, LinuxImageInfo image, string source)
    {
        LinuxFilesScenarios.Open(host, preset);
        host.Session.SourcePath = source;
        host.Session.LinuxImage = image;
        LinuxFilesScenarios.Wait(host.Get<LinuxOutputViewModel>().OnActivatedAsync());
    }
}
