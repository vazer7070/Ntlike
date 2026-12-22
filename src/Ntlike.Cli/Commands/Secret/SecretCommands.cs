using System.ComponentModel;
using Ntlike.Cli.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Serialization;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Secret;

/// <summary>Chiffre un secret avec DPAPI et affiche le JSON à coller dans un preset.</summary>
internal sealed class SecretProtectCommand(
    IAnsiConsole console,
    ErrorConsole errors,
    IHostEnvironment host,
    IEnumerable<ISecretProtector> protectors,
    IStandardInput input) : Command<SecretProtectCommand.Settings>
{
    /// <summary>Seule portée disponible : compte Windows courant.</summary>
    private const string CurrentUser = "CurrentUser";

    internal sealed class Settings : CommandSettings
    {
        [CommandOption("--stdin")]
        [Description("Lit le secret sur l'entrée standard (un saut de ligne final est ignoré) au lieu de le demander.")]
        public bool StandardInput { get; set; }

        [CommandOption("--scope <PORTEE>")]
        [Description("Portée du chiffrement DPAPI : CurrentUser (compte Windows courant, sur cet ordinateur).")]
        [DefaultValue(CurrentUser)]
        public string Scope { get; set; } = CurrentUser;

        public override ValidationResult Validate() => string.Equals(Scope?.Trim(), CurrentUser, StringComparison.OrdinalIgnoreCase)
            ? ValidationResult.Success()
            : ValidationResult.Error($"Portée non disponible : « {Scope} ». Seule la portée CurrentUser est prise en charge ; pour un secret utilisable sur plusieurs ordinateurs, utilisez une variable d'environnement.");
    }

    public override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        host.RequireWindows(
            "Le chiffrement d'un secret (DPAPI)",
            "Sur un autre système, faites lire le secret dans une variable d'environnement : { \"storage\": \"environment\", \"data\": \"NOM_DE_LA_VARIABLE\" }, ou faites-le demander à la construction : { \"storage\": \"prompt\" }.");
        var protector = protectors.FirstOrDefault(p => p.IsAvailable)
                        ?? throw new CliException(ExitCodes.Error, "Aucun protecteur de secrets n'est disponible sur cet ordinateur.");
        var text = settings.StandardInput ? ReadStandardInput(cancellationToken) : Prompt(cancellationToken);
        if (string.IsNullOrEmpty(text))
        {
            throw new CliException(ExitCodes.InvalidArguments, "Le secret est vide : rien n'a été chiffré.");
        }

        console.WriteJson(SecretValue.FromProtected(protector.Id, protector.Protect(text)));
        errors.Console.WriteNote("Collez cet objet dans le preset à la place du secret (ex. \"password\": { … }). Il n'est déchiffrable que par ce compte Windows, sur cet ordinateur.");
        return ExitCodes.Success;
    }

    private string ReadStandardInput(CancellationToken cancellationToken) => input.IsRedirected
        ? StandardInput.TrimFinalNewLine(input.ReadToEnd(cancellationToken))
        : throw new CliException(
            ExitCodes.InvalidArguments,
            "--stdin attend une entrée redirigée (fichier ou tube) : tapé ici, le secret s'afficherait à l'écran.",
            "Relancez la commande sans --stdin : la saisie est masquée.");

    private string Prompt(CancellationToken cancellationToken)
    {
        if (!console.Profile.Capabilities.Interactive)
        {
            throw new CliException(
                ExitCodes.InvalidArguments,
                "Saisie impossible : la console n'est pas interactive.",
                "Transmettez le secret sur l'entrée standard avec --stdin (jamais en argument : la ligne de commande est visible des autres processus).");
        }

        // Les invites vont sur la sortie d'erreur : « ntlike secret protect > secret.json » ne contient que le JSON.
        var prompts = errors.Console.Profile.Capabilities.Interactive ? errors.Console : console;
        var text = MaskedInput.Ask(prompts, "Secret à chiffrer :", cancellationToken);
        var confirmation = MaskedInput.Ask(prompts, "Confirmation :", cancellationToken);
        return string.Equals(text, confirmation, StringComparison.Ordinal)
            ? text
            : throw new CliException(ExitCodes.InvalidArguments, "Les deux saisies sont différentes : rien n'a été chiffré.");
    }
}

/// <summary>État d'un secret sur cet ordinateur.</summary>
internal enum SecretStatus
{
    /// <summary>Utilisable (en clair, variable définie, ou déchiffré avec <c>--decrypt</c>).</summary>
    Available,

    /// <summary>Demandé pendant la construction : exige une console interactive.</summary>
    AskedAtBuild,

    /// <summary>Non vérifié (secret chiffré, sans <c>--decrypt</c> ou protecteur absent de ce système).</summary>
    NotVerified,

    /// <summary>Inutilisable ici : variable absente, secret chiffré par un autre compte ou un autre ordinateur, valeur vide.</summary>
    Unavailable,
}

/// <summary>Secret d'un preset en JSON : jamais sa valeur.</summary>
internal sealed record SecretJson
{
    /// <summary>Propriété du preset (ex. <c>domain.password</c>).</summary>
    public required string Path { get; init; }

    public required string Purpose { get; init; }

    public required SecretStorage Storage { get; init; }

    /// <summary>Variable d'environnement, pour <see cref="SecretStorage.Environment"/>.</summary>
    public string? Variable { get; init; }

    /// <summary>Protecteur, pour <see cref="SecretStorage.Protected"/>.</summary>
    public string? Protector { get; init; }

    public required SecretStatus Status { get; init; }

    public string? Detail { get; init; }
}

/// <summary>Inventaire des secrets d'un preset en JSON.</summary>
internal sealed record SecretCheckJson(string Preset, string PresetFile, bool Valid, IReadOnlyList<SecretJson> Secrets);

/// <summary>Liste les secrets d'un preset, leur mode de stockage et leur disponibilité, sans jamais afficher leur valeur.</summary>
internal sealed class SecretCheckCommand(IAnsiConsole console, IHostEnvironment host, IEnumerable<ISecretProtector> protectors) : Command<SecretCheckCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<preset>")]
        [Description("Fichier preset (*.ntlike.json).")]
        public string PresetPath { get; set; } = string.Empty;

        [CommandOption("--decrypt")]
        [Description("Vérifie que les secrets chiffrés sont déchiffrables par ce compte, sur cet ordinateur (leur valeur n'est pas affichée).")]
        public bool Decrypt { get; set; }

        [CommandOption("--strict")]
        [Description("Un secret en clair donne aussi le code de sortie 3.")]
        public bool Strict { get; set; }

        [CommandOption("--json")]
        [Description("Sortie JSON (propriété, usage, stockage et état de chaque secret).")]
        public bool Json { get; set; }
    }

    public override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var loaded = PresetFiles.Load(settings.PresetPath);
        var secrets = PresetSecrets.Find(loaded.Preset).Select(s => Inspect(s, settings.Decrypt)).ToList();
        var plain = secrets.Count(s => s.Storage == SecretStorage.Plain && s.Status == SecretStatus.Available);
        var valid = secrets.TrueForAll(s => s.Status != SecretStatus.Unavailable) && !(settings.Strict && plain > 0);
        if (settings.Json)
        {
            console.WriteJson(new SecretCheckJson(loaded.Preset.Name, settings.PresetPath, valid, secrets));
            return valid ? ExitCodes.Success : ExitCodes.ValidationFailed;
        }

        if (secrets.Count == 0)
        {
            console.WriteMarkupLine($"Aucun secret dans le preset « {loaded.Preset.Name} ».");
            return ExitCodes.Success;
        }

        var table = ConsoleOutput.CreateTable("Propriété", "Usage", "Stockage", "État");
        foreach (var secret in secrets)
        {
            var (color, label) = StatusLabel(secret.Status);
            table.AddRow(new Text(secret.Path), new Text(secret.Purpose), new Text(StorageLabel(secret)), new Markup($"[{color}]{Markup.Escape(secret.Detail is null ? label : $"{label} : {secret.Detail}")}[/]"));
        }

        console.WriteFull(table);
        if (plain > 0)
        {
            console.WriteWarning($"{plain} secret(s) en clair dans le preset : utilisez « ntlike secret protect » (Windows), une variable d'environnement ou la saisie à la construction, et ne partagez pas ce fichier.");
        }

        return valid ? ExitCodes.Success : ExitCodes.ValidationFailed;
    }

    private SecretJson Inspect(PresetSecretReference reference, bool decrypt)
    {
        var secret = reference.Secret;
        var (status, detail) = secret.Storage switch
        {
            SecretStorage.Prompt => (SecretStatus.AskedAtBuild, null),
            _ when secret.IsEmpty => (SecretStatus.Unavailable, "valeur vide"),
            SecretStorage.Environment => string.IsNullOrEmpty(host.GetEnvironmentVariable(secret.Data!))
                ? (SecretStatus.Unavailable, "variable non définie")
                : (SecretStatus.Available, (string?)null),
            SecretStorage.Protected => InspectProtected(reference, decrypt),
            _ => (SecretStatus.Available, null),
        };
        return new SecretJson
        {
            Path = reference.Path,
            Purpose = reference.Purpose,
            Storage = secret.Storage,
            Variable = secret.Storage == SecretStorage.Environment ? secret.Data : null,
            Protector = secret.Storage == SecretStorage.Protected ? secret.Protector : null,
            Status = status,
            Detail = detail,
        };
    }

    private (SecretStatus Status, string? Detail) InspectProtected(PresetSecretReference reference, bool decrypt)
    {
        var protector = protectors.FirstOrDefault(p => string.Equals(p.Id, reference.Secret.Protector, StringComparison.OrdinalIgnoreCase));
        if (protector is null)
        {
            return (SecretStatus.Unavailable, "protecteur inconnu");
        }

        if (!protector.IsAvailable)
        {
            return (SecretStatus.NotVerified, "DPAPI n'existe que sous Windows");
        }

        if (!decrypt)
        {
            return (SecretStatus.NotVerified, "ajoutez --decrypt");
        }

        try
        {
            new SecretResolver([protector]).Resolve(reference.Secret, reference.Purpose);
            return (SecretStatus.Available, null);
        }
        catch (SecretResolutionException)
        {
            return (SecretStatus.Unavailable, "chiffré par un autre compte ou sur un autre ordinateur");
        }
    }

    private static string StorageLabel(SecretJson secret) => secret.Storage switch
    {
        SecretStorage.Plain => "en clair",
        SecretStorage.Protected => $"chiffré ({secret.Protector})",
        SecretStorage.Environment => $"variable d'environnement {secret.Variable}",
        SecretStorage.Prompt => "saisie",
        _ => secret.Storage.ToString(),
    };

    private static (string Color, string Label) StatusLabel(SecretStatus status) => status switch
    {
        SecretStatus.Available => ("green", "disponible"),
        SecretStatus.AskedAtBuild => ("blue", "demandé à la construction"),
        SecretStatus.NotVerified => ("grey", "non vérifié"),
        _ => ("red", "indisponible"),
    };
}
