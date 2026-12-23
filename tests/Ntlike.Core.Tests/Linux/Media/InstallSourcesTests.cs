using Ntlike.Core.Linux.Media;

namespace Ntlike.Core.Tests.Linux.Media;

/// <summary>Catalogue des systèmes d'Ubuntu, écrit comme dans les images 26.04 (serveur) et 24.04 (bureau).</summary>
public sealed class InstallSourcesTests
{
    private const string Server = """
        kernel:
          default: linux-generic
        sources:
        - description:
            en: This version has been customized to have a small runtime footprint in environments
              where humans are not expected to log in.
          id: ubuntu-server-minimal
          path: ubuntu-server-minimal.squashfs
          size: 2447507456
          type: fsimage
        - default: true
          id: ubuntu-server
          path: ubuntu-server-minimal.ubuntu-server.squashfs
          size: 3055915008
          type: fsimage-layered
        version: 2

        """;

    private const string Desktop = """
        - default: true
          id: ubuntu-desktop-minimal
          path: minimal.squashfs
          preinstalled_langs:
          - de
          - fr
          - ''
          size: 4826120192
          type: fsimage
          variations:
            enhanced-secureboot:
              path: minimal.enhanced-secureboot.squashfs
              size: 1
        - id: ubuntu-desktop
          path: minimal.standard.squashfs
          size: 6521954304
          type: fsimage-layered

        """;

    [Theory]
    [InlineData(Server)]
    [InlineData(Desktop)]
    public void Untouched_catalogues_stay_the_same(string text) => Assert.Equal(text.ReplaceLineEndings("\n"), InstallSources.Read(text)!.ToString());

    [Fact]
    public void Only_the_changed_keys_are_rewritten()
    {
        var sources = InstallSources.Read(Server)!;
        sources.Items.RemoveAt(0);
        sources.Items[0].Path += ".ntlike";
        sources.Items[0]["size"] = "12";
        sources.Kernel = "linux-virtual";

        Assert.Equal(
            """
            kernel:
              default: linux-virtual
            sources:
            - default: true
              id: ubuntu-server
              path: ubuntu-server-minimal.ubuntu-server.ntlike.squashfs
              size: 12
              type: fsimage-layered
            version: 2

            """.ReplaceLineEndings("\n"),
            sources.ToString());
    }

    [Fact]
    public void Languages_and_variations_are_read_and_removed()
    {
        var source = InstallSources.Read(Desktop)!.Items[0];

        Assert.Equal(["de", "fr", ""], source.Languages);
        Assert.Equal(["minimal.enhanced-secureboot"], source.Variations);
        Assert.Equal(
            ["minimal", "minimal.de", "minimal.enhanced-secureboot", "minimal.enhanced-secureboot.de", "minimal.enhanced-secureboot.fr", "minimal.enhanced-secureboot.no-languages", "minimal.fr", "minimal.no-languages"],
            source.Layers().Order(StringComparer.Ordinal));
        source.Remove("variations");
        source.Languages = ["fr"];
        Assert.Equal(["fr"], source.Languages);
        source.Languages = [];

        Assert.Equal(["minimal"], source.Layers());
    }

    [Fact]
    public void Texts_without_systems_are_not_catalogues()
    {
        Assert.Null(InstallSources.Read(null));
        Assert.Null(InstallSources.Read("version: 2\n"));
        Assert.Null(InstallSources.Read("- a\n- b\n"));
    }
}
