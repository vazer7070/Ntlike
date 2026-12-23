using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Ntlike.Core.Linux.Media;

namespace Ntlike.App.Services.Linux;

/// <summary>Lecture du contenu d'un support, remplaçable dans les tests : <see cref="LinuxMediaContents.Read"/>.</summary>
public delegate IReadOnlyList<LinuxMediaEntry> LinuxMediaRead(string path, CancellationToken cancellationToken);

/// <summary>Page « Support » d'une image Linux.</summary>
[AppServiceModule]
public static class LinuxMediaServices
{
    public static void Register(IServiceCollection services) => services.TryAddSingleton<LinuxMediaRead>(LinuxMediaContents.Read);
}
