using System.Text;
using Ntlike.Core.Downloads.Drivers;

namespace Ntlike.Core.Tests.Downloads.Drivers;

public sealed class DriverPackFinderTests
{
    private static readonly IReadOnlyList<DriverPack> All =
    [
        .. Parse("Dell", DriverPackSite.DellXml), .. Parse("HP", DriverPackSite.HpXml), .. Parse("Lenovo", DriverPackSite.LenovoXml),
    ];

    [Theory]
    [InlineData("latitude 5450", 1)]
    [InlineData("5450 dell", 1)]
    [InlineData("8c27", 2)]
    [InlineData("t14 windows 11", 2)]
    [InlineData("21ML0010FR", 2)]
    [InlineData("", 9)]
    [InlineData("optiplex", 0)]
    public void FreeSearch_UsesEveryWord(string text, int count) => Assert.Equal(count, DriverPackFinder.Search(All, text).Count);

    [Theory]
    [InlineData(null, "Latitude 5450", "Latitude 5450")]
    [InlineData("Dell Inc.", "Dell Latitude 5450", "Latitude 5450")]
    [InlineData("Hewlett-Packard", "EliteBook 840 14 inch G11", "HP EliteBook 840 14 inch G11 Notebook PC")]
    [InlineData(null, "HP EliteBook 840 14 inch G11 Notebook PC", "HP EliteBook 840 14 inch G11 Notebook PC")]
    [InlineData("LENOVO", "21ML0010FR", "ThinkPad T14 Gen 5 Type 21ML 21MM")]
    [InlineData("LENOVO", "ThinkPad T14 Gen 5", "ThinkPad T14 Gen 5 Type 21ML 21MM")]
    [InlineData(null, "0cb3", "Latitude 5550")]
    [InlineData("HP", "Latitude 5450", null)]
    [InlineData(null, "", null)]
    public void Models_AreFoundByNameOrIdentifier(string? manufacturer, string model, string? expected) => Assert.Equal(
        expected is null ? [] : [expected],
        DriverPackFinder.OfModel(All, new DriverPackQuery { Manufacturer = manufacturer, Model = model }).Select(p => p.Model).Distinct());

    [Fact]
    public void Identifiers_ComeBeforeTheName()
    {
        var found = DriverPackFinder.OfModel(All, new DriverPackQuery { Model = "Latitude 5550", Identifiers = ["0CB1"] });
        Assert.Equal(["Latitude 5450"], found.Select(p => p.Model));

        // Carte commune à deux modèles : le nom départage.
        found = DriverPackFinder.OfModel(All, new DriverPackQuery { Model = "HP EliteBook 860 16 inch G11 Notebook PC", Identifiers = ["8C26"] });
        Assert.Equal(["HP EliteBook 860 16 inch G11 Notebook PC"], found.Select(p => p.Model));
    }

    [Theory]
    [InlineData("11 24H2", "11 24H2", DriverPackFit.Exact)]
    [InlineData("11 25H2", "11 24H2", DriverPackFit.Closest)]
    [InlineData("11 23H2", "11 23H2", DriverPackFit.Exact)]
    [InlineData("11", "11 24H2", DriverPackFit.Exact)]
    [InlineData("11 22H2", "10 22H2", DriverPackFit.Closest)]
    [InlineData("10 21H2", "10 1909", DriverPackFit.Closest)]
    [InlineData("10 1809", "10 1909", DriverPackFit.Closest)]
    [InlineData(null, "11 24H2", DriverPackFit.Unknown)]
    public void Version_IsTheOneOfTheImage_ElseTheClosestBefore(string? wanted, string expected, DriverPackFit fit)
    {
        var choice = DriverPackFinder.Choose(Packs("10 1909", "11 23H2", "10 22H2", "11 24H2", "PE 11"), DriverPackOs.Parse(wanted));
        Assert.Equal(expected, choice!.Pack.Os!.ShortText);
        Assert.Equal(fit, choice.Fit);
    }

    [Fact]
    public void PackForAllVersions_IsExact_ButOneOfTheVersionComesFirst()
    {
        Assert.Equal(DriverPackFit.Exact, DriverPackFinder.Choose(Packs("11"), DriverPackOs.Parse("11 25H2"))!.Fit);
        Assert.Equal("24H2", DriverPackFinder.Choose(Packs("11", "11 24H2"), DriverPackOs.Parse("11 24H2"))!.Pack.Os!.Version);
    }

    [Fact]
    public void OtherArchitectures_AreNeverChosen()
    {
        Assert.Null(DriverPackFinder.Choose(Packs("11 24H2"), DriverPackOs.Parse("11 24H2 arm64")));
        Assert.Equal("11 23H2", DriverPackFinder.Choose(Packs("11 24H2 arm64", "11 23H2"), DriverPackOs.Parse("11 24H2"))!.Pack.Os!.ShortText);
    }

    [Fact]
    public void WinPE_IsChosenApart()
    {
        Assert.Null(DriverPackFinder.Choose(Packs("11"), null, winPE: true));
        Assert.Equal("Dell", DriverPackFinder.Choose(DriverPackFinder.ForWinPE(All, "Dell Inc."), new DriverPackOs("11", null, true))!.Pack.Name);
        Assert.Empty(DriverPackFinder.ForWinPE(All, "HP"));
    }

    [Fact]
    public void FirmwareIdentity_GivesTheQuery()
    {
        var lenovo = ComputerIdentity.From("LENOVO", "21ML0010FR", "ThinkPad T14 Gen 5", "LENOVO_MT_21ML_BU_Think_FM_ThinkPad T14 Gen 5", "21ML0010FR")!;
        Assert.Equal("ThinkPad T14 Gen 5", lenovo.Display);
        Assert.Equal("ThinkPad T14 Gen 5 Type 21ML 21MM", DriverPackFinder.OfModel(All, lenovo.ToQuery())[0].Model);
        var dell = ComputerIdentity.From("Dell Inc.", "Latitude 5450", "", "0CB1", "0ABCDE")!;
        Assert.Equal(["0CB1", "0ABCDE"], dell.Identifiers);
        Assert.Equal("Latitude 5450", dell.Display);
        Assert.Null(ComputerIdentity.From("QEMU", " ", null, null, null));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Null(new ComputerIdentityReader().Read());
        }
    }

    private static List<DriverPack> Packs(params string[] systems) =>
        systems.Select(s => new DriverPack { Manufacturer = "HP", Model = "Z2", Address = "https://ftp.hp.com/" + s, Os = DriverPackOs.Parse(s) }).ToList();

    private static IReadOnlyList<DriverPack> Parse(string source, string xml) => DriverCatalogParser.Parse(DriverPackSources.Default.Find(source)!, Encoding.UTF8.GetBytes(xml));
}
