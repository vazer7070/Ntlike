using System.ComponentModel;
using System.Globalization;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Deployment.Fog.Registration;
using Ntlike.Core.Security;
using Ntlike.Core.Unattend;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Deploy;

/// <summary>Objets du serveur désignés par leur nom ou leur numéro.</summary>
internal static class FogNames
{
    public static async Task<FogImage> ImageAsync(FogApiClient client, string text, CancellationToken cancellationToken) =>
        await client.FindImageByNameAsync(text.Trim(), cancellationToken).ConfigureAwait(false)
        ?? (Number(text) is { } id ? await client.GetImageAsync(id, cancellationToken).ConfigureAwait(false) : null)
        ?? throw Missing("Aucune image FOG", text);

    public static async Task<FogGroup> GroupAsync(FogApiClient client, string text, CancellationToken cancellationToken) =>
        await FindGroupAsync(client, text, cancellationToken).ConfigureAwait(false) ?? throw Missing("Aucun groupe FOG", text);

    public static async Task<FogSnapin> SnapinAsync(FogApiClient client, string text, CancellationToken cancellationToken) =>
        await client.FindSnapinByNameAsync(text.Trim(), cancellationToken).ConfigureAwait(false)
        ?? (Number(text) is { } id ? await client.GetSnapinAsync(id, cancellationToken).ConfigureAwait(false) : null)
        ?? throw Missing("Aucun snapin FOG", text);

    /// <summary>Numéros des groupes ; un groupe absent est créé.</summary>
    public static async Task<List<int>> GroupsAsync(FogApiClient client, IEnumerable<string> names, CancellationToken cancellationToken)
    {
        var result = new List<int>();
        foreach (var name in names.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var group = await FindGroupAsync(client, name, cancellationToken).ConfigureAwait(false)
                        ?? await client.CreateGroupAsync(new FogGroupDefinition { Name = name.Trim() }, cancellationToken).ConfigureAwait(false);
            result.Add(group.Id ?? throw Missing("Aucun groupe FOG", name));
        }

        return result;
    }

    public static async Task<List<int>> SnapinsAsync(FogApiClient client, IEnumerable<string> names, CancellationToken cancellationToken)
    {
        var result = new List<int>();
        foreach (var name in names)
        {
            result.Add((await SnapinAsync(client, name, cancellationToken).ConfigureAwait(false)).Id!.Value);
        }

        return result;
    }

    public static int? Number(string text) => int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0 ? id : null;

    private static async Task<FogGroup?> FindGroupAsync(FogApiClient client, string text, CancellationToken cancellationToken) =>
        await client.FindGroupByNameAsync(text.Trim(), cancellationToken).ConfigureAwait(false)
        ?? (Number(text) is { } id ? await client.GetGroupAsync(id, cancellationToken).ConfigureAwait(false) : null);

    private static CliException Missing(string what, string text) => new(ExitCodes.RemoteServiceFailed, $"{what} ne correspond à « {text.Trim()} ».");
}

/// <summary>Propriétés d'un hôte données par les options.</summary>
internal abstract class FogHostChangeSettings : FogTaskSettings
{
    [CommandOption("--mac <ADRESSE>")]
    [Description("Adresse MAC ; répétable.")]
    public string[] Macs { get; set; } = [];

    [CommandOption("--description <TEXTE>")]
    [Description("Description.")]
    public string? HostDescription { get; set; }

    [CommandOption("--image <IMAGE>")]
    [Description("Image (nom ou numéro).")]
    public string? Image { get; set; }

    [CommandOption("--group <GROUPE>")]
    [Description("Groupe à rejoindre, créé s'il manque ; répétable.")]
    public string[] Groups { get; set; } = [];

    [CommandOption("--snapin <SNAPIN>")]
    [Description("Snapin à associer (nom ou numéro) ; répétable.")]
    public string[] Snapins { get; set; } = [];

    [CommandOption("--domain <DOMAINE>")]
    [Description("Domaine que le client FOG fait rejoindre.")]
    public string? Domain { get; set; }

    [CommandOption("--ou <DN>")]
    [Description("Unité d'organisation.")]
    public string? OrganizationalUnit { get; set; }

    [CommandOption("--domain-user <COMPTE>")]
    [Description("Compte de jonction.")]
    public string? DomainUser { get; set; }

    [CommandOption("--domain-password-env <VARIABLE>")]
    [Description("Variable d'environnement du mot de passe de jonction.")]
    public string? DomainPasswordVariable { get; set; }

    [CommandOption("--product-key-env <VARIABLE>")]
    [Description("Variable d'environnement de la clé de produit.")]
    public string? ProductKeyVariable { get; set; }

    [CommandOption("--enforce")]
    [Description("Impose le nom et la jonction même si une session est ouverte.")]
    public bool Enforce { get; set; }

    internal SecretValue? DomainPassword => FromVariable(DomainPasswordVariable);

    internal SecretValue? ProductKey => FromVariable(ProductKeyVariable);

    public override ValidationResult Validate() =>
        Macs.FirstOrDefault(m => !FogMacAddress.TryNormalize(m, out _)) is { } invalid
            ? ValidationResult.Error($"Adresse MAC invalide : « {invalid} » (ex. AA-BB-CC-DD-EE-FF).")
            : base.Validate();

    private static SecretValue? FromVariable(string? name) => string.IsNullOrWhiteSpace(name) ? null : SecretValue.FromEnvironment(name.Trim());
}

/// <summary>Affichage commun du résultat d'une création ou d'une modification.</summary>
internal abstract class FogHostChangeCommand<TSettings>(IAnsiConsole console, ErrorConsole errors, FogConnector connector) : FogCommand<TSettings>(console, errors, connector)
    where TSettings : FogTaskSettings
{
    protected async Task<int> ShowAsync(FogApiClient client, TSettings settings, int id, string text, CancellationToken cancellationToken)
    {
        if (!settings.Json)
        {
            Console.WriteMarkupLine($"[green]{text}[/]");
            return ExitCodes.Success;
        }

        var host = await FogTasks.TryGetAsync(() => client.GetHostAsync(id, cancellationToken)).ConfigureAwait(false);
        Console.WriteJson(FogHostJson.From(host ?? new FogHost { Id = id }));
        return ExitCodes.Success;
    }
}

/// <summary>Enregistre un hôte.</summary>
internal sealed class FogHostCreateCommand(IAnsiConsole console, ErrorConsole errors, FogConnector connector)
    : FogHostChangeCommand<FogHostCreateCommand.Settings>(console, errors, connector)
{
    internal sealed class Settings : FogHostChangeSettings
    {
        [CommandArgument(0, "<nom>")]
        [Description("Nom du poste (15 caractères au plus).")]
        public string Name { get; set; } = string.Empty;

        public override ValidationResult Validate() =>
            FogHostNames.Validate(Name) is { } problem ? ValidationResult.Error(problem)
            : Macs.Length == 0 ? ValidationResult.Error("Indiquez au moins une adresse avec --mac.")
            : base.Validate();
    }

    protected override async Task<int> RunAsync(FogConnection connection, Settings settings, CancellationToken cancellationToken)
    {
        var client = connection.Client;
        var image = settings.Image is null ? null : await FogNames.ImageAsync(client, settings.Image, cancellationToken).ConfigureAwait(false);
        var snapins = await FogNames.SnapinsAsync(client, settings.Snapins, cancellationToken).ConfigureAwait(false);
        var groups = await FogNames.GroupsAsync(client, settings.Groups, cancellationToken).ConfigureAwait(false);
        var host = await client.RegisterHostAsync(
            new FogHostRegistration
            {
                Name = settings.Name,
                Macs = settings.Macs,
                Description = settings.HostDescription,
                ImageId = image?.Id,
                Enforce = settings.Enforce ? true : null,
                UseAd = settings.Domain is null ? null : true,
                AdDomain = settings.Domain,
                AdOu = settings.OrganizationalUnit,
                AdUser = settings.DomainUser,
                AdPassword = settings.DomainPassword,
                ProductKey = settings.ProductKey,
                Groups = groups.Count == 0 ? null : groups,
                Snapins = snapins.Count == 0 ? null : snapins,
            },
            cancellationToken).ConfigureAwait(false);
        return await ShowAsync(client, settings, host.Id ?? 0, $"Hôte {settings.Name} (n° {host.Id}) créé.", cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>Modifie un hôte : seules les options données changent.</summary>
internal sealed class FogHostEditCommand(IAnsiConsole console, ErrorConsole errors, FogConnector connector)
    : FogHostChangeCommand<FogHostEditCommand.Settings>(console, errors, connector)
{
    internal sealed class Settings : FogHostChangeSettings
    {
        [CommandArgument(0, "<hôte>")]
        [Description("Hôte : nom, adresse MAC ou numéro.")]
        public string HostKey { get; set; } = string.Empty;

        [CommandOption("-n|--name <NOM>")]
        [Description("Nouveau nom.")]
        public string? NewName { get; set; }

        [CommandOption("--remove-group <GROUPE>")]
        [Description("Groupe à quitter ; répétable.")]
        public string[] RemovedGroups { get; set; } = [];

        [CommandOption("--remove-snapin <SNAPIN>")]
        [Description("Snapin à dissocier ; répétable.")]
        public string[] RemovedSnapins { get; set; } = [];

        [CommandOption("--ignore-mac <ADRESSE>")]
        [Description("Adresse d'un dock, ou préfixe, que FOG ignore pour l'imagerie et l'agent ; répétable.")]
        public string[] IgnoredMacs { get; set; } = [];

        [CommandOption("--no-domain")]
        [Description("Arrête la jonction au domaine par le client FOG.")]
        public bool NoDomain { get; set; }

        internal bool ChangesHost => NewName is not null || Macs.Length > 0 || HostDescription is not null || Image is not null || Domain is not null || OrganizationalUnit is not null
            || DomainUser is not null || DomainPassword is not null || ProductKey is not null || Enforce || NoDomain;

        public override ValidationResult Validate()
        {
            if (NewName is not null && FogHostNames.Validate(NewName) is { } problem)
            {
                return ValidationResult.Error(problem);
            }

            if (FogHostImportCommand.InvalidAddress(IgnoredMacs) is { } address)
            {
                return address;
            }

            if (NoDomain && Domain is not null)
            {
                return ValidationResult.Error("--domain et --no-domain ne s'utilisent pas ensemble.");
            }

            return ChangesHost || Groups.Length + Snapins.Length + RemovedGroups.Length + RemovedSnapins.Length + IgnoredMacs.Length > 0
                ? base.Validate()
                : ValidationResult.Error("Indiquez ce qui change (--name, --image, --group…).");
        }
    }

    protected override async Task<int> RunAsync(FogConnection connection, Settings settings, CancellationToken cancellationToken)
    {
        var client = connection.Client;
        var host = await FogTasks.FindHostAsync(client, settings.HostKey, cancellationToken).ConfigureAwait(false);
        var id = host.Id!.Value;

        // Tous les noms sont vérifiés avant la première écriture.
        var image = settings.Image is null ? null : await FogNames.ImageAsync(client, settings.Image, cancellationToken).ConfigureAwait(false);
        var added = await FogNames.SnapinsAsync(client, settings.Snapins, cancellationToken).ConfigureAwait(false);
        var removed = await FogNames.SnapinsAsync(client, settings.RemovedSnapins, cancellationToken).ConfigureAwait(false);
        var left = new List<int>();
        foreach (var name in settings.RemovedGroups)
        {
            left.Add((await FogNames.GroupAsync(client, name, cancellationToken).ConfigureAwait(false)).Id!.Value);
        }

        if (settings.ChangesHost)
        {
            await client.UpdateHostAsync(
                id,
                new FogHostUpdate
                {
                    Name = settings.NewName,
                    Macs = settings.Macs.Length == 0 ? null : settings.Macs,
                    Description = settings.HostDescription,
                    ImageId = image?.Id,
                    Enforce = settings.Enforce ? true : null,
                    UseAd = settings.NoDomain ? false : settings.Domain is null ? null : true,
                    AdDomain = settings.Domain,
                    AdOu = settings.OrganizationalUnit,
                    AdUser = settings.DomainUser,
                    AdPassword = settings.DomainPassword,
                    ProductKey = settings.ProductKey,
                },
                cancellationToken).ConfigureAwait(false);
        }

        if (settings.IgnoredMacs.Length > 0)
        {
            try
            {
                if ((await FogDocks.IgnoreAsync(client, id, settings.IgnoredMacs, cancellationToken).ConfigureAwait(false)).Count == 0)
                {
                    Errors.WriteWarning($"{host.Name} : aucune autre adresse à ignorer.");
                }
            }
            catch (InvalidOperationException ex)
            {
                throw new CliException(ExitCodes.RemoteServiceFailed, ex.Message, null, ex);
            }
        }

        foreach (var group in await FogNames.GroupsAsync(client, settings.Groups, cancellationToken).ConfigureAwait(false))
        {
            await client.AddHostsToGroupAsync(group, [id], cancellationToken).ConfigureAwait(false);
        }

        foreach (var group in left)
        {
            await client.RemoveHostsFromGroupAsync(group, [id], cancellationToken).ConfigureAwait(false);
        }

        if (added.Count > 0)
        {
            await client.AddSnapinsToHostsAsync([id], added, cancellationToken).ConfigureAwait(false);
        }

        if (removed.Count > 0)
        {
            var links = await client.ListAllAsync<FogSnapinLink>(FogClasses.SnapinAssociation, new FogQuery().Where("hostID", id.ToString(CultureInfo.InvariantCulture)), cancellationToken).ConfigureAwait(false);
            foreach (var link in links.Where(l => l.HostId == id && l.SnapinId is { } snapin && removed.Contains(snapin)))
            {
                await client.DeleteAsync(FogClasses.SnapinAssociation, link.Id!.Value, cancellationToken).ConfigureAwait(false);
            }
        }

        return await ShowAsync(client, settings, id, $"Hôte {settings.NewName ?? host.Name} modifié.", cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>Supprime des hôtes.</summary>
internal sealed class FogHostDeleteCommand(IAnsiConsole console, ErrorConsole errors, FogConnector connector)
    : FogCommand<FogHostDeleteCommand.Settings>(console, errors, connector)
{
    internal sealed class Settings : FogTaskSettings
    {
        [CommandArgument(0, "<hôte>")]
        [Description("Hôte : nom, adresse MAC ou numéro ; répétable.")]
        public string[] HostKeys { get; set; } = [];

        [CommandOption("-y|--yes")]
        [Description("Sans confirmation.")]
        public bool Yes { get; set; }
    }

    protected override void BeforeConnection(Settings settings) => Confirmation.EnsurePossible(Prompts, settings.Yes, "Ajoutez --yes.");

    protected override async Task<int> RunAsync(FogConnection connection, Settings settings, CancellationToken cancellationToken)
    {
        var hosts = new List<FogHost>();
        foreach (var key in settings.HostKeys)
        {
            hosts.Add(await FogTasks.FindHostAsync(connection.Client, key, cancellationToken).ConfigureAwait(false));
        }

        hosts = hosts.DistinctBy(h => h.Id).ToList();
        if (!settings.Yes && !await Confirmation.AskAsync(Prompts, $"Supprimer {string.Join(", ", hosts.Select(h => h.Name))} ?", cancellationToken).ConfigureAwait(false))
        {
            return ExitCodes.Cancelled;
        }

        foreach (var host in hosts)
        {
            await connection.Client.DeleteHostAsync(host.Id!.Value, cancellationToken).ConfigureAwait(false);
            if (!settings.Json)
            {
                Console.WriteMarkupLine($"[green]Hôte {host.Name} supprimé.[/]");
            }
        }

        if (settings.Json)
        {
            Console.WriteJson(hosts.Select(FogHostJson.From));
        }

        return ExitCodes.Success;
    }
}

/// <summary>Ligne d'un import en JSON.</summary>
internal sealed record FogHostImportJson(
    int Line,
    FogHostImportAction Action,
    string Name,
    IReadOnlyList<string> Macs,
    string? Image,
    IReadOnlyList<string>? Groups,
    int? Id,
    string? ExistingName,
    string? Problem,
    string? Disk = null);

/// <summary>Enregistre les hôtes d'un fichier CSV.</summary>
internal sealed class FogHostImportCommand(IAnsiConsole console, ErrorConsole errors, FogConnector connector)
    : FogCommand<FogHostImportCommand.Settings>(console, errors, connector)
{
    private static readonly (string Name, FogHostField Field)[] Fields =
    [
        ("nom", FogHostField.Name), ("mac", FogHostField.Macs), ("description", FogHostField.Description), ("image", FogHostField.Image),
        ("groupes", FogHostField.Groups), ("snapins", FogHostField.Snapins), ("domaine", FogHostField.Domain), ("ou", FogHostField.OrganizationalUnit),
        ("disque", FogHostField.Disk),
    ];

    internal sealed class Settings : FogTaskSettings
    {
        [CommandArgument(0, "<csv>")]
        [Description("Fichier CSV : nom, adresse MAC, image, groupes, snapins, domaine, disque…")]
        public string CsvPath { get; set; } = string.Empty;

        [CommandOption("--column <CHAMP=COLONNE>")]
        [Description("Titre ou rang de la colonne d'un champ (nom, mac, description, image, groupes, snapins, domaine, ou, disque) ; répétable.")]
        public string[] Columns { get; set; } = [];

        [CommandOption("--mac-prefix <PRÉFIXE>")]
        [Description("Impose un nom composé de 1 à 3 lettres, chiffres ou tirets, puis des 12 chiffres hexadécimaux de la première MAC.")]
        public string? MacNamePrefix { get; set; }

        [CommandOption("--update")]
        [Description("Met à jour les hôtes déjà enregistrés.")]
        public bool Update { get; set; }

        [CommandOption("--image <IMAGE>")]
        [Description("Image des lignes qui n'en nomment pas (nom ou numéro).")]
        public string? Image { get; set; }

        [CommandOption("--group <GROUPE>")]
        [Description("Groupe ajouté à tous les hôtes, créé s'il manque ; répétable.")]
        public string[] Groups { get; set; } = [];

        [CommandOption("--ignore-mac <ADRESSE>")]
        [Description("Adresse d'un dock, ou préfixe de constructeur, que FOG ignore ; répétable. Par défaut : ceux du preset.")]
        public string[] IgnoredMacs { get; set; } = [];

        [CommandOption("--what-if")]
        [Description("Contrôle les lignes, sans rien écrire.")]
        public bool WhatIf { get; set; }

        [CommandOption("-y|--yes")]
        [Description("Sans confirmation.")]
        public bool Yes { get; set; }

        public override ValidationResult Validate() =>
            !File.Exists(CsvPath) ? ValidationResult.Error($"Fichier introuvable : {CsvPath}")
            : MacNamePrefix is not null && !FogHostImportOptions.IsValidMacNamePrefix(MacNamePrefix) ? ValidationResult.Error("--mac-prefix attend 1 à 3 lettres, chiffres ou tirets, dont une lettre et sans tiret au début.")
            : InvalidAddress(IgnoredMacs) is { } address ? address
            : Columns.FirstOrDefault(c => ParseColumn(c) is null) is { } invalid ? ValidationResult.Error($"--column attend CHAMP=COLONNE : « {invalid} ».")
            : base.Validate();
    }

    protected override void BeforeConnection(Settings settings)
    {
        if (!settings.WhatIf)
        {
            Confirmation.EnsurePossible(Prompts, settings.Yes, "Ajoutez --yes, ou --what-if pour contrôler seulement.");
        }
    }

    protected override async Task<int> RunAsync(FogConnection connection, Settings settings, CancellationToken cancellationToken)
    {
        var client = connection.Client;
        var csv = FogHostCsv.Parse(StandardInput.Decode(await File.ReadAllBytesAsync(settings.CsvPath, cancellationToken).ConfigureAwait(false), System.Text.CodePagesEncodingProvider.Instance.GetEncoding(1252)!));
        var image = settings.Image is null ? null : await FogNames.ImageAsync(client, settings.Image, cancellationToken).ConfigureAwait(false);
        var rows = await FogHostImporter.CheckAsync(
            client,
            csv,
            new FogHostImportOptions
            {
                Mapping = Mapping(csv, settings.Columns),
                UpdateExisting = settings.Update,
                MacNamePrefix = settings.MacNamePrefix,
                DefaultImageId = image?.Id,
                Groups = settings.Groups,
                IgnoredAddresses = settings.IgnoredMacs.Length > 0 ? settings.IgnoredMacs : connection.Preset.Unattend.ComputerNameIgnoredAddresses ?? [],
            },
            cancellationToken).ConfigureAwait(false);
        var changes = rows.Count(r => r.Action is FogHostImportAction.Create or FogHostImportAction.Update);
        if (FogHostImporter.DescribeIgnored(rows) is { } ignored)
        {
            Errors.WriteWarning(ignored);
        }

        var results = new List<FogHostImportResult>();
        if (!settings.WhatIf && changes > 0)
        {
            if (!settings.Yes)
            {
                Write(Prompts, rows, results);
                if (!await Confirmation.AskAsync(Prompts, $"Enregistrer {changes} hôte(s) ?", cancellationToken).ConfigureAwait(false))
                {
                    return ExitCodes.Cancelled;
                }
            }

            results.AddRange(await FogHostImporter.ApplyAsync(client, rows, null, cancellationToken).ConfigureAwait(false));
        }

        if (settings.Json)
        {
            Console.WriteJson(rows.Select(r =>
            {
                var result = results.FirstOrDefault(x => x.Row == r);
                return new FogHostImportJson(r.Line, r.Action, r.Name, r.Macs, r.ImageName, r.Groups.Count == 0 ? null : r.Groups, result?.HostId ?? r.ExistingId, r.ExistingName, r.Problem ?? result?.Error, r.Disk);
            }));
        }
        else
        {
            Write(Console, rows, results);
        }

        return results.Any(r => r.Error is not null) ? ExitCodes.CompletedWithErrors
            : rows.Any(r => r.Action == FogHostImportAction.Invalid) ? ExitCodes.ValidationFailed
            : ExitCodes.Success;
    }

    private static void Write(IAnsiConsole console, IReadOnlyList<FogHostImportRow> rows, List<FogHostImportResult> results)
    {
        var table = ConsoleOutput.CreateTable("Ligne", "Nom", "Adresse MAC", "Image", "Groupes", "État");
        foreach (var row in rows)
        {
            var result = results.FirstOrDefault(r => r.Row == row);
            table.AddTextRow(
                row.Line.ToString(CultureInfo.InvariantCulture),
                row.Name,
                string.Join(' ', row.Macs),
                row.ImageName ?? row.ImageId?.ToString(CultureInfo.InvariantCulture),
                string.Join(", ", row.Groups),
                (row.Action, result) switch
                {
                    (_, { Error: { } error }) => "échec : " + error,
                    (FogHostImportAction.Invalid, _) => row.Problem,
                    (FogHostImportAction.Skip, _) => "déjà enregistré" + (row.ExistingName is null ? string.Empty : $" : {row.ExistingName}"),
                    (FogHostImportAction.Create, null) => "à créer",
                    (FogHostImportAction.Create, _) => "créé",
                    (_, null) => row.ExistingName is null ? "à mettre à jour" : $"à renommer : {row.ExistingName} → {row.Name}",
                    _ when row.ExistingName is not null => $"renommé : {row.ExistingName} → {row.Name}",
                    _ => "mis à jour",
                });
        }

        console.WriteFull(table);
    }

    /// <summary>Erreur de la première entrée qui n'est ni une adresse ni un préfixe ; null si toutes conviennent.</summary>
    internal static ValidationResult? InvalidAddress(string[] entries) =>
        entries.FirstOrDefault(e => NetworkAddress.Digits(e) is not { Length: >= NetworkAddress.VendorLength }) is { } invalid
            ? ValidationResult.Error($"--ignore-mac attend une adresse ou un préfixe de six chiffres (ex. 00-50-B6) : « {invalid} ».")
            : null;

    private static Dictionary<FogHostField, int> Mapping(FogHostCsv csv, string[] columns)
    {
        var mapping = new Dictionary<FogHostField, int>(csv.SuggestMapping());
        foreach (var (field, column) in columns.Select(c => ParseColumn(c)!.Value))
        {
            var index = csv.Headers.ToList().FindIndex(h => string.Equals(h, column, StringComparison.CurrentCultureIgnoreCase));
            if (index < 0)
            {
                index = FogNames.Number(column) is { } rank && rank <= csv.Headers.Count
                    ? rank - 1
                    : throw new CliException(ExitCodes.InvalidArguments, $"Colonne « {column} » absente du fichier.", "Colonnes : " + string.Join(", ", csv.Headers));
            }

            mapping[field] = index;
        }

        return mapping;
    }

    private static (FogHostField Field, string Column)? ParseColumn(string text)
    {
        var separator = text.IndexOf('=', StringComparison.Ordinal);
        if (separator <= 0 || separator == text.Length - 1)
        {
            return null;
        }

        var name = text[..separator].Trim();
        var field = Fields.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));
        return field.Name is null ? null : (field.Field, text[(separator + 1)..].Trim());
    }
}

/// <summary>Association d'un snapin à un hôte (<c>/snapinassociation</c>).</summary>
internal sealed class FogSnapinLink : FogEntity
{
    [System.Text.Json.Serialization.JsonPropertyName("hostID")]
    public int? HostId { get; set; }

    [System.Text.Json.Serialization.JsonPropertyName("snapinID")]
    public int? SnapinId { get; set; }
}
