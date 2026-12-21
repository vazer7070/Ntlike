using Ntlike.Core.Catalog;

namespace Ntlike.Core.Tests.Catalog;

public class EmbeddedTemplatesTests
{
    [Theory]
    [InlineData("Common/GeneratedHeader.txt")]
    [InlineData(@"Common\GeneratedHeader.txt")]
    [InlineData("Common.GeneratedHeader.txt")]
    public void ReadText_FindsTemplatesInSubfoldersWhateverTheSeparator(string name)
    {
        Assert.True(EmbeddedTemplates.Exists(name));
        Assert.Contains("NTLike", EmbeddedTemplates.ReadText(name));
    }

    [Fact]
    public void ListFiles_ContainsCommonHeader()
    {
        Assert.Contains(EmbeddedTemplates.ListFiles(), n => EmbeddedTemplates.NormalizeResourceName(n) == "Common.GeneratedHeader.txt");
    }

    [Fact]
    public void ReadText_MissingTemplateThrows()
    {
        Assert.False(EmbeddedTemplates.Exists("Common/Absent.txt"));
        Assert.Throws<FileNotFoundException>(() => EmbeddedTemplates.ReadText("Common/Absent.txt"));
    }
}
