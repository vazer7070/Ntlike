using System.Text;
using Ntlike.Core.Execution;
using Ntlike.Core.Drivers;
using Ntlike.Core.Drivers.Hardware;
using Ntlike.Core.Inventory;
using Ntlike.Core.Inventory.Hives;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;

namespace Ntlike.Core.Tests.Inventory;

/// <summary>Inventaire d'une petite image fabriquée, dont les noms et les valeurs sont ceux d'une image de Windows 11.</summary>
public sealed class OfflineImageInventoryTests : IDisposable
{
    private const string Hives = @"Windows\System32\config\";
    private const int French = 0x040C;
    private const int English = 0x0409;

    private readonly TemporaryFolder _image = new();
    private readonly HiveBuilder _system = new();
    private readonly HiveBuilder _software = new();
    private readonly OfflineImageInventory _inventory = new(new PhysicalFileSystem());

    public OfflineImageInventoryTests()
    {
        _system.Key("Select").Set("Current", 1).Set("Default", 1);
        _system.Key(@"ControlSet001\Control\Nls\Language").Set("Default", "040C").Set("InstallLanguage", "040C");
        _system.Key(@"ControlSet001\Control\MUI\UILanguages\fr-FR").Set("LCID", French);
    }

    public void Dispose() => _image.Dispose();

    [Fact]
    public async Task Services_GiveEverythingThatDescribesThem()
    {
        _image.Write(@"Windows\System32\AarSvc.dll", PeBuilder.Build(true, (English, 100, "Agent Activation Runtime")));
        _image.Write(@"Windows\System32\fr-FR\AarSvc.dll.mui", PeBuilder.Build(true, (French, 100, "Runtime d’activation de l’agent"), (French, 101, "Description")));
        var services = _system.Key(@"ControlSet001\Services");
        services.Key("AarSvc")
            .Set("DisplayName", @"@%SystemRoot%\system32\AarSvc.dll,-100")
            .Set("Description", @"@%SystemRoot%\system32\AarSvc.dll,-101")
            .Set("ImagePath", RegistryValueType.ExpandString, @"%SystemRoot%\system32\svchost.exe -k AarSvcGroup -p")
            .Set("Type", 96).Set("Start", 3)
            .Key("Parameters").Set("ServiceDll", RegistryValueType.ExpandString, @"%SystemRoot%\System32\AarSvc.dll");
        services.Key("BITS")
            .Set("DisplayName", "Service de transfert").Set("Type", 32).Set("Start", 2).Set("DelayedAutostart", 1)
            .Set("ObjectName", "LocalSystem").Set("DependOnService", RegistryValueType.MultiString, "RpcSs\nEventSystem")
            .Key(@"TriggerInfo\0");
        services.Key("acpi").Set("DisplayName", "@acpi.inf,%ACPI.SvcDesc%;Microsoft ACPI Driver").Set("Type", 1).Set("Start", 0).Set("Group", "Core");
        services.Key("Désactivé").Set("Type", 16).Set("Start", 4).Set("DisplayName", @"@%SystemRoot%\system32\absent.dll,-1");
        services.Key(".NET CLR Data").Key("Performance").Set("Library", "netfxperf.dll");
        Save();

        var found = (await _inventory.GetServicesAsync(_image.Path)).ToDictionary(s => s.Name);

        Assert.Equal(["AarSvc", "acpi", "BITS", "Désactivé"], found.Keys);
        var agent = found["AarSvc"];
        Assert.Equal(("Runtime d’activation de l’agent", "Description"), (agent.DisplayName, agent.Description));
        Assert.True(agent.IsPerUser);
        Assert.Equal(ServiceStartMode.Manual, agent.StartMode);
        Assert.Equal(@"%SystemRoot%\System32\AarSvc.dll", agent.ServiceDll);
        Assert.Equal(96, agent.Type);
        Assert.Equal(ServiceStartMode.AutomaticDelayed, found["BITS"].StartMode);
        Assert.Equal(["RpcSs", "EventSystem"], found["BITS"].Dependencies);
        Assert.Equal("LocalSystem", found["BITS"].Account);
        Assert.True(found["BITS"].HasTriggers);
        Assert.Equal((true, ServiceStartMode.Boot, "Microsoft ACPI Driver", "Core"), (found["acpi"].IsDriver, found["acpi"].StartMode, found["acpi"].DisplayName, found["acpi"].Group));
        Assert.Equal(ServiceStartMode.Disabled, found["Désactivé"].StartMode);
        Assert.Null(found["Désactivé"].DisplayName);
    }

    [Fact]
    public async Task Services_ComeFromTheControlSetThatTheImageStarts()
    {
        _system.Root.Children.RemoveAll(c => c.Name == "Select");
        _system.Key("Select").Set("Current", 2);
        _system.Key(@"ControlSet001\Services\Ancien").Set("Type", 16).Set("Start", 2);
        _system.Key(@"ControlSet002\Services\Actuel").Set("Type", 16).Set("Start", 2);
        Save();

        Assert.Equal(["Actuel"], (await _inventory.GetServicesAsync(_image.Path)).Select(s => s.Name));
    }

    [Fact]
    public async Task Tasks_JoinTheRegistryCacheAndTheXmlFiles()
    {
        _image.Write(@"Windows\System32\fr-FR\sc.dll.mui", PeBuilder.Build(false, (French, 501, "Microsoft"), (French, 502, "Télémétrie")));
        var cache = _software.Key(@"Microsoft\Windows NT\CurrentVersion\Schedule\TaskCache");
        cache.Key(@"Tree\Microsoft\Windows\Application Experience\Appraiser").Set("Id", "{0B1D4B4E-0000-0000-0000-000000000001}\0");
        cache.Key(@"Tasks\{0B1D4B4E-0000-0000-0000-000000000001}").Set("Author", @"$(@%SystemRoot%\system32\sc.dll,-501)");
        cache.Key(@"Tree\Registre seul").Set("Id", "{0B1D4B4E-0000-0000-0000-000000000002}");
        cache.Key(@"Tasks\{0B1D4B4E-0000-0000-0000-000000000002}").Raw("Actions", 3, ExecAction("sc.exe", "start x")).Raw("Triggers", 3, Triggers(enabled: false));
        cache.Key(@"Logon\{0B1D4B4E-0000-0000-0000-000000000001}");
        cache.Key(@"Logon\{0B1D4B4E-0000-0000-0000-000000000002}");
        cache.Key(@"Maintenance\{0b1d4b4e-0000-0000-0000-000000000002}");
        _image.Write(@"Windows\System32\Tasks\Microsoft\Windows\Application Experience\Appraiser", TaskXml(
            @"$(@%SystemRoot%\system32\sc.dll,-502)",
            "<BootTrigger/><LogonTrigger><Enabled>false</Enabled></LogonTrigger>"
            + "<CalendarTrigger><StartBoundary>2020-01-01T03:30:00</StartBoundary><ScheduleByDay><DaysInterval>1</DaysInterval></ScheduleByDay></CalendarTrigger>"
            + "<TimeTrigger><Repetition><Interval>PT4H</Interval></Repetition><StartBoundary>2020-01-01T03:30:00</StartBoundary></TimeTrigger>",
            enabled: true));
        _image.Write(@"Windows\System32\Tasks\Fichier seul", TaskXml("Texte", string.Empty, enabled: false));
        _image.Write(@"Windows\System32\Tasks\Abîmée", "<Task");
        Save();

        var found = (await _inventory.GetTasksAsync(_image.Path)).ToDictionary(t => t.Path);

        Assert.Equal([@"\Abîmée", @"\Fichier seul", @"\Microsoft\Windows\Application Experience\Appraiser", @"\Registre seul"], found.Keys);
        var appraiser = found[@"\Microsoft\Windows\Application Experience\Appraiser"];
        Assert.Equal(("Microsoft", "Télémétrie", true), (appraiser.Author, appraiser.Description, appraiser.Enabled));
        Assert.Equal(@"%windir%\system32\compattelrunner.exe -m:appraiser.dll", appraiser.Action);
        Assert.Equal(["Démarrage", "Tous les jours à 03:30", "Répétition (4 h)"], appraiser.Triggers);
        Assert.Equal("S-1-5-18", appraiser.Account);
        Assert.Equal("{0B1D4B4E-0000-0000-0000-000000000001}", appraiser.Id);
        Assert.Equal((false, null), (found[@"\Fichier seul"].Enabled, found[@"\Fichier seul"].Id));
        Assert.Equal((false, "sc.exe start x", false), (found[@"\Registre seul"].Enabled, found[@"\Registre seul"].Action, found[@"\Registre seul"].HasDefinitionFile));
        Assert.Equal(["Ouverture de session", "Maintenance automatique"], found[@"\Registre seul"].Triggers);
        Assert.True(found[@"\Abîmée"].HasDefinitionFile);
    }

    [Fact]
    public async Task SystemApps_JoinTheRegistryAndTheFolders()
    {
        var inbox = _software.Key(@"Microsoft\Windows\CurrentVersion\Appx\AppxAllUserStore\InboxApplications");
        inbox.Key("1527c705-839a-4832-9118-54d4Bd6a0c89_10.0.19640.1000_neutral_neutral_cw5n1h2txyewy")
            .Set("Path", @"X:\Windows\SystemApps\Microsoft.Windows.FilePicker_cw5n1h2txyewy\AppxManifest.xml");
        inbox.Key("windows.immersivecontrolpanel_10.0.8.1000_neutral_neutral_cw5n1h2txyewy").Set("Path", @"X:\Windows\ImmersiveControlPanel\appxmanifest.xml");
        inbox.Key("Microsoft.Absente_1.0.0.0_neutral_neutral_cw5n1h2txyewy").Set("Path", @"X:\Windows\SystemApps\Absente_cw5n1h2txyewy\AppxManifest.xml");
        _image.Write(@"Windows\SystemApps\Microsoft.Windows.FilePicker_cw5n1h2txyewy\AppxManifest.xml", Manifest("1527c705-839a-4832-9118-54d4Bd6a0c89", "ms-resource:Name"));
        _image.Write(@"Windows\SystemApps\Microsoft.Windows.FilePicker_cw5n1h2txyewy\Assets\logo.png", new byte[1000]);
        _image.Write(@"Windows\ImmersiveControlPanel\AppxManifest.xml", Manifest("windows.immersivecontrolpanel", "ms-resource:Name"));
        _image.Write(@"Windows\SystemApps\SxS\Contoso.Outil_abc\AppxManifest.xml", Manifest("Contoso.Outil", "Outil Contoso"));
        _image.Write(@"Windows\SystemApps\Shared\WebView2SDK\lib.dll", new byte[10]);
        Save();

        var found = (await _inventory.GetSystemAppsAsync(_image.Path)).ToDictionary(a => a.FolderName);

        Assert.Equal(["Absente_cw5n1h2txyewy", "Contoso.Outil_abc", "ImmersiveControlPanel", "Microsoft.Windows.FilePicker_cw5n1h2txyewy"], found.Keys);
        var picker = found["Microsoft.Windows.FilePicker_cw5n1h2txyewy"];
        Assert.Equal(("Sélecteur de fichiers", "10.0.19640.1000", "1527c705-839a-4832-9118-54d4Bd6a0c89_10.0.19640.1000_neutral_neutral_cw5n1h2txyewy"), (picker.DisplayName, picker.Version, picker.PackageFullName));
        Assert.Equal(1000 + Manifest("1527c705-839a-4832-9118-54d4Bd6a0c89", "ms-resource:Name").Length, picker.SizeBytes);
        Assert.Equal(("Outil Contoso", "1.2.3.4", null), (found["Contoso.Outil_abc"].DisplayName, found["Contoso.Outil_abc"].Version, found["Contoso.Outil_abc"].PackageFullName));
        Assert.Equal("Paramètres", found["ImmersiveControlPanel"].DisplayName);
        Assert.Equal((null, null), (found["Absente_cw5n1h2txyewy"].RelativePath, found["Absente_cw5n1h2txyewy"].SizeBytes));
    }

    /// <summary>Le nombre du nom change à chaque version : la famille reste reconnue, avec les applications de son manifeste.</summary>
    [Fact]
    public async Task CodedPartsOfTheShell_AreFamilies()
    {
        const string applications = "<Applications><Application Id=\"App\"><VisualElements DisplayName=\"ms-resource:Nom\"/></Application><Application Id=\"Autre\"><VisualElements DisplayName=\"Bureaux\"/></Application></Applications></Package>";
        string Coded(string name) => Manifest(name, "ms-resource:Nom").Replace("</Package>", applications, StringComparison.Ordinal);
        _software.Key(@"Microsoft\Windows\CurrentVersion\Appx\AppxAllUserStore\InboxApplications").Key("MicrosoftWindows.54792954.Filons_1000.26100.6584.0_x64__cw5n1h2txyewy")
            .Set("Path", @"X:\Windows\SystemApps\SxS\MicrosoftWindows.54792954.Filons_cw5n1h2txyewy\AppxManifest.xml");
        _image.Write(@"Windows\SystemApps\SxS\MicrosoftWindows.54792954.Filons_cw5n1h2txyewy\AppxManifest.xml", Coded("MicrosoftWindows.54792954.Filons"));
        _image.Write(@"Windows\SystemApps\SxS\MicrosoftWindows.1.Voiess_cw5n1h2txyewy\AppxManifest.xml", Coded("MicrosoftWindows.1.Voiess"));
        _image.Write(@"Windows\SystemApps\MicrosoftWindows.Client.Core_cw5n1h2txyewy\AppxManifest.xml", Coded("MicrosoftWindows.Client.Core"));
        Save();

        var found = await _inventory.GetSystemAppsAsync(_image.Path);

        Assert.Equal(["Composant d'interface (Voiess)", "Composant d'interface (Filons)", "Composants d'interface de Windows"], found.Select(a => a.DisplayName));
        Assert.All(found.Take(2), a => Assert.Equal(["App", "Bureaux"], a.Applications));
        Assert.Empty(found[2].Applications);
    }

    [Theory]
    [InlineData("MicrosoftWindows.54792954.Filons_cw5n1h2txyewy", "MicrosoftWindows.*.Filons_*")]
    [InlineData("MicrosoftWindows.8.Speion_1.0.0.0_x64__cw5n1h2txyewy", "MicrosoftWindows.*.Speion_*")]
    [InlineData("MicrosoftWindows.Livtop", "MicrosoftWindows.Livtop_*")]
    [InlineData("MicrosoftWindows.Client.CBS_cw5n1h2txyewy", null)]
    [InlineData("MicrosoftWindows.UndockedDevKit_cw5n1h2txyewy", null)]
    public void AShellPart_HasAPatternWithoutItsNumber(string name, string? pattern) => Assert.Equal(pattern, ShellPart.Find(name)?.Pattern);

    [Fact]
    public async Task Packages_GiveStateVisibilityOwnersAndDate()
    {
        const string Hello = "Microsoft-Windows-Hello-Face-Package~31bf3856ad364e35~amd64~~10.0.26100.1742";
        var time = new DateTimeOffset(2025, 9, 6, 7, 14, 0, TimeSpan.Zero).ToFileTime();
        var packages = _software.Key(@"Microsoft\Windows\CurrentVersion\Component Based Servicing\Packages");
        packages.Key(Hello).Set("CurrentState", 112).Set("Visibility", 2).Set("InstallTimeHigh", (uint)(time >> 32)).Set("InstallTimeLow", (uint)time).Key("Owners");
        packages.Key("Contoso~1~amd64~~1.0.0.0").Set("CurrentState", 64).Set("Visibility", 1);
        Save();

        var found = await _inventory.GetPackagesAsync(_image.Path);

        Assert.Equal(["Contoso~1~amd64~~1.0.0.0", Hello], found.Select(p => p.Identity));
        Assert.Equal((64, false, false, false, null), (found[0].State, found[0].IsHidden, found[0].IsPermanent, found[0].IsInstalled, found[0].InstalledAt));
        Assert.Equal((112, true, true, true), (found[1].State, found[1].IsHidden, found[1].IsPermanent, found[1].IsInstalled));
        Assert.Equal(new DateTimeOffset(2025, 9, 6, 7, 14, 0, TimeSpan.Zero), found[1].InstalledAt);
    }

    [Fact]
    public async Task AnUpdate_HasTheKbOfItsManifest()
    {
        const string Rollup = "Package_for_RollupFix~31bf3856ad364e35~amd64~~26100.6584.1.20";
        const string Named = "Package_for_KB5054156~31bf3856ad364e35~amd64~~26100.5503.1.1";
        const string Internal = "Package_for_KB5066613_GM~31bf3856ad364e35~amd64~~10.0.9319.1";
        var packages = _software.Key(@"Microsoft\Windows\CurrentVersion\Component Based Servicing\Packages");
        foreach (var identity in new[] { Rollup, Named, Internal })
        {
            packages.Key(identity).Set("CurrentState", 112);
        }

        var folder = Directory.CreateDirectory(Path.Combine(_image.Path, "Windows", "servicing", "Packages")).FullName;
        await File.WriteAllTextAsync(
            Path.Combine(folder, Rollup + ".mum"),
            Updates.InstalledUpdateTests.Manifest("""<package identifier="KB5065426"/>""", "https://support.microsoft.com/help/5065426"));
        Save();

        var found = (await _inventory.GetPackagesAsync(_image.Path)).ToDictionary(p => p.Identity);
        Assert.Equal((5065426, 5054156, null), (found[Rollup].Kb, found[Named].Kb, found[Internal].Kb));
    }

    [Fact]
    public async Task Drivers_ComeFromTheDatabaseThenFromTheStore()
    {
        var drivers = new HiveBuilder();
        var database = drivers.Key("DriverDatabase");
        database.Key(@"DriverPackages\netrtl.inf_amd64_0123456789abcdef").Set(null, "oem3.inf").Set("Provider", "Realtek")
            .Raw("Version", 3, DriverVersion(9, new Guid("4d36e972-e325-11ce-bfc1-08002be10318"), new DateTime(2024, 5, 7, 0, 0, 0, DateTimeKind.Utc), 1, 2, 3, 4))
            .Set("FileSize", RegistryValueType.QWord, "5000000000");
        database.Key(@"DriverPackages\acpi.inf_amd64_1111111111111111").Set(null, "acpi.inf").Set("Provider", "Microsoft");
        database.Key(@"DriverPackages\acpi.inf_amd64_2222222222222222").Set(null, "acpi.inf").Set("Provider", "Microsoft");
        database.Key(@"DriverInfFiles\oem3.inf").Set(null, RegistryValueType.MultiString, "netrtl.inf_amd64_0123456789abcdef");
        database.Key(@"DriverInfFiles\acpi.inf").Set("Active", "acpi.inf_amd64_2222222222222222");
        drivers.Save(_image[Hives + "DRIVERS"]);
        _system.Key(@"ControlSet001\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}").Set("Class", "Net");
        const string Inf = "[Version]\r\nSignature=\"$Windows NT$\"\r\nClass=Printer\r\nProvider=%P%\r\nDriverVer=03/04/2023,5.6.7.8\r\n[Strings]\r\nP=\"Contoso\"\r\n";
        _image.Write(@"Windows\System32\DriverStore\FileRepository\contoso.inf_amd64_3333333333333333\contoso.inf", Inf);
        _image.Write(@"Windows\System32\DriverStore\FileRepository\contoso.inf_amd64_3333333333333333\amd64\contoso.dll", new byte[500]);
        _image.Write(@"Windows\INF\oem12.inf", Inf);
        Save();

        var found = await _inventory.GetDriversAsync(_image.Path);

        Assert.Equal(["contoso.inf", "netrtl.inf", "acpi.inf", "acpi.inf"], found.Select(d => d.InfName));
        var contoso = found[0];
        Assert.Equal(("oem12.inf", false, "Printer", "Contoso", "5.6.7.8"), (contoso.PublishedName, contoso.IsInbox, contoso.ClassName, contoso.Provider, contoso.Version));
        Assert.Equal((new DateOnly(2023, 3, 4), "amd64", 500L + Inf.Length), (contoso.Date, contoso.Architecture, contoso.SizeBytes));
        var realtek = found[1];
        Assert.Equal(("oem3.inf", "Net", "Realtek", "1.2.3.4", "amd64"), (realtek.PublishedName, realtek.ClassName, realtek.Provider, realtek.Version, realtek.Architecture));
        Assert.Equal((new DateOnly(2024, 5, 7), 5_000_000_000L), (realtek.Date, realtek.SizeBytes));
        Assert.Equal([(true, false), (true, true)], found.Skip(2).Select(d => (d.IsInbox, d.IsActive)));
    }

    [Fact]
    public async Task DriverDatabase_GivesTheIdentifiers_AndReadsTheInfOfADriverItDoesNotKnowYet()
    {
        var drivers = new HiveBuilder();
        var database = drivers.Key("DriverDatabase");
        database.Key(@"DriverPackages\display.inf_amd64_1111111111111111").Set(null, "display.inf").Set("Provider", "Microsoft");
        database.Key(@"DriverPackages\e1d.inf_amd64_2222222222222222").Set(null, "oem0.inf").Set("Provider", "Intel");
        database.Key(@"DriverInfFiles\oem0.inf").Set(null, RegistryValueType.MultiString, "e1d.inf_amd64_2222222222222222");
        database.Key(@"DeviceIds\PCI\CC_0300").Raw("display.inf", 3, [1, 0xFB, 0, 0]);
        database.Key(@"DeviceIds\USB\Class_03").Raw("input.inf", 3, [2, 0xFF, 2, 0]);
        drivers.Save(_image[Hives + "DRIVERS"]);
        _image.Write(@"Windows\System32\DriverStore\FileRepository\e1d.inf_amd64_2222222222222222\e1d.inf", """
            [Manufacturer]
            "Intel" = Intel, NTamd64.10.0...26200
            [Intel.NTamd64.10.0...26200]
            "I219" = Install, PCI\VEN_8086&DEV_15FB, PCI\VEN_8086
            """);
        Save();

        var found = await _inventory.ReadDriverDatabaseAsync(_image.Path);

        Assert.NotNull(found);
        Assert.Equal((4, 2), (found.IdCount, found.Drivers.Count));
        Assert.Equal(new DriverDatabaseMatch("display.inf", 0xFB, true), Assert.Single(found.Find(@"PCI\cc_0300")));
        Assert.Equal(new DriverDatabaseMatch("input.inf", 0xFF, false, 2), Assert.Single(found.Find(@"usb\class_03")));
        Assert.Equal(new DriverDatabaseMatch("oem0.inf", 0xFF, true), Assert.Single(found.Find(@"PCI\VEN_8086&DEV_15FB")));
        Assert.Equal(("e1d.inf", false), (found.DriverOf("OEM0.inf")!.InfName, found.DriverOf("oem0.inf")!.IsInbox));
    }

    /// <summary>
    /// Octets de la base d'une image 26200.6584, et rangs que Windows écrit pour ces pilotes dans setupapi.dev.log (learn.microsoft.com,
    /// « Driver Package Rank Information in the SetupAPI Log ») ; le dernier cas : un .inf qui nomme l'identifiant des deux façons.
    /// </summary>
    [Theory]
    [InlineData("cdrom.inf", "GenCdRom", new byte[] { 1, 0xFF, 0, 0 }, true, 5, 0x00FF0005u)]
    [InlineData("input.inf", @"USB\Class_03&SubClass_01", new byte[] { 2, 0xFF, 1, 0 }, false, 1, 0x00FF3101u)]
    [InlineData("usbxhci.inf", @"PCI\CC_0C0330", new byte[] { 1, 0x80, 0, 0 }, false, 5, 0x00802005u)]
    [InlineData("voca.inf", @"COMPUTER\Generic", new byte[] { 3, 0xFF, 0, 0 }, true, 0, 0x00FF0000u)]
    public async Task DriverDatabase_GivesTheRanksOfWindows(string inf, string id, byte[] entry, bool isHardwareId, int position, uint rank)
    {
        var drivers = new HiveBuilder();
        drivers.Key(@"DriverDatabase\DeviceIds\" + id).Raw(inf, 3, entry);
        drivers.Save(_image[Hives + "DRIVERS"]);
        Save();
        string[] ids = [.. Enumerable.Range(0, position).Select(i => "AUTRE" + i), id];

        var found = await _inventory.ReadDriverDatabaseAsync(_image.Path);

        var device = new HardwareDevice { HardwareIds = isHardwareId ? ids : ["AUTRE"], CompatibleIds = isHardwareId ? [] : ids };
        Assert.Equal(rank, DriverCoverage.Cover(device, new DriverIndex([]), found).Best!.Rank);
    }

    /// <summary>Un .inf que la base ne connaît pas encore : seules comptent ses sections pour ce Windows, son build et son type.</summary>
    [Theory]
    [InlineData("19045", "Client", "PCI\\VEN_1")]
    [InlineData("26200", "Client", "PCI\\VEN_2")]
    [InlineData("20348", "Server Core", "PCI\\VEN_3")]
    [InlineData("26200", "WindowsPE", "PCI\\VEN_2")]
    public async Task DriverDatabase_ReadsTheSectionsOfThisWindows(string build, string type, string expected)
    {
        _system.Key("DriverDatabase").Key(@"DeviceIds\PCI\CC_010802").Raw("stornvme.inf", 3, [1, 0xFF, 0, 0]);
        _software.Key(@"Microsoft\Windows NT\CurrentVersion").Set("CurrentBuildNumber", build).Set("InstallationType", type);
        const string Inf = """
            [Version]
            Signature="$Windows NT$"
            [Manufacturer]
            "C" = C, NTamd64.10.0, NTamd64.10.0...22000, NTamd64.10.0.3
            [C.NTamd64.10.0]
            "1" = I, PCI\VEN_1
            [C.NTamd64.10.0...22000]
            "2" = I, PCI\VEN_2
            [C.NTamd64.10.0.3]
            "3" = I, PCI\VEN_3
            """;
        _image.Write(@"Windows\System32\DriverStore\FileRepository\c.inf_amd64_3333333333333333\c.inf", Inf);
        _image.Write(@"Windows\INF\oem1.inf", Inf);
        Save();

        var found = await _inventory.ReadDriverDatabaseAsync(_image.Path);

        Assert.Equal([expected], new[] { @"PCI\VEN_1", @"PCI\VEN_2", @"PCI\VEN_3" }.Where(i => found!.Find(i).Count > 0));
    }

    /// <summary>Windows 11 : les pilotes du démarrage sont dans SYSTEM, les autres dans DRIVERS (ruches réelles d'une image 25H2 : 266 et 448).</summary>
    [Fact]
    public async Task DriverDatabase_JoinsTheTwoHives()
    {
        var drivers = new HiveBuilder();
        var others = drivers.Key("DriverDatabase");
        others.Key(@"DriverPackages\display.inf_amd64_1111111111111111").Set(null, "display.inf").Set("Provider", "Microsoft");
        others.Key(@"DeviceIds\PCI\CC_0300").Raw("display.inf", 3, [1, 0xFB, 0, 0]);
        drivers.Save(_image[Hives + "DRIVERS"]);
        var boot = _system.Key("DriverDatabase");
        boot.Key(@"DriverPackages\stornvme.inf_amd64_2222222222222222").Set(null, "stornvme.inf").Set("Provider", "Microsoft");
        boot.Key(@"DriverPackages\display.inf_amd64_1111111111111111").Set(null, "display.inf").Set("Provider", "Microsoft");
        boot.Key(@"DeviceIds\PCI\CC_010802").Raw("stornvme.inf", 3, [1, 0xFF, 0, 0]);
        _system.Key(@"ControlSet001\Control\Session Manager\Environment").Set("PROCESSOR_ARCHITECTURE", "ARM64");
        _software.Key(@"Microsoft\Windows NT\CurrentVersion").Set("CurrentBuildNumber", "26200").Set("InstallationType", "Client");
        Save();

        var found = await ImageDrivers.ReadAsync(_inventory, _image.Path);

        Assert.NotNull(found);
        Assert.Equal(["display.inf", "stornvme.inf"], found.Database.Drivers.Select(d => d.InfName));
        Assert.Equal("stornvme.inf", Assert.Single(found.Database.Find(@"PCI\CC_010802")).InfName);
        Assert.Equal("display.inf", Assert.Single(found.Database.Find(@"PCI\CC_0300")).InfName);
        Assert.Equal(DriverPlatform.Of(Imaging.ImageArchitecture.Arm64, 26200), found.Platform);
    }

    [Fact]
    public async Task ListFolder_GivesFoldersFirstWithSizesAndDates()
    {
        _image.Write(@"Users\Public\note.txt", new byte[12]);
        Directory.CreateDirectory(_image[@"Users\Public\Bureau"]);
        var date = new DateTime(2024, 1, 2, 3, 4, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(_image[@"Users\Public\note.txt"], date);

        var found = await _inventory.ListFolderAsync(_image.Path, "/users/PUBLIC/");

        Assert.Equal(["Bureau", "note.txt"], found.Select(e => e.Name));
        Assert.Equal((true, null), (found[0].IsDirectory, found[0].SizeBytes));
        Assert.Equal((false, 12L, new DateTimeOffset(date)), (found[1].IsDirectory, found[1].SizeBytes, found[1].ModifiedAt));
        Assert.Equal(@"users\PUBLIC\note.txt", found[1].RelativePath);
        Assert.Equal(["Users"], (await _inventory.ListFolderAsync(_image.Path, string.Empty)).Select(e => e.Name));
    }

    [Theory]
    [InlineData(@"..\ailleurs")]
    [InlineData(@"Windows\..\..\ailleurs")]
    [InlineData(@"C:\Windows")]
    [InlineData(@"\\serveur\partage")]
    public async Task PathOutsideTheImage_IsRefused(string path)
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _inventory.ListFolderAsync(_image.Path, path));
        await Assert.ThrowsAsync<ArgumentException>(() => _inventory.MeasureAsync(_image.Path, path));
    }

    [Fact]
    public async Task MissingThings_AreReported()
    {
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => _inventory.ListFolderAsync(_image.Path, "Absent"));
        await Assert.ThrowsAsync<FileNotFoundException>(() => _inventory.MeasureAsync(_image.Path, "Absent"));
        await Assert.ThrowsAsync<FileNotFoundException>(() => _inventory.GetServicesAsync(_image.Path));
        await Assert.ThrowsAsync<FileNotFoundException>(() => _inventory.GetPackagesAsync(_image.Path));
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => _inventory.GetServicesAsync(_image[@"Aucune\image"]));
        Assert.Null(await _inventory.ReadRegistryKeyAsync(_image.Path, @"HKLM\SOFTWARE\Microsoft"));
        Assert.Empty(await _inventory.GetTasksAsync(_image.Path));
        Assert.Empty(await _inventory.GetDriversAsync(_image.Path));
        Assert.Empty(await _inventory.GetSystemAppsAsync(_image.Path));
    }

    [Fact]
    public async Task Measure_AddsTheWholeTree_AndLongPaths()
    {
        var deep = @"Programmes\" + string.Join('\\', Enumerable.Repeat(new string('d', 60), 6));
        _image.Write(deep + @"\fichier.bin", new byte[700]);
        _image.Write(@"Programmes\a.bin", new byte[30]);

        Assert.Equal(730, await _inventory.MeasureAsync(_image.Path, "programmes"));
        Assert.Equal(30, await _inventory.MeasureAsync(_image.Path, @"Programmes\A.BIN"));
        Assert.Single(await _inventory.ListFolderAsync(_image.Path, deep));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _inventory.MeasureAsync(_image.Path, "Programmes", new CancellationToken(canceled: true)));
    }

    [Fact]
    public async Task Links_AreListedButNeverFollowed()
    {
        using var elsewhere = new TemporaryFolder();
        elsewhere.Write("secret.txt", new byte[5000]);
        _image.Write(@"Users\Default\ntuser.ini", new byte[10]);
        if (!TryLink(_image[@"Users\Lien"], elsewhere.Path))
        {
            return; // Windows sans droit de créer un lien symbolique.
        }

        var found = await _inventory.ListFolderAsync(_image.Path, "Users");

        Assert.Equal((true, true), found.Where(e => e.Name == "Lien").Select(e => (e.IsDirectory, e.IsLink)).Single());
        Assert.False(found.Single(e => e.Name == "Default").IsLink);
        Assert.Empty(await _inventory.ListFolderAsync(_image.Path, @"Users\Lien"));
        Assert.Equal(10, await _inventory.MeasureAsync(_image.Path, "Users"));
        await Assert.ThrowsAsync<FileNotFoundException>(() => _inventory.MeasureAsync(_image.Path, @"Users\Lien\secret.txt"));
    }

    [Fact]
    public async Task RegistryKeys_AreDesignatedAsOnARunningWindows()
    {
        _system.Key(@"ControlSet001\Services\Spooler").Set("Start", 2).Set(null, "défaut");
        _software.Key(@"Classes\.txt").Set(null, "txtfile");
        _software.Key(@"Microsoft\A/B").Set("V", 1);
        var link = _software.Key(@"WOW6432Node\Classes");
        link.IsLink = true;
        link.Raw("SymbolicLinkValue", 6, Encoding.Unicode.GetBytes(@"\REGISTRY\MACHINE\SOFTWARE\Classes"));
        var user = new HiveBuilder();
        user.Key(@"Software\Contoso").Set("Langue", "fr");
        user.Save(_image[@"Users\Default\NTUSER.DAT"]);
        var account = new HiveBuilder();
        account.Key(@"Control Panel\Keyboard").Set("InitialKeyboardIndicators", "2");
        account.Save(_image[Hives + "DEFAULT"]);
        Save();

        var spooler = await Read(@"HKEY_LOCAL_MACHINE\system\CurrentControlSet\services\Spooler");
        Assert.Equal([null, "Start"], spooler!.Values.Select(v => v.Name));
        Assert.Equal("2", spooler.Values[1].Data);
        Assert.Equal(["SOFTWARE", "SYSTEM"], (await Read("HKLM"))!.SubKeys);
        Assert.Equal(["ControlSet001", "CurrentControlSet", "Select"], (await Read(@"HKLM\SYSTEM"))!.SubKeys);
        Assert.Equal("txtfile", (await Read(@"HKCR\.txt"))!.Values.Single().Data);
        Assert.Equal("txtfile", (await Read(@"HKLM\SOFTWARE\WOW6432Node\Classes\.txt"))!.Values.Single().Data);
        Assert.Equal("1", (await Read(@"HKLM\SOFTWARE\Microsoft\A/B"))!.Values.Single().Data);
        Assert.Equal("fr", (await Read(@"HKCU\Software\Contoso"))!.Values.Single().Data);
        Assert.Equal("2", (await Read(@"HKU\.DEFAULT\Control Panel\Keyboard"))!.Values.Single().Data);
        Assert.Null(await Read(@"HKLM\SOFTWARE\Absente"));
        Assert.Null(await Read(@"HKLM\HARDWARE"));
        Assert.Null(await Read("n'importe quoi"));

        Task<OfflineRegistryKey?> Read(string key) => _inventory.ReadRegistryKeyAsync(_image.Path, key);
    }

    [Fact]
    public async Task Hives_GiveTheirState()
    {
        _software.PrimarySequence = 9;
        Save();
        _image.Write(Hives + "SECURITY", "pas une ruche");

        var found = await _inventory.GetHivesAsync(_image.Path);

        Assert.Equal(RegistryHiveState.Dirty, found.Single(h => h.Kind == OfflineHiveKind.Software).State);
        Assert.Equal(RegistryHiveState.Clean, found.Single(h => h.Kind == OfflineHiveKind.System).State);
        Assert.NotNull(found.Single(h => h.Kind == OfflineHiveKind.Security).Error);
        Assert.Equal(3, found.Count);
    }

    [Fact]
    public async Task NothingStaysOpen_AfterACall()
    {
        _image.Write(@"Windows\System32\a.dll", PeBuilder.Build(true, (English, 1, "Texte")));
        _system.Key(@"ControlSet001\Services\A").Set("Type", 16).Set("DisplayName", @"@%SystemRoot%\System32\a.dll,-1");
        Save();
        Assert.Equal("Texte", Assert.Single(await _inventory.GetServicesAsync(_image.Path)).DisplayName);

        foreach (var file in Directory.EnumerateFiles(_image.Path, "*", SearchOption.AllDirectories))
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
    }

    private static bool TryLink(string path, string target)
    {
        try
        {
            Directory.CreateSymbolicLink(path, target);
            return true;
        }
        catch (IOException) when (OperatingSystem.IsWindows())
        {
            return false;
        }
    }

    private static string Manifest(string name, string displayName) =>
        $"<Package xmlns=\"http://schemas.microsoft.com/appx/manifest/foundation/windows10\"><Identity Name=\"{name}\" Version=\"1.2.3.4\"/><Properties><DisplayName>{displayName}</DisplayName></Properties></Package>";

    private static byte[] TaskXml(string description, string triggers, bool enabled) =>
        [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(
            "<?xml version=\"1.0\" encoding=\"UTF-16\"?><Task version=\"1.6\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">"
            + $"<RegistrationInfo><Description>{description}</Description></RegistrationInfo>"
            + "<Principals><Principal id=\"A\"><UserId>S-1-5-18</UserId></Principal></Principals>"
            + $"<Settings><Enabled>{(enabled ? "true" : "false")}</Enabled></Settings><Triggers>{triggers}</Triggers>"
            + "<Actions><Exec><Command>%windir%\\system32\\compattelrunner.exe</Command><Arguments>-m:appraiser.dll</Arguments></Exec></Actions></Task>")];

    private static byte[] ExecAction(string command, string arguments) =>
        [3, 0, .. Text("LocalSystem"), 0x66, 0x66, .. Text(string.Empty), .. Text(command), .. Text(arguments), .. Text(string.Empty), 0, 0];

    private static byte[] Text(string value) => [.. BitConverter.GetBytes(value.Length * 2), .. Encoding.Unicode.GetBytes(value)];

    private static byte[] Triggers(bool enabled)
    {
        var data = new byte[200];
        data[0] = 0x17;
        BitConverter.GetBytes(0x42022148u | (enabled ? 0x400000u : 0u)).CopyTo(data, 40);
        return data;
    }

    private static byte[] DriverVersion(ushort architecture, Guid classId, DateTime date, params ushort[] version) =>
        [0xFF, 0xFF, .. BitConverter.GetBytes(architecture), 0, 0, 0, 0, .. classId.ToByteArray(), .. BitConverter.GetBytes(date.ToFileTimeUtc()),
            .. version.Reverse().SelectMany(BitConverter.GetBytes), 0, 0, 0, 0, 0, 0, 0, 0];

    private void Save()
    {
        _system.Save(_image[Hives + "SYSTEM"]);
        _software.Save(_image[Hives + "SOFTWARE"]);
    }
}
