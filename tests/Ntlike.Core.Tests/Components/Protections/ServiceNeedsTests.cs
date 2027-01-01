using Ntlike.Core.Components;
using Ntlike.Core.Components.Protections;
using Ntlike.Core.Inventory;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Tests.Components.Protections;

/// <summary>Services dont dépendent ceux d'une fonction protégée, et leurs fichiers, lus dans l'image.</summary>
public class ServiceNeedsTests
{
    private static readonly ServiceNeeds Image = new(
    [
        new ImageServiceInfo("Spooler") { ImagePath = @"%SystemRoot%\System32\spoolsv.exe", Dependencies = ["rpcss", "http"] },
        new ImageServiceInfo("RpcSs") { ImagePath = @"%SystemRoot%\system32\svchost.exe -k rpcss -p", ServiceDll = @"%SystemRoot%\system32\rpcss.dll", Dependencies = ["DcomLaunch"] },
        new ImageServiceInfo("DcomLaunch") { ServiceDll = "%SystemRoot%\\system32\\rpcss.dll", Dependencies = ["Spooler", "Absent"] },
        new ImageServiceInfo("HTTP") { IsDriver = true, ImagePath = @"system32\drivers\HTTP.sys" },
        new ImageServiceInfo("Fax") { ImagePath = @"%systemroot%\system32\fxssvc.exe", Dependencies = ["Spooler"] },
    ]);

    [Theory]
    [InlineData(@"system32\drivers\tcpip.sys", null, true, @"Windows\System32\drivers\tcpip.sys")]
    [InlineData(@"\SystemRoot\System32\drivers\tcpip.sys", null, true, @"Windows\System32\drivers\tcpip.sys")]
    [InlineData(@"\??\C:\Windows\System32\drivers\tcpip.sys", null, true, @"Windows\System32\drivers\tcpip.sys")]
    [InlineData(null, null, true, @"Windows\System32\drivers\Nom.sys")]
    [InlineData("\"C:\\Program Files\\Contoso\\agent.exe\" /service", null, false, @"Program Files\Contoso\agent.exe")]
    [InlineData(@"%SystemRoot%\system32\svchost.exe -k netsvcs -p", @"%SystemRoot%\system32\dhcpcore.dll", false, @"Windows\System32\dhcpcore.dll|Windows\System32\svchost.exe")]
    [InlineData(null, null, false, "")]
    public void Files_OfAService(string? imagePath, string? serviceDll, bool isDriver, string expected) =>
        Assert.Equal(expected, string.Join('|', ServiceNeeds.FilesOf(new ImageServiceInfo("Nom") { ImagePath = imagePath, ServiceDll = serviceDll, IsDriver = isDriver })));

    [Fact]
    public void WithTheImage_TheChainAndTheFilesAreKept()
    {
        var preset = new Preset { Components = { Protect = ["printing"], RemovePaths = [@"Windows\System32\rpcss.dll", @"Windows\System32\fxssvc.exe"] }, Services = { Remove = ["RpcSs", "HTTP", "DcomLaunch", "Fax"] } };

        var blind = EffectiveRemovals.Of(preset);
        var known = EffectiveRemovals.Of(preset, services: Image);

        Assert.Contains("DcomLaunch", blind.Preset.Services.Remove);
        Assert.Equal(["Fax"], RemovalPatterns.Parse(known.Preset.Services.Remove).Remove);
        Assert.Equal([@"Windows\System32\fxssvc.exe"], RemovalPatterns.Parse(known.Preset.Components.RemovePaths).Remove);
        Assert.All(new[] { "RpcSs", "HTTP", "DcomLaunch", @"Windows\System32\rpcss.dll" }, n => Assert.Contains(known.Kept, k => k.Name == n && k.Function.Id == "printing"));
        Assert.DoesNotContain(known.Kept, k => k.Name.Contains("Fax", StringComparison.Ordinal));
        Assert.Equal(["RpcSs", "HTTP", "DcomLaunch", "Fax"], preset.Services.Remove);
    }

    /// <summary>Une dépendance retirée n'est plus gardée pour la fonction protégée.</summary>
    [Fact]
    public void ARemovedDependency_IsNoLongerKept()
    {
        var preset = new Preset
        {
            Components = { Protect = ["printing"] },
            Services = { Remove = ["Contoso"] },
        };
        var image = new ServiceNeeds([new ImageServiceInfo("Spooler") { Dependencies = ["Contoso"] }, new ImageServiceInfo("Contoso")]);
        Assert.Empty(RemovalPatterns.Parse(EffectiveRemovals.Of(preset, services: image).Preset.Services.Remove).Remove);

        preset.Services.RemoveDependencies = [new ServiceDependencyRemoval { Name = "spooler", Dependencies = ["contoso"] }];

        Assert.Equal(["Contoso"], RemovalPatterns.Parse(EffectiveRemovals.Of(preset, services: image).Preset.Services.Remove).Remove);
    }

    /// <summary>Le niveau garde la chaîne des services de Windows Update ; ce n'est pas une fonction protégée.</summary>
    [Fact]
    public void KeepUpdates_KeepsTheChain()
    {
        var image = new ServiceNeeds([new ImageServiceInfo("wuauserv") { Dependencies = ["Contoso"] }, new ImageServiceInfo("Contoso") { ServiceDll = @"%SystemRoot%\system32\contoso.dll" }]);
        var preset = new Preset { Components = { Level = RemovalLevel.KeepUpdates, RemovePaths = [@"Windows\System32\contoso.dll"] }, Services = { Remove = ["Contoso"] } };

        var result = EffectiveRemovals.Of(preset, services: image);

        Assert.Equal(["Contoso", @"Windows\System32\contoso.dll"], result.Excluded.Select(e => e.Name).Order(StringComparer.Ordinal));
        Assert.Empty(result.Kept);
        Assert.Empty(EffectiveRemovals.Of(preset).Excluded);
    }
}
