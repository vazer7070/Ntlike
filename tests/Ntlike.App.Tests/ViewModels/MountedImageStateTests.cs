using Ntlike.App.Services;
using Ntlike.Core.Imaging;

namespace Ntlike.App.Tests.ViewModels;

public class MountedImageStateTests
{
    [Theory]
    [InlineData("Windows 11 Professionnel", "Windows 11 Professionnel")]
    [InlineData("", "Édition 6")]
    [InlineData(null, "Édition 6")]
    public void DisplayName_FallsBackToTheIndex(string? edition, string expected)
    {
        var info = edition is null ? null : new WimImageInfo { Index = 6, Name = edition };

        var state = new MountedImageState(@"C:\media\sources\install.wim", 6, @"C:\NTLike\Mount\Browse", ReadOnly: true, info);

        Assert.Equal(expected, state.DisplayName);
    }

    [Theory]
    [InlineData(true, "Image montée (lecture seule)")]
    [InlineData(false, "Image montée")]
    public void StatusText_MentionsReadOnly(bool readOnly, string expected) =>
        Assert.Equal(expected, new MountedImageState("a.wim", 1, @"C:\m", readOnly, null).StatusText);
}
