using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Validation;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.Linux;

/// <summary>Étapes d'un module pour une image d'exemple, sans construire tout le plan.</summary>
internal static class LinuxPlans
{
    public static IReadOnlyList<LinuxStep> Steps(LinuxModule module, Action<LinuxOptions> change, LinuxImageInfo? image = null, ISecretResolver? secrets = null)
    {
        var preset = new Preset { Name = "Essai", System = PresetSystem.Linux };
        change(preset.Linux);
        var request = new BuildRequest { SourcePath = "/images/x.iso", WorkspaceRoot = "/travail", LinuxImage = image ?? LinuxSamples.UbuntuServer() };
        var common = new PlanContext(preset, request, new WorkspaceLayout(request.WorkspaceRoot), secrets ?? new SecretResolver(), new DefaultToolLocator(), new NoPlanInputs());
        var context = new LinuxPlanContext(common, request.LinuxImage!);
        var steps = context.PlanFor(context.Targets[0], [module]);
        Assert.DoesNotContain(common.Issues, i => i.Severity == IssueSeverity.Error);
        return steps;
    }
}
