using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Packages;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.Linux.Packages;

/// <summary>Ce qu'un retrait emporte, et choix de paquets par motif.</summary>
public class LinuxPackageGraphTests
{
    /// <summary>« bureau » est un métapaquet qui demande « jeu » et « éditeur » ; « jeu » a besoin de « moteur », que « démo » demande aussi.</summary>
    private static readonly LinuxPackageGraph Graph = new(
    [
        Package("bureau", ["jeu", "editeur"], section: "metapackages"),
        Package("jeu", ["moteur"], isAutomatic: true, size: 10),
        Package("editeur", ["libtexte"], isAutomatic: true, size: 20),
        Package("libtexte", isAutomatic: true, size: 5),
        Package("moteur", isAutomatic: true, size: 100),
        Package("demo", ["moteur|autre"]),
        Package("autre", isAutomatic: true),
        Package("oublie", isAutomatic: true, size: 1),
        Package("base", isAutomatic: true, isEssential: true),
        Package("linux-image-6.8.0-31-generic", ["linux-modules-6.8.0-31-generic"], isAutomatic: true),
        Package("linux-modules-6.8.0-31-generic", isAutomatic: true, size: 1000),
    ]);

    [Fact]
    public void Dependents_leave_and_a_metapackage_leaves_its_content()
    {
        var effect = Graph.Effect(["jeu"]);

        Assert.Equal(["jeu"], effect.Asked);
        Assert.Equal(["bureau"], effect.Dependents);
        Assert.Empty(effect.Unused);
        Assert.Equal(10, effect.Size);
    }

    [Fact]
    public void A_metapackage_removed_by_name_takes_what_only_it_asked()
    {
        var effect = Graph.Effect(["bureau"]);

        Assert.Equal(["editeur", "jeu", "libtexte"], effect.Unused);
        Assert.Equal(35, effect.Size);
        Assert.Empty(Graph.Effect(["bureau"], removeUnused: false).Unused);
    }

    [Fact]
    public void Alternatives_and_kept_packages_stay()
    {
        Assert.Equal(["bureau", "jeu"], Graph.Effect(["moteur"]).Dependents);
        Assert.Contains("demo", Graph.Effect(["moteur", "autre"]).Dependents);

        var kept = Graph.Effect(["moteur"], keep: ["jeu"]);
        Assert.Equal(["moteur"], kept.Alone);
        Assert.Empty(kept.Asked);
        Assert.Empty(kept.Dependents);
    }

    [Fact]
    public void A_package_removed_alone_takes_nothing()
    {
        var effect = Graph.Effect(["moteur"], alone: ["moteur", "absent"]);

        Assert.Equal(["moteur"], effect.All);
        Assert.Equal(100, effect.Size);
    }

    [Fact]
    public void Kernels_essential_packages_and_old_orphans_are_never_counted_as_unused() =>
        Assert.DoesNotContain(Graph.Effect(["bureau", "demo"]).Unused, p => p is "base" or "oublie" || p.StartsWith("linux-", StringComparison.Ordinal));

    [Fact]
    public void Base_packages_never_become_unused()
    {
        var graph = new LinuxPackageGraph([Package("dnf", ["bash", "librepo"], isAutomatic: false), Package("bash", ["readline"], isAutomatic: true), Package("readline", isAutomatic: true), Package("librepo", isAutomatic: true)]);

        Assert.Equal(["librepo"], graph.Effect(["dnf"]).Unused);
        Assert.Equal(["dnf"], graph.Effect(["bash"]).Dependents);
    }

    [Fact]
    public void Lines_are_applied_in_order()
    {
        Assert.Equal(["linux-image-6.8.0-31-generic"], Graph.Choose(["linux-*", "!linux-modules-*"]));
        Assert.Equal(["bureau"], Graph.Choose(["section:metapackages"]));
        Assert.Contains("linux-modules-6.8.0-31-generic", Graph.Choose(["!linux-modules-*", "linux-*"]));
    }

    [Theory]
    [InlineData("gcc-[0-9]*", "gcc-14", true)]
    [InlineData("gcc-[0-9]*", "gcc-base", false)]
    [InlineData("vlc", "VLC", false)]
    [InlineData("lib?", "liba", true)]
    [InlineData("a.b+c", "a.b+c", true)]
    [InlineData("a.b", "axb", false)]
    [InlineData("hunspell-{l}", "hunspell-de", true)]
    [InlineData("hunspell-{l}", "hunspell-de-at", true)]
    [InlineData("hunspell-{l}", "hunspell-fr", false)]
    [InlineData("hunspell-{l}", "hunspell-en-us", false)]
    [InlineData("hunspell-{l}", "hunspell-tools", false)]
    [InlineData("glibc-langpack-{l}", "glibc-langpack-ast", true)]
    public void Patterns(string pattern, string name, bool expected) => Assert.Equal(expected, new LinuxPackagePattern(pattern, ["fr_FR.UTF-8"]).Matches(name));

    [Fact]
    public void A_request_gathers_groups_and_lines()
    {
        var options = new LinuxOptions();
        options.Packages.RemoveGroups.AddRange(["snapd", "telnet-ftp", "ubuntu-pro", "inconnu"]);
        options.Packages.Remove.AddRange([" vlc ", "", "!vlc-data"]);
        options.Packages.ExcludeFiles.AddRange(["/usr/share/doc", "!/usr/share/doc/*/copyright"]);
        options.Packages.Languages.Add("fr");

        var debian = LinuxRemovalRequest.Of(options, LinuxFamily.Debian, "ubuntu", "amd64");

        Assert.Equal(["snapd", "telnet-ftp", "ubuntu-pro"], debian.Groups.Select(g => g.Id));
        Assert.Equal(["vlc", "!vlc-data"], debian.Lines);
        Assert.Equal(["/usr/share/doc"], debian.Exclude);
        Assert.Equal(["/usr/share/doc/*/copyright"], debian.Include);
        Assert.Equal(["fr"], debian.Languages);
        Assert.True(debian.RemovesSnapd);
        Assert.Contains("snapd", debian.Block);
        Assert.False(debian.ReachesBase);
        Assert.Equal(["snapd", "telnet-ftp"], LinuxRemovalRequest.Of(options, LinuxFamily.Arch, "arch", "amd64").Groups.Select(g => g.Id));
    }

    private static LinuxPackage Package(string name, string[]? depends = null, bool isAutomatic = false, bool isEssential = false, long size = 0, string section = "") => new()
    {
        Name = name,
        Section = section,
        Size = size,
        IsAutomatic = isAutomatic,
        IsEssential = isEssential,
        Depends = (depends ?? []).Select(d => (IReadOnlyList<string>)d.Split('|')).ToList(),
    };
}

/// <summary>Place des fichiers refusés.</summary>
public class LinuxFileSizesTests
{
    [Fact]
    public void Files_are_counted_once_without_exceptions_and_kept_languages()
    {
        var root = new FakeLinuxRoot()
            .File("/usr/share/doc/a/copyright", "12345").File("/usr/share/doc/a/README", "123").File("/usr/share/doc/b/NEWS", "1")
            .File("/usr/share/locale/fr/LC_MESSAGES/a.mo", "1234567").File("/usr/share/locale/de/LC_MESSAGES/a.mo", "12").File("/usr/share/locale/en/LC_MESSAGES/a.mo", "123")
            .Link("/usr/share/doc/lien", "a");

        Assert.Equal(4, LinuxFileSizes.Measure(root, ["/usr/share/doc", "/usr/share/doc/a"], ["/usr/share/doc/*/copyright"]));
        Assert.Equal(2, LinuxFileSizes.Measure(root, ["/usr/share/locale/{l}/LC_MESSAGES"], languages: ["fr_FR"]));
        Assert.Equal(0, LinuxFileSizes.Measure(root, ["/absent", "/usr/*/absent"]));
    }
}
