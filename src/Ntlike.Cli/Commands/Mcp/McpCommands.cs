using System.ComponentModel;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;
using Ntlike.Cli.Mcp;
using Ntlike.Core.Assistants;
using Ntlike.Core.Utilities;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Mcp;

/// <summary>Sert un assistant par l'entrée et la sortie standard (Model Context Protocol).</summary>
internal sealed class McpServeCommand(AssistantAccessFile access, CommandServices services, PresetLinkName link) : AsyncCommand<McpServeCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandOption("--application <NOM>")]
        [Description("Application inscrite par « ntlike mcp add » : ses droits sont lus à son lancement.")]
        public string? Application { get; set; }

        [CommandOption("--allow-changes")]
        [Description("Permet de changer un preset, de construire et d'agir sur FOG. Sans cette option : lecture seule.")]
        public bool AllowChanges { get; set; }

        [CommandOption("--show-names")]
        [Description("Montre aussi les noms, les comptes, les adresses et les dossiers d'un preset.")]
        public bool ShowNames { get; set; }
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        if (!Console.IsInputRedirected)
        {
            throw new CliException(ExitCodes.InvalidArguments, "Cette commande est lancée par une application, pas au clavier.", "ntlike mcp add <nom>");
        }

        var known = settings.Application is null ? null : access.Find(settings.Application);
        var rights = new AssistantRights(settings.AllowChanges || known?.AllowChanges == true, settings.ShowNames || known?.ShowNames == true);

        // La sortie standard ne porte que le protocole ; rien d'autre ne lit l'entrée.
        var (input, output) = (Console.OpenStandardInput(), Console.OpenStandardOutput());
        Console.SetIn(TextReader.Null);
        Console.SetOut(Console.Error);
        using var logs = new ErrorLogs();
        await using var server = new AssistantServer(services, link, rights);
        await using var transport = new StreamServerTransport(input, output, "ntlike", logs);
        await server.RunAsync(transport, logs, cancellationToken).ConfigureAwait(false);
        return ExitCodes.Success;
    }

    /// <summary>Avertissements et erreurs du protocole, sur la sortie d'erreur. Le contenu des appels n'y est pas écrit.</summary>
    private sealed class ErrorLogs : ILoggerFactory, ILogger
    {
        public ILogger CreateLogger(string categoryName) => this;

        public void AddProvider(ILoggerProvider provider)
        {
        }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
            {
                Console.Error.WriteLine($"ntlike mcp : {eventId.Name ?? "erreur"} ({exception?.GetType().Name ?? "protocole"})");
            }
        }

        public void Dispose()
        {
        }
    }
}

/// <summary>Droits d'une application, en JSON.</summary>
internal sealed record AssistantAccessJson(string Name, bool AllowChanges, bool ShowNames);

/// <summary>Applications inscrites.</summary>
internal sealed class McpListCommand(IAnsiConsole console, AssistantAccessFile access) : Command<McpListCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandOption("--json")]
        [Description("Sortie JSON.")]
        public bool Json { get; set; }
    }

    public override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var all = access.Load().OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        if (settings.Json)
        {
            console.WriteJson(all.Select(a => new AssistantAccessJson(a.Name, a.AllowChanges, a.ShowNames)).ToList());
            return ExitCodes.Success;
        }

        if (all.Count == 0)
        {
            console.WriteRawLine("Aucune application.");
            return ExitCodes.Success;
        }

        var table = new Table().AddColumn("Application").AddColumn("Droits").AddColumn("Noms d'un preset");
        foreach (var application in all)
        {
            table.AddRow(Markup.Escape(application.Name), application.AllowChanges ? "changer" : "lire", application.ShowNames ? "montrés" : "masqués");
        }

        console.WriteFull(table);
        return ExitCodes.Success;
    }
}

/// <summary>Inscrit une application ou change ses droits, et donne sa configuration.</summary>
internal sealed class McpAddCommand(IAnsiConsole console, ErrorConsole errors, AssistantAccessFile access) : Command<McpAddCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<nom>")]
        [Description("Nom de l'application, au choix.")]
        public string Name { get; set; } = string.Empty;

        [CommandOption("--allow-changes")]
        [Description("Permet de changer un preset, de construire et d'agir sur FOG. Sans cette option : lecture seule.")]
        public bool AllowChanges { get; set; }

        [CommandOption("--show-names")]
        [Description("Montre aussi les noms, les comptes, les adresses et les dossiers d'un preset.")]
        public bool ShowNames { get; set; }

        public override ValidationResult Validate() => string.IsNullOrWhiteSpace(Name) || Name.Any(char.IsControl)
            ? ValidationResult.Error("Le nom de l'application est vide ou illisible.")
            : ValidationResult.Success();
    }

    public override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var name = settings.Name.Trim();
        access.Save(new AssistantAccess { Name = name, AllowChanges = settings.AllowChanges, ShowNames = settings.ShowNames });
        errors.Console.WriteNote($"« {name} » peut {(settings.AllowChanges ? "lire et changer" : "lire")}. À mettre dans sa configuration :");
        string[] arguments = ["mcp", "--application", name];
        console.WriteRawLine(new JsonObject
        {
            ["mcpServers"] = new JsonObject
            {
                ["ntlike"] = new JsonObject
                {
                    ["command"] = Environment.ProcessPath ?? "ntlike",
                    ["args"] = new JsonArray([.. arguments.Select(a => (JsonNode)a)]),
                },
            },
        }.ToJsonString(Core.Serialization.NtlikeJson.Options));
        return ExitCodes.Success;
    }
}

/// <summary>Oublie une application.</summary>
internal sealed class McpRemoveCommand(IAnsiConsole console, AssistantAccessFile access) : Command<McpRemoveCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<nom>")]
        [Description("Nom de l'application (« ntlike mcp list »).")]
        public string Name { get; set; } = string.Empty;
    }

    public override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        if (!access.Remove(settings.Name.Trim()))
        {
            throw new CliException(ExitCodes.InvalidArguments, $"Application inconnue : {settings.Name}", "ntlike mcp list");
        }

        console.WriteRawLine("Application oubliée ; elle ne peut plus que lire.");
        return ExitCodes.Success;
    }
}
