using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Ntlike.App.ViewModels.Linux;
using Ntlike.App.ViewModels.Linux.Install;
using Ntlike.App.ViewModels.Linux.Source;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Hosts.Wsl;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Packages;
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
            var dispatcher = provider.GetRequiredService<IUiDispatcher>();
            return new LinuxHostSelector(provider.GetRequiredService<IWslMachine>(), new DispatchedSecretResolver(resolver, dispatcher), () => provider.GetRequiredService<AppSettings>().Linux)
            {
                SecretRefused = () => (resolver as IPromptedSecretCache)?.Forget(),
            };
        });
        services.AddSingleton<ILinuxHost>(provider => provider.GetRequiredService<LinuxHostSelector>());
        services.AddSingleton<ILinuxHostManager, LinuxHostManager>();
        services.AddSingleton<ILinuxHostKeyReader, LinuxHostKeyReader>();
        services.AddTransient<LinuxHostViewModel>();
        services.AddSingleton<LinuxSessions>();
        services.TryAddSingleton<LinuxImageRead>(LinuxImageProbe.Read);
        services.AddSingleton<LinuxSource>();
        services.AddSingleton<LinuxImageChoicesViewModel>();
        services.AddSingleton<LinuxTargetPickerViewModel>();
        services.AddSingleton<ILinuxRootReader, LinuxRootReader>();
        services.AddSingleton<LinuxContents>();
        services.AddSingleton<LinuxFileExtractor>();
        services.AddSingleton<LinuxPackageChoices>();
        services.TryAddSingleton(_ => new LinuxPackageIndexStore(LinuxPackageIndexStore.DefaultFolder));
        services.AddSingleton<LinuxPackageIndexReader>();
        services.AddSingleton(provider => new LinuxAvailablePackages(
            provider.GetRequiredService<ProjectSession>(),
            provider.GetRequiredService<LinuxPackageIndexReader>(),
            provider.GetRequiredService<BuildService>(),
            new DispatchedSecretResolver(provider.GetRequiredService<ISecretResolver>(), provider.GetRequiredService<IUiDispatcher>()),
            provider.GetRequiredService<BusyService>(),
            provider.GetRequiredService<ActivityLog>(),
            provider.GetRequiredService<IUiDispatcher>()));
        services.AddSingleton<LinuxAnswerService>();
        services.AddTransient<LinuxAnswerPreviewViewModel>();
    }
}

/// <summary>
/// Saisie d'un mot de passe sur le fil de l'interface : la liaison SSH s'ouvre sur un autre, au milieu d'une lecture ou d'une
/// construction.
/// </summary>
internal sealed class DispatchedSecretResolver(ISecretResolver resolver, IUiDispatcher dispatcher) : ISecretResolver
{
    public string? Resolve(SecretValue? secret, string purpose)
    {
        if (secret is not { Storage: SecretStorage.Prompt } || dispatcher.CheckAccess())
        {
            return resolver.Resolve(secret, purpose);
        }

        string? answer = null;
        dispatcher.InvokeAsync(() => answer = resolver.Resolve(secret, purpose)).GetAwaiter().GetResult();
        return answer;
    }
}
