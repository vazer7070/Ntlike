using System.Net.Http;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Services;
using Ntlike.App.Services.Deploy;
using Ntlike.App.Services.Downloads;
using Ntlike.App.Services.Linux;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.ViewModels;
using Ntlike.Core.Deployment.Fog.Publishing;
using Ntlike.Core.Deployment.Pxe;
using Ntlike.Core.Downloads;
using Ntlike.Core.Downloads.Drivers;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Drivers.Hardware;
using Ntlike.Core.Installed;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Packages;
using Ntlike.Core.Planning;
using Ntlike.Core.Registry;
using Ntlike.Core.Trials;
using Ntlike.Tests.Shared;

namespace Ntlike.App.Tests.Infrastructure;

/// <summary>Conteneur d'injection de dépendances configuré comme l'application, avec des doublures pour l'interface.</summary>
public sealed class TestHost : IDisposable
{
    private readonly ServiceProvider _provider;
    private readonly DirectoryInfo _packages = Directory.CreateTempSubdirectory("ntlike-paquets-");

    public TestHost(Action<IServiceCollection>? configure = null)
    {
        var services = new ServiceCollection();
        // Dans UiThread.Run, la fin d'un travail d'arrière-plan passe par le fil du test, comme avec WPF ; ailleurs, elle est immédiate.
        services.AddSingleton(UiThread.Dispatcher);
        services.AddSingleton(Dialogs);
        services.AddSingleton<IDialogService>(Dialogs);
        services.AddSingleton(Clipboard);
        services.AddSingleton<IClipboardService>(Clipboard);
        services.AddSingleton<IToolLocator>(DefaultToolLocator.Instance);
        services.AddSingleton<IRegistryEditor, InMemoryRegistryEditor>();
        services.AddNtlikeApp();

        // Aucun programme n'est lancé : sous Windows, une page modifierait l'ordinateur qui exécute les tests.
        services.AddSingleton<Ntlike.Core.Execution.IProcessRunner>(Processes);

        // Les réglages ne doivent pas toucher %APPDATA% pendant les tests.
        services.AddSingleton<IAppSettingsStore, InMemoryAppSettingsStore>();

        // Aucun accès au réseau pendant les tests.
        services.AddSingleton<IDownloadCatalogs, FakeDownloadCatalogs>();
        services.AddSingleton<ILinuxCatalogs, FakeLinuxCatalogs>();
        services.AddSingleton<ICompositions>(Compositions);
        services.AddSingleton<IUpdateCatalog>(UpdateCatalog);
        services.AddSingleton(new FileDownloader(new HttpClient(UpdateCatalog, disposeHandler: false), new FileDownloaderOptions { RetryDelays = [] }));
        services.AddSingleton(_ => new Ntlike.Core.Updates.PackageCache(Path.Combine(_packages.FullName, "extraits")));
        services.AddSingleton(_ => new Ntlike.Core.Languages.Files.LanguageSourceMemory(Path.Combine(_packages.FullName, "sources-langues.json")));
        services.AddSingleton<IDriverPackCatalog>(DriverPacks);
        services.AddSingleton<IComputerIdentityReader>(DriverPacks);
        services.AddSingleton<IHardwareCollector>(Hardware);
        services.AddSingleton<FakeFogSite>();
        services.AddSingleton<FogConnector, FakeFogConnector>();
        services.AddSingleton<FogSystemAccess, FakeFogAccess>();
        services.AddSingleton<FakePxeNetwork>();
        services.AddSingleton<IPxeProbeNetwork>(sp => sp.GetRequiredService<FakePxeNetwork>());

        // Le Windows de cet ordinateur n'est ni lu ni modifié.
        services.AddSingleton<IInstalledHost>(Installed);

        // Aucune machine virtuelle, et rien n'attend.
        services.AddSingleton<ITrialHost>(Trials);
        services.AddSingleton(sp => new TrialRunner(Trials, sp.GetRequiredService<ITrialDiskReader>(), sp.GetRequiredService<Ntlike.Core.Execution.IFileSystem>(), sp.GetRequiredService<TrialStore>())
        {
            Delay = async (_, token) =>
            {
                await Task.Yield();
                token.ThrowIfCancellationRequested();
            },
        });

        // Aucun support, aucune clé, aucun serveur.
        services.AddSingleton<Ntlike.App.Services.SecureBoot.IBootAudits>(BootAudits);

        // Ni WSL, ni droits, ni machine SSH.
        services.AddSingleton<ILinuxHostManager>(Linux);
        services.AddSingleton<ILinuxHostKeyReader>(Linux);

        // Ni dépôt, ni liste gardée dans le profil.
        services.AddSingleton<ILinuxHost>(Repositories);
        services.AddSingleton(_ => new LinuxPackageIndexStore(_packages.FullName));

        // Ni versions de presets, ni copie de travail dans le profil.
        services.AddSingleton(_ => new Ntlike.Core.Import.PresetHistory(Path.Combine(_packages.FullName, "historique")));
        services.AddSingleton(_ => new Ntlike.Core.Import.PresetAutosave(Path.Combine(_packages.FullName, "travail")));

        // Ni liste de constructions du profil.
        services.AddSingleton(_ => new Ntlike.Core.Conversion.BuildQueue(Path.Combine(_packages.FullName, "constructions.json")));

        // Messagerie isolée par hôte de test (WeakReferenceMessenger.Default est global).
        services.AddSingleton<IMessenger>(Messenger);
        configure?.Invoke(services);
        _provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    public FakeDialogService Dialogs { get; } = new();

    public FakeClipboard Clipboard { get; } = new();

    /// <summary>Programmes demandés ; aucun n'est lancé.</summary>
    public FakeProcessRunner Processes { get; } = new();

    /// <summary>Catalogue des mises à jour et serveur de ses fichiers.</summary>
    public FakeUpdateCatalog UpdateCatalog { get; } = new();

    /// <summary>Images composées de l'espace de travail.</summary>
    public FakeCompositions Compositions { get; } = new();

    /// <summary>Catalogues des constructeurs et identité de l'ordinateur.</summary>
    public FakeDriverPackCatalog DriverPacks { get; } = new();

    /// <summary>Matériel relevé sur cet ordinateur.</summary>
    public FakeHardwareCollector Hardware { get; } = new();

    /// <summary>Windows installés de l'ordinateur.</summary>
    public FakeInstalledHost Installed { get; } = new();

    /// <summary>Machines d'essai.</summary>
    internal FakeTrialHost Trials { get; } = new();

    /// <summary>Contrôles Secure Boot préparés.</summary>
    public FakeBootAudits BootAudits { get; } = new();

    /// <summary>Système des constructions Linux.</summary>
    public FakeLinuxManager Linux { get; } = new();

    /// <summary>Paquets des dépôts de toute image Linux.</summary>
    public FakeLinuxRepositories Repositories { get; } = new();

    public IMessenger Messenger { get; } = new WeakReferenceMessenger();

    public IServiceProvider Services => _provider;

    public MainViewModel Main => _provider.GetRequiredService<MainViewModel>();

    public ProjectSession Session => _provider.GetRequiredService<ProjectSession>();

    public T Get<T>()
        where T : notnull => _provider.GetRequiredService<T>();

    public void Dispose()
    {
        _provider.Dispose();
        try
        {
            _packages.Delete(recursive: true);
        }
        catch (IOException)
        {
            // Une lecture finit encore : le système nettoiera.
        }
    }
}

/// <summary>Localise la racine du dépôt (dossier contenant Ntlike.sln).</summary>
public static class RepositoryPaths
{
    public static string Root { get; } = FindRoot();

    public static string GuiProject => Path.Combine(Root, "src", "Ntlike.Gui");

    private static string FindRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Ntlike.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Ntlike.sln introuvable au-dessus de " + AppContext.BaseDirectory);
    }
}
