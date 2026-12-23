using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Hosts.Wsl;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Security;

namespace Ntlike.App.Services.Linux;

/// <summary>Système Linux des constructions : WSL 2 sous Windows, cette machine ailleurs.</summary>
[AppServiceModule]
public static class LinuxServices
{
    public static void Register(IServiceCollection services)
    {
        services.TryAddSingleton<IWslMachine, NoWslMachine>();
        services.AddSingleton(provider =>
        {
            var resolver = UiSecretResolver.Create(provider.GetServices<ISecretProtector>(), provider.GetRequiredService<IDialogService>());
            return new LinuxHostSelector(provider.GetRequiredService<IWslMachine>(), resolver, () => provider.GetRequiredService<AppSettings>().Linux)
            {
                SecretRefused = () => (resolver as IPromptedSecretCache)?.Forget(),
            };
        });
        services.AddSingleton<ILinuxHost>(provider => provider.GetRequiredService<LinuxHostSelector>());
        services.AddSingleton<ILinuxHostManager, LinuxHostManager>();
        services.AddSingleton<LinuxSessions>();
        services.AddSingleton<LinuxSource>();
        services.AddSingleton<ILinuxRootReader, LinuxRootReader>();
        services.AddSingleton<LinuxContents>();
    }
}
