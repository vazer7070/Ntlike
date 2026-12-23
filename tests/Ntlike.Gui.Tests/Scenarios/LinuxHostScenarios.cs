using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Presets;
using Ntlike.Gui.Tests.Infrastructure;

namespace Ntlike.Gui.Tests.Scenarios;

/// <summary>Bloc « Linux » de la page « Espace de travail » : ce qui manque, et une machine SSH.</summary>
internal sealed class LinuxHostScenarios : IGuiScenarioSource
{
    public IReadOnlyList<Type> Pages => [typeof(WorkspaceViewModel)];

    public IEnumerable<GuiScenario> Scenarios { get; } =
    [
        new("linux-hote-absent", static (host, _) =>
        {
            host.Session.LoadPreset(new Preset { System = PresetSystem.Linux }, null);
            host.Linux.Status = new LinuxHostStatus(LinuxHostKind.Wsl, "WSL 2", LinuxHostState.PlatformOff) { Detail = "Wsl/Service/CreateInstance/CreateVm/HCS/HCS_E_SERVICE_NOT_AVAILABLE" };
        }),
        new("linux-hote-ssh", static (host, _) =>
        {
            host.Session.LoadPreset(new Preset { System = PresetSystem.Linux }, null);
            var settings = host.Session.Settings.Linux;
            settings.Host = LinuxHostKind.Ssh;
            settings.Ssh = new LinuxSshSettings { Host = "construction.contoso.fr", UserName = "marie", KeyFile = @"C:\Users\marie\.ssh\id_ed25519" };
            host.Linux.Status = new LinuxHostStatus(LinuxHostKind.Ssh, "construction.contoso.fr", LinuxHostState.SshKeyUnknown) { HostKey = FakeLinuxManager.Key };
        }),
        new("linux-hote-programmes", static (host, _) =>
        {
            host.Session.LoadPreset(new Preset { System = PresetSystem.Linux }, null);
            var settings = host.Session.Settings.Linux;
            settings.Host = LinuxHostKind.Ssh;
            settings.Ssh = new LinuxSshSettings { Host = "construction.contoso.fr", KeyFile = @"C:\Users\marie\.ssh\id_ed25519", HostKeyFingerprint = FakeLinuxManager.Key };
            host.Linux.Status = new LinuxHostStatus(LinuxHostKind.Ssh, "construction.contoso.fr", LinuxHostState.ToolsMissing)
            {
                System = "Debian GNU/Linux 13 (trixie)",
                MissingPrograms = [.. LinuxTools.Programs.Take(24)],
                CanInstallTools = true,
                FreeSpace = 81L * 1024 * 1024 * 1024,
                CacheSize = 0,
            };
        }),
    ];
}
