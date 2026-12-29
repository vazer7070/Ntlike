using System.IO.Compression;
using System.Text;
using Ntlike.Core.Dism;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup.Embedding;
using Ntlike.Core.Reports;
using Ntlike.Core.Tests.Deployment.Fog;
using Ntlike.Core.Tests.Execution;
using Ntlike.Core.Tests.Platform;
using Ntlike.Core.Serialization;
using Ntlike.Core.Updates;

namespace Ntlike.Core.Tests.Updates;

/// <summary>Antivirus et applications intégrés à une image, fichiers gardés entre deux constructions : sur de vrais fichiers.</summary>
public sealed class DefenderTests : IDisposable
{
    private const string Data = @"ProgramData\Microsoft\Windows Defender";

    private readonly TempDirectory _directory = new();

    private string Mount => Path.Combine(_directory.FullName, "image");

    public void Dispose() => _directory.Dispose();

    [CabinetFact]
    public async Task AKit_ReplacesOnlyWhatIsOlder()
    {
        Image("4.18.24010.1", "1.400.1.0");
        var context = new RealContext();
        var action = new UpdateDefenderAction(Mount, ImageArchitecture.Amd64, Path.Combine(_directory.FullName, "temp")) { Kit = Kit("4.18.26100.4", "1.1.26100.4", "1.463.217.0") };

        await action.RunAsync(context, default);
        await action.RunAsync(context, default);

        Assert.Equal([ReportStatus.Added, ReportStatus.Info], context.Entries.Select(e => e.Status));
        Assert.Equal(new DefenderVersions(new Version(4, 18, 26100, 4), new Version(1, 1, 26100, 4), new Version(1, 463, 217, 0)), DefenderVersions.Read(Mount));
        Assert.Contains("définitions 1.400.1.0", context.Entries[0].Detail);
        Assert.True(File.Exists(At(Data + @"\Platform\4.18.26100.4-0\fr-FR\MpAsDesc.dll.mui")));
        Assert.True(File.Exists(At(Data + @"\Platform\4.18.26100.4-0\MsMpEng.exe")));
        Assert.False(File.Exists(At(Data + @"\Definition Updates\Updates\MpSigStub.exe")));
        Assert.False(Directory.Exists(action.Temporary));
    }

    [CabinetFact]
    public async Task ANewerImage_IsLeftAlone()
    {
        Image("4.18.27000.1", "1.500.0.0");
        var context = new RealContext();
        await new UpdateDefenderAction(Mount, ImageArchitecture.Amd64, Path.Combine(_directory.FullName, "temp")) { Kit = Kit("4.18.26100.4", "1.1.26100.4", "1.463.217.0") }.RunAsync(context, default);
        Assert.StartsWith("Déjà présent", Assert.Single(context.Entries).Detail);
        Assert.False(Directory.Exists(At(Data + @"\Platform")));
    }

    /// <summary>
    /// Dans une image montée, un fichier que personne n'a ouvert porte l'attribut d'un point d'analyse sans être un lien. Un lien
    /// symbolique porte le même ici.
    /// </summary>
    [NonWindowsFact]
    public void FilesNobodyHasOpened_AreReadAndCopied()
    {
        Image("4.18.24010.1", "1.400.1.0");
        foreach (var file in Directory.GetFiles(Mount, "*", SearchOption.AllDirectories))
        {
            var original = Path.Combine(_directory.FullName, Guid.NewGuid().ToString("N"));
            File.Move(file, original);
            File.CreateSymbolicLink(file, original);
        }

        var before = DefenderVersions.Read(Mount)!;
        Assert.Equal(new Version(1, 400, 1, 0), before.Definitions);

        var kit = Path.Combine(_directory.FullName, "kit");
        RealFiles.Write(kit, @"Platform\4.18.26100.4-0\MsMpEng.exe", RealFiles.Program("4.18.26100.4"));
        Assert.True(UpdateDefenderAction.Install(kit, new DefenderVersions(new Version(4, 18, 26100, 4), null, null), before, Mount));
        Assert.True(File.Exists(At(Data + @"\Platform\4.18.26100.4-0\fr-FR\MpAsDesc.dll.mui")));
    }

    [Fact]
    public async Task AnImageWithoutAntivirus_DownloadsNothing()
    {
        Directory.CreateDirectory(Mount);
        var context = new RealContext();
        await new UpdateDefenderAction(Mount, ImageArchitecture.Amd64, Path.Combine(_directory.FullName, "temp")).RunAsync(context, default);
        Assert.StartsWith("Absent de l'image", Assert.Single(context.Entries).Detail);
    }

    [Fact]
    public async Task AnotherArchive_IsRefused()
    {
        Image("4.18.24010.1", "1.400.1.0");
        var other = Path.Combine(_directory.FullName, "autre.zip");
        using (var archive = ZipFile.Open(other, ZipArchiveMode.Create))
        {
            archive.CreateEntry("lisez-moi.txt");
        }

        var context = new RealContext();
        await Assert.ThrowsAsync<InvalidDataException>(() => new UpdateDefenderAction(Mount, ImageArchitecture.Amd64, Path.Combine(_directory.FullName, "temp")) { Kit = other }.RunAsync(context, default));
        Assert.Equal(ReportStatus.Refused, Assert.Single(context.Entries).Status);
    }

    [Theory]
    [InlineData(ImageArchitecture.X86, "2144828", "x86")]
    [InlineData(ImageArchitecture.Amd64, "2144531", "x64")]
    [InlineData(ImageArchitecture.Arm64, "arch=arm", "arm64")]
    public void Addresses_AreThoseMicrosoftDocuments(ImageArchitecture architecture, string kit, string installer)
    {
        Assert.EndsWith(kit, DefenderPackages.KitAddress(architecture));
        Assert.Equal("https://go.microsoft.com/fwlink/?LinkID=121721&arch=" + installer, DefenderPackages.InstallerAddress(architecture));
    }

    [Fact]
    public async Task AnApplication_IsProvisionedWithItsDependencies()
    {
        var folder = Path.Combine(_directory.FullName, "winget", "terminal");
        RealFiles.Write(folder, "Terminal.msixbundle", "a"u8.ToArray());
        RealFiles.Write(folder, @"Dependencies\UI.Xaml.msix", "b"u8.ToArray());
        RealFiles.Write(folder, @"Dependencies\vcredist.exe", "c"u8.ToArray());
        EmbeddedInstaller Installer(string name, string kind, bool main) => new(name, kind, string.Empty, [0], [], null, null, main);
        await File.WriteAllTextAsync(
            Path.Combine(folder, Ntlike.Core.PostSetup.PostSetupPaths.EmbeddedPackageFileName),
            NtlikeJson.Serialize(new EmbeddedPackage(
                "Microsoft.WindowsTerminal", "1.23.0", [Installer(@"Dependencies\UI.Xaml.msix", "Msix", false), Installer(@"Dependencies\vcredist.exe", "Exe", false), Installer("Terminal.msixbundle", "Msix", true)])));
        await File.WriteAllTextAsync(folder + ".pret", "construction");
        var download = new SoftwareDownload { Index = 0, Name = "Terminal", Directory = folder, PackageId = "Microsoft.WindowsTerminal" };
        var runner = new FakeProcessRunner().On("/Add-ProvisionedAppxPackage", FakeProcessRunner.Ok(string.Empty));
        var context = new RealContext { Processes = runner };

        await new ProvisionComponentAction(download, @"C:\Mount", "/LogLevel:3") { BuildStamp = "construction" }.RunAsync(context, default);

        var arguments = Assert.Single(runner.Requests).Arguments;
        Assert.Contains("Terminal.msixbundle\"", arguments);
        Assert.Contains("/DependencyPackagePath:", arguments);
        Assert.DoesNotContain("vcredist", arguments);
        Assert.Contains("vcredist.exe s'installe sur le poste", Assert.Single(context.Warnings));
        Assert.Equal((ReportStatus.Added, "1.23.0"), (Assert.Single(context.Entries).Status, context.Entries[0].Detail));
    }

    [Fact]
    public void KeptFiles_AreMeasuredAndDeleted_OldOnesOnlyOnRequest()
    {
        var time = new ManualTimeProvider(DateTimeOffset.UtcNow);
        var cache = new PackageCache(Path.Combine(_directory.FullName, "cache"), time: time);
        var folder = _directory.Combine("Images", "Gardees");
        var old = RealFiles.Write(folder, $"poste-6-{new string('a', 32)}.wim", new byte[10]);
        RealFiles.Write(folder, $"poste-6-{new string('a', 32)}.inventaire.json", new byte[3]);
        var recent = RealFiles.Write(folder, $"poste-7-{new string('b', 32)}.wim", new byte[20]);
        var other = RealFiles.Write(folder, "sauvegarde.wim", new byte[30]);
        File.SetLastWriteTimeUtc(old, time.Now.UtcDateTime.AddDays(-40));
        var storage = new UpdateStorage(cache, time);

        Assert.Equal(new UpdateStorageSize(0, 0, 30), storage.Read(_directory.FullName));
        Assert.Equal(10, storage.Clear(_directory.FullName, TimeSpan.FromDays(30)).Images);
        Assert.False(File.Exists(old) || File.Exists(Path.ChangeExtension(old, ".inventaire.json")));
        Assert.True(File.Exists(recent));
        Assert.Equal(20, storage.Clear(_directory.FullName).Total);
        Assert.True(File.Exists(other));
    }

    private string At(string relative) => Path.Combine([Mount, .. relative.Split('\\')]);

    private void Image(string platform, string definitions)
    {
        RealFiles.Write(Mount, @"Program Files\Windows Defender\MsMpEng.exe", RealFiles.Program(platform));
        RealFiles.Write(Mount, @"Program Files\Windows Defender\fr-FR\MpAsDesc.dll.mui", RealFiles.Program(platform));
        RealFiles.Write(Mount, Data + @"\Definition Updates\Default\mpavbase.vdm", RealFiles.Program(definitions));
    }

    private string Kit(string platform, string engine, string definitions)
    {
        var cabinet = RealFiles.Cabinet(
            ("package-defender.xml", Encoding.UTF8.GetBytes($"<packageinfo><versions><engine>{engine}</engine><platform>{platform}</platform><signatures>{definitions}</signatures></versions></packageinfo>")),
            ($"Platform/{platform}-0/MsMpEng.exe", RealFiles.Program(platform)),
            ("Definition Updates/Updates/mpengine.dll", RealFiles.Program(engine)),
            ("Definition Updates/Updates/mpavdlta.vdm", RealFiles.Program(definitions)),
            ("Definition Updates/Updates/MpSigStub.exe", RealFiles.Program("1.1.0.0")));
        var path = Path.Combine(_directory.FullName, "defender-update-kit-x64.zip");
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        using var entry = archive.CreateEntry("defender-dism-x64.cab").Open();
        entry.Write(cabinet);
        return path;
    }
}
