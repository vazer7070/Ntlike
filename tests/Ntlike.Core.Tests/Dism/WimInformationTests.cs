using System.Runtime.CompilerServices;
using System.Xml;
using Ntlike.Core.Catalog;

namespace Ntlike.Core.Tests.Dism;

/// <summary>
/// Code C# du renommage par wimgapi (<c>Templates/Dism/WimInformation.txt</c>, compilé par Add-Type à l'exécution) :
/// la copie <c>WimInformationSource.cs</c> est compilée ici, ce qui valide sa syntaxe et permet de tester la
/// transformation XML sans Windows.
/// </summary>
public class WimInformationTests
{
    private const string ImageXml =
        "<IMAGE INDEX=\"6\"><DIRCOUNT>26503</DIRCOUNT><NAME>Windows 11 Pro</NAME><DESCRIPTION>Windows 11 Pro</DESCRIPTION>"
        + "<FLAGS>Professional</FLAGS><DISPLAYNAME>Windows 11 Professionnel</DISPLAYNAME><DISPLAYDESCRIPTION>Windows 11 Professionnel</DISPLAYDESCRIPTION></IMAGE>";

    [Fact]
    public void Template_IsIdenticalToCompiledCopy()
    {
        var template = Normalize(EmbeddedTemplates.ReadText("Dism/WimInformation.txt"));
        var copy = Normalize(File.ReadAllText(Path.Combine(ThisDirectory(), "WimInformationSource.cs")));

        Assert.StartsWith("#nullable disable\n", copy, StringComparison.Ordinal);
        Assert.Equal(template, copy["#nullable disable\n".Length..]);
    }

    [Fact]
    public void UpdateXml_SetsNamesAndDescriptions()
    {
        var xml = Ntlike.WimInformation.UpdateXml(ImageXml, "Pro Entreprise", "Édition personnalisée");

        var image = Load(xml);
        Assert.Equal("6", image.GetAttribute("INDEX"));
        Assert.Equal("Pro Entreprise", Text(image, "NAME"));
        Assert.Equal("Pro Entreprise", Text(image, "DISPLAYNAME"));
        Assert.Equal("Édition personnalisée", Text(image, "DESCRIPTION"));
        Assert.Equal("Édition personnalisée", Text(image, "DISPLAYDESCRIPTION"));
        Assert.Equal("Professional", Text(image, "FLAGS"));
        Assert.Equal("26503", Text(image, "DIRCOUNT"));
    }

    [Fact]
    public void UpdateXml_CreatesMissingDisplayElements()
    {
        var xml = Ntlike.WimInformation.UpdateXml("<IMAGE INDEX=\"1\"><NAME>A</NAME></IMAGE>", "B", "C");

        var image = Load(xml);
        Assert.Equal("B", Text(image, "NAME"));
        Assert.Equal("B", Text(image, "DISPLAYNAME"));
        Assert.Equal("C", Text(image, "DESCRIPTION"));
        Assert.Equal("C", Text(image, "DISPLAYDESCRIPTION"));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", "")]
    public void UpdateXml_EmptyValues_LeaveImageUnchanged(string? name, string? description)
    {
        var xml = Ntlike.WimInformation.UpdateXml(ImageXml, name!, description!);

        Assert.Equal(ImageXml, xml);
    }

    [Fact]
    public void UpdateXml_DescriptionOnly_KeepsName()
    {
        var image = Load(Ntlike.WimInformation.UpdateXml(ImageXml, string.Empty, "Nouvelle description"));

        Assert.Equal("Windows 11 Pro", Text(image, "NAME"));
        Assert.Equal("Windows 11 Professionnel", Text(image, "DISPLAYNAME"));
        Assert.Equal("Nouvelle description", Text(image, "DISPLAYDESCRIPTION"));
    }

    [Fact]
    public void UpdateXml_ToleratesBomAndTrailingNul()
    {
        var xml = Ntlike.WimInformation.UpdateXml("\uFEFF" + ImageXml + "\0", "X", null!);

        Assert.Equal("X", Text(Load(xml), "NAME"));
        Assert.DoesNotContain('\uFEFF', xml);
    }

    [Fact]
    public void UpdateXml_EscapesMarkupCharacters()
    {
        var xml = Ntlike.WimInformation.UpdateXml(ImageXml, "R&D <Labo>", null!);

        Assert.Contains("<NAME>R&amp;D &lt;Labo&gt;</NAME>", xml, StringComparison.Ordinal);
        Assert.Equal("R&D <Labo>", Text(Load(xml), "DISPLAYNAME"));
    }

    [Fact]
    public void UpdateXml_RejectsUnexpectedDocuments()
    {
        Assert.Throws<ArgumentNullException>(() => Ntlike.WimInformation.UpdateXml(null!, "a", "b"));
        Assert.Throws<InvalidOperationException>(() => Ntlike.WimInformation.UpdateXml("<WIM><IMAGE INDEX=\"1\"/></WIM>", "a", "b"));
        Assert.ThrowsAny<XmlException>(() => Ntlike.WimInformation.UpdateXml("<IMAGE>", "a", "b"));
    }

    [Fact]
    public void UpdateXml_DoesNotResolveExternalEntities()
    {
        const string hostile = "<!DOCTYPE IMAGE [<!ENTITY x SYSTEM \"file:///etc/hostname\">]><IMAGE INDEX=\"1\"><NAME>&x;</NAME></IMAGE>";

        var xml = Ntlike.WimInformation.UpdateXml(hostile, null!, "d");

        // L'entité externe n'est pas développée : la référence reste telle quelle.
        Assert.Contains("<NAME>&x;</NAME>", xml, StringComparison.Ordinal);
        Assert.Contains("<DESCRIPTION>d</DESCRIPTION>", xml, StringComparison.Ordinal);
    }

    private static XmlElement Load(string xml)
    {
        var document = new XmlDocument { XmlResolver = null };
        document.LoadXml(xml);
        return document.DocumentElement!;
    }

    private static string? Text(XmlElement image, string name) => image.SelectSingleNode(name)?.InnerText;

    private static string Normalize(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd() + "\n";

    private static string ThisDirectory([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;
}
