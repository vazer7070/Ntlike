using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Services.Finish;
using Ntlike.App.Services.Linux;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels;
using Ntlike.Core.Linux;
using Ntlike.Core.Validation;

namespace Ntlike.App.Tests.ViewModels.Finish;

public class IssuePagesTests
{
    [Theory]
    [InlineData("components.removeAppx", "ComponentsViewModel")]
    [InlineData("components.removeCapabilities[2]", "ComponentsViewModel")]
    [InlineData("components.removeTasks[0]", "TasksViewModel")]
    [InlineData("components.removePaths[0]", "FilesViewModel")]
    [InlineData("components.disableFeatures", "FeaturesViewModel")]
    [InlineData("features.enableFeatures[1]", "FeaturesViewModel")]
    [InlineData("features.addAppx[0].packagePath", "AdditionsViewModel")]
    [InlineData("updates.packages[3].path", "UpdatesViewModel")]
    [InlineData("drivers.sources[0]", "DriversViewModel")]
    [InlineData("registry.tweaks[4]", "TweaksViewModel")]
    [InlineData("registry.operations[0].key", "RegistryViewModel")]
    [InlineData("services.changes[0].name", "ServicesViewModel")]
    [InlineData("settings.oem.logoPath", "SettingsViewModel")]
    [InlineData("settings.files[0].source", "FilesViewModel")]
    [InlineData("settings.appearance.wallpaper", "DesktopViewModel")]
    [InlineData("additions.shortcuts[0].target", "DesktopViewModel")]
    [InlineData("additions.certificates[0].path", "NetworkViewModel")]
    [InlineData("commands[0].path", "CommandsViewModel")]
    [InlineData("media.files[0].source", "MediaViewModel")]
    [InlineData("deployment.pxe.subnet", "PxeViewModel")]
    [InlineData("unattend.localAccounts[0].password", "UnattendViewModel")]
    [InlineData("Domain.Mode", "DomainViewModel")]
    [InlineData("PostSetup.Software", "SoftwareViewModel")]
    [InlineData("postSetup.scripts[0]", "PostSetupViewModel")]
    [InlineData("Deployment.Fog.ServerUrl", "FogViewModel")]
    [InlineData("deployment.wds.imageGroup", "WdsViewModel")]
    [InlineData("Deployment.Network.ShareUser", "NetworkKitViewModel")]
    [InlineData("bootImage", "BootImageViewModel")]
    [InlineData("output.isoLabel", "OutputViewModel")]
    [InlineData("linux.packages.remove[0]", "LinuxPackagesViewModel")]
    [InlineData("linux.identity.accounts[0].password", "LinuxSystemViewModel")]
    [InlineData("linux.image.variants[0]", "SourceViewModel")]
    [InlineData("outputs.other", null)]
    [InlineData("deployment", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Path_LeadsToItsPage(string? path, string? expected) => Assert.Equal(expected, IssuePages.FromPath(path)?.PageTypeName);

    [Theory]
    [InlineData("NTL-WDS-112", "output.compression", "OutputViewModel")]
    [InlineData("NTL-DISM-001", null, "SourceViewModel")]
    [InlineData("NTL-IMG-101", null, "SourceViewModel")]
    [InlineData("NTL-IMP-001", null, "HomeViewModel")]
    [InlineData("NTL-DISM-007", null, "WorkspaceViewModel")]
    [InlineData("NTL-DISM-031", null, "OutputViewModel")]
    [InlineData("NTL-ISO-003", null, "OutputViewModel")]
    [InlineData("NTL-SECRET-001", "domain.password", "DomainViewModel")]
    [InlineData("NTL-SECRET-001", null, null)]
    [InlineData("NTL-LDOM-001", null, "LinuxDomainViewModel")]
    [InlineData("NTL-LHST-001", null, "WorkspaceViewModel")]
    [InlineData("NTL-LIN-001", null, "SourceViewModel")]
    [InlineData("NTL-PLAN-001", null, null)]
    [InlineData("quelconque", null, null)]
    public void Issue_UsesItsPath_ThenItsCode(string code, string? path, string? expected) =>
        Assert.Equal(expected, IssuePages.Find(new ValidationIssue(IssueSeverity.Warning, code, "message") { Path = path })?.PageTypeName);

    [Fact]
    public void EveryDocumentedCode_HasAPage()
    {
        var text = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "docs", "presets.md"));
        var codes = Regex.Matches(text, @"`(NTL-[A-Z]+-\d+)`").Select(m => m.Groups[1].Value).Distinct().ToList();

        Assert.True(codes.Count > 100);
        Assert.All(codes, code => Assert.True(IssuePages.FromCode(code) is not null, code));
    }

    [Fact]
    public void EveryLinuxModule_HasAPageAndADomain()
    {
        Assert.Equal(LinuxModules.All.Select(m => m.Section), LinuxPages.All.Select(p => p.Section));

        // Imprimantes et partages ont les mêmes codes ; le chemin du problème désigne leur page.
        Assert.Equal(["LDEV"], LinuxPages.All.GroupBy(p => p.Domain).Where(d => d.Count() > 1).Select(d => d.Key));
    }

    /// <summary>Les titres recopiés ici doivent rester ceux des pages (réalisées par d'autres domaines).</summary>
    [Fact]
    public void Titles_MatchTheRealPages()
    {
        using var host = new TestHost();
        var pages = host.Services.GetServices<PageViewModel>().ToDictionary(p => p.GetType().Name, p => p.Title);
        var known = typeof(IssuePages).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Select(f => f.GetValue(null)).OfType<IssuePage>().Concat(LinuxPages.All.Select(p => p.Page)).ToList();

        Assert.True(known.Count >= 24);
        foreach (var page in known)
        {
            if (pages.TryGetValue(page.PageTypeName, out var title))
            {
                Assert.Equal(title, page.Title);
            }
        }
    }
}
