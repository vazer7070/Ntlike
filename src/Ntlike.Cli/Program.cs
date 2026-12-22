using System.Globalization;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.Cli.Commands;
using Spectre.Console.Cli;

namespace Ntlike.Cli;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var errors = new ErrorConsole(ConsoleFactory.CreateError());
        var app = CreateApp(CliServices.Create(), errors);
        app.Configure(config => config.ConfigureConsole(ConsoleFactory.CreateOutput()));
        using var cancellation = new ConsoleCancellation(errors.Console.WriteWarning);
        return await app.RunAsync(args, cancellation.Token).ConfigureAwait(false);
    }

    /// <param name="services">Services des commandes ; <see cref="CliServices.Create"/> par défaut.</param>
    /// <param name="errors">Console d'erreur ; celle du processus par défaut.</param>
    internal static CommandApp CreateApp(IServiceCollection? services = null, ErrorConsole? errors = null)
    {
        services ??= CliServices.Create();
        if (errors is not null)
        {
            services.AddSingleton(errors);
        }

        var app = new CommandApp(new TypeRegistrar(services));
        app.Configure(config => Configure(config, errors));
        return app;
    }

    /// <summary>
    /// Déclare toutes les commandes (aussi utilisé par les tests via <c>CommandAppTester</c>).
    /// Les commandes écrivent via l'<c>IAnsiConsole</c> injecté (jamais <c>AnsiConsole</c> statique) pour être testables.
    /// </summary>
    internal static void Configure(IConfigurator config) => Configure(config, errors: null);

    /// <summary>Déclare toutes les commandes ; <paramref name="errors"/> reçoit les erreurs survenues avant la création des services (arguments invalides).</summary>
    internal static void Configure(IConfigurator config, ErrorConsole? errors)
    {
        config.SetApplicationName("ntlike");
        config.SetApplicationVersion(AppInfo.Version);
        config.SetApplicationCulture(FrenchCulture());
        config.CancellationExitCode(ExitCodes.Cancelled);

        // Une option mal orthographiée (« --what-iff ») doit être refusée, jamais ignorée.
        config.UseStrictParsing();
        config.SetExceptionHandler((exception, resolver) => ExceptionHandler.Handle(exception, resolver, errors));

        config.AddCommand<VersionCommand>("version")
            .WithDescription("Affiche la version de NTLike et l'environnement d'exécution.");
    }

    /// <summary>Culture de l'aide (titres « UTILISATION », « OPTIONS »…) ; culture neutre si l'hôte n'a pas de données de localisation.</summary>
    private static CultureInfo FrenchCulture()
    {
        try
        {
            return CultureInfo.GetCultureInfo("fr-FR");
        }
        catch (CultureNotFoundException)
        {
            return CultureInfo.InvariantCulture;
        }
    }
}
