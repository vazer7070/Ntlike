using Ntlike.Core.Deployment;
using Ntlike.Core.Dism;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Deployment;

/// <summary>
/// Image finale vue par les modules : dans un plan complet, le fichier de réponses du support, l'import WDS et le kit réseau
/// désignent le fichier et l'index que le module Image produit réellement (éditions supprimées, ESD, SWM, image seule).
/// </summary>
public class ProducedImageTests
{
    private const string WdsScript = @"WDS\Import-NtlikeInstallImage.ps1";
    private const string DeployScript = @"NetworkKit\Share\Scripts\deploy.cmd";

    /// <summary>Trois éditions ; la troisième puis la deuxième sont traitées.</summary>
    private static BuildRequest Request(string source, SourceKind kind)
    {
        WimImageInfo Edition(int index, string name)
        {
            var image = TestContexts.Windows11Pro(index);
            image.Name = name;
            return image;
        }

        return new BuildRequest
        {
            SourcePath = source,
            SourceKind = kind,
            WorkspaceRoot = TestContexts.Workspace,
            Indexes = [3, 2],
            KnownImages = [Edition(1, "Windows 11 Famille"), Edition(2, "Windows 11 Éducation"), Edition(3, "Windows 11 Pro")],
            Timestamp = TestContexts.FixedTime,
        };
    }

    private static Preset AllConsumers(Action<OutputOptions> output) => Deploy.Preset(p =>
    {
        p.Unattend.Enabled = true;
        p.Unattend.WriteToMedia = true;
        p.Unattend.EditionName = "Windows 11 Pro";
        p.Deployment.Wds.Enabled = true;
        p.Deployment.Network.Enabled = true;
        p.Deployment.Network.SharePath = @"\\srv-deploy\NTLikeDeploy$";
        p.Deployment.Network.ShareUser = @"CORP\svc-deploy";
        output(p.Output);
    });

    [Theory]
    [InlineData(@"D:\ISO\Win11.iso", SourceKind.Iso, false, @"C:\NTLike\Media\sources\install.wim", 3)]
    [InlineData(@"D:\ISO\Win11.iso", SourceKind.Iso, true, @"C:\NTLike\Media\sources\install.wim", 2)]
    [InlineData(@"D:\Images\master.wim", SourceKind.Wim, false, @"D:\Images\master.wim", 3)]
    [InlineData(@"D:\Images\master.wim", SourceKind.Wim, true, @"D:\Images\master.wim", 2)]
    [InlineData(@"D:\Images\master.esd", SourceKind.Esd, true, @"C:\NTLike\Output\master.wim", 2)]
    [InlineData(@"D:\Images\master.swm", SourceKind.Swm, false, @"C:\NTLike\Output\master.wim", 3)]
    public void Wim_IsTheSameForEveryConsumer(string source, SourceKind kind, bool removeOthers, string path, int index)
    {
        var plan = new PlanBuilder(FakeAdkTools.Full).Build(AllConsumers(o => o.RemoveOtherEditions = removeOthers), Request(source, kind));

        PlanAssert.WellFormed(plan.Steps, plan.Issues);
        var answer = Assert.Single(plan.Steps.ActionsOf<WriteTextFileAction>(), a => WinPathFileName(a.Path) == "autounattend.xml").Content;
        Assert.Contains("<Key>/IMAGE/INDEX</Key>", answer, StringComparison.Ordinal);
        Assert.Contains("<Value>" + index + "</Value>", answer, StringComparison.Ordinal);

        var wds = plan.Steps.OutputFile(WdsScript).Content;
        Assert.Contains("[string]$ImagePath = '" + path + "',", wds, StringComparison.Ordinal);
        Assert.Contains("[int]$SourceIndex = " + index + ",", wds, StringComparison.Ordinal);

        var staged = Assert.Single(Assert.Single(plan.Steps.Named("net-stage-image")).Actions.OfType<CopyAction>());
        Assert.Equal(path, staged.Source);
        Assert.Contains("set \"NTL_IMAGE=%NTL_SRC%\\Images\\install.wim\"", plan.Steps.OutputFile(DeployScript).Content, StringComparison.Ordinal);

        // L'index 1 du kit réseau (valeur par défaut) n'est une édition traitée que si l'édition 1 a été supprimée.
        Assert.Equal(!removeOthers, plan.Issues.Any(i => i.Code == "NTL-NET-021"));
    }

    [Theory]
    [InlineData(@"D:\ISO\Win11.iso", SourceKind.Iso, CompressionKind.Recovery, false, @"C:\NTLike\Media\sources\install.esd")]
    [InlineData(@"D:\Images\master.wim", SourceKind.Wim, CompressionKind.Recovery, false, @"C:\NTLike\Output\master.esd")]
    [InlineData(@"D:\ISO\Win11.iso", SourceKind.Iso, CompressionKind.Maximum, true, @"C:\NTLike\Media\sources\install.swm")]
    [InlineData(@"D:\Images\master.wim", SourceKind.Wim, CompressionKind.Maximum, true, @"C:\NTLike\Output\master.swm")]
    public void EsdAndSwm_AreStagedFromTheirRealPath_AndExportedForWds(string source, SourceKind kind, CompressionKind compression, bool split, string path)
    {
        var preset = AllConsumers(o =>
        {
            o.RemoveOtherEditions = true;
            o.Compression = compression;
            o.SplitImage = split;
        });
        var plan = new PlanBuilder(FakeAdkTools.Full).Build(preset, Request(source, kind));

        PlanAssert.WellFormed(plan.Steps, plan.Issues);
        Assert.Contains(plan.Issues, i => i.Code == "NTL-WDS-112" && i.Severity == IssueSeverity.Info);
        Assert.True(plan.Steps.WritesOutputFile(WdsScript));
        Assert.Contains(plan.Steps.CommandLines(), c => c.Contains("/Export-Image /SourceImageFile:\"" + path + "\"", StringComparison.Ordinal) && c.Contains(@"\Output\WDS\", StringComparison.Ordinal));

        var extension = split ? "swm" : "esd";
        var deploy = plan.Steps.OutputFile(DeployScript).Content;
        Assert.Contains("set \"NTL_IMAGE=%NTL_SRC%\\Images\\install." + extension + "\"", deploy, StringComparison.Ordinal);
        var stage = Assert.Single(Assert.Single(plan.Steps.Named("net-stage-image")).Actions);
        if (split)
        {
            var directory = path[..path.LastIndexOf('\\')];
            var script = Assert.IsType<PowerShellAction>(stage).Script;
            Assert.Contains("$ntlSource = '" + directory + "'", script, StringComparison.Ordinal);
            Assert.Contains("$ntlSourceBase = '" + path[(directory.Length + 1)..^4] + "'", script, StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal(path, Assert.IsType<CopyAction>(stage).Source);
        }

        var answer = Assert.Single(plan.Steps.ActionsOf<WriteTextFileAction>(), a => WinPathFileName(a.Path) == "autounattend.xml").Content;
        Assert.Contains("<Value>2</Value>", answer, StringComparison.Ordinal);
    }

    [Fact]
    public void ProducedInstallImage_IsStableBeforeAndAfterFinalization()
    {
        var preset = AllConsumers(o => o.SplitImage = true);
        var context = Deploy.Global(preset, Request(@"D:\Images\master.wim", SourceKind.Wim));

        var before = DeploymentLayout.ProducedInstallImage(context);
        _ = ImagePlanner.FinalizeInstallImage(context).ToList();

        Assert.Equal(@"C:\NTLike\Output\master.swm", before);
        Assert.Equal(before, DeploymentLayout.ProducedInstallImage(context));
        Assert.Equal(before, context.InstallImagePath);
    }

    private static string WinPathFileName(string path) => path[(path.LastIndexOf('\\') + 1)..];
}
