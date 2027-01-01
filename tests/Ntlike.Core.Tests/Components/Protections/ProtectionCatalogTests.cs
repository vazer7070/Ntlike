using Ntlike.Core.Catalog;
using Ntlike.Core.Components;
using Ntlike.Core.Components.Bundles;
using Ntlike.Core.Components.Protections;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.Presets;

namespace Ntlike.Core.Tests.Components.Protections;

/// <summary>Fonctions protégeables : contenu bien formé, connaissances sourcées, réunion des fonctions requises.</summary>
public class ProtectionCatalogTests
{
    private const string NetworkDrivers = "b57nd60a c_net dc21x4vm e2xw10x64 ipoib6x kdnic kdnic_legacy msdri msux64w10 ndisimplatformmp net1ic64 net1yx64 net2ic68 net44amd net7400-x64-n650"
        + " net7500-x64-n650f net7800-x64-n650f net9500-x64-n650f netax88179_178a netax88772 netbc63a netbc64 netbxnd0a netbxnda nete1e3e nete1g3e netefe3e netelx"
        + " netg664 netimm netjme netk57a netloop netl160a netl1c63x64 netl1e64 netl260a netmlx4eth63 netmlx5 netmyk64 netnvm64 netnvma netrndis netrtl64 nett4x64"
        + " netv1x64 netvchannel netvf63a netvg63a netxex64 rndiscmp rt640x64 rtcx21x64 rtucx21x64 rtux64w10 usb4p2pnetadapter usbncm usbncmum usbnet vmxnet3"
        + " wceisvista wnetvsc ykinx64";

    private const string WifiDrivers = "athw8x bcmdhd64 bcmwdidhdpcie mrvlpcie8897 net8187bv64 net8192se64 netathr10x netathrx netr28ux netr28x netr7364 netrtwlane netrtwlane01 netrtwlane_13"
        + " netrtwlans netrtwlanu netvwifimp netwbw02 netwew00 netwew01 netwlv64 netwns64 netwsw00 netwtw02 netwtw04 netwtw06 netwtw08 netwtw10 qcwlan64"
        + " rtwlanu_oldic";

    [Fact]
    public void Documentation_ListsEveryFunction()
    {
        var text = File.ReadAllText(PresetTestFiles.InRepo("docs", "presets.md"));

        Assert.All(ProtectionCatalog.Default.Entries, f => Assert.Contains($"| `{f.Id}` | {f.Name} | {f.Description} |", text, StringComparison.Ordinal));
    }

    public static TheoryData<string> Ids => new(ProtectionCatalog.Default.Entries.Select(f => f.Id));

    [Theory]
    [MemberData(nameof(Ids))]
    public void Function_IsDescribedWellFormedAndSourced(string id)
    {
        var function = ProtectionCatalog.Default.Find(id)!;

        Assert.Matches("^[a-z][a-z0-9-]+$", function.Id);
        Assert.False(string.IsNullOrWhiteSpace(function.Name) || string.IsNullOrWhiteSpace(function.Category));
        Assert.Matches("^(l'|le |la |les |[A-Zw])", function.Purpose);
        Assert.InRange($"Conservé pour {function.Purpose} : ".Length, 1, 80);
        Assert.EndsWith(".", function.Description, StringComparison.Ordinal);
        Assert.InRange($"{function.Name} : {function.Description}".Length, 1, 120);
        Assert.NotEqual(0, function.ItemCount);
        Assert.All(function.Requires, r => Assert.NotNull(ProtectionCatalog.Default.Find(r)));

        foreach (var list in RemovalLists.All)
        {
            var items = function.Of(list);
            Assert.Equal(items.Count, items.Distinct(StringComparer.OrdinalIgnoreCase).Count());
            Assert.All(items, item =>
            {
                Assert.False(RemovalPatterns.IsKeep(item) || item != item.Trim(), item);
                Assert.True(item.Count(char.IsLetterOrDigit) >= 2, item);
            });
        }

        Assert.All(function.Tasks, t => Assert.StartsWith(@"\", t, StringComparison.Ordinal));
        Assert.All(function.SystemApps, a => Assert.EndsWith("_*", a, StringComparison.Ordinal));
        Assert.All(function.Registry, k => Assert.StartsWith("HK", k, StringComparison.Ordinal));
        Assert.All(function.Paths.Concat(function.Folders), p => Assert.False(p.StartsWith('\\') || p.Contains(':') || p.Contains('/'), p));

        // Chaque liste dit d'où elle vient, et rien d'autre n'est annoncé.
        var lists = new Dictionary<string, int>
        {
            ["appx"] = function.Appx.Count, ["systemApps"] = function.SystemApps.Count, ["capabilities"] = function.Capabilities.Count,
            ["features"] = function.Features.Count, ["packages"] = function.Packages.Count, ["paths"] = function.Paths.Count,
            ["folders"] = function.Folders.Count, ["tasks"] = function.Tasks.Count, ["services"] = function.Services.Count,
            ["inboxDrivers"] = function.InboxDrivers.Count, ["registry"] = function.Registry.Count, ["componentStore"] = function.ComponentStore ? 1 : 0,
        };
        Assert.Equal(lists.Where(l => l.Value > 0).Select(l => l.Key).Order(StringComparer.Ordinal), function.Sources.Keys.Order(StringComparer.Ordinal));
        Assert.All(function.Sources.Values, s => Assert.False(string.IsNullOrWhiteSpace(s)));
    }

    /// <summary>Paquet qui porte chaque capacité dans Windows 11 25H2 (26200.6584) ; celui de la télécopie vient de la documentation.</summary>
    [Theory]
    [InlineData("Hello.Face.20134~~~~0.0.1.0", "Microsoft-Windows-Hello-Face-Package")]
    [InlineData("Language.Handwriting~~~fr-FR~0.0.1.0", "Microsoft-Windows-LanguageFeatures-Handwriting-fr-fr-Package")]
    [InlineData("MathRecognizer~~~~0.0.1.0", "Microsoft-Windows-TabletPCMath-Package")]
    [InlineData("OneCoreUAP.OneSync~~~~0.0.1.0", "Microsoft-OneCore-ApplicationModel-Sync-Desktop-FOD-Package")]
    [InlineData("Microsoft.Windows.Ethernet.Client.Intel.E1i68x64~~~~0.0.1.0", "Microsoft-Windows-Ethernet-Client-Intel-E1i68x64-FOD-Package")]
    [InlineData("Microsoft.Windows.Ethernet.Client.Vmware.Vmxnet3~~~~0.0.1.0", "Microsoft-Windows-Ethernet-Client-Vmware-Vmxnet3-FOD-Package")]
    [InlineData("Microsoft.Windows.Wifi.Client.Intel.Netwtw10~~~~0.0.1.0", "Microsoft-Windows-Wifi-Client-Intel-Netwtw10-FOD-Package")]
    [InlineData("Microsoft.Windows.Wifi.Client.Realtek.Rtwlane13~~~~0.0.1.0", "Microsoft-Windows-Wifi-Client-Realtek-Rtwlane13-FOD-Package")]
    [InlineData("Microsoft.Windows.Sense.Client~~~~", "Microsoft-Windows-SenseClient-FoD-Package")]
    [InlineData("VBSCRIPT~~~~", "Microsoft-Windows-VBSCRIPT-FoD-Package")]
    [InlineData("WMIC~~~~", "Microsoft-Windows-WMIC-FoD-Package")]
    [InlineData("Edge.Webview2.Platform~~~~", "Microsoft-Edge-WebView-FOD-Package")]
    [InlineData("Print.Fax.Scan~~~~0.0.1.0", "Microsoft-Windows-Printing-WFS-FoD-Package")]
    public void ProtectedCapability_KeepsItsPackage(string capability, string package)
    {
        var functions = ProtectionCatalog.Default.Needing(RemovalList.Capabilities, capability).ToList();

        Assert.NotEmpty(functions);
        Assert.All(functions, f => Assert.True(f.Needs(RemovalList.Packages, package + "~31bf3856ad364e35~amd64~~10.0.26100.1"), f.Id));
    }

    /// <summary>
    /// Paquet qui porte une capacité ou une fonctionnalité dans Windows 11 25H2 (26200.6584). Protégé sans elle, il manquerait à l'image dès
    /// que le preset la retire.
    /// </summary>
    [Theory]
    [InlineData(RemovalList.Capabilities, "Print.Management.Console~~~~0.0.1.0", "Microsoft-Windows-Printing-PMCPPC-FoD-Package")]
    [InlineData(RemovalList.Capabilities, "Print.Management.Console~~~~0.0.1.0", "Microsoft-Windows-Printing-PMCPPC-FoD-Package-Wrapper")]
    [InlineData(RemovalList.Capabilities, "Print.Fax.Scan~~~~0.0.1.0", "Microsoft-Windows-Printing-WFS-FoD-Package")]
    [InlineData(RemovalList.Features, "Printing-Foundation-LPDPrintService", "Microsoft-Windows-Printing-LPDPrintService-Opt-Package")]
    [InlineData(RemovalList.Features, "Printing-Foundation-LPRPortMonitor", "Microsoft-Windows-Printing-LPRPortMonitor-Opt-Package")]
    [InlineData(RemovalList.Features, "Printing-XPSServices-Features", "Microsoft-Windows-Printing-XpsDocumentWriter-Opt-Package")]
    [InlineData(RemovalList.Features, "Printing-Foundation-InternetPrinting-Client", "Microsoft-Windows-Printing-InternetPrinting-Client-Opt-Package")]
    [InlineData(RemovalList.Features, "Printing-PrintToPDFServices-Features", "Microsoft-Windows-Printing-PrintToPDF-Opt-Package")]
    [InlineData(RemovalList.Features, "Printing-Foundation-Features", "Microsoft-Windows-Printing-Foundation-Package")]
    public void ProtectedPackage_IsThatOfAProtectedElement(RemovalList list, string element, string package) =>
        Assert.Equal(
            ProtectionCatalog.Default.Needing(list, element).Select(f => f.Id),
            ProtectionCatalog.Default.Needing(RemovalList.Packages, package + "~31bf3856ad364e35~amd64~~10.0.26100.1").Select(f => f.Id));

    /// <summary>Les deux environnements d'exécution de l'interface de Windows 11 25H2 (26200.6584) sont gardés et leur retrait est signalé.</summary>
    [Theory]
    [InlineData("Microsoft.WindowsAppRuntime.CBS_8wekyb3d8bbwe")]
    [InlineData("Microsoft.WindowsAppRuntime.vNext.CBS_8wekyb3d8bbwe")]
    public void WindowsAppRuntimes_OfTheInterfaceAreKept(string folder)
    {
        Assert.Equal(["app-install", "search"], ProtectionCatalog.Default.Needing(RemovalList.SystemApps, folder).Select(f => f.Id).Order(StringComparer.Ordinal));
        Assert.True(Ntlike.Core.Components.System.CriticalContent.For(RemovalList.SystemApps).ContainsKey(folder));
    }

    /// <summary>Le clavier tactile tient à l'interface de Windows et au service de saisie, dont le nom a changé avec Windows 11.</summary>
    [Fact]
    public void TouchKeyboard_KeepsItsServicesAndItsPrograms()
    {
        var function = ProtectionCatalog.Default.Find("touch-keyboard")!;

        Assert.True(function.Needs(RemovalList.Services, "TabletInputService") && function.Needs(RemovalList.Services, "TextInputManagementService"));
        Assert.True(function.Needs(RemovalList.SystemApps, "MicrosoftWindows.Client.CBS_cw5n1h2txyewy"));
        var preset = new Preset
        {
            Components = { Protect = ["touch-keyboard"], RemovePaths = [@"Program Files\Common Files\microsoft shared\ink\TabTip.exe", @"Windows\InputMethod\CHS"], RemoveBundles = ["input-asia", "handwriting-ocr"] },
            Services = { Remove = ["TextInputManagementService", "TabletInputService", "Fax"] },
        };
        var removals = EffectiveRemovals.Of(preset);
        Assert.Equal(["Fax"], RemovalPatterns.Parse(removals.Preset.Services.Remove).Remove);
        Assert.DoesNotContain(RemovalPatterns.Parse(removals.Preset.Components.RemovePaths).Remove, p => p.Contains("TabTip", StringComparison.Ordinal) || p.Contains(@"\InputMethod", StringComparison.Ordinal));
    }

    /// <summary>Tous les pilotes de classe Net livrés avec Windows 11 25H2 (26200.6584) : chaque carte réseau a sa fonction.</summary>
    [Theory]
    [InlineData("network", NetworkDrivers)]
    [InlineData("wifi", WifiDrivers)]
    [InlineData("vpn", "netavpna netrasa netsstpa")]
    [InlineData("mobile-broadband", "netvwwanmp netwmbclass")]
    [InlineData("bluetooth", "bthpan mbtr8897w81x64")]
    [InlineData("network", "mlx4_bus netbvbda netevbda netevbd0a")]
    [InlineData("scanning", "wsdscdrv")]
    [InlineData("camera-audio", "acxhdaudiop sdcaaggregator sdcaclass wave wdmaudio")]
    public void InboxDrivers_CoverTheirFunction(string id, string drivers)
    {
        var function = ProtectionCatalog.Default.Find(id)!;

        Assert.All(drivers.Split(' '), d => Assert.True(function.Needs(RemovalList.InboxDrivers, d + ".inf"), d));
    }

    [Fact]
    public void Entries_HaveDistinctIdsNamesAndPurposes()
    {
        var entries = ProtectionCatalog.Default.Entries;

        Assert.True(entries.Count >= 30, $"{entries.Count}");
        Assert.Equal(entries.Count, entries.Select(e => e.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(entries.Count, entries.Select(e => e.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(entries.Count, entries.Select(e => e.Purpose).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void Contents_IncludesWhatTheRequiredFunctionsNeed()
    {
        var catalog = new ProtectionCatalog(
        [
            new ProtectedFunction { Id = "a", Requires = ["b"], Services = ["A"] },
            new ProtectedFunction { Id = "b", Requires = ["c", "a"], Services = ["B", "a"] },
            new ProtectedFunction { Id = "c", Services = ["C"], ComponentStore = true },
        ]);

        var function = Assert.Single(catalog.Resolve(["a", "A ", "inconnue", null]));

        Assert.Equal("a", function.Id);
        Assert.Equal(["A", "B", "C"], function.Services);
        Assert.True(function.ComponentStore);
        Assert.Equal(["b", "c"], catalog.RequiredBy(catalog.Find("a")!).Select(f => f.Id));
        Assert.Equal(["A"], catalog.Find("a")!.Services);
    }

    [Theory]
    [InlineData(@"Windows\System32\spool\drivers\x64", @"Windows\System32\spool", true)]
    [InlineData(@"windows/system32/SPOOL", @"Windows\System32\spool", true)]
    [InlineData(@"Windows\System32", @"Windows\System32\spool", false)]
    [InlineData(@"Windows\System32\spoolsv.exe", @"Windows\System32\spool", false)]
    [InlineData(@"Windows\SystemApps\Microsoft.Windows.Search_cw5n1h2txyewy", @"Windows\SystemApps\Microsoft.Windows.Search_*", true)]
    public void Needs_ComparesPathsSegmentBySegment(string path, string needed, bool expected) =>
        Assert.Equal(expected, new ProtectedFunction { Paths = [needed] }.Needs(RemovalList.Paths, path));

    [Theory]
    [InlineData(@"Windows\SysWOW64", true)]
    [InlineData(@"Windows\SysWOW64\*", true)]
    [InlineData(@"Windows\*", false)]
    [InlineData(@"Windows", true)]
    [InlineData(@"Windows\Sys*64", true)]
    [InlineData(@"Windows\SysWOW64\OneDriveSetup.exe", false)]
    [InlineData(@"Windows\System32", false)]
    public void TakesFolder_SeesTheFolderItsParentsAndItsWholeContent(string removed, bool expected) =>
        Assert.Equal(expected || removed == @"Windows\*", ProtectedPaths.TakesFolder(removed, @"Windows\SysWOW64"));

    /// <summary>Un même contenu ne peut pas être décrit de deux façons : un ensemble sans risque ne touche aucune fonction par surprise.</summary>
    [Fact]
    public void Bundles_AndFunctionsUseTheSameNames()
    {
        var printing = ProtectionCatalog.Default.Find("printing")!;

        Assert.Contains("printing", ProtectionCatalog.Default.Needing(RemovalList.Services, "Spooler").Select(f => f.Id));
        Assert.True(printing.Needs(RemovalList.Services, "spooler"));
        Assert.False(printing.Needs(RemovalList.Drivers, "spooler"));
        Assert.True(BundleCatalog.Default.Entries.Count(b => ProtectionCatalog.Default.Entries.Any(f => RemovalLists.All.Any(l => RemovalLists.Of(b, l).Any(i => f.Needs(l, i))))) >= 10);
    }
}
