using Ntlike.Core.Downloads;
using Ntlike.Core.Downloads.Linux;

namespace Ntlike.Core.Tests.Downloads.Linux;

public sealed class LinuxFileNamesTests
{
    [Theory]
    [InlineData("ubuntu-24.04.5-live-server-amd64.iso", ".iso", true)]
    [InlineData("noble-server-cloudimg-amd64.img", ".img", true)]
    [InlineData("ubuntu-24.04.5-preinstalled-server-arm64+raspi.img.xz", ".img.xz", true)]
    [InlineData("debian-13-generic-amd64.tar.xz", ".tar.xz", true)]
    [InlineData("ubuntu-server-cloudimg-amd64-azure.vhd.tar.gz", ".vhd.tar.gz", true)]
    [InlineData("ubuntu-24.04.5-wsl-amd64.WSL", ".wsl", true)]
    [InlineData("Fedora-Cloud-Base.x86_64-44.qcow2", ".qcow2", true)]
    [InlineData("appliance.ova", ".ova", true)]
    [InlineData("ubuntu-24.04.manifest", ".manifest", false)]
    [InlineData("initrd.gz", ".gz", false)]
    [InlineData("SHA256SUMS", "", false)]
    [InlineData("ubuntu-24.04.5-live-server-amd64.iso.zsync", ".zsync", false)]
    public void Extension_keeps_the_content_before_the_compression(string name, string extension, bool isImage)
    {
        Assert.Equal(extension, LinuxFileNames.ExtensionOf(name));
        Assert.Equal(isImage, LinuxFileNames.IsImage(name));
    }

    [Theory]
    [InlineData("ubuntu-24.04-desktop-amd64.iso", "amd64")]
    [InlineData("Fedora-Workstation-Live-44-1.7.x86_64.iso", "amd64")]
    [InlineData("AlmaLinux-10.1-x86_64_v2-dvd.iso", "amd64")]
    [InlineData("noble-server-cloudimg-amd64v3.img", "amd64v3")]
    [InlineData("ubuntu-24.04.5-live-server-arm64+largemem.iso", "arm64")]
    [InlineData("Rocky-10.1-aarch64-dvd1.iso", "arm64")]
    [InlineData("linuxmint-22.2-cinnamon-64bit.iso", "amd64")]
    [InlineData("alpine-standard-3.23.2-x86.iso", "i386")]
    [InlineData("ubuntu-6.06-desktop-powerpc.iso", "powerpc")]
    [InlineData("ubuntu-8.10-mid-lpia.img", "lpia")]
    [InlineData("proxmox-ve_9.1-1.iso", null)]
    public void Architecture_has_the_names_of_debian(string name, string? expected) => Assert.Equal(expected, LinuxFileNames.ArchitectureIn(name));

    [Theory]
    [InlineData("24.04.10", "24.04.9")]
    [InlineData("26.04", "9.10")]
    [InlineData("13.3.0", "13.3.0-rc1")]
    [InlineData("4.0_r9", "4.0_r2")]
    [InlineData("3.23.2", "3.23")]
    [InlineData("ubuntu-24.04-desktop", "ubuntu-24.04-beta-desktop")]
    public void Numbers_are_compared_as_numbers_and_previews_come_before(string later, string earlier)
    {
        Assert.True(LinuxFileNames.Compare(later, earlier) > 0);
        Assert.True(LinuxFileNames.Compare(earlier, later) < 0);
        Assert.Equal(0, LinuxFileNames.Compare(later, later));
    }

    [Theory]
    [InlineData("ubuntu-26.04.1-live-server-arm64+largemem.iso", "26.04.1")]
    [InlineData("debian-13.3.0-amd64-DVD-2.iso", "13.3.0")]
    [InlineData("Rocky-10.1-x86_64-dvd1.iso", "10.1")]
    [InlineData("ubuntu-26.04-server-cloudimg-amd64v3.img", "26.04")]
    [InlineData("Fedora-Workstation-Live-44-1.7.x86_64.iso", "44.1.7")]
    public void Numbers_of_a_name_say_its_version(string name, string expected) => Assert.Equal(expected, LinuxFileNames.NumbersOf(name));

    [Theory]
    [InlineData("live-server", true)]
    [InlineData("Serveur-ARM64", true)]
    [InlineData("server aarch64", true)]
    [InlineData("preinstallé", true)]
    [InlineData("ubuntu-26.04.1-live-server-arm64.iso", true)]
    [InlineData("serveur-amd64", false)]
    [InlineData("desk", false)]
    [InlineData("desktop arm64", false)]
    [InlineData("x64", false)]
    public void Part_of_an_identifier_matches_a_file(string text, bool expected) => Assert.Equal(expected, new LinuxDownload
    {
        System = "ubuntu", SystemName = "Ubuntu", Version = "26.04", VersionName = "26.04 LTS", Edition = "Serveur préinstallé", Architecture = "arm64",
        FileName = "ubuntu-26.04.1-live-server-arm64.iso", Address = "https://example.org/x.iso",
    }.Matches(text));

    [Fact]
    public void Content_gives_an_extension()
    {
        using var sandbox = new DownloadSandbox();
        var tar = new byte[1024];
        "ustar"u8.CopyTo(tar.AsSpan(257));
        var disk = new byte[1024];
        (disk[510], disk[511]) = (0x55, 0xAA);
        (byte[] Content, string? Expected)[] cases =
        [
            ([0x51, 0x46, 0x49, 0xFB, 0, 0, 0, 3], ".qcow2"), ("hsqs...."u8.ToArray(), ".squashfs"), ("KDMV...."u8.ToArray(), ".vmdk"),
            ([0xFD, 0x37, 0x7A, 0x58, 0x5A, 0], ".tar.xz"), ([0x1F, 0x8B, 8], ".tar.gz"), (tar, ".tar"), (disk, ".img"),
            ("<!DOCTYPE html>"u8.ToArray(), null), ([], null),
        ];
        foreach (var (content, expected) in cases)
        {
            var path = sandbox.At("fichier");
            File.WriteAllBytes(path, content);
            Assert.Equal(expected, LinuxFileNames.ExtensionOfContent(path));
        }
    }

    [Theory]
    [InlineData(32, "MD5")]
    [InlineData(40, "SHA-1")]
    [InlineData(64, "SHA-256")]
    [InlineData(96, "SHA-384")]
    [InlineData(128, "SHA-512")]
    public void Length_gives_the_algorithm(int length, string name) => Assert.Equal(name, FileChecksum.NameOf(new string('a', length)));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("abcd")]
    [InlineData("zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz")]
    public void Other_texts_are_not_checksums(string? text) => Assert.Null(FileChecksum.AlgorithmOf(text));
}
