using Ntlike.Core.Dism;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Validation;
using static Ntlike.Core.Tests.Dism.Planning.DismPlanKit;

namespace Ntlike.Core.Tests.Dism.Planning;

public class FinalizeInstallImageTests
{
    private const string MediaWim = @"C:\NTLike\Media\sources\install.wim";
    private const string ExportWim = @"C:\NTLike\Temp\global\install-export.wim";

    private static Preset Preset(Action<OutputOptions>? configure = null)
    {
        var preset = new Preset { Name = "Test" };
        configure?.Invoke(preset.Output);
        return preset;
    }

    private static BuildRequest Iso(bool known, params int[] indexes)
    {
        var request = TestContexts.IsoRequest(indexes);
        if (known)
        {
            request.KnownImages = Editions();
        }

        return request;
    }

    private static (List<PlanStep> Steps, PlanContext Context) Finalize(Preset preset, BuildRequest request)
    {
        var context = TestContexts.Create(preset, request, kind: null);
        var steps = ImagePlanner.FinalizeInstallImage(context).ToList();
        PlanAssert.WellFormed(steps, context.Issues);
        return (steps, context);
    }

    private static string Export(string source, int index, string destination, string compression = "max", string? name = null) =>
        $@"/Export-Image /SourceImageFile:""{source}"" /SourceIndex:{index} /DestinationImageFile:""{destination}"""
        + (name is null ? string.Empty : $@" /DestinationName:""{name}""")
        + $" /Compress:{compression} /CheckIntegrity {Log}";

    [Fact]
    public void Default_KnownEditions_RebuildsEveryEditionAfterVerification()
    {
        var (steps, context) = Finalize(Preset(), Iso(true, 6));

        var step = Assert.Single(steps);
        Assert.StartsWith("global:install.export:", step.Id, StringComparison.Ordinal);
        Assert.Equal("Reconstruction de install.wim (export des éditions)", step.Title);
        Assert.Equal(PlanPhase.Export, step.Phase);
        Assert.True(step.IsLongRunning);

        var verify = Assert.IsType<PowerShellAction>(step.Actions[0]);
        Assert.Equal($"'{MediaWim}'", verify.Variable("NtlImageFile"));
        Assert.Equal("@(1, 2, 3, 4, 5, 6, 7)", verify.Variable("NtlExpected"));
        Assert.Equal(ExportWim, Assert.IsType<DeletePathAction>(step.Actions[1]).Path);
        Assert.Equal(Enumerable.Range(1, 7).Select(i => Export(MediaWim, i, ExportWim)), new[] { step }.DismArguments());

        var replace = Assert.IsType<PowerShellAction>(step.Actions[^1]);
        Assert.Equal($"'{ExportWim}'", replace.Variable("NtlWorkFile"));
        Assert.Equal($"'{MediaWim}'", replace.Variable("NtlDestination"));
        Assert.Equal("@()", replace.Variable("NtlRemoveAfter"));
        Assert.Equal(ExportWim, Assert.IsType<DeletePathAction>(Assert.Single(step.Finally)).Path);

        Assert.Equal(MediaWim, context.InstallImagePath);
        Assert.DoesNotContain(context.Issues, i => i.Severity != IssueSeverity.Info);
    }

    [Fact]
    public void Default_UnknownEditions_ExportsAllAtRuntime()
    {
        var (steps, _) = Finalize(Preset(o => o.Compression = CompressionKind.Fast), Iso(false));

        var step = Assert.Single(steps);
        Assert.Empty(step.Actions.OfType<RunProcessAction>());
        var export = Assert.IsType<PowerShellAction>(step.Actions[0]);
        Assert.Equal($"'{MediaWim}'", export.Variable("NtlSource"));
        Assert.Equal("'fast'", export.Variable("NtlCompression"));
        Assert.Equal("@{}", export.Variable("NtlNames"));
        Assert.Contains("Get-NtlikeImageIndexes -ImageFile $NtlSource", export.Body(), StringComparison.Ordinal);
        Assert.Equal(ProcessOutputKind.Dism, export.OutputKind);

        // Le remplacement du fichier ne lance pas DISM.
        Assert.Equal(ProcessOutputKind.Plain, Assert.IsType<PowerShellAction>(step.Actions[^1]).OutputKind);
    }

    [Fact]
    public void RebuildDisabled_LeavesImageAsIs()
    {
        var (steps, context) = Finalize(Preset(o => o.RebuildImage = false), Iso(true, 6));

        Assert.Empty(steps);
        Assert.Equal(MediaWim, context.InstallImagePath);
        Assert.Empty(context.Issues);
    }

    [Fact]
    public void RebuildDisabled_WithNonDefaultCompression_Warns()
    {
        var (steps, context) = Finalize(Preset(o => { o.RebuildImage = false; o.Compression = CompressionKind.None; }), Iso(true, 6));

        Assert.Empty(steps);
        Assert.Equal(IssueSeverity.Warning, Assert.Single(context.IssuesOf("NTL-DISM-032")).Severity);
    }

    [Fact]
    public void RemoveOtherEditions_ExportsProcessedEditionsInOrderAndReportsRenumbering()
    {
        var (steps, context) = Finalize(Preset(o => o.RemoveOtherEditions = true), Iso(true, 6, 4));

        var step = Assert.Single(steps);
        Assert.Equal("Reconstruction de install.wim (éditions conservées : 4, 6)", step.Title);
        Assert.DoesNotContain(step.Actions.OfType<PowerShellAction>(), a => a.Script.Contains("$NtlExpected", StringComparison.Ordinal));
        Assert.Equal([Export(MediaWim, 4, ExportWim), Export(MediaWim, 6, ExportWim)], new[] { step }.DismArguments());
        Assert.Equal("Les éditions conservées sont renumérotées : 4 → 1, 6 → 2.", Assert.Single(context.IssuesOf("NTL-DISM-029")).Message);

        var final = ImagePlanner.DescribeFinalInstallImage(context);
        Assert.True(final.IsRenumbered);
        Assert.True(final.EditionsComplete);
        Assert.False(final.KeepsAllEditions);
        Assert.Equal(2, final.FinalIndexOf(6));
        Assert.Equal(1, final.FinalIndexOf(4));
        Assert.Null(final.FinalIndexOf(1));
        Assert.Equal(["Windows 11 Éducation", "Windows 11 Professionnel"], final.Editions.Select(e => e.Name));
    }

    [Fact]
    public void RemoveOtherEditions_WithoutKnownEditions_StillExportsProcessedOnes()
    {
        var (steps, _) = Finalize(Preset(o => o.RemoveOtherEditions = true), Iso(false, 3));

        Assert.Equal([Export(MediaWim, 3, ExportWim)], steps.DismArguments());
    }

    [Fact]
    public void Renames_UseWimgapiThenDestinationName()
    {
        var preset = Preset(o =>
        {
            o.Renames.Add(new EditionRename { Index = 6, Name = " Pro Entreprise ", Description = "Poste de l'entreprise" });
            o.Renames.Add(new EditionRename { Index = 1, Description = "Famille personnalisée" });
        });

        var (steps, context) = Finalize(preset, Iso(true, 6));

        Assert.Equal(2, steps.Count);
        var rename = steps.Step("install.rename");
        Assert.Equal(FailurePolicy.Continue, rename.OnFailure);
        Assert.Equal(PlanPhase.Export, rename.Phase);
        var script = Assert.IsType<PowerShellAction>(Assert.Single(rename.Actions));
        Assert.Equal($"'{MediaWim}'", script.Variable("NtlImageFile"));
        Assert.Equal(
            "@(@{ Index = 1; Name = $null; Description = 'Famille personnalisée' }, @{ Index = 6; Name = 'Pro Entreprise'; Description = 'Poste de l''entreprise' })",
            script.Variable("NtlChanges"));
        Assert.Contains("$NtlWimInformationSource = @'", script.Script, StringComparison.Ordinal);
        Assert.Contains("public static class WimInformation", script.Script, StringComparison.Ordinal);

        var export = steps.Step("install.export");
        Assert.Contains(Export(MediaWim, 6, ExportWim, name: "Pro Entreprise"), new[] { export }.DismArguments());
        Assert.Contains(Export(MediaWim, 1, ExportWim), new[] { export }.DismArguments());
        Assert.DoesNotContain(context.Issues, i => i.Severity != IssueSeverity.Info);

        Assert.Contains("Seul le nom interne serait alors changé, par l'export.", Assert.Single(context.IssuesOf("NTL-DISM-034")).Detail, StringComparison.Ordinal);

        var final = ImagePlanner.DescribeFinalInstallImage(context);
        Assert.Equal("Pro Entreprise", final.Editions.Single(e => e.SourceIndex == 6).Name);
        Assert.Equal("Windows 11 Famille", final.Editions.Single(e => e.SourceIndex == 1).Name);
    }

    [Fact]
    public void Renames_WithoutRebuild_OnlyUseWimgapi()
    {
        var preset = Preset(o =>
        {
            o.RebuildImage = false;
            o.Renames.Add(new EditionRename { Index = 6, Name = "Pro" });
        });

        var (steps, context) = Finalize(preset, Iso(true, 6));

        Assert.Equal("install.rename", Assert.Single(steps).Id.Split(':')[1]);
        Assert.Contains("garderait alors son nom", Assert.Single(context.IssuesOf("NTL-DISM-034")).Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Renames_UnknownRuntimeExport_PassNamesToScript()
    {
        var preset = Preset(o => o.Renames.Add(new EditionRename { Index = 2, Name = "Édition 2" }));

        var (steps, _) = Finalize(preset, Iso(false, 2));

        var export = steps.Step("install.export").Actions.OfType<PowerShellAction>().First();
        Assert.Equal("@{ 2 = 'Édition 2' }", export.Variable("NtlNames"));
    }

    [Fact]
    public void Renames_AreValidated()
    {
        var preset = Preset(o =>
        {
            o.RemoveOtherEditions = true;
            o.Renames.Add(new EditionRename { Index = 9, Name = "Inconnue" });
            o.Renames.Add(new EditionRename { Index = 1, Name = "Supprimée" });
            o.Renames.Add(new EditionRename { Index = 6, Name = "Premier" });
            o.Renames.Add(new EditionRename { Index = 6, Name = "Second" });
            o.Renames.Add(new EditionRename { Index = 4, Name = "Avec \"guillemets\"" });
            o.Renames.Add(new EditionRename { Index = 4, Name = "Ligne\nnouvelle" });
            o.Renames.Add(new EditionRename { Index = 4 });
        });

        var (steps, context) = Finalize(preset, Iso(true, 6, 4));

        Assert.Equal("output.renames[0]", Assert.Single(context.IssuesOf("NTL-DISM-023")).Path);
        Assert.Equal("output.renames[1]", Assert.Single(context.IssuesOf("NTL-DISM-024")).Path);
        Assert.Equal("output.renames[3]", Assert.Single(context.IssuesOf("NTL-DISM-025")).Path);
        Assert.All(context.IssuesOf("NTL-DISM-026"), i => Assert.Equal(IssueSeverity.Error, i.Severity));
        Assert.Equal(2, context.IssuesOf("NTL-DISM-026").Count);
        Assert.Equal("output.renames[6]", Assert.Single(context.IssuesOf("NTL-DISM-028")).Path);
        var rename = Assert.IsType<PowerShellAction>(steps.Step("install.rename").Actions.Single());
        Assert.Equal("@(@{ Index = 6; Name = 'Second'; Description = $null })", rename.Variable("NtlChanges"));
    }

    [Fact]
    public void Renames_DuplicateFinalNames_Warn()
    {
        var preset = Preset(o => o.Renames.Add(new EditionRename { Index = 6, Name = "windows 11 famille" }));

        var (_, context) = Finalize(preset, Iso(true, 6));

        Assert.Equal(IssueSeverity.Warning, Assert.Single(context.IssuesOf("NTL-DISM-027")).Severity);
    }

    [Fact]
    public void Recovery_OnMedia_ProducesInstallEsdAndRemovesWim()
    {
        var (steps, context) = Finalize(Preset(o => o.Compression = CompressionKind.Recovery), Iso(true, 6));

        var step = Assert.Single(steps);
        Assert.Equal("Compression de l'image en install.esd (compression ESD)", step.Title);
        const string work = @"C:\NTLike\Temp\global\install-export.esd";

        // Refaite une fois après un arrêt brutal de DISM : le fichier est effacé avant le premier export.
        Assert.True(step.RestartOnCrash);
        Assert.Contains(step.Actions.TakeWhile(a => a is not RunProcessAction).OfType<DeletePathAction>(), a => a.Path == work);
        Assert.All(Finalize(Preset(), Iso(true, 6)).Steps, s => Assert.False(s.RestartOnCrash));
        Assert.Contains(Export(MediaWim, 6, work, "recovery"), new[] { step }.DismArguments());
        var replace = Assert.IsType<PowerShellAction>(step.Actions[^1]);
        Assert.Equal(@"'C:\NTLike\Media\sources\install.esd'", replace.Variable("NtlDestination"));
        Assert.Equal($"@('{MediaWim}')", replace.Variable("NtlRemoveAfter"));
        Assert.Equal(@"C:\NTLike\Media\sources\install.esd", context.InstallImagePath);
        Assert.Single(context.IssuesOf("NTL-DISM-030"));

        var final = ImagePlanner.DescribeFinalInstallImage(context);
        Assert.Equal(InstallImageFormat.Esd, final.Format);
        Assert.Equal(MediaWim, final.WorkingImagePath);
    }

    [Fact]
    public void Recovery_EvenWithoutRebuild_Exports()
    {
        var (steps, _) = Finalize(Preset(o => { o.RebuildImage = false; o.Compression = CompressionKind.Recovery; }), Iso(true, 6));

        Assert.StartsWith("global:install.export:", Assert.Single(steps).Id, StringComparison.Ordinal);
    }

    [Fact]
    public void Recovery_FromUserWim_WritesEsdToOutputAndKeepsTheWim()
    {
        var request = TestContexts.WimRequest(@"D:\Images\install.wim", 1);
        var (steps, context) = Finalize(Preset(o => o.Compression = CompressionKind.Recovery), request);

        var replace = Assert.IsType<PowerShellAction>(Assert.Single(steps).Actions[^1]);
        Assert.Equal(@"'C:\NTLike\Output\install.esd'", replace.Variable("NtlDestination"));
        Assert.Equal("@()", replace.Variable("NtlRemoveAfter"));
        Assert.Equal(@"C:\NTLike\Output\install.esd", context.InstallImagePath);
    }

    [Fact]
    public void Recovery_FromEsdSource_RemovesIntermediateWim()
    {
        var request = Request(SourceKind.Esd, @"D:\Images\install.esd", 1);
        var (steps, context) = Finalize(Preset(o => o.Compression = CompressionKind.Recovery), request);

        var replace = Assert.IsType<PowerShellAction>(Assert.Single(steps).Actions[^1]);
        Assert.Equal(@"'C:\NTLike\Output\install.esd'", replace.Variable("NtlDestination"));
        Assert.Equal(@"@('C:\NTLike\Output\install.wim')", replace.Variable("NtlRemoveAfter"));
        Assert.Empty(context.IssuesOf("NTL-DISM-031"));
    }

    [Theory]
    [InlineData(@"C:\NTLike\Output\install.esd")]
    [InlineData(@"C:\NTLike\Temp\..\Output\INSTALL.esd")]
    [InlineData(@"\\?\C:\NTLike\Output\install.esd")]
    public void Output_ReplacingTheSource_IsAnError(string source)
    {
        var request = Request(SourceKind.Esd, source, 1);
        var (_, context) = Finalize(Preset(o => o.Compression = CompressionKind.Recovery), request);

        Assert.Equal(IssueSeverity.Error, Assert.Single(context.IssuesOf("NTL-DISM-031")).Severity);
    }

    [Fact]
    public void Split_OnMedia_ReplacesWimWithSwmParts()
    {
        var (steps, context) = Finalize(Preset(o => { o.SplitImage = true; o.SplitSizeMb = 4000; }), Iso(true, 6));

        Assert.Equal(2, steps.Count);
        var split = steps.Step("install.split");
        Assert.Equal("Découpage de install.wim en fichiers .swm (4000 Mo)", split.Title);
        var cleanup = Assert.IsType<PowerShellAction>(split.Actions[0]);
        Assert.Equal(@"'C:\NTLike\Media\sources'", cleanup.Variable("NtlDirectory"));
        Assert.Equal("'install*.swm'", cleanup.Variable("NtlFilter"));
        var parts = Assert.IsType<PowerShellAction>(split.Actions[1]);
        Assert.Equal($"'{MediaWim}'", parts.Variable("NtlImageFile"));
        Assert.Equal(@"'C:\NTLike\Media\sources\install.swm'", parts.Variable("NtlFirstPart"));
        Assert.Equal("4000", parts.Variable("NtlSizeMb"));
        Assert.Equal(MediaWim, Assert.IsType<DeletePathAction>(split.Actions[2]).Path);
        Assert.Equal(@"C:\NTLike\Media\sources\install.swm", context.InstallImagePath);
        Assert.Empty(context.IssuesOf("NTL-DISM-033"));
        Assert.True(steps.IndexOf(steps.Step("install.export")) < steps.IndexOf(split));
    }

    [Fact]
    public void Split_FromUserWim_WritesPartsToOutputAndKeepsTheWim()
    {
        var request = TestContexts.WimRequest(@"D:\Images\Win11.wim", 1);
        var (steps, context) = Finalize(Preset(o => { o.SplitImage = true; o.RebuildImage = false; }), request);

        var split = Assert.Single(steps);
        var parts = Assert.IsType<PowerShellAction>(split.Actions[1]);
        Assert.Equal(@"'D:\Images\Win11.wim'", parts.Variable("NtlImageFile"));
        Assert.Equal(@"'C:\NTLike\Output\Win11.swm'", parts.Variable("NtlFirstPart"));
        Assert.Equal("3800", parts.Variable("NtlSizeMb"));
        Assert.Empty(split.Actions.OfType<DeletePathAction>());
        Assert.Equal("'Win11*.swm'", Assert.IsType<PowerShellAction>(split.Actions[0]).Variable("NtlFilter"));
        Assert.Equal(@"C:\NTLike\Output\Win11.swm", context.InstallImagePath);
        Assert.Single(context.IssuesOf("NTL-DISM-033"));
    }

    /// <summary>DISM refuse (87) de découper une image qui tient dans un seul fichier : l'image est alors ce fichier.</summary>
    [Theory]
    [InlineData(true, 1 << 20, false)]
    [InlineData(false, 1 << 20, false)]
    [InlineData(true, (1 << 20) + 1, true)]
    public void Split_IsLeftToDism_OnlyWhenTheImageDoesNotFitInOneFile(bool media, int bytes, bool split)
    {
        if (!PowerShellHarness.Available)
        {
            return;
        }

        var request = media ? Iso(true, 6) : TestContexts.WimRequest(@"D:\Images\Win11.wim", 1);
        var (steps, _) = Finalize(Preset(o => { o.SplitImage = true; o.SplitSizeMb = 1; }), request);
        var action = Assert.IsType<PowerShellAction>(steps.Step("install.split").Actions[1]);
        using var ps = new PowerShellHarness();
        var image = ps.CreateFile(new byte[bytes], "image.wim");
        File.SetAttributes(image, media ? FileAttributes.Normal : FileAttributes.ReadOnly);
        var part = ps.PathOf("image.swm");
        var script = action.Script
            .Replace("$NtlDism = 'dism.exe'", $"$NtlDism = '{ps.FakeDism}'", StringComparison.Ordinal)
            .Replace("$NtlImageFile = " + action.Variable("NtlImageFile"), $"$NtlImageFile = '{image}'", StringComparison.Ordinal)
            .Replace("$NtlFirstPart = " + action.Variable("NtlFirstPart"), $"$NtlFirstPart = '{part}'", StringComparison.Ordinal);

        var run = ps.RunScript(script);

        run.AssertSucceeded();
        IReadOnlyList<string>[] commands = split ? [["/Split-Image", "/ImageFile:" + image, "/SWMFile:" + part, "/FileSize:1"]] : [];
        Assert.Equal(commands, run.Calls.Select(c => c.Take(4)));
        Assert.Equal(!split, File.Exists(part));
        Assert.Equal(split || !media, File.Exists(image));
        if (!split)
        {
            Assert.Equal(bytes, new FileInfo(part).Length);
            Assert.False(new FileInfo(part).IsReadOnly);
        }
    }

    [Fact]
    public void Split_RemovesOnlyThePartsOfThePreviousSplit()
    {
        if (!PowerShellHarness.Available)
        {
            return;
        }

        // Dossier Output commun à plusieurs constructions : « Win11 (Pro) » et « Win11 (Pro)-Édu » commencent de la même façon.
        var request = TestContexts.WimRequest(@"D:\Images\Win11 (Pro).wim", 1);
        var (steps, _) = Finalize(Preset(o => { o.SplitImage = true; o.RebuildImage = false; }), request);
        using var ps = new PowerShellHarness();
        var first = ps.CreateFile("1", "Output", "Win11 (Pro).swm");
        ps.CreateFile("2", "Output", "Win11 (Pro)2.swm");
        ps.CreateFile("12", "Output", "Win11 (Pro)12.swm");
        var other = ps.CreateFile("autre image", "Output", "Win11 (Pro)-Édu.swm");
        var unrelated = ps.CreateFile("autre image", "Output", "install.swm");
        File.SetAttributes(first, FileAttributes.ReadOnly);
        var script = Assert.IsType<PowerShellAction>(Assert.Single(steps).Actions[0]).Script
            .Replace(@"'C:\NTLike\Output'", $"'{ps.PathOf("Output")}'", StringComparison.Ordinal);

        var run = ps.RunScript(script);

        run.AssertSucceeded();
        Assert.Equal(new[] { other, unrelated }.Order(StringComparer.Ordinal), Directory.GetFiles(ps.PathOf("Output")).Order(StringComparer.Ordinal));
        Assert.Contains("Fichier d'une autre image conservé : " + other, run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void Split_WithRecoveryCompression_IsAnError()
    {
        var (_, context) = Finalize(Preset(o => { o.SplitImage = true; o.Compression = CompressionKind.Recovery; }), Iso(true, 6));

        Assert.Equal(IssueSeverity.Error, Assert.Single(context.IssuesOf("NTL-DISM-020")).Severity);
    }

    [Theory]
    [InlineData(0, "NTL-DISM-021", IssueSeverity.Error)]
    [InlineData(-5, "NTL-DISM-021", IssueSeverity.Error)]
    [InlineData(4096, "NTL-DISM-022", IssueSeverity.Warning)]
    public void SplitSize_IsValidated(int size, string code, IssueSeverity severity)
    {
        var (_, context) = Finalize(Preset(o => { o.SplitImage = true; o.SplitSizeMb = size; }), Iso(true, 6));

        Assert.Equal(severity, Assert.Single(context.IssuesOf(code)).Severity);
    }

    [Fact]
    public void ExistingMount_SkipsFinalizationAndWarnsAboutRequestedOptions()
    {
        var request = Iso(true, 6);
        request.ExistingMountDirectory = @"D:\Mount";
        var (steps, context) = Finalize(Preset(o => { o.RemoveOtherEditions = true; o.SplitImage = true; }), request);

        Assert.Empty(steps);
        var issue = Assert.Single(context.IssuesOf("NTL-DISM-007"));
        Assert.Equal(IssueSeverity.Warning, issue.Severity);
        Assert.Contains("suppression des autres éditions, découpage", issue.Message, StringComparison.Ordinal);
        Assert.True(ImagePlanner.DescribeFinalInstallImage(context).Skipped);
    }

    [Fact]
    public void ExistingMount_DefaultPreset_OnlyInforms()
    {
        var request = Iso(true, 6);
        request.ExistingMountDirectory = @"D:\Mount";
        var (_, context) = Finalize(Preset(), request);

        Assert.Equal(IssueSeverity.Info, Assert.Single(context.IssuesOf("NTL-DISM-007")).Severity);
    }

    [Fact]
    public void Describe_KeepsNumberingWhenAllEditionsAreExported()
    {
        var context = TestContexts.Create(Preset(), Iso(true, 6), kind: null);

        var final = ImagePlanner.DescribeFinalInstallImage(context);

        Assert.Equal(MediaWim, final.Path);
        Assert.Equal(InstallImageFormat.Wim, final.Format);
        Assert.False(final.IsRenumbered);
        Assert.True(final.KeepsAllEditions);
        Assert.Equal(7, final.Editions.Count);
        Assert.Equal(6, final.FinalIndexOf(6));
        Assert.Empty(context.Issues);
    }

    [Fact]
    public void Describe_UnknownEditions_AssumesUnchangedNumbering()
    {
        var context = TestContexts.Create(Preset(), Iso(false, 3), kind: null);

        var final = ImagePlanner.DescribeFinalInstallImage(context);

        Assert.False(final.EditionsComplete);
        Assert.Equal(3, final.FinalIndexOf(3));
        Assert.Equal(5, final.FinalIndexOf(5));
        Assert.Null(Assert.Single(final.Editions).Name);
    }

    [Fact]
    public void Describe_MatchesFinalization()
    {
        var preset = Preset(o => { o.SplitImage = true; o.RemoveOtherEditions = true; });
        var context = TestContexts.Create(preset, Request(SourceKind.Swm, @"D:\USB\install.swm", 2), kind: null);

        var described = ImagePlanner.DescribeFinalInstallImage(context);
        ImagePlanner.FinalizeInstallImage(context).ToList();

        Assert.Equal(@"C:\NTLike\Output\install.swm", described.Path);
        Assert.Equal(@"C:\NTLike\Output\install.wim", described.WorkingImagePath);
        Assert.Equal(described.Path, context.InstallImagePath);
        Assert.Equal(InstallImageFormat.Swm, described.Format);
        Assert.Equal(1, described.FinalIndexOf(2));
    }

    /// <summary>Contextes pour lesquels l'image finale diffère (ou non) de l'image servie.</summary>
    private static (Preset Preset, BuildRequest Request) OrderScenario(string scenario)
    {
        var editions = Editions();
        switch (scenario)
        {
            case "wim":
                return (Preset(), TestContexts.WimRequest(@"D:\Images\install.wim", 2));
            case "wim-esd":
                return (Preset(o => o.Compression = CompressionKind.Recovery), TestContexts.WimRequest(@"D:\Images\install.wim", 2));
            case "wim-swm":
                return (Preset(o => o.SplitImage = true), TestContexts.WimRequest(@"D:\Images\Win11.wim", 2));
            case "esd":
                return (Preset(), Request(SourceKind.Esd, @"D:\Images\install.esd", 2));
            case "esd-esd":
                return (Preset(o => o.Compression = CompressionKind.Recovery), Request(SourceKind.Esd, @"D:\Images\install.esd", 2));
            case "swm-swm":
                return (Preset(o => o.SplitImage = true), Request(SourceKind.Swm, @"D:\USB\install.swm", 2));
            case "iso-remove":
                var keep = Iso(true, 6, 4);
                return (Preset(o => { o.RemoveOtherEditions = true; o.Renames.Add(new EditionRename { Index = 6, Name = "Pro NTLike" }); }), keep);
            case "iso-remove-swm":
                return (Preset(o => { o.RemoveOtherEditions = true; o.SplitImage = true; }), Iso(true, 6, 4));
            case "iso-esd":
                return (Preset(o => o.Compression = CompressionKind.Recovery), Iso(false, 3));
            case "mounted-iso":
                var mounted = Iso(true, 6);
                mounted.ExistingMountDirectory = @"D:\Mount";
                return (Preset(o => { o.RemoveOtherEditions = true; o.SplitImage = true; }), mounted);
            case "mounted-wim":
                var wim = TestContexts.WimRequest(@"D:\Images\install.wim", 3);
                wim.KnownImages = editions;
                wim.ExistingMountDirectory = @"D:\Mount";
                return (Preset(o => o.Compression = CompressionKind.Recovery), wim);
            case "mounted-esd":
                var esd = Request(SourceKind.Esd, @"D:\Images\install.esd", 1);
                esd.ExistingMountDirectory = @"D:\Mount";
                return (Preset(), esd);
            default:
                throw new ArgumentOutOfRangeException(nameof(scenario), scenario, null);
        }
    }

    private static string Text(FinalInstallImage image) =>
        $"{image.Path}|{image.Format}|{image.WorkingImagePath}|{image.EditionsComplete}|{image.KeepsAllEditions}|{image.Skipped}|"
        + string.Join(";", image.Editions.Select(e => $"{e.SourceIndex}>{e.FinalIndex}={e.Name}"));

    [Theory]
    [InlineData("wim", @"D:\Images\install.wim|Wim|D:\Images\install.wim|False|True|False|2>2=")]
    [InlineData("wim-esd", @"C:\NTLike\Output\install.esd|Esd|D:\Images\install.wim|False|True|False|2>2=")]
    [InlineData("wim-swm", @"C:\NTLike\Output\Win11.swm|Swm|D:\Images\Win11.wim|False|True|False|2>2=")]
    [InlineData("esd", @"C:\NTLike\Output\install.wim|Wim|C:\NTLike\Output\install.wim|False|True|False|2>2=")]
    [InlineData("esd-esd", @"C:\NTLike\Output\install.esd|Esd|C:\NTLike\Output\install.wim|False|True|False|2>2=")]
    [InlineData("swm-swm", @"C:\NTLike\Output\install.swm|Swm|C:\NTLike\Output\install.wim|False|True|False|2>2=")]
    [InlineData("iso-remove", @"C:\NTLike\Media\sources\install.wim|Wim|C:\NTLike\Media\sources\install.wim|True|False|False|4>1=Windows 11 Éducation;6>2=Pro NTLike")]
    [InlineData("iso-remove-swm", @"C:\NTLike\Media\sources\install.swm|Swm|C:\NTLike\Media\sources\install.wim|True|False|False|4>1=Windows 11 Éducation;6>2=Windows 11 Professionnel")]
    [InlineData("iso-esd", @"C:\NTLike\Media\sources\install.esd|Esd|C:\NTLike\Media\sources\install.wim|False|True|False|3>3=")]
    [InlineData("mounted-iso", @"C:\NTLike\Media\sources\install.wim|Wim|C:\NTLike\Media\sources\install.wim|False|True|True|6>6=Windows 11 Professionnel")]
    [InlineData("mounted-wim", @"D:\Images\install.wim|Wim|D:\Images\install.wim|False|True|True|3>3=Windows 11 Famille Unilingue")]
    [InlineData("mounted-esd", @"D:\Images\install.esd|Esd|D:\Images\install.esd|False|True|True|1>1=")]
    public void Describe_IsTheSameBeforeAndAfterFinalization(string scenario, string expected)
    {
        var (preset, request) = OrderScenario(scenario);
        var context = TestContexts.Create(preset, request, kind: null);
        ImagePlanner.PrepareInstallImage(context).ToList();

        var before = ImagePlanner.DescribeFinalInstallImage(context);
        ImagePlanner.FinalizeInstallImage(context).ToList();
        var after = ImagePlanner.DescribeFinalInstallImage(context);

        // Autre ordre : jamais décrite avant la finalisation.
        var (otherPreset, otherRequest) = OrderScenario(scenario);
        var other = TestContexts.Create(otherPreset, otherRequest, kind: null);
        ImagePlanner.PrepareInstallImage(other).ToList();
        ImagePlanner.FinalizeInstallImage(other).ToList();

        Assert.Equal(expected, Text(before));
        Assert.Equal(expected, Text(after));
        Assert.Equal(expected, Text(ImagePlanner.DescribeFinalInstallImage(other)));
        Assert.Equal(before.Path, context.InstallImagePath);
    }

    [Fact]
    public void Describe_AfterFinalization_IgnoresLaterContextChanges()
    {
        var context = TestContexts.Create(Preset(o => o.SplitImage = true), Iso(true, 6), kind: null);
        ImagePlanner.FinalizeInstallImage(context).ToList();

        context.MediaRoot = @"E:\Ailleurs";
        context.InstallImagePath = @"E:\Ailleurs\sources\install.wim";

        Assert.Equal(@"C:\NTLike\Media\sources\install.swm", ImagePlanner.DescribeFinalInstallImage(context).Path);
    }

    [Fact]
    public void Describe_InsideAPlan_IsStableForEveryModule()
    {
        // Comme PlanBuilder : les modules interrogent l'image finale pendant une édition, puis après la finalisation.
        var preset = Preset(o => { o.RemoveOtherEditions = true; o.SplitImage = true; });
        var context = TestContexts.Create(preset, Iso(true, 6, 4), index: 6);
        var during = ImagePlanner.DescribeFinalInstallImage(context);
        context.EndEdition();

        ImagePlanner.FinalizeInstallImage(context).ToList();

        Assert.Equal(Text(during), Text(ImagePlanner.DescribeFinalInstallImage(context)));
        Assert.Equal(2, ImagePlanner.DescribeFinalInstallImage(context).FinalIndexOf(6));
    }

    [Theory]
    [MemberData(nameof(Combinations))]
    public void AllCombinations_AreWellFormedAndBalanced(bool rebuild, bool removeOthers, CompressionKind compression, bool split, bool known, SourceKind kind)
    {
        var preset = Preset(o =>
        {
            o.RebuildImage = rebuild;
            o.RemoveOtherEditions = removeOthers;
            o.Compression = compression;
            o.SplitImage = split;
            o.Renames.Add(new EditionRename { Index = 2, Name = "Deux" });
        });
        var source = kind switch
        {
            SourceKind.Iso => @"D:\ISO\Win11.iso",
            SourceKind.Wim => @"D:\Images\install.wim",
            _ => @"D:\Images\install.esd",
        };
        var request = Request(kind, source, 2);
        if (known)
        {
            request.KnownImages = Editions(3);
        }

        var (steps, context) = Finalize(preset, request);

        Assert.All(steps, s => Assert.Null(s.OpensScope));
        Assert.All(steps, s => Assert.Null(s.ClosesScope));
        Assert.All(steps.SelectMany(s => s.Actions).OfType<RunProcessAction>(), a => Assert.Contains("/English /LogPath:", a.Arguments, StringComparison.Ordinal));
        Assert.Equal(ImagePlanner.DescribeFinalInstallImage(context).Path, context.InstallImagePath);
        if (split && compression == CompressionKind.Recovery)
        {
            Assert.Single(context.IssuesOf("NTL-DISM-020"));
        }
        else
        {
            Assert.DoesNotContain(context.Issues, i => i.Severity == IssueSeverity.Error);
        }
    }

    public static TheoryData<bool, bool, CompressionKind, bool, bool, SourceKind> Combinations()
    {
        var data = new TheoryData<bool, bool, CompressionKind, bool, bool, SourceKind>();
        foreach (var rebuild in new[] { true, false })
        {
            foreach (var remove in new[] { true, false })
            {
                foreach (var compression in new[] { CompressionKind.Maximum, CompressionKind.Recovery, CompressionKind.Fast })
                {
                    foreach (var split in new[] { true, false })
                    {
                        foreach (var known in new[] { true, false })
                        {
                            foreach (var kind in new[] { SourceKind.Iso, SourceKind.Wim, SourceKind.Esd })
                            {
                                data.Add(rebuild, remove, compression, split, known, kind);
                            }
                        }
                    }
                }
            }
        }

        return data;
    }
}
