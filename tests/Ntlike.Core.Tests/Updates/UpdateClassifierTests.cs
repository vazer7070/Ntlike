using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Updates;

namespace Ntlike.Core.Tests.Updates;

public class UpdateClassifierTests
{
    [Theory]
    [InlineData(@"D:\U\windows11.0-kb5048667-x64_d0ef2f1b9f68a4dc4b5c8b1ce7dd1dfdc7b2d9e8.msu", UpdateKind.Cumulative, UpdateKindSource.Default)]
    [InlineData(@"D:\U\SSU-26100.2592-x64.cab", UpdateKind.ServicingStack, UpdateKindSource.FileName)]
    [InlineData(@"D:\U\windows10.0-kb5005260-x64-servicingstack.msu", UpdateKind.ServicingStack, UpdateKindSource.FileName)]
    [InlineData(@"D:\U\windows11.0-kb5049624-x64-ndp481_8b0e1b5b6c0c4c1d2a1f6e6f0b9d0a3c2c1e7a4b.msu", UpdateKind.DotNet, UpdateKindSource.FileName)]
    [InlineData(@"D:\U\Microsoft-Windows-Client-Language-Pack_x64_fr-fr.cab", UpdateKind.LanguagePack, UpdateKindSource.FileName)]
    [InlineData(@"D:\U\Microsoft-Windows-LanguageFeatures-Basic-fr-fr-Package~31bf3856ad364e35~amd64~~.cab", UpdateKind.FeatureOnDemand, UpdateKindSource.FileName)]
    [InlineData(@"D:\U\Microsoft-Windows-NetFx3-OnDemand-Package~31bf3856ad364e35~amd64~~.cab", UpdateKind.FeatureOnDemand, UpdateKindSource.FileName)]
    [InlineData(@"D:\U\WinPE-WMI_fr-fr.cab", UpdateKind.WinPEComponent, UpdateKindSource.FileName)]
    [InlineData(@"D:\U\lp.cab", UpdateKind.WinPEComponent, UpdateKindSource.FileName)]
    [InlineData(@"D:\U\safeos.cab", UpdateKind.SafeOS, UpdateKindSource.FileName)]
    [InlineData(@"D:\U\setupdu.cab", UpdateKind.SetupDynamicUpdate, UpdateKindSource.FileName)]
    [InlineData(@"D:\U\kb5043080-checkpoint.msu", UpdateKind.Checkpoint, UpdateKindSource.FileName)]
    [InlineData(@"D:\U\windows10.0-kb5015684-x64_d2721bd1.msu", UpdateKind.Enablement, UpdateKindSource.FileName)]
    [InlineData(@"D:\U\contoso-hotfix.cab", UpdateKind.Other, UpdateKindSource.Default)]
    [InlineData(@"D:\U\windows11.0-kb5050575-x64_aaaa.cab", UpdateKind.Other, UpdateKindSource.Default)]
    public void Classify_UsesFileNameMarkers(string path, UpdateKind kind, UpdateKindSource source)
    {
        var file = UpdateClassifier.Classify(path);

        Assert.Equal(kind, file.Kind);
        Assert.Equal(source, file.KindSource);
    }

    [Theory]
    [InlineData(@"D:\Updates\SSU\windows10.0-kb5014032-x64_aaaa.msu", UpdateKind.ServicingStack)]
    [InlineData(@"D:\Updates\Safe OS\windows11.0-kb5050575-x64_aaaa.cab", UpdateKind.SafeOS)]
    [InlineData(@"D:\Updates\SetupDU\windows11.0-kb5050576-x64_bbbb.cab", UpdateKind.SetupDynamicUpdate)]
    [InlineData(@"D:\Updates\Checkpoints\windows11.0-kb5043080-x64_cccc.msu", UpdateKind.Checkpoint)]
    [InlineData(@"D:\Updates\DotNet\windows11.0-kb5049624-x64_dddd.msu", UpdateKind.DotNet)]
    [InlineData(@"D:\Updates\WinPE_OCs\fr-fr\something.cab", UpdateKind.WinPEComponent)]
    public void Classify_UsesFolderHintsUpToThePackageRoot(string path, UpdateKind kind)
    {
        var file = UpdateClassifier.Classify(path, packageRoot: @"D:\Updates");

        Assert.Equal(kind, file.Kind);
        Assert.Equal(UpdateKindSource.Folder, file.KindSource);
    }

    [Fact]
    public void Classify_IgnoresFolderHintsThatContradictTheExtension_AndFoldersAboveTheRoot()
    {
        var msuInSafeOs = UpdateClassifier.Classify(@"D:\Updates\SafeOS\windows11.0-kb5048667-x64_aaaa.msu", packageRoot: @"D:\Updates");
        var aboveRoot = UpdateClassifier.Classify(@"D:\SSU\Updates\windows11.0-kb5048667-x64_aaaa.msu", packageRoot: @"D:\SSU\Updates");
        var explicitFile = UpdateClassifier.Classify(@"D:\Setup\Downloads\windows11.0-kb5048667-x64_aaaa.msu");

        Assert.Equal(UpdateKind.Cumulative, msuInSafeOs.Kind);
        Assert.Equal(UpdateKind.Cumulative, aboveRoot.Kind);
        Assert.Equal(UpdateKind.Cumulative, explicitFile.Kind);
        Assert.Equal(UpdateKindSource.Default, explicitFile.KindSource);
    }

    [Fact]
    public void Classify_ExplicitKindWins()
    {
        var file = UpdateClassifier.Classify(@"D:\U\windows11.0-kb5043080-x64_aaaa.msu", UpdateKind.Checkpoint);

        Assert.Equal(UpdateKind.Checkpoint, file.Kind);
        Assert.Equal(UpdateKindSource.Explicit, file.KindSource);
    }

    [Theory]
    [InlineData("windows11.0-kb5048667-x64_d0ef.msu", 5048667, ImageArchitecture.Amd64)]
    [InlineData("windows11.0-kb5048667-arm64_d0ef.msu", 5048667, ImageArchitecture.Arm64)]
    [InlineData("windows10.0-kb5048652-x86_aaaa.msu", 5048652, ImageArchitecture.X86)]
    [InlineData("Microsoft-Windows-NetFx3-OnDemand-Package~31bf3856ad364e35~wow64~~.cab", null, ImageArchitecture.Unknown)]
    [InlineData("KB12345.msu", null, ImageArchitecture.Unknown)]
    public void Classify_ReadsKbNumberAndArchitecture(string fileName, int? kb, ImageArchitecture architecture)
    {
        var file = UpdateClassifier.Classify(@"D:\U\" + fileName);

        Assert.Equal(kb, file.KbNumber);
        Assert.Equal(architecture, file.Architecture);
    }

    [Fact]
    public void Classify_TakesTheArchitectureFromAFolderWhenTheNameHasNone()
    {
        var file = UpdateClassifier.Classify(@"C:\ADK\amd64\WinPE_OCs\WinPE-WMI.cab", packageRoot: @"C:\ADK\amd64");

        Assert.Equal(ImageArchitecture.Amd64, file.Architecture);
        Assert.Null(file.Language);
    }

    [Theory]
    [InlineData("WinPE-WMI_fr-fr.cab", "fr-fr")]
    [InlineData("WinPE-FontSupport-ja-jp.cab", "ja-jp")]
    [InlineData("WinPE-Speech-TTS-fr-fr.cab", "fr-fr")]
    [InlineData("Microsoft-Windows-Client-Language-Pack_x64_sr-latn-rs.cab", "sr-latn-rs")]
    [InlineData("WinPE-Speech-TTS.cab", null)]
    [InlineData("WinPE-Setup-Client.cab", null)]
    public void Classify_ReadsATrailingLanguage(string fileName, string? language) =>
        Assert.Equal(language, UpdateClassifier.Classify(@"D:\U\" + fileName).Language);

    [Fact]
    public void ClassifyFolder_UsesTheFolderNameOrOther()
    {
        Assert.Equal(UpdateKind.ServicingStack, UpdateClassifier.ClassifyFolder(@"D:\Updates\SSU\").Kind);
        Assert.Equal(UpdateKind.Other, UpdateClassifier.ClassifyFolder(@"D:\Updates").Kind);
        Assert.True(UpdateClassifier.ClassifyFolder(@"D:\Updates").IsFolder);
        Assert.Equal(UpdateKind.DotNet, UpdateClassifier.ClassifyFolder(@"D:\Updates", UpdateKind.DotNet).Kind);
    }

    [Theory]
    [InlineData(UpdateKind.ServicingStack, ImageTargets.All)]
    [InlineData(UpdateKind.Cumulative, ImageTargets.All)]
    [InlineData(UpdateKind.Checkpoint, ImageTargets.Install | ImageTargets.Boot)]
    [InlineData(UpdateKind.Enablement, ImageTargets.Install)]
    [InlineData(UpdateKind.DotNet, ImageTargets.Install)]
    [InlineData(UpdateKind.LanguagePack, ImageTargets.Install)]
    [InlineData(UpdateKind.FeatureOnDemand, ImageTargets.Install)]
    [InlineData(UpdateKind.SafeOS, ImageTargets.WinRE)]
    [InlineData(UpdateKind.WinPEComponent, ImageTargets.WinRE | ImageTargets.Boot)]
    [InlineData(UpdateKind.SetupDynamicUpdate, ImageTargets.None)]
    [InlineData(UpdateKind.Other, ImageTargets.All)]
    public void ApplicableTargets_FollowTheDocumentedImageRules(UpdateKind kind, ImageTargets expected) =>
        Assert.Equal(expected, UpdateClassifier.ApplicableTargets(kind));

    [Fact]
    public void AppliesTo_TreatsTheDeploymentKitLikeWinPE() =>
        Assert.True(UpdateClassifier.AppliesTo(UpdateKind.WinPEComponent, ImageTargetKind.Kit));

    [Fact]
    public void OrderWinPEComponents_FollowsDependenciesThenLanguagePackThenLanguageCabs()
    {
        var names = new[]
        {
            "WinPE-PowerShell_fr-fr.cab", "WinPE-StorageWMI.cab", "lp.cab", "WinPE-PowerShell.cab", "WinPE-WMI_fr-fr.cab",
            "WinPE-Scripting.cab", "WinPE-NetFx.cab", "WinPE-HTA.cab", "WinPE-WMI.cab", "WinPE-Dot3Svc.cab", "WinPE-DismCmdlets.cab",
        };

        var ordered = UpdateClassifier.OrderWinPEComponents(names.Select(n => UpdateClassifier.Classify(@"D:\OCs\" + n))).Select(f => f.FileName);

        Assert.Equal(
            [
                "WinPE-WMI.cab", "WinPE-NetFx.cab", "WinPE-Scripting.cab", "WinPE-HTA.cab", "WinPE-PowerShell.cab", "WinPE-StorageWMI.cab",
                "WinPE-DismCmdlets.cab", "WinPE-Dot3Svc.cab", "lp.cab", "WinPE-WMI_fr-fr.cab", "WinPE-PowerShell_fr-fr.cab",
            ],
            ordered);
    }

    [Fact]
    public void KindLabels_AreFrench()
    {
        Assert.Equal("pile de maintenance", UpdateClassifier.KindLabel(UpdateKind.ServicingStack));
        Assert.Equal("mise à jour dynamique du programme d'installation", UpdateClassifier.KindLabel(UpdateKind.SetupDynamicUpdate));
    }
}
