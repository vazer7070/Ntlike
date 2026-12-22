using System.Text.Json;
using System.Text.RegularExpressions;
using Ntlike.Core.Catalog;
using Ntlike.Core.Presets;
using Ntlike.Core.Serialization;

namespace Ntlike.Core.Registry;

/// <summary>
/// Service Windows connu du catalogue (<c>Catalog/Data/services.json</c>) : nom de clé, modes de démarrage par défaut
/// (client et serveur), mode suggéré et risque. Les modifications s'écrivent sous
/// <c>HKLM\SYSTEM\CurrentControlSet\Services\&lt;nom&gt;</c> (<c>Start</c>, <c>DelayedAutostart</c>).
/// </summary>
public sealed class ServiceEntry : CatalogEntry
{
    /// <summary>Nom court du service (nom de la clé sous <c>Services</c>), ex. <c>DiagTrack</c>.</summary>
    public string ServiceName { get; set; } = string.Empty;

    /// <summary>Nom affiché par Windows en anglais (référence ; le nom français est <see cref="CatalogEntry.Name"/>).</summary>
    public string? DisplayName { get; set; }

    /// <summary>Mode de démarrage par défaut sur Windows 10/11 (null = non documenté).</summary>
    public ServiceStartMode? ClientDefault { get; set; }

    /// <summary>Mode de démarrage par défaut sur Windows Server (null = non documenté).</summary>
    public ServiceStartMode? ServerDefault { get; set; }

    /// <summary>Mode suggéré par la documentation de recherche pour alléger le système ; null = conserver le mode par défaut.</summary>
    public ServiceStartMode? SuggestedStartMode { get; set; }

    /// <summary>Pilote (Start 0/1 possibles) plutôt que service Win32.</summary>
    public bool IsDriver { get; set; }

    /// <summary>Modèle de service par utilisateur (instances <c>Nom_xxxxx</c> créées à l'ouverture de session) : désactiver le modèle.</summary>
    public bool IsUserServiceTemplate { get; set; }

    /// <summary>Origine de l'information (documentation, modèle d'administration, projet) ; non affichée.</summary>
    public string? Source { get; set; }

    /// <summary>Mode par défaut selon la famille de système (null = inconnu).</summary>
    public ServiceStartMode? DefaultStartMode(bool isServer) => isServer ? ServerDefault : ClientDefault;
}

/// <summary>Catalogue des services (<c>services.json</c>, ressource intégrée), indexé par nom de service (insensible à la casse).</summary>
public sealed partial class ServiceCatalog
{
    /// <summary>Nom du fichier de catalogue intégré.</summary>
    public const string FileName = "services.json";

    private static readonly Lazy<ServiceCatalog> DefaultCatalog = new(() => FromJson(EmbeddedCatalog.ReadText(FileName)));

    private readonly Dictionary<string, ServiceEntry> _byName;
    private readonly Dictionary<string, ServiceEntry> _byId;

    /// <summary>Crée un catalogue après validation.</summary>
    /// <exception cref="InvalidDataException">Le catalogue est invalide.</exception>
    public ServiceCatalog(IEnumerable<ServiceEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var list = entries.ToList();
        var problems = Validate(list);
        if (problems.Count > 0)
        {
            throw new InvalidDataException("Catalogue de services invalide :" + Environment.NewLine + string.Join(Environment.NewLine, problems));
        }

        Entries = list;
        _byName = list.ToDictionary(e => e.ServiceName, StringComparer.OrdinalIgnoreCase);
        _byId = list.ToDictionary(e => e.Id, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Catalogue intégré (chargé et validé au premier accès).</summary>
    public static ServiceCatalog Default => DefaultCatalog.Value;

    /// <summary>Entrées du catalogue, dans l'ordre du fichier.</summary>
    public IReadOnlyList<ServiceEntry> Entries { get; }

    /// <summary>Service par nom de clé (ex. <c>DiagTrack</c>), ou null.</summary>
    public ServiceEntry? FindByServiceName(string? serviceName) =>
        serviceName is not null && _byName.TryGetValue(serviceName.Trim(), out var entry) ? entry : null;

    /// <summary>Service par identifiant de catalogue (ex. <c>diagtrack</c>), ou null.</summary>
    public ServiceEntry? Find(string? id) =>
        id is not null && _byId.TryGetValue(id.Trim(), out var entry) ? entry : null;

    /// <summary>Vrai si <paramref name="serviceName"/> est un nom de service syntaxiquement valide (nom de clé sans séparateur).</summary>
    public static bool IsValidServiceName(string? serviceName) =>
        !string.IsNullOrWhiteSpace(serviceName)
        && serviceName.Length <= 256
        && serviceName == serviceName.Trim()
        && !serviceName.Any(c => c is '\\' or '/' || char.IsControl(c));

    /// <summary>Charge un catalogue JSON (<c>{ "schemaVersion": 1, "services": [ … ] }</c>) et le valide.</summary>
    /// <exception cref="InvalidDataException">JSON invalide ou catalogue incohérent.</exception>
    public static ServiceCatalog FromJson(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        ServiceCatalogDocument? document;
        try
        {
            document = JsonSerializer.Deserialize<ServiceCatalogDocument>(json, NtlikeJson.Options);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Catalogue de services illisible : {ex.Message}", ex);
        }

        if (document?.Services is null)
        {
            throw new InvalidDataException("Catalogue de services vide ou sans propriété « services ».");
        }

        return new ServiceCatalog(document.Services);
    }

    /// <summary>Problèmes d'un ensemble de services (français) ; vide si le catalogue est valide.</summary>
    public static IReadOnlyList<string> Validate(IReadOnlyCollection<ServiceEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var problems = new List<string>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            var label = string.IsNullOrWhiteSpace(entry.Id) ? "(sans identifiant)" : entry.Id;
            if (string.IsNullOrWhiteSpace(entry.Id) || !IdPattern().IsMatch(entry.Id))
            {
                problems.Add($"{label} : identifiant invalide (attendu : minuscules, chiffres et tirets).");
            }
            else if (!ids.Add(entry.Id))
            {
                problems.Add($"{label} : identifiant en double.");
            }

            if (!IsValidServiceName(entry.ServiceName))
            {
                problems.Add($"{label} : nom de service invalide « {entry.ServiceName} ».");
            }
            else if (!names.Add(entry.ServiceName))
            {
                problems.Add($"{label} : service « {entry.ServiceName} » en double.");
            }

            if (string.IsNullOrWhiteSpace(entry.Name))
            {
                problems.Add($"{label} : nom manquant.");
            }

            if (string.IsNullOrWhiteSpace(entry.Category))
            {
                problems.Add($"{label} : catégorie manquante.");
            }

            foreach (var (mode, what) in new[] { (entry.ClientDefault, "mode client"), (entry.ServerDefault, "mode serveur"), (entry.SuggestedStartMode, "mode suggéré") })
            {
                if (mode is { } value && !Enum.IsDefined(value))
                {
                    problems.Add($"{label} : {what} inconnu ({(int)value}).");
                }
                else if (mode is ServiceStartMode.Boot or ServiceStartMode.System && !entry.IsDriver)
                {
                    problems.Add($"{label} : {what} Boot/System réservé aux pilotes.");
                }
            }
        }

        return problems;
    }

    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex IdPattern();

    private sealed class ServiceCatalogDocument
    {
        public int SchemaVersion { get; set; }

        public List<ServiceEntry>? Services { get; set; }
    }
}
