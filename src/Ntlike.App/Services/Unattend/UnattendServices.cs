using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Ntlike.App.Services.Unattend;

/// <summary>Services des pages « Fichier de réponses » et « Domaine ».</summary>
[AppServiceModule]
public static class UnattendServices
{
    public static void Register(IServiceCollection services)
    {
        services.TryAddSingleton<UnattendChecker>();
        services.TryAddSingleton<AnswerFileService>();
        services.TryAddSingleton<SecretStore>();
        services.TryAddSingleton<ISrvLookup, SrvLookup>();
        services.TryAddSingleton<ITcpProbe, TcpProbe>();
        services.TryAddSingleton<DomainControllerTester>();
        services.TryAddSingleton<OfflineJoinService>();
    }
}
