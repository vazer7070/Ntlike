using Ntlike.Core.Linux;
using Ntlike.Core.Linux.FirstBoot;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.Linux;

/// <summary>Répartition des étapes des modules par système et par moment.</summary>
public sealed class LinuxWorkTests
{
    private static readonly LinuxImageInfo Image = new()
    {
        Kind = LinuxImageKind.Casper,
        Family = LinuxFamily.Debian,
        Layers = [new LinuxLayer("a", 0, 1), new LinuxLayer("a.b", 1, 1)],
        Variants = [new LinuxVariant { Id = "petit", Layers = ["a"] }, new LinuxVariant { Id = "grand", Layers = ["a", "a.b"] }],
        LiveLayers = ["a"],
    };

    [Fact]
    public void Steps_follow_their_stage_and_moment()
    {
        var preset = new Preset { System = PresetSystem.Linux };
        preset.Linux.Image.ModifyLive = true;
        var work = LinuxPlanBuilder.Collect(Context(preset), [new Sample()]);

        Assert.Equal(["petit", "grand", "live"], work.Targets.Select(t => t.Target.Id));
        Assert.Equal(["retrait", "ajout", "first-boot", "fin"], work.Targets[0].Steps.Select(s => s.Name));
        Assert.Equal(["retrait", "ajout", "first-boot", "fin"], work.Targets[1].Steps.Select(s => s.Name));
        Assert.Equal(["retrait", "ajout", "fin"], work.Targets[2].Steps.Select(s => s.Name));

        // Sans réponses de NTLike, « installation » se fait au premier démarrage.
        Assert.Empty(work.Install);
        Assert.Equal(["console=ttyS0"], work.Content.KernelParameters);
    }

    [Fact]
    public void First_boot_steps_carry_their_secrets_apart()
    {
        var context = Context(new Preset { System = PresetSystem.Linux });
        var step = LinuxFirstBoot.Embed(context, [new LinuxStep { Name = "jonction", Title = "Jonction", Body = "true", Secrets = new Dictionary<string, string> { ["MOT"] = "très secret" } }]);

        Assert.Contains("/var/lib/ntlike/run.sh", step.Body, StringComparison.Ordinal);
        Assert.Contains("ntl_first_boot_enable", step.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("très secret", step.Body, StringComparison.Ordinal);
        var (_, secret) = Assert.Single(step.Secrets);
        Assert.Equal("MOT=" + Convert.ToBase64String("très secret"u8) + "\n", secret);
    }

    private static LinuxPlanContext Context(Preset preset) => new(TestContexts.Create(preset, kind: null), Image);

    private sealed class Sample : LinuxModule
    {
        public override string Section => "sample";

        public override IEnumerable<LinuxStep> Plan(LinuxPlanContext context) =>
        [
            Step("fin", LinuxStage.Finish),
            Step("ajout", LinuxStage.Install),
            Step("demarrage", LinuxStage.Software, LinuxMoment.FirstBoot),
            Step("installation", LinuxStage.Settings, LinuxMoment.Install),
            Step("retrait", LinuxStage.Remove),
        ];

        public override void PlanMedia(LinuxMediaContent content, LinuxPlanContext context) => content.KernelParameters.Add("console=ttyS0");

        private static LinuxStep Step(string name, LinuxStage stage, LinuxMoment moment = LinuxMoment.Image) =>
            new() { Name = name, Title = name, Body = "true", Stage = stage, Moment = moment };
    }
}
