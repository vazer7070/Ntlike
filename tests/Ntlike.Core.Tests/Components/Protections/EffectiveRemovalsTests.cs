using Ntlike.Core.Catalog;
using Ntlike.Core.Components;
using Ntlike.Core.Components.Bundles;
using Ntlike.Core.Components.Protections;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Components.Protections;

/// <summary>Ce que les fonctions protégées et le niveau laissent en place, dit de la même façon par le plan et la validation.</summary>
public class EffectiveRemovalsTests
{
    private static readonly ProtectionCatalog Catalog = new(
    [
        new ProtectedFunction
        {
            Id = "print",
            Name = "Impression",
            Purpose = "l'impression",
            Services = ["Spooler", "Print*"],
            Paths = [@"Windows\System32\spool"],
            Folders = [@"Windows\SysWOW64"],
            Tasks = [@"\Microsoft\Windows\Printing\*"],
            Appx = ["Contoso.Print_*"],
            SystemApps = ["Contoso.PrintDialog_*"],
        },
        new ProtectedFunction { Id = "servicing", Name = "Maintenance", Purpose = "l'ajout de composants", ComponentStore = true, Services = ["TrustedInstaller"], Paths = [@"Windows\WinSxS"] },
    ]);

    [Fact]
    public void NothingAsked_LeavesThePresetAlone()
    {
        var preset = new Preset { Components = { TrimComponentStore = true }, Services = { Remove = ["Spooler"] } };

        Assert.Same(preset, EffectiveRemovals.Of(preset, null, Catalog).Preset);
    }

    [Fact]
    public void ProtectedRemoval_IsBlankedInPlaceAndTheRestIsDone()
    {
        var preset = new Preset { Components = { Protect = ["print"] }, Services = { Remove = ["Fax", "Spooler", "DiagTrack"] } };

        var result = EffectiveRemovals.Of(preset, null, Catalog);

        Assert.Equal(["Fax", "", "DiagTrack"], result.Preset.Services.Remove);
        Assert.Equal(["Fax", "Spooler", "DiagTrack"], preset.Services.Remove);
        var kept = Assert.Single(result.Kept);
        Assert.Equal(("print", RemovalList.Services, "Spooler"), (kept.Function.Id, kept.List, kept.Name));
    }

    [Theory]
    [InlineData(RemovalList.Services, "Sp*", "Sp*|!Spooler", "Spooler")]
    [InlineData(RemovalList.Services, "PrintWorkflowUserSvc", "", "PrintWorkflowUserSvc")]
    [InlineData(RemovalList.Services, "W*", "W*", null)]
    [InlineData(RemovalList.Paths, @"Windows\System32\spool\drivers", "", @"Windows\System32\spool\drivers")]
    [InlineData(RemovalList.Paths, @"Windows\System32\sp*", @"Windows\System32\sp*|!Windows\System32\spool", @"Windows\System32\spool")]
    [InlineData(RemovalList.Paths, @"Windows\SysWOW64", "", @"Windows\SysWOW64")]
    [InlineData(RemovalList.Paths, @"Windows\SysWOW64\fr-FR", @"Windows\SysWOW64\fr-FR", null)]
    [InlineData(RemovalList.Tasks, @"Microsoft\Windows\Printing\EduPrintProv", "", @"\Microsoft\Windows\Printing\EduPrintProv")]
    [InlineData(RemovalList.DisabledTasks, @"\Microsoft\Windows\Printing\EduPrintProv", "", @"\Microsoft\Windows\Printing\EduPrintProv")]
    [InlineData(RemovalList.SystemApps, "Contoso.PrintDialog", "", "Contoso.PrintDialog")]
    [InlineData(RemovalList.Appx, "Contoso.*", "Contoso.*|!Contoso.Print_*", "Contoso.Print")]
    [InlineData(RemovalList.Appx, "Contoso.Paint_*", "Contoso.Paint_*", null)]
    public void Protection_KeepsWhatIsNeeded(RemovalList list, string removal, string expected, string? kept)
    {
        var preset = new Preset { Components = { Protect = ["print"] } };
        RemovalLists.Of(preset, list).Add(removal);

        var result = EffectiveRemovals.Of(preset, null, Catalog);

        Assert.Equal(expected.Split('|'), RemovalLists.Of(result.Preset, list));
        Assert.Equal(kept is null ? [] : [kept], result.Kept.Select(k => k.Name).Distinct());

        // Une seconde application ne change rien.
        Assert.Equal(RemovalLists.Of(result.Preset, list), RemovalLists.Of(EffectiveRemovals.Of(result.Preset, null, Catalog).Preset, list));
    }

    [Fact]
    public void AlreadyKeptByTheUser_IsNotReported()
    {
        var preset = new Preset { Components = { Protect = ["print"] }, Services = { Remove = ["Sp*", "!Spooler"] } };

        Assert.Empty(EffectiveRemovals.Of(preset, null, Catalog).Kept);
    }

    [Fact]
    public void ComponentStore_StaysWhole()
    {
        var preset = new Preset { Components = { Protect = ["servicing"], TrimComponentStore = true } };

        var result = EffectiveRemovals.Of(preset, null, Catalog);

        Assert.False(result.Preset.Components.TrimComponentStore);
        Assert.True(preset.Components.TrimComponentStore);
        Assert.Equal("magasin de composants", Assert.Single(result.Kept).Name);
    }

    [Theory]
    [InlineData(RemovalLevel.Native, "appx capabilities features drivers disabled-tasks", 7)]
    [InlineData(RemovalLevel.KeepUpdates, "appx capabilities features drivers disabled-tasks paths system-apps tasks services", 3)]
    [InlineData(RemovalLevel.Unlimited, "appx capabilities features drivers disabled-tasks paths system-apps tasks services packages inbox-drivers", 0)]
    public void Level_LeavesOutTheListsBeyondIt(RemovalLevel level, string allowed, int excluded)
    {
        var preset = new Preset { Components = { Level = level, TrimComponentStore = true } };
        foreach (var list in RemovalLists.All)
        {
            RemovalLists.Of(preset, list).Add(list == RemovalList.Paths ? @"Windows\Help" : list is RemovalList.Tasks or RemovalList.DisabledTasks ? @"\Contoso" : "Contoso");
        }

        var result = EffectiveRemovals.Of(preset, null, Catalog);

        Assert.Equal(allowed.Split(' ').Length, RemovalLists.All.Count(l => RemovalPatterns.Normalize(RemovalLists.Of(result.Preset, l)).Count > 0));
        Assert.Equal(excluded, result.Excluded.Count);
        Assert.Equal(level == RemovalLevel.Unlimited, result.Preset.Components.TrimComponentStore);
    }

    [Fact]
    public void KeepUpdates_KeepsWhatServicingNeeds()
    {
        var preset = new Preset { Components = { Level = RemovalLevel.KeepUpdates, RemovePaths = [@"Windows\WinSxS\Backup"] }, Services = { Remove = ["TrustedInstaller", "Fax"] } };

        var result = EffectiveRemovals.Of(preset, null, Catalog);

        Assert.Equal(["", "Fax"], result.Preset.Services.Remove);
        Assert.Equal([""], result.Preset.Components.RemovePaths);
        Assert.Equal(2, result.Excluded.Count);
        Assert.Empty(result.Kept);
    }

    /// <summary>« Mises à jour conservées » garde aussi Windows Update, sans protéger les partages dont il se sert.</summary>
    [Fact]
    public void KeepUpdates_KeepsWindowsUpdate()
    {
        var preset = new Preset
        {
            Components = { Level = RemovalLevel.KeepUpdates, RemoveBundles = ["windows-update"], RemovePaths = [@"Windows\System32\wuaueng.dll"], RemoveTasks = [@"\Microsoft\Windows\UpdateOrchestrator\Schedule Scan"] },
            Services = { Remove = ["BITS", "LanmanWorkstation", "WSearch"] },
        };

        var result = EffectiveRemovals.Of(preset);

        Assert.Equal(["LanmanWorkstation", "WSearch"], RemovalPatterns.Parse(result.Preset.Services.Remove).Remove);
        Assert.Empty(RemovalPatterns.Parse(result.Preset.Components.RemovePaths).Remove);
        Assert.Empty(RemovalPatterns.Parse(result.Preset.Components.RemoveTasks).Remove);
        Assert.Empty(BundleExpansion.RegistryOperations(result.Preset));
        Assert.Empty(result.Kept);
        Assert.Superset(
            new HashSet<string> { "BITS", "wuauserv", @"Windows\System32\wuaueng.dll", @"\Microsoft\Windows\UpdateOrchestrator\Schedule Scan", @"HKLM\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU : NoAutoUpdate" },
            result.Excluded.Select(e => e.Name).ToHashSet());
        Assert.Contains(new ProtectedPattern("Windows Update", "wuauserv"), EffectiveRemovals.PatternsOf(preset, RemovalList.Services));
    }

    /// <summary>Un ensemble que « Natif » ampute ne laisse ni valeur de registre ni service désactivé derrière lui ; un ensemble d'applications reste entier.</summary>
    [Fact]
    public void Native_LeavesOutTheRegistryAndTheDisabledServicesOfACutBundle()
    {
        var bundles = new BundleCatalog(
        [
            new RemovalBundle
            {
                Id = "cut", RemoveAppx = ["Contoso"], RemovePaths = [@"Windows\Contoso"], DisableServices = ["Alone", "Shared", "Chosen"],
                Registry = [Value(@"HKLM\SOFTWARE\Cut", "Blocked"), Value(@"HKLM\SOFTWARE\Both", "Mode")],
            },
            new RemovalBundle { Id = "whole", RemoveAppx = ["Fabrikam"], DisableServices = ["Shared"], Registry = [Value(@"HKLM\SOFTWARE\Both", "Mode")] },
        ]);
        var preset = new Preset
        {
            Components = { Level = RemovalLevel.Native, RemoveBundles = ["cut", "whole"] },
            Services = { Changes = [new ServiceChange { Name = "chosen", StartMode = ServiceStartMode.Disabled }] },
        };

        var result = EffectiveRemovals.Of(preset, bundles, Catalog);

        Assert.Equal(["Contoso", "Fabrikam"], result.Preset.Components.RemoveAppx);
        Assert.Equal(["chosen", "Shared"], result.Preset.Services.Changes.Select(c => c.Name));
        Assert.Equal([@"HKLM\SOFTWARE\Both"], BundleExpansion.RegistryOperations(result.Preset, bundles).Select(o => o.Key));
        Assert.Equal([@"Windows\Contoso", @"HKLM\SOFTWARE\Cut : Blocked", "Alone"], result.Excluded.Select(e => e.Name));

        preset.Components.Level = RemovalLevel.KeepUpdates;
        Assert.Equal(2, BundleExpansion.RegistryOperations(preset, bundles).Count);
        Assert.Empty(EffectiveRemovals.Of(preset, bundles, Catalog).Excluded);

        static RegistryOperation Value(string key, string name) => new() { Kind = RegistryOperationKind.SetValue, Key = key, Name = name, Data = "1" };
    }

    [Theory]
    [InlineData("windows-update")]
    [InlineData("edge")]
    [InlineData("edge-update")]
    [InlineData("defender")]
    [InlineData("telemetry")]
    public void Native_WritesNothingOfABundleItLeavesInPlace(string id)
    {
        var plan = new PlanBuilder().Build(new Preset { Name = "Natif", Components = { Level = RemovalLevel.Native, RemoveBundles = [id] } }, TestContexts.IsoRequest(6));

        Assert.DoesNotContain(plan.Steps, s => s.Phase == PlanPhase.Registry && !s.Id.Contains(":identity:", StringComparison.Ordinal));
        var bundle = BundleCatalog.Default.Find(id)!;
        var issue = Assert.Single(plan.Issues, i => i.Code == "NTL-COMP-125");
        Assert.All(bundle.Registry, o => Assert.Contains(o.Key, issue.Detail, StringComparison.Ordinal));
    }

    [Fact]
    public void ServiceDisabledByABundle_IsKept_ByTheUser_IsReported()
    {
        var bundles = new BundleCatalog([new RemovalBundle { Id = "b", Name = "B", DisableServices = ["Spooler", "Fax"] }]);
        var preset = new Preset { Components = { Protect = ["print"], RemoveBundles = ["b"] } };

        var bundle = EffectiveRemovals.Of(preset, bundles, Catalog);
        Assert.Equal(["Fax"], bundle.Preset.Services.Changes.Select(c => c.Name));
        Assert.Equal("Spooler", Assert.Single(bundle.Kept).Name);
        Assert.Empty(bundle.Disabled);

        preset.Services.Changes = [new ServiceChange { Name = "spooler", StartMode = ServiceStartMode.Disabled }];
        var user = EffectiveRemovals.Of(preset, bundles, Catalog);
        Assert.Equal(["spooler", "Fax"], user.Preset.Services.Changes.Select(c => c.Name));
        Assert.Equal(0, Assert.Single(user.Disabled).Index);
    }

    [Fact]
    public void RegistryOfABundle_SkipsTheProtectedKeys()
    {
        var function = new ProtectedFunction { Registry = [@"HKLM\SOFTWARE\A\B", @"HKLM\SOFTWARE\C|Mode"] };

        Assert.True(function.Needs(Operation(@"HKLM\SOFTWARE\A\B\D", "x")));
        Assert.True(function.Needs(Operation(@"HKLM\software\c", "mode")));
        Assert.False(function.Needs(Operation(@"HKLM\SOFTWARE\C", "Other")));
        Assert.False(function.Needs(Operation(@"HKLM\SOFTWARE\A", "x")));
        Assert.True(function.Needs(Operation(@"HKLM\SOFTWARE\A", null, RegistryOperationKind.DeleteKey)));
        Assert.False(function.Needs(Operation(@"HKLM\SOFTWARE\AB", null, RegistryOperationKind.DeleteKey)));

        static RegistryOperation Operation(string key, string? name, RegistryOperationKind kind = RegistryOperationKind.SetValue) => new() { Kind = kind, Key = key, Name = name };
    }

    /// <summary>La page, la validation et le plan disent la même chose : aucun élément protégé dans aucune action, quel que soit l'ensemble.</summary>
    [Theory]
    [MemberData(nameof(ProtectionCatalogTests.Ids), MemberType = typeof(ProtectionCatalogTests))]
    public void Plan_NeverRemovesAnythingAProtectedFunctionNeeds(string id)
    {
        var function = ProtectionCatalog.Default.Contents(ProtectionCatalog.Default.Find(id)!);
        var preset = new Preset { Name = "Protégé", Components = { Protect = [id], RemoveBundles = [.. BundleCatalog.Default.Entries.Select(b => b.Id)] } };

        var result = EffectiveRemovals.Of(preset);

        foreach (var list in RemovalLists.All.Where(l => l != RemovalList.Paths))
        {
            var patterns = RemovalPatterns.Parse(RemovalLists.Of(result.Preset, list));
            Assert.All(function.Of(list).Where(p => !p.Contains('*')), name => Assert.Null(patterns.Match(name)));
        }

        Assert.All(BundleExpansion.RegistryOperations(result.Preset), o => Assert.False(function.Needs(o)));
        var plan = new PlanBuilder().Build(preset, TestContexts.IsoRequest(6));
        PlanAssert.WellFormed(plan.Steps, plan.Issues);
        Assert.Equal(result.Kept.Count > 0, plan.Issues.Any(i => i.Code == "NTL-COMP-124"));
        Assert.All(plan.Issues.Where(i => i.Code is "NTL-COMP-124" or "NTL-COMP-125"), i => Assert.InRange(i.Message.Length, 1, 120));
    }

    [Fact]
    public void Validator_SaysWhatIsKept()
    {
        var preset = new Preset
        {
            Name = "Essai",
            Components = { Protect = ["printing", "inconnue"], Level = RemovalLevel.KeepUpdates, RemovePackages = ["Microsoft-Windows-Foo*"] },
            Services = { Remove = ["Spooler"], Changes = [new ServiceChange { Name = "Spooler", StartMode = ServiceStartMode.Disabled }] },
        };

        var issues = PresetValidator.Validate(preset);

        Assert.Equal("Conservé pour l'impression : Spooler.", Single("NTL-COMP-124", IssueSeverity.Info).Message);
        Assert.Equal("1 retrait dépasse le niveau « Mises à jour conservées » : il n'est pas fait.", Single("NTL-COMP-125", IssueSeverity.Warning).Message);
        Assert.Equal("components.protect[1]", Single("NTL-COMP-126", IssueSeverity.Warning).Path);
        Assert.Equal("services.changes[0]", Single("NTL-COMP-127", IssueSeverity.Warning).Path);

        ValidationIssue Single(string code, IssueSeverity severity)
        {
            var issue = Assert.Single(issues, i => i.Code == code);
            Assert.Equal(severity, issue.Severity);
            return issue;
        }
    }
}
