using System.Runtime.Versioning;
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
    /// Chaque stratégie du catalogue existe, sous cette clé et ce nom, dans Windows 11 25H2, ou figure dans <see cref="Elsewhere"/> : ailleurs, elle resterait
    /// sans effet, et rien ne le dirait.
    /// </summary>
    [Fact]
    public void Every_policy_of_the_catalogue_is_where_windows_11_reads_it()
    {
        var known = new HashSet<string>(Elsewhere, StringComparer.OrdinalIgnoreCase);
        foreach (var line in File.ReadLines(Path.Combine(AppContext.BaseDirectory, "TestData", "Policies", "windows11-25h2.txt")))
        {
            var parts = line.Split('|');
            foreach (var hive in parts[0] switch { "Machine" => new[] { "HKLM" }, "User" => ["HKCU"], _ => ["HKLM", "HKCU"] })
            {
                known.UnionWith(parts[2].Split(',').Select(name => $@"{hive}\{parts[1]}\{name}"));
            }
        }

        var written = Written().Where(w => w.Operation.Key.Contains(@"\Policies\", StringComparison.OrdinalIgnoreCase)).ToList();
        var unknown = written.Where(w => !known.Contains($@"{w.Operation.Key}\{w.Operation.Name}") && !known.Contains($@"{w.Operation.Key}\*"))
            .Select(w => $@"{w.Id} : {w.Operation.Key}\{w.Operation.Name}").ToList();

        Assert.True(written.Count > 250, $"{written.Count} stratégies");
        Assert.True(unknown.Count == 0, string.Join(Environment.NewLine, unknown));
    }

    /// <summary>Stratégies que les fichiers ADMX de Windows 11 25H2 (26200.6584) ne décrivent pas.</summary>
    private static readonly string[] Elsewhere =
    [
        // Décrites par Edge et OneDrive.
        @"HKLM\SOFTWARE\Policies\Microsoft\Edge\*",
        @"HKLM\SOFTWARE\Policies\Microsoft\EdgeUpdate\*",
        @"HKLM\SOFTWARE\Policies\Microsoft\OneDrive\KFMBlockOptIn",

        // Options de sécurité et valeurs décrites par la documentation de Microsoft.
        @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System\EnableLUA",
        @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System\ConsentPromptBehaviorAdmin",
        @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System\ConsentPromptBehaviorUser",
        @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System\PromptOnSecureDesktop",
        @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System\FilterAdministratorToken",
        @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System\TypeOfAdminApprovalMode",
        @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System\DontDisplayLastUserName",
        @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System\DisableCAD",
        @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System\InactivityTimeoutSecs",
        @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System\NoConnectedUser",
        @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System\ShutdownWithoutLogon",
        @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System\LocalAccountTokenFilterPolicy",
        @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System\EnableLinkedConnections",
        @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System\Kerberos\Parameters\SupportedEncryptionTypes",
        @"HKLM\SOFTWARE\Policies\Microsoft\MRT\DontOfferThroughWUAU",
        @"HKLM\SOFTWARE\Policies\Microsoft\Windows\WorkplaceJoin\BlockAADWorkplaceJoin",

        // Retirées de Windows 11.
        @"HKLM\SOFTWARE\Policies\Microsoft\Windows\Windows Feeds\EnableFeeds",
        @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Servicing\RepairContentServerSource",

        // Plus récentes.
        @"HKLM\SOFTWARE\Policies\Microsoft\Windows\CloudContent\DisableGetStarted",
        @"HKLM\SOFTWARE\Policies\Microsoft\Windows\Explorer\DisableFileExplorerPrelaunch",
        @"HKLM\SOFTWARE\Policies\Microsoft\Windows NT\Terminal Services\Client\RedirectionWarningDialogVersion",

        // Connues d'autres outils seulement.
        @"HKLM\SOFTWARE\Policies\Microsoft\Windows\WindowsCopilot\TurnOffWindowsCopilot",
        @"HKLM\SOFTWARE\Policies\Microsoft\Windows\AppPrivacy\LetAppsAccessGenerativeAI",
        @"HKLM\SOFTWARE\Policies\WindowsNotepad\DisableAIFeatures",
        @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Paint\DisableGenerativeErase",
        @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Paint\DisableRemoveBackground",
    ];

    /// <summary>
    /// Valeurs que les catalogues écrivent. Une valeur de retour est celle de Windows : hors des stratégies, elle n'a pas à en être une (LegacyDefaultPrinterMode
    /// vaut 0xffffffff à l'origine).
    /// </summary>
    private static IEnumerable<(string Id, RegistryOperation Operation)> Written() => TweakCatalog.Default.Entries
        .SelectMany(e => e.AllOperations().Concat(e.Revert.Where(o => o.Key.Contains(@"\Policies\", StringComparison.OrdinalIgnoreCase))).Select(o => (e.Id, Operation: o)))
        .Concat(BundleCatalog.Default.Entries.SelectMany(b => b.Registry.Select(o => (b.Id, Operation: o))))
        .Concat(InstalledLanguages.KeepUnused.Select(o => (Id: "langues", Operation: o)))
        .Where(w => w.Operation.Kind == RegistryOperationKind.SetValue && !string.IsNullOrEmpty(w.Operation.Name));

    /// <summary>
    /// Chaque stratégie du catalogue que ce Windows connaît y est écrite avec son type et une donnée qu'il accepte. Les autres
    /// (Edge, OneDrive, versions plus récentes) sont listées dans le fichier <c>NTLIKE_POLICY_REPORT</c>.
    /// </summary>
    [WindowsFact]
    public void The_policies_of_the_catalogue_are_those_of_windows()
    {
        var windows = PolicyDefinitions.Read(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "PolicyDefinitions"));
        Assert.True(windows.Count > 1000, $"{windows.Count} valeurs lues");

        var written = Written()
            .Select(w => (w.Id, w.Operation, Answer: windows.Compare(w.Operation)))
            .Where(w => w.Answer.Verdict != PolicyVerdict.Unknown || w.Operation.Key.Contains(@"\Policies\", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var lines = written.GroupBy(w => w.Answer.Verdict).OrderBy(g => g.Key).SelectMany(g => new[] { $"== {g.Key} : {g.Count()}" }
            .Concat(g.Key == PolicyVerdict.Known ? [] : g.Select(w => $"{w.Id} : {w.Operation} — {w.Answer.Detail}"))).ToList();
        if (Environment.GetEnvironmentVariable("NTLIKE_POLICY_WORDS") is { Length: > 0 } words)
        {
            lines.AddRange([$"== {words}", .. windows.Search(words)]);
        }

        Report(lines);

        Assert.True(written.Count(w => w.Answer.Verdict == PolicyVerdict.Known) > 50, string.Join(Environment.NewLine, lines));
        Assert.True(written.TrueForAll(w => w.Answer.Verdict != PolicyVerdict.Wrong), string.Join(Environment.NewLine, lines));
    }

    /// <summary>Chaque icône du Bureau du catalogue est un dossier que ce Windows connaît ; Windows à la une n'existe pas sur un serveur.</summary>
    [WindowsFact]
    [SupportedOSPlatform("windows")]
    public void The_desktop_icons_of_the_catalogue_exist()
    {
        const string Desktop = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\Desktop\NameSpace\";
        var icons = TweakCatalog.Default.Entries
            .SelectMany(e => e.Operations.Where(o => o.Key.EndsWith(@"\HideDesktopIcons\NewStartPanel", StringComparison.OrdinalIgnoreCase)).Select(o => (e.Id, Folder: o.Name!)))
            .Select(i => (i.Id, i.Folder, Known: Exists(@"SOFTWARE\Classes\CLSID\" + i.Folder), OnDesktop: Exists(Desktop + i.Folder)))
            .ToList();
        var lines = icons.Select(i => $"{i.Id} {i.Folder} : dossier {(i.Known ? "connu" : "inconnu")}, {(i.OnDesktop ? "inscrit" : "non inscrit")} sur le Bureau").ToList();
        Report(["== Icônes du Bureau", .. lines]);

        Assert.True(icons.Count > 10);
        var isServer = Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "InstallationType", null) is "Server" or "Server Core";
        Assert.True(icons.TrueForAll(i => i.Known || (isServer && i.Id == "shell.hide-spotlight-icon")), string.Join(Environment.NewLine, lines));

        static bool Exists(string key)
        {
            using var found = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(key);
            return found is not null;
        }
    }

    /// <summary>
    /// Les options des dossiers et les effets visuels du catalogue, comparés à ceux que l'Explorateur de ce Windows propose lui-même : chacun y est
    /// déclaré avec sa valeur et les données qu'il accepte. Les valeurs qu'aucune option ne déclare sont listées.
    /// </summary>
    [WindowsFact]
    [SupportedOSPlatform("windows")]
    public void The_folder_options_of_the_catalogue_are_those_of_windows()
    {
        const string Explorer = @"Software\Microsoft\Windows\CurrentVersion\Explorer";
        var options = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        Read(Explorer + @"\Advanced\Folder");
        Read(Explorer + @"\VisualEffects");

        var written = TweakCatalog.Default.Entries.SelectMany(e => e.AllOperations().Select(o => (e.Id, Operation: o)))
            .Where(w => w.Operation.Kind == RegistryOperationKind.SetValue && w.Operation.Key.StartsWith(@"HKCU\" + Explorer, StringComparison.OrdinalIgnoreCase)
                && !w.Operation.Key.Contains("HideDesktopIcons", StringComparison.OrdinalIgnoreCase))
            .Select(w => (w.Id, Value: $@"{w.Operation.Key}\{w.Operation.Name}", w.Operation.Data, Accepted: options.GetValueOrDefault($@"{w.Operation.Key}\{w.Operation.Name}")))
            .ToList();
        var known = written.Where(w => w.Accepted is not null).ToList();

        // « Afficher les lettres de lecteur » ne choisit qu'entre 0 (après le nom) et 2 (masquées) ; 4 les place avant le nom (Winhance, Win11Debloat).
        var wrong = known.Where(w => !w.Accepted!.Contains(w.Data ?? "") && (w.Id, w.Data) != ("shell.explorer-drive-letters-first", "4")).Select(w => $"{w.Id} : {w.Value} = {w.Data}, Windows accepte {string.Join(", ", w.Accepted!)}").ToList();
        Report([$"== Options de l'Explorateur : {options.Count} déclarées, {known.Count} du catalogue connues, {wrong.Count} contredites", .. wrong, "== Sans déclaration",
            .. written.Where(w => w.Accepted is null).Select(w => $"{w.Id} : {w.Value} = {w.Data}")]);

        Assert.True(known.Count >= 10, $"{known.Count} sur {options.Count}");
        Assert.True(wrong.Count == 0, string.Join(Environment.NewLine, wrong));

        void Read(string path)
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(path);
            if (key is null)
            {
                return;
            }

            // Une option de ce PC (HKeyRoot 0x80000002) n'est pas une préférence de l'utilisateur.
            if (key.GetValue("RegPath") is string place && key.GetValue("ValueName") is string name && key.GetValue("HKeyRoot") is null or unchecked((int)0x80000001))
            {
                var value = $@"HKCU\{place}\{name}";
                var accepted = options.TryGetValue(value, out var found) ? found : options[value] = [];
                accepted.UnionWith(new[] { "CheckedValue", "UncheckedValue" }.Select(v => Convert.ToString(key.GetValue(v), System.Globalization.CultureInfo.InvariantCulture)).OfType<string>().Where(v => v.Length > 0));
            }

            foreach (var child in key.GetSubKeyNames())
            {
                Read($@"{path}\{child}");
            }
        }
    }

    /// <summary>Lignes imprimées à la fin des essais par <c>ci.yml</c>.</summary>
    private static void Report(IEnumerable<string> lines)
    {
        if (Environment.GetEnvironmentVariable("NTLIKE_POLICY_REPORT") is { Length: > 0 } report)
        {
            File.AppendAllLines(report, lines);
        }
    }
}
