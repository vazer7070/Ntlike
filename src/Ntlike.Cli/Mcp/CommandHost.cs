using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Mcp;

/// <summary>Résultat d'une commande lancée pour un assistant.</summary>
internal sealed record CommandOutput(int ExitCode, string Output, string Errors);

/// <summary>Services des commandes lancées pour un assistant ; les tests donnent les leurs.</summary>
internal sealed record CommandServices(Func<IServiceCollection> Create);

/// <summary>
/// Lance les commandes de <c>ntlike</c> dans ce programme : un assistant obtient ce qu'une personne obtiendrait, sans seconde
/// implémentation. La console est privée et n'accepte aucune saisie : la sortie standard ne porte que le protocole.
/// </summary>
internal sealed class CommandHost(CommandServices services)
{
    /// <param name="arguments">Arguments de <c>ntlike</c>.</param>
    /// <param name="live">Reçoit la sortie pendant l'exécution.</param>
    /// <param name="cancellationToken">Annulation.</param>
    public async Task<CommandOutput> RunAsync(IReadOnlyList<string> arguments, LiveText? live = null, CancellationToken cancellationToken = default)
    {
        var (output, errors) = (live ?? new LiveText(), new LiveText());
        var errorConsole = new ErrorConsole(ConsoleFactory.Create(errors, outputRedirected: true, inputRedirected: true));
        if (Program.CheckArguments(arguments, errorConsole) is { } refused)
        {
            return new CommandOutput(refused, string.Empty, errors.ToString());
        }

        var app = Program.CreateApp(services.Create(), errorConsole);
        app.Configure(config => config.ConfigureConsole(ConsoleFactory.Create(output, outputRedirected: true, inputRedirected: true)));
        var exitCode = await app.RunAsync(arguments, cancellationToken).ConfigureAwait(false);
        return new CommandOutput(exitCode, output.ToString(), errors.ToString());
    }

    /// <summary>Contrôle les arguments comme le ferait la commande, sans la lancer.</summary>
    /// <exception cref="CliException">Arguments refusés, avec le message de la commande.</exception>
    public async Task CheckAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        if (ArgumentGuard.FindProblem(arguments) is { } problem)
        {
            throw new CliException(ExitCodes.InvalidArguments, problem);
        }

        var collection = services.Create();
        collection.RemoveAll<ICommandInterceptor>();
        collection.AddSingleton<ICommandInterceptor, StopBeforeRun>();
        var errors = new ErrorConsole(ConsoleFactory.Create(new LiveText(), outputRedirected: true, inputRedirected: true));
        Exception? refused = null;
        var app = Program.CreateApp(collection, errors);
        app.Configure(config =>
        {
            config.ConfigureConsole(errors.Console);
            config.SetExceptionHandler((exception, _) =>
            {
                refused = exception;
                return ExitCodes.InvalidArguments;
            });
        });
        await app.RunAsync(arguments, cancellationToken).ConfigureAwait(false);
        if (refused is not (null or ArgumentsAccepted))
        {
            var (exitCode, _, message, _) = ExceptionHandler.Describe(refused);
            throw new CliException(exitCode, message, inner: refused);
        }
    }

    /// <summary>Services seuls, pour lire ce qu'aucune commande n'affiche.</summary>
    public ServiceProvider CreateProvider()
    {
        var collection = services.Create();
        var console = ConsoleFactory.Create(new LiveText(), outputRedirected: true, inputRedirected: true);
        collection.AddSingleton(console);
        collection.AddSingleton(new ErrorConsole(console));
        return collection.BuildServiceProvider();
    }
}

/// <summary>Les arguments sont lus et valables : la commande n'est pas lancée.</summary>
internal sealed class ArgumentsAccepted() : Exception("Arguments valables.");

/// <inheritdoc cref="ArgumentsAccepted"/>
internal sealed class StopBeforeRun : ICommandInterceptor
{
    public void Intercept(CommandContext context, CommandSettings settings)
    {
        if (settings.Validate() is { Successful: false } problem)
        {
            throw new CliException(ExitCodes.InvalidArguments, problem.Message ?? "Arguments refusés.");
        }

        throw new ArgumentsAccepted();
    }
}

/// <summary>Texte qu'une commande écrit pendant qu'une autre demande le lit.</summary>
internal sealed class LiveText : TextWriter
{
    private readonly StringBuilder _text = new();

    public override Encoding Encoding => Encoding.UTF8;

    public override void Write(char value)
    {
        lock (_text)
        {
            _text.Append(value);
        }
    }

    public override void Write(string? value)
    {
        lock (_text)
        {
            _text.Append(value);
        }
    }

    public override void Write(char[] buffer, int index, int count)
    {
        lock (_text)
        {
            _text.Append(buffer, index, count);
        }
    }

    public override string ToString()
    {
        lock (_text)
        {
            return _text.ToString();
        }
    }
}
