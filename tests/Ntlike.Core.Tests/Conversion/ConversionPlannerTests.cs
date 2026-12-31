using Ntlike.Core.Conversion;
using Ntlike.Core.Dism;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;
using static Ntlike.Core.Tests.Conversion.ConversionTestKit;

namespace Ntlike.Core.Tests.Conversion;

/// <summary>Plans des conversions : étapes, refus et avertissements.</summary>
public sealed class ConversionPlannerTests
{
    private static ConversionRequest Request(ConversionSource source, string destination = @"D:\Sortie\b.wim", ConversionResult result = ConversionResult.Image, InstallImageFormat? format = null) => new()
    {
        Sources = [source],
        Destination = destination,
        Result = result,
        Format = format,
        WorkspaceRoot = @"C:\NTLike",
        Timestamp = new DateTimeOffset(2026, 5, 4, 10, 0, 0, TimeSpan.Zero),
    };

    private static ConversionSource Media(string path = @"D:\Win11.iso", InstallImageFormat format = InstallImageFormat.Esd, params ConversionImage[] images) => Source(path, format, ConversionSourceKind.Iso, images);

    private static string[] Steps(ConversionRequest request)
    {
        var plan = ConversionPlanner.BuildPlan(request);
        Assert.False(plan.HasErrors, string.Join('\n', plan.Issues));
        Assert.True(ConversionPlanner.IsConversion(plan));
        return [.. plan.Steps.Select(s => s.Id.Replace("convert:", string.Empty, StringComparison.Ordinal))];
    }

    private static ValidationIssue Issue(ConversionRequest request, string code, IPlanInputs? inputs = null) =>
        Assert.Single(ConversionPlanner.BuildPlan(request, inputs: inputs).Issues, i => i.Code == code);

    private static void NoIssue(ConversionRequest request, string code) => Assert.DoesNotContain(ConversionPlanner.BuildPlan(request).Issues, i => i.Code == code);

    [Fact]
    public void Steps_DoOnlyWhatTheResultNeeds()
    {
        var wim = Source(@"D:\a.wim");
        Assert.Equal(["sources", "copy", "verify", "finish"], Steps(Request(wim)));
        Assert.Equal(["sources", "split", "verify", "finish"], Steps(Request(wim, @"D:\b.swm", format: InstallImageFormat.Swm)));
        Assert.Equal(["sources", "split", "verify", "finish"], Steps(Request(wim with { ImageBytes = (3800L << 20) + 1 }, @"D:\b.swm", format: InstallImageFormat.Swm)));
        Assert.Equal(["sources", "copy", "verify", "finish"], Steps(Request(wim with { ImageBytes = 3800L << 20 }, @"D:\b.swm", format: InstallImageFormat.Swm)));
        Assert.Equal(["sources", "edition-1", "edition-2", "verify", "finish"], Steps(Request(wim, @"D:\b.esd", format: InstallImageFormat.Esd)));
        Assert.Equal(["sources", "edition-1", "edition-2", "verify", "finish"], Steps(Request(wim) with { Compression = CompressionKind.Fast }));
        Assert.Equal(["sources", "edition-1", "information", "split", "verify", "finish"], Steps(Request(wim, @"D:\b.swm", format: InstallImageFormat.Swm) with { Editions = [new(0, 2) { Name = "A" }] }));
        Assert.Equal(["sources", "disk", "finish"], Steps(Request(wim, @"D:\b.vhdx", ConversionResult.VirtualDisk) with { Editions = [new(0, 2)] }));
        Assert.Equal(["sources", "media", "verify", "finish"], Steps(Request(Media(), @"D:\support", ConversionResult.Folder)));
        Assert.Equal(["sources", "media", "edition-1", "edition-2", "verify", "finish"], Steps(Request(Media(), @"D:\support", ConversionResult.Folder, InstallImageFormat.Wim)));

        var disk = Source(@"D:\poste.vhdx", kind: ConversionSourceKind.VirtualDisk, images: Image(1, string.Empty, build: 0, architecture: ImageArchitecture.Unknown));
        Assert.Equal(["sources", "capture-1", "information", "verify", "finish"], Steps(Request(disk)));
        Assert.Equal(["sources", "capture-1", "edition-1", "information", "verify", "finish"], Steps(Request(disk, @"D:\b.esd", format: InstallImageFormat.Esd)));
    }

    [Fact]
    public void TranslatedEdition_IsNamedAsDismShowsIt()
    {
        var pro = Image(1, "Windows 11 Pro") with { DisplayName = "Windows 11 Professionnel" };
        var plan = ConversionPlanner.BuildPlan(Request(Source(@"D:\a.wim", images: pro), @"D:\b.esd", format: InstallImageFormat.Esd));
        Assert.Equal("Édition 1 sur 1 : Windows 11 Professionnel", Assert.Single(plan.Steps, s => s.Id == "convert:edition-1").Title);

        // Deux fois le même nom : ce qui les distingue complète chacun de leurs deux noms.
        var older = Image(1, "Windows 11 Pro", build: 22631) with { DisplayName = "Windows 11 Professionnel" };
        var request = Request(Source(@"D:\a.wim", images: pro)) with { Sources = [Source(@"D:\a.wim", images: pro), Source(@"D:\c.wim", images: older)] };
        Assert.Equal(
            [("Windows 11 Pro (26100)", "Windows 11 Professionnel (26100)"), ("Windows 11 Pro (22631)", "Windows 11 Professionnel (22631)")],
            ConversionNames.Resolve(request).Select(e => (e.Name, e.DisplayName!)));
        Assert.Contains("« Windows 11 Professionnel (22631) »", ConversionPlanner.BuildPlan(request).Issues.Last(i => i.Code == ConversionIssues.Renamed).Message, StringComparison.Ordinal);

        // Un nom choisi vaut pour les deux.
        Assert.Equal("Poste", Assert.Single(ConversionNames.Resolve(Request(Source(@"D:\a.wim", images: pro)) with { Editions = [new(0, 1) { Name = "Poste" }] })).DisplayName);
    }

    [Fact]
    public void BootEdition_IsMarkedAgain_WhenDismWritesTheImage()
    {
        var boot = Source(@"D:\boot.wim", images: [Image(1, "Microsoft Windows PE (amd64)"), Image(2, "Microsoft Windows Setup (amd64)")]) with { BootIndex = 2 };

        Assert.Equal([false, true], Marked(Request(boot) with { Compression = CompressionKind.Fast }));
        Assert.Equal([true], Marked(Request(boot) with { Editions = [new(0, 2)] }));
        Assert.Equal([true, false, false], Marked(Request(boot) with { Editions = [new(0, 2), new(0, 1), new(0, 2) { Name = "Copie" }] }));
        Assert.Equal([false, true], Marked(Request(boot, @"D:\Sortie\b.swm", format: InstallImageFormat.Swm) with { Editions = [new(0, 1) { Name = "A" }, new(0, 2)] }));
        Assert.Equal([false, true, false, false], Marked(Request(boot) with { Sources = [boot, boot with { Path = @"D:\autre\boot.wim", Parts = [@"D:\autre\boot.wim"] }] }));

        // Sans édition de démarrage dans le résultat, ou dans un ESD, qui ne démarre pas : aucune marque.
        Assert.Equal([false], Marked(Request(boot) with { Editions = [new(0, 1)] }));
        Assert.Equal([false, false], Marked(Request(boot with { BootIndex = 0 }) with { Compression = CompressionKind.Fast }));
        Assert.Equal([false, false], Marked(Request(boot, @"D:\Sortie\b.esd", format: InstallImageFormat.Esd)));

        static bool[] Marked(ConversionRequest request)
        {
            var plan = ConversionPlanner.BuildPlan(request);
            Assert.False(plan.HasErrors, string.Join('\n', plan.Issues));
            return [.. plan.Steps.Where(s => s.Id.StartsWith("convert:edition-", StringComparison.Ordinal)).Select(s => Assert.Single(s.Actions.OfType<PowerShellAction>()).Script!.Contains("$NtlBootable = $true", StringComparison.Ordinal))];
        }
    }

    [Fact]
    public void Iso_IsMadeByTheMediaPlanner()
    {
        var plan = ConversionPlanner.BuildPlan(Request(Media(), @"D:\Sortie\neuf.iso", ConversionResult.Iso, InstallImageFormat.Swm) with { IsoLabel = "ATELIER", IsoBootMode = IsoBootMode.UefiOnly });

        Assert.False(plan.HasErrors, string.Join('\n', plan.Issues));
        var text = string.Join('\n', plan.Steps.SelectMany(s => s.Actions).OfType<PowerShellAction>().Select(a => a.Script));
        Assert.Contains("ATELIER", text, StringComparison.Ordinal);
        Assert.Contains(@"D:\Sortie\neuf.iso", text, StringComparison.Ordinal);
        Assert.Equal("convert:finish", plan.Steps[^1].Id);
    }

    [Theory]
    [InlineData("CCCOMA_X64FRE_FR-FR_DV9", null, "CCCOMA_X64FRE_FR-FR_DV9")]
    [InlineData("CCCOMA_X64FRE_FR-FR_DV9", " ATELIER ", "ATELIER")]
    [InlineData("a/b", null, "NTLIKE_WIN")]
    [InlineData(null, "", "NTLIKE_WIN")]
    public void Iso_KeepsTheLabelOfItsMedia(string? label, string? chosen, string expected)
    {
        var request = Request(Media() with { Label = label }, @"D:\Sortie\neuf.iso", ConversionResult.Iso) with { IsoLabel = chosen };

        Assert.Equal(expected, ConversionPlanner.LabelOf(request));
        Assert.Contains(ConversionPlanner.BuildPlan(request).Steps.SelectMany(s => s.Actions).OfType<PowerShellAction>(), a => a.Script!.Contains($"'{expected}'", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(InstallImageFormat.Swm, 700L << 20, 700)]
    [InlineData(InstallImageFormat.Swm, (700L << 20) + 1, 701)]
    [InlineData(InstallImageFormat.Swm, 3000, 50)]
    [InlineData(InstallImageFormat.Wim, 700L << 20, 3800)]
    public void PartSize_StaysThatOfTheSet(InstallImageFormat format, long bytes, int expected) =>
        Assert.Equal(expected, ConversionRequest.PartSizeOf(Source(@"D:\a.swm", format) with { LargestPartBytes = bytes }));

    [Fact]
    public void ScopeAlwaysCloses_AndAFailureCleansUp()
    {
        foreach (var request in new[] { Request(Source(@"D:\a.wim")), Request(Media(), @"D:\s", ConversionResult.Folder), Request(Media(), @"D:\s.iso", ConversionResult.Iso) })
        {
            var plan = ConversionPlanner.BuildPlan(request);
            var opened = Assert.Single(plan.Steps, s => s.OpensScope is not null).OpensScope!;
            Assert.Equal(opened.ScopeId, Assert.Single(plan.Steps, s => s.ClosesScope is not null).ClosesScope!.ScopeId);
            Assert.Contains(opened.Rollback, a => a is DeletePathAction);
        }
    }

    [Fact]
    public void Errors_StopWhatCannotBeRight()
    {
        var wim = Source(@"D:\a.wim");
        Issue(Request(wim) with { Sources = [] }, ConversionIssues.NothingToDo);
        Issue(Request(wim) with { Editions = [new(0, 9), new(0, 1)] }, ConversionIssues.MissingEdition);
        Issue(Request(wim, "b.wim"), ConversionIssues.InvalidDestination);
        Issue(Request(wim, @"D:\b.esd"), ConversionIssues.InvalidDestination);
        Issue(Request(wim, @"D:\b.iso", ConversionResult.Iso), ConversionIssues.MediaRequired);
        Issue(Request(Media(@"D:\b.iso"), @"D:\B.ISO", ConversionResult.Iso) with { Overwrite = true }, ConversionIssues.DestinationConflict);
        Issue(Request(Source(@"D:\support", kind: ConversionSourceKind.MediaFolder), @"D:\support\sources", ConversionResult.Folder), ConversionIssues.DestinationConflict);
        Issue(Request(wim, @"D:\b.swm", format: InstallImageFormat.Swm) with { PartSizeMb = 10 }, ConversionIssues.InvalidSize);
        Issue(Request(wim, @"D:\b.vhdx", ConversionResult.VirtualDisk) with { Editions = [new(0, 1)], DiskSizeGb = 5 }, ConversionIssues.InvalidSize);
        Issue(Request(wim, @"D:\b.vhdx", ConversionResult.VirtualDisk), ConversionIssues.NothingToDo);
        Issue(Request(wim) with { Editions = [new(0, 1) { Name = "a\u0001" }] }, ConversionIssues.InvalidText);
        Issue(Request(Source(@"D:\a.swm", InstallImageFormat.Swm) with { Parts = [@"D:\a.swm", @"D:\reste2.swm"] }) with { Compression = CompressionKind.Fast }, ConversionIssues.PartNames);
    }

    [Fact]
    public void WhatMaySurprise_IsSaid()
    {
        var wim = Source(@"D:\a.wim");
        Assert.Equal(IssueSeverity.Warning, Issue(Request(wim, @"D:\b.swm", format: InstallImageFormat.Swm) with { PartSizeMb = 5000 }, ConversionIssues.Fat32).Severity);
        NoIssue(Request(wim, @"D:\b.swm", format: InstallImageFormat.Swm), ConversionIssues.Fat32);
        Assert.Equal(IssueSeverity.Info, Issue(Request(wim, @"D:\b.esd", format: InstallImageFormat.Esd), ConversionIssues.SlowCompression).Severity);
        NoIssue(Request(wim), ConversionIssues.SlowCompression);
        Assert.Contains("(2)", Issue(Request(wim) with { Editions = [new(0, 1), new(0, 1)] }, ConversionIssues.Renamed).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ExistingResult_IsReplacedOnlyOnRequest()
    {
        var inputs = new InMemoryPlanInputs().AddText(@"D:\Sortie\b.wim", "x");
        var request = Request(Source(@"D:\a.wim"));

        Assert.Equal(IssueSeverity.Error, Issue(request, ConversionIssues.DestinationExists, inputs).Severity);
        Assert.False(ConversionPlanner.BuildPlan(request with { Overwrite = true }, inputs: inputs).HasErrors);
    }

    [Fact]
    public void PartsOfAnotherImage_AreReplacedOnlyOnRequest()
    {
        var inputs = new InMemoryPlanInputs();
        foreach (var part in Directory.GetFiles(Data("swm")))
        {
            inputs.AddBytes(@"D:\Sortie\" + Path.GetFileName(part), File.ReadAllBytes(part));
        }

        inputs.AddText(@"D:\Sortie\installe5.swm", "x").AddText(@"D:\Sortie\install02.swm", "x");
        var request = Request(Source(@"D:\a.wim"), @"D:\Sortie\install.swm", format: InstallImageFormat.Swm);

        // Les parties du jeu remplacé partent avec lui.
        Assert.Empty(ConversionPlanner.FindForeignParts(request, inputs));
        inputs.AddBytes(@"D:\Sortie\install5.swm", File.ReadAllBytes(Data("install.wim")));
        Assert.Equal([@"D:\Sortie\install5.swm"], ConversionPlanner.FindForeignParts(request, inputs));

        // Sans la première partie, les autres sont celles d'une image dont le résultat prendrait le nom.
        var alone = new InMemoryPlanInputs().AddBytes(@"D:\Sortie\install2.swm", File.ReadAllBytes(Data("swm", "install2.swm")));
        Assert.Contains("install2.swm", Issue(request, ConversionIssues.DestinationExists, alone).Message, StringComparison.Ordinal);
        Assert.False(ConversionPlanner.BuildPlan(request with { Overwrite = true }, inputs: alone).HasErrors);
        Assert.Empty(ConversionPlanner.FindForeignParts(request with { Destination = @"D:\Sortie\install.wim", Format = InstallImageFormat.Wim }, alone));

        // Un support changé sur place a le même nom d'image.
        var media = Source(@"D:\support", kind: ConversionSourceKind.MediaFolder);
        var place = new InMemoryPlanInputs().AddText(@"D:\support\sources\install.wim", "x").AddText(@"D:\support\sources\install2.swm", "x");
        Assert.Equal([@"D:\support\sources\install2.swm"], ConversionPlanner.FindForeignParts(Request(media, @"D:\support", ConversionResult.Folder, InstallImageFormat.Swm), place));
    }

    [Fact]
    public void Media_SaysWhatItsSetupCannotInstall()
    {
        var newest = Media(images: Image(1, "Windows 11 Pro", build: 26100));
        var arm = Source(@"D:\arm.wim", images: Image(1, "Windows 11 Pro ARM", architecture: ImageArchitecture.Arm64));
        var ten = Source(@"D:\dix.wim", images: Image(1, "Windows 10 Pro", build: 19045));
        var later = Source(@"D:\tard.wim", images: Image(1, "Windows 11 26H1", build: 28000));
        var request = Request(newest, @"D:\tout", ConversionResult.Folder) with { Sources = [newest, arm, ten, later], Overwrite = false };

        Assert.Contains("Windows 11 Pro ARM", Issue(request, ConversionIssues.SetupArchitecture).Message, StringComparison.Ordinal);
        Assert.Contains("Windows 11 26H1", Issue(request, ConversionIssues.SetupOlder).Message, StringComparison.Ordinal);
        Issue(request, ConversionIssues.SeveralVersions);
        Assert.False(ConversionPlanner.BuildPlan(request).HasErrors);

        // Une image seule n'a pas de programme d'installation.
        NoIssue(request with { Result = ConversionResult.Image, Destination = @"D:\t.wim" }, ConversionIssues.SeveralVersions);

        // Un programme d'installation 32 bits installe aussi du 64 bits.
        var x86 = newest with { Setup = new SetupVersion(ImageArchitecture.X86, 26100, 1) };
        NoIssue(Request(x86, @"D:\tout", ConversionResult.Folder), ConversionIssues.SetupArchitecture);
    }

    [Theory]
    [InlineData(17763, 20348, "Server", true)]
    [InlineData(17763, 19045, "Client", true)]
    [InlineData(26100, 28000, "Client", true)]
    [InlineData(19041, 19045, "Client", false)]
    [InlineData(26100, 26200, "Client", false)]
    public void SeveralVersions_AreThoseThatShareNoUpdate(int first, int second, string type, bool expected)
    {
        var newest = Media(images: Image(1, "A", build: second, type: type));
        var request = Request(newest, @"D:\tout", ConversionResult.Folder) with { Sources = [newest, Source(@"D:\b.wim", images: Image(1, "B", build: first, type: type))] };

        Assert.Equal(expected, ConversionPlanner.BuildPlan(request).Issues.Any(i => i.Code == ConversionIssues.SeveralVersions));
    }

    [Theory]
    [InlineData(26100, 26200, false)]
    [InlineData(19041, 19045, false)]
    [InlineData(22621, 26200, true)]
    [InlineData(26100, 28000, true)]
    public void SetupOlder_IsNotSaidOfTheMediaThatMicrosoftMakes(int setup, int edition, bool expected)
    {
        // L'ISO de 25H2 : DISM dit 26200 d'install.wim et 26100 de boot.wim.
        var media = Media(images: Image(1, "Windows 11 Pro", build: edition)) with { Setup = new SetupVersion(ImageArchitecture.Amd64, setup, 1) };

        Assert.Equal(expected, ConversionPlanner.BuildPlan(Request(media, @"D:\tout", ConversionResult.Folder)).Issues.Any(i => i.Code == ConversionIssues.SetupOlder));
    }

    [Theory]
    [InlineData(null, false, true)]
    [InlineData("[Channel]\r\nRetail\r\n", false, false)]
    [InlineData(null, true, false)]
    public void GatheredEditions_AreAllOffered_WhenNothingSaysSo(string? config, bool chosen, bool added)
    {
        // Sans ei.cfg, la clé du micrologiciel d'un PC de marque choisit à la place de l'utilisateur.
        var media = Media() with { EditionConfig = config, AnswerFile = chosen ? "<MetaData><Key>/IMAGE/INDEX</Key></MetaData>" : null };
        var request = Request(media, @"D:\s", ConversionResult.Folder) with { Sources = [media, Source(@"D:\b.wim", images: Image(1, "Autre"))] };

        var written = ConversionPlanner.BuildPlan(request).Steps.SelectMany(s => s.Actions).OfType<WriteTextFileAction>().SingleOrDefault();
        Assert.Equal(added ? "[Channel]\r\nRetail\r\n[VL]\r\n0\r\n" : null, written?.Content);
        if (added)
        {
            Assert.Equal("ei.cfg est ajouté, pour que toutes les éditions soient proposées.", Issue(request, ConversionIssues.EditionFiles).Message);
        }

        // Une seule source, une seule édition, ou l'option : le support reste comme il est.
        NoIssue(request with { Sources = [media] }, ConversionIssues.EditionFiles);
        NoIssue(request with { Editions = [new(1, 1)] }, ConversionIssues.EditionFiles);
        NoIssue(request with { KeepEditionFiles = true }, ConversionIssues.EditionFiles);
    }

    [Fact]
    public void ChooseMedia_TakesTheNewestSetup()
    {
        var old = Media(@"D:\a.iso", images: Image(1, "A", build: 19045)) with { Setup = new SetupVersion(ImageArchitecture.Amd64, 19045, 1) };
        var request = new ConversionRequest { Sources = [Source(@"D:\x.wim"), old, Media(@"D:\b.iso", images: Image(1, "B"))], Result = ConversionResult.Folder, Destination = @"D:\s", WorkspaceRoot = @"C:\NTLike" };

        Assert.Equal(2, ConversionPlanner.ChooseMedia(request));
        Assert.Equal(1, ConversionPlanner.ChooseMedia(request with { MediaSource = 1 }));
        Assert.Null(ConversionPlanner.ChooseMedia(request with { MediaSource = 0 }));
    }

    [Theory]
    [InlineData("[EditionID]\r\nCore\r\n[Channel]\r\nRetail\r\n", true)]
    [InlineData("[EditionID]\r\n\r\n[Channel]\r\nVolume\r\n[VL]\r\n1\r\n", false)]
    [InlineData("[Channel]\r\nRetail\r\n", false)]
    public void EditionConfig_NoLongerHidesTheOthers(string config, bool changes)
    {
        var request = Request(Media() with { EditionConfig = config, HasProductKeyFile = true }, @"D:\s", ConversionResult.Folder) with { Editions = [new(0, 2), new(0, 1)] };
        var actions = ConversionPlanner.BuildPlan(request).Steps.SelectMany(s => s.Actions).ToList();
        var written = actions.OfType<WriteTextFileAction>().SingleOrDefault();

        Assert.Equal(changes, written is not null);
        Assert.DoesNotContain("Core", written?.Content ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains(actions, a => a is DeletePathAction { Path: var path } && path.EndsWith("PID.txt", StringComparison.Ordinal));
        Issue(request, ConversionIssues.EditionFiles);

        var kept = request with { KeepEditionFiles = true };
        NoIssue(kept, ConversionIssues.EditionFiles);
        Issue(kept, ConversionIssues.Unused);

        // Rien ne change : le support garde ses fichiers.
        NoIssue(request with { Editions = [] }, ConversionIssues.EditionFiles);
    }

    [Theory]
    [InlineData("<MetaData><Key>/IMAGE/INDEX</Key></MetaData>", true)]
    [InlineData("<ProductKey><WillShowUI>Never</WillShowUI><Key>AAAAA-BBBBB</Key></ProductKey>", true)]
    [InlineData("<ProductKey><WillShowUI>Never</WillShowUI><Key></Key></ProductKey>", false)]
    [InlineData("<ProductKey><WillShowUI>Never</WillShowUI></ProductKey><Key>a</Key>", false)]
    public void AnswerFile_ThatChoosesAnEdition_IsSaid(string answer, bool expected)
    {
        var request = Request(Media() with { AnswerFile = answer }, @"D:\s", ConversionResult.Folder);
        Assert.Equal(expected, ConversionPlanner.BuildPlan(request).Issues.Any(i => i.Code == ConversionIssues.AnswerFile));
    }

    [Fact]
    public void Names_AreMadeUniqueByWhatDiffers()
    {
        var request = new ConversionRequest
        {
            Sources = [Source(@"D:\fr.wim", images: Image(1, "Windows 11 Pro")), Source(@"D:\en.wim", images: Image(1, "Windows 11 Pro", language: "en-US")), Source(@"D:\vieux.wim", images: Image(1, "Windows 11 Pro", build: 22631))],
            Destination = @"D:\t.wim",
            Result = ConversionResult.Image,
            WorkspaceRoot = @"C:\NTLike",
        };

        Assert.Equal(["Windows 11 Pro (fr-FR, 26100)", "Windows 11 Pro (en-US)", "Windows 11 Pro (22631)"], ConversionNames.Resolve(request).Select(e => e.Name));
        Assert.Equal(["Windows 11 Pro (fr-FR)", "Windows 11 Pro (en-US)"], ConversionNames.Resolve(request with { Sources = [.. request.Sources.Take(2)] }).Select(e => e.Name));
        Assert.Equal(["Windows 11 Pro", "Windows 11 Pro (2)", "Windows 11 Pro (3)"], ConversionNames.Resolve(request with { Editions = [new(0, 1), new(0, 1), new(0, 1)] }).Select(e => e.Name));

        // Un nom choisi reste, même répété : c'est seulement dit.
        var chosen = request with { Editions = [new(0, 1) { Name = "Poste" }, new(1, 1) { Name = "Poste" }] };
        Assert.Equal(["Poste", "Poste"], ConversionNames.Resolve(chosen).Select(e => e.Name));
        Assert.Equal(IssueSeverity.Warning, Issue(chosen, ConversionIssues.SameName).Severity);
    }

    [Fact]
    public void Suggest_GivesANameForEachResult()
    {
        var source = Media(@"D:\ISO\Win11.iso");
        Assert.Equal("Win11.swm", ConversionNames.Suggest(source, ConversionResult.Image, InstallImageFormat.Swm));
        Assert.Equal("Win11.vhdx", ConversionNames.Suggest(source, ConversionResult.VirtualDisk, InstallImageFormat.Wim));
        Assert.Equal("Win11", ConversionNames.Suggest(source, ConversionResult.Folder, InstallImageFormat.Wim));
    }

    [Fact]
    public void Space_IsAskedOnTheVolumeOfTheResult()
    {
        var plan = ConversionPlanner.BuildPlan(Request(Source(@"D:\a.wim"), @"E:\b.wim"));

        var need = Assert.Single(plan.Steps.SelectMany(s => s.DiskSpace));
        Assert.StartsWith(@"E:\", need.Path, StringComparison.Ordinal);
        Assert.Equal(5L << 30, need.Bytes);
    }

    [Fact]
    public void Script_IsTheSameWork()
    {
        var plan = ConversionPlanner.BuildPlan(Request(Source(@"D:\a.wim"), @"E:\b.esd", format: InstallImageFormat.Esd) with { Editions = [new(0, 1) { Name = "A" }] });
        var script = new PowerShellScriptExporter().Export(plan);

        Assert.Contains("/Export-Image", script, StringComparison.Ordinal);
        Assert.Contains("SetInformation", script, StringComparison.Ordinal);
    }
}
