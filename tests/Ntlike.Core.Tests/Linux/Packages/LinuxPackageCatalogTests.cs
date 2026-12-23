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
    public void Vendor_keys_have_a_fingerprint()
    {
        var sources = Catalog.Repositories.SelectMany(r => new[] { r.Deb, r.Rpm, r.Pacman }.OfType<LinuxVendorSource>().Select(s => (r.Id, Source: s))).ToList();

        Assert.All(sources, s => Assert.True(s.Source.Url.StartsWith("https://", StringComparison.Ordinal), $"{s.Id} : {s.Source.Url}"));
        Assert.All(sources.Where(s => s.Source.Fingerprint is not null), s => Assert.Matches("^([0-9A-F]{40}|[0-9A-F]{64})$", s.Source.Fingerprint));
        Assert.All(sources.Where(s => s.Source.Key is not null), s => Assert.StartsWith("https://", s.Source.Key));
    }

    [Theory]
    [InlineData("systemd", true)]
    [InlineData("linux-image-*", true)]
    [InlineData("section:libs", false)]
    [InlineData("vlc", false)]
    public void Dangerous_removals_are_recognised(string line, bool expected) =>
        Assert.Equal(expected, LinuxPackageModule.Dangers(line, LinuxFamily.Debian, "ubuntu").Any());

    [Fact]
    public void Shell_and_catalogue_know_the_same_base_packages()
    {
        var text = BasePackages().Match(Ntlike.Core.Linux.Hosts.LinuxShell.Common()).Groups[1].Value;

        Assert.Equal(LinuxRemovalRequest.BasePackages, text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    [GeneratedRegex("NTL_BASE_PACKAGES='([^']*)'")]
    private static partial Regex BasePackages();
}
