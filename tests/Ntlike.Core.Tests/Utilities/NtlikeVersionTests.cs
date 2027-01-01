using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Registry;
using Ntlike.Core.Reports;
using Ntlike.Core.Tests.Execution;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Tests.Utilities;

public class NtlikeVersionTests
{
    [Theory]
    [InlineData("0.1.0+3fd8e2d85a0c4b1f9e7d6c5b4a39281706f5e4d3", "0.1.0+3fd8e2d8", "0.1.0 (3fd8e2d8)")]
    [InlineData("0.1.0", "0.1.0", "0.1.0")]
    [InlineData("0.1.0+", "0.1.0", "0.1.0")]
    [InlineData("0.1.0+local", "0.1.0", "0.1.0")]
    public void The_commit_is_kept_when_it_is_known(string informational, string version, string shown)
    {
        Assert.Equal(version, NtlikeVersion.Shorten(informational));
        Assert.Equal(shown, NtlikeVersion.Display(version));
    }

    [Theory]
    [InlineData("0.1.0+3fd8e2d8", "NTLike 0.1.0 (3fd8e2d8)")]
    [InlineData("0.1.0", "NTLike 0.1.0<")]
    public void The_report_shows_the_commit(string version, string expected) =>
        Assert.Contains(expected, BuildReportHtml.Render(new BuildReport { Id = "20270101-080000-ABCDEF", Version = version }), StringComparison.Ordinal);

    /// <summary>La version est écrite dans l'image : sans cela, aucun programme ne reprendrait la construction d'un autre.</summary>
    [Fact]
    public void The_commit_does_not_change_a_step()
    {
        static string Of(string version) => StepFingerprint.Of(TestPlans.Step("identity", new ApplyRegistryAction([RegistryOperation.SetString(BuildIdentity.RegistryKey, "Version", version)])));

        Assert.Equal(Of(NtlikeVersion.Number), Of(NtlikeVersion.Current));
        Assert.NotEqual(Of("0.0.9"), Of(NtlikeVersion.Current));
    }
}
