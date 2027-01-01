using Ntlike.Core.Deployment.Disks;
using Ntlike.Core.Imaging;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.Core.Tests.Import;

/// <summary>Réglages tirés au hasard (graine fixe) : une ligne par propriété des sections <c>unattend</c> et <c>domain</c>.</summary>
internal static class AnswerFileSamples
{
    private static readonly string[] Names = ["Poste Équipe", "A & B <C>", "Contoso", "été \"37\"", "O'Neil"];
    private static readonly string[] Languages = ["fr-FR", "en-US", "de-DE", "ja-JP", "pt-BR"];
    private static readonly string[] Lines =
    [
        "cmd.exe /c echo a & echo b", "powershell.exe -NoProfile -Command \"Get-Date\"", "reg.exe add \"HKLM\\SOFTWARE\\X\" /v Y /t REG_DWORD /d 1 /f",
        "X:\\tools\\a.cmd <1> 'é'", "cmd.exe /c echo a & echo b", "msiexec /i \"D:\\Été\\a b.msi\" /qn",
    ];

    /// <summary>Une ligne par propriété : un test vérifie qu'aucune ne manque.</summary>
    public static IReadOnlyDictionary<string, Action<UnattendOptions, Random>> Unattend { get; } = new Dictionary<string, Action<UnattendOptions, Random>>
    {
        [nameof(UnattendOptions.Enabled)] = (o, _) => o.Enabled = true,
        [nameof(UnattendOptions.Architecture)] = (o, r) => o.Architecture = Pick<ImageArchitecture?>(r, null, ImageArchitecture.X86, ImageArchitecture.Arm64),
        [nameof(UnattendOptions.UILanguage)] = (o, r) => o.UILanguage = Pick(r, Languages),
        [nameof(UnattendOptions.InputLocale)] = (o, r) => o.InputLocale = Pick(r, "040c:0000040c", "0409:00000409", "040c:0000040c;0409:00000409", "fr-FR"),
        [nameof(UnattendOptions.SystemLocale)] = (o, r) => o.SystemLocale = Pick(r, Languages),
        [nameof(UnattendOptions.UserLocale)] = (o, r) => o.UserLocale = Pick(r, [.. Languages, string.Empty]),
        [nameof(UnattendOptions.TimeZone)] = (o, r) => o.TimeZone = Pick(r, "Romance Standard Time", "UTC", "Tokyo Standard Time", string.Empty),
        [nameof(UnattendOptions.AcceptEula)] = (o, r) => o.AcceptEula = Flip(r),
        [nameof(UnattendOptions.ProductKey)] = (o, r) => o.ProductKey = Pick(r, null, "VK7JG-NPHTM-C97JM-9MPGT-3V66T", "NPPR9-FWDCX-D2C8J-H872K-2YT43", "ABCDE-FGHJK-MNPQR-TVWXY-23467"),
        [nameof(UnattendOptions.EditionIndex)] = (o, r) => o.EditionIndex = Pick<int?>(r, null, 1, 6),
        [nameof(UnattendOptions.EditionName)] = (o, r) => o.EditionName = o.EditionIndex is null ? Pick(r, null, "Windows 11 Pro", "Windows 11 Éducation") : null,
        [nameof(UnattendOptions.AutoProductKey)] = (o, r) => o.AutoProductKey = Flip(r),
        [nameof(UnattendOptions.DiskLayout)] = (o, r) => o.DiskLayout = r.GetItems(Enum.GetValues<DiskLayoutKind>(), 1)[0],
        [nameof(UnattendOptions.DiskId)] = (o, r) => o.DiskId = r.Next(3),
        [nameof(UnattendOptions.TargetDisk)] = (o, r) => o.TargetDisk = Flip(r)
            ? new TargetDiskOptions()
            : new TargetDiskOptions
            {
                Choice = r.GetItems(Enum.GetValues<TargetDiskChoice>(), 1)[0],
                Models = Pick(r, new List<string>(), ["SAMSUNG*", "ÉTÉ \"2\""], ["WD"]),
                SerialNumbers = Pick(r, new List<string>(), ["S1?3"]),
                MinSizeGb = Pick<int?>(r, null, 120),
                MaxSizeGb = Pick<int?>(r, null, 2000),
                AllowUsb = Flip(r),
                UsedDisk = r.GetItems(Enum.GetValues<UsedDiskAction>(), 1)[0],
                KeepOtherPartitions = Flip(r),
            },
        [nameof(UnattendOptions.WipeDisk)] = (o, r) => o.WipeDisk = Flip(r),
        [nameof(UnattendOptions.EfiPartitionSizeMb)] = (o, r) => o.EfiPartitionSizeMb = Pick(r, 100, 300, 512),
        [nameof(UnattendOptions.RecoveryPartitionSizeMb)] = (o, r) => o.RecoveryPartitionSizeMb = Pick(r, 499, 1024, 2048),
        [nameof(UnattendOptions.SystemPartitionSizeMb)] = (o, r) => o.SystemPartitionSizeMb = Pick(r, 100, 500),
        [nameof(UnattendOptions.BypassHardwareRequirements)] = (o, r) => o.BypassHardwareRequirements = Flip(r),
        [nameof(UnattendOptions.DisableDynamicUpdate)] = (o, r) => o.DisableDynamicUpdate = Flip(r),
        [nameof(UnattendOptions.WinPEDriverPaths)] = (o, r) => o.WinPEDriverPaths = Pick(r, new List<string>(), [@"D:\Drivers", @"\\srv\pilotes été"], [@"E:\a & b"]),
        [nameof(UnattendOptions.ComputerNameMode)] = (o, r) => o.ComputerNameMode = r.GetItems(Enum.GetValues<ComputerNameMode>(), 1)[0],
        [nameof(UnattendOptions.ComputerName)] = (o, r) => o.ComputerName = o.ComputerNameMode switch { ComputerNameMode.Fixed => "PC-" + r.Next(100), ComputerNameMode.Pattern => "PC-{SERIAL:8}", _ => null },
        [nameof(UnattendOptions.ComputerNameAddress)] = (o, r) => o.ComputerNameAddress = r.GetItems(Enum.GetValues<ComputerNameAddress>(), 1)[0],
        [nameof(UnattendOptions.ComputerNameIgnoredAddresses)] = (o, r) => o.ComputerNameIgnoredAddresses = Flip(r) ? ["00:50:B6"] : [],
        [nameof(UnattendOptions.ComputerNameFallback)] = (o, r) => o.ComputerNameFallback = r.GetItems(Enum.GetValues<ComputerNameFallback>(), 1)[0],
        [nameof(UnattendOptions.RegisteredOwner)] = (o, r) => o.RegisteredOwner = Pick(r, [null, .. Names]),
        [nameof(UnattendOptions.RegisteredOrganization)] = (o, r) => o.RegisteredOrganization = Pick(r, [null, .. Names]),
        [nameof(UnattendOptions.CopyProfile)] = (o, r) => o.CopyProfile = Flip(r),
        [nameof(UnattendOptions.EnableRemoteDesktop)] = (o, r) => o.EnableRemoteDesktop = Flip(r),
        [nameof(UnattendOptions.RemoteDesktopRequireNla)] = (o, r) => o.RemoteDesktopRequireNla = Flip(r),
        [nameof(UnattendOptions.DisableUac)] = (o, r) => o.DisableUac = Flip(r),
        [nameof(UnattendOptions.SkipAutoActivation)] = (o, r) => o.SkipAutoActivation = Flip(r),
        [nameof(UnattendOptions.DisableCeip)] = (o, r) => o.DisableCeip = Flip(r),
        [nameof(UnattendOptions.PersistAllDeviceInstalls)] = (o, r) => o.PersistAllDeviceInstalls = Flip(r),
        [nameof(UnattendOptions.DoNotCleanUpNonPresentDevices)] = (o, r) => o.DoNotCleanUpNonPresentDevices = Flip(r),
        [nameof(UnattendOptions.SkipRearm)] = (o, r) => o.SkipRearm = Flip(r),
        [nameof(UnattendOptions.HideEulaPage)] = (o, r) => o.HideEulaPage = Flip(r),
        [nameof(UnattendOptions.HideOemRegistration)] = (o, r) => o.HideOemRegistration = Flip(r),
        [nameof(UnattendOptions.HideOnlineAccountScreens)] = (o, r) => o.HideOnlineAccountScreens = Flip(r),
        [nameof(UnattendOptions.HideWirelessSetup)] = (o, r) => o.HideWirelessSetup = Pick<bool?>(r, null, true, false),
        [nameof(UnattendOptions.HideLocalAccountScreen)] = (o, r) => o.HideLocalAccountScreen = Flip(r),
        [nameof(UnattendOptions.ProtectYourPc)] = (o, r) => o.ProtectYourPc = r.GetItems(Enum.GetValues<ProtectYourPcLevel>(), 1)[0],
        [nameof(UnattendOptions.BypassNetworkRequirement)] = (o, r) => o.BypassNetworkRequirement = Flip(r),
        [nameof(UnattendOptions.LocalAccounts)] = (o, r) => o.LocalAccounts = Enumerable.Range(0, r.Next(3)).Select(i => new LocalAccount
        {
            Name = i == 0 ? "itadmin" : "Élève 2",
            DisplayName = Pick(r, [null, .. Names]),
            Description = Pick(r, [null, .. Names]),
            Password = Secret(r),
            IsAdministrator = Flip(r),
        }).ToList(),
        [nameof(UnattendOptions.AdministratorPassword)] = (o, r) => o.AdministratorPassword = Secret(r),
        [nameof(UnattendOptions.EnableBuiltInAdministrator)] = (o, r) => o.EnableBuiltInAdministrator = Flip(r),
        [nameof(UnattendOptions.AutoLogon)] = (o, r) => o.AutoLogon = new AutoLogonOptions
        {
            Enabled = Flip(r),
            Username = Pick(r, "itadmin", "Administrator", "autre"),
            Password = Secret(r),
            LogonCount = Pick(r, 1, 2, 5, 999),
            Domain = Pick(r, null, null, "CORP"),
        },
        [nameof(UnattendOptions.WinPECommands)] = (o, r) => o.WinPECommands = Commands(r, isFirstLogon: false),
        [nameof(UnattendOptions.SpecializeCommands)] = (o, r) => o.SpecializeCommands = Commands(r, isFirstLogon: false),
        [nameof(UnattendOptions.FirstLogonCommands)] = (o, r) => o.FirstLogonCommands = Commands(r, isFirstLogon: true),
        [nameof(UnattendOptions.EmbedInImage)] = (o, r) => o.EmbedInImage = Flip(r),
        [nameof(UnattendOptions.WriteToMedia)] = (o, r) => o.WriteToMedia = Flip(r),
        [nameof(UnattendOptions.RemoveExisting)] = (_, _) => { },
        [nameof(UnattendOptions.CustomAnswerFile)] = (_, _) => { },
        [nameof(UnattendOptions.Fragments)] = (o, r) => o.Fragments = r.Next(4) > 0
            ? []
            : Pick(r, new List<UnattendFragment>[]
            {
                [new UnattendFragment { Name = "OEM", Pass = UnattendPass.Specialize, Xml = "<component name=\"Microsoft-Windows-Shell-Setup\"><OEMInformation><Manufacturer>Contoso &amp; Cie</Manufacturer></OEMInformation></component>" }],
                [new UnattendFragment { Name = "IE", Pass = UnattendPass.Specialize, Xml = "<component name=\"Microsoft-Windows-IE-InternetExplorer\" processorArchitecture=\"wow64\"><Home_Page>about:blank</Home_Page></component>" }],
                [new UnattendFragment { Name = "Audit", Pass = UnattendPass.AuditUser, Xml = "<component name=\"Microsoft-Windows-Deployment\"><Reseal><Mode>OOBE</Mode></Reseal></component>" }],
            }),
        [nameof(UnattendOptions.HidePasswords)] = (o, r) => o.HidePasswords = Flip(r),
    };

    public static IReadOnlyDictionary<string, Action<DomainJoinOptions, Random>> Domain { get; } = new Dictionary<string, Action<DomainJoinOptions, Random>>
    {
        [nameof(DomainJoinOptions.Mode)] = (d, r) => d.Mode = Pick(r, DomainJoinMode.None, DomainJoinMode.Workgroup, DomainJoinMode.Unattend, DomainJoinMode.PostSetup),
        [nameof(DomainJoinOptions.Workgroup)] = (d, r) => d.Workgroup = Pick(r, "WORKGROUP", "ATELIER"),
        [nameof(DomainJoinOptions.Domain)] = (d, _) => d.Domain = "corp.contoso.local",
        [nameof(DomainJoinOptions.OrganizationalUnit)] = (d, r) => d.OrganizationalUnit = Pick(r, null, "OU=Postes,DC=corp,DC=contoso,DC=local"),
        [nameof(DomainJoinOptions.Username)] = (d, r) => d.Username = Pick(r, "svc-join", "svc-join@corp.contoso.local"),
        [nameof(DomainJoinOptions.CredentialDomain)] = (d, r) => d.CredentialDomain = Pick(r, null, "contoso.local"),
        [nameof(DomainJoinOptions.Password)] = (d, _) => d.Password = SecretValue.FromPlain("J0in & <!>"),
        [nameof(DomainJoinOptions.UnsecureJoin)] = (d, r) => d.UnsecureJoin = Flip(r),
        [nameof(DomainJoinOptions.MachinePassword)] = (d, r) => d.MachinePassword = Secret(r),
        [nameof(DomainJoinOptions.OfflineBlobFile)] = (_, _) => { },
        [nameof(DomainJoinOptions.BlobMethod)] = (_, _) => { },
        [nameof(DomainJoinOptions.RetryCount)] = (_, _) => { },
        [nameof(DomainJoinOptions.RetryDelaySeconds)] = (_, _) => { },
        [nameof(DomainJoinOptions.RebootAfterJoin)] = (_, _) => { },
        [nameof(DomainJoinOptions.CheckExistingAccount)] = (_, _) => { },
        [nameof(DomainJoinOptions.LocalAdministrators)] = (d, r) => d.LocalAdministrators = Pick(r, new List<string>(), [@"CORP\Support", @"CORP\Équipe 2", @"AUTRE\Admins"]),
    };

    /// <summary>Réglages d'une graine ; chacun garde sa valeur par défaut une fois sur trois.</summary>
    public static (UnattendOptions Options, DomainJoinOptions Domain) Create(int seed)
    {
        var random = new Random(seed);
        var options = new UnattendOptions { Enabled = true };
        foreach (var set in Unattend.Values.Where(_ => random.Next(3) > 0))
        {
            set(options, random);
        }

        options.EditionName = options.EditionIndex is null ? options.EditionName : null;
        var domain = new DomainJoinOptions();
        foreach (var set in Domain.Values)
        {
            set(domain, random);
        }

        return (options, domain);
    }

    private static List<UnattendCommand> Commands(Random r, bool isFirstLogon) => Enumerable.Range(0, r.Next(4)).Select(_ => new UnattendCommand
    {
        CommandLine = Pick(r, Lines),
        Description = Pick(r, [null, .. Names]),
        RequiresUserInput = isFirstLogon && Flip(r),
        WillReboot = isFirstLogon ? null : Pick(r, null, "Always", "Never", "OnRequest"),
    }).ToList();

    private static SecretValue? Secret(Random r) => Pick(r, null, "P@ss", "é & <Password>", "Password") is { } text ? SecretValue.FromPlain(text) : null;

    private static bool Flip(Random r) => r.Next(2) == 0;

    private static T Pick<T>(Random r, params T[] values) => values[r.Next(values.Length)];
}
