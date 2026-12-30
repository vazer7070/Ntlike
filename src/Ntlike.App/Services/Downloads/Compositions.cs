using Ntlike.App.Services.Linux;
using Ntlike.Core.Compose;
using Ntlike.Core.Downloads;
using Ntlike.Core.Downloads.Drivers;
using Ntlike.Core.Downloads.Linux;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;
using Ntlike.Core.Languages.Files;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Packages;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Security;
using Ntlike.Core.Trials;

namespace Ntlike.App.Services.Downloads;

/// <summary>Compositions de l'espace de travail et ce qui les construit (remplaçable dans les tests).</summary>
public interface ICompositions
{
    IReadOnlyList<KeptComposition> List();

    /// <summary>Définitions qui ne se lisent plus : absentes de <see cref="List"/>, leur image n'est plus tenue à jour.</summary>
    IReadOnlyList<UnreadComposition> ListUnreadable();

    /// <summary>Garde une définition ; celle qu'elle remplace peut porter un autre nom, son image la suit.</summary>
    void Save(Composition composition, string? previousName);

    /// <summary>Oublie une composition ; son image reste sur le disque.</summary>
    void Delete(string name);

    /// <summary>Rapport de la construction de l'image gardée ; null s'il n'existe plus.</summary>
    string? ReportOf(KeptComposition kept);

    /// <summary>Ce qui a changé chez l'éditeur et ce que la construction demande ; rien n'est téléchargé.</summary>
    Task<CompositionLook> LookAsync(Composition composition, CancellationToken cancellationToken);

    Task<CompositionOutcome> BuildAsync(Composition composition, ComposeOptions options, CancellationToken cancellationToken);
}

/// <summary><see cref="Composer"/> avec les services de l'application.</summary>
internal sealed class Compositions(
    BuildService build,
    DownloadQueue queue,
    DownloadCatalogService catalogs,
    LinuxDownloadService linuxCatalogs,
    ImageDownloader downloader,
    DownloadConnection connection,
    IUpdateCatalog updates,
    IOnlineUpdateResolver onlineUpdates,
    IDriverPackResolver driverPacks,
    ILanguageFileResolver languageFiles,
    LinuxPackageIndexStore packages,
    LinuxPackageIndexReader packageReader,
    ILinuxRootReader linuxRoots,
    IFileSystem files,
    IProcessRunner processes,
    IDismService dism,
    IImageInventory inventory,
    IPlanInputs inputs,
    ITrialHost trialHost,
    TrialRunner trials,
    ISecretResolver secrets,
    IUiDispatcher dispatcher,
    IHostEnvironment host,
    IServiceProvider provider) : ICompositions
{
    public IReadOnlyList<KeptComposition> List() => Create().Store.List();

    public IReadOnlyList<UnreadComposition> ListUnreadable() => Create().Store.ListUnreadable();

    public void Save(Composition composition, string? previousName)
    {
        ArgumentNullException.ThrowIfNull(composition);
        var store = Create().Store;
        var previous = previousName is null || previousName == composition.Name ? null : store.Find(previousName);
        store.Save(composition);
        if (previous is not null && !Composition.FileNameOf(previous.Composition.Name).Equals(composition.FileName, StringComparison.OrdinalIgnoreCase))
        {
            store.Save(composition.Name, previous.State);
            store.Delete(previous.Composition.Name);
        }
    }

    public void Delete(string name) => Create().Store.Delete(name);

    public string? ReportOf(KeptComposition kept)
    {
        ArgumentNullException.ThrowIfNull(kept);
        return kept.State.BuildId is { } id && build.Journals.Read(build.Layout.Root, id)?.Report is { } report && files.FileExists(report) ? report : null;
    }

    public Task<CompositionLook> LookAsync(Composition composition, CancellationToken cancellationToken) =>
        Task.Run(() => Create().LookAsync(composition, refresh: true, cancellationToken), cancellationToken);

    /// <summary>Les mots de passe à saisir sont demandés sur le fil de l'interface.</summary>
    public Task<CompositionOutcome> BuildAsync(Composition composition, ComposeOptions options, CancellationToken cancellationToken) =>
        Task.Run(() => Create().BuildAsync(composition, new DispatchedSecretResolver(secrets, dispatcher), options, cancellationToken), CancellationToken.None);

    /// <summary>L'espace de travail et le dossier des images peuvent changer dans les réglages.</summary>
    private Composer Create() => new(
        new ComposeServices
        {
            Catalogs = catalogs,
            LinuxCatalogs = linuxCatalogs,
            Downloader = downloader,
            Updates = updates,
            OnlineUpdates = onlineUpdates,
            DriverPacks = driverPacks,
            LanguageFiles = languageFiles,
            RemoteSize = (address, cancellationToken) => ComposeServices.SizesFrom(connection.Client)(address, cancellationToken),
            Packages = packages,
            PackageReader = packageReader,
            LinuxRoots = linuxRoots,
            Files = files,
            Processes = processes,
            Tools = build.Tools,
            Dism = _ => dism,
            Inventory = inventory,
            Registry = provider.GetService(typeof(IRegistryEditor)) as IRegistryEditor,
            Provider = provider,
            Inputs = _ => inputs,
            TrialHost = trialHost,
            Trials = trials,
            Blocker = Blocker,
            ImagesFolder = _ => queue.Folder,
            BuildsOnWindows = host.IsWindows,
        },
        build.Layout.Root);

    private string? Blocker(PresetSystem system) =>
        system == PresetSystem.Linux ? null
        : !host.IsWindows ? "La construction d'une image demande Windows."
        : !host.IsElevated ? "La construction d'une image demande de relancer NTLike en administrateur."
        : null;
}
