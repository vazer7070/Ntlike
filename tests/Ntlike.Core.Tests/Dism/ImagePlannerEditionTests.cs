using Ntlike.Core.Dism;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.Media;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Dism;

public class ImagePlannerEditionTests
{
    private const string Mount = @"C:\NTLike\Mount\Install";
    private const string PrivateKey = "ABCDE-FGHJK-LMNPQ-RSTUV-WXYZ2";

    private static PlanContext Context(string? edition, string? key, WimImageInfo? info = null) =>
        TestContexts.Create(new Preset { Name = "Test", Settings = new SystemSettingsOptions { Edition = edition, ProductKey = key } }, info: info ?? TestContexts.Windows11Pro(1));

    private static WimImageInfo Server(string edition) => new() { Index = 1, Name = "Serveur", EditionId = edition, InstallationType = "Server", Build = 26100, Architecture = ImageArchitecture.Amd64 };

    [Fact]
    public void Edition_is_changed_offline_and_the_following_modules_see_the_new_one()
    {
        var context = Context("Enterprise", null);

        var step = Assert.Single(ImagePlanner.SetEdition(context));

        PlanAssert.WellFormed([step], context.Issues);
        var script = Assert.IsType<PowerShellAction>(Assert.Single(step.Actions)).Script;
        ScriptChecks.AssertPowerShell51(script);
        Assert.Contains($"$NtlMount = '{Mount}'", script);
        Assert.Contains("$NtlEdition = 'Enterprise'", script);
        Assert.Contains("/Get-TargetEditions", script);
        Assert.Equal("Enterprise", context.Target!.Info!.EditionId);
        Assert.Equal("Windows 11 Pro", context.Target.Info.Name);
        Assert.Equal(Mount, context.Target.MountDirectory);
    }

    [Fact]
    public void Current_edition_needs_no_change()
    {
        Assert.Empty(ImagePlanner.SetEdition(Context("professional", null)));
        Assert.Empty(ImagePlanner.SetEdition(Context(null, " ")));
    }

    [Fact]
    public void Published_keys_use_dism_and_private_keys_stay_out_of_command_lines()
    {
        var published = Assert.Single(ImagePlanner.SetEdition(Context(null, "W269N-WFGWX-YVC9B-4J6C9-T83GX")));
        Assert.StartsWith($"/Image:\"{Mount}\" /Set-ProductKey:W269N-WFGWX-YVC9B-4J6C9-T83GX ", Assert.IsType<RunProcessAction>(Assert.Single(published.Actions)).Arguments);

        var step = Assert.Single(ImagePlanner.SetEdition(Context(null, PrivateKey.ToLowerInvariant())));
        PlanAssert.WellFormed([step]);
        var file = Assert.IsType<WriteTextFileAction>(step.Actions[0]);
        Assert.Equal((PrivateKey, true), (file.Content, file.Sensitive));
        var script = Assert.IsType<PowerShellAction>(step.Actions[1]).Script;
        ScriptChecks.AssertPowerShell51(script);
        Assert.DoesNotContain(PrivateKey, script);
        Assert.Contains("Set-WindowsProductKey", script);
        Assert.Equal(file.Path, Assert.IsType<DeletePathAction>(Assert.Single(step.Finally)).Path);
    }

    [Theory]
    [InlineData(null, "TVRH6-WHNXV-R9WG3-9XRFY-MY832", false)]
    [InlineData(PrivateKey, PrivateKey, true)]
    public void Evaluation_of_windows_server_is_converted_on_the_computer(string? key, string expected, bool secret)
    {
        var context = Context("ServerStandard", key, Server("ServerStandardEval"));

        Assert.Empty(ImagePlanner.SetEdition(context));

        Assert.Empty(context.Issues);
        Assert.True(context.Contributions.RebootRequired);
        var hook = Assert.Single(context.Contributions.SetupCompleteHooks);
        Assert.Equal(secret, hook.ContainsSecret);
        ScriptChecks.AssertPowerShell40(hook.PowerShell);
        ScriptChecks.AssertNoAutomaticScriptLogging(hook.PowerShell);
        // La clé est seule entre ses apostrophes : le générateur la sort du script (PostSetupHook.Secrets).
        Assert.Contains($"' /ProductKey:' + '{expected}' + ' /AcceptEula /Quiet /NoRestart'", hook.PowerShell);
        Assert.Equal([expected], hook.Secrets);
        Assert.Contains("Request-NtlikeReboot", hook.PowerShell);
    }

    [Fact]
    public void Invalid_values_are_errors()
    {
        var context = Context("Windows 11 Pro", "abc");
        Assert.Empty(ImagePlanner.SetEdition(context));
        Assert.Equal([ImagePlanner.ProductKeyInvalid, ImagePlanner.EditionInvalid], context.Issues.Select(i => i.Code));

        var evaluation = Context("ServerContoso", null, Server("ServerStandardEval"));
        Assert.Empty(ImagePlanner.SetEdition(evaluation));
        Assert.Equal(ImagePlanner.EvaluationKeyMissing, Assert.Single(evaluation.Issues).Code);
        Assert.All(context.Issues.Concat(evaluation.Issues), i =>
        {
            Assert.Equal(IssueSeverity.Error, i.Severity);
            Assert.InRange(i.Message.Length, 1, 120);
        });
    }

    [UnixPowerShellFact]
    public void Script_refuses_an_edition_that_the_image_cannot_become()
    {
        var directory = Directory.CreateTempSubdirectory("ntlike-edition-");
        try
        {
            var log = Path.Combine(directory.FullName, "appels.txt");
            var dism = Path.Combine(directory.FullName, "dism.sh");
            File.WriteAllText(dism, $$"""
                #!/bin/sh
                echo "$*" >> '{{log}}'
                case "$*" in
                  *Get-CurrentEdition*) echo "Current Edition : Professional";;
                  *Get-TargetEditions*) echo "Target Edition : Education"; echo "Target Edition : Enterprise";;
                esac
                """.ReplaceLineEndings("\n"));
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(dism, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

            PwshResult Run(string edition)
            {
                var context = TestContexts.Create(
                    new Preset { Name = "Test", Settings = new SystemSettingsOptions { Edition = edition } },
                    tools: new TestTools { DismPath = dism },
                    info: TestContexts.Windows11Pro(1));
                return PwshRunner.Run(((PowerShellAction)Assert.Single(ImagePlanner.SetEdition(context)).Actions[0]).Script);
            }

            var accepted = Run("Enterprise");
            Assert.True(accepted.Succeeded, accepted.Output);
            Assert.Contains("/Set-Edition:Enterprise", File.ReadAllText(log));

            var refused = Run("Core");
            Assert.False(refused.Succeeded);
            Assert.Contains("Education, Enterprise", refused.Output.ReplaceLineEndings(" "));
            Assert.DoesNotContain("/Set-Edition:Core", File.ReadAllText(log));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
