using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Ntlike.App.Services.Downloads;
using Ntlike.App.ViewModels.Integrate;
using Ntlike.Core.Downloads;
using Ntlike.Core.Execution;
using Ntlike.Core.Languages;
using Ntlike.Core.Languages.Files;
using Ntlike.Core.Planning;

namespace Ntlike.App.Services.Integrate;

/// <summary>Services des langues et des fonctionnalités à la demande.</summary>
[AppServiceModule]
public static class LanguageServices
{
    public static void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(sp => new LanguageFileStore(sp.GetRequiredService<FileDownloader>(), sp.GetRequiredService<IProcessRunner>(), sp.GetService<IToolLocator>()));
        services.TryAddSingleton<ILanguageFileResolver, LanguageFileResolver>();
        services.TryAddSingleton(_ => new LanguageSourceMemory(LanguageSourceMemory.DefaultFile));
        services.TryAddTransient<LanguageFilesViewModel>();
    }
}

/// <summary>Téléchargement d'un support de Microsoft : gardé seulement si ses fichiers sont signés.</summary>
public sealed class LanguageFileDownload(LanguageFileStore store, LanguageMedia media, string path, Action completed) : DownloadJob
{
    public LanguageMedia Media { get; } = media ?? throw new ArgumentNullException(nameof(media));

    public override string Key => "langues|" + Media.Address;

    public override string Title => Media.Name;

    public override Task RunAsync(IProgress<DownloadProgress> progress, CancellationToken cancellationToken) => store.ReceiveAsync(Media, path, progress, cancellationToken);

    public override void Discard() => LanguageFileStore.Discard(path);

    public override void Complete() => completed();
}
