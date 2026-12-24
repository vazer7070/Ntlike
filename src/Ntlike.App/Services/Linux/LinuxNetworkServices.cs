using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Ntlike.App.Services.Linux;

/// <summary>Services des pages « Réseau et sécurité », « Domaine » et « Logiciels » d'une image Linux.</summary>
[AppServiceModule]
public static class LinuxNetworkServices
{
    public static void Register(IServiceCollection services)
    {
        services.TryAddSingleton<LinuxSectionChecker>();
        services.TryAddSingleton<ILdapProbe, LdapProbe>();
        services.TryAddSingleton<IServerPageReader, ServerPageReader>();
        services.TryAddSingleton<LinuxDirectoryTester>();
    }
}
