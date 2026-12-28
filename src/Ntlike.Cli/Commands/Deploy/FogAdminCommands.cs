using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ntlike.Core.Deployment.Fog;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Deploy;

/// <summary>Service de FOG en JSON.</summary>
internal sealed record FogServiceJson(string Setting, string Label, bool Enabled);

/// <summary>Nœud de stockage en JSON.</summary>
internal sealed record FogNodeJson(int? Id, string? Name, string? Path, bool? Online, long? FreeBytes, long? TotalBytes);

/// <summary>État du serveur (<c>fog status --json</c>).</summary>
internal sealed record FogStatusJson
{
    public required string Server { get; init; }

    public string? Version { get; init; }

    public required IReadOnlyList<FogServiceJson> Services { get; init; }

    public required IReadOnlyList<FogNodeJson> Nodes { get; init; }

    /// <summary>Empreinte SHA-256 de l'autorité publiée.</summary>
    public string? CaFingerprint { get; init; }

    public DateTimeOffset? CaExpiresAt { get; init; }
}

/// <summary>Version, services et stockage du serveur FOG.</summary>
internal sealed class FogStatusCommand(IAnsiConsole console, ErrorConsole errors, FogConnector connector)
    : FogCommand<FogStatusCommand.Settings>(console, errors, connector)
{
    internal sealed class Settings : FogQuerySettings
    {
    }

    protected override async Task<int> RunAsync(FogConnection connection, Settings settings, CancellationToken cancellationToken)
    {
        // La place disponible n'est donnée que par l'interface web : sans son compte, le reste est affiché.
        using var session = await Connector.SignInAsync(connection, cancellationToken).ConfigureAwait(false);
        var state = await FogServerState.ReadAsync(connection.Client, session, cancellationToken).ConfigureAwait(false);
        if (settings.Json)
        {
            Console.WriteJson(new FogStatusJson
            {
                Server = connection.Server.ServerUrl,
                Version = state.Version,
                Services = state.Services.Select(s => new FogServiceJson(s.Setting, s.Label, s.Enabled)).ToList(),
                Nodes = state.Nodes.Select(n => new FogNodeJson(n.Node.Id, n.Node.Name, n.Node.Path, n.Online, n.Space?.Free, n.Space is { } space ? space.Free + space.Used : null)).ToList(),
                CaFingerprint = state.Authority?.Fingerprint,
                CaExpiresAt = state.Authority?.ExpiresAt,
            });
            return ExitCodes.Success;
        }

        var properties = ConsoleOutput.CreatePropertyTable();
        properties.AddTextRow("Serveur", connection.Server.ServerUrl);
        properties.AddTextRow("Version", state.Version);
        if (state.Authority is { } authority)
        {
            properties.AddTextRow("Autorité", $"{authority.Fingerprint} ({authority.ExpiresAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)})");
        }

        Console.WriteFull(properties);
        if (state.Services.Count > 0)
        {
            var services = ConsoleOutput.CreateTable("Service", "État");
            foreach (var service in state.Services)
            {
                services.AddTextRow(service.Label, service.Enabled ? "actif" : "arrêté");
            }

            Console.WriteFull(services);
        }

        var nodes = ConsoleOutput.CreateTable("Stockage", "Dossier", "État", "Libre", "Total");
        foreach (var (node, online, space) in state.Nodes)
        {
            nodes.AddTextRow(node.Name, node.Path, online switch { true => "en ligne", false => "hors ligne", _ => "inconnu" }, Size(space?.Free), Size(space is null ? null : space.Free + space.Used));
        }

        Console.WriteFull(nodes);
        return ExitCodes.Success;
    }

    private static string? Size(long? bytes) => bytes is { } value ? Reports.SizeText.Format(value) : null;
}

/// <summary>Groupe FOG en JSON.</summary>
internal sealed record FogGroupJson(int? Id, string? Name, string? Description, int? Hosts, string? KernelArgs);

/// <summary>Liste les groupes du serveur.</summary>
internal sealed class FogGroupsCommand(IAnsiConsole console, ErrorConsole errors, FogConnector connector)
    : FogCommand<FogGroupsCommand.Settings>(console, errors, connector)
{
    internal sealed class Settings : FogQuerySettings
    {
    }

    protected override async Task<int> RunAsync(FogConnection connection, Settings settings, CancellationToken cancellationToken)
    {
        var groups = await ReadAllAsync(q => connection.Client.ListGroupsAsync(q, cancellationToken)).ConfigureAwait(false);
        if (settings.Json)
        {
            Console.WriteJson(groups.Select(g => new FogGroupJson(g.Id, g.Name, g.Description, g.HostCount, g.KernelArgs)));
            return ExitCodes.Success;
        }

        var table = ConsoleOutput.CreateTable("N°", "Nom", "Hôtes", "Description");
        foreach (var group in groups.OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            table.AddTextRow(group.Id?.ToString(CultureInfo.InvariantCulture), group.Name, group.HostCount?.ToString(CultureInfo.InvariantCulture), group.Description);
        }

        Console.WriteFull(table);
        return ExitCodes.Success;
    }
}

/// <summary>Snapin FOG en JSON.</summary>
internal sealed record FogSnapinJson(int? Id, string? Name, string? Description, string? File, string? Args, string? RunWith, bool? Enabled);

/// <summary>Liste les snapins du serveur.</summary>
internal sealed class FogSnapinsCommand(IAnsiConsole console, ErrorConsole errors, FogConnector connector)
    : FogCommand<FogSnapinsCommand.Settings>(console, errors, connector)
{
    internal sealed class Settings : FogQuerySettings
    {
    }

    protected override async Task<int> RunAsync(FogConnection connection, Settings settings, CancellationToken cancellationToken)
    {
        var snapins = await ReadAllAsync(q => connection.Client.ListSnapinsAsync(q, cancellationToken)).ConfigureAwait(false);
        if (settings.Json)
        {
            Console.WriteJson(snapins.Select(s => new FogSnapinJson(s.Id, s.Name, s.Description, s.File, s.Args, s.RunWith, s.IsEnabled)));
            return ExitCodes.Success;
        }

        var table = ConsoleOutput.CreateTable("N°", "Nom", "Fichier", "Arguments", "État");
        foreach (var snapin in snapins.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            table.AddTextRow(snapin.Id?.ToString(CultureInfo.InvariantCulture), snapin.Name, snapin.File, snapin.Args, snapin.IsEnabled == false ? "désactivé" : "actif");
        }

        Console.WriteFull(table);
        return ExitCodes.Success;
    }
}

// ----- Menu PXE -----

/// <summary>Postes auxquels une entrée du menu PXE est montrée.</summary>
internal static class FogMenuVisibility
{
    private static readonly (string Name, int Value, string Label)[] Known =
    [
        ("tous", FogPxeMenuVisibility.AllHosts, "tous les hôtes"),
        ("inconnus", FogPxeMenuVisibility.NotRegistered, "hôtes inconnus"),
        ("enregistres", FogPxeMenuVisibility.Registered, "hôtes enregistrés"),
        ("attente", FogPxeMenuVisibility.PendingRegistered, "hôtes en attente"),
        ("debogage", FogPxeMenuVisibility.Debug, "débogage"),
        ("avance", FogPxeMenuVisibility.Advanced, "menu avancé"),
        ("avance-connexion", FogPxeMenuVisibility.AdvancedLoginRequired, "menu avancé, avec connexion"),
        ("cachee", FogPxeMenuVisibility.DoNotList, "cachée"),
    ];

    public static string Names => string.Join(", ", Known.Select(k => k.Name));

    public static int? Parse(string text) =>
        Known.FirstOrDefault(k => string.Equals(k.Name, text.Trim(), StringComparison.OrdinalIgnoreCase)) is { Name: not null } known ? known.Value
        : int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;

    public static string? Describe(int? value) => value is null ? null : Known.FirstOrDefault(k => k.Value == value).Label ?? $"n° {value}";
}

/// <summary>Entrée du menu PXE en JSON.</summary>
internal sealed record FogMenuEntryJson(int? Id, string? Name, string? Label, int? Visibility, bool? Default, int? Order, string? Args, int? WinpeId, string? Script)
{
    internal static FogMenuEntryJson From(FogPxeMenuEntry entry) =>
        new(entry.Id, entry.Name, entry.Description, entry.RegMenu, entry.Default, entry.Order, NullIfEmpty(entry.Args), entry.WinpeId is > 0 ? entry.WinpeId : null, NullIfEmpty(entry.Params));

    private static string? NullIfEmpty(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;
}

/// <summary>Liste les entrées du menu PXE.</summary>
internal sealed class FogMenuListCommand(IAnsiConsole console, ErrorConsole errors, FogConnector connector)
    : FogCommand<FogMenuListCommand.Settings>(console, errors, connector)
{
    internal sealed class Settings : FogQuerySettings
    {
    }

    protected override async Task<int> RunAsync(FogConnection connection, Settings settings, CancellationToken cancellationToken)
    {
        var entries = await ReadAllAsync(q => connection.Client.ListPxeMenuEntriesAsync(q, cancellationToken)).ConfigureAwait(false);
        entries = entries.OrderBy(e => e.Order ?? int.MaxValue).ThenBy(e => e.Id).ToList();
        if (settings.Json)
        {
            Console.WriteJson(entries.Select(FogMenuEntryJson.From));
            return ExitCodes.Success;
        }

        var table = ConsoleOutput.CreateTable("N°", "Nom", "Libellé", "Visible par", "Par défaut");
        foreach (var entry in entries)
        {
            table.AddTextRow(entry.Id?.ToString(CultureInfo.InvariantCulture), entry.Name, entry.Description, FogMenuVisibility.Describe(entry.RegMenu), entry.Default == true ? "oui" : null);
        }

        Console.WriteFull(table);
        return ExitCodes.Success;
    }
}

/// <summary>Crée ou modifie une entrée du menu PXE.</summary>
internal sealed class FogMenuSetCommand(IAnsiConsole console, ErrorConsole errors, FogConnector connector)
    : FogCommand<FogMenuSetCommand.Settings>(console, errors, connector)
{
    internal sealed class Settings : FogTaskSettings
    {
        [CommandArgument(0, "<nom>")]
        [Description("Nom de l'entrée ; elle est créée si elle n'existe pas.")]
        public string Name { get; set; } = string.Empty;

        [CommandOption("--label <TEXTE>")]
        [Description("Libellé affiché.")]
        public string? Label { get; set; }

        [CommandOption("--script <FICHIER>")]
        [Description("Script iPXE.")]
        public string? Script { get; set; }

        [CommandOption("--kernel-args <ARGUMENTS>")]
        [Description("Arguments du noyau de FOG (ex. mode=autoreg), au lieu d'un script.")]
        public string? KernelArguments { get; set; }

        [CommandOption("--winpe <NUMERO>")]
        [Description("WinPE déjà envoyé à FOG, au lieu d'un script.")]
        public int? Winpe { get; set; }

        [CommandOption("--visible <POSTES>")]
        [Description("tous, inconnus, enregistres, attente, debogage, avance, avance-connexion ou cachee.")]
        public string? Visible { get; set; }

        [CommandOption("--order <N>")]
        [Description("Rang dans le menu.")]
        public int? Order { get; set; }

        [CommandOption("--default")]
        [Description("Entrée choisie par défaut.")]
        public bool Default { get; set; }

        public override ValidationResult Validate() =>
            Visible is not null && FogMenuVisibility.Parse(Visible) is null ? ValidationResult.Error($"--visible attend : {FogMenuVisibility.Names}.")
            : Script is not null && !File.Exists(Script) ? ValidationResult.Error($"Fichier introuvable : {Script}")
            : base.Validate();
    }

    protected override async Task<int> RunAsync(FogConnection connection, Settings settings, CancellationToken cancellationToken)
    {
        var client = connection.Client;
        var existing = await client.FindPxeMenuEntryAsync(settings.Name, cancellationToken).ConfigureAwait(false);
        var definition = new FogPxeMenuEntryDefinition
        {
            Name = settings.Name,
            Description = settings.Label ?? existing?.Description,
            Params = settings.Script is null ? existing?.Params : await File.ReadAllTextAsync(settings.Script, cancellationToken).ConfigureAwait(false),
            Args = settings.KernelArguments ?? existing?.Args,
            WinpeId = settings.Winpe ?? (existing?.WinpeId is > 0 ? existing.WinpeId : null),
            RegMenu = settings.Visible is null ? existing?.RegMenu ?? FogPxeMenuVisibility.AllHosts : FogMenuVisibility.Parse(settings.Visible)!.Value,
            Order = settings.Order ?? existing?.Order,
            Default = settings.Default ? true : existing?.Default,
        };
        if (definition.Validate() is { Count: > 0 } problems)
        {
            throw new CliException(ExitCodes.InvalidArguments, string.Join(" ", problems));
        }

        var entry = existing?.Id is { } id
            ? await client.UpdatePxeMenuEntryAsync(id, definition, cancellationToken).ConfigureAwait(false)
            : await client.CreatePxeMenuEntryAsync(definition, cancellationToken).ConfigureAwait(false);
        if (settings.Json)
        {
            Console.WriteJson(FogMenuEntryJson.From(entry));
        }
        else
        {
            Console.WriteMarkupLine($"[green]Entrée « {settings.Name} » {(existing is null ? "créée" : "modifiée")}.[/]");
        }

        return ExitCodes.Success;
    }
}

/// <summary>Options d'une suppression sur le serveur.</summary>
internal sealed class FogDeleteSettings : FogTaskSettings
{
    [CommandArgument(0, "<nom>")]
    [Description("Nom ou numéro.")]
    public string Name { get; set; } = string.Empty;

    [CommandOption("-y|--yes")]
    [Description("Sans confirmation.")]
    public bool Yes { get; set; }
}

/// <summary>Suppression d'un objet désigné par son nom ou son numéro.</summary>
internal abstract class FogDeleteCommand(IAnsiConsole console, ErrorConsole errors, FogConnector connector) : FogCommand<FogDeleteSettings>(console, errors, connector)
{
    protected override void BeforeConnection(FogDeleteSettings settings) => Confirmation.EnsurePossible(Prompts, settings.Yes, "Ajoutez --yes.");

    protected override async Task<int> RunAsync(FogConnection connection, FogDeleteSettings settings, CancellationToken cancellationToken)
    {
        var (fogClass, id, title) = await FindAsync(connection.Client, settings.Name.Trim(), cancellationToken).ConfigureAwait(false);
        if (!settings.Yes && !await Confirmation.AskAsync(Prompts, $"Supprimer {title} ?", cancellationToken).ConfigureAwait(false))
        {
            return ExitCodes.Cancelled;
        }

        await connection.Client.DeleteAsync(fogClass, id, cancellationToken).ConfigureAwait(false);
        if (settings.Json)
        {
            Console.WriteJson(new { deleted = id });
        }
        else
        {
            Console.WriteMarkupLine($"[green]Supprimé : {title}.[/]");
        }

        return ExitCodes.Success;
    }

    protected abstract Task<(string FogClass, int Id, string Title)> FindAsync(FogApiClient client, string name, CancellationToken cancellationToken);

    protected static CliException Missing(string what, string name) => new(ExitCodes.RemoteServiceFailed, $"{what} FOG ne correspond à « {name} ».");
}

/// <summary>Supprime une entrée du menu PXE.</summary>
internal sealed class FogMenuDeleteCommand(IAnsiConsole console, ErrorConsole errors, FogConnector connector) : FogDeleteCommand(console, errors, connector)
{
    protected override async Task<(string FogClass, int Id, string Title)> FindAsync(FogApiClient client, string name, CancellationToken cancellationToken)
    {
        var entry = await client.FindPxeMenuEntryAsync(name, cancellationToken).ConfigureAwait(false)
                    ?? (FogNames.Number(name) is { } number ? await client.GetAsync<FogPxeMenuEntry>(FogClasses.PxeMenu, number, cancellationToken).ConfigureAwait(false) : null);
        return entry?.Id is { } id ? (FogClasses.PxeMenu, id, $"l'entrée « {entry.Name} »") : throw Missing("Aucune entrée du menu", name);
    }
}

// ----- Inscription des postes inconnus -----

/// <summary>Profil d'inscription en JSON.</summary>
internal sealed record FogRegistrationJson(
    int? Id,
    string? Slug,
    string? Name,
    string? Mask,
    int? NextNumber,
    int? ImageId,
    bool? Deploy,
    bool? Enabled,
    bool? Menu,
    bool? ProductKey)
{
    internal static FogRegistrationJson From(FogRegistrationProfile profile) => new(
        profile.Id, profile.Slug, profile.Name, profile.Mask, profile.NextNumber, profile.ImageId is > 0 ? profile.ImageId : null, profile.Deploy, profile.Enabled, profile.ManageMenu, profile.ProductKey);
}

/// <summary>Liste les profils d'inscription.</summary>
internal sealed class FogRegistrationListCommand(IAnsiConsole console, ErrorConsole errors, FogConnector connector)
    : FogCommand<FogRegistrationListCommand.Settings>(console, errors, connector)
{
    internal sealed class Settings : FogQuerySettings
    {
    }

    protected override async Task<int> RunAsync(FogConnection connection, Settings settings, CancellationToken cancellationToken)
    {
        var profiles = await connection.Client.ListRegistrationProfilesAsync(cancellationToken).ConfigureAwait(false);
        if (settings.Json)
        {
            Console.WriteJson(profiles.Select(FogRegistrationJson.From));
            return ExitCodes.Success;
        }

        var table = ConsoleOutput.CreateTable("N°", "Identifiant", "Nom", "Nom des postes", "Prochain", "Image", "Déploie", "État");
        foreach (var profile in profiles)
        {
            table.AddTextRow(
                profile.Id?.ToString(CultureInfo.InvariantCulture),
                profile.Slug,
                profile.Name,
                profile.Mask,
                profile.NextNumber?.ToString(CultureInfo.InvariantCulture),
                profile.ImageId is > 0 ? $"n° {profile.ImageId}" : null,
                profile.Deploy == true ? "oui" : "non",
                profile.Enabled == false ? "désactivé" : "actif");
        }

        Console.WriteFull(table);
        return ExitCodes.Success;
    }
}

/// <summary>Crée ou modifie un profil d'inscription.</summary>
internal sealed class FogRegistrationSetCommand(IAnsiConsole console, ErrorConsole errors, FogConnector connector)
    : FogCommand<FogRegistrationSetCommand.Settings>(console, errors, connector)
{
    internal sealed class Settings : FogTaskSettings
    {
        [CommandArgument(0, "<identifiant>")]
        [Description("Identifiant (minuscules, chiffres et tirets) ; créé s'il n'existe pas.")]
        public string Slug { get; set; } = string.Empty;

        [CommandOption("-n|--name <NOM>")]
        [Description("Nom affiché.")]
        public string? ProfileName { get; set; }

        [CommandOption("--mask <MODELE>")]
        [Description("Nom des postes : chaque * est un chiffre du numéro (PC-***).")]
        public string? Mask { get; set; }

        [CommandOption("--next <N>")]
        [Description("Premier numéro d'un nouveau profil.")]
        public int? NextNumber { get; set; }

        [CommandOption("--image <IMAGE>")]
        [Description("Image des postes (nom ou numéro).")]
        public string? Image { get; set; }

        [CommandOption("--deploy <CHOIX>")]
        [Description("Déploie l'image dès l'inscription (oui ou non).")]
        public string? Deploy { get; set; }

        [CommandOption("--menu <CHOIX>")]
        [Description("Entrée du profil dans le menu PXE (oui ou non).")]
        public string? Menu { get; set; }

        [CommandOption("--firmware-key <CHOIX>")]
        [Description("Enregistre la clé de produit lue dans le firmware (oui ou non).")]
        public string? FirmwareKey { get; set; }

        [CommandOption("--enabled <CHOIX>")]
        [Description("Profil actif (oui ou non).")]
        public string? IsEnabled { get; set; }

        internal bool ChangesMoreThanTheCounter => new[] { ProfileName, Mask, Image, Deploy, Menu, FirmwareKey, IsEnabled }.Any(v => v is not null);

        public override ValidationResult Validate() =>
            new[] { Deploy, Menu, FirmwareKey, IsEnabled }.FirstOrDefault(v => v is not null && YesNo(v) is null) is { } invalid
                ? ValidationResult.Error($"« {invalid} » : répondez oui ou non.")
                : base.Validate();
    }

    protected override async Task<int> RunAsync(FogConnection connection, Settings settings, CancellationToken cancellationToken)
    {
        var client = connection.Client;
        if (settings.Mask is not null && FogHostNames.RegistrationMaskError(settings.Mask) is { } problem)
        {
            Errors.WriteWarning(problem);
        }

        var image = settings.Image is null ? null : await FogNames.ImageAsync(client, settings.Image, cancellationToken).ConfigureAwait(false);
        var existing = (await client.ListRegistrationProfilesAsync(cancellationToken).ConfigureAwait(false))
            .FirstOrDefault(p => string.Equals(p.Slug, settings.Slug, StringComparison.OrdinalIgnoreCase));
        var profile = new FogRegistrationProfile
        {
            Slug = existing is null ? settings.Slug : null,
            Name = settings.ProfileName ?? (existing is null ? settings.Slug : null),
            Mask = settings.Mask,
            NextNumber = settings.NextNumber,
            ImageId = image?.Id,
            Deploy = YesNo(settings.Deploy),
            ManageMenu = YesNo(settings.Menu),
            ProductKey = YesNo(settings.FirmwareKey),
            Enabled = YesNo(settings.IsEnabled) ?? (existing is null ? true : null),
        };
        var saved = existing?.Id is { } id
            ? await client.UpdateAsync(FogClasses.RegistrationProfile, id, profile, cancellationToken).ConfigureAwait(false)
            : await client.CreateAsync(FogClasses.RegistrationProfile, profile, cancellationToken).ConfigureAwait(false);

        // FOG ne prend le compteur qu'à la création du profil et rend celui qu'il a gardé.
        var keptNumber = existing is not null && settings.NextNumber is { } asked && saved.NextNumber is { } next && next != asked ? saved.NextNumber : null;
        if (settings.Json)
        {
            Console.WriteJson(FogRegistrationJson.From(saved));
        }
        else if (keptNumber is null || settings.ChangesMoreThanTheCounter)
        {
            Console.WriteMarkupLine($"[green]Profil « {settings.Slug} » {(existing is null ? "créé" : "modifié")}.[/]");
        }

        if (keptNumber is { } kept)
        {
            Errors.WriteWarning($"prochain numéro toujours à {kept} : celui d'un profil existant ne se change que dans la page web de FOG.");
            return ExitCodes.CompletedWithErrors;
        }

        return ExitCodes.Success;
    }

    private static bool? YesNo(string? text) => text?.Trim().ToLowerInvariant() switch
    {
        "oui" or "o" or "yes" or "true" or "1" => true,
        "non" or "n" or "no" or "false" or "0" => false,
        _ => null,
    };
}

/// <summary>Supprime un profil d'inscription.</summary>
internal sealed class FogRegistrationDeleteCommand(IAnsiConsole console, ErrorConsole errors, FogConnector connector) : FogDeleteCommand(console, errors, connector)
{
    protected override async Task<(string FogClass, int Id, string Title)> FindAsync(FogApiClient client, string name, CancellationToken cancellationToken)
    {
        var profiles = await client.ListRegistrationProfilesAsync(cancellationToken).ConfigureAwait(false);
        var profile = profiles.FirstOrDefault(p => string.Equals(p.Slug, name, StringComparison.OrdinalIgnoreCase))
                      ?? profiles.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
                      ?? profiles.FirstOrDefault(p => p.Id is { } number && number == FogNames.Number(name));
        return profile?.Id is { } id ? (FogClasses.RegistrationProfile, id, $"le profil « {profile.Slug} »") : throw Missing("Aucun profil d'inscription", name);
    }
}

// ----- API libre -----

/// <summary>Requête libre sur l'API de FOG.</summary>
internal sealed class FogApiCommand(IAnsiConsole console, ErrorConsole errors, FogConnector connector, IStandardInput input)
    : FogCommand<FogApiCommand.Settings>(console, errors, connector)
{
    private static readonly string[] Methods = ["get", "post", "put", "delete"];

    internal sealed class Settings : FogTaskSettings
    {
        [CommandArgument(0, "<méthode>")]
        [Description("get, post, put ou delete.")]
        public string Method { get; set; } = string.Empty;

        [CommandArgument(1, "<classe>")]
        [Description("Classe de l'API (host, image, snapin, setting…), ou chemin (task/current).")]
        public string FogClass { get; set; } = string.Empty;

        [CommandArgument(2, "[numéro]")]
        [Description("Numéro de l'objet.")]
        public int? Id { get; set; }

        [CommandArgument(3, "[action]")]
        [Description("Action sur l'objet (task, cancel…).")]
        public string? Action { get; set; }

        [CommandOption("--data <JSON>")]
        [Description("Corps JSON, ou @fichier. Par défaut : l'entrée standard redirigée.")]
        public string? Data { get; set; }

        [CommandOption("--filter <CHAMP=VALEUR>")]
        [Description("Critère d'une liste ; répétable.")]
        public string[] Filters { get; set; } = [];

        public override ValidationResult Validate() =>
            !Methods.Contains(Method, StringComparer.OrdinalIgnoreCase) ? ValidationResult.Error("La méthode est get, post, put ou delete.")
            : Filters.Any(f => f.IndexOf('=', StringComparison.Ordinal) < 1) ? ValidationResult.Error("--filter attend CHAMP=VALEUR.")
            : Filters.Length > 0 && !IsList ? ValidationResult.Error("--filter s'utilise avec get, sans numéro.")
            : base.Validate();

        internal bool IsList => Id is null && Method.Equals("get", StringComparison.OrdinalIgnoreCase);
    }

    protected override async Task<int> RunAsync(FogConnection connection, Settings settings, CancellationToken cancellationToken)
    {
        if (settings.IsList && !settings.FogClass.Contains('/', StringComparison.Ordinal))
        {
            // Une liste est rendue entière, toutes pages réunies.
            var query = new FogQuery { Length = 500 };
            foreach (var filter in settings.Filters)
            {
                var separator = filter.IndexOf('=', StringComparison.Ordinal);
                query.Where(filter[..separator], filter[(separator + 1)..]);
            }

            var rows = await connection.Client.ListAllAsync<JsonElement>(settings.FogClass, query, cancellationToken).ConfigureAwait(false);
            Console.WriteJson(rows);
            return ExitCodes.Success;
        }

        var method = HttpMethod.Parse(settings.Method.ToUpperInvariant());
        var body = method == HttpMethod.Post || method == HttpMethod.Put ? await ReadBodyAsync(settings.Data, cancellationToken).ConfigureAwait(false) : null;
        var answer = await connection.Client.SendAsync(method, settings.FogClass, settings.Id, body, settings.Action, cancellationToken).ConfigureAwait(false);
        if (answer is { } json)
        {
            Console.WriteJson(json);
        }

        return ExitCodes.Success;
    }

    private async Task<JsonNode?> ReadBodyAsync(string? data, CancellationToken cancellationToken)
    {
        string text;
        if (data is ['@', .. var path])
        {
            text = File.Exists(path)
                ? await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false)
                : throw new CliException(ExitCodes.InvalidArguments, $"Fichier introuvable : {path}");
        }
        else
        {
            text = data ?? (input.IsRedirected ? input.ReadToEnd(cancellationToken) : string.Empty);
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(text);
        }
        catch (JsonException ex)
        {
            throw new CliException(ExitCodes.InvalidArguments, $"Le corps n'est pas du JSON : {ex.Message}", inner: ex);
        }
    }
}
