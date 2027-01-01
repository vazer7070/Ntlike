using System.Text.RegularExpressions;
using Ntlike.Core.Catalog;
using Ntlike.Core.Components;
using Ntlike.Core.Components.Bundles;
using Ntlike.Core.Registry;

namespace Ntlike.Core.Tests.Components;

/// <summary>
/// Ensembles comparés au contenu d'une image réelle (<c>TestData/Inventory</c> : « sorte|nom », Windows 11 Entreprise 25H2, 26200.6584).
/// Un inventaire plus récent se met à la place de celui-ci : ce que les ensembles ignorent fait échouer ces tests.
/// </summary>
public class BundleInventoryTests
{
    private const string Intelligence = "AIFabric|Client\\.AIX|-AIX-|CoreAI|AIHub|Recall|Copilot|AugLoop|WindowsAI|ClickToDo|WindowsWorkload";

    private static readonly ILookup<RemovalList, string> Image = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "TestData", "Inventory", "windows-11-25h2.txt"))
        .Select(l => l.Split('|', 2))
        .ToLookup(p => p[0] switch
        {
            "appx" => RemovalList.Appx,
            "feature" => RemovalList.Features,
            "package" => RemovalList.Packages,
            "service" => RemovalList.Services,
            "systemApp" => RemovalList.SystemApps,
            _ => throw new InvalidDataException(p[0]),
        }, p => p[1]);

    [Fact]
    public void Intelligence_IsWholeInTheBundles()
    {
        var bundles = BundleCatalog.Default.Entries.Where(b => b.Category == "Intelligence artificielle").ToList();
        var missing = Image.SelectMany(g => g.Where(n => Regex.IsMatch(n, Intelligence, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            .Where(n => !bundles.Exists(b => Matches(b, g.Key, n)))
            .Select(n => $"{g.Key} : {n}"));

        Assert.Empty(missing);
    }

    /// <summary>Un nom retiré de Windows, ou mal écrit, se voit ici ; les absents de cette image sont dits avec leur origine.</summary>
    [Fact]
    public void SystemAppsOfIntelligence_AreInTheImage()
    {
        var bundle = BundleCatalog.Default.Find("ai")!;
        var unknown = bundle.RemoveSystemApps.Where(p => !Image[RemovalList.SystemApps].Any(n => RemovalPatterns.Parse([p]).Match(n) is not null));

        Assert.Equal(["Microsoft.AIFabric.CBS*_*"], unknown);
        Assert.Contains("NTLite", bundle.Source, StringComparison.Ordinal);
        foreach (var name in new[] { "Microsoft.AIFabric.CBS_8wekyb3d8bbwe", "Microsoft.AIFabric.CBS.1.6_6000.1.2.3_x64__8wekyb3d8bbwe" })
        {
            Assert.True(Matches(bundle, RemovalList.SystemApps, name), name);
        }
    }

    /// <summary>Un antivirus peut s'appuyer sur ce pilote : il est nommé, et aucun ensemble ne le touche.</summary>
    [Fact]
    public void TheSecurityPlatform_IsKnownAndInNoBundle()
    {
        var entry = ServiceCatalog.Default.FindByServiceName("wesp")!;

        Assert.Equal(("Plateforme de sécurité des antivirus", true, RiskLevel.Caution), (entry.Name, entry.IsDriver, entry.Risk));
        Assert.DoesNotContain(BundleCatalog.Default.Entries, b => Matches(b, RemovalList.Services, "wesp") || b.DisableServices.Contains("wesp", StringComparer.OrdinalIgnoreCase));
    }

    private static bool Matches(RemovalBundle bundle, RemovalList list, string name) =>
        RemovalPatterns.Parse(RemovalLists.Of(bundle, list)).Match(list == RemovalList.Packages ? [name, name + "~31bf3856ad364e35~amd64~~10.0.26100.1"] : [name]) is not null;
}
