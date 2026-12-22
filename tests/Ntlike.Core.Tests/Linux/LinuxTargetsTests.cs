using Ntlike.Core.Linux.Images;

namespace Ntlike.Core.Tests.Linux;

/// <summary>Systèmes modifiés d'après l'image et les choix du preset.</summary>
public sealed class LinuxTargetsTests
{
    private static readonly LinuxImageInfo Desktop = new()
    {
        Kind = LinuxImageKind.Casper,
        Layers = [.. new[] { "minimal", "minimal.standard", "minimal.fr", "minimal.standard.fr", "minimal.standard.live" }.Select((n, i) => new LinuxLayer(n, i * 4096, 4096))],
        Variants =
        [
            new LinuxVariant { Id = "ubuntu-desktop-minimal", Name = "Ubuntu (minimal)", Layers = ["minimal"], Languages = new Dictionary<string, string> { ["fr"] = "minimal.fr" } },
            new LinuxVariant
            {
                Id = "ubuntu-desktop", Name = "Ubuntu", IsDefault = true, Layers = ["minimal", "minimal.standard"],
                Languages = new Dictionary<string, string> { ["fr"] = "minimal.standard.fr" },
            },
        ],
        LiveLayers = ["minimal", "minimal.standard", "minimal.standard.live"],
    };

    [Theory]
    [InlineData("", "", false, "ubuntu-desktop-minimal:minimal ubuntu-desktop:minimal+minimal.standard")]
    [InlineData("ubuntu-desktop", "", false, "ubuntu-desktop:minimal+minimal.standard")]
    [InlineData("Ubuntu-Desktop", "FR", true, "ubuntu-desktop-fr:minimal+minimal.standard+minimal.standard.fr live:minimal+minimal.standard+minimal.standard.live")]
    [InlineData("ubuntu-desktop", "de", false, "ubuntu-desktop:minimal+minimal.standard")]
    public void Choices_give_the_systems(string variant, string language, bool live, string expected)
    {
        var options = new LinuxImageOptions { ModifyLive = live };
        options.Variants.AddRange(variant.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        options.Languages.AddRange(language.Split(' ', StringSplitOptions.RemoveEmptyEntries));

        Assert.Equal(expected, string.Join(' ', LinuxTargets.Of(Desktop, options).Select(t => $"{t.Id}:{string.Join('+', t.Layers.Select(l => l.Name))}")));
    }

    [Fact]
    public void An_image_without_variants_is_one_system()
    {
        var target = Assert.Single(LinuxTargets.Of(new LinuxImageInfo { Kind = LinuxImageKind.DebianInstaller, Name = "Debian" }, new LinuxImageOptions()));

        Assert.Equal(("system", "Debian", LinuxTargetKind.Installed), (target.Id, target.Name, target.Kind));
        Assert.Empty(target.Layers);
    }
}
