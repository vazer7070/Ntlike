using System.Text;
using Ntlike.Core.Deployment;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.Domain;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Deployment;

/// <summary>
/// Fichiers de réponses des artefacts (kit de capture FOG, partage du kit réseau, image et client WDS) : secrets, problèmes de
/// la génération, blob de jonction et édition déployée.
/// </summary>
public sealed class DeploymentAnswerFileTests
{
    private const string CustomFile = @"D:\Presets\reponses.xml";
    private const string UnpublishedKey = "ABCDE-FGHIJ-KLMNO-PQRST-UVWXY";
    private const string FogFile = @"FOG\CaptureKit\unattend-sysprep.xml";
    private const string ShareFile = @"NetworkKit\Share\Unattend\unattend.xml";
    private const string WdsImageFile = @"WDS\NTLike-ImageUnattend.xml";
    private const string WdsClientFile = @"WDS\NTLike-WdsClient.xml";

    /// <summary>Preset qui produit les trois artefacts (capture FOG, kit réseau publié, image WDS et son client).</summary>
    private static Preset AllArtifacts(Action<Preset>? configure = null) => Deploy.Preset(p =>
    {
        p.Deployment.Fog.Enabled = true;
        p.Deployment.Fog.InstallClient = false;
        p.Deployment.Network.Enabled = true;
        p.Deployment.Network.SharePath = @"\\srv-deploy\NTLikeDeploy$";
        p.Deployment.Network.ShareUser = @"CORP\svc-deploy";
        p.Deployment.Network.PublishToShare = true;
        p.Deployment.Wds.Enabled = true;
        p.Deployment.Wds.ConfigureClientUnattend = true;
        p.Deployment.Wds.AttachUnattendSecrets = true;
        p.Unattend.Enabled = true;
        configure?.Invoke(p);
    });

    private static InMemoryPlanInputs Custom(string element) => new InMemoryPlanInputs().AddText(
        CustomFile,
        "<unattend xmlns=\"urn:schemas-microsoft-com:unattend\"><settings pass=\"specialize\">" + element + "</settings></unattend>");

    private static List<PlanStep> Plan(PlanContext context) => DeploymentPlanner.CreateArtifacts(context).ToList();

    private static CopyAction CopyTo(IEnumerable<PlanStep> steps, string relativePath) =>
        Assert.Single(steps.ActionsOf<CopyAction>(), c => c.Destination == Deploy.Output + "\\" + relativePath);

    private static CopyAction PublishedShare(IEnumerable<PlanStep> steps) =>
        Assert.IsType<CopyAction>(Assert.Single(Assert.Single(steps.Named("net-publish")).Actions));

    // ----- Fichier personnalisé -----

    [Fact]
    public void CustomFile_WithAMachinePassword_IsCopiedAsSensitive_AndGivenToWdsWithAWarning()
    {
        var context = Deploy.Global(AllArtifacts(p => p.Unattend.CustomAnswerFile = CustomFile), inputs: Custom("<MachinePassword>x</MachinePassword>"));

        var steps = Plan(context);

        Assert.True(CopyTo(steps, FogFile).Sensitive);
        Assert.True(CopyTo(steps, ShareFile).Sensitive);
        Assert.True(PublishedShare(steps).Sensitive);
        Assert.True(CopyTo(steps, WdsImageFile).Sensitive);
        Assert.Contains("NTL-WDS-005", context.Codes(IssueSeverity.Warning));
        Assert.All(
            context.Issues.Where(i => i.Code is "NTL-FOG-021" or "NTL-NET-011"),
            i => Assert.Contains(" contient des mots de passe ou des identifiants", i.Message, StringComparison.Ordinal));
        Assert.Equal(2, context.Issues.Count(i => i.Code is "NTL-FOG-021" or "NTL-NET-011"));
    }

    [Theory]
    [InlineData("<MachinePassword>x</MachinePassword>")]
    [InlineData(null)]
    public void CustomFile_ThatMayHoldPasswords_IsNotGivenToWdsWithoutTheChoice(string? element)
    {
        var context = Deploy.Global(
            AllArtifacts(p =>
            {
                p.Unattend.CustomAnswerFile = CustomFile;
                p.Deployment.Wds.AttachUnattendSecrets = false;
            }),
            inputs: element is null ? null : Custom(element));

        var steps = Plan(context);

        Assert.DoesNotContain(steps.ActionsOf<CopyAction>(), c => c.Destination == Deploy.Output + "\\" + WdsImageFile);
        Assert.Contains("non associé", Assert.Single(context.Issues, i => i.Code == "NTL-WDS-005").Message, StringComparison.Ordinal);
        Assert.True(CopyTo(steps, FogFile).Sensitive);
    }

    [Fact]
    public void CustomFile_WithoutSecrets_IsAnOrdinaryCopy()
    {
        var context = Deploy.Global(AllArtifacts(p => p.Unattend.CustomAnswerFile = CustomFile), inputs: Custom("<ComputerName>*</ComputerName>"));

        var steps = Plan(context);

        Assert.All([CopyTo(steps, FogFile), CopyTo(steps, ShareFile), CopyTo(steps, WdsImageFile), PublishedShare(steps)], c => Assert.False(c.Sensitive));
        Assert.DoesNotContain(context.Issues, i => i.Code is "NTL-FOG-021" or "NTL-NET-011" or "NTL-WDS-005" or "NTL-WDS-019");
    }

    [Fact]
    public void CustomFile_NotReadWhilePlanning_IsTreatedAsSensitive()
    {
        var context = Deploy.Global(AllArtifacts(p => p.Unattend.CustomAnswerFile = CustomFile));

        var steps = Plan(context);

        Assert.True(CopyTo(steps, FogFile).Sensitive);
        Assert.True(CopyTo(steps, ShareFile).Sensitive);
        Assert.Contains("NTL-WDS-005", context.Codes(IssueSeverity.Warning));
        Assert.Contains("peut contenir des mots de passe", Assert.Single(context.Issues, i => i.Code == "NTL-NET-011").Message, StringComparison.Ordinal);
    }

    // ----- Clé de produit -----

    [Fact]
    public void UnpublishedProductKey_MakesTheFilesSensitive_AndNeverReachesTheWdsClientFile()
    {
        var context = Deploy.Global(AllArtifacts(p => p.Unattend.ProductKey = UnpublishedKey));

        var steps = Plan(context);

        var holders = steps.ActionsOf<WriteTextFileAction>().Where(f => f.Content.Contains(UnpublishedKey, StringComparison.Ordinal)).ToList();
        Assert.Equal(
            new[] { FogFile, ShareFile, WdsImageFile }.Select(f => Deploy.Output + "\\" + f).Order(),
            holders.Select(f => f.Path).Order());
        Assert.All(holders, f => Assert.True(f.Sensitive));
        Assert.True(PublishedShare(steps).Sensitive);

        Assert.False(steps.OutputFile(WdsClientFile).Sensitive);
        Assert.Contains("NTL-UNATT-076", context.Codes(IssueSeverity.Warning));
        Assert.Contains("clé de produit", Assert.Single(context.Issues, i => i.Code == "NTL-WDS-019").Message, StringComparison.Ordinal);
        Assert.DoesNotContain("NTL-WDS-005", context.Codes());
        Assert.DoesNotContain(context.Issues, i => i.Message.Contains(UnpublishedKey, StringComparison.Ordinal));
        Assert.Contains("contient une clé de produit non publiée", steps.OutputFile(@"FOG\CaptureKit\README.md").Content, StringComparison.Ordinal);
    }

    [Fact]
    public void PublishedProductKey_IsNotASecret()
    {
        var context = Deploy.Global(AllArtifacts(p => p.Unattend.ProductKey = "W269N-WFGWX-YVC9B-4J6C9-T83GX"));

        var steps = Plan(context);

        Assert.False(steps.OutputFile(FogFile).Sensitive);
        Assert.False(steps.OutputFile(WdsImageFile).Sensitive);
        Assert.DoesNotContain(context.Issues, i => i.Code is "NTL-WDS-019" or "NTL-UNATT-076");
    }

    // ----- Problèmes de la génération -----

    [Fact]
    public void SecretThatCannotBeResolved_IsReportedOnce()
    {
        var context = Deploy.Global(AllArtifacts(p =>
            p.Unattend.AdministratorPassword = new SecretValue { Storage = SecretStorage.Environment, Data = "NTLIKE_TEST_ABSENT" }));

        Plan(context);

        var issue = Assert.Single(context.Issues, i => i.Code == "NTL-SECRET-001");
        Assert.Equal(IssueSeverity.Error, issue.Severity);
        Assert.Contains("NTLIKE_TEST_ABSENT", issue.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void GeneratorIssues_AreReported_WithoutTheWdsClientNoticesAlreadyGiven()
    {
        var context = Deploy.Global(AllArtifacts(p => p.Unattend.SkipRearm = true));

        Plan(context);

        Assert.Contains("NTL-UNATT-083", context.Codes(IssueSeverity.Warning));
        Assert.DoesNotContain(context.Issues, i => i.Code is "NTL-UNATT-073" or "NTL-UNATT-074" or "NTL-UNATT-075");
        Assert.Equal(context.Issues.Count, context.Issues.Distinct().Count());
    }

    // ----- Jonction hors ligne -----

    [Fact]
    public void OfflineBlob_IsInsertedInTheArtifacts()
    {
        const string blobFile = @"D:\Jonction\PC-0001.txt";
        var inputs = new InMemoryPlanInputs().AddBytes(blobFile, Encoding.Unicode.GetBytes(OfflineDomainBlobTests.SampleBlob + "\0"));
        var context = Deploy.Global(
            AllArtifacts(p => p.Domain = new DomainJoinOptions { Mode = DomainJoinMode.OfflineBlob, BlobMethod = OfflineBlobMethod.Unattend, OfflineBlobFile = blobFile }),
            inputs: inputs);

        var steps = Plan(context);

        var holders = steps.ActionsOf<WriteTextFileAction>().Where(f => f.Content.Contains(OfflineDomainBlobTests.SampleBlob, StringComparison.Ordinal)).ToList();
        Assert.Equal(new[] { FogFile, ShareFile, WdsImageFile }.Select(f => Deploy.Output + "\\" + f).Order(), holders.Select(f => f.Path).Order());
        Assert.All(holders, f => Assert.True(f.Sensitive));
        Assert.Contains("NTL-WDS-005", context.Codes(IssueSeverity.Warning));
        Assert.DoesNotContain(context.Issues, i => i.Severity == IssueSeverity.Error);
    }

    [Fact]
    public void OfflineBlob_NotReadWhilePlanning_IsAnError()
    {
        var context = Deploy.Global(
            AllArtifacts(p => p.Domain = new DomainJoinOptions { Mode = DomainJoinMode.OfflineBlob, BlobMethod = OfflineBlobMethod.Unattend, OfflineBlobFile = @"D:\Jonction\PC-0001.txt" }));

        Plan(context);

        Assert.Contains(context.Issues, i => i.Severity == IssueSeverity.Error && i.Path == "domain.offlineBlobFile");
    }

    // ----- Édition déployée -----

    [Fact]
    public void ServerEdition_DoesNotTriggerTheChecksOfClientEditions()
    {
        static void StandardAccountOnly(Preset p)
        {
            p.Unattend.AdministratorPassword = SecretValue.FromPlain("P@ssw0rd!");
            p.Unattend.LocalAccounts.Add(new LocalAccount { Name = "Atelier", Password = SecretValue.FromPlain("x"), IsAdministrator = false });
        }

        var client = Deploy.Global(AllArtifacts(StandardAccountOnly), Request(TestContexts.Windows11Pro()));
        var server = Deploy.Global(AllArtifacts(StandardAccountOnly), Request(new WimImageInfo
        {
            Index = 1,
            Name = "Windows Server 2025 Standard",
            Architecture = ImageArchitecture.Amd64,
            Build = 26100,
            EditionId = "ServerStandard",
            InstallationType = "Server",
        }));

        Plan(client);
        Plan(server);

        Assert.Contains("NTL-UNATT-022", client.Codes());
        Assert.DoesNotContain("NTL-UNATT-022", server.Codes());

        static BuildRequest Request(WimImageInfo image)
        {
            var request = TestContexts.IsoRequest(1);
            request.KnownImages.Clear();
            request.KnownImages.Add(image);
            return request;
        }
    }
}
