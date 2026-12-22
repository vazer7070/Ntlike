using Ntlike.App.Services.Remove;

namespace Ntlike.App.Tests.ViewModels.Remove;

public class PathRemovalsTests
{
    [Theory]
    [InlineData(@" ""C:\Windows\Web\"" ", @"Windows\Web")]
    [InlineData("/Windows/Web", @"Windows\Web")]
    [InlineData(@"D:\Mount\Windows", "Windows")]
    [InlineData(@"D:\Mount", "")]
    [InlineData(@"\\serveur\partage", @"\\serveur\partage")]
    public void Un_chemin_devient_relatif_a_l_image(string path, string expected) => Assert.Equal(expected, PathRemovals.Normalize(path, @"D:\Mount"));

    [Theory]
    [InlineData(@"Windows\Web", @"windows\web", true)]
    [InlineData(@"Windows\Web", @"Windows\Web\Screen\img.jpg", true)]
    [InlineData(@"Windows\Web", @"Windows\WebView", false)]
    [InlineData(@"Windows\Web", "Windows", false)]
    [InlineData(@"Windows\*.log", @"Windows\setup.log", true)]
    [InlineData(@"Windows\*.log", @"Windows\Logs\setup.log", false)]
    [InlineData(@"Windows\Web*", @"Windows\WebView\a.txt", true)]
    [InlineData("*", "Windows", true)]
    public void Un_motif_porte_sur_le_dernier_element(string pattern, string path, bool expected) => Assert.Equal(expected, PathRemovals.Designates(pattern, path));

    [Fact]
    public void Retirer_un_element_garde_avec_d_autres_garde_les_autres()
    {
        List<string> list = [@"Web\*", @"!Web\img*"];
        Assert.True(PathRemovals.Remove(list, @"Web\img0.jpg", [], _ => [@"Web\img0.jpg", @"Web\img1.jpg", @"Web\autre.txt"]));
        Assert.Equal([@"Web\*", @"!Web\img1.jpg"], list);
    }

    [Fact]
    public void Retablir_un_element_garde_le_rend_au_motif_qui_le_retire()
    {
        List<string> list = ["Web", @"!Web\img0.jpg"];
        Assert.True(PathRemovals.Restore(list, @"Web\img0.jpg", []));
        Assert.Equal(["Web"], list);
        Assert.False(PathRemovals.Remove(list, @"Web\img0.jpg", [], _ => []));
    }
}
