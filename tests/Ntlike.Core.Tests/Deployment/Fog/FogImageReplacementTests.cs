using Ntlike.Core.Deployment.Fog.Capture;
using Ntlike.Core.Deployment.Fog.ModelDrivers;

namespace Ntlike.Core.Tests.Deployment.Fog;

/// <summary>Exécute le remplacement des dossiers dans un répertoire temporaire, y compris les pannes de renommage.</summary>
public sealed class FogImageReplacementTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("ntlike-swap-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Theory]
    [InlineData("dev")]
    [InlineData("/dev/ntlike-salle12.previous/")]
    [InlineData("salle12/../salle13")]
    public async Task Invalid_destinations_stop_before_any_transfer(string path)
    {
        using var shell = new FogDirectImageTests.LocalShell();
        var publisher = new FogImagePublisher(shell, _directory);
        var problems = new List<string>();
        var source = Image(Path.Combine(_directory, "source"), "nouvelle");

        await publisher.CheckAsync(source, path, false, problems.Add);
        Assert.Single(problems);
        await Assert.ThrowsAsync<ArgumentException>(() => publisher.PublishAsync(source, path));
        Assert.Empty(shell.Uploaded);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Failed_install_preserves_the_previous_image_and_the_retry_reuses_the_upload(bool interrupted, bool restoreFails)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var tools = FogDirectImageTests.LocalShell.FakeFree(_directory, 100);
        using var shell = new FogDirectImageTests.LocalShell { Programs = tools };
        var publisher = new FogImagePublisher(shell, _directory);
        var target = _directory + "/salle12";
        var staging = _directory + "/dev/ntlike-salle12";
        var previous = staging + ".previous";
        Image(interrupted ? previous : target, "ancienne");
        var source = Image(_directory + "/source", "nouvelle");

        // Refuser seulement la mise en place, puis éventuellement la restauration.
        var move = tools + "/mv";
        File.WriteAllText(move, """
            #!/bin/sh
            for src do
                case "$src" in -*) continue ;; esac
                case "$src" in
                    */dev/ntlike-salle12) echo panne-installation >&2; exit 42 ;;
                    */dev/ntlike-salle12.previous) if [ -f "$0.stop" ]; then exit 43; fi ;;
                esac
                break
            done
            exec /bin/mv "$@"

            """.ReplaceLineEndings("\n"));
        File.SetUnixFileMode(move, (UnixFileMode)0x1ED);
        if (restoreFails)
        {
            File.WriteAllText(move + ".stop", "");
        }

        var failure = await Assert.ThrowsAsync<FogServerShellException>(() => publisher.PublishAsync(source, "salle12"));
        if (restoreFails)
        {
            Assert.Contains(previous, failure.Message);
        }

        Assert.Equal("ancienne", File.ReadAllText((restoreFails ? previous : target) + "/d1p1.img"));
        Assert.Equal("nouvelle", File.ReadAllText(staging + "/d1p1.img"));
        File.Delete(move);
        Assert.Equal(0, await publisher.PublishAsync(source, "salle12"));
        Assert.Equal("nouvelle", File.ReadAllText(target + "/d1p1.img"));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_directory + "/dev"));
    }

    [Fact]
    public async Task A_directory_left_beside_a_live_image_is_never_discarded_silently()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var shell = new FogDirectImageTests.LocalShell { Programs = FogDirectImageTests.LocalShell.FakeFree(_directory, 100) };
        var publisher = new FogImagePublisher(shell, _directory);
        var target = Image(_directory + "/salle12", "active");
        var previous = Image(_directory + "/dev/ntlike-salle12.previous", "à vérifier");
        var source = Image(_directory + "/source", "nouvelle");

        var failure = await Assert.ThrowsAsync<FogServerShellException>(() => publisher.PublishAsync(source, "salle12"));
        Assert.Contains(previous, failure.Message);
        Assert.Empty(shell.Uploaded);
        Assert.Equal("active", File.ReadAllText(target + "/d1p1.img"));
        Assert.Equal("à vérifier", File.ReadAllText(previous + "/d1p1.img"));
    }

    [Fact]
    public async Task Distinct_paths_with_the_same_suggested_name_do_not_share_a_staging_folder()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var shell = new FogDirectImageTests.LocalShell { Programs = FogDirectImageTests.LocalShell.FakeFree(_directory, 100) };
        var publisher = new FogImagePublisher(shell, _directory);
        var other = Image(_directory + "/dev/ntlike-site-A", "autre");
        var source = Image(_directory + "/source", "juste");
        File.SetLastWriteTimeUtc(other + "/d1p1.img", File.GetLastWriteTimeUtc(source + "/d1p1.img"));

        await publisher.PublishAsync(source, "site/A");

        Assert.Equal("juste", File.ReadAllText(_directory + "/site/A/d1p1.img"));
        Assert.Equal("autre", File.ReadAllText(other + "/d1p1.img"));
    }

    private static string Image(string folder, string value)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(folder + "/d1p1.img", value);
        return folder;
    }
}
