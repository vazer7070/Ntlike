using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Services.Linux;
using Ntlike.App.ViewModels.Linux;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Packages;
using Ntlike.Core.Presets;
using Ntlike.Gui.Tests.Infrastructure;
using Ntlike.Tests.Shared;

namespace Ntlike.Gui.Tests.Scenarios;

/// <summary>Bureau Ubuntu de 1 600 paquets, avec des choix dans chaque section.</summary>
internal sealed class LinuxPackagesScenarios : IGuiScenarioSource
{
    public IReadOnlyList<Type> Pages => [typeof(LinuxPackagesViewModel)];

    public IEnumerable<GuiScenario> Scenarios { get; } =
    [
        new("linux-paquets", static (host, _) =>
        {
            var preset = new Preset { Name = "Ubuntu 24.04 bureau", System = PresetSystem.Linux };
            var packages = preset.Linux.Packages;
            packages.RemoveGroups.AddRange(["games", "bittorrent", "app-store"]);
            packages.Remove.AddRange(["rhythmbox", "hunspell-{l}", "!hunspell-fr"]);
            packages.RemoveOnly.Add("cups-client");
            packages.Keep.Add("guile-3.0-libs");
            packages.Block.Add("ubuntu-pro-client*");
            packages.Hold.Add("linux-generic");
            packages.ExcludeFiles.AddRange(["/usr/share/help", "!/usr/share/help/fr"]);
            packages.InstallGroups.AddRange(["ssh-server", "xfce:full"]);
            packages.Install.AddRange(["htop", "vlc", "nginx=1.24.*"]);
            packages.Files.Add(@"D:\Paquets\agent-supervision_2.4_amd64.deb");
            packages.Languages.Add("fr");
            packages.Upgrade = LinuxUpgrade.Security;
            preset.Linux.Snaps.Remove.Add("firefox");
            preset.Linux.Snaps.Install.AddRange([new LinuxSnap { Name = "chromium", Channel = "latest/stable" }, new LinuxSnap { Name = "code", Classic = true, File = @"D:\Snaps\code_190.snap" }]);
            preset.Linux.Flatpaks.Remotes.Add(new LinuxFlatpakRemote { Name = "flathub", Url = "https://dl.flathub.org/repo/flathub.flatpakrepo" });
            preset.Linux.Flatpaks.Install.AddRange(["org.videolan.VLC", "org.gimp.GIMP"]);
            FavoritesScenarios.Star(host, "linux-groups", "games");
            FavoritesScenarios.Star(host, "linux-packages", "7zip", "accountsservice", "acl", "adduser");
            host.Session.LoadPreset(preset, null);
            host.Session.LinuxImage = LinuxSamples.UbuntuDesktop();
            host.Session.SourcePath = @"D:\ISO\ubuntu-24.04.5-desktop-amd64.iso";
            var page = host.Main.Pages.OfType<LinuxPackagesViewModel>().Single();
            page.Installed.Rows.CollectionChanged += (_, _) => page.Installed.Selection = page.Installed.Rows.Where(r => r.Name == "libreoffice-common").ToList();
        })
        {
            Services = static services => services.AddSingleton<ILinuxRootReader>(new FakeLinuxRootReader(_ => Desktop())),
        },
    ];

    /// <summary>Le poste d'exemple, avec une application Flatpak déjà installée.</summary>
    private static FakeLinuxRoot Desktop()
    {
        const string application = "/var/lib/flatpak/app/org.libreoffice.LibreOffice/x86_64/stable";
        return LinuxRootSamples.UbuntuDesktop()
            .Link(application + "/active", "9f2c")
            .File(application + "/9f2c/metadata", "[Application]\nname=org.libreoffice.LibreOffice\nruntime=org.freedesktop.Platform/x86_64/24.08\n")
            .File(application + "/9f2c/files/bin/soffice", new byte[310_000]);
    }
}
