using Ntlike.Core.Dism;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Validation;
using static Ntlike.Core.Tests.Dism.Planning.DismPlanKit;

namespace Ntlike.Core.Tests.Dism.Planning;

public class ApplySettingsTests
{
    private const string Image = @"/Image:""C:\NTLike\Mount\Install""";

    private static PlanContext Context(Action<SystemSettingsOptions> configure, BuildRequest? request = null, IPlanInputs? inputs = null)
    {
        var preset = new Preset { Name = "Test" };
        configure(preset.Settings);
        return TestContexts.Create(preset, request, ImageTargetKind.Install, index: 6, inputs: inputs);
    }

    [Fact]
    public void AllInternationalSettings_AreAppliedInOrderWithScratchDirectory()
    {
        var context = Context(s =>
        {
            s.TimeZone = "Romance Standard Time";
            s.InputLocale = "040c:0000040c";
            s.UserLocale = "fr-FR";
            s.SystemLocale = "fr-FR";
            s.UILanguage = "fr-FR";
            s.AllIntl = "fr-FR";
        });

        var step = Assert.Single(ImagePlanner.ApplySettings(context));

        Assert.StartsWith("install#6:settings.intl:", step.Id, StringComparison.Ordinal);
        Assert.Equal(PlanPhase.Settings, step.Phase);
        Assert.Equal("install.wim #6 — Windows 11 Pro", step.TargetLabel);
        Assert.Equal(
            [
                $"{Image} /Set-AllIntl:fr-FR {Log} {Scratch}",
                $"{Image} /Set-UILang:fr-FR {Log} {Scratch}",
                $"{Image} /Set-SysLocale:fr-FR {Log} {Scratch}",
                $"{Image} /Set-UserLocale:fr-FR {Log} {Scratch}",
                $"{Image} /Set-InputLocale:040c:0000040c {Log} {Scratch}",
                $@"{Image} /Set-TimeZone:""Romance Standard Time"" {Log} {Scratch}",
            ],
            new[] { step }.DismArguments());
        Assert.Empty(context.Issues);
    }

    [Fact]
    public void NoSettings_ProducesNoStep()
    {
        var context = Context(_ => { });

        Assert.Empty(ImagePlanner.ApplySettings(context));
    }

    [Fact]
    public void BlankValues_AreIgnoredAndValuesTrimmed()
    {
        var context = Context(s =>
        {
            s.AllIntl = "  ";
            s.UserLocale = " de-DE ";
            s.TimeZone = string.Empty;
        });

        var step = Assert.Single(ImagePlanner.ApplySettings(context));

        Assert.Equal([$"{Image} /Set-UserLocale:de-DE {Log} {Scratch}"], new[] { step }.DismArguments());
    }

    [Theory]
    [InlineData("fr-FR")]
    [InlineData("sr-Latn-RS")]
    [InlineData("de-DE_phoneb")]
    [InlineData("zh-Hans-CN")]
    [InlineData("es-ES_tradnl")]
    public void ValidLocaleNames_AreAccepted(string locale)
    {
        var context = Context(s => s.SystemLocale = locale);

        var step = Assert.Single(ImagePlanner.ApplySettings(context));

        Assert.Equal([$"{Image} /Set-SysLocale:{locale} {Log} {Scratch}"], new[] { step }.DismArguments());
    }

    [Theory]
    [InlineData("fr FR")]
    [InlineData("français")]
    [InlineData("fr-FR /Online")]
    [InlineData("fr-FR\"")]
    [InlineData("f")]
    public void InvalidLocaleNames_AreRejected(string locale)
    {
        var context = Context(s => s.AllIntl = locale);

        Assert.Empty(ImagePlanner.ApplySettings(context));

        var issue = Assert.Single(context.IssuesOf("NTL-DISM-010"));
        Assert.Equal(IssueSeverity.Error, issue.Severity);
        Assert.Equal("settings.allIntl", issue.Path);
    }

    [Theory]
    [InlineData("040c:0000040c", true)]
    [InlineData("fr-FR", true)]
    [InlineData("0409:00000409;040c:0000040c", true)]
    [InlineData("0411:{03B5835F-F03C-411B-9CE2-AA23E1171E36}{A76C93D9-5523-4E90-AAFA-4DB112F9AC76}", true)]
    [InlineData("fr-FR; en-US", true)]
    [InlineData("040c", false)]
    [InlineData("040c:040c", false)]
    [InlineData("fr-FR;;en-US", false)]
    [InlineData("0409:00000409 & calc", false)]
    [InlineData("0411:{03B5835F}", false)]
    public void InputLocale_FormatIsValidated(string value, bool valid)
    {
        Assert.Equal(valid, ImagePlanner.IsValidInputLocale(value));

        var context = Context(s => s.InputLocale = value);
        var steps = ImagePlanner.ApplySettings(context).ToList();

        Assert.Equal(valid, steps.Count == 1);
        Assert.Equal(valid ? 0 : 1, context.IssuesOf("NTL-DISM-011").Count);
    }

    [Theory]
    [InlineData("fr-FR; en-US", "fr-FR;en-US")]
    [InlineData(" 040c:0000040c ;  0409:00000409 ", "040c:0000040c;0409:00000409")]
    public void InputLocale_IsOneArgumentWithoutSpaces(string value, string expected) =>
        Assert.Equal([$"{Image} /Set-InputLocale:{expected} {Log} {Scratch}"], ImagePlanner.ApplySettings(Context(s => s.InputLocale = value)).DismArguments());

    [Theory]
    [InlineData("UTC")]
    [InlineData("UTC+12")]
    [InlineData("Pacific Standard Time (Mexico)")]
    [InlineData("E. Europe Standard Time")]
    [InlineData("Mid-Atlantic Standard Time")]
    public void TimeZones_AreQuoted(string zone)
    {
        var context = Context(s => s.TimeZone = zone);

        var step = Assert.Single(ImagePlanner.ApplySettings(context));

        Assert.Equal([$@"{Image} /Set-TimeZone:""{zone}"" {Log} {Scratch}"], new[] { step }.DismArguments());
    }

    [Theory]
    [InlineData("Romance\" Standard Time")]
    [InlineData("UTC & calc")]
    [InlineData("-UTC")]
    public void InvalidTimeZones_AreRejected(string zone)
    {
        var context = Context(s => s.TimeZone = zone);

        Assert.Empty(ImagePlanner.ApplySettings(context));
        Assert.Equal(IssueSeverity.Error, Assert.Single(context.IssuesOf("NTL-DISM-012")).Severity);
    }

    [Fact]
    public void UiLanguage_MissingFromEdition_Warns()
    {
        var preset = new Preset { Name = "Test" };
        preset.Settings.UILanguage = "de-DE";
        var context = TestContexts.Create(preset, kind: null);
        context.BeginEdition(new ImageTarget
        {
            Kind = ImageTargetKind.Install,
            ImageFile = context.InstallImagePath,
            Index = 6,
            MountDirectory = context.Layout.MountDirectoryFor(ImageTargetKind.Install),
            Info = TestContexts.Windows11Pro(),
        });

        Assert.Single(ImagePlanner.ApplySettings(context));

        var issue = Assert.Single(context.IssuesOf("NTL-DISM-015"));
        Assert.Equal(IssueSeverity.Warning, issue.Severity);
        Assert.Contains("fr-FR", issue.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void UiLanguage_WithoutEditionInformation_IsNotChecked()
    {
        var context = Context(s => s.UILanguage = "de-DE");

        Assert.Single(ImagePlanner.ApplySettings(context));
        Assert.Empty(context.Issues);
    }

    [Fact]
    public void Issues_AreNotRepeatedForEachEdition()
    {
        var preset = new Preset { Name = "Test" };
        preset.Settings.AllIntl = "pas une langue";
        var context = TestContexts.Create(preset, TestContexts.IsoRequest(1, 6), kind: null);

        foreach (var index in new[] { 1, 6 })
        {
            context.BeginEdition(new ImageTarget
            {
                Kind = ImageTargetKind.Install,
                ImageFile = context.InstallImagePath,
                Index = index,
                MountDirectory = context.Layout.MountDirectoryFor(ImageTargetKind.Install),
            });
            ImagePlanner.ApplySettings(context).ToList();
            context.EndEdition();
        }

        Assert.Single(context.IssuesOf("NTL-DISM-010"));
    }

    [Theory]
    [InlineData(ImageTargetKind.WinRE)]
    [InlineData(ImageTargetKind.BootWinPE)]
    [InlineData(ImageTargetKind.BootSetup)]
    public void OtherImages_GetNoSettings(ImageTargetKind kind)
    {
        var preset = new Preset { Name = "Test" };
        preset.Settings.AllIntl = "fr-FR";
        preset.Settings.DefaultAppAssociations = @"C:\a.xml";

        Assert.Empty(ImagePlanner.ApplySettings(TestContexts.Create(preset, kind: kind)));
    }

    [Theory]
    [InlineData("associations.xml", @"D:\Presets\associations.xml")]
    [InlineData(@"Fichiers\assoc.xml", @"D:\Presets\Fichiers\assoc.xml")]
    [InlineData(@"{preset}\assoc.xml", @"D:\Presets\assoc.xml")]
    [InlineData(@"{workspace}\assoc.xml", @"C:\NTLike\assoc.xml")]
    [InlineData(@"\\serveur\partage\assoc.xml", @"\\serveur\partage\assoc.xml")]
    [InlineData(@"E:/Config/assoc.xml", @"E:\Config\assoc.xml")]
    public void DefaultAssociations_PathIsResolved(string value, string expected)
    {
        var request = TestContexts.IsoRequest(6);
        request.PresetDirectory = @"D:\Presets\";
        var context = Context(s => s.DefaultAppAssociations = value, request);

        var step = Assert.Single(ImagePlanner.ApplySettings(context));

        Assert.StartsWith("install#6:settings.associations:", step.Id, StringComparison.Ordinal);
        Assert.Equal([$@"{Image} /Import-DefaultAppAssociations:""{expected}"" {Log} {Scratch}"], new[] { step }.DismArguments());
        Assert.Empty(context.Issues);
    }

    [Fact]
    public void DefaultAssociations_WithoutPresetDirectory_UseWorkspace()
    {
        var context = Context(s => s.DefaultAppAssociations = "assoc.xml");

        var step = Assert.Single(ImagePlanner.ApplySettings(context));

        Assert.Contains(@"/Import-DefaultAppAssociations:""C:\NTLike\assoc.xml""", step.DismArgumentsSingle(), StringComparison.Ordinal);
    }

    [Fact]
    public void DefaultAssociations_MissingInput_IsAnError()
    {
        var context = Context(s => s.DefaultAppAssociations = @"D:\Config\assoc.xml", inputs: new InMemoryPlanInputs());

        Assert.Single(ImagePlanner.ApplySettings(context));

        var issue = Assert.Single(context.IssuesOf("NTL-DISM-013"));
        Assert.Equal(IssueSeverity.Error, issue.Severity);
        Assert.Equal("settings.defaultAppAssociations", issue.Path);
    }

    [Theory]
    [InlineData(@"D:\Config\assoc.xml", "<?xml version=\"1.0\"?><Associations/>")]
    [InlineData(@"D:\Config\assoc.txt", "<DefaultAssociations></DefaultAssociations>")]
    public void DefaultAssociations_UnexpectedContent_Warns(string path, string content)
    {
        var inputs = new InMemoryPlanInputs().AddText(path, content);
        var context = Context(s => s.DefaultAppAssociations = path, inputs: inputs);

        Assert.Single(ImagePlanner.ApplySettings(context));

        Assert.Equal(IssueSeverity.Warning, Assert.Single(context.IssuesOf("NTL-DISM-014")).Severity);
    }

    [Fact]
    public void DefaultAssociations_ValidExport_HasNoIssue()
    {
        const string path = @"D:\Config\assoc.xml";
        var inputs = new InMemoryPlanInputs().AddText(path, "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\r\n<DefaultAssociations>\r\n  <Association Identifier=\".pdf\" ProgId=\"AcroExch.Document.DC\" ApplicationName=\"Adobe Acrobat\" />\r\n</DefaultAssociations>\r\n");
        var context = Context(s => s.DefaultAppAssociations = path, inputs: inputs);

        Assert.Single(ImagePlanner.ApplySettings(context));
        Assert.Empty(context.Issues);
    }
}

internal static class SettingsTestExtensions
{
    public static string DismArgumentsSingle(this PlanStep step) => Assert.Single(new[] { step }.DismArguments());
}
