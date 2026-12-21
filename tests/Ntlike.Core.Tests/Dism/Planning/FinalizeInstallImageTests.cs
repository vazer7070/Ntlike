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
        PlanAssert.WellFormed(steps);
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

        Assert.Contains("seul le nom (NAME) est appliqué, par l'export", Assert.Single(context.IssuesOf("NTL-DISM-034")).Message, StringComparison.Ordinal);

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
        Assert.Contains("les éditions gardent leurs noms", Assert.Single(context.IssuesOf("NTL-DISM-034")).Message, StringComparison.Ordinal);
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
        Assert.Equal("Compression de l'image en install.esd (compression « recovery »)", step.Title);
        const string work = @"C:\NTLike\Temp\global\install-export.esd";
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

    [Fact]
    public void Output_ReplacingTheSource_IsAnError()
    {
        var request = Request(SourceKind.Esd, @"C:\NTLike\Output\install.esd", 1);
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
        Assert.Equal(
            $@"/Split-Image /ImageFile:""{MediaWim}"" /SWMFile:""C:\NTLike\Media\sources\install.swm"" /FileSize:4000 {Log}",
            Assert.IsType<RunProcessAction>(split.Actions[1]).Arguments);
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
        Assert.Equal(
            $@"/Split-Image /ImageFile:""D:\Images\Win11.wim"" /SWMFile:""C:\NTLike\Output\Win11.swm"" /FileSize:3800 {Log}",
            new[] { split }.DismArguments().Single());
        Assert.Empty(split.Actions.OfType<DeletePathAction>());
        Assert.Equal("'Win11*.swm'", Assert.IsType<PowerShellAction>(split.Actions[0]).Variable("NtlFilter"));
        Assert.Equal(@"C:\NTLike\Output\Win11.swm", context.InstallImagePath);
        Assert.Single(context.IssuesOf("NTL-DISM-033"));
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
