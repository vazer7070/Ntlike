using Ntlike.Core.Media;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.Media;

public class IsoOutputPathTests
{
    private static IsoOutputResolution Resolve(string? requestPath = null, string? presetPath = null, string presetName = "Poste Bureau")
    {
        var preset = new Preset { Name = presetName };
        preset.Output.IsoPath = presetPath;
        var request = TestContexts.IsoRequest();
        request.IsoOutputPath = requestPath;
        request.PresetDirectory = @"D:\Presets\";
        return IsoOutputPath.Resolve(TestContexts.Create(preset, request, kind: null));
    }

    [Fact]
    public void Resolve_DefaultsToOutputDirectoryAndPresetName() =>
        Assert.Equal(@"C:\NTLike\Output\Poste Bureau.iso", Resolve().Path);

    [Fact]
    public void Resolve_RequestPathWinsOverPreset() =>
        Assert.Equal(@"E:\ISO\demande.iso", Resolve(@"E:\ISO\demande.iso", @"F:\preset.iso").Path);

    [Theory]
    [InlineData(@"{output}\Windows.iso", @"C:\NTLike\Output\Windows.iso")]
    [InlineData(@"{workspace}\ISO\Windows.iso", @"C:\NTLike\ISO\Windows.iso")]
    [InlineData(@"{preset}\Windows.iso", @"D:\Presets\Windows.iso")]
    [InlineData(@"isos\Windows.iso", @"C:\NTLike\Output\isos\Windows.iso")]
    [InlineData(@"F:\ISO\", @"F:\ISO\Poste Bureau.iso")]
    [InlineData(@"F:/ISO/build", @"F:\ISO\build.iso")]
    [InlineData("\"F:\\ISO\\avec guillemets.iso\"", @"F:\ISO\avec guillemets.iso")]
    [InlineData(@"\\serveur\partage\ISO\Windows.iso", @"\\serveur\partage\ISO\Windows.iso")]
    [InlineData(@"F:\ISO\Windows.img", @"F:\ISO\Windows.img")]
    [InlineData(@"F:\ISO\Windows 11 v2.1", @"F:\ISO\Windows 11 v2.1.iso")]
    public void Resolve_PresetPath(string presetPath, string expected)
    {
        var resolution = Resolve(presetPath: presetPath);

        Assert.True(resolution.IsValid, resolution.Error);
        Assert.Equal(expected, resolution.Path);
    }

    [Theory]
    [InlineData(@"F:\ISO\a?b.iso", "?")]
    [InlineData(@"F:\ISO\a<b.iso", "<")]
    [InlineData(@"F:\IS:O\a.iso", ":")]
    [InlineData(@"F:\ISO\CON.iso", "réservé")]
    [InlineData(@"F:\ISO\nul", "réservé")]
    [InlineData(@"F:\ISO\fin.", "point")]
    [InlineData(@"{mount}\x.iso", "{mount}")]
    public void Resolve_RejectsInvalidPaths(string presetPath, string expectedFragment)
    {
        var resolution = Resolve(presetPath: presetPath);

        Assert.False(resolution.IsValid);
        Assert.Null(resolution.Path);
        Assert.Contains(expectedFragment, resolution.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Resolve_BlankPathsFallBackToDefault() =>
        Assert.Equal(@"C:\NTLike\Output\Poste Bureau.iso", Resolve("  ", " ").Path);

    [Theory]
    [InlineData("Poste Bureau", "Poste Bureau")]
    [InlineData("Win 11: test/x64", "Win 11_ test_x64")]
    [InlineData("  trop   d'espaces  ", "trop d'espaces")]
    [InlineData("fin...", "fin")]
    [InlineData("CON", "CON_")]
    [InlineData("com1.preset", "com1_.preset")]
    [InlineData("", "ntlike")]
    [InlineData(null, "ntlike")]
    [InlineData("???", "___")]
    public void SanitizeFileName_ProducesWindowsFileName(string? name, string expected) =>
        Assert.Equal(expected, IsoOutputPath.SanitizeFileName(name));

    [Fact]
    public void SanitizeFileName_LimitsLength() =>
        Assert.Equal(100, IsoOutputPath.SanitizeFileName(new string('a', 300)).Length);

    [Fact]
    public void DefaultFileName_AddsIsoExtension() =>
        Assert.Equal("Mon preset.iso", IsoOutputPath.DefaultFileName("Mon preset"));
}
