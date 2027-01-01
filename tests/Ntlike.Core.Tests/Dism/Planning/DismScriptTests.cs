using Ntlike.Core.Catalog;
using Ntlike.Core.Dism;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.TestSupport;
using static Ntlike.Core.Tests.Dism.Planning.DismPlanKit;

namespace Ntlike.Core.Tests.Dism.Planning;

/// <summary>Scripts PowerShell produits par le planificateur d'images : syntaxe 5.1, fins de ligne, échappement.</summary>
public class DismScriptTests
{
    /// <summary>Plans couvrant tous les scripts générés (support, conversion, WinRE, renommage, export, découpage, boot.wim).</summary>
    private static IEnumerable<PlanStep> AllScenarioSteps()
    {
        var full = new Preset { Name = "Complet" };
        full.BootImage.Enabled = true;
        full.BootImage.ServiceWinRE = true;
        full.Output.RemoveOtherEditions = true;
        full.Output.Renames.Add(new EditionRename { Index = 6, Name = "Pro d’entreprise", Description = "Poste « standard »" });
        full.Output.SplitImage = true;
        full.Settings.AllIntl = "fr-FR";
        var iso = Request(SourceKind.Iso, @"D:\ISO\Win11.iso", 6, 4);
        iso.KnownImages = Editions();

        var recovery = new Preset { Name = "ESD" };
        recovery.Output.Compression = CompressionKind.Recovery;
        recovery.Output.Renames.Add(new EditionRename { Index = 1, Name = "Une" });

        var existing = Request(SourceKind.Wim, @"D:\Images\install.wim", 1);
        existing.ExistingMountDirectory = @"D:\Mount";

        var odd = Request(SourceKind.Swm, @"D:\Images d'O'Brien\install.swm", 1);
        odd.WorkspaceRoot = @"D:\Espace « test »\l'atelier";

        return Build(full, iso).Steps
            .Concat(Build(recovery, Request(SourceKind.Esd, @"D:\Images\install.esd", 1)).Steps)
            .Concat(Build(new Preset { Name = "Monté" }, existing).Steps)
            .Concat(Build(recovery, odd).Steps);
    }

    [Fact]
    public void GeneratedScripts_AreValidWindowsPowerShell51()
    {
        var scripts = AllScenarioSteps().Scripts().Select(s => s.Script).Distinct(StringComparer.Ordinal).ToList();

        Assert.True(scripts.Count >= 10, $"Seulement {scripts.Count} scripts distincts.");
        Assert.All(scripts, ScriptChecks.AssertPowerShell51);
    }

    [Fact]
    public void GeneratedScripts_UseCrLfAndStopOnErrors()
    {
        Assert.All(AllScenarioSteps().Scripts(), action =>
        {
            AssertCrLf(action.Script);
            Assert.StartsWith("# NTLike : ", action.Script, StringComparison.Ordinal);
            Assert.Contains("$ErrorActionPreference = 'Stop'", action.Script, StringComparison.Ordinal);
            Assert.False(string.IsNullOrWhiteSpace(action.Description));
            Assert.False(action.AllowFailure);
        });
    }

    private static void AssertCrLf(string script)
    {
        for (var i = 0; i < script.Length; i++)
        {
            if (script[i] == '\n')
            {
                Assert.True(i > 0 && script[i - 1] == '\r', $"Fin de ligne LF sans CR à la position {i}.");
            }
            else if (script[i] == '\r')
            {
                Assert.True(i + 1 < script.Length && script[i + 1] == '\n', $"CR isolé à la position {i}.");
            }
        }
    }

    [Fact]
    public void GeneratedScripts_NeverUseExitOrInterpolatedVariablesFromUserInput()
    {
        foreach (var action in AllScenarioSteps().Scripts())
        {
            Assert.DoesNotContain("\nexit", action.Script, StringComparison.OrdinalIgnoreCase);
            foreach (var line in action.Script.Split("\r\n").Where(l => l.StartsWith("$Ntl", StringComparison.Ordinal) && !l.StartsWith("$NtlWimInformationSource", StringComparison.Ordinal)))
            {
                var value = line[(line.IndexOf(" = ", StringComparison.Ordinal) + 3)..];
                Assert.DoesNotContain('"', value);
            }
        }
    }

    [Fact]
    public void ApostrophesInPaths_AreEscaped()
    {
        var odd = Request(SourceKind.Swm, @"D:\Images d'O'Brien\install.swm", 1);
        odd.WorkspaceRoot = @"D:\Espace\l’atelier";

        var steps = Build(new Preset { Name = "Test" }, odd).Steps;

        var convert = steps.Step("install.convert").Actions.OfType<PowerShellAction>().Single();
        Assert.Equal(@"'D:\Images d''O''Brien\install.swm'", convert.Variable("NtlSource"));
        Assert.Equal(@"'D:\Espace\l’’atelier\Output\install.wim'", convert.Variable("NtlDestination"));
        Assert.Equal(@"'D:\Espace\l’’atelier\Logs\dism.log'", convert.Variable("NtlDismLog"));
    }

    [Theory]
    [InlineData("simple", "'simple'")]
    [InlineData("", "''")]
    [InlineData("l'image", "'l''image'")]
    [InlineData("l’image ‘citée’ ‚bas‛", "'l’’image ‘‘citée’’ ‚‚bas‛‛'")]
    [InlineData("$env:WINDIR `n \"x\"", "'$env:WINDIR `n \"x\"'")]
    public void PowerShellLiteral_DoublesEverySingleQuoteForm(string value, string expected) =>
        Assert.Equal(expected, ImagePlanner.PowerShellLiteral(value));

    [Fact]
    public void PowerShellValue_FormatsSupportedTypes()
    {
        Assert.Equal("$null", ImagePlanner.PowerShellValue(null));
        Assert.Equal("$true", ImagePlanner.PowerShellValue(true));
        Assert.Equal("42", ImagePlanner.PowerShellValue(42));
        Assert.Equal("@(1, 2)", ImagePlanner.PowerShellValue(new[] { 1, 2 }));
        Assert.Equal("@()", ImagePlanner.PowerShellValue(Array.Empty<string>()));
        Assert.Equal("@('a', 'b''c')", ImagePlanner.PowerShellValue(new[] { "a", "b'c" }));
        Assert.Equal("@{ 1 = 'x'; 6 = 'y' }", ImagePlanner.PowerShellValue(new Dictionary<int, string> { [6] = "y", [1] = "x" }));
        Assert.Throws<ArgumentException>(() => ImagePlanner.PowerShellValue(1.5));
    }

    [Theory]
    [InlineData("Common.ps1")]
    [InlineData("CheckMounted.ps1")]
    [InlineData("PrepareMedia.ps1")]
    [InlineData("WinReCopyOut.ps1")]
    [InlineData("WinReCopyBack.ps1")]
    [InlineData("WinReReuse.ps1")]
    [InlineData("RecoverySize.ps1")]
    [InlineData("RebuildBootImage.ps1")]
    [InlineData("SetImageInformation.ps1")]
    [InlineData("WimInformation.txt")]
    public void Templates_AreEmbedded(string name) => Assert.True(EmbeddedTemplates.Exists("Dism/" + name), name);

    [Fact]
    public void CommonFunctions_HandleDismConventions()
    {
        var common = EmbeddedTemplates.ReadText("Dism/Common.ps1");

        Assert.Contains("$code -ne 0 -and $code -ne 3010", common, StringComparison.Ordinal);
        Assert.Contains("' /English '", common, StringComparison.Ordinal);
        Assert.Contains("'LogPath'", common, StringComparison.Ordinal);
        Assert.Contains("'0x{0:X8}' -f $Code", common, StringComparison.Ordinal);
        Assert.Contains("DriveFormat -ne 'NTFS'", common, StringComparison.Ordinal);
    }
}
