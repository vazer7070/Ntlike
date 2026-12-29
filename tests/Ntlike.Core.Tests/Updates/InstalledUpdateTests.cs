using System.Text;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;
using Ntlike.Core.Presets;
using Ntlike.Core.Updates;

namespace Ntlike.Core.Tests.Updates;

public class InstalledUpdateTests
{
    private const string Rollup = "Package_for_RollupFix~31bf3856ad364e35~amd64~~26100.6584.1.20";

    /// <summary>Paquets de mise à jour relevés dans une image Windows 11 Entreprise 25H2 (26200.6584).</summary>
    private static readonly ImageCbsPackageInfo[] Evaluation =
    [
        new("Package_for_DotNetRollup_481~31bf3856ad364e35~amd64~~10.0.9319.1") { State = 112, Kb = 5064401 },
        new("Package_for_KB5054156~31bf3856ad364e35~amd64~~26100.5503.1.1") { State = 112, Kb = 5054156 },
        new("Package_for_KB5066613_GM~31bf3856ad364e35~amd64~~10.0.9319.1") { State = 112, IsHidden = true },
        new("Package_for_RollupFix~31bf3856ad364e35~amd64~~26100.1742.1.10") { State = 64 },
        new(Rollup) { State = 112, Kb = 5065426 },
        new("Package_for_ServicingStack_5074~31bf3856ad364e35~amd64~~26100.5074.1.7") { State = 112, Kb = 5064531 },
        new("Microsoft-Windows-Foundation-Package~31bf3856ad364e35~amd64~~10.0.26100.1") { State = 112 },
    ];

    private static ImageUpdates Image => new("install.wim #1") { Updates = InstalledUpdate.From(Evaluation) };

    [Fact]
    public void ARealImage_GivesItsUpdatesAndNothingElse()
    {
        Assert.Equal(6584, Image.Revision);
        Assert.Equal(
            ["KB5064531 (pile de maintenance)", "KB5065426 (mise à jour cumulative)", "KB5054156 (paquet d'activation)", "KB5064401 (mise à jour .NET Framework)"],
            Image.Updates.Where(u => u.IsInstalled).Select(u => u.Display));
        Assert.Equal("présent, non installé", Assert.Single(Image.Updates, u => !u.IsInstalled).StateText);
    }

    /// <summary>DISM laisse un paquet « à finir au premier démarrage » : l'image l'a, la révision est la sienne.</summary>
    [Fact]
    public void APackageThatTheFirstStartFinishes_IsInTheImage()
    {
        var image = new ImageUpdates("install.wim #1")
        {
            Updates = InstalledUpdate.From([new(Rollup) { State = 80, Kb = 5065426 }, new("Package_for_RollupFix~31bf3856ad364e35~amd64~~26100.7462.1.5") { State = 96, Kb = 5072033 }]),
        };

        Assert.Equal(7462, image.Revision);
        Assert.Equal("installation en attente", image.Find(UpdateKind.Cumulative, 5072033, [])?.StateText);
        Assert.NotNull(image.Find(UpdateKind.Cumulative, null, [CbsIdentity.TryParse("Package_for_RollupFix~31bf3856ad364e35~amd64~~26100.7462.1.5")!]));
    }

    [Theory]
    [InlineData("26100.6584.1.20", true)]
    [InlineData("26100.1742.1.10", true)]
    [InlineData("26100.6584.1.21", false)]
    [InlineData("26100.7462.1.5", false)]
    public void AnIdentity_IsCoveredByTheSameVersionOrANewerOne(string version, bool covered)
    {
        var identity = CbsIdentity.TryParse("Package_for_RollupFix~31bf3856ad364e35~amd64~~" + version)!;
        Assert.Equal(covered, Image.Find(UpdateKind.Cumulative, null, [identity]) is not null);

        // Le numéro KB ne peut pas contredire l'identité lue dans le fichier.
        Assert.Equal(covered, Image.Find(UpdateKind.Cumulative, 5065426, [identity]) is not null);
    }

    [Fact]
    public void ACombinedFile_IsJudgedByItsCumulativePart()
    {
        var stack = CbsIdentity.TryParse("Package_for_ServicingStack_5074~31bf3856ad364e35~amd64~~26100.5074.1.7")!;
        var newer = CbsIdentity.TryParse("Package_for_RollupFix~31bf3856ad364e35~amd64~~26100.7462.1.5")!;
        Assert.Null(Image.Find(UpdateKind.Cumulative, null, [stack, newer]));
        Assert.NotNull(Image.Find(UpdateKind.ServicingStack, null, [stack]));
        Assert.Null(Image.Find(UpdateKind.ServicingStack, null, [stack with { Name = "Package_for_ServicingStack_7010", Version = new Version(26100, 7010, 1, 0) }]));
        Assert.NotNull(Image.Find(UpdateKind.ServicingStack, null, [stack with { Name = "Package_for_ServicingStack_1742", Version = new Version(26100, 1742, 1, 0) }]));
    }

    [Theory]
    [InlineData(UpdateKind.Cumulative, 5065426, null, true)]
    [InlineData(UpdateKind.Cumulative, 5043080, 1742, true)]
    [InlineData(UpdateKind.Cumulative, 5043080, null, false)]
    [InlineData(UpdateKind.Cumulative, 5072033, 7462, false)]
    [InlineData(UpdateKind.DotNet, 5064401, null, true)]
    [InlineData(UpdateKind.Other, 5066613, null, false)]
    public void WithoutAnIdentity_TheKbOrTheRevisionDecides(UpdateKind kind, int kb, int? revision, bool found) =>
        Assert.Equal(found, Image.Find(kind, kb, [], revision) is not null);

    [Theory]
    [InlineData("""<package identifier="KB5065426" releaseType="Security Update"/>""", "https://support.microsoft.com/help/5000000", 5065426)]
    [InlineData("""<package identifier="Microsoft-Windows-Contoso"/>""", "https://support.microsoft.com/help/5065426", 5065426)]
    [InlineData("""<package identifier="default"/>""", "http://support.microsoft.com/?kbid=5065426", 5065426)]
    [InlineData("""<package identifier="default"/>""", "", null)]
    public void AManifest_GivesTheKbOfACumulativePackage(string package, string support, int? expected)
    {
        var manifest = CbsManifest.TryRead(new MemoryStream(Encoding.UTF8.GetBytes(Manifest(package, support))))!;
        Assert.Equal(expected, manifest.Kb);
        Assert.Equal(Rollup, manifest.Identity.ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("<html/>")]
    [InlineData("MZ")]
    public void SomethingElse_IsNotAManifest(string text) => Assert.Null(CbsManifest.TryRead(new MemoryStream(Encoding.UTF8.GetBytes(text))));

    [Fact]
    public void ATruncatedManifest_KeepsItsBeginning()
    {
        var text = Manifest("""<package identifier="KB5065426">""", string.Empty);
        Assert.Equal(5065426, CbsManifest.TryRead(new MemoryStream(Encoding.UTF8.GetBytes(text[..text.IndexOf("</assembly", StringComparison.Ordinal)])))!.Kb);
    }

    [Theory]
    [InlineData("amd64", ImageArchitecture.Amd64, true)]
    [InlineData("arm64", ImageArchitecture.Amd64, false)]
    [InlineData("arm64", ImageArchitecture.Unknown, true)]
    public void AnIdentity_KnowsItsArchitecture(string name, ImageArchitecture architecture, bool expected) =>
        Assert.Equal(expected, CbsIdentity.TryParse($"Package_for_KB1234567~x~{name}~~1.0.0.0")!.IsFor(architecture));

    internal static string Manifest(string package, string support, string version = "26100.6584.1.20", string name = "Package_for_RollupFix") => $"""
        <?xml version="1.0" encoding="utf-8" standalone="yes"?>
        <assembly xmlns="urn:schemas-microsoft-com:asm.v3" manifestVersion="1.0" description="Fix for KB5065426" displayName="default" company="Microsoft Corporation" supportInformation="{support}">
          <assemblyIdentity name="{name}" version="{version}" processorArchitecture="amd64" language="neutral" buildType="release" publicKeyToken="31bf3856ad364e35"/>
          {package}
        </assembly>
        """;
}
