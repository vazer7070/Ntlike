using System.Globalization;
using Ntlike.Core.Execution;
using Ntlike.Core.Import;
using Ntlike.Core.Inventory;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Import;

public sealed class ComputerReaderTests
{
    private const string Uninstall = @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    /// <summary>Registre de poche : « clé » ou « clé!valeur = donnée ».</summary>
    private sealed class FakeRegistry
    {
        private readonly Dictionary<string, List<OfflineRegistryValue>> _keys = new(StringComparer.OrdinalIgnoreCase);

        public FakeRegistry Set(string key, string? name, object data)
        {
            if (!_keys.TryGetValue(key, out var values))
            {
                _keys[key] = values = [];
            }

            values.RemoveAll(v => v.Name == name);
            values.Add(data is string text ? new OfflineRegistryValue(name, RegistryValueType.String, text) : new OfflineRegistryValue(name, RegistryValueType.DWord, Convert.ToString(data, CultureInfo.InvariantCulture)!));
            return this;
        }

        public Task<OfflineRegistryKey?> Read(string key, CancellationToken cancellationToken)
        {
            var children = _keys.Keys.Where(k => k.StartsWith(key + "\\", StringComparison.OrdinalIgnoreCase)).Select(k => k[(key.Length + 1)..].Split('\\')[0]).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            return Task.FromResult(_keys.TryGetValue(key, out var values) || children.Count > 0 ? new OfflineRegistryKey(key, children, values ?? []) : null);
        }
    }

    private static FakeRegistry Computer() => new FakeRegistry()
        .Set(@"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "RegisteredOwner", "Utilisateur Windows")
        .Set(@"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "RegisteredOrganization", "Woodgrove Bank")
        .Set(@"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "EditionID", "Professional")
        .Set(@"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "InstallationType", "Client")
        .Set(@"HKLM\SYSTEM\CurrentControlSet\Control\TimeZoneInformation", "TimeZoneKeyName", "Romance Standard Time")
        .Set(@"HKLM\SYSTEM\CurrentControlSet\Control\Nls\Locale", null, "0000040c")
        .Set(@"HKLM\SYSTEM\CurrentControlSet\Control\Nls\Language", "InstallLanguage", "040c")
        .Set(@"HKCU\Control Panel\International", "LocaleName", "fr-BE")
        .Set(@"HKCU\Keyboard Layout\Preload", "2", "00000409")
        .Set(@"HKCU\Keyboard Layout\Preload", "1", "0000080c")
        .Set(@"HKCU\Keyboard Layout\Preload", "3", "d0010409")
        .Set(@"HKCU\Keyboard Layout\Substitutes", "0000080c", "00000813")
        .Set(@"HKCU\Keyboard Layout\Substitutes", "d0010409", "00020409")
        .Set(@"HKLM\SYSTEM\CurrentControlSet\Control\Print\Printers\Accueil", "Port", "IP_10.0.0.9")
        .Set(@"HKLM\SYSTEM\CurrentControlSet\Control\Print\Printers\Accueil", "Printer Driver", "Pilote universel")
        .Set(@"HKLM\SYSTEM\CurrentControlSet\Control\Print\Monitors\Standard TCP/IP Port\Ports\IP_10.0.0.9", "HostName", "10.0.0.9")
        .Set(@"HKLM\SYSTEM\CurrentControlSet\Control\Print\Printers\Microsoft Print to PDF", "Port", "PORTPROMPT:")
        .Set(@"HKLM\SYSTEM\CurrentControlSet\Control\Print\Printers\Bureau", "Port", "USB001")
        .Set(@"HKCU\Printers\Connections\,,srv-imp,Compta", "Provider", "win32spl.dll")
        .Set(@"HKCU\Network\S", "RemotePath", @"\\srv\commun")
        .Set(@"HKCU\Network\S", "UserName", 0)
        .Set(Uninstall + @"\7-Zip", "DisplayName", "7-Zip 24.08 (x64)")
        .Set(Uninstall + @"\{1}", "DisplayName", "Logiciel maison")
        .Set(Uninstall + @"\{1}", "DisplayVersion", "3.1")
        .Set(Uninstall + @"\{2}", "DisplayName", "Composant caché")
        .Set(Uninstall + @"\{2}", "SystemComponent", 1);

    [Fact]
    public async Task Computer_IsReadWithoutWriting()
    {
        var import = await ComputerReader.ReadAsync(Computer().Read, PresetImportKind.ThisComputer, "PC-1", [new WifiProfileAddition { Ssid = "Atelier", Security = WifiSecurity.Open }]);
        var preset = import.Preset;
        Assert.Null(preset.Unattend.RegisteredOwner);
        Assert.Equal(("Woodgrove Bank", "Romance Standard Time", "fr-BE", "fr-FR", "fr-FR"), (preset.Unattend.RegisteredOrganization, preset.Unattend.TimeZone, preset.Unattend.UserLocale, preset.Unattend.SystemLocale, preset.Unattend.UILanguage));
        Assert.Equal("080c:00000813;0409:00000409;0409:00020409", preset.Unattend.InputLocale);
        Assert.Equal("Professional", preset.Media.EditionConfig!.EditionId);
        Assert.Equal([("Accueil", "10.0.0.9", "Pilote universel"), (@"\\srv-imp\Compta", null, null)], preset.Additions.Printers.Select(p => (p.Name, p.Host, p.DriverName)));
        var drive = Assert.Single(preset.Additions.NetworkDrives);
        Assert.Equal(("S", @"\\srv\commun", null), (drive.Letter, drive.Path, drive.Account));
        Assert.Equal("7-zip", Assert.Single(preset.PostSetup.Software).CatalogId);
        Assert.Equal("Atelier", Assert.Single(preset.Additions.WifiProfiles).Ssid);
        Assert.Equal(["Imprimante Bureau", "Logiciel Logiciel maison"], import.NotImported.Select(i => i.Path));
        Assert.Contains(import.Parts, p => p.Id == "unattend");
        Assert.True(preset.Unattend.Enabled);
        Assert.DoesNotContain(PresetValidator.Validate(preset), i => i.Severity == IssueSeverity.Error);
    }

    /// <summary>Un ordinateur français, comme un preset neuf : ses langues et son fuseau se proposent quand même.</summary>
    [Fact]
    public async Task FrenchComputer_OffersItsLanguageAndTimeZone()
    {
        var registry = Computer().Set(@"HKCU\Control Panel\International", "LocaleName", "fr-FR");
        var import = await ComputerReader.ReadAsync(registry.Read, PresetImportKind.ThisComputer, "PC-1");
        Assert.Equal(["unattend.inputLocale", "unattend.systemLocale", "unattend.timeZone", "unattend.uiLanguage", "unattend.userLocale"], import.Given.Order(StringComparer.Ordinal));
        var current = new Preset { Unattend = { TimeZone = "UTC", UserLocale = "en-US", UILanguage = "en-US", SystemLocale = "en-US" } };
        Assert.Equal(
            ["unattend.systemLocale", "unattend.timeZone", "unattend.uiLanguage", "unattend.userLocale"],
            PresetMergeSelection.Items(current, import.Preset, "unattend", PresetMergeMode.Complete, import.Given).Where(i => i.IsConflict).Select(i => i.Path).Order(StringComparer.Ordinal));
        var empty = await ComputerReader.ReadAsync((_, _) => Task.FromResult<OfflineRegistryKey?>(null), PresetImportKind.MountedImage, "image");
        Assert.Empty(empty.Given);
        Assert.Empty(empty.Parts);
    }

    /// <summary>Windows écrit parfois <c>TimeZoneKeyName</c> sur 128 caractères : le nom, puis des caractères nuls.</summary>
    [Fact]
    public async Task TimeZone_EndsAtItsFirstNullCharacter()
    {
        var registry = Computer().Set(@"HKLM\SYSTEM\CurrentControlSet\Control\TimeZoneInformation", "TimeZoneKeyName", "UTC".PadRight(127, '\0'));
        var preset = (await ComputerReader.ReadAsync(registry.Read, PresetImportKind.ThisComputer, "PC-1")).Preset;
        Assert.Equal("UTC", preset.Unattend.TimeZone);
        Assert.DoesNotContain(PresetValidator.Validate(preset), i => i.Severity == IssueSeverity.Error);
    }

    /// <summary>Chaque réglage et chaque service du catalogue est retrouvé quand il est en place, et seulement lui.</summary>
    [Fact]
    public async Task EveryTweakAndService_IsFoundWhenInPlace()
    {
        var registry = Computer();
        var entries = TweakCatalog.Default.Entries.Where(t => t.Operations.Any(o => o.Kind == RegistryOperationKind.SetValue)).ToList();
        var empty = await ComputerReader.ReadAsync(registry.Read, PresetImportKind.MountedImage, "image");
        Assert.Empty(empty.Preset.Registry.Tweaks);
        Assert.Empty(empty.Preset.Services.Changes);

        foreach (var tweak in entries)
        {
            var copy = Computer();
            ComputerRegistryRead read = async (key, token) =>
            {
                var known = await copy.Read(key, token);
                var set = tweak.Operations.Where(o => o.Kind == RegistryOperationKind.SetValue && o.Key.Equals(key, StringComparison.OrdinalIgnoreCase)).Select(o => new OfflineRegistryValue(string.IsNullOrEmpty(o.Name) ? null : o.Name, o.Type, o.Data ?? string.Empty)).ToList();
                return set.Count == 0 && known is null && !tweak.Operations.Any(o => o.Kind == RegistryOperationKind.CreateKey && o.Key.Equals(key, StringComparison.OrdinalIgnoreCase)) ? null : new OfflineRegistryKey(key, known?.SubKeys ?? [], [.. known?.Values ?? [], .. set]);
            };
            Assert.Contains(tweak.Id, (await ComputerReader.ReadAsync(read, PresetImportKind.ThisComputer, "PC")).Preset.Registry.Tweaks);
        }

        foreach (var service in ServiceCatalog.Default.Entries.Where(e => !e.IsUserServiceTemplate && e.DefaultStartMode(false) is not null))
        {
            var changed = service.DefaultStartMode(false) == ServiceStartMode.Disabled ? 3 : 4;
            registry.Set(@"HKLM\SYSTEM\CurrentControlSet\Services\" + service.ServiceName, "Start", changed);
        }

        var services = (await ComputerReader.ReadAsync(registry.Read, PresetImportKind.ThisComputer, "PC")).Preset.Services.Changes;
        Assert.Equal(ServiceCatalog.Default.Entries.Count(e => !e.IsUserServiceTemplate && e.DefaultStartMode(false) is not null), services.Count);
    }

    /// <summary>Un réglage est en place quand le registre a ce qu'il écrit sur cette édition : la télémétrie vaut 0 sur un serveur, 1 sur un poste.</summary>
    [Theory]
    [InlineData("ServerDatacenter", "Server", 0, true)]
    [InlineData("ServerDatacenter", "Server", 1, false)]
    [InlineData("Enterprise", "Client", 0, true)]
    [InlineData("Professional", "Client", 1, true)]
    [InlineData("Professional", "Client", 0, false)]
    public async Task Tweak_IsReadWithTheValuesOfThisEdition(string edition, string type, int level, bool found)
    {
        var registry = Computer()
            .Set(@"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "EditionID", edition)
            .Set(@"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "InstallationType", type)
            .Set(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\DataCollection", "AllowTelemetry", level);
        var tweaks = (await ComputerReader.ReadAsync(registry.Read, PresetImportKind.ThisComputer, "PC")).Preset.Registry.Tweaks;
        Assert.Equal(found, tweaks.Contains("privacy.disable-telemetry"));
    }

    [Theory]
    [InlineData("7-Zip 24.08 (x64)", true)]
    [InlineData("7-Zip", true)]
    [InlineData("7-Zip Tools", false)]
    [InlineData("7-Zipper 2", false)]
    public void Software_IsRecognisedByItsWholeName(string title, bool known) => Assert.Equal(known, ComputerReader.Find(title) is not null);

    private sealed class FakeNetsh(params string[] profiles) : IProcessRunner
    {
        public string? Arguments { get; private set; }

        public string? Folder { get; private set; }

        public Task<ProcessResult> RunAsync(ProcessRequest request, Action<string>? outputLine = null, CancellationToken cancellationToken = default)
        {
            Arguments = request.Arguments;
            Folder = request.Arguments.Split('"')[1];
            for (var i = 0; i < profiles.Length; i++)
            {
                File.WriteAllText(Path.Combine(Folder, $"Wi-Fi-{i}.xml"), profiles[i]);
            }

            return Task.FromResult(new ProcessResult(0, string.Empty, string.Empty, TimeSpan.Zero));
        }
    }

    private static string Profile(string ssid, string authentication, string shared, string oneX = "false") => $"""
        <?xml version="1.0"?>
        <WLANProfile xmlns="http://www.microsoft.com/networking/WLAN/profile/v1"><name>{ssid}</name><SSIDConfig><SSID><name>{ssid}</name></SSID></SSIDConfig><connectionType>ESS</connectionType><connectionMode>auto</connectionMode>
        <MSM><security><authEncryption><authentication>{authentication}</authentication><encryption>AES</encryption><useOneX>{oneX}</useOneX></authEncryption>{shared}</security></MSM></WLANProfile>
        """;

    [Fact]
    public async Task WifiKeys_AreReadOnlyOnRequest_AndLeaveNoFile()
    {
        string[] files =
        [
            Profile("Atelier", "WPA2PSK", "<sharedKey><keyType>passPhrase</keyType><protected>false</protected><keyMaterial>Cle-tres-privee</keyMaterial></sharedKey>"),
            Profile("Accueil", "open", string.Empty),
            Profile("Direction", "WPA3SAE", "<sharedKey><keyType>passPhrase</keyType><protected>true</protected><keyMaterial>01AB</keyMaterial></sharedKey>"),
            Profile("Siège", "WPA2", string.Empty, "true"),
            "<pas-un-profil/>",
        ];
        var netsh = new FakeNetsh(files);
        var (profiles, missing) = await WifiProfileReader.ReadAsync(netsh, withKeys: true);
        Assert.Contains("key=clear", netsh.Arguments, StringComparison.Ordinal);
        Assert.False(Directory.Exists(netsh.Folder));
        Assert.Equal([("Atelier", WifiSecurity.Wpa2Personal, "Cle-tres-privee"), ("Accueil", WifiSecurity.Open, null), ("Direction", WifiSecurity.Wpa3Personal, null)], profiles.Select(p => (p.Ssid, p.Security, p.Key?.Data)));
        Assert.Equal(["Clé Wi-Fi de Direction", "Wi-Fi Siège"], missing.Select(m => m.Path));

        await WifiProfileReader.ReadAsync(netsh, withKeys: false);
        Assert.DoesNotContain("key", netsh.Arguments, StringComparison.Ordinal);
    }

    /// <summary>Un Windows sans netsh n'empêche pas d'importer le reste : le Wi-Fi est nommé parmi ce qui n'est pas repris.</summary>
    [Fact]
    public async Task Wifi_ThatCannotBeRead_IsNamed_AndStopsNothing()
    {
        var (profiles, missing) = await WifiProfileReader.ReadAsync(new WithoutNetsh(), withKeys: false);
        Assert.Empty(profiles);
        Assert.Equal("Wi-Fi", Assert.Single(missing).Path);
    }

    private sealed class WithoutNetsh : IProcessRunner
    {
        public Task<ProcessResult> RunAsync(ProcessRequest request, Action<string>? outputLine = null, CancellationToken cancellationToken = default) =>
            new ProcessRunner().RunAsync(request with { FileName = "ntlike-programme-absent.exe" }, outputLine, cancellationToken);
    }
}
