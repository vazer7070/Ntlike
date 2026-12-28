using Ntlike.Core.Linux.Boot;
using Ntlike.Core.Linux.Desktop;
using Ntlike.Core.Linux.Devices;
using Ntlike.Core.Linux.Domain;
using Ntlike.Core.Linux.Files;
using Ntlike.Core.Linux.FirstBoot;
using Ntlike.Core.Linux.Identity;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Install;
using Ntlike.Core.Linux.Kernel;
using Ntlike.Core.Linux.Media;
using Ntlike.Core.Linux.Network;
using Ntlike.Core.Linux.Output;
using Ntlike.Core.Linux.Packages;
using Ntlike.Core.Linux.Registration;
using Ntlike.Core.Linux.Scripts;
using Ntlike.Core.Linux.Security;
using Ntlike.Core.Linux.Services;
using Ntlike.Core.Linux.Settings;
using Ntlike.Core.Linux.Software;

namespace Ntlike.Core.Linux;

/// <summary>Modules Linux. L'ordre départage les étapes d'un même <see cref="Planning.LinuxStage"/> ; il est aussi celui du résumé.</summary>
public static class LinuxModules
{
    public static IReadOnlyList<LinuxModule> All { get; } =
    [
        new LinuxImageModule(),
        new LinuxRegistrationModule(),
        new LinuxRepositoryModule(),
        new LinuxPackageModule(),
        new LinuxSnapModule(),
        new LinuxFlatpakModule(),
        new LinuxKernelModule(),
        new LinuxIdentityModule(),
        new LinuxSettingModule(),
        new LinuxServiceModule(),
        new LinuxNetworkModule(),
        new LinuxSecurityModule(),
        new LinuxBootModule(),
        new LinuxDesktopModule(),
        new LinuxFileModule(),
        new LinuxDomainModule(),
        new LinuxPrinterModule(),
        new LinuxShareModule(),
        new LinuxSoftwareModule(),
        new LinuxScriptModule(),
        new LinuxFirstBootModule(),
        new LinuxInstallModule(),
        new LinuxMediaModule(),
        new LinuxOutputModule(),
    ];

    /// <summary>« 3 paquets retirés », ou rien si le nombre est nul.</summary>
    internal static IEnumerable<string> Count(int count, string singular, string plural) =>
        count == 0 ? [] : [count == 1 ? "1 " + singular : $"{count} {plural}"];
}
