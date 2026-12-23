using System.IO.Compression;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Packages;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.Linux.Packages;

/// <summary>Lecture de ce qui est installé, dans les bases des quatre familles.</summary>
public class LinuxPackageInventoryTests
{
    [Fact]
    public void Dpkg_packages_carry_their_dependencies()
    {
        var root = new FakeLinuxRoot()
            .File("/var/lib/dpkg/arch", "amd64\ni386\n")
            .File("/var/lib/apt/extended_states", "Package: libfoo\nArchitecture: amd64\nAuto-Installed: 1\n\nPackage: vu\nArchitecture: amd64\nAuto-Installed: 0\n")
            .File("/var/lib/dpkg/status", """
                Package: app
                Status: hold ok installed
                Priority: optional
                Section: universe/games
                Installed-Size: 100
                Architecture: amd64
                Version: 1:2.0-1
                Depends: libfoo (>= 1.2), courrier | exim4, absent
                Recommends: vu
                Description: Un jeu
                 sur plusieurs lignes

                Package: libfoo
                Status: install ok installed
                Architecture: amd64
                Version: 1.10
                Description: Bibliothèque

                Package: libfoo
                Status: install ok installed
                Architecture: i386
                Version: 1.1
                Description: Bibliothèque

                Package: poste
                Essential: yes
                Status: install ok installed
                Architecture: all
                Version: 1
                Provides: courrier (= 3)
                Description: Fournit courrier

                Package: vu
                Status: install ok installed
                Architecture: amd64
                Version: 1
                Description: Visionneuse

                Package: parti
                Status: deinstall ok config-files
                Architecture: amd64
                Version: 1
                Description: Réglages restés

                """);

        var inventory = LinuxPackageInventory.Read(root);

        Assert.Equal((LinuxFamily.Debian, "amd64"), (inventory.Family, inventory.Architecture));
        Assert.Equal(["app", "libfoo", "libfoo:i386", "poste", "vu"], inventory.Packages.Select(p => p.Name));
        var app = inventory.Packages[0];
        Assert.Equal(("1:2.0-1", 102_400L, "universe/games", "Un jeu"), (app.Version, app.Size, app.Section, app.Summary));
        Assert.True(app.IsHeld);
        Assert.False(app.IsAutomatic);
        Assert.Equal(["libfoo", "poste"], app.Depends.Select(Assert.Single));
        Assert.Equal(["vu"], app.Recommends.Select(Assert.Single));
        Assert.True(inventory.Packages[1].IsAutomatic);
        Assert.False(inventory.Packages[2].IsAutomatic);
        Assert.True(inventory.Packages[3].IsEssential);
    }

    /// <summary>Vraies bases, écrites par rpm 6 (SQLite) et par celui d'openSUSE (ndb), avec trois paquets faits pour l'essai.</summary>
    [Theory]
    [InlineData("rpmdb.sqlite", LinuxFamily.RedHat)]
    [InlineData("Packages.db", LinuxFamily.Suse)]
    public void Rpm_packages_are_read_from_both_formats(string file, LinuxFamily family)
    {
        var root = RpmRoot(file, family).File("/usr/share/applications/ntl.desktop", "[Desktop Entry]\nType=Application\nName=Essai\nName[fr]=Mon essai\n");

        var inventory = LinuxPackageInventory.Read(root);

        Assert.Equal((family, "x86_64"), (inventory.Family, inventory.Architecture));
        Assert.Equal(["ntl-aide", "ntl-app", "ntl-lib"], inventory.Packages.Select(p => p.Name));
        var app = inventory.Packages[1];
        Assert.Equal(("1.5-2", "Applications/Essais", "Application d'essai"), (app.Version, app.Section, app.Summary));
        Assert.Contains(app.Depends, d => d.SequenceEqual(["ntl-lib"]));
        Assert.Contains(app.Depends.Concat(app.Recommends), d => d.SequenceEqual(["ntl-aide"]));
        Assert.Equal("2:1.0-1", inventory.Packages[2].Version);
        var application = Assert.Single(inventory.Applications);
        Assert.Equal(("Mon essai", "ntl-app"), (application.Name, application.Package));
    }

    [Fact]
    public void Pacman_packages_are_read()
    {
        var root = new FakeLinuxRoot()
            .File("/etc/pacman.conf", "[options]\nHoldPkg     = pacman glibc\nIgnorePkg = app\n")
            .File("/var/lib/pacman/local/app-1:2.0-3/desc", "%NAME%\napp\n\n%VERSION%\n1:2.0-3\n\n%DESC%\nUn jeu\n\n%ARCH%\nx86_64\n\n%SIZE%\n4096\n\n%GROUPS%\njeux\n\n%DEPENDS%\nglibc>=2.40\nsh\n\n%OPTDEPENDS%\naide: pour lire l'aide\n")
            .File("/var/lib/pacman/local/app-1:2.0-3/files", "%FILES%\nusr/\nusr/share/applications/app.desktop\n")
            .File("/usr/share/applications/app.desktop", "[Desktop Entry]\nName=App\nNoDisplay=true\n")
            .File("/var/lib/pacman/local/glibc-2.40-1/desc", "%NAME%\nglibc\n\n%VERSION%\n2.40-1\n\n%ARCH%\nx86_64\n\n%REASON%\n1\n")
            .File("/var/lib/pacman/local/bash-5.3-1/desc", "%NAME%\nbash\n\n%VERSION%\n5.3-1\n\n%ARCH%\nx86_64\n\n%PROVIDES%\nsh\n")
            .File("/var/lib/pacman/local/aide-1-1/desc", "%NAME%\naide\n\n%VERSION%\n1-1\n\n%ARCH%\nany\n");

        var inventory = LinuxPackageInventory.Read(root);

        Assert.Equal((LinuxFamily.Arch, "x86_64"), (inventory.Family, inventory.Architecture));
        var app = inventory.Packages.Single(p => p.Name == "app");
        Assert.True(app.IsHeld);
        Assert.Equal(["glibc", "bash"], app.Depends.Select(Assert.Single));
        Assert.Equal(["aide"], app.Suggests.Select(Assert.Single));
        var glibc = inventory.Packages.Single(p => p.Name == "glibc");
        Assert.True(glibc is { IsEssential: true, IsAutomatic: true });
        Assert.Equal(("app", true), (inventory.Applications[0].Package, inventory.Applications[0].IsHidden));
    }

    [Fact]
    public void Databases_that_cannot_be_read_leave_the_rest_readable()
    {
        var berkeley = new FakeLinuxRoot().File("/var/lib/rpm/Packages", "Berkeley").File("/usr/share/applications/a.desktop", "[Desktop Entry]\nName=A\n");
        var damaged = new FakeLinuxRoot().File("/usr/lib/sysimage/rpm/rpmdb.sqlite", "SQLite format 3\0abîmée");

        Assert.All([LinuxPackageInventory.Read(berkeley), LinuxPackageInventory.Read(damaged), LinuxPackageInventory.Read(new FakeLinuxRoot())], i =>
        {
            Assert.False(i.IsRead);
            Assert.Empty(i.Packages);
        });
        Assert.Equal("A", Assert.Single(LinuxPackageInventory.Read(berkeley).Applications).Name);
    }

    [Fact]
    public void Snaps_come_from_the_seed_and_from_the_installed_state()
    {
        var root = new FakeLinuxRoot()
            .File("/var/lib/snapd/seed/seed.yaml", "snaps:\n  -\n    name: firefox\n    channel: latest/stable/ubuntu-24.04\n    file: firefox_4793.snap\n  - name: code\n    classic: true\n    file: code_1.snap\n")
            .File("/var/lib/snapd/seed/snaps/firefox_4793.snap", new byte[300])
            .File("/var/lib/snapd/state.json", """{"data":{"snaps":{"lxd":{"current":"12","channel":"5.21/stable"},"firefox":{"current":"1"}}}}""")
            .File("/var/lib/snapd/snaps/lxd_12.snap", new byte[50]);

        var snaps = LinuxPackageInventory.Read(root).Snaps;

        Assert.Equal(["code", "firefox", "lxd"], snaps.Select(s => s.Name));
        Assert.True(snaps[0] is { IsClassic: true, IsSeeded: true });
        Assert.Equal((300, "4793", "latest/stable/ubuntu-24.04"), (snaps[1].Size, snaps[1].Revision, snaps[1].Channel));
        Assert.Equal((50, "12", false), (snaps[2].Size, snaps[2].Revision, snaps[2].IsSeeded));
    }

    [Fact]
    public void Flatpaks_have_their_size_and_runtime()
    {
        const string app = "/var/lib/flatpak/app/org.a.B/x86_64/stable", runtime = "/var/lib/flatpak/runtime/org.a.Platform/x86_64/24.08";
        var root = new FakeLinuxRoot()
            .Link(app + "/active", "abc").File(app + "/abc/files/bin/b", new byte[700]).File(app + "/abc/metadata", "[Application]\nname=org.a.B\nruntime=org.a.Platform/x86_64/24.08\n")
            .File(app + "/abc/export/share/applications/org.a.B.desktop", "[Desktop Entry]\nName=Livre\n")
            .Link(runtime + "/active", "def").File(runtime + "/def/files/lib", new byte[900]);

        var flatpaks = LinuxPackageInventory.Read(root).Flatpaks;

        Assert.Equal(["org.a.B", "org.a.Platform"], flatpaks.Select(f => f.Id));
        Assert.Equal(("Livre", "org.a.Platform/x86_64/24.08", false), (flatpaks[0].Name, flatpaks[0].Runtime, flatpaks[0].IsRuntime));
        Assert.True(flatpaks[0].Size > 700);
        Assert.True(flatpaks[1] is { IsRuntime: true, Size: 900 });
    }

    private static FakeLinuxRoot RpmRoot(string file, LinuxFamily family)
    {
        using var stream = new GZipStream(File.OpenRead(Path.Combine(AppContext.BaseDirectory, "TestData", "Linux", file + ".gz")), CompressionMode.Decompress);
        using var content = new MemoryStream();
        stream.CopyTo(content);
        var root = new FakeLinuxRoot().File("/usr/lib/sysimage/rpm/" + file, content.ToArray());
        return family == LinuxFamily.Suse ? root.File("/usr/bin/zypper") : root;
    }
}
