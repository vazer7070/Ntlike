using Ntlike.App.Services.Downloads;
using Ntlike.Core.Downloads.Linux;

namespace Ntlike.App.Tests.Infrastructure;

/// <summary>Listes de distributions simulées : aucun accès au réseau.</summary>
public sealed class FakeLinuxCatalogs : ILinuxCatalogs
{
    public static readonly LinuxDownloadSystem Ubuntu = new("ubuntu", "Ubuntu", "https://ubuntu.com/download", true);
    public static readonly LinuxDownloadSystem Debian = new("debian", "Debian", "https://www.debian.org/distrib/", true);
    public static readonly LinuxDownloadSystem RedHat = new("rhel", "Red Hat Enterprise Linux", "https://access.redhat.com/downloads/content/rhel", false);

    private static readonly DateTimeOffset ReadDate = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    public IReadOnlyList<LinuxDownloadSystem> Systems { get; } = [Ubuntu, Debian, RedHat];

    /// <summary>Versions d'Ubuntu.</summary>
    public List<LinuxDownloadVersion> Versions { get; } =
    [
        new("26.10", "26.10") { EndOfSupport = new DateOnly(2097, 7, 9) },
        new("26.04", "26.04 LTS") { IsLongTerm = true, EndOfSupport = new DateOnly(2099, 5, 29) },
        new("4.10", "4.10") { EndOfSupport = new DateOnly(2006, 4, 30) },
    ];

    /// <summary>Fichiers d'Ubuntu.</summary>
    public List<LinuxDownload> Files { get; } =
    [
        File("26.04", "26.04 LTS", "Bureau", "amd64", "ubuntu-26.04.1-desktop-amd64.iso", 6_442_450_944),
        File("26.04", "26.04 LTS", "Bureau", "amd64", "ubuntu-26.04-desktop-amd64.iso", 6_549_825_126),
        File("26.04", "26.04 LTS", "Serveur", "amd64", "ubuntu-26.04.1-live-server-amd64.iso", 2_899_102_924),
        File("26.04", "26.04 LTS", "Bureau", "arm64", "ubuntu-26.04.1-desktop-arm64.iso", 4_187_593_113),
        File("26.04", "26.04 LTS", "Démarrage réseau", "riscv64", "ubuntu-26.04.1-netboot-riscv64.tar.gz", 95_000_000) with { Checksum = null },
        File("26.10", "26.10", "Serveur", "amd64", "ubuntu-26.10-live-server-amd64.iso", 3_000_000_000),
        File("4.10", "4.10", "Installeur texte", "i386", "warty-release-install-i386.iso", 548_405_248) with { Checksum = new string('1', 32) },
    ];

    /// <summary>Sites muets.</summary>
    public List<string> Errors { get; } = [];

    /// <summary>Lectures demandées, « + » pour une relecture chez l'éditeur.</summary>
    public List<string> Reads { get; } = [];

    /// <summary>Exécuté à chaque lecture (attente, panne).</summary>
    public Func<CancellationToken, Task> Before { get; set; } = static _ => Task.CompletedTask;

    public static LinuxDownload File(string version, string versionName, string edition, string? architecture, string name, long size) => new()
    {
        System = "ubuntu", SystemName = "Ubuntu", Version = version, VersionName = versionName, Edition = edition, Architecture = architecture, FileName = name,
        Address = "https://releases.ubuntu.com/x/" + name, Page = Ubuntu.Page, ApproximateSize = size, Checksum = new string('a', 64),
    };

    public async Task<LinuxVersionList> GetVersionsAsync(string system, bool refresh, CancellationToken cancellationToken)
    {
        Reads.Add(system + (refresh ? "+" : string.Empty));
        await Before(cancellationToken);
        return new LinuxVersionList(Systems.Single(s => s.Id == system), system == Ubuntu.Id ? [.. Versions] : [], ReadDate, [.. Errors]);
    }

    public async Task<LinuxFileList> GetFilesAsync(string system, string version, bool refresh, CancellationToken cancellationToken)
    {
        Reads.Add($"{system} {version}{(refresh ? "+" : string.Empty)}");
        await Before(cancellationToken);
        var files = Files.Where(f => f.System == system && f.Version == version).ToList();
        return new LinuxFileList(Versions.Single(v => v.Version == version), files, ReadDate, [.. Errors]) { Default = files.FirstOrDefault() };
    }

    public Func<LinuxDownload, LinuxDownload> Resolve { get; set; } = static f => f with { Size = f.ApproximateSize };

    public async Task<LinuxDownload> ResolveAsync(LinuxDownload file, CancellationToken cancellationToken)
    {
        await Before(cancellationToken);
        return Resolve(file);
    }
}
