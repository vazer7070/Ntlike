using Ntlike.Core.Linux.Identity;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.Linux.Identity;

public sealed class LinuxTimeZoneNamesTests
{
    /// <summary>Tout nom de tzdata, ancien ou non, devient un nom que l'installeur d'Ubuntu a dans sa liste.</summary>
    [Fact]
    public void Every_zone_has_a_name_the_installer_lists()
    {
        var listed = Names("subiquity-zones.txt").ToHashSet(StringComparer.Ordinal);
        var all = Names("agama-zones.txt").Concat(listed).ToList();
        Assert.InRange(all.Count, 1000, 1200);
        Assert.All(all, z => Assert.True(LinuxTimeZoneNames.IsKnown(z), z));
        Assert.All(all, z => Assert.Contains(LinuxTimeZoneNames.ForSubiquity(z, LinuxSamples.UbuntuServer() with { Version = "26.04.1" })!, listed));
        Assert.All(listed, z => Assert.Equal(z, LinuxTimeZoneNames.CurrentOf(z)));
        Assert.False(LinuxTimeZoneNames.IsKnown("Europe/Pariss"));

        static IEnumerable<string> Names(string file) =>
            File.ReadLines(Path.Combine(AppContext.BaseDirectory, "TestData", "Linux", "installers", file)).Where(l => l[0] != '#').Select(l => l.Split(' ')[0]);
    }

    [Theory]
    [InlineData("debian", "13", "US/Eastern", "America/New_York")]
    [InlineData("debian", "12.5", "US/Eastern", "US/Eastern")]
    [InlineData("linuxmint", "22.1", "Europe/Kiev", "Europe/Kyiv")]
    [InlineData("ubuntu", "20.04.1", "Europe/Kiev", "Europe/Kiev")]
    public void Old_name_is_kept_where_it_exists(string distribution, string version, string zone, string expected) =>
        Assert.Equal(expected, LinuxTimeZoneNames.ForPreseed(zone, LinuxSamples.DebianInstaller() with { Distribution = distribution, Version = version }));

    /// <summary>L'étape écrit le nom que le système a : l'actuel, ou l'ancien d'une image plus vieille.</summary>
    [Theory]
    [InlineData("US/Eastern", "America/New_York", "America/New_York", false)]
    [InlineData("Europe/Kyiv", "Europe/Kiev", "Europe/Kiev", false)]
    [InlineData("Europe/Kiev", "Europe/Kyiv", "Europe/Kyiv", false)]
    [InlineData("Europe/Pariss", "Europe/Paris", "Europe/Pariss", true)]
    public void Step_writes_a_zone_the_system_has(string zone, string present, string expected, bool isMissing)
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = new LinuxStepTrial().WithFile("/usr/share/zoneinfo/" + present).WithFile("/etc/timezone", "Etc/UTC\n");
        var text = trial.InRoot(string.Empty, "ntl_identity_time_zone " + string.Join(' ', LinuxTimeZoneNames.NamesOf(zone)), hasTarget: true);
        Assert.Equal(expected + "\n", trial.Read("/etc/timezone"));
        Assert.Equal("/usr/share/zoneinfo/" + expected, new FileInfo(trial.In("/etc/localtime")).LinkTarget);
        Assert.Equal(isMissing, text.Contains("Fuseau horaire absent", StringComparison.Ordinal));
    }
}
