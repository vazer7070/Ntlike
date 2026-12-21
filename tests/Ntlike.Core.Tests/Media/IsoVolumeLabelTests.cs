using Ntlike.Core.Media;

namespace Ntlike.Core.Tests.Media;

public class IsoVolumeLabelTests
{
    [Theory]
    [InlineData("NTLIKE_WIN")]
    [InlineData("CCCOMA_X64FRE_FR-FR_DV9")]
    [InlineData("a")]
    [InlineData("ABCDEFGHIJKLMNOPQRSTUVWXYZ012345")]
    [InlineData("win-11_pro")]
    public void IsValid_AcceptsOscdimgLabels(string label)
    {
        Assert.True(IsoVolumeLabel.IsValid(label));
        Assert.Null(IsoVolumeLabel.Validate(label));
        Assert.Equal(label, IsoVolumeLabel.Sanitize(label));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("NTLIKE WIN")]
    [InlineData("ÉDITION")]
    [InlineData("WIN.11")]
    [InlineData("ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456")]
    [InlineData("a\"b")]
    public void IsValid_RejectsOtherLabels(string label)
    {
        Assert.False(IsoVolumeLabel.IsValid(label));
        Assert.NotNull(IsoVolumeLabel.Validate(label));
    }

    [Fact]
    public void IsValid_RejectsNull()
    {
        Assert.False(IsoVolumeLabel.IsValid(null));
        Assert.Equal("l'étiquette est vide", IsoVolumeLabel.Validate(null));
    }

    [Fact]
    public void Validate_DescribesTheProblem()
    {
        Assert.Contains("33", IsoVolumeLabel.Validate(new string('A', 33)), StringComparison.Ordinal);
        var problem = IsoVolumeLabel.Validate("Mon ISO.v2");
        Assert.NotNull(problem);
        Assert.Contains("espace", problem, StringComparison.Ordinal);
        Assert.Contains("« . »", problem, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Windows 11 Pro FR", "Windows_11_Pro_FR")]
    [InlineData("Été 2026 – édition", "Ete_2026_edition")]
    [InlineData("  Œuvre  ", "OEuvre")]
    [InlineData("Straße", "Strasse")]
    [InlineData("***", "NTLIKE")]
    [InlineData("", "NTLIKE")]
    [InlineData(null, "NTLIKE")]
    [InlineData("WIN.11 (x64)", "WIN_11_x64")]
    public void Sanitize_ProducesValidLabel(string? input, string expected)
    {
        var label = IsoVolumeLabel.Sanitize(input);

        Assert.Equal(expected, label);
        Assert.True(IsoVolumeLabel.IsValid(label));
    }

    [Fact]
    public void Sanitize_TruncatesTo32Characters()
    {
        var label = IsoVolumeLabel.Sanitize("Windows 11 Professionnel 25H2 français x64 décembre");

        Assert.Equal(IsoVolumeLabel.MaxLength, label.Length);
        Assert.Equal("Windows_11_Professionnel_25H2_fr", label);
    }

    [Theory]
    [InlineData("NTLIKE_WIN", "NTLIKE_WIN")]
    [InlineData("NTLIKE-WIN-11-PRO-X64", "NTLIKE_WIN_11_P")]
    [InlineData("CCCOMA_X64FRE_FR-FR_DV9", "CCCOMA_X64FRE_F")]
    [InlineData("ABCDEFGHIJKLMN_P", "ABCDEFGHIJKLMN")]
    [InlineData("Windows 11", "Windows_11")]
    public void ForImapi_LimitsTo15CharactersWithoutHyphen(string input, string expected)
    {
        var label = IsoVolumeLabel.ForImapi(input);

        Assert.Equal(expected, label);
        Assert.True(label.Length <= IsoVolumeLabel.ImapiMaxLength);
        Assert.DoesNotContain('-', label);
    }
}
