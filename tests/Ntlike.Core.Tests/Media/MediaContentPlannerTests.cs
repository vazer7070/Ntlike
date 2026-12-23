using Ntlike.Core.Files;
using Ntlike.Core.Media;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Media;

public class MediaContentPlannerTests
{
    private const string Root = @"C:\NTLike\Media";

    private static PlanContext Context(MediaOptions media, IPlanInputs? inputs = null, BuildRequest? request = null) =>
        TestContexts.Create(new Preset { Name = "Test", Media = media }, request, kind: null, inputs: inputs);

    [Fact]
    public void Nothing_is_planned_without_media_options()
    {
        Assert.Empty(MediaContentPlanner.Apply(Context(new MediaOptions())));
    }

    [Fact]
    public void Removals_come_before_copies_and_setup_files()
    {
        var inputs = new InMemoryPlanInputs().AddBytes(@"D:\Extra\outil.exe", [1]).AddBytes(@"D:\Doc\lisezmoi.txt", [1]).AddBytes(@"D:\Doc\sub\a.txt", [1]);
        var context = Context(
            new MediaOptions
            {
                RemovePaths = [@"sources\sxs\*.cab", "support"],
                Files =
                [
                    new MediaFile { Source = @"D:\Extra\outil.exe", Destination = @"Outils\" },
                    new MediaFile { Source = @"D:\Extra\outil.exe", Destination = "." },
                    new MediaFile { Source = @"D:\Doc", Destination = "." },
                    new MediaFile { Source = @"D:\Doc", Destination = "Documentation" },
                    new MediaFile { Source = @"D:\absent", Destination = "x", Enabled = false },
                ],
                EditionConfig = new EditionConfigOptions { EditionId = "Professional", Channel = LicenseChannel.Volume, VolumeLicense = true },
                SetupProductKey = "aaaaa-bbbbb-ccccc-ddddd-eeeee",
            },
            inputs);

        var step = Assert.Single(MediaContentPlanner.Apply(context));

        PlanAssert.WellFormed([step], context.Issues);
        Assert.Equal(PlanPhase.Media, step.Phase);
        var removal = Assert.IsType<PowerShellAction>(step.Actions[0]);
        ScriptChecks.AssertPowerShell51(removal.Script);
        Assert.Contains(@"Folder = 'sources\sxs'; Name = '*.cab'", removal.Script);
        Assert.Contains("Folder = ''; Name = 'support'", removal.Script);
        Assert.Equal(
            [Root + @"\Outils\outil.exe", Root + @"\outil.exe", Root, Root + @"\Documentation"],
            step.Actions.OfType<CopyAction>().Select(c => c.Destination));
        var files = step.Actions.OfType<WriteTextFileAction>().ToList();
        Assert.Equal((Root + @"\sources\ei.cfg", "[EditionID]\r\nProfessional\r\n[Channel]\r\nVolume\r\n[VL]\r\n1\r\n", false), (files[0].Path, files[0].Content, files[0].Sensitive));
        Assert.Equal((Root + @"\sources\PID.txt", "[PID]\r\nValue=AAAAA-BBBBB-CCCCC-DDDDD-EEEEE\r\n", true), (files[1].Path, files[1].Content, files[1].Sensitive));
        Assert.All(step.Actions.OfType<PowerShellAction>(), a => Assert.DoesNotContain("BBBBB", a.Script, StringComparison.OrdinalIgnoreCase));
        Assert.Empty(context.Issues);
    }

    [Theory]
    [InlineData(@"D:\outil.exe", "Outils", true, true)]
    [InlineData(@"D:\outil.exe", @"Outils\", false, false)]
    [InlineData(@"D:\outil.exe", @"Outils\essai.exe", true, false)]
    [InlineData(@"D:\Doc", "Outils", false, false)]
    public void File_goes_into_an_existing_folder_of_the_media(string source, string destination, bool intoExisting, bool warned)
    {
        var inputs = new InMemoryPlanInputs().AddBytes(@"D:\outil.exe", [1]).AddBytes(@"D:\Doc\a.txt", [1]);
        var context = Context(new MediaOptions { Files = [new MediaFile { Source = source, Destination = destination }] }, inputs);

        var copy = Assert.Single(MediaContentPlanner.Apply(context).ToList().ActionsOf<CopyAction>());

        Assert.Equal(intoExisting, copy.IntoExistingFolder);
        Assert.Equal(warned ? ["NTL-FILE-007"] : [], context.Issues.Select(i => i.Code));
    }

    [Fact]
    public void Edition_config_without_edition_lets_the_user_choose()
    {
        Assert.Equal("[Channel]\r\nRetail\r\n[VL]\r\n0\r\n", MediaContentPlanner.BuildEditionConfig(new EditionConfigOptions()));
        Assert.StartsWith("[Channel]\r\nOEM", MediaContentPlanner.BuildEditionConfig(new EditionConfigOptions { Channel = LicenseChannel.Oem }));
    }

    [Fact]
    public void Risky_content_is_a_warning_and_impossible_content_an_error()
    {
        var context = Context(
            new MediaOptions
            {
                RemovePaths = [@"efi\boot", "..", @"a*\b"],
                Files =
                [
                    new MediaFile { Source = @"D:\boot.wim", Destination = @"sources\boot.wim" },
                    new MediaFile { Source = @"D:\absent.txt", Destination = "a.txt" },
                    new MediaFile { Source = @"D:\boot.wim", Destination = @"C:\x" },
                    new MediaFile { Source = @"D:\boot.wim", Destination = "autounattend.xml" },
                ],
                SetupProductKey = "abc",
            },
            new InMemoryPlanInputs().AddBytes(@"D:\boot.wim", [1]));
        context.Preset.Unattend.Enabled = true;

        var step = Assert.Single(MediaContentPlanner.Apply(context));

        Assert.Equal(2, step.Actions.OfType<CopyAction>().Count());
        Assert.Equal(
        [
            (IssueSeverity.Warning, MediaIssues.CriticalFile, "media.removePaths[0]"),
            (IssueSeverity.Error, MediaIssues.InvalidPath, "media.removePaths[1]"),
            (IssueSeverity.Error, MediaIssues.InvalidPath, "media.removePaths[2]"),
            (IssueSeverity.Warning, MediaIssues.CriticalFile, "media.files[0]"),
            (IssueSeverity.Error, MediaIssues.ContentSourceNotFound, "media.files[1]"),
            (IssueSeverity.Error, MediaIssues.InvalidPath, "media.files[2]"),
            (IssueSeverity.Warning, MediaIssues.AnswerFileReplaced, "media.files[3]"),
            (IssueSeverity.Error, MediaIssues.InvalidProductKey, "media.setupProductKey"),
        ],
        context.Issues.Select(i => (i.Severity, i.Code, i.Path!)));
        Assert.All(context.Issues, i => Assert.InRange(i.Message.Length, 1, 120));
    }

    [Fact]
    public void Media_content_needs_a_media_source()
    {
        var context = Context(new MediaOptions { RemovePaths = ["support"] }, request: TestContexts.WimRequest());

        Assert.Empty(MediaContentPlanner.Apply(context));
        Assert.Equal(MediaIssues.ContentWithoutMedia, Assert.Single(context.Issues).Code);
    }

    [Fact]
    public void Other_media_receive_the_same_files_but_keep_their_boot_files()
    {
        var context = Context(
            new MediaOptions { RemovePaths = [@"sources\boot.wim", "support"], Files = [new MediaFile { Source = @"D:\a.txt", Destination = "a.txt" }], EditionConfig = new EditionConfigOptions() },
            new InMemoryPlanInputs().AddBytes(@"D:\a.txt", [1]));

        var actions = MediaContentPlanner.ActionsFor(context, @"C:\Kit\Media");

        Assert.DoesNotContain("boot.wim", Assert.IsType<PowerShellAction>(actions[0]).Script);
        Assert.Equal(@"C:\Kit\Media\a.txt", Assert.Single(actions.OfType<CopyAction>()).Destination);
        Assert.Empty(actions.OfType<WriteTextFileAction>());
        Assert.Empty(context.Issues);
    }

    /// <summary>Un chemin précédé de « ! » reste sur le support, même dans un dossier retiré.</summary>
    [Fact]
    public void Kept_paths_are_not_removed()
    {
        var context = Context(new MediaOptions { RemovePaths = ["boot", @"!boot\BCD", @"! boot\*.sdi", @"!boot\etfsboot.com", "!C:\\x"] });

        var script = Assert.IsType<PowerShellAction>(Assert.Single(Assert.Single(MediaContentPlanner.Apply(context)).Actions)).Script;

        ScriptChecks.AssertPowerShell51(script);
        Assert.Contains("Folder = 'boot'; Name = '*.sdi'", script, StringComparison.Ordinal);
        Assert.DoesNotContain("'!", script, StringComparison.Ordinal);
        Assert.Equal([(IssueSeverity.Error, MediaIssues.InvalidPath, "media.removePaths[4]")], context.Issues.Select(i => (i.Severity, i.Code, i.Path!)));
        Assert.Equal(["NTL-MEDIA-123"], PresetValidator.Validate(context.Preset).Where(i => i.Path?.StartsWith("media", StringComparison.Ordinal) == true).Select(i => i.Code));
    }

    [PowerShellFact]
    public void Removal_script_deletes_matching_items_even_when_read_only()
    {
        var directory = Directory.CreateTempSubdirectory("ntlike-media-");
        try
        {
            string At(params string[] parts) => Path.Combine([directory.FullName, .. parts]);
            Directory.CreateDirectory(At("sources", "sxs"));
            Directory.CreateDirectory(At("support", "tools"));
            Directory.CreateDirectory(At("support", "logs", "tout"));
            foreach (var file in new[] { At("sources", "sxs", "a.cab"), At("sources", "sxs", "b.txt"), At("support", "tools", "c.exe"), At("support", "tools", "garde.txt"), At("support", "logs", "tout", "d.txt") })
            {
                File.WriteAllText(file, "x");
                File.SetAttributes(file, FileAttributes.ReadOnly);
            }

            var script = ImageScripts.Build(
                "Media/RemoveMediaFiles.ps1",
                ("NtlRoot", directory.FullName),
                ("NtlPaths", new[]
                {
                    new PsObject(("Folder", Path.Combine("sources", "sxs")), ("Name", "*.cab")),
                    new PsObject(("Folder", string.Empty), ("Name", "support")),
                    new PsObject(("Folder", "absent"), ("Name", "x")),
                }),
                ("NtlKeep", new[]
                {
                    new PsObject(("Folder", Path.Combine("support", "tools")), ("Name", "g*.txt")),
                    new PsObject(("Folder", "support"), ("Name", "logs")),
                }));
            var result = PwshRunner.Run(script);

            Assert.True(result.Succeeded, result.Output);
            Assert.False(File.Exists(At("sources", "sxs", "a.cab")));
            Assert.True(File.Exists(At("sources", "sxs", "b.txt")));
            var left = Directory.GetFiles(directory.FullName, "*", SearchOption.AllDirectories);
            Assert.Equal(new[] { At("sources", "sxs", "b.txt"), At("support", "logs", "tout", "d.txt"), At("support", "tools", "garde.txt") }, left.Order(StringComparer.Ordinal));
            Assert.All(left, f => File.SetAttributes(f, FileAttributes.Normal));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
