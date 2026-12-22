using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Ntlike.App.Services.PostSetup;

/// <summary>Lecture d'un fichier de l'ordinateur sans le charger en entier (installateurs de plusieurs gigaoctets).</summary>
public interface ILocalFiles
{
    /// <summary>Flux en lecture, avec positionnement.</summary>
    /// <exception cref="IOException">Fichier absent ou illisible.</exception>
    /// <exception cref="UnauthorizedAccessException">Accès refusé.</exception>
    Stream OpenRead(string path);
}

/// <summary>Fichiers du disque.</summary>
public sealed class PhysicalLocalFiles : ILocalFiles
{
    public Stream OpenRead(string path) =>
        new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, FileOptions.Asynchronous);
}

/// <summary>Services des pages « Logiciels », « Post-installation » et « Commandes ».</summary>
[AppServiceModule]
public static class PostSetupServices
{
    public static void Register(IServiceCollection services)
    {
        services.TryAddSingleton<ILocalFiles, PhysicalLocalFiles>();
        services.TryAddSingleton<InstallerAnalyzer>();
        services.TryAddSingleton<PostSetupChecker>();
        services.TryAddSingleton<GeneratedFilesService>();
        services.TryAddSingleton<CommandTester>();
    }
}
