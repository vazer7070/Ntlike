using Ntlike.App.Services;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.Core.Imaging;

namespace Ntlike.Gui.Tests.Infrastructure;

/// <summary>Support Windows 11 24H2 fictif mais réaliste (trois éditions, contenu de l'image montée) pour remplir les pages.</summary>
internal static class SampleImage
{
    public const string MediaRoot = @"C:\NTLike\Media\Win11_24H2_French_x64";

    public const string InstallImage = MediaRoot + @"\sources\install.wim";

    public const string MountDirectory = @"C:\NTLike\Mount\Browse";

    private const string Publisher = "8wekyb3d8bbwe";

    public static IReadOnlyList<WimImageInfo> Editions() =>
    [
        Edition(1, "Windows 11 Famille", "Core", 16_938_210_231),
        Edition(5, "Windows 11 Entreprise", "Enterprise", 17_301_554_102),
        Edition(6, "Windows 11 Professionnel", "Professional", 17_224_081_950),
    ];

    /// <summary>DISM simulé : informations du support et contenu de l'édition montée.</summary>
    public static FakeDismService CreateDism()
    {
        var dism = new FakeDismService();
        dism.Images[InstallImage] = [.. Editions()];
        dism.Images[MediaRoot + @"\sources\boot.wim"] = [BootImage(1, "Microsoft Windows PE (amd64)"), BootImage(2, "Microsoft Windows Setup (amd64)")];
        dism.Appx.AddRange(
        [
            Appx("Clipchamp.Clipchamp", "3.0.10220.0", "yxz26nhyzhsrt"), Appx("Microsoft.BingNews", "4.1.24002.0"),
            Appx("Microsoft.BingWeather", "4.53.52892.0"), Appx("Microsoft.Copilot", "1.24112.123.0"),
            Appx("Microsoft.DesktopAppInstaller", "2024.112.2235.0"), Appx("Microsoft.GamingApp", "2024.311.2341.0"),
            Appx("Microsoft.GetHelp", "10.2302.10601.0"), Appx("Microsoft.MicrosoftSolitaireCollection", "4.19.3190.0"),
            Appx("Microsoft.MicrosoftStickyNotes", "4.6.2.0"), Appx("Microsoft.OutlookForWindows", "1.0.0.0"),
            Appx("Microsoft.Paint", "11.2302.20.0"), Appx("Microsoft.PowerAutomateDesktop", "11.2401.28.0"),
            Appx("Microsoft.StorePurchaseApp", "22312.1400.6.0"), Appx("Microsoft.Todos", "2.104.62421.0"),
            Appx("Microsoft.VCLibs.140.00", "14.0.33519.0"), Appx("Microsoft.WindowsStore", "22401.1400.6.0"),
            Appx("Microsoft.WindowsTerminal", "3001.20.10971.0"), Appx("Microsoft.XboxGamingOverlay", "2.624.1111.0"),
            Appx("Microsoft.YourPhone", "1.24012.105.0"), Appx("MSTeams", "1.0.0.0"),
            Appx("Contoso.PosteDeTravail", "2.4.0.0", "h8k2v0r9zq1mc"),
        ]);
        dism.Capabilities.AddRange(
        [
            Capability("App.StepsRecorder~~~~0.0.1.0", InstallState.Installed), Capability("Browser.InternetExplorer~~~~0.0.11.0", InstallState.Installed),
            Capability("Hello.Face.20134~~~~0.0.1.0", InstallState.Installed), Capability("Language.Basic~~~fr-FR~0.0.1.0", InstallState.Installed),
            Capability("Language.Handwriting~~~fr-FR~0.0.1.0", InstallState.Installed), Capability("Language.OCR~~~fr-FR~0.0.1.0", InstallState.Installed),
            Capability("Language.Speech~~~fr-FR~0.0.1.0", InstallState.Installed), Capability("Media.WindowsMediaPlayer~~~~0.0.12.0", InstallState.Installed),
            Capability("OpenSSH.Client~~~~0.0.1.0", InstallState.Installed), Capability("OpenSSH.Server~~~~0.0.1.0", InstallState.NotPresent),
            Capability("Rsat.ActiveDirectory.DS-LDS.Tools~~~~0.0.1.0", InstallState.NotPresent), Capability("Rsat.GroupPolicy.Management.Tools~~~~0.0.1.0", InstallState.NotPresent),
        ]);
        dism.Features.AddRange(
        [
            Feature("NetFx3", FeatureState.DisabledWithPayloadRemoved), Feature("Microsoft-Hyper-V-All", FeatureState.Disabled),
            Feature("Microsoft-Windows-Subsystem-Linux", FeatureState.Disabled), Feature("Printing-PrintToPDFServices-Features", FeatureState.Enabled),
            Feature("SMB1Protocol", FeatureState.Disabled), Feature("TelnetClient", FeatureState.Disabled),
            Feature("VirtualMachinePlatform", FeatureState.Disabled), Feature("Printing-XPSServices-Features", FeatureState.Disabled),
            Feature("WindowsMediaPlayer", FeatureState.Enabled), Feature("Contoso-Fonctionnalite-Inconnue", FeatureState.Enabled),
        ]);
        dism.Packages.AddRange(
        [
            Package("Microsoft-Windows-Client-LanguagePack-Package~31bf3856ad364e35~amd64~fr-FR~10.0.26100.1742", "Language Pack"),
            Package("Microsoft-Windows-FodMetadata-Package~31bf3856ad364e35~amd64~~10.0.26100.1", "Feature Pack"),
            Package("Microsoft-Windows-Foundation-Package~31bf3856ad364e35~amd64~~10.0.26100.1", "Foundation"),
            Package("Microsoft-Windows-Hello-Face-Package~31bf3856ad364e35~amd64~~10.0.26100.1742", "OnDemand Pack"),
            Package("Package_for_DotNetRollup_481~31bf3856ad364e35~amd64~~10.0.9277.3", "Update"),
            Package("Package_for_RollupFix~31bf3856ad364e35~amd64~~26100.1742.1.10", "Security Update"),
        ]);
        dism.Drivers.AddRange(
        [
            Driver("oem0.inf", "iastorvd.inf", "SCSIAdapter", "Intel Corporation", "18.6.1.1016", bootCritical: true),
            Driver("oem1.inf", "netwtw10.inf", "Net", "Intel Corporation", "23.30.0.6", bootCritical: false),
            Driver("oem2.inf", "hpdskflt.inf", "System", "HP", "7.0.3.1", bootCritical: false),
        ]);
        return dism;
    }

    /// <summary>Renseigne la source, les éditions et l'image montée comme le ferait la page « Source ».</summary>
    public static void Mount(TestHost host, FakeDismService dism)
    {
        var session = host.Session;
        var edition = Editions()[^1];
        session.SourcePath = MediaRoot;
        session.MediaRoot = MediaRoot;
        session.InstallImagePath = InstallImage;
        session.Editions.Clear();
        foreach (var info in Editions())
        {
            session.Editions.Add(info);
        }

        session.SelectedEdition = session.Editions[^1];
        dism.Mounted.Add(new MountedImageInfo { ImageFile = InstallImage, Index = edition.Index, MountDir = MountDirectory, Status = "Ok" });
        session.Mounted = new MountedImageState(InstallImage, edition.Index, MountDirectory, ReadOnly: true, edition);
    }

    public static FakeFileSystem CreateFiles() => new FakeFileSystem()
        .AddFile(InstallImage)
        .AddFile(MediaRoot + @"\sources\boot.wim")
        .AddFile(MediaRoot + @"\sources\setup.exe")
        .AddFile(MountDirectory + @"\Windows\System32\config\SOFTWARE")
        .AddFile(MountDirectory + @"\Windows\System32\config\SYSTEM");

    private static WimImageInfo Edition(int index, string name, string editionId, long size) => new()
    {
        Index = index,
        Name = name,
        Description = name,
        SizeBytes = size,
        Architecture = ImageArchitecture.Amd64,
        Version = "10.0.26100",
        Build = 26100,
        ServicePackBuild = 1742,
        EditionId = editionId,
        InstallationType = "Client",
        ProductType = "WinNT",
        ProductSuite = "Terminal Server",
        SystemRoot = "WINDOWS",
        Languages = ["fr-FR"],
        DefaultLanguage = "fr-FR",
        Created = new DateTime(2024, 9, 6, 4, 30, 0),
        Modified = new DateTime(2024, 9, 6, 5, 12, 0),
        HasDetails = true,
    };

    private static WimImageInfo BootImage(int index, string name) => new()
    {
        Index = index,
        Name = name,
        Description = name,
        SizeBytes = 1_872_450_000,
        Architecture = ImageArchitecture.Amd64,
        Version = "10.0.26100",
        Build = 26100,
        InstallationType = "WindowsPE",
        EditionId = "WindowsPE",
        Languages = ["fr-FR"],
        DefaultLanguage = "fr-FR",
        HasDetails = true,
    };

    private static AppxPackageInfo Appx(string name, string version, string publisher = Publisher) => new()
    {
        DisplayName = name,
        Version = version,
        Architecture = "neutral",
        ResourceId = "~",
        PackageName = $"{name}_{version}_neutral_~_{publisher}",
        Regions = "all",
    };

    private static CapabilityInfo Capability(string name, InstallState state) => new() { Name = name, State = state, RawState = state.ToString() };

    private static FeatureInfo Feature(string name, FeatureState state) => new() { Name = name, State = state, RawState = state.ToString() };

    private static PackageInfo Package(string identity, string releaseType) => new()
    {
        Identity = identity,
        State = InstallState.Installed,
        RawState = "Installed",
        ReleaseType = releaseType,
        InstallTime = "06/09/2024 05:12",
    };

    private static DriverInfo Driver(string published, string original, string className, string provider, string version, bool bootCritical) => new()
    {
        PublishedName = published,
        OriginalFileName = original,
        ClassName = className,
        ProviderName = provider,
        Version = version,
        Date = "10/07/2024",
        BootCritical = bootCritical,
    };
}
