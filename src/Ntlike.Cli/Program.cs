using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.Cli.Commands;
using Spectre.Console.Cli;

namespace Ntlike.Cli;

public static class Program
{
    public static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return CreateApp().Run(args);
    }

    /// <param name="services">Services des commandes ; <see cref="CliServices.Create"/> par défaut.</param>
    internal static CommandApp CreateApp(IServiceCollection? services = null)
    {
        var app = new CommandApp(new TypeRegistrar(services ?? CliServices.Create()));
        app.Configure(Configure);
        return app;
    }

    /// <summary>
    /// Déclare toutes les commandes (aussi utilisé par les tests via <c>CommandAppTester</c>).
    /// Les commandes écrivent via l'<c>IAnsiConsole</c> injecté (jamais <c>AnsiConsole</c> statique) pour être testables.
    /// </summary>
    internal static void Configure(IConfigurator config)
    {
        config.SetApplicationName("ntlike");
        config.SetApplicationVersion(AppInfo.Version);
        config.SetExceptionHandler(ExceptionHandler.Handle);

        config.AddCommand<VersionCommand>("version")
            .WithDescription("Affiche la version de NTLike et l'environnement d'exécution.");
    }
}
