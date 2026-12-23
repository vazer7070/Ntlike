using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Ntlike.App.ViewModels.Linux.Source;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;

namespace Ntlike.App.Services.Linux;

/// <summary>Système Linux des constructions : WSL 2 sous Windows, cette machine ailleurs.</summary>
[AppServiceModule]
public static class LinuxServices
{
    public static void Register(IServiceCollection services)
    {
        services.AddSingleton<ILinuxHost>(_ => OperatingSystem.IsWindows() ? new WslLinuxHost() : new LocalLinuxHost());
        services.AddSingleton<LinuxSessions>();
        services.TryAddSingleton<LinuxImageRead>(LinuxImageProbe.Read);
        services.AddSingleton<LinuxSource>();
        services.AddSingleton<LinuxImageChoicesViewModel>();
        services.AddSingleton<LinuxTargetPickerViewModel>();
        services.AddSingleton<ILinuxRootReader, LinuxRootReader>();
        services.AddSingleton<LinuxContents>();
    }
}
