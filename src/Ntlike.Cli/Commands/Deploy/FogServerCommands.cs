using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Deployment.Fog.Registration;
using Ntlike.Core.Execution;
using Ntlike.Core.Presets;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Deploy;

/// <summary>Authentification utilisée auprès de l'API FOG.</summary>
internal enum FogAuthentication
{
    /// <summary>Aucune : seules les routes publiques répondent.</summary>
    None,

    /// <summary>Jeton porteur.</summary>
    Bearer,

    /// <summary>Client OAuth 2.</summary>
    OAuth,

    /// <summary>Jeton global et jeton de l'utilisateur.</summary>
    LegacyTokens,
}

/// <summary>Résultat de <c>fog test --json</c>.</summary>
internal sealed record FogConnectionJson
{
    public required string Server { get; init; }

    public required string ApiUrl { get; init; }

    public string? Version { get; init; }

    /// <summary>Connexion chiffrée (HTTPS).</summary>
    public required bool Encrypted { get; init; }

    public required FogCertificateCheck Certificate { get; init; }

    public required FogAuthentication Authentication { get; init; }

    /// <summary>Vrai si le serveur a accepté le jeton.</summary>
    public required bool Authenticated { get; init; }

    /// <summary>Réglage <c>FOG_HOST_IDENTIFY_SMBIOS</c> : un dock partagé confond-il deux ordinateurs ? Absent s'il n'est pas lisible.</summary>
    public FogSmbiosIdentity? SmbiosIdentity { get; init; }

    /// <summary>Compte reconnu par le serveur, tel qu'il le décrit (jamais de jeton).</summary>
    public IReadOnlyDictionary<string, string>? Identity { get; init; }
}

/// <summary>Teste la connexion au serveur FOG : version, chiffrement et validité du jeton.</summary>
internal sealed class FogTestCommand(IAnsiConsole console, ErrorConsole errors, FogConnector connector)
    : FogCommand<FogTestCommand.Settings>(console, errors, connector)
{
    /// <summary>Champs jamais affichés, même si le serveur les renvoie.</summary>
    private static readonly string[] SensitiveNames = ["token", "secret", "pass", "key", "hash", "session", "cookie"];

    internal sealed class Settings : FogQuerySettings
    {
    }

    protected override bool AllowAnonymous => true;

    protected override async Task<int> RunAsync(FogConnection connection, Settings settings, CancellationToken cancellationToken)
    {
        var info = await connection.Client.TestConnectionAsync(cancellationToken).ConfigureAwait(false);
        var identity = new Dictionary<string, string>(StringComparer.Ordinal);
        if (info.Identity is { } element)
        {
            ReadIdentity(element, string.Empty, connection.CreateMasker(), identity);
        }

        var authentication = connection.Credentials switch
        {
            null => FogAuthentication.None,
            FogOAuthClientCredentials => FogAuthentication.OAuth,
            FogLegacyTokenCredentials => FogAuthentication.LegacyTokens,
            _ => FogAuthentication.Bearer,
        };
        var docks = info.Identity is null ? null : await ReadIdentityModeAsync(connection.Client, cancellationToken).ConfigureAwait(false);
        if (settings.Json)
        {
            Console.WriteJson(new FogConnectionJson
            {
                Server = connection.Server.ServerUrl,
                ApiUrl = connection.Server.ApiBaseUri.ToString(),
                Version = info.Version,
                Encrypted = connection.Server.IsHttps,
                Certificate = connection.Certificate,
                Authentication = authentication,
                Authenticated = info.Identity is not null,
                SmbiosIdentity = docks,
                Identity = identity.Count == 0 ? null : identity,
            });
            return ExitCodes.Success;
        }

        var table = ConsoleOutput.CreatePropertyTable();
        table.AddTextRow("Serveur", connection.Server.ServerUrl);
        table.AddTextRow("Version de FOG", info.Version ?? "non indiquée par le serveur");
        table.AddTextRow("Connexion", connection.Certificate switch
        {
            FogCertificateCheck.None => "HTTP, non chiffrée",
            FogCertificateCheck.Pinned => "HTTPS, autorité de FOG épinglée",
            FogCertificateCheck.Ignored => "HTTPS, certificat non vérifié",
            _ => "HTTPS, certificat vérifié par le système",
        });
        table.AddTextRow("Authentification", authentication switch
        {
            FogAuthentication.None => "aucune",
            FogAuthentication.OAuth => "client OAuth accepté",
            FogAuthentication.LegacyTokens => "jetons global et utilisateur acceptés",
            _ => "jeton porteur accepté",
        });
        if (docks is { } mode)
        {
            table.AddTextRow("Docks", $"{FogDocks.IdentitySetting}={FogDocks.Value(mode)} : {FogDocks.Describe(mode)}");
        }

        foreach (var (name, value) in identity)
        {
            table.AddTextRow("Identité : " + name, value);
        }

        Console.WriteFull(table);
        return ExitCodes.Success;
    }

    /// <summary>Conduite de FOG derrière un dock ; null sur un ancien FOG, ou si le compte ne lit pas les réglages.</summary>
    private static async Task<FogSmbiosIdentity?> ReadIdentityModeAsync(FogApiClient client, CancellationToken cancellationToken)
    {
        try
        {
            return (await client.ListSettingsAsync(cancellationToken).ConfigureAwait(false)).TryGetValue(FogDocks.IdentitySetting, out var setting) ? FogDocks.Parse(setting.Value) : null;
        }
        catch (FogApiException)
        {
            return null;
        }
    }

    /// <summary>
    /// Reprend les valeurs simples de la réponse (deux niveaux au plus) : FOG n'en documente pas la forme, et un champ qui
    /// pourrait contenir un secret n'est jamais repris.
    /// </summary>
    private static void ReadIdentity(JsonElement element, string prefix, SecretMasker masker, Dictionary<string, string> result)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        foreach (var property in element.EnumerateObject())
        {
            if (result.Count >= 30 || SensitiveNames.Any(n => property.Name.Contains(n, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var name = prefix + property.Name;
            switch (property.Value.ValueKind)
            {
                case JsonValueKind.Object when prefix.Length == 0:
                    ReadIdentity(property.Value, name + ".", masker, result);
                    break;
                case JsonValueKind.Array when property.Value.EnumerateArray().Any():
                    var items = property.Value.EnumerateArray().Where(i => i.ValueKind is JsonValueKind.String or JsonValueKind.Number).Select(i => i.ToString()).ToList();
                    if (items.Count > 0)
                    {
                        result[name] = masker.Apply(string.Join(", ", items));
                    }

                    break;
                case JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False:
                    if (property.Value.ToString() is { Length: > 0 } text)
                    {
                        result[name] = masker.Apply(text);
                    }

                    break;
            }
        }
    }
}

/// <summary>Image FOG en JSON.</summary>
internal sealed record FogImageJson
{
    public int? Id { get; init; }

    public string? Name { get; init; }

    public string? Description { get; init; }

    /// <summary>Dossier de l'image sur le nœud de stockage.</summary>
    public string? Path { get; init; }

    public int? OsId { get; init; }

    public string? Os { get; init; }

    public int? ImageTypeId { get; init; }

    public int? PartitionTypeId { get; init; }

    public string? Format { get; init; }

    public bool? Enabled { get; init; }

    public bool? Protected { get; init; }
}

/// <summary>Liste les images du serveur FOG.</summary>
internal sealed class FogImagesCommand(IAnsiConsole console, ErrorConsole errors, FogConnector connector)
    : FogCommand<FogImagesCommand.Settings>(console, errors, connector)
{
    internal sealed class Settings : FogQuerySettings
    {
        [CommandOption("--search <TEXTE>")]
        [Description("Nom, description ou dossier qui contient ce texte.")]
        public string? Search { get; set; }
    }

    protected override async Task<int> RunAsync(FogConnection connection, Settings settings, CancellationToken cancellationToken)
    {
        var all = await ReadAllAsync(q => connection.Client.ListImagesAsync(q, cancellationToken)).ConfigureAwait(false);
        var images = all
            .Where(i => TextSearch.Matches(settings.Search, [i.Name, i.Description, i.Path]))
            .OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(i => i.Id)
            .ToList();
        if (settings.Json)
        {
            Console.WriteJson(images.Select(i => new FogImageJson
            {
                Id = i.Id,
                Name = i.Name,
                Description = i.Description,
                Path = i.Path,
                OsId = i.OsId,
                Os = FogLabels.OperatingSystem(i.OsId),
                ImageTypeId = i.ImageTypeId,
                PartitionTypeId = i.ImagePartitionTypeId,
                Format = FogLabels.Format(i.Format),
                Enabled = i.IsEnabled,
                Protected = i.Protected,
            }));
            return ExitCodes.Success;
        }

        if (images.Count == 0)
        {
            Console.WriteRawLine("Aucune image.");
            return ExitCodes.Success;
        }

        var table = ConsoleOutput.CreateTable("N°", "Nom", "Système", "Type", "Dossier", "État");
        foreach (var image in images)
        {
            table.AddTextRow(
                image.Id?.ToString(CultureInfo.InvariantCulture),
                image.Name,
                FogLabels.OperatingSystem(image.OsId),
                FogLabels.ImageType(image.ImageTypeId),
                image.Path,
                string.Join(", ", new[] { image.IsEnabled == false ? "désactivée" : "active", image.Protected == true ? "protégée" : null }.OfType<string>()));
        }

        Console.WriteFull(table);
        Console.WriteRawLine($"{images.Count} image(s).");
        return ExitCodes.Success;
    }
}

/// <summary>Hôte FOG en JSON.</summary>
internal sealed record FogHostJson
{
    public int? Id { get; init; }

    public string? Name { get; init; }

    public string? Description { get; init; }

    public string? PrimaryMac { get; init; }

    public IReadOnlyList<string>? Macs { get; init; }

    public string? Ip { get; init; }

    public int? ImageId { get; init; }

    public string? Image { get; init; }

    /// <summary>Hôte enregistré mais pas encore approuvé.</summary>
    public bool? Pending { get; init; }

    internal static FogHostJson From(FogHost host) => new()
    {
        Id = host.Id,
        Name = host.Name,
        Description = host.Description,
        PrimaryMac = host.PrimaryMac,
        Macs = host.Macs is { Count: > 0 } ? host.Macs : null,
        Ip = host.Ip,
        ImageId = host.HasImage ? host.ImageId : null,
        Image = string.IsNullOrWhiteSpace(host.ImageName) ? null : host.ImageName,
        Pending = host.Pending,
    };
}

/// <summary>Liste les hôtes du serveur FOG, ou trouve celui qui porte une adresse MAC.</summary>
internal sealed class FogHostsCommand(IAnsiConsole console, ErrorConsole errors, FogConnector connector)
    : FogCommand<FogHostsCommand.Settings>(console, errors, connector)
{
    internal sealed class Settings : FogQuerySettings
    {
        [CommandOption("--mac <ADRESSE>")]
        [Description("Hôte qui porte cette adresse MAC.")]
        public string? Mac { get; set; }

        [CommandOption("--search <TEXTE>")]
        [Description("Nom, numéro ou partie d'adresse MAC.")]
        public string? Search { get; set; }

        public override ValidationResult Validate()
        {
            if (Mac is not null && !FogMacAddress.TryNormalize(Mac, out _))
            {
                return ValidationResult.Error($"Adresse MAC invalide : « {Mac} » (ex. AA-BB-CC-DD-EE-FF).");
            }

            return Mac is not null && Search is not null
                ? ValidationResult.Error("--mac et --search ne s'utilisent pas ensemble.")
                : base.Validate();
        }
    }

    protected override async Task<int> RunAsync(FogConnection connection, Settings settings, CancellationToken cancellationToken)
    {
        var hosts = await ReadHostsAsync(connection.Client, settings, cancellationToken).ConfigureAwait(false);
        hosts = hosts.OrderBy(h => h.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(h => h.Id).ToList();
        if (settings.Json)
        {
            Console.WriteJson(hosts.Select(FogHostJson.From));
            return ExitCodes.Success;
        }

        if (hosts.Count == 0)
        {
            Console.WriteRawLine(settings.Mac is null ? "Aucun hôte." : $"Aucun hôte ne porte l'adresse {settings.Mac}.");
            return ExitCodes.Success;
        }

        var table = ConsoleOutput.CreateTable("N°", "Nom", "Adresse MAC", "Image", "Adresse IP", "État");
        foreach (var host in hosts)
        {
            table.AddTextRow(
                host.Id?.ToString(CultureInfo.InvariantCulture),
                host.Name,
                host.PrimaryMac ?? host.Macs?.FirstOrDefault(),
                FogLabels.HostImage(host),
                host.Ip,
                host.Pending == true ? "à approuver" : "enregistré");
        }

        Console.WriteFull(table);
        Console.WriteRawLine($"{hosts.Count} hôte(s).");
        return ExitCodes.Success;
    }

    private static async Task<List<FogHost>> ReadHostsAsync(FogApiClient client, Settings settings, CancellationToken cancellationToken)
    {
        if (settings.Mac is not null)
        {
            return await client.FindHostByMacAsync(settings.Mac, cancellationToken).ConfigureAwait(false) is { } host ? [host] : [];
        }

        return string.IsNullOrWhiteSpace(settings.Search)
            ? await ReadAllAsync(q => client.ListHostsAsync(q, cancellationToken)).ConfigureAwait(false)
            : (await client.SearchHostsAsync(settings.Search.Trim(), cancellationToken).ConfigureAwait(false)).Data;
    }
}

/// <summary>Libellés français des valeurs de FOG.</summary>
internal static class FogLabels
{
    /// <summary>« nom (n° 12) », ou « n° 12 » si le nom n'est pas connu.</summary>
    public static string Named(string? name, int id) => string.IsNullOrWhiteSpace(name) ? $"n° {id}" : $"{name} (n° {id})";

    public static string? Date(DateTimeOffset? date) => date?.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    public static string? OperatingSystem(int? id) => id switch
    {
        null or 0 => null,
        FogOperatingSystems.Windows2000OrXp => "Windows 2000 ou XP",
        FogOperatingSystems.WindowsVista => "Windows Vista",
        FogOperatingSystems.Windows98 => "Windows 98",
        FogOperatingSystems.WindowsOther => "Windows (autre)",
        FogOperatingSystems.Windows7 => "Windows 7",
        FogOperatingSystems.Windows8 => "Windows 8",
        FogOperatingSystems.Windows81 => "Windows 8.1",
        FogOperatingSystems.AppleMacOs => "macOS",
        FogOperatingSystems.Windows10 => "Windows 10",
        FogOperatingSystems.Windows11 => "Windows 11",
        FogOperatingSystems.WindowsServer => "Windows Server",
        FogOperatingSystems.Linux => "Linux",
        FogOperatingSystems.ChromiumOs => "ChromiumOS",
        FogOperatingSystems.Other => "autre système",
        _ => $"système n° {id}",
    };

    public static string? ImageType(int? id) => id switch
    {
        null or 0 => null,
        FogImageTypes.SingleDiskResizable => "un disque, redimensionnable",
        FogImageTypes.MultiplePartitionsSingleDisk => "un disque, taille fixe",
        FogImageTypes.MultiplePartitionsAllDisks => "tous les disques, taille fixe",
        FogImageTypes.Raw => "copie brute",
        _ => $"type n° {id}",
    };

    /// <summary>Format d'image, sous le nom employé par FOG.</summary>
    public static string? Format(string? format) => format switch
    {
        null or "" => null,
        FogImageFormats.PartcloneGzip => "Partclone Gzip",
        FogImageFormats.Partimage => "Partimage",
        FogImageFormats.PartcloneGzipSplit200MiB => "Partclone Gzip Split 200MiB",
        FogImageFormats.PartcloneUncompressed => "Partclone Uncompressed",
        FogImageFormats.PartcloneUncompressedSplit200MiB => "Partclone Uncompressed Split 200MiB",
        FogImageFormats.PartcloneZstd => "Partclone Zstd",
        FogImageFormats.PartcloneZstdSplit200MiB => "Partclone Zstd Split 200MiB",
        _ => $"format {format}",
    };

    public static string HostImage(FogHost host) => host switch
    {
        { HasImage: false } => "aucune",
        { ImageName: { Length: > 0 } name } => name,
        _ => $"n° {host.ImageId}",
    };

    /// <summary>Type de tâche, au milieu d'une phrase.</summary>
    public static string TaskType(int? id) => id is { } type ? LowerFirst(FogTaskTypes.Describe(type)) : "inconnu";

    private static string LowerFirst(string text) =>
        text.Length > 1 && char.IsUpper(text[0]) && !char.IsUpper(text[1]) ? char.ToLowerInvariant(text[0]) + text[1..] : text;
}
