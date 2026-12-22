using Ntlike.Core.Dism;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.Dism;

public class DismCommandTests
{
    [Fact]
    public void SetSysUILang_TargetsOfflineImages() =>
        Assert.Equal(@"/Image:""C:\Mount"" /Set-SysUILang:fr-FR", DismArgs.SetSysUILang(DismImageRef.Offline(@"C:\Mount"), "fr-FR"));

    [Fact]
    public void Create_AcceptsRebootInitiatedForOnlineCommandsOnly()
    {
        var context = TestContexts.Create();

        var offline = DismCommand.Create(context, DismArgs.GetPackages(DismImageRef.Offline(@"C:\Mount")), "Paquets", servicing: true);
        var online = DismCommand.Create(context, DismArgs.GetPackages(DismImageRef.Online), "Paquets", servicing: true);

        Assert.Equal([0, 3010], offline.SuccessExitCodes);
        Assert.Equal([0, 3010, 1641], online.SuccessExitCodes);
    }

    /// <summary>Options écartées par la relecture de la recherche : jamais dans un plan complet.</summary>
    [Fact]
    public void Plans_NeverUseRejectedOptions()
    {
        var preset = new Preset { Name = "Complet" };
        preset.Output.RebuildImage = true;
        preset.Output.SplitImage = true;
        preset.BootImage.Enabled = true;
        preset.BootImage.ServiceWinRE = true;
        preset.Updates.Packages = [new UpdatePackage { Path = @"D:\Updates\windows11.0-kb5048667-x64.msu", Targets = ImageTargets.All }];
        preset.Updates.StartComponentCleanup = true;
        var request = TestContexts.IsoRequest(6, 4);
        request.KnownImages = [TestContexts.Windows11Pro(6, 26100), TestContexts.Windows11Pro(4, 26100)];

        var plan = new PlanBuilder().Build(preset, request);

        PlanAssert.WellFormed(plan.Steps, plan.Issues);
        var commands = plan.Steps
            .SelectMany(s => s.Actions.Concat(s.Finally).Concat(s.OpensScope?.Rollback ?? []))
            .Select(a => a switch
            {
                RunProcessAction process => process.Arguments,
                PowerShellAction script => script.Script,
                _ => string.Empty,
            })
            .ToList();
        Assert.Contains(commands, c => c.Contains("/Export-Image", StringComparison.Ordinal));
        Assert.All(commands, c =>
        {
            Assert.DoesNotContain("/Get-PackageInfo", c, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotMatch(@"/Export-Image[^\r\n]*/All\b", c);
            Assert.DoesNotMatch(@"/EA\b", c);
        });
    }
}
