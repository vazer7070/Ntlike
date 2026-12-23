using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Linux;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Install;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Gui.Tests.Infrastructure;
using Ntlike.Tests.Shared;

namespace Ntlike.Gui.Tests.Scenarios;

/// <summary>Page « Installation » d'une image Linux : partitions choisies, plusieurs disques, remarques.</summary>
internal sealed class LinuxInstallScenarios : IGuiScenarioSource
{
    public IReadOnlyList<Type> Pages => [typeof(LinuxInstallViewModel)];

    public IEnumerable<GuiScenario> Scenarios { get; } =
    [
        new("linux-installation", static (host, _) => Open(host, LinuxSamples.UbuntuServer(), Partitions())),
        new("linux-installation-raid", static (host, _) => Open(host, LinuxSamples.DebianInstaller(), Raid())),
        new("linux-installation-sans-image", static (host, _) => Open(host, null, new Preset { Name = "Postes", System = PresetSystem.Linux })),
    ];

    private static void Open(TestHost host, LinuxImageInfo? image, Preset preset)
    {
        host.Session.LoadPreset(preset, @"C:\Presets\postes.ntlike.json");
        if (image is not null)
        {
            host.Session.SourcePath = @"D:\ISO\linux.iso";
            host.Session.LinuxImage = image;
        }

        LinuxFilesScenarios.Wait(host.Get<LinuxInstallViewModel>().OnActivatedAsync());
    }

    private static Preset Partitions()
    {
        var preset = Create();
        var install = preset.Linux.Install;
        install.Variant = "ubuntu-server-minimal";
        install.Questions.AddRange(["network", "storage"]);
        install.Layout = LinuxDiskLayout.Custom;
        install.Disk = "Samsung*";
        install.VolumeGroup = "systeme";
        install.DiskPassphrase = SecretValue.PromptAtBuild();
        install.Partitions.AddRange(
        [
            new() { Mount = "/", Megabytes = 40960 },
            new() { Mount = "/home", FileSystem = "xfs", Options = "noatime,nodev", Label = "donnees" },
            new() { Mount = "swap", Megabytes = 8192 },
            new() { Mount = "srv", Megabytes = 2048 },
        ]);
        install.CommandsBefore.Add("wipefs --all /dev/sdb");
        install.CommandsAfter.AddRange(["curtin in-target -- systemctl enable ssh", "cp /cdrom/note.txt /target/root/"]);
        install.Extra = "drivers:\n  install: true\n";
        install.AnswerFile = null;
        install.Profiles.AddRange(
        [
            new() { Name = "Salle de cours", Disk = "ssd", Variant = "ubuntu-server", HostName = "salle-{SERIAL:6}" },
            new() { Name = "Atelier", Layout = LinuxDiskLayout.Custom, Partitions = { new() { Mount = "/" }, new() { Mount = "/var", Megabytes = 20480 } } },
            new(),
        ]);
        return preset;
    }

    private static Preset Raid()
    {
        var preset = Create();
        var install = preset.Linux.Install;
        install.Variant = "standard, ssh-server";
        install.MoreDisks.AddRange(["smallest", "/dev/sdc"]);
        install.Raid = LinuxRaid.Raid5;
        install.BootMegabytes = 1024;
        install.SwapMegabytes = 4096;
        install.Tpm = true;
        install.KeepExisting = true;
        install.Mirror = "http://miroir.contoso.com/debian";
        install.Proxy = "http://proxy.contoso.com:3128";
        install.RemoveFromMedia.AddRange(["libreoffice-*", "samba*"]);
        install.AnswerFile = @"{preset}\preseed.cfg";
        return preset;
    }

    private static Preset Create()
    {
        var preset = new Preset { Name = "Postes", System = PresetSystem.Linux };
        preset.Linux.Identity.Accounts.Add(new() { Name = "technicien", FullName = "Technicien", Administrator = true, Password = SecretValue.PromptAtBuild() });
        preset.Linux.Identity.Language = "fr_FR.UTF-8";
        preset.Linux.Identity.TimeZone = "Europe/Paris";
        preset.Linux.Install.Enabled = true;
        return preset;
    }
}
