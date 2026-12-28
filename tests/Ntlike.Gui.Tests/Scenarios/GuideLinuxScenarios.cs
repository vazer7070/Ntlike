using System.IO;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Linux;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Catalog.Linux;
using Ntlike.Core.Execution;
using Ntlike.Core.Linux.Desktop;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Output;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Linux.Scripts;
using Ntlike.Core.Linux.Software;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Gui.Tests.Infrastructure;
using Ntlike.Tests.Shared;

namespace Ntlike.Gui.Tests.Scenarios;

/// <summary>Un seul preset cohérent et sans erreur, « Postes Ubuntu Contoso », pour les captures de <c>docs/images</c>.</summary>
internal sealed class GuideLinuxScenarios : IGuiScenarioSource
{
    public IReadOnlyList<Type> Pages =>
    [
        typeof(SourceViewModel),
        typeof(LinuxPackagesViewModel), typeof(LinuxFilesViewModel),
        typeof(LinuxRepositoriesViewModel), typeof(LinuxKernelViewModel), typeof(LinuxSoftwareViewModel),
        typeof(LinuxSystemViewModel), typeof(LinuxSettingsViewModel), typeof(LinuxServicesViewModel), typeof(LinuxDesktopViewModel),
        typeof(LinuxNetworkViewModel), typeof(LinuxInstallViewModel), typeof(LinuxDomainViewModel), typeof(LinuxScriptsViewModel),
        typeof(FogViewModel), typeof(PxeViewModel),
        typeof(LinuxMediaViewModel), typeof(LinuxOutputViewModel),
    ];

    public IEnumerable<GuiScenario> Scenarios { get; } =
    [
        new("guide-linux", static (host, _) =>
        {
            var root = CreateFiles();
            ((FakeLinuxRootReader)host.Get<ILinuxRootReader>()).Root = static _ => new FakeLinuxRoot()
                .Include(LinuxSystemSample.Create())
                .Include(LinuxRootSamples.System())
                .Include(LinuxRootSamples.UbuntuDesktop());
            host.Session.LoadPreset(CreatePreset(), Path.Combine(root, "postes-ubuntu.ntlike.json"));
            host.Session.LinuxImage = LinuxSamples.UbuntuDesktop() with { Texts = new Dictionary<string, string> { ["boot/grub/grub.cfg"] = Menu } };
            host.Session.SourcePath = CreateMedia();

            var files = host.Get<LinuxFilesViewModel>();
            LinuxFilesScenarios.Wait(files.Explorer.OpenAsync());
            foreach (var path in new[] { "/etc", "/etc/ssh", "/usr", "/usr/share" })
            {
                files.Explorer.Rows.First(r => r.Path == path).IsExpanded = true;
                WpfHost.PumpWhile(() => files.Explorer.IsBusy, TimeSpan.FromSeconds(10));
            }
        })
        {
            // Sans l'image Windows des autres scénarios, ni donc son ancien montage.
            Services = static services => services.AddSingleton<IFileSystem>(new FakeFileSystem()),
        },
    ];

    private const string Menu = """
        set timeout=30

        menuentry "Try or Install Ubuntu" {
            linux /casper/vmlinuz --- quiet splash
            initrd /casper/initrd
        }
        menuentry "Ubuntu (safe graphics)" {
            linux /casper/vmlinuz nomodeset --- quiet splash
            initrd /casper/initrd
        }

        """;

    private static Preset CreatePreset()
    {
        var preset = new Preset { Name = "Postes Ubuntu Contoso", System = PresetSystem.Linux };
        var linux = preset.Linux;
        var image = LinuxSamples.UbuntuDesktop();
        linux.Image.Variants.Add("ubuntu-desktop");
        linux.Image.Languages.Add("fr");
        linux.Image.RemoveOthers = true;

        linux.Repositories.Add.AddRange(new[] { "docker", "microsoft-edge" }.Select(id => LinuxPackageCatalog.Default.Repositories.Single(r => r.Id == id).Create(LinuxFamily.Debian)!));
        linux.Packages.RemoveGroups.AddRange(["games", "bittorrent"]);
        linux.Packages.Remove.Add("rhythmbox");
        linux.Packages.InstallGroups.Add("ssh-server");
        linux.Packages.Install.AddRange(["docker-ce", "microsoft-edge-stable"]);
        linux.Packages.Languages.Add("fr");
        linux.Kernel.RemoveParameters.Add("splash");
        linux.Kernel.BlockModules.Add("pcspkr");
        linux.Kernel.RecommendedDrivers = true;
        foreach (var id in new[] { "keepassxc", "zoom" })
        {
            var entry = LinuxSoftwareCatalog.Find(id)!;
            LinuxSoftwareCatalog.Add(linux, entry, LinuxSoftwareCatalog.Methods(entry, image)[^1], image);
        }

        linux.Software.Items.Add(new()
        {
            Name = "Client VPN",
            Kind = LinuxSoftwareKind.Installer,
            Source = @"{preset}\Logiciels\client-vpn.run",
            Arguments = "--quiet --serveur vpn.contoso.com",
            Moment = LinuxMoment.FirstBoot,
            Conditions = new() { ComputerKinds = [ComputerKind.Laptop] },
        });

        var identity = linux.Identity;
        identity.HostName = "PC-{SERIAL:8}";
        identity.Language = "fr_FR.UTF-8";
        identity.KeyboardLayout = "fr";
        identity.TimeZone = "Europe/Paris";
        identity.Accounts.Add(new() { Name = "support", FullName = "Support Contoso", Administrator = true, Password = SecretValue.PromptAtBuild() });
        linux.Settings.Apply.AddRange(["privacy.chrome-telemetry", "privacy.disable-crash-reports", "ads.no-welcome-screen", "update.automatic-security", "desktop.clock-weekday", "power.no-sleep-on-ac"]);
        linux.Services.Disable.Add("networkd-dispatcher.service");
        linux.Services.Mask.Add("cups.path");
        linux.Services.Tasks.Add(new() { Name = "inventaire", Schedule = "daily", Command = "/opt/contoso/inventaire" });
        linux.Desktop.Wallpaper = @"{preset}\fond.png";
        linux.Desktop.LoginScreen = @"{preset}\connexion.png";
        linux.Desktop.Dark = false;
        linux.Desktop.SkipWelcome = true;
        linux.Desktop.Favorites = ["firefox_firefox.desktop", "org.gnome.Nautilus.desktop", "org.gnome.Ptyxis.desktop"];
        linux.Desktop.Shortcuts.Add(new LinuxShortcut { Name = "Intranet", Target = "https://intranet.contoso.com" });
        linux.Network.Hosts.Add("10.0.0.5 intranet.contoso.com");
        linux.Security.Firewall.Enabled = true;
        linux.Security.Firewall.Rules.Add(new() { Port = "ssh", Protocol = "tcp", Source = "10.0.0.0/8" });
        linux.Security.Ssh.Enabled = true;
        linux.Security.Ssh.RootLogin = false;
        linux.Files.Write.Add(new() { Path = "/etc/motd", Content = "Poste Contoso - support : 4242\n" });
        linux.Files.Copy.Add(new() { Source = @"{preset}\Outils", Path = "/opt/contoso/" });
        linux.Files.Remove.Add("/usr/share/doc");

        linux.Domain.Enabled = true;
        linux.Domain.Domain = "corp.contoso.com";
        linux.Domain.Account = "svc-jonction";
        linux.Domain.Password = SecretValue.PromptAtBuild();
        linux.Domain.OrganizationalUnit = "OU=Postes,DC=corp,DC=contoso,DC=com";
        linux.Domain.Administrators.Add("@Support-Postes");
        linux.Scripts.Items.AddRange(
        [
            new() { Name = "Numéro de l'image", Content = "date +%Y.%m.%d > /etc/contoso-image\n" },
            new() { Name = "Inscription à l'inventaire", Moment = LinuxScriptMoment.FirstBoot, NeedsNetwork = true, Content = "/opt/contoso/inventaire --inscrire\n" },
        ]);
        linux.Install.Enabled = true;
        linux.Install.Profiles.Add(new() { Name = "Salle de cours", HostName = "salle-{SERIAL:6}", Disk = "ssd" });
        linux.Media.MenuTimeout = 5;
        linux.Output.Iso.Path = @"{output}\Postes-Ubuntu.iso";
        linux.Output.Disk = new() { Enabled = true, MoreFormats = [LinuxDiskFormat.Vhdx], Gigabytes = 40, Path = @"{output}\Postes-Ubuntu" };

        var fog = preset.Deployment.Fog;
        fog.Enabled = true;
        fog.ServerUrl = "https://fog.contoso.com/fog";
        fog.Capture.Enabled = true;
        fog.Publish.Enabled = true;
        fog.Ssh.Enabled = true;
        fog.Ssh.UserName = "deploiement";
        fog.Ssh.Password = SecretValue.PromptAtBuild();
        var pxe = preset.Deployment.Pxe;
        pxe.Enabled = true;
        pxe.ServerAddress = "10.0.0.20";
        pxe.Linux.Enabled = true;
        pxe.Linux.Machines.AddRange([new() { Mac = "a4:bb:6d:10:20:31", Name = "accueil-01" }, new() { Mac = "a4:bb:6d:10:20:32", Name = "accueil-02" }]);
        return preset;
    }

    /// <summary>Écrit les fichiers désignés par le preset, minuscules, et renvoie leur dossier.</summary>
    private static string CreateFiles()
    {
        var root = Path.Combine(Path.GetTempPath(), "ntlike-gui-guide-linux");
        foreach (var (name, content) in new (string, byte[])[]
        {
            ("fond.png", DesktopSamples.Picture(960, 540)),
            ("connexion.png", DesktopSamples.Picture(960, 540, 20, 60, 90)),
            (@"Outils\inventaire", "#!/bin/sh\n"u8.ToArray()),
            (@"Logiciels\client-vpn.run", "#!/bin/sh\n"u8.ToArray()),
        })
        {
            var path = Path.Combine([root, .. name.Split('\\')]);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, content);
        }

        return root;
    }

    /// <summary>
    /// Petit support qui porte le nom et la taille de l'image officielle. <c>NTLIKE_GUIDE_FOLDER</c> donne le dossier que montrent les captures.
    /// </summary>
    private static string CreateMedia()
    {
        var chosen = Environment.GetEnvironmentVariable("NTLIKE_GUIDE_FOLDER");
        var folder = string.IsNullOrEmpty(chosen) ? Path.GetTempPath() : chosen;
        Directory.CreateDirectory(folder);
        var path = new TestIso("Ubuntu 24.04.5 LTS amd64")
            .Files(".disk/info", "EFI/boot/bootx64.efi", "boot/grub/grub.cfg", "casper/minimal.squashfs", "casper/vmlinuz", "casper/initrd", "md5sum.txt")
            .Save(Path.Combine(folder, "ubuntu-24.04.5-desktop-amd64.iso"));
        if (folder == chosen)
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Write);
            file.SetLength(6_203_355_136);
        }

        return path;
    }
}
