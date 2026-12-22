using Ntlike.App.Services;
using Ntlike.Core.Imaging;

namespace Ntlike.App.Tests.ViewModels.Registry;

/// <summary>Éditions et états de session utilisés par les tests des pages « Réglages », « Services », « Registre » et « Paramètres système ».</summary>
internal static class RegistryTestData
{
    public static WimImageInfo Windows11Pro(int build = 26100) => new()
    {
        Index = 1,
        Name = "Windows 11 Professionnel",
        Build = build,
        EditionId = "Professional",
        InstallationType = "Client",
        Architecture = ImageArchitecture.Amd64,
        Languages = ["fr-FR"],
        HasDetails = true,
    };

    public static WimImageInfo Windows11Enterprise(int build = 26100) => new()
    {
        Index = 3,
        Name = "Windows 11 Entreprise",
        Build = build,
        EditionId = "Enterprise",
        InstallationType = "Client",
        HasDetails = true,
    };

    public static WimImageInfo WindowsServer2022() => new()
    {
        Index = 2,
        Name = "Windows Server 2022 Standard",
        Build = 20348,
        EditionId = "ServerStandard",
        InstallationType = "Server",
        HasDetails = true,
    };

    public static MountedImageState Mounted(WimImageInfo info) =>
        new(@"C:\NTLike\Media\sources\install.wim", info.Index, @"C:\NTLike\Mount\Browse", ReadOnly: true, info);
}
