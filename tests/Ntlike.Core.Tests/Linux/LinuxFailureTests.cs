using Ntlike.Core.Linux.Planning;

namespace Ntlike.Core.Tests.Linux;

public sealed class LinuxFailureTests
{
    [Theory]
    [InlineData("Disque absent.", "Lecture\nDisque absent.")]
    [InlineData("nothing provides libfoo.so.1 needed by bar-1.0-1.x86_64", "Error:\n Problem: conflicting requests\n  - nothing provides libfoo.so.1 needed by bar-1.0-1.x86_64\n(try to add '--skip-broken' to skip uninstallable packages)")]
    [InlineData("No match for argument: absent", "Failed to resolve the transaction:\nNo match for argument: absent\nYou can try to add to command line:\n  --skip-unavailable to skip unavailable packages")]
    [InlineData("Error: Unable to find a match: absent", "No match for argument: absent\nError: Unable to find a match: absent")]
    [InlineData("Problem: 1: nothing provides 'libfoo' needed by the to be installed bar-1.0", "Problem: 1: nothing provides 'libfoo' needed by the to be installed bar-1.0\n Solution 1: do not install bar-1.0\nChoose from above solutions by number or cancel [1/c/d/?] (c): c")]
    [InlineData(" bar : Depends: libfoo but it is not installable", "The following packages have unmet dependencies:\n bar : Depends: libfoo but it is not installable\nE: Unable to correct problems, you have held broken packages.")]
    [InlineData("dpkg: error processing package bar (--configure):", "dpkg: error processing package bar (--configure):\nErrors were encountered while processing:\n bar\nE: Sub-process /usr/bin/dpkg returned an error code (1)")]
    [InlineData("error: target not found: absent", "error: target not found: absent")]
    [InlineData("E: Sub-process /usr/bin/dpkg returned an error code (1)", "E: Sub-process /usr/bin/dpkg returned an error code (1)")]
    public void The_line_that_explains_a_failure_is_kept(string expected, string output)
    {
        var failure = new LinuxFailure();
        foreach (var line in output.Split('\n'))
        {
            failure.Add(line, isShown: true);
        }

        failure.Add("##ntlike progress 12", isShown: false);
        failure.Add(" ", isShown: true);
        Assert.Equal(expected.Trim() + " (code 1)", failure.Explain(1).Trim());
    }

    [Fact]
    public void A_full_disk_is_named()
    {
        var failure = new LinuxFailure();
        failure.Add("##ntlike warning tar: No space left on device", isShown: false);
        Assert.Equal("Disque plein. (code 2)", failure.Explain(2));
        Assert.Equal("(code 3)", new LinuxFailure().Explain(3));
    }
}
