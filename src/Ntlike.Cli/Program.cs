using System.Globalization;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.Cli.Commands;
using Ntlike.Cli.Commands.Build;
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

        config.AddCommand<PlanCommand>("plan")
            .WithDescription("Construit le plan d'un preset et l'affiche, sans rien exécuter.")
            .WithExample("plan", "poste.ntlike.json", "--source", @"D:\ISO\Win11.iso", "--index", "6")
            .WithExample("plan", "poste.ntlike.json", "--source", @"D:\ISO\Win11.iso", "--commands")
            .WithExample("plan", "poste.ntlike.json", "--source", @"D:\ISO\Win11.iso", "--json", "-o", "plan.json");

        config.AddCommand<BuildCommand>("build")
            .WithDescription("Construit l'image décrite par un preset (Windows, administrateur) ; --what-if simule.")
            .WithExample("build", "poste.ntlike.json", "--source", @"D:\ISO\Win11.iso", "--index", "6", "--iso", @"D:\ISO\Win11-perso.iso")
            .WithExample("build", "poste.ntlike.json", "--source", @"D:\ISO\Win11.iso", "--yes", "--log", @"D:\Journaux\build.log")
            .WithExample("build", "poste.ntlike.json", "--source", @"D:\ISO\Win11.iso", "--what-if");

        config.AddCommand<ExportScriptCommand>("export-script")
            .WithDescription("Exporte le plan d'un preset en script Windows PowerShell 5.1 autonome (.ps1).")
            .WithExample("export-script", "poste.ntlike.json", "--source", @"D:\ISO\Win11.iso", "-o", "construction.ps1")
            .WithExample("export-script", "poste.ntlike.json", "--source", @"D:\ISO\Win11.iso", "-o", "construction.ps1", "--portable", "--preset-dir", @"D:\Presets")
            .WithExample("export-script", "poste.ntlike.json", "--source", @"D:\ISO\Win11.iso", "-o", "construction.ps1", "--sensitive-dir", @"E:\Secrets");

        config.AddCommand<ValidateCommand>("validate")
            .WithDescription("Contrôle un preset et, avec --source, le plan qu'il produit.")
            .WithExample("validate", "poste.ntlike.json")
            .WithExample("validate", "poste.ntlike.json", "--source", @"D:\ISO\Win11.iso", "--strict")
            .WithExample("validate", "poste.ntlike.json", "--json");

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
