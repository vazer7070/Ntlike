using System.Text;
using Ntlike.App.Services.PostSetup;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;

namespace Ntlike.App.Tests.ViewModels.PostSetup;

public class InstallerAnalyzerTests
{
    private const string Folder = @"D:\Logiciels\";

    private readonly PostSetupHost _host = new();

    private InstallerAnalyzer Analyzer => _host.Host.Get<InstallerAnalyzer>();

    [Theory]
    [InlineData("a.msi", SoftwareKind.Msi)]
    [InlineData("a.EXE", SoftwareKind.Exe)]
    [InlineData("a.msixbundle", SoftwareKind.Msix)]
    [InlineData("a.appx", SoftwareKind.Msix)]
    [InlineData("a.ps1", SoftwareKind.PowerShell)]
    [InlineData("a.cmd", SoftwareKind.Command)]
    [InlineData("a.bat", SoftwareKind.Command)]
    public void KindFollowsTheExtension(string file, SoftwareKind expected) => Assert.Equal(expected, InstallerAnalyzer.KindOf(file));

    [Theory]
    [InlineData("Inno Setup Setup Data (6.2.0)", "Inno Setup", "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART")]
    [InlineData("Nullsoft.NSIS.exehead", "NSIS", "/S")]
    [InlineData(".wixburn8", "WiX Burn", "/quiet /norestart")]
    [InlineData("Advanced Installer", "Advanced Installer", "/exenoui /qn /norestart")]
    [InlineData("InstallShield Setup", "InstallShield", "/s /v\"/qn /norestart\"")]
    [InlineData("rien de connu", null, null)]
    public void SilentArgumentsComeFromTheTechnology(string marker, string? technology, string? arguments)
    {
        _host.Inputs.AddBytes(Folder + "outil.exe", Exe(marker));

        var info = Analyzer.Analyze(Folder + "outil.exe", Folder + "outil.exe");

        Assert.Equal(technology, info.Technology);
        Assert.Equal(arguments, info.Arguments);
        Assert.Equal("outil", info.Name);
    }

    [Fact]
    public void VersionResourceGivesNameAndVersion()
    {
        var resource = Encoding.Unicode.GetBytes("ProductName\0\0Outil Contoso\0\0ProductVersion\03.1.4\0");
        _host.Inputs.AddBytes(Folder + "setup.exe", [.. Exe("Nullsoft"), .. resource]);

        var info = Analyzer.Analyze(Folder + "setup.exe", Folder + "setup.exe");

        Assert.Equal("Outil Contoso", info.Name);
        Assert.Equal("3.1.4", info.Version);
    }

    [Theory]
    [InlineData("7z2408-x64.exe", "7-zip")]
    [InlineData("Git-2.47.1-64-bit.exe", "git")]
    [InlineData("vlc-3.0.21-win64.exe", "vlc")]
    [InlineData("Firefox Setup 133.0.exe", "firefox")]
    [InlineData("AcroRdrDCx642400520320_MUI.exe", "adobe-acrobat-reader")]
    public void KnownInstallersUseTheCatalog(string file, string catalogId)
    {
        var info = InstallerAnalyzer.FromName("https://exemple.fr/" + Uri.EscapeDataString(file) + "?v=1");

        Assert.Equal(catalogId, info.CatalogId);
        Assert.False(string.IsNullOrWhiteSpace(info.Arguments));
    }

    [Fact]
    public void MsiPropertiesAreRead()
    {
        // Paquet produit par un compilateur WiX, avec un nom accentué.
        var bytes = File.ReadAllBytes(Path.Combine(RepositoryPaths.Root, "tests", "Ntlike.App.Tests", "ViewModels", "PostSetup", "Data", "contoso.msi"));
        _host.Inputs.AddBytes(Folder + "x.msi", bytes);

        var info = Analyzer.Analyze(Folder + "x.msi", Folder + "x.msi");

        Assert.Equal("Contoso Inventaire", info.Name);
        Assert.Equal("2.5.1", info.Version);
        Assert.Equal("{4C1F2A70-6C2B-4E7F-9C55-0C1B4E5D7A10}", info.ProductCode);
        Assert.Null(info.Arguments);
        Assert.False(info.IsPerUser);
        Assert.Equal("Société Contoso", MsiDatabase.Read(new MemoryStream(bytes)).Properties["Manufacturer"]);
    }

    [Fact]
    public void DamagedMsiKeepsTheFileName()
    {
        var bytes = File.ReadAllBytes(Path.Combine(RepositoryPaths.Root, "tests", "Ntlike.App.Tests", "ViewModels", "PostSetup", "Data", "contoso.msi"));
        for (var length = 0; length < bytes.Length; length += 97)
        {
            Assert.NotNull(MsiDatabase.Read(new MemoryStream(bytes[..length])));
        }

        // Octets altérés un à un dans l'en-tête et le répertoire : jamais d'exception ni de boucle sans fin.
        for (var i = 0; i < bytes.Length; i += 13)
        {
            var copy = (byte[])bytes.Clone();
            copy[i] ^= 0xFF;
            Assert.NotNull(MsiDatabase.Read(new MemoryStream(copy)));
        }

        _host.Inputs.AddBytes(Folder + "x.msi", bytes[..600]);
        Assert.Equal("x", Analyzer.Analyze(Folder + "x.msi", Folder + "x.msi").Name);
    }

    [Fact]
    public void UnreadableFileKeepsItsName()
    {
        _host.ReadFailure = new UnauthorizedAccessException("Accès refusé.");

        var info = Analyzer.Analyze(Folder + "outil.exe", Folder + "outil.exe");

        Assert.Equal(SoftwareKind.Exe, info.Kind);
        Assert.Equal("outil", info.Name);
    }

    [Fact]
    public void FolderGivesEachInstallerAndKeepsASetupWithItsFiles()
    {
        foreach (var file in new[] { "7z.msi", "lisezmoi.txt", @"Erp\setup.exe", @"Erp\erp.msi", @"Erp\prerequis\vc.exe", @"Outils\a.exe", @"Outils\b.MSIX", @"Outils\regle.reg", "setup.exe" })
        {
            _host.Inputs.AddBytes(Folder + file, [0]);
        }

        Assert.Equal(
            [("7z.msi", false), (@"Erp\setup.exe", true), (@"Outils\a.exe", false), (@"Outils\b.MSIX", false), ("setup.exe", false)],
            InstallerAnalyzer.FindInstallers(Folder, _host.Inputs).Select(f => (f.Path[Folder.Length..], f.WholeFolder)));
        Assert.Equal([(Folder + @"Erp\setup.exe", true)], InstallerAnalyzer.FindInstallers(Folder + "Erp", new InMemoryPlanInputs().AddBytes(Folder + @"Erp\setup.exe", [0]).AddBytes(Folder + @"Erp\data.cab", [0])));
        Assert.Empty(InstallerAnalyzer.FindInstallers(@"D:\Vide", _host.Inputs));
        Assert.Equal(SoftwareKind.Registry, InstallerAnalyzer.KindOf("a.REG"));
    }

    private static byte[] Exe(string marker) => [.. "MZ"u8, .. new byte[200], .. Encoding.ASCII.GetBytes(marker), .. new byte[50]];
}
