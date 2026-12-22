using Ntlike.Core.Dism;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Planning;

public class PlanContextTests
{
    private const string Password = "NTLIKE_TEST_SECRET_ABSENT";

    private static List<ValidationIssue> SecretIssues(PlanContext context) =>
        context.Issues.Where(i => i.Code == PlanContext.SecretIssueCode).ToList();

    [Fact]
    public void ResolveSecret_ReportsTheSamePathOnceAcrossEditions()
    {
        var context = TestContexts.Create(index: 6);
        var secret = SecretValue.FromEnvironment(Password);

        Assert.Null(context.ResolveSecret(secret, "Mot de passe du compte de jonction (édition 6)", "domain.password"));
        context.EndEdition();
        context.BeginEdition(new ImageTarget { Kind = ImageTargetKind.Install, ImageFile = context.InstallImagePath, Index = 4, MountDirectory = @"C:\NTLike\Mount\Install" });

        // Le libellé (donc le message) peut varier d'une édition à l'autre : seul le chemin du preset compte.
        Assert.Null(context.ResolveSecret(secret, "Mot de passe du compte de jonction (édition 4)", "domain.password"));
        Assert.Null(context.ResolveSecret(secret, "Mot de passe du compte de jonction", "Domain.Password"));

        var issue = Assert.Single(SecretIssues(context));
        Assert.Equal(IssueSeverity.Error, issue.Severity);
        Assert.Equal("domain.password", issue.Path);
        Assert.Equal("NTL-SECRET-001", issue.Code);
    }

    [Fact]
    public void ResolveSecret_ReportsEachPathAndEachMessageWithoutPath()
    {
        var context = TestContexts.Create();
        var secret = SecretValue.FromEnvironment(Password);

        context.ResolveSecret(secret, "Premier", "unattend.localAccounts[0].password");
        context.ResolveSecret(secret, "Second", "unattend.localAccounts[1].password");
        context.ResolveSecret(secret, "Sans chemin");
        context.ResolveSecret(secret, "Sans chemin");
        context.ResolveSecret(secret, "Autre secret sans chemin");

        Assert.Equal(
            ["unattend.localAccounts[0].password", "unattend.localAccounts[1].password", null, null],
            SecretIssues(context).Select(i => i.Path));
    }

    [Fact]
    public void ResolveSecret_DoesNotDuplicateAnIssueAddedByAnotherModule()
    {
        // Le module Domaine consigne lui-même le même code avec le même chemin.
        var context = TestContexts.Create();
        context.AddIssue(IssueSeverity.Error, PlanContext.SecretIssueCode, "Autre message.", "domain.password");

        context.ResolveSecret(SecretValue.FromEnvironment(Password), "Mot de passe", "domain.password");

        Assert.Equal("Autre message.", Assert.Single(SecretIssues(context)).Message);
    }

    [Fact]
    public void ResolveSecret_ReturnsTheValueWithoutIssue()
    {
        var context = TestContexts.Create();

        Assert.Equal("P@ss", context.ResolveSecret(SecretValue.FromPlain("P@ss"), "Mot de passe", "domain.password"));
        Assert.Null(context.ResolveSecret(null, "Mot de passe", "domain.password"));
        Assert.Empty(context.Issues);
    }

    [Fact]
    public void EditionOrdinal_FollowsTheRequestedOrder()
    {
        var context = TestContexts.Create(request: TestContexts.IsoRequest(6, 4, 1), kind: null);
        ImageTarget Install(int index) => new() { Kind = ImageTargetKind.Install, ImageFile = context.InstallImagePath, Index = index, MountDirectory = @"C:\NTLike\Mount\Install" };

        Assert.Equal((0, 3, false, false), (context.EditionOrdinal, context.EditionCount, context.IsFirstEdition, context.IsLastEdition));

        context.BeginEdition(Install(6));
        Assert.Equal((1, true, false), (context.EditionOrdinal, context.IsFirstEdition, context.IsLastEdition));

        // Winre.wim de l'édition : son rang ne change pas.
        context.Target = new ImageTarget { Kind = ImageTargetKind.WinRE, ImageFile = "winre.wim", Index = 1, MountDirectory = @"C:\NTLike\Mount\WinRE" };
        Assert.True(context.IsFirstEdition);
        context.EndEdition();
        Assert.Equal((0, false), (context.EditionOrdinal, context.IsFirstEdition));

        context.BeginEdition(Install(4));
        Assert.Equal((2, false, false), (context.EditionOrdinal, context.IsFirstEdition, context.IsLastEdition));
        context.BeginEdition(Install(1));
        Assert.Equal((3, false, true), (context.EditionOrdinal, context.IsFirstEdition, context.IsLastEdition));

        // boot.wim n'est pas une édition.
        context.BeginEdition(new ImageTarget { Kind = ImageTargetKind.BootWinPE, ImageFile = "boot.wim", Index = 1, MountDirectory = @"C:\NTLike\Mount\Boot" });
        Assert.Equal((0, false, false), (context.EditionOrdinal, context.IsFirstEdition, context.IsLastEdition));
    }

    [Fact]
    public void EditionOrdinal_CountsKnownEditionsAndUnlistedTargets()
    {
        var all = TestContexts.IsoRequest();
        all.KnownImages = [TestContexts.Windows11Pro(1), TestContexts.Windows11Pro(2)];
        Assert.Equal(1, TestContexts.Create(request: all, index: 1).EditionOrdinal);
        Assert.Equal(2, TestContexts.Create(request: all, index: 2).EditionOrdinal);

        // Cible hors de la demande (construite à la main) : à la suite des précédentes.
        var context = TestContexts.Create(request: TestContexts.IsoRequest(1), index: 9);
        Assert.True(context.IsFirstEdition);
    }

    [Fact]
    public void FinalInstallImage_IsKeptByTheFinalization()
    {
        var context = TestContexts.Create(new Preset { Name = "Test" }, kind: null);
        Assert.Null(context.FinalInstallImage);

        ImagePlanner.FinalizeInstallImage(context).ToList();

        Assert.NotNull(context.FinalInstallImage);
        Assert.Same(context.FinalInstallImage, ImagePlanner.DescribeFinalInstallImage(context));
    }

    [Fact]
    public void TestContexts_InfoDescribesTheTarget()
    {
        var info = TestContexts.Windows11Pro(index: 4, build: 26100);
        info.Name = "Windows 11 Professionnel";
        info.Architecture = ImageArchitecture.Arm64;

        var target = TestContexts.Create(index: 4, info: info).RequireTarget();
        var unknown = TestContexts.Create(info: new WimImageInfo { Index = 1 }).RequireTarget();
        var none = TestContexts.Create().RequireTarget();

        Assert.Same(info, target.Info);
        Assert.Equal("Windows 11 Professionnel", target.Name);
        Assert.Equal(ImageArchitecture.Arm64, target.Architecture);
        Assert.Equal(26100, target.Build);

        // Informations partielles : les valeurs par défaut du contexte complètent ce qui est inconnu.
        Assert.Equal("Windows 11 Pro", unknown.Name);
        Assert.Equal(ImageArchitecture.Amd64, unknown.Architecture);
        Assert.Equal(26200, unknown.Build);
        Assert.Null(none.Info);
    }
}
