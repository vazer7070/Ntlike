using Ntlike.App.ViewModels.Linux;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Gui.Tests.Infrastructure;
using Ntlike.Tests.Shared;

namespace Ntlike.Gui.Tests.Scenarios;

/// <summary>Page « Noyau et pilotes » d'une image Linux, toutes ses listes remplies.</summary>
internal sealed class LinuxKernelScenarios : IGuiScenarioSource
{
    public IReadOnlyList<Type> Pages => [typeof(LinuxKernelViewModel)];

    public IEnumerable<GuiScenario> Scenarios { get; } =
    [
        new("linux-noyau", static (host, _) =>
        {
            LinuxFilesScenarios.Open(host, CreatePreset());
            var page = host.Get<LinuxKernelViewModel>();
            LinuxFilesScenarios.Wait(page.OnActivatedAsync());
        }),
        new("linux-noyau-systemes", static (host, _) =>
        {
            LinuxFilesScenarios.Open(host, LinuxSystemSample.Preset());
            host.Session.LinuxImage = LinuxSystemSample.TwoSystems;
            LinuxFilesScenarios.Wait(host.Get<LinuxKernelViewModel>().OnActivatedAsync());
        }),
    ];

    private static Preset CreatePreset()
    {
        var preset = LinuxSystemSample.Preset();
        var kernel = preset.Linux.Kernel;
        kernel.Install.AddRange(["linux-generic-hwe-24.04", @"{preset}\noyaux\linux-image-6.18.3-entreprise_amd64.deb", "deux mots"]);
        kernel.Remove.Add("6.14.*");
        kernel.Headers = true;
        kernel.Drivers.AddRange(
        [
            new() { Path = @"{preset}\pilotes\r8125-9.014.01.tar.bz2", InInitramfs = true },
            new() { Package = "nvidia-driver-580" },
            new() { Path = @"D:\pilotes\setup.exe" },
        ]);
        kernel.Firmware.Add(@"{preset}\firmware");
        kernel.LoadModules.AddRange(["nvme", "vhost_net"]);
        kernel.InitramfsModules.Add("e1000e");
        kernel.BlockModules.AddRange(["nouveau", "nvme"]);
        kernel.ModuleOptions.AddRange([new() { Module = "iwlwifi", Options = "power_save=0" }, new() { Module = "e1000e" }]);
        kernel.Parameters.AddRange(["console=ttyS0,115200", "splash", "dyndbg=file drivers/usb/* +p"]);
        kernel.RemoveParameters.AddRange(["quiet", "splash"]);
        kernel.Signing.KeyFile = @"{preset}\MOK.priv";
        kernel.Signing.EnrollmentPassword = SecretValue.PromptAtBuild();
        return preset;
    }
}
