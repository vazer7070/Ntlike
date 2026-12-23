using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Images.Disks;
using Ntlike.Core.Presets;
using Ntlike.Gui.Tests.Infrastructure;
using Ntlike.Tests.Shared;

namespace Ntlike.Gui.Tests.Scenarios;

/// <summary>Page « Source » avec les images Linux : variantes, langues, installeur seul, disque, preset sans image.</summary>
internal sealed class LinuxSourceScenarios : IGuiScenarioSource
{
    public IReadOnlyList<Type> Pages => [typeof(HomeViewModel), typeof(SourceViewModel)];

    public IEnumerable<GuiScenario> Scenarios { get; } =
    [
        new("linux-variantes", static (host, _) =>
        {
            var preset = Open(host, WithEveryLanguage(LinuxSamples.UbuntuDesktop()), @"D:\ISO\ubuntu-24.04.5.1-desktop-amd64.iso");
            preset.Linux.Image.Variants.AddRange(["ubuntu-desktop", "kubuntu-desktop"]);
            preset.Linux.Image.Languages.AddRange(["fr", "en"]);
            preset.Linux.Image.RemoveOthers = true;
            host.Session.LoadPreset(preset, null);
        }),
        new("linux-serveur", static (host, _) => Open(host, LinuxSamples.UbuntuServer(), @"D:\ISO\ubuntu-26.04.1-live-server-amd64.iso")),
        new("linux-installeur", static (host, _) => Open(host, LinuxSamples.DebianInstaller(), @"D:\ISO\debian-13.7.0-amd64-netinst.iso")),
        new("linux-disque", static (host, _) => Open(host, new LinuxImageInfo
        {
            Kind = LinuxImageKind.Disk,
            Family = LinuxFamily.Debian,
            Distribution = "ubuntu",
            Name = "Ubuntu 24.04.5 LTS",
            Version = "24.04",
            Codename = "noble",
            Architecture = "amd64",
            Layers = [new LinuxLayer("partition-1", 1_048_576, 2_361_393_152)],
            Disk = new LinuxDiskInfo(DiskFormat.Qcow2, 3_758_096_384) { Partitions = [new DiskPartition(1, 1_048_576, 2_361_393_152)] },
        }, @"D:\Images\ubuntu-24.04-minimal-cloudimg-amd64.img")),
        new("linux-sans-image", static (host, _) => host.Session.LoadPreset(new Preset { Name = "Serveur", System = PresetSystem.Linux }, null)),
    ];

    private static Preset Open(TestHost host, LinuxImageInfo image, string path)
    {
        var preset = new Preset { Name = "Poste Linux", System = PresetSystem.Linux };
        host.Session.LoadPreset(preset, null);
        host.Session.LinuxImage = image;
        host.Session.SourcePath = path;
        return preset;
    }

    /// <summary>Les neuf langues de l'image officielle.</summary>
    private static LinuxImageInfo WithEveryLanguage(LinuxImageInfo image)
    {
        string[] codes = ["de", "en", "es", "fr", "it", "no-languages", "pt", "ru", "zh"];
        return image with
        {
            Layers = [.. image.Layers.Where(l => l.Name.Split('.')[^1] is "minimal" or "standard" or "live"), .. codes.SelectMany(c => new[] { new LinuxLayer("minimal." + c, 0, 16_834_560), new LinuxLayer("minimal.standard." + c, 0, 2_822_144) })],
            Variants = image.Variants.Select(v => v with { Languages = codes.ToDictionary(c => c, c => $"{v.Layers[^1]}.{c}") }).ToList(),
        };
    }
}
