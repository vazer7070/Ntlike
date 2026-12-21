using Ntlike.Core.Media;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Tests.Media;

public class IsoBootFilesTests
{
    private const string Media = @"C:\NTLike\Media";

    private static string Describe(IsoBootCandidate c) =>
        $"{c.Certificate}|{(c.BiosBootFile is null ? "-" : "bios")}|{c.UefiBootFile[(Media.Length + 1)..]}";

    [Fact]
    public void Candidates_Pca2011BiosAndUefi_FallsBackToUefiOnly()
    {
        var candidates = IsoBootFiles.Candidates(Media, new IsoBootSettings(IsoBootMode.BiosAndUefi, false, IsoBootCertificate.Pca2011));

        Assert.Equal(
            new[]
            {
                @"Pca2011|bios|efi\microsoft\boot\efisys.bin",
                @"Pca2011|-|efi\microsoft\boot\efisys.bin",
            },
            candidates.Select(Describe));
        Assert.Empty(candidates[0].Notes);
        Assert.Contains("UEFI", Assert.Single(candidates[1].Notes), StringComparison.Ordinal);
        Assert.Equal(IsoBootMode.BiosAndUefi, candidates[0].BootMode);
        Assert.Equal(IsoBootMode.UefiOnly, candidates[1].BootMode);
    }

    [Fact]
    public void Candidates_AutoNoPrompt_PrefersCa2023ThenNoPromptThenBios()
    {
        var candidates = IsoBootFiles.Candidates(Media + @"\", new IsoBootSettings(IsoBootMode.BiosAndUefi, true, IsoBootCertificate.Auto));

        Assert.Equal(
            new[]
            {
                @"UefiCa2023|bios|efi\microsoft\boot\efisys_noprompt_EX.bin",
                @"UefiCa2023|bios|efi\microsoft\boot\efisys_EX.bin",
                @"UefiCa2023|-|efi\microsoft\boot\efisys_noprompt_EX.bin",
                @"UefiCa2023|-|efi\microsoft\boot\efisys_EX.bin",
                @"Pca2011|bios|efi\microsoft\boot\efisys_noprompt.bin",
                @"Pca2011|bios|efi\microsoft\boot\efisys.bin",
                @"Pca2011|-|efi\microsoft\boot\efisys_noprompt.bin",
                @"Pca2011|-|efi\microsoft\boot\efisys.bin",
            },
            candidates.Select(Describe));
        Assert.All(candidates.Where(c => c.BiosBootFile is not null), c => Assert.Equal(@"C:\NTLike\Media\boot\etfsboot.com", c.BiosBootFile));
        Assert.Contains("Press any key", Assert.Single(candidates[1].Notes), StringComparison.Ordinal);
        Assert.Equal(2, candidates[3].Notes.Count);
    }

    [Fact]
    public void Candidates_UefiOnly_HasNoBiosEntry()
    {
        var candidates = IsoBootFiles.Candidates(Media, new IsoBootSettings(IsoBootMode.UefiOnly, false, IsoBootCertificate.UefiCa2023));

        var candidate = Assert.Single(candidates);
        Assert.Null(candidate.BiosBootFile);
        Assert.Equal(@"C:\NTLike\Media\efi\microsoft\boot\efisys_EX.bin", candidate.UefiBootFile);
        Assert.Empty(candidate.Notes);
        Assert.False(candidate.NoPrompt);
    }

    [Theory]
    [InlineData(false, false, @"efi\microsoft\boot\efisys.bin")]
    [InlineData(true, false, @"efi\microsoft\boot\efisys_noprompt.bin")]
    [InlineData(false, true, @"efi\microsoft\boot\efisys_EX.bin")]
    [InlineData(true, true, @"efi\microsoft\boot\efisys_noprompt_EX.bin")]
    public void UefiImageFor_MapsVariants(bool noPrompt, bool ca2023, string expected) =>
        Assert.Equal(expected, IsoBootFiles.UefiImageFor(noPrompt, ca2023));
}
