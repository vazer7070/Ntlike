using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;
using Ntlike.Tests.Shared;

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
    public void Ids_read_in_an_image_become_safe_and_different_names()
    {
        string[] ids = ["Poste d'essai", "Poste-d-essai", "poste d essai", ".cache", "$(id)", "é", "-", new string('a', 200), new string('a', 201), "ubuntu.server_1"];
        var image = Desktop with { Variants = [.. ids.Select(i => new LinuxVariant { Id = i, Layers = ["minimal"], Languages = new Dictionary<string, string> { ["fr;x"] = "minimal.fr" } })] };

        var targets = LinuxTargets.Of(image, new LinuxImageOptions { Variants = { "POSTE D'ESSAI" }, Languages = { "fr;x" } });
        Assert.Equal("Poste-d-essai-fr-x", Assert.Single(targets).Id);

        targets = LinuxTargets.Of(image, new LinuxImageOptions { ModifyLive = true });
        Assert.Equal(["Poste-d-essai", "Poste-d-essai-2", "poste-d-essai-3", "cache", "id", "x", "x-2", new string('a', 60), new string('a', 60) + "-2", "ubuntu.server_1", "live"], targets.Select(t => t.Id));
    }

    [Fact]
    public void An_image_without_variants_is_one_system()
    {
        var target = Assert.Single(LinuxTargets.Of(new LinuxImageInfo { Kind = LinuxImageKind.DebianInstaller, Name = "Debian" }, new LinuxImageOptions()));

        Assert.Equal(("system", "Debian", LinuxTargetKind.Installed), (target.Id, target.Name, target.Kind));
        Assert.Empty(target.Layers);
    }

    [Theory]
    [InlineData("", "", "")]
    [InlineData("ubuntu-desktop-minimal", "", "minimal.standard.fr minimal.tpm.standard")]
    [InlineData("ubuntu-desktop", "", "minimal.fr minimal.tpm minimal.tpm.fr")]
    [InlineData("", "de", "")]
    [InlineData("ubuntu-desktop", "fr", "minimal.fr minimal.tpm minimal.tpm.fr")]
    [InlineData("autre", "", "minimal.fr minimal.standard.fr minimal.tpm minimal.tpm.fr minimal.tpm.standard")]
    public void Layers_that_no_kept_system_uses_can_go(string variant, string language, string expected)
    {
        var image = Desktop with
        {
            Layers = [.. Desktop.Layers, .. new[] { "minimal.tpm", "minimal.tpm.fr", "minimal.tpm.standard", "autre" }.Select(n => new LinuxLayer(n, 0, 1))],
            Variants = [Desktop.Variants[0] with { Alternates = ["minimal", "minimal.tpm"] }, Desktop.Variants[1] with { Alternates = ["minimal.tpm.standard"] }],
        };
        var options = new LinuxImageOptions { RemoveOthers = true };
        options.Variants.AddRange(variant.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        options.Languages.AddRange(language.Split(' ', StringSplitOptions.RemoveEmptyEntries));

        Assert.Equal(expected, string.Join(' ', LinuxTargets.Removed(image, options).Select(l => l.Name).Order(StringComparer.Ordinal)));
        options.RemoveOthers = false;
        Assert.Empty(LinuxTargets.Removed(image, options));
    }

    [Fact]
    public void The_module_says_what_it_does()
    {
        var options = new Ntlike.Core.Linux.LinuxOptions { Image = { RemoveOthers = true, ModifyLive = true, Variants = { "ubuntu-server" }, Languages = { "fr", "de" } } };
        Assert.Equal(["ubuntu-server", "langue fr, de", "autres systèmes retirés", "session live modifiée"], new LinuxImageModule().Describe(options));
        Assert.Empty(new LinuxImageModule().Describe(new Ntlike.Core.Linux.LinuxOptions()));
    }

    [Fact]
    public void A_variant_is_named_by_its_id_or_its_name_and_none_leaves_the_live_session()
    {
        var image = LinuxSamples.UbuntuServer();

        Assert.Equal("ubuntu-server", Assert.Single(LinuxTargets.Of(image, new LinuxImageOptions { Variants = ["Ubuntu server"] })).Id);
        Assert.Empty(LinuxTargets.Of(image, new LinuxImageOptions { Variants = [LinuxTargets.None] }));
        Assert.Equal(LinuxTargetKind.Live, Assert.Single(LinuxTargets.Of(image, new LinuxImageOptions { Variants = ["None"], ModifyLive = true })).Kind);

        var preset = new Preset { System = PresetSystem.Linux, Linux = { Image = { Variants = { "none" }, ModifyLive = true } } };
        var issues = new List<ValidationIssue>();
        new LinuxImageModule().Check(new LinuxCheckContext(preset, image, issues.Add));
        Assert.Empty(issues);
        Assert.Equal(["aucune variante", "session live modifiée"], new LinuxImageModule().Describe(preset.Linux));
    }

    [Fact]
    public void A_live_session_that_is_the_installed_system_is_not_treated_twice()
    {
        var image = new LinuxImageInfo { Kind = LinuxImageKind.LiveOs, Name = "Fedora", Layers = [new LinuxLayer("squashfs", 0, 1)], LiveLayers = ["squashfs"] };
        var options = new LinuxImageOptions { ModifyLive = true };

        Assert.False(LinuxTargets.HasLive(image));
        Assert.Equal(LinuxTargetKind.Installed, Assert.Single(LinuxTargets.Of(image, options)).Kind);
    }
}
