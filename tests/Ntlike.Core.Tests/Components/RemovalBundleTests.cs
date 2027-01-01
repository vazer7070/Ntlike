using Ntlike.Core.Catalog;
using Ntlike.Core.Components;
using Ntlike.Core.Components.Bundles;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Tests.Presets;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Components;

/// <summary>Ensembles intégrés, ajout de leur contenu au preset et couverture par ses listes.</summary>
public class RemovalBundleTests
{
    public static TheoryData<string> Ids => new(BundleCatalog.Default.Entries.Select(b => b.Id));

    [Theory]
    [MemberData(nameof(Ids))]
    public void Bundle_IsDescribedAndWellFormed(string id)
    {
        var bundle = BundleCatalog.Default.Find(id)!;

        Assert.Matches("^[a-z][a-z0-9-]+$", bundle.Id);
        Assert.False(string.IsNullOrWhiteSpace(bundle.Name) || string.IsNullOrWhiteSpace(bundle.Category));
        Assert.EndsWith(".", bundle.Description, StringComparison.Ordinal);
        Assert.InRange($"{bundle.Name} : {bundle.Description}".Length, 1, 120);
        Assert.True(bundle.MinBuild is null || bundle.MaxBuild is null || bundle.MinBuild <= bundle.MaxBuild);
        Assert.NotEqual(0, bundle.ItemCount);
        Assert.All(bundle.Requires, r => Assert.NotNull(BundleCatalog.Default.Find(r)));

        // Une faute de frappe dans un nom ou un motif trop large toucherait un autre composant.
        foreach (var list in RemovalLists.All)
        {
            var items = RemovalLists.Of(bundle, list);
            Assert.Equal(items.Count, items.Distinct(StringComparer.OrdinalIgnoreCase).Count());
            Assert.All(items, item =>
            {
                Assert.False(RemovalPatterns.IsKeep(item) || item != item.Trim(), item);
                Assert.True(item.Count(char.IsLetterOrDigit) >= 3, item);
                Assert.Null(list is RemovalList.Paths ? ImagePathGuard.Check(item).IsAllowed ? null : item : RemovalLists.NameProblem(list, item));
            });
        }

        Assert.All(bundle.RemoveTasks.Concat(bundle.DisableTasks), t => Assert.StartsWith(@"\", t, StringComparison.Ordinal));
        Assert.All(bundle.RemoveSystemApps, a => Assert.EndsWith("_*", a, StringComparison.Ordinal));
        Assert.All(bundle.RemoveServices.Concat(bundle.DisableServices), s => Assert.Matches("^[A-Za-z0-9]+$", s));
    }

    [Theory]
    [MemberData(nameof(Ids))]
    public void Bundle_IsAcceptedByTheValidatorAndThePlanners(string id)
    {
        var preset = new Preset { Name = "Ensemble" };
        preset.Components.RemoveBundles = [id];

        var plan = new PlanBuilder().Build(preset, TestContexts.IsoRequest(6));

        PlanAssert.WellFormed(plan.Steps, plan.Issues);
        Assert.DoesNotContain(plan.Issues, i => i.Severity == IssueSeverity.Error);
        var bundle = BundleCatalog.Default.Find(id)!;
        Assert.Equal(bundle.Risk >= RiskLevel.Risky, plan.Issues.Any(i => i.Code == "NTL-COMP-117"));
        Assert.All(plan.Issues.Where(i => i.Path?.StartsWith("components", StringComparison.Ordinal) == true), i => Assert.InRange(i.Message.Length, 1, 120));
        Assert.Equal(BundleCoverage.Full, RemovalCoverage.Of(bundle, preset));
    }

    [Theory]
    [InlineData("printing", "printing", false)]
    [InlineData("printing", "scanning", true)]
    [InlineData("windows-update", "windows-update", false)]
    [InlineData("store", "device-management", true)]
    [InlineData("defender", "security", false)]
    public void Consequence_IsNotAnnounced_WhenAProtectionKeepsTheFunction(string bundle, string function, bool announced)
    {
        var preset = new Preset { Name = "Ensemble" };
        preset.Components.RemoveBundles = [bundle];
        preset.Components.Protect = [function];

        var issues = PresetValidator.Validate(preset);

        Assert.Equal(announced, issues.Any(i => i.Code == "NTL-COMP-117"));
        Assert.Contains(issues, i => i.Code == "NTL-COMP-124");
    }

    [Fact]
    public void Documentation_ListsEveryBundle()
    {
        var text = File.ReadAllText(PresetTestFiles.InRepo("docs", "presets.md"));

        Assert.All(BundleCatalog.Default.Entries, b => Assert.Contains($"| `{b.Id}` | {b.Name} | {b.Description} |", text, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("store")]
    [InlineData("windows-update")]
    [InlineData("defender")]
    [InlineData("smartscreen")]
    [InlineData("security-center")]
    [InlineData("windows-re")]
    [InlineData("webview2")]
    public void DangerousBundles_AreReported(string id) => Assert.True(BundleCatalog.Default.Find(id)!.Risk >= RiskLevel.Risky);

    [Fact]
    public void Bundles_DoNotRemoveWhatWindowsNeedsToStart()
    {
        foreach (var bundle in BundleCatalog.Default.Entries)
        {
            foreach (var list in new[] { RemovalList.SystemApps, RemovalList.Services })
            {
                Assert.Empty(Ntlike.Core.Components.System.CriticalContent.RemovedBy(list, RemovalLists.Of(bundle, list)));
            }
        }
    }

    [Fact]
    public void Apply_AddsTheContentWithoutTouchingThePreset()
    {
        var catalog = new BundleCatalog(
        [
            new RemovalBundle
            {
                Id = "a", Name = "A", Requires = ["b"], RemoveAppx = ["Contoso.A*", "Contoso.Commun*"], RemoveServices = ["SvcA"],
                DisableServices = ["SvcA2", "SvcRegle", "SvcGarde"], DisableTasks = [@"\A"],
                Registry = [RegistryOperation.SetDword(@"HKLM\SOFTWARE\A", "V", 1)],
            },
            new RemovalBundle { Id = "b", Name = "B", Requires = ["a"], RemoveAppx = ["contoso.commun*"], RemovePackages = ["B-Package*"], UnhidePackages = true },
        ]);
        var preset = new Preset();
        preset.Components.RemoveBundles = ["a", "inconnu", "A"];
        preset.Components.RemoveAppx = ["Utilisateur*"];
        preset.Services.Changes = [new ServiceChange { Name = "svcregle", StartMode = ServiceStartMode.Manual }];
        preset.Services.Remove = ["!SvcGarde"];
        preset.Registry.Operations = [RegistryOperation.SetDword(@"HKLM\SOFTWARE\A", "V", 0)];

        var result = BundleExpansion.Apply(preset, catalog);

        Assert.Equal(["Utilisateur*", "Contoso.A*", "Contoso.Commun*"], result.Components.RemoveAppx);
        Assert.Equal(["B-Package*"], result.Components.RemovePackages);
        Assert.Equal([@"\A"], result.Components.DisableTasks);
        Assert.True(result.Components.UnhidePackages);
        Assert.Equal(["!SvcGarde", "SvcA"], result.Services.Remove);
        Assert.Equal([("svcregle", ServiceStartMode.Manual), ("SvcA2", ServiceStartMode.Disabled)], result.Services.Changes.Select(c => (c.Name, c.StartMode)));
        Assert.Equal(["0"], result.Registry.Operations.Select(o => o.Data));
        Assert.Equal(["1"], BundleExpansion.RegistryOperations(preset, catalog).Select(o => o.Data));

        Assert.Equal(["Utilisateur*"], preset.Components.RemoveAppx);
        Assert.Single(preset.Services.Changes);
        Assert.Single(preset.Registry.Operations);
        Assert.False(preset.Components.UnhidePackages);
        Assert.Equal(["Contoso.A*", "Contoso.Commun*"], BundleExpansion.Contents(catalog.Find("a")!, catalog).RemoveAppx);
        Assert.Same(preset.Components.RemoveAppx, BundleExpansion.Apply(new Preset { Components = { RemoveAppx = preset.Components.RemoveAppx } }, catalog).Components.RemoveAppx);
    }

    [Fact]
    public void Apply_KeepsTheServicesThatThePresetStarts()
    {
        var catalog = new BundleCatalog([new RemovalBundle { Id = "a", Name = "A", RemoveServices = ["SvcA", "SvcB", "SvcC", "SvcD", "Pilote*"] }]);
        var preset = new Preset();
        preset.Components.RemoveBundles = ["a"];
        preset.Services.Changes =
        [
            new ServiceChange { Name = " svca ", StartMode = ServiceStartMode.Manual },
            new ServiceChange { Name = "SvcB", StartMode = ServiceStartMode.Disabled },
            new ServiceChange { Name = "SvcC", StartMode = ServiceStartMode.Automatic },
            new ServiceChange { Name = "SvcD", StartMode = ServiceStartMode.Manual },
            new ServiceChange { Name = "SvcD", StartMode = ServiceStartMode.Disabled },
            new ServiceChange { Name = "Pilote2", StartMode = ServiceStartMode.Manual },
            new ServiceChange { Name = "Pilote3", StartMode = ServiceStartMode.Manual },
        ];
        preset.Services.Remove = ["SvcC", "*3"];

        // Seul un service listé dans services.remove est supprimé malgré le mode de démarrage choisi.
        Assert.Equal(["SvcC", "*3", "SvcB", "SvcD", "Pilote*", "!Pilote2"], BundleExpansion.Apply(preset, catalog).Services.Remove);
        Assert.Equal(["SvcC", "*3"], preset.Services.Remove);
    }

    [Fact]
    public void Plan_GivesTheLastWordToThePreset()
    {
        const string windowsUpdate = @"HKLM\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU";
        var preset = new Preset { Name = "Priorité" };
        preset.Components.RemoveBundles = ["telemetry", "smartscreen", "windows-update", "remote-desktop"];
        preset.Registry.Tweaks = ["edge.enforce-smartscreen", "remote.enable-rdp"];
        preset.Registry.RegFiles = [@"D:\essai.reg"];
        preset.Registry.Operations = [new RegistryOperation { Kind = RegistryOperationKind.DeleteValue, Key = windowsUpdate, Name = "NoAutoUpdate" }];
        preset.Services.Changes = [new ServiceChange { Name = "DiagTrack", StartMode = ServiceStartMode.Manual }];
        var inputs = new InMemoryPlanInputs().AddText(
            @"D:\essai.reg",
            "Windows Registry Editor Version 5.00\r\n\r\n[HKEY_LOCAL_MACHINE\\SOFTWARE\\Policies\\Microsoft\\Windows\\System]\r\n\"EnableSmartScreen\"=dword:00000001\r\n");

        var plan = new PlanBuilder(inputs: inputs).Build(preset, TestContexts.IsoRequest(6));

        PlanAssert.WellFormed(plan.Steps, plan.Issues);
        var step = plan.Steps.Single(s => s.Id.Contains(":registry:", StringComparison.Ordinal));
        Assert.StartsWith("Registre hors ligne : ensembles, réglages, fichiers .reg", step.Title, StringComparison.Ordinal);
        var operations = step.Actions.OfType<ApplyRegistryAction>().Single().Operations;
        Assert.Equal(["0", "1"], Written("SmartScreenEnabled", @"\Edge"));
        Assert.Equal(["0", "1"], Written("EnableSmartScreen", @"\System"));
        Assert.Equal(["1", null], Written("NoAutoUpdate", @"\AU"));
        Assert.Equal(["1", "0"], Written("fDenyTSConnections", @"\Terminal Server"));

        var services = plan.Steps.Single(s => s.Id.Contains(":services-remove:", StringComparison.Ordinal)).Actions.OfType<PowerShellAction>().Single().Script;
        Assert.DoesNotContain("DiagTrack", services, StringComparison.Ordinal);
        Assert.Contains("wuauserv", services, StringComparison.Ordinal);
        Assert.Equal(["3"], Written("Start", @"\DiagTrack"));

        IEnumerable<string?> Written(string name, string key) =>
            operations.Where(o => o.Name == name && o.Key.EndsWith(key, StringComparison.OrdinalIgnoreCase)).Select(o => o.Data);
    }

    [Theory]
    [MemberData(nameof(Ids))]
    public void TweaksAndTheirUndoWinOverTheBundles(string id)
    {
        foreach (var tweak in TweakCatalog.Default.Entries)
        {
            var bundle = BundleExpansion.Contents(BundleCatalog.Default.Find(id)!);
            var values = tweak.AllOperations().Where(o => bundle.Registry.Any(b => Same(b, o))).ToList();
            if (values.Count == 0)
            {
                continue;
            }

            foreach (var undo in new[] { false, true })
            {
                var preset = new Preset { Components = { RemoveBundles = [id] } };
                preset.Registry.Tweaks = undo ? [] : [tweak.Id];
                preset.Registry.Operations = undo ? [.. tweak.GetRevertOperations()] : [];
                var context = TestContexts.Create(preset);
                var written = RegistryPlanner.ApplyRegistry(context).Single().Actions.OfType<ApplyRegistryAction>().Single().Operations;
                var expected = undo ? tweak.GetRevertOperations() : tweak.Resolve(context.Target!.Build, context.Target.Info).Operations;
                foreach (var operation in expected.Where(o => values.Any(v => Same(v, o))))
                {
                    var last = written.Last(w => string.Equals(w.Name, operation.Name, StringComparison.OrdinalIgnoreCase) && Tail(w.Key) == Tail(operation.Key));
                    Assert.True((last.Kind, last.Data) == (operation.Kind, operation.Data), $"{id} / {tweak.Id} : {operation}");
                }
            }
        }

        static bool Same(RegistryOperation a, RegistryOperation b) =>
            string.Equals(a.Key, b.Key, StringComparison.OrdinalIgnoreCase) && string.Equals(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);

        static string Tail(string key) => string.Join('\\', key.Split('\\').TakeLast(2)).ToUpperInvariant();
    }

    [Fact]
    public void KeptPatterns_ProtectFromTheBundles()
    {
        var preset = new Preset();
        preset.Components.RemoveBundles = ["gaming"];
        preset.Components.RemoveAppx = ["!Microsoft.Xbox*"];

        var step = new PlanBuilder().Build(preset, TestContexts.IsoRequest(6)).Steps.Single(s => s.Actions.OfType<RemoveProvisionedAppxAction>().Any());

        var patterns = step.Actions.OfType<RemoveProvisionedAppxAction>().Single().Patterns;
        var set = RemovalPatterns.Parse(patterns);
        Assert.NotNull(set.Match("Microsoft.GamingApp"));
        Assert.Null(set.Match("Microsoft.XboxIdentityProvider"));
        Assert.Equal(BundleCoverage.Partial, RemovalCoverage.Of(BundleCatalog.Default.Find("gaming")!, preset));
    }

    [Fact]
    public void Coverage_FollowsThePatternsOfTheLists()
    {
        var teams = BundleCatalog.Default.Find("teams")!;
        var preset = new Preset();
        Assert.Equal(BundleCoverage.None, RemovalCoverage.Of(teams, preset));
        Assert.Empty(RemovalCoverage.Bundles(preset));

        preset.Components.RemoveAppx = ["MSTeams*"];
        Assert.Equal(BundleCoverage.Partial, RemovalCoverage.Of(teams, preset));

        preset.Components.RemoveAppx = ["*Teams*"];
        Assert.Equal(BundleCoverage.Full, RemovalCoverage.Of(teams, preset));
        Assert.Contains(RemovalCoverage.Bundles(preset), b => b.Bundle == teams && b.Coverage == BundleCoverage.Full);
        Assert.Contains(RemovalCoverage.CatalogEntries(preset), e => e.Id.Contains("teams", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Coverage_ListsWhatThePatternsRemoveFromAnInventory()
    {
        Ntlike.Core.Inventory.ImageServiceInfo[] services = [new("DiagTrack"), new("Spooler")];
        Assert.Equal(["DiagTrack"], RemovalCoverage.Services(services, ["*", "!spooler"]).Select(s => s.Name));

        Ntlike.Core.Inventory.ImageTaskInfo[] tasks = [new(@"\Microsoft\Windows\Maps\MapsUpdateTask"), new(@"\Contoso")];
        Assert.Equal([@"\Contoso"], RemovalCoverage.Tasks(tasks, ["Contoso"]).Select(t => t.Path));

        Ntlike.Core.Inventory.ImageSystemAppInfo[] apps =
        [
            new("ImmersiveControlPanel") { PackageFullName = "windows.immersivecontrolpanel_10.0.8.1000_neutral_neutral_cw5n1h2txyewy" },
            new("Microsoft.BioEnrollment_cw5n1h2txyewy"),
        ];
        Assert.Equal(["ImmersiveControlPanel"], RemovalCoverage.SystemApps(apps, ["windows.immersivecontrolpanel_cw5n1h2txyewy"]).Select(a => a.FolderName));

        Ntlike.Core.Inventory.ImageCbsPackageInfo[] packages = [new("Microsoft-Copilot-Package~31bf3856ad364e35~amd64~~10.0.26100.1"), new("Autre~~~~1.0")];
        Assert.Single(RemovalCoverage.Packages(packages, ["*Copilot*"]));

        Ntlike.Core.Inventory.ImageDriverInfo[] drivers = [new("prnms009.inf"), new("prnhp.inf") { PublishedName = "oem3.inf" }];
        Assert.Equal(["prnms009.inf"], RemovalCoverage.InboxDrivers(drivers, ["prn*"]).Select(d => d.InfName));
        Assert.Equal(["prnhp.inf"], RemovalCoverage.Drivers(drivers, ["oem*.inf"]).Select(d => d.InfName));
    }
}
