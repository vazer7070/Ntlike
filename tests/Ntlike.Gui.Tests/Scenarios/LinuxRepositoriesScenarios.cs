using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.ViewModels.Linux;
using Ntlike.Core.Catalog.Linux;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Packages;
using Ntlike.Core.Presets;
using Ntlike.Gui.Tests.Infrastructure;
using Ntlike.Tests.Shared;

namespace Ntlike.Gui.Tests.Scenarios;

/// <summary>Bureau Ubuntu avec des dépôts retirés, ajoutés et un miroir.</summary>
internal sealed class LinuxRepositoriesScenarios : IGuiScenarioSource
{
    public IReadOnlyList<Type> Pages => [typeof(LinuxRepositoriesViewModel)];

    public IEnumerable<GuiScenario> Scenarios { get; } =
    [
        new("linux-depots", static (host, _) =>
        {
            var preset = new Preset { Name = "Ubuntu 24.04 bureau", System = PresetSystem.Linux };
            var repositories = preset.Linux.Repositories;
            repositories.Remove.Add("google-chrome");
            repositories.Mirror = "http://miroir.example.lan/ubuntu";
            repositories.MirrorBuildOnly = true;
            repositories.Suites.Add("proposed");
            repositories.Add.Add(LinuxPackageCatalog.Default.Repositories.Single(r => r.Id == "docker").Create(LinuxFamily.Debian)!);
            repositories.Add.AddRange(
            [
                new LinuxRepository { Name = "mozilla", Url = "ppa:mozillateam/ppa", Priority = 1001 },
                new LinuxRepository { Name = "interne", Url = "https://paquets.example.lan/deb", Suite = "stable", Components = { "main" } },
                new LinuxRepository { Name = "paquets", Url = @"D:\Paquets\depot", BuildOnly = true },
            ]);
            host.Session.LoadPreset(preset, null);
            host.Session.LinuxImage = LinuxSamples.UbuntuDesktop();
            host.Session.SourcePath = @"D:\ISO\ubuntu-24.04.5-desktop-amd64.iso";
        })
        {
            Services = static services => services.AddSingleton<ILinuxRootReader>(new FakeLinuxRootReader(_ => LinuxRootSamples.UbuntuDesktop())),
        },
    ];
}
