using System.Text.RegularExpressions;
using Ntlike.Core.Catalog;
using Ntlike.Core.Catalog.Linux;
using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Packages;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Linux.Packages;

/// <summary>Groupes, avertissements et dépôts d'éditeurs du catalogue Linux.</summary>
public partial class LinuxPackageCatalogTests
{
    private static readonly string[] Distributions = ["debian", "ubuntu", "fedora", "rhel", "suse", "arch"];

    private static readonly LinuxPackageCatalog Catalog = LinuxPackageCatalog.Default;

    public static TheoryData<LinuxFamily, string, string> Images => new()
    {
        { LinuxFamily.Debian, "ubuntu", "amd64" },
        { LinuxFamily.Debian, "debian", "amd64" },
        { LinuxFamily.Debian, "ubuntu", "arm64" },
        { LinuxFamily.RedHat, "fedora", "amd64" },
        { LinuxFamily.RedHat, "almalinux", "amd64" },
        { LinuxFamily.Suse, "opensuse-leap", "amd64" },
        { LinuxFamily.Arch, "arch", "amd64" },
    };

    [Fact]
    public void Entries_are_complete_and_unique()
    {
        IReadOnlyList<CatalogEntry>[] lists = [Catalog.RemovalGroups, Catalog.InstallGroups, Catalog.Warnings, Catalog.Repositories];

        Assert.All(lists, list =>
        {
            Assert.NotEmpty(list);
            Assert.Equal(list.Count, list.Select(e => e.Id).Distinct().Count());
            Assert.All(list, e =>
            {
                Assert.Matches("^[a-z0-9]+(-[a-z0-9]+)*$", e.Id);
                Assert.InRange(e.Name.Length, 3, 60);
                Assert.False(string.IsNullOrWhiteSpace(e.Source), e.Id);
            });
        });
        Assert.All(Catalog.RemovalGroups.Concat<CatalogEntry>(Catalog.InstallGroups), g => Assert.False(string.IsNullOrWhiteSpace(g.Category), g.Id));
        Assert.All(Catalog.Warnings, w => Assert.False(string.IsNullOrWhiteSpace(w.Notes), w.Id));
    }

    [Fact]
    public void Lists_name_known_distributions() =>
        Assert.Empty(Catalog.RemovalGroups.Select(g => g.Packages).Concat(Catalog.InstallGroups.SelectMany(g => new[] { g.Packages, g.Full, g.Services }))
            .Concat(Catalog.Warnings.Select(w => w.Packages)).SelectMany(n => n.Keys).Except(Distributions));

    /// <summary>Tout le catalogue, dans un preset : la vérification n'y trouve aucune erreur, quelle que soit l'image.</summary>
    [Theory]
    [MemberData(nameof(Images))]
    public void Everything_is_accepted_in_a_preset(LinuxFamily family, string distribution, string architecture)
    {
        var preset = new Preset { Name = "Catalogue", System = PresetSystem.Linux };
        var options = preset.Linux;
        options.Packages.RemoveGroups.AddRange(Catalog.RemovalGroups.Select(g => g.Id));
        options.Packages.InstallGroups.AddRange(Catalog.InstallGroups.Select(g => g.Full.Count > 0 ? g.Id + ":full" : g.Id));
        options.Packages.Remove.AddRange(Catalog.RemovalGroups.SelectMany(g => g.Patterns(family, distribution)));
        options.Packages.Block.AddRange(Catalog.RemovalGroups.SelectMany(g => g.Block));
        options.Packages.Install.AddRange(Catalog.InstallGroups.SelectMany(g => g.Packages.For(family, distribution).Concat(g.Full.For(family, distribution))));
        options.Packages.ExcludeFiles.AddRange(Catalog.RemovalGroups.SelectMany(g => g.Exclude.Concat(g.Include).Concat(g.Files)));
        options.Snaps.Remove.AddRange(Catalog.RemovalGroups.SelectMany(g => g.Snaps));
        options.Flatpaks.Remove.AddRange(Catalog.RemovalGroups.SelectMany(g => g.Flatpaks));
        options.Repositories.Add.AddRange(Catalog.Repositories.Select(r => r.Create(family)).OfType<LinuxRepository>());
        options.Flatpaks.Remotes.AddRange(Catalog.Repositories.Where(r => r.Flatpak is not null).Select(r => new LinuxFlatpakRemote { Name = r.Id, Url = r.Flatpak! }));

        var image = new LinuxImageInfo { Kind = LinuxImageKind.Casper, Family = family, Distribution = distribution, Architecture = architecture };
        var issues = PresetValidator.Validate(preset, new PresetValidationContext { LinuxImage = image });

        Assert.DoesNotContain(issues, i => i.Severity == IssueSeverity.Error);
    }

    [Fact]
    public void Vendor_repositories_name_their_key()
    {
        const string Print = "^([0-9A-F]{40}|[0-9A-F]{64})(,([0-9A-F]{40}|[0-9A-F]{64}))*$";
        var sources = Catalog.Repositories.SelectMany(r => new[] { r.Deb, r.Rpm, r.Pacman }.OfType<LinuxVendorSource>().Select(s => (r.Id, Source: s))).ToList();

        Assert.All(sources, s =>
        {
            Assert.StartsWith("https://", s.Source.Url);
            Assert.True(s.Source.Key is null || s.Source.Key.StartsWith("https://", StringComparison.Ordinal), s.Id);
            Assert.True(s.Source.Fingerprint is null || Regex.IsMatch(s.Source.Fingerprint, Print), s.Id);
            Assert.All(s.Source.Variants, v =>
            {
                Assert.NotEmpty(v.Systems);
                Assert.True(v.Key is null == v.Fingerprint is null, s.Id);
                Assert.True(v.Fingerprint is null || Regex.IsMatch(v.Fingerprint, Print), s.Id);
            });
        });

        // Une clé nommée sans empreinte est acceptée telle quelle : le catalogue n'en propose aucune pour les paquets deb.
        Assert.DoesNotContain(Catalog.Repositories, r => r.Deb is { Key: not null, Fingerprint: null });
    }

    [Theory]
    [InlineData("microsoft-prod", LinuxFamily.Debian, "ubuntu", "24.04.4", "BC528686B50D79E339D3721CEB3E94ADBE1229CF", "https://packages.microsoft.com/{id}/{version}/prod")]
    [InlineData("microsoft-prod", LinuxFamily.Debian, "linuxmint", "22.2", "BC528686B50D79E339D3721CEB3E94ADBE1229CF", "https://packages.microsoft.com/{id}/{version}/prod")]
    [InlineData("microsoft-prod", LinuxFamily.Debian, "ubuntu", "26.04", "AA86F75E427A19DD33346403EE4D7792F748182B", "https://packages.microsoft.com/{id}/{version}/prod")]
    [InlineData("microsoft-prod", LinuxFamily.RedHat, "rocky", "9.6", "BC528686B50D79E339D3721CEB3E94ADBE1229CF", "https://packages.microsoft.com/{id}/{version}/prod/")]
    [InlineData("microsoft-prod", LinuxFamily.Suse, "opensuse-tumbleweed", "20261221", "AA86F75E427A19DD33346403EE4D7792F748182B", "https://packages.microsoft.com/opensuse/16/prod/")]
    [InlineData("hashicorp", LinuxFamily.RedHat, "almalinux", "10.1", null, "https://rpm.releases.hashicorp.com/RHEL/hashicorp.repo")]
    [InlineData("hashicorp", LinuxFamily.RedHat, "fedora", "44", null, "https://rpm.releases.hashicorp.com/{id}/hashicorp.repo")]
    public void Vendor_repository_follows_the_system(string id, LinuxFamily family, string distribution, string version, string? fingerprint, string url)
    {
        var vendor = Catalog.Repository(id)!;
        var repository = vendor.Create(family, distribution, version)!;

        Assert.True(vendor.AppliesTo(family, distribution, version));
        Assert.Equal(url, repository.Url);
        Assert.Equal(fingerprint, repository.Fingerprint);
    }

    [Theory]
    [InlineData("microsoft-azure-cli", LinuxFamily.Debian, "debian", "13", false)]
    [InlineData("microsoft-azure-cli", LinuxFamily.Debian, "debian", "12.9", true)]
    [InlineData("microsoft-azure-cli", LinuxFamily.Debian, "linuxmint", "22", true)]
    [InlineData("microsoft-azure-cli", LinuxFamily.Debian, "debian", null, true)]
    [InlineData("microsoft-code", LinuxFamily.RedHat, "almalinux", "10.1", false)]
    [InlineData("epel", LinuxFamily.RedHat, "fedora", "44", false)]
    [InlineData("epel", LinuxFamily.RedHat, "almalinux", "10", true)]
    [InlineData("php-sury", LinuxFamily.Debian, "ubuntu", "26.04", false)]
    [InlineData("sublime", LinuxFamily.Arch, "arch", null, true)]
    [InlineData("docker", LinuxFamily.Arch, "arch", null, false)]
    public void Vendor_repository_is_offered_where_it_exists(string id, LinuxFamily family, string distribution, string? version, bool expected) =>
        Assert.Equal(expected, Catalog.Repository(id)!.AppliesTo(family, distribution, version));

    [Theory]
    [InlineData("systemd", true)]
    [InlineData("linux-image-*", true)]
    [InlineData("section:libs", false)]
    [InlineData("vlc", false)]
    public void Dangerous_removals_are_recognised(string line, bool expected) =>
        Assert.Equal(expected, LinuxPackageModule.Dangers(line, LinuxFamily.Debian, "ubuntu").Any());

    /// <summary>Un groupe sans risque ne touche ni aux bibliothèques communes ni aux bureaux, dans aucune famille.</summary>
    [Fact]
    public void Safe_removals_never_reach_the_base()
    {
        string[] names =
        [
            "pixman", "libpixman-1-0", "cairo", "libcairo2", "gtk3", "libgtk-3-0t64", "gtk4", "libgtk-4-1", "qt6-qtbase", "libqt6core6t64", "libQt6Core6", "qt6-base", "glib2", "glib2-tools",
            "libglib2.0-0t64", "libglib-2_0-0", "mesa", "mesa-dri-drivers", "Mesa", "libgl1-mesa-dri", "libgbm1", "systemd", "libsystemd0", "bash", "coreutils", "util-linux", "glibc", "libc6",
            "filesystem", "base-files", "python3", "python3-minimal", "python", "perl", "perl-base", "openssl", "libssl3t64", "openssl-libs", "dbus", "dbus-broker", "polkit", "NetworkManager",
            "network-manager", "networkmanager", "NetworkManager-libnm", "libnm0", "gnome-shell", "gnome-session", "gdm", "gdm3", "mutter", "nautilus", "plasma-desktop", "plasma-workspace",
            "plasma6-desktop", "kwin", "sddm", "cinnamon", "xfce4-session", "xorg-x11-server", "xorg-x11-server-Xorg", "xserver-xorg-core", "xorg-server", "xwayland", "pipewire", "wireplumber",
            "harfbuzz", "pango", "libpango-1.0-0", "gstreamer1", "fontconfig", "pixz", "apt", "dpkg", "dnf", "dnf5", "rpm", "zypper", "pacman", "sudo", "openssh-server", "grub2-common", "dracut",
            "initramfs-tools", "mkinitcpio",
        ];
        var reached = Catalog.RemovalGroups.Where(g => g.Risk == RiskLevel.Safe)
            .SelectMany(g => g.Packages.SelectMany(p => p.Value).Distinct(), (g, line) => (g.Id, Line: line, Pattern: new LinuxPackagePattern(line)))
            .SelectMany(p => names.Where(p.Pattern.Matches), (p, name) => $"{p.Id} : {p.Line} -> {name}");

        Assert.Empty(reached);
    }

    [Fact]
    public void Shell_and_catalogue_know_the_same_base_packages()
    {
        var text = BasePackages().Match(Ntlike.Core.Linux.Hosts.LinuxShell.Common()).Groups[1].Value;

        Assert.Equal(LinuxRemovalRequest.BasePackages, text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    [GeneratedRegex("NTL_BASE_PACKAGES='([^']*)'")]
    private static partial Regex BasePackages();
}
