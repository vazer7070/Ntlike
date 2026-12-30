using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Ntlike.Core.Downloads;
using Ntlike.Core.Downloads.Drivers;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Hosts.Wsl;
using Ntlike.Core.Linux.Packages;
using Ntlike.Core.Planning;
using Ntlike.Core.Registry;
using Ntlike.Core.Security;
using Ntlike.Platform.Windows;
using Spectre.Console;
using Spectre.Console.Cli.Testing;
using Spectre.Console.Testing;

namespace Ntlike.Cli.Tests.TestSupport;

/// <summary>Résultat d'une commande : code de sortie, sortie standard et sortie d'erreur.</summary>
internal sealed record CliResult(int ExitCode, string Output, string Errors)
{
    /// <summary>Sortie standard et sortie d'erreur réunies (recherche de fuites de secrets).</summary>
    public string All => Output + "\n" + Errors;
}

/// <summary>
/// Exécute l'application complète avec des services simulés : jamais de DISM, de processus ni de réseau réels. La sortie
/// standard et la sortie d'erreur sont capturées séparément.
/// </summary>
internal sealed class CliTestHost : IDisposable
{
    private readonly TestConsole _errors = new();

    public CliTestHost()
    {
        Services = CliServices.Create();
        Services.AddSingleton<IHostEnvironment>(Host);
        Services.AddSingleton<IProcessRunner>(Runner);
        Services.AddSingleton<IDismService>(Dism);
        Services.AddSingleton<IDismServiceFactory>(Dism);
        Services.AddSingleton<IFileSystem>(Files);
        Services.AddSingleton<IRegistryEditor>(new InMemoryRegistryEditor());
        Services.AddSingleton<IToolLocator>(DefaultToolLocator.Instance);
        Services.AddSingleton(new WindowsToolLocator(ToolProbe.None));
        Services.AddSingleton<IStandardInput>(StandardInput);

        // Tous les protecteurs enregistrés sont injectés : le vrai (DPAPI) doit être retiré, pas seulement masqué.
        Services.RemoveAll<ISecretProtector>();
        Services.AddSingleton<ISecretProtector>(Protector);
        Services.AddSingleton(new ErrorConsole(_errors));

        // Ni WSL, ni machine SSH, ni réglages de l'utilisateur.
        Services.AddSingleton<ILinuxHostManager>(Linux);
        Services.AddSingleton<ILinuxHostKeys>(Linux);
        Services.AddSingleton<IWslMachine, NoWslMachine>();
        Services.AddSingleton(_ => new LinuxHostSettingsFile(LinuxSettings.File("settings.json")));
        Services.AddSingleton(_ => new LinuxPackageIndexStore(LinuxSettings.File("paquets")));

        // Ni versions de presets dans le profil, ni registre de l'ordinateur.
        Services.AddSingleton(new Core.Import.PresetHistory(LinuxSettings.File("historique"), [Protector]));
        Services.AddSingleton<Core.Import.ComputerRegistryRead>((_, _) => Task.FromResult<Core.Inventory.OfflineRegistryKey?>(null));

        Services.AddSingleton(_ => Queue);

        // Ni paquets extraits dans le profil de l'utilisateur, ni date du jour.
        Services.AddSingleton(_ => new Core.Updates.PackageCache(LinuxSettings.File("maj")));
        Services.AddSingleton<TimeProvider>(new FixedTime());
        Services.AddSingleton(_ => new Core.Languages.Files.LanguageSourceMemory(LinuxSettings.File("sources-langues.json")));

        // Aucune connexion : ni catalogue des mises à jour, ni téléchargement.
        Services.AddSingleton<IUpdateCatalog>(Updates);
        Services.AddSingleton<IDriverPackCatalog>(DriverPacks);
        Services.AddSingleton<IComputerIdentityReader>(DriverPacks);
        Services.AddSingleton(new FileDownloader(new HttpClient(Updates, disposeHandler: false), new FileDownloaderOptions { RetryDelays = [] }));
    }

    public IServiceCollection Services { get; }

    public FakeHostEnvironment Host { get; } = new();

    public FakeProcessRunner Runner { get; } = new();

    public FakeDismService Dism { get; } = new();

    /// <summary>Fichiers vus par l'exécuteur et par la lecture de la source.</summary>
    public MemoryFileSystem Files { get; } = new();

    /// <summary>Catalogue des mises à jour.</summary>
    public FakeUpdateSite Updates { get; } = new();

    /// <summary>Catalogues des constructeurs et identité de l'ordinateur.</summary>
    public FakeDriverPackCatalog DriverPacks { get; } = new();

    public FakeSecretProtector Protector { get; } = new();

    public FakeStandardInput StandardInput { get; } = new();

    /// <summary>Système Linux des constructions.</summary>
    public FakeLinux Linux { get; } = new();

    /// <summary>Dossier des réglages, propre à cet hôte.</summary>
    public TemporaryDirectory LinuxSettings { get; } = new();

    /// <summary>Liste des constructions, propre à cet hôte.</summary>
    public Core.Conversion.BuildQueue Queue => new(LinuxSettings.File("constructions.json"));

    /// <summary>Console interactive (saisies à préparer dans <see cref="Input"/>).</summary>
    public bool Interactive { get; set; }

    /// <summary>Largeur de la console ; celle de <see cref="TestConsole"/> (80) par défaut.</summary>
    public int? Width { get; set; }

    /// <summary>Saisies de l'utilisateur, dans l'ordre (texte suivi d'Entrée).</summary>
    public List<string> Input { get; } = [];

    /// <summary>Hôte Windows élevé (DISM simulé).</summary>
    public static CliTestHost Windows(bool elevated = true)
    {
        var host = new CliTestHost();
        host.Host.IsWindows = true;
        host.Host.IsElevated = elevated;
        return host;
    }

    public CliResult Run(params string[] args) => RunAsync(CancellationToken.None, args).GetAwaiter().GetResult();

    public async Task<CliResult> RunAsync(CancellationToken cancellationToken, params string[] args)
    {
        var console = new TestConsole();
        if (Width is { } width)
        {
            console.Profile.Width = width;
        }

        if (Interactive)
        {
            console.Interactive();
        }

        foreach (var text in Input)
        {
            console.Input.PushTextWithEnter(text);
        }

        var errorsStart = _errors.Output.Length;
        if (Program.CheckArguments(args, new ErrorConsole(_errors)) is { } refused)
        {
            return new CliResult(refused, string.Empty, _errors.Output[errorsStart..]);
        }

        var app = new CommandAppTester(new TypeRegistrar(Services), new CommandAppTesterSettings { TrimConsoleOutput = false }, console);
        app.Configure(config => Program.Configure(config, new ErrorConsole(_errors)));
        var result = await app.RunAsync(Program.Expand(args), cancellationToken).ConfigureAwait(false);
        return new CliResult(result.ExitCode, result.Output, _errors.Output[errorsStart..]);
    }

    public void Dispose()
    {
        _errors.Dispose();
        LinuxSettings.Dispose();
    }
}

/// <summary>Dossier temporaire supprimé en fin de test.</summary>
internal sealed class TemporaryDirectory : IDisposable
{
    public TemporaryDirectory()
    {
        Path = System.IO.Path.Combine(Root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    /// <summary>
    /// Dossier commun à tous les tests. <c>GetFullPath</c> développe les noms courts de Windows (<c>C:\Users\RUNNER~1</c>) : les
    /// chemins affichés par les commandes sont ainsi comparables à ceux des tests.
    /// </summary>
    public static string Root { get; } = System.IO.Path.GetFullPath(
        Directory.CreateDirectory(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ntlike-cli-tests")).FullName);

    public string Path { get; }

    public string File(string name) => System.IO.Path.Combine(Path, name);

    public string Write(string name, string content)
    {
        var path = File(name);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllText(path, content);
        return path;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Fichier encore verrouillé (antivirus) : le dossier temporaire du système sera nettoyé plus tard.
        }
    }
}

/// <summary>Date fixe : le support d'une version de Windows en dépend.</summary>
internal sealed class FixedTime : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => new(2026, 1, 15, 12, 0, 0, TimeSpan.Zero);
}
