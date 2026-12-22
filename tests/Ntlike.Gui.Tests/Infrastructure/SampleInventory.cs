using Ntlike.App.Tests.Infrastructure;
using Ntlike.Core.Inventory;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;

namespace Ntlike.Gui.Tests.Infrastructure;

/// <summary>Contenu de l'image montée que DISM ne montre pas : services, tâches, applications système, pilotes fournis, fichiers, registre.</summary>
internal static class SampleInventory
{
    private const string Cbs = "31bf3856ad364e35~amd64";

    public static FakeImageInventory Create()
    {
        var inventory = new FakeImageInventory();
        inventory.Services.AddRange(
        [
            Service("BITS", "Service de transfert intelligent en arrière-plan", ServiceStartMode.Manual),
            Service("BthAvctpSvc", "Service AVCTP", ServiceStartMode.Manual),
            Service("CDPUserSvc", "Service de plateforme des appareils connectés", ServiceStartMode.Automatic, perUser: true),
            Service("DiagTrack", "Expériences des utilisateurs connectés et télémétrie", ServiceStartMode.Automatic),
            Service("Fax", "Télécopie", ServiceStartMode.Manual),
            Service("LanmanServer", "Serveur", ServiceStartMode.Automatic),
            Service("MapsBroker", "Gestionnaire des cartes téléchargées", ServiceStartMode.AutomaticDelayed),
            Service("RemoteRegistry", "Registre à distance", ServiceStartMode.Disabled),
            Service("SysMain", "SysMain", ServiceStartMode.Automatic),
            Service("TermService", "Services Bureau à distance", ServiceStartMode.Manual),
            Service("WinDefend", "Service antivirus Microsoft Defender", ServiceStartMode.Automatic),
            Service("WSearch", "Windows Search", ServiceStartMode.AutomaticDelayed),
            Service("wuauserv", "Windows Update", ServiceStartMode.Manual),
            Service("XblAuthManager", "Gestionnaire d'authentification Xbox Live", ServiceStartMode.Manual),
            Service("ContosoAgent", null, ServiceStartMode.Automatic),
            new ImageServiceInfo("WdFilter") { DisplayName = "Pilote de mini-filtre de l'antivirus Microsoft Defender", StartMode = ServiceStartMode.Automatic, IsDriver = true },
            new ImageServiceInfo("bthusb") { DisplayName = "Pilote USB radio Bluetooth", StartMode = ServiceStartMode.Manual, IsDriver = true },
        ]);
        inventory.Tasks.AddRange(
        [
            Task(@"\Microsoft\Windows\Application Experience\MareBackup", @"%windir%\system32\compattelrunner.exe"),
            Task(@"\Microsoft\Windows\Application Experience\Microsoft Compatibility Appraiser", @"%windir%\system32\compattelrunner.exe"),
            Task(@"\Microsoft\Windows\Autochk\Proxy", @"%windir%\system32\rundll32.exe acproxy.dll,PerformAutochkOperations"),
            Task(@"\Microsoft\Windows\Customer Experience Improvement Program\Consolidator", @"%SystemRoot%\System32\wsqmcons.exe"),
            Task(@"\Microsoft\Windows\Customer Experience Improvement Program\UsbCeip", "{C27F6B1D-FE0B-45E4-9257-38799FA69BC8}"),
            Task(@"\Microsoft\Windows\Defrag\ScheduledDefrag", @"%windir%\system32\defrag.exe -c -h -o"),
            Task(@"\Microsoft\Windows\Maps\MapsToastTask", "{9885AEF2-BD9F-41E0-B15E-B3141395E803}", enabled: false),
            Task(@"\Microsoft\Windows\Maps\MapsUpdateTask", "{B9033E87-33CF-4D77-BC9B-895AFBBA72E4}", enabled: false),
            Task(@"\Microsoft\Windows\Registry\RegIdleBackup", "{CA767AA8-9157-4604-B64B-40747123D5F2}"),
            Task(@"\Microsoft\Windows\Windows Defender\Windows Defender Scheduled Scan", @"%ProgramFiles%\Windows Defender\MpCmdRun.exe Scan -ScheduleJob"),
            Task(@"\Microsoft\Windows\WindowsUpdate\Scheduled Start", @"C:\WINDOWS\system32\sc.exe start wuauserv"),
            Task(@"\Microsoft\XblGameSave\XblGameSaveTask", @"%windir%\System32\XblGameSaveTask.exe standby"),
        ]);
        inventory.SystemApps.AddRange(
        [
            SystemApp("Microsoft.AAD.BrokerPlugin_cw5n1h2txyewy", "Compte professionnel ou scolaire", "1000.19580.1000.2", 6_120_448),
            SystemApp("Microsoft.AccountsControl_cw5n1h2txyewy", "Comptes", "10.0.26100.1", 3_514_368),
            SystemApp("Microsoft.BioEnrollment_cw5n1h2txyewy", "Configuration de Windows Hello", "10.0.19587.1000", 5_820_416),
            SystemApp("Microsoft.LockApp_cw5n1h2txyewy", "Écran de verrouillage par défaut", "10.0.26100.1", 2_244_608),
            SystemApp("Microsoft.MicrosoftEdgeDevToolsClient_8wekyb3d8bbwe", "Outils de développement Microsoft Edge", "1000.26100.1.0", 11_911_168),
            SystemApp("Microsoft.Windows.CloudExperienceHost_cw5n1h2txyewy", "Première configuration", "10.0.26100.1", 24_379_392),
            SystemApp("Microsoft.Windows.ParentalControls_cw5n1h2txyewy", "Contrôle parental", "1000.26100.1.0", 1_638_400),
            SystemApp("Microsoft.Windows.PeopleExperienceHost_cw5n1h2txyewy", "Contacts Windows", "10.0.26100.1", 3_010_560),
            SystemApp("Microsoft.Windows.StartMenuExperienceHost_cw5n1h2txyewy", "Démarrer", "10.0.26100.1", 9_437_184),
            SystemApp("Microsoft.XboxGameCallableUI_cw5n1h2txyewy", "Interface de jeu Xbox", "1000.26100.1.0", 2_031_616),
            SystemApp("MicrosoftWindows.Client.CBS_cw5n1h2txyewy", "Windows Feature Experience Pack", "1000.26100.1.0", 612_368_384),
            SystemApp("MicrosoftWindows.UndockedDevKit_cw5n1h2txyewy", null, "10.0.26100.1", 1_290_240),
        ]);
        inventory.Packages.AddRange(
        [
            Package($"Microsoft-Windows-Client-LanguagePack-Package~{Cbs}~fr-FR~10.0.26100.1742"),
            Package($"Microsoft-Windows-FodMetadata-Package~{Cbs}~~10.0.26100.1"),
            Package($"Microsoft-Windows-Foundation-Package~{Cbs}~~10.0.26100.1", permanent: true),
            Package($"Microsoft-Windows-Hello-Face-Package~{Cbs}~~10.0.26100.1742"),
            Package($"Microsoft-Windows-Internet-Browser-Package~{Cbs}~~10.0.26100.1", hidden: true, permanent: true),
            Package($"Microsoft-Windows-Printing-Foundation-Package~{Cbs}~~10.0.26100.1", hidden: true, permanent: true),
            Package($"Microsoft-Windows-WindowsUpdateClient-Package~{Cbs}~~10.0.26100.1", hidden: true, permanent: true),
            Package($"Package_for_DotNetRollup_481~{Cbs}~~10.0.9277.3"),
            Package($"Package_for_RollupFix~{Cbs}~~26100.1742.1.10"),
            Package($"Windows-Defender-Client-Package~{Cbs}~~10.0.26100.1", hidden: true, permanent: true),
        ]);
        inventory.Drivers.AddRange(
        [
            Driver("iastorvd.inf", "SCSIAdapter", "Intel Corporation", "18.6.1.1016", 3_481_600, "oem0.inf"),
            Driver("netwtw10.inf", "Net", "Intel Corporation", "23.30.0.6", 21_594_112, "oem1.inf"),
            Driver("hpdskflt.inf", "System", "HP", "7.0.3.1", 204_800, "oem2.inf"),
            Driver("bth.inf", "Bluetooth", "Microsoft", "10.0.26100.1742", 1_048_576),
            Driver("netrtwlane.inf", "Net", "Realtek Semiconductor Corp.", "2024.0.10.111", 4_194_304),
            Driver("ntprint.inf", "Printer", "Microsoft", "10.0.26100.1742", 6_815_744),
            Driver("prnms003.inf", "Printer", "Microsoft", "10.0.26100.1", 1_703_936),
            Driver("usbstor.inf", "USB", "Microsoft", "10.0.26100.1", 180_224),
            Driver("wvmic_kvpexchange.inf", "System", "Microsoft", "10.0.26100.1", 32_768),
        ]);
        AddFiles(inventory);
        AddRegistry(inventory);
        AddMedia(inventory.Under(SampleImage.MediaRoot));
        return inventory;
    }

    /// <summary>Support d'installation ouvert.</summary>
    private static void AddMedia(FakeImageInventory media) => media
        .AddFile("autorun.inf", 128)
        .AddFile("bootmgr", 477_594)
        .AddFile("bootmgr.efi", 2_863_520)
        .AddFile("setup.exe", 97_240)
        .AddFile(@"boot\bcd", 16_384)
        .AddFile(@"boot\boot.sdi", 3_170_304)
        .AddFile(@"boot\bootfix.bin", 1_024)
        .AddFile(@"boot\etfsboot.com", 4_096)
        .AddFile(@"efi\boot\bootx64.efi", 2_841_504)
        .AddFile(@"efi\microsoft\boot\bcd", 16_384)
        .AddFile(@"support\logging\setupcompatinfo.etx", 61_440)
        .AddFile(@"sources\boot.wim", 575_102_976)
        .AddFile(@"sources\install.wim", 5_583_457_484)
        .AddFile(@"sources\lang.ini", 160)
        .AddFile(@"sources\setup.exe", 366_520)
        .AddFile(@"sources\fr-fr\setup.exe.mui", 34_304)
        .AddFile(@"sources\sxs\microsoft-windows-netfx3-ondemand-package.cab", 73_892_160);

    private static void AddFiles(FakeImageInventory inventory)
    {
        inventory
            .AddFolder("Documents and Settings", isLink: true)
            .AddFolder("PerfLogs")
            .AddFile(@"Program Files\Common Files\microsoft shared\ink\TabTip.exe", 319_488)
            .AddFile(@"Program Files\Internet Explorer\iexplore.exe", 851_968)
            .AddFile(@"Program Files\Windows Defender\MsMpEng.exe", 133_592)
            .AddFile(@"Program Files\Windows Defender\MpCmdRun.exe", 1_646_592)
            .AddFile(@"Program Files\Windows Media Player\wmplayer.exe", 167_936)
            .AddFile(@"Program Files (x86)\Microsoft\Edge\Application\msedge.exe", 4_210_728)
            .AddFile(@"Program Files (x86)\Microsoft\EdgeUpdate\MicrosoftEdgeUpdate.exe", 209_952)
            .AddFile(@"Program Files (x86)\Microsoft\EdgeWebView\Application\msedgewebview2.exe", 3_735_592)
            .AddFile(@"ProgramData\Microsoft\Windows\Start Menu\Programs\Microsoft Edge.lnk", 2_312)
            .AddFolder(@"Users\All Users", isLink: true)
            .AddFile(@"Users\Default\NTUSER.DAT", 786_432)
            .AddFile(@"Users\Public\Desktop\Microsoft Edge.lnk", 2_288)
            .AddFile(@"Windows\explorer.exe", 2_756_608)
            .AddFile(@"Windows\Fonts\segoeui.ttf", 956_992)
            .AddFile(@"Windows\Media\Alarm01.wav", 1_152_044)
            .AddFile(@"Windows\System32\config\SOFTWARE", 71_303_168)
            .AddFile(@"Windows\System32\config\SYSTEM", 13_107_200)
            .AddFile(@"Windows\System32\drivers\etc\hosts", 824)
            .AddFile(@"Windows\System32\OneDriveSetup.exe", 62_410_752)
            .AddFile(@"Windows\System32\Recovery\Winre.wim", 621_805_568)
            .AddFile(@"Windows\System32\shell32.dll", 7_716_864)
            .AddFile(@"Windows\Web\Screen\img100.jpg", 1_231_872)
            .AddFile(@"Windows\Web\Wallpaper\Windows\img0.jpg", 1_504_256)
            .AddFolder("Windows\\WinSxS");
    }

    private static void AddRegistry(FakeImageInventory inventory)
    {
        const string windows = @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion";
        inventory
            .AddKey(@"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion", Text("ProductName", "Windows 10 Pro"), Text("EditionID", "Professional"), Text("CurrentBuild", "26100"), Number("UBR", 1742))
            .AddKey(windows, Expandable("ProgramFilesDir", @"%SystemDrive%\Program Files"), Text("DevicePath", @"%SystemRoot%\inf"))
            .AddKey(windows + @"\Explorer", Text(null, string.Empty), Number("GlobalAssocChangedCounter", 32))
            .AddKey(windows + @"\Policies\System", Number("EnableLUA", 1), Number("ConsentPromptBehaviorAdmin", 5))
            .AddKey(windows + @"\Run", Expandable("SecurityHealth", @"%windir%\system32\SecurityHealthSystray.exe"))
            .AddKey(@"HKLM\SOFTWARE\Policies\Microsoft\Windows")
            .AddKey(@"HKLM\SYSTEM\CurrentControlSet\Control\Terminal Server", Number("fDenyTSConnections", 1))
            .AddKey(@"HKLM\SYSTEM\CurrentControlSet\Services\DiagTrack", Number("Start", 2), Expandable("ImagePath", @"%SystemRoot%\System32\svchost.exe -k utcsvc -p"))
            .AddKey(@"HKCU\Control Panel\Desktop", Text("WallPaper", @"C:\Windows\web\wallpaper\Windows\img0.jpg"), Text("MenuShowDelay", "400"))
            .AddKey(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", Number("HideFileExt", 1), Number("Hidden", 2))
            .AddKey(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Run", Text("OneDriveSetup", @"C:\Windows\System32\OneDriveSetup.exe /thfirstsetup"));
    }

    private static ImageServiceInfo Service(string name, string? displayName, ServiceStartMode mode, bool perUser = false) => new(name)
    {
        DisplayName = displayName,
        StartMode = mode,
        IsPerUser = perUser,
        ImagePath = $@"%SystemRoot%\System32\svchost.exe -k {name}",
    };

    private static ImageTaskInfo Task(string path, string action, bool enabled = true) => new(path)
    {
        Enabled = enabled,
        Action = action,
        Author = "Microsoft Corporation",
    };

    private static ImageSystemAppInfo SystemApp(string folder, string? displayName, string version, long size)
    {
        var separator = folder.LastIndexOf('_');
        return new ImageSystemAppInfo(folder)
        {
            PackageFullName = $"{folder[..separator]}_{version}_neutral_neutral_{folder[(separator + 1)..]}",
            DisplayName = displayName,
            Version = version,
            SizeBytes = size,
        };
    }

    private static ImageCbsPackageInfo Package(string identity, bool hidden = false, bool permanent = false) => new(identity)
    {
        State = 112,
        IsHidden = hidden,
        IsPermanent = permanent,
        InstalledAt = new DateTimeOffset(2024, 9, 6, 5, 12, 0, TimeSpan.Zero),
    };

    private static ImageDriverInfo Driver(string inf, string className, string provider, string version, long size, string? published = null) => new(inf)
    {
        PublishedName = published,
        ClassName = className,
        Provider = provider,
        Version = version,
        Date = new DateOnly(2024, 7, 10),
        Architecture = "amd64",
        SizeBytes = size,
    };

    private static OfflineRegistryValue Text(string? name, string data) => new(name, RegistryValueType.String, data);

    private static OfflineRegistryValue Expandable(string name, string data) => new(name, RegistryValueType.ExpandString, data);

    private static OfflineRegistryValue Number(string name, uint data) => new(name, RegistryValueType.DWord, data.ToString(System.Globalization.CultureInfo.InvariantCulture));
}
