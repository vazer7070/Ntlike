using Ntlike.Core.Components.Bundles;
using Ntlike.Core.Installed;
using Ntlike.Core.Registry;
using Ntlike.Core.Tests.Platform;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.Registry;

/// <summary>Les valeurs que NTLike écrit, comparées aux stratégies que Windows décrit lui-même.</summary>
public class PolicyDefinitionsTests
{
    private const string Sample = """
        <policyDefinitions xmlns="http://schemas.microsoft.com/GroupPolicy/2006/07/PolicyDefinitions" revision="1.0" schemaVersion="1.0">
          <policies>
            <policy name="Switch" class="Machine" key="Software\Policies\Essai" valueName="Enabled">
              <enabledValue><decimal value="2" /></enabledValue>
              <disabledValue><decimal value="0" /></disabledValue>
              <elements>
                <enum id="Mode" valueName="Mode">
                  <item displayName="a"><value><string>StoreOnly</string></value></item>
                  <item displayName="b"><value><string>Anywhere</string></value><valueList><item key="Software\Policies\Essai\Autre" valueName="Linked"><value><decimal value="7" /></value></item></valueList></item>
                </enum>
                <decimal id="Days" valueName="Days" minValue="1" maxValue="365" />
                <decimal id="Text" valueName="AsText" storeAsText="true" />
                <text id="Folder" valueName="Folder" expandable="true" />
                <multiText id="Names" valueName="Names" />
                <boolean id="Extra" valueName="Extra"><trueValue><decimal value="4" /></trueValue><falseValue><decimal value="3" /></falseValue></boolean>
                <list id="Rules" key="Software\Policies\Essai\Rules" />
              </elements>
            </policy>
            <policy name="Default" class="Both" key="Software\Policies\Essai" valueName="Simple" />
            <policy name="Several" class="User" key="Software\Policies\Essai">
              <enabledList defaultKey="Software\Policies\Essai\Liste"><item valueName="One"><value><decimal value="1" /></value></item></enabledList>
              <disabledList><item valueName="Two"><value><delete /></value></item></disabledList>
            </policy>
          </policies>
        </policyDefinitions>
        """;

    [Theory]
    [InlineData(@"HKLM\SOFTWARE\Policies\Essai", "Enabled", RegistryValueType.DWord, "0x2", nameof(PolicyVerdict.Known))]
    [InlineData(@"HKLM\SOFTWARE\Policies\Essai", "Enabled", RegistryValueType.DWord, "0", nameof(PolicyVerdict.Known))]
    [InlineData(@"HKLM\SOFTWARE\Policies\Essai", "Enabled", RegistryValueType.DWord, "1", nameof(PolicyVerdict.Wrong))]
    [InlineData(@"HKLM\SOFTWARE\Policies\Essai", "Enabled", RegistryValueType.String, "2", nameof(PolicyVerdict.Wrong))]
    [InlineData(@"HKCU\SOFTWARE\Policies\Essai", "Enabled", RegistryValueType.DWord, "2", nameof(PolicyVerdict.Doubtful))]
    [InlineData(@"HKLM\SOFTWARE\Policies\Essai", "Mode", RegistryValueType.String, "Anywhere", nameof(PolicyVerdict.Known))]
    [InlineData(@"HKLM\SOFTWARE\Policies\Essai", "Mode", RegistryValueType.String, "anywhere", nameof(PolicyVerdict.Wrong))]
    [InlineData(@"HKLM\SOFTWARE\Policies\Essai\Autre", "Linked", RegistryValueType.DWord, "7", nameof(PolicyVerdict.Known))]
    [InlineData(@"HKLM\SOFTWARE\Policies\Essai", "Days", RegistryValueType.DWord, "365", nameof(PolicyVerdict.Known))]
    [InlineData(@"HKLM\SOFTWARE\Policies\Essai", "Days", RegistryValueType.DWord, "366", nameof(PolicyVerdict.Wrong))]
    [InlineData(@"HKLM\SOFTWARE\Policies\Essai", "Days", RegistryValueType.DWord, "0", nameof(PolicyVerdict.Doubtful))]
    [InlineData(@"HKLM\SOFTWARE\Policies\Essai", "AsText", RegistryValueType.String, "12", nameof(PolicyVerdict.Known))]
    [InlineData(@"HKLM\SOFTWARE\Policies\Essai", "Folder", RegistryValueType.ExpandString, "%TEMP%", nameof(PolicyVerdict.Known))]
    [InlineData(@"HKLM\SOFTWARE\Policies\Essai", "Folder", RegistryValueType.String, "C:\\", nameof(PolicyVerdict.Wrong))]
    [InlineData(@"HKLM\SOFTWARE\Policies\Essai", "Names", RegistryValueType.MultiString, "a\nb", nameof(PolicyVerdict.Known))]
    [InlineData(@"HKLM\SOFTWARE\Policies\Essai", "Extra", RegistryValueType.DWord, "3", nameof(PolicyVerdict.Known))]
    [InlineData(@"HKLM\SOFTWARE\Policies\Essai\Rules", "nom libre", RegistryValueType.String, "1", nameof(PolicyVerdict.Known))]
    [InlineData(@"HKCU\Software\Policies\Essai", "Simple", RegistryValueType.DWord, "1", nameof(PolicyVerdict.Known))]
    [InlineData(@"HKLM\Software\Policies\Essai", "Simple", RegistryValueType.DWord, "0", nameof(PolicyVerdict.Doubtful))]
    [InlineData(@"HKCU\Software\Policies\Essai\Liste", "One", RegistryValueType.DWord, "1", nameof(PolicyVerdict.Known))]
    [InlineData(@"HKCU\Software\Policies\Essai", "Two", RegistryValueType.DWord, "1", nameof(PolicyVerdict.Unknown))]
    [InlineData(@"HKU\.DEFAULT\Software\Policies\Essai", "Simple", RegistryValueType.DWord, "1", nameof(PolicyVerdict.Unknown))]
    public void A_value_is_judged_by_the_policy_that_writes_it(string key, string name, RegistryValueType type, string data, string expected)
    {
        var (verdict, detail) = PolicyDefinitions.Of("Essai.admx", Sample).Compare(new RegistryOperation { Key = key, Name = name, Type = type, Data = data });
        Assert.Equal(expected, verdict.ToString());
        Assert.Equal(verdict == PolicyVerdict.Unknown, detail.Length == 0);
    }

    /// <summary>
    /// Chaque stratégie du catalogue que ce Windows connaît y est écrite avec son type et une donnée qu'il accepte. Les autres
    /// (Edge, OneDrive, versions plus récentes) sont listées dans le fichier <c>NTLIKE_POLICY_REPORT</c>.
    /// </summary>
    [WindowsFact]
    public void The_policies_of_the_catalogue_are_those_of_windows()
    {
        var windows = PolicyDefinitions.Read(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "PolicyDefinitions"));
        Assert.True(windows.Count > 1000, $"{windows.Count} valeurs lues");

        var written = TweakCatalog.Default.Entries.SelectMany(e => e.AllOperations().Concat(e.Revert).Select(o => (e.Id, Operation: o)))
            .Concat(BundleCatalog.Default.Entries.SelectMany(b => b.Registry.Select(o => (b.Id, Operation: o))))
            .Concat(InstalledLanguages.KeepUnused.Select(o => (Id: "langues", Operation: o)))
            .Where(w => w.Operation.Kind == RegistryOperationKind.SetValue && !string.IsNullOrEmpty(w.Operation.Name))
            .Select(w => (w.Id, w.Operation, Answer: windows.Compare(w.Operation)))
            .Where(w => w.Answer.Verdict != PolicyVerdict.Unknown || w.Operation.Key.Contains(@"\Policies\", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var lines = written.GroupBy(w => w.Answer.Verdict).OrderBy(g => g.Key).SelectMany(g => new[] { $"== {g.Key} : {g.Count()}" }
            .Concat(g.Key == PolicyVerdict.Known ? [] : g.Select(w => $"{w.Id} : {w.Operation} — {w.Answer.Detail}"))).ToList();
        if (Environment.GetEnvironmentVariable("NTLIKE_POLICY_REPORT") is { Length: > 0 } report)
        {
            File.WriteAllLines(report, lines);
        }

        Assert.True(written.Count(w => w.Answer.Verdict == PolicyVerdict.Known) > 50, string.Join(Environment.NewLine, lines));
        Assert.True(written.TrueForAll(w => w.Answer.Verdict != PolicyVerdict.Wrong), string.Join(Environment.NewLine, lines));
    }
}
