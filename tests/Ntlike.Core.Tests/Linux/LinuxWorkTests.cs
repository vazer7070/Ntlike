using Ntlike.Core.Linux;
using Ntlike.Core.Linux.FirstBoot;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Linux.Scripts;
using Ntlike.Core.Linux.Software;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.Linux.Hosts;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Tests.Shared;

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
        Assert.Equal(["retrait", "ajout", "first-boot", "fin", "build-identity"], work.Targets[0].Steps.Select(s => s.Name));
        Assert.Equal(["retrait", "ajout", "first-boot", "fin", "build-identity"], work.Targets[1].Steps.Select(s => s.Name));
        Assert.Equal(["retrait", "ajout", "fin"], work.Targets[2].Steps.Select(s => s.Name));

        // Sans réponses de NTLike, « installation » se fait au premier démarrage.
        Assert.Empty(work.Install);
        Assert.Equal(["console=ttyS0"], work.Content.KernelParameters);
    }

    /// <summary>L'ISO d'Ubuntu Server porte deux systèmes, celui du bureau quatre ou plus : le choix de l'installeur ne change pas ce que le preset a demandé.</summary>
    [Theory]
    [InlineData("linux-poste-bureautique")]
    [InlineData("linux-poste-domaine")]
    [InlineData("linux-reference-fog")]
    [InlineData("linux-salle-de-classe")]
    [InlineData("linux-serveur-minimal")]
    public void Every_installed_system_receives_the_same_steps(string template)
    {
        foreach (var image in new[] { LinuxSamples.UbuntuServer(), LinuxSamples.UbuntuDesktop() })
        {
            foreach (var isWritten in new[] { true, false })
            {
                var preset = PresetTemplates.Create(template);
                preset.Linux.Image.Variants.Clear();
                preset.Linux.Image.Languages.Clear();
                preset.Linux.Install.Enabled = isWritten;
                preset.Linux.Scripts.Items.AddRange(Enum.GetValues<LinuxScriptMoment>().Select(m => new LinuxScriptItem { Name = m.ToString(), Content = "true", Moment = m }));
                preset.Linux.Software.Items.AddRange(new[] { LinuxMoment.Image, LinuxMoment.Install, LinuxMoment.FirstBoot }.Select(m => new LinuxSoftwareItem { Name = $"logiciel {m}", Source = $"paquet-{(int)m}", Moment = m }));
                var context = new LinuxPlanContext(Context(preset).Common, image);

                var plans = context.Targets.Where(t => t.Kind == LinuxTargetKind.Installed).Select(t => context.PlanFor(t, LinuxModules.All).Select(s => $"{s.Moment} {s.Name}").ToList()).ToList();
                Assert.True(plans.Count > 1, $"{image.Name} : {plans.Count} système");
                Assert.All(plans, p => Assert.Equal(plans[0], p));
                Assert.Contains(plans[0], s => s.StartsWith("FirstBoot script-", StringComparison.Ordinal));

                var work = LinuxPlanBuilder.Collect(new LinuxPlanContext(Context(preset).Common, image), LinuxModules.All);
                Assert.All(
                    work.Targets.Where(t => t.Target.Kind == LinuxTargetKind.Installed),
                    t => Assert.Contains($"Script « {LinuxScriptMoment.FirstBoot} »", Assert.Single(t.Steps, s => s.Name == "first-boot").Body, StringComparison.Ordinal));
            }
        }
    }

    [Fact]
    public void First_boot_steps_carry_their_secrets_apart()
    {
        var context = Context(new Preset { System = PresetSystem.Linux });
        var step = LinuxFirstBoot.Embed(context, [new LinuxStep { Name = "jonction", Title = "Jonction", Body = "true", Secrets = new Dictionary<string, string> { ["MOT"] = "très secret" } }]);

        Assert.Contains("/var/lib/ntlike/run.sh", step.Body, StringComparison.Ordinal);
        Assert.Contains("ntl_first_boot_enable", step.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("très secret", step.Body, StringComparison.Ordinal);
        Assert.Equal(KeyValuePair.Create("MOT_jonction", "très secret"), Assert.Single(step.Secrets));
        Assert.Contains("ntl_write_secrets '/var/lib/ntlike/secrets/001-jonction' 0600 MOT=MOT_jonction", step.Body, StringComparison.Ordinal);
    }

    [Fact]
    public void Long_or_strange_names_stay_valid_step_names()
    {
        var context = Context(new Preset { System = PresetSystem.Linux });

        Assert.Equal("001-" + new string('a', 60), context.Script(new LinuxStep { Name = new string('a', 300), Title = "x", Body = "true" }).Name);
        Assert.Equal("002-l-agent-d--t", context.Script(new LinuxStep { Name = "l'agent d'été", Title = "x", Body = "true" }).Name);
    }

    /// <summary>L'image d'un support d'essai est aussi celle du poste installé : ses étapes n'y sont ni exécutées ni effacées.</summary>
    [Theory]
    [InlineData("", 1)]
    [InlineData("/run/live", 0)]
    [InlineData("/run/initramfs/live", 0)]
    [InlineData("/run/archiso", 0)]
    public void First_boot_steps_wait_for_the_installed_system(string live, int executed)
    {
        if (!LinuxMachine.IsUsable)
        {
            return;
        }

        using var trial = new LinuxStepTrial();
        var files = LinuxPayload.Files(Context(new Preset { System = PresetSystem.Linux }), [new LinuxStep { Name = "a", Title = "A", Body = "echo fait >>\"$TEMOIN\"" }]);
        foreach (var file in files.Where(f => f.Content is not null))
        {
            trial.WithFile("/ntlike/" + file.Path, file.Content!);
        }

        var before = Directory.GetFileSystemEntries(trial.In("/ntlike"), "*", SearchOption.AllDirectories);
        var (code, text) = LinuxMachine.Run(
            $"TEMOIN={trial.In("/temoin")} NTL_MOMENT=firstboot NTL_HOLD=0 unshare --mount --propagation private -- bash -c 'mount -t tmpfs essai /run && mkdir -p /run/x{live} {live} && bash {trial.In("/ntlike/run.sh")} {trial.In("/journaux")}'");

        Assert.True(code == 0, text);
        Assert.Equal(executed == 1, File.Exists(trial.In("/temoin")));
        Assert.Equal(executed == 1, Directory.Exists(trial.In("/journaux")));
        if (executed == 0)
        {
            Assert.Equal(before, Directory.GetFileSystemEntries(trial.In("/ntlike"), "*", SearchOption.AllDirectories));
        }
    }

    /// <summary>Le réseau est attendu une fois, puis plus du tout ; les autres étapes ont lieu et l'écran de connexion est rendu.</summary>
    [Fact]
    public void First_boot_steps_do_not_wait_again_for_an_absent_network()
    {
        if (!LinuxMachine.IsUsable)
        {
            return;
        }

        using var trial = new LinuxStepTrial();
        var preset = new Preset { System = PresetSystem.Linux };
        preset.Linux.FirstBoot.NetworkTimeoutSeconds = 3;
        LinuxStep Step(string name, bool needsNetwork) => new() { Name = name, Title = name, NeedsNetwork = needsNetwork, ContinueOnError = true, Body = needsNetwork ? "echo \"délai $NTL_NETWORK_TIMEOUT\" >>\"$TEMOIN\"\nntl_network_wait || ntl_fail 'Réseau absent.'" : "echo fait >>\"$TEMOIN\"" };
        foreach (var file in LinuxPayload.Files(Context(preset), [Step("a", true), Step("b", true), Step("c", false), Step("d", true)]).Where(f => f.Content is not null))
        {
            trial.WithFile("/ntlike/" + file.Path, file.Content!);
        }

        var (code, text) = LinuxMachine.Run(
            $"TEMOIN={trial.In("/temoin")} NTL_MOMENT=firstboot NTL_HOLD=0 unshare --net --mount --propagation private -- bash {trial.In("/ntlike/run.sh")} {trial.In("/journaux")}");

        Assert.Equal(1, code);
        Assert.True(File.Exists(trial.In("/temoin")), text);
        Assert.Equal(["délai 0", "délai 0", "fait", "délai 0"], File.ReadAllLines(trial.In("/temoin")));
        Assert.Contains("Terminé avec des échecs.", text, StringComparison.Ordinal);
        Assert.False(Directory.Exists(trial.In("/ntlike")));
    }

    /// <summary>Ce que l'installation a déjà fait est passé et dit, sans attendre le réseau.</summary>
    [Theory]
    [InlineData(false, "fait")]
    [InlineData(true, null)]
    public void First_boot_steps_done_at_the_installation_are_skipped(bool isInstalled, string? expected)
    {
        if (!LinuxMachine.IsUsable)
        {
            return;
        }

        using var trial = new LinuxStepTrial();
        var step = new LinuxStep { Name = "a", Title = "Étape", NeedsNetwork = isInstalled, SkipWhenInstalled = true, Body = "echo fait >>\"$TEMOIN\"" };
        foreach (var file in LinuxPayload.Files(Context(new Preset { System = PresetSystem.Linux }), [step]).Where(f => f.Content is not null))
        {
            trial.WithFile("/ntlike/" + file.Path, file.Content!);
        }

        if (isInstalled)
        {
            trial.WithFile("/ntlike/installed", string.Empty);
        }

        var clock = System.Diagnostics.Stopwatch.StartNew();
        var (code, text) = LinuxMachine.Run(
            $"TEMOIN={trial.In("/temoin")} NTL_MOMENT=firstboot NTL_HOLD=0 unshare --net --mount --propagation private -- bash {trial.In("/ntlike/run.sh")} {trial.In("/journaux")}");

        Assert.True(code == 0, text);
        Assert.Equal(expected, File.Exists(trial.In("/temoin")) ? File.ReadAllText(trial.In("/temoin")).Trim() : null);
        Assert.Equal(isInstalled, text.Contains("[1/1] Étape : ignorée (déjà fait à l'installation)", StringComparison.Ordinal));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(60), text);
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
