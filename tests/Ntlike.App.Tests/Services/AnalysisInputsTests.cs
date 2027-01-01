using Ntlike.App.Services.Integrate;
using Ntlike.Tests.Shared;

namespace Ntlike.App.Tests.Services;

public class AnalysisInputsTests
{
    [Fact]
    public void Analysis_SaysAllThatTheDiskSays()
    {
        Assert.Contains(nameof(AnalysisInputs), PlanInputsGuard.Types(typeof(AnalysisInputs).Assembly));
        Assert.Empty(PlanInputsGuard.Missing(typeof(AnalysisInputs).Assembly));
    }
}
