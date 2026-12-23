using Ntlike.Core.Linux.Packages;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.Linux.Packages;

/// <summary>Dépôts lus dans les fichiers des quatre gestionnaires.</summary>
public class LinuxRepositoryInventoryTests
{
    [Fact]
    public void Apt_sources_in_both_formats()
    {
        var root = new FakeLinuxRoot()
            .File("/etc/apt/sources.list", "# deb cdrom:[Ubuntu 26.04]/ resolute main\ndeb [arch=amd64] http://archive.ubuntu.com/ubuntu/ noble main universe\ndeb http://archive.ubuntu.com/ubuntu noble-updates main\ndeb-src http://archive.ubuntu.com/ubuntu noble main\n# deb http://archive.canonical.com/ubuntu noble partner\n# voir deb.debian.org\n")
            .File("/etc/apt/sources.list.d/debian.sources", "# commentaire\nTypes: deb deb-src\nURIs: http://deb.debian.org/debian\nSuites: trixie trixie-updates\nComponents: main\n\nTypes: deb\nURIs: http://deb.debian.org/debian-security\nSuites: trixie-security\nComponents: main\nEnabled: no\n")
            .File("/etc/apt/sources.list.d/vscode.sources", "Types: deb\nURIs: https://packages.microsoft.com/repos/code\nSuites: stable\nComponents: main\n");

        var found = LinuxRepositoryInventory.Read(root);

        Assert.Equal(
            ["http://archive.ubuntu.com/ubuntu", "http://archive.canonical.com/ubuntu", "http://deb.debian.org/debian", "http://deb.debian.org/debian-security", "https://packages.microsoft.com/repos/code"],
            found.Select(r => r.Address));
        Assert.Equal([true, false, true, false, true], found.Select(r => r.IsEnabled));
        Assert.Equal(["noble", "noble-updates"], found[0].Suites);
        Assert.Equal(["main", "universe"], found[0].Components);
        Assert.Equal("http://deb.debian.org/debian/", found[2].Pattern);
        Assert.Equal(("vscode", "vscode"), (found[4].Id, found[4].Pattern));
        Assert.All(found, r => Assert.Same(r, Assert.Single(found, o => o.IsMatch(r.Pattern))));
        Assert.Equal(2, found.Count(r => r.IsMatch("debian")));
        Assert.True(found[4].IsMatch("*microsoft*"));
    }

    [Fact]
    public void Rpm_repositories_follow_the_overrides()
    {
        var root = new FakeLinuxRoot()
            .File("/etc/yum.repos.d/fedora.repo", "[fedora]\nname=Fedora $releasever\n#baseurl=http://download.example/pub\nmetalink=https://mirrors.fedoraproject.org/metalink?repo=fedora-$releasever\nenabled=1\n\n[fedora-source]\nname=Source\nbaseurl=https://a.example/source\nenabled=0\n")
            .File("/usr/share/dnf5/repos.d/extra.repo", "[extra]\nbaseurl=https://a.example/extra\n")
            .File("/etc/dnf/repos.override.d/99-ntlike.repo", "[extra]\nenabled=0\n");

        var found = LinuxRepositoryInventory.Read(root);

        Assert.Equal([("fedora", true), ("fedora-source", false), ("extra", false)], found.Select(r => (r.Id, r.IsEnabled)));
        Assert.StartsWith("https://mirrors.fedoraproject.org/", found[0].Address);
        Assert.True(found[1].IsMatch("fedora"));
        Assert.False(found[0].IsMatch("fedora-source"));
    }

    [Fact]
    public void Pacman_sections_in_comment_are_disabled()
    {
        var root = new FakeLinuxRoot().File("/etc/pacman.conf", "[options]\nHoldPkg = pacman\n\n[core]\nInclude = /etc/pacman.d/mirrorlist\n\n#[multilib]\n#Include = /etc/pacman.d/mirrorlist\n");

        var found = LinuxRepositoryInventory.Read(root);

        Assert.Equal([("core", true), ("multilib", false)], found.Select(r => (r.Id, r.IsEnabled)));
        Assert.Equal("/etc/pacman.d/mirrorlist", found[1].Address);
    }
}
