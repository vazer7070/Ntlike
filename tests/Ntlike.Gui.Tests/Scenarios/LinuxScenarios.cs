using Ntlike.Core.Linux.Images;
using Ntlike.Core.Presets;
using Ntlike.Gui.Tests.Infrastructure;

namespace Ntlike.Gui.Tests.Scenarios;

/// <summary>Image Linux ouverte : pages communes et pages Linux.</summary>
internal sealed class LinuxScenarios : IGuiScenarioSource
{
    /// <summary>Toutes les pages visibles pour une image Linux.</summary>
    public IReadOnlyList<Type> Pages => [];

    public IEnumerable<GuiScenario> Scenarios { get; } =
    [
        new("linux", static (host, _) =>
        {
            var preset = new Preset { Name = "Ubuntu 26.04 serveur", System = PresetSystem.Linux };
            preset.Linux.Packages.Remove.AddRange(["snapd", "ubuntu-pro-client"]);
            preset.Linux.Packages.Install.Add("openssh-server");
            host.Session.LoadPreset(preset, null);
            host.Session.LinuxImage = new LinuxImageInfo { Kind = LinuxImageKind.Casper, Family = LinuxFamily.Debian, Name = "Ubuntu-Server 26.04.1 LTS" };
            host.Session.SourcePath = @"D:\ISO\ubuntu-26.04.1-live-server-amd64.iso";
        }),
    ];
}
