using System.Text.RegularExpressions;
using Ntlike.Core.Catalog;
using Ntlike.Core.Serialization;

namespace Ntlike.Core.Linux.Services;

/// <summary>Conseil du catalogue pour un service.</summary>
public enum LinuxServiceAdvice
{
    /// <summary>selon l'usage</summary>
    Optional,

    /// <summary>à garder</summary>
    Keep,

    /// <summary>à arrêter</summary>
    Disable,
}

/// <summary>Service connu du catalogue : les unités qui vont ensemble (service, prises, minuteries).</summary>
public sealed class LinuxServiceInfo : CatalogEntry
{
    /// <summary>Unités, sans joker ; <c>user/NOM</c> pour celles des sessions.</summary>
    public List<string> Units { get; set; } = new();

    public LinuxServiceAdvice Advice { get; set; }

    /// <summary>Désactiver ne suffit pas : d'autres unités le démarrent, il faut le bloquer.</summary>
    public bool Mask { get; set; }

    /// <summary>Le système ou l'accès au poste en dépend.</summary>
    public bool IsEssential => Risk >= RiskLevel.Risky;
}

/// <summary>Catalogue des services Linux (<c>Catalog/Linux/services.json</c>). Les identifiants sont stables.</summary>
public sealed class LinuxServiceCatalog
{
    public const string FileName = "Linux.services.json";

    private static readonly Lazy<LinuxServiceCatalog> DefaultCatalog = new(() => FromJson(EmbeddedCatalog.ReadText(FileName)));

    private readonly Dictionary<string, LinuxServiceInfo> _byUnit = new(StringComparer.Ordinal);

    /// <exception cref="InvalidDataException">Le catalogue est invalide.</exception>
    public LinuxServiceCatalog(IReadOnlyList<LinuxServiceInfo> services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var service in services)
        {
            if (!Regex.IsMatch(service.Id, "^[a-z0-9-]+$") || !ids.Add(service.Id) || service.Name.Length == 0 || string.IsNullOrEmpty(service.Category) || service.Units.Count == 0)
            {
                throw new InvalidDataException($"Catalogue des services Linux invalide : {service.Id}.");
            }

            foreach (var unit in service.Units)
            {
                if (LinuxUnitName.FileProblem(unit) is not null)
                {
                    throw new InvalidDataException($"Catalogue des services Linux invalide : unité {unit} de {service.Id}.");
                }

                // Une unité peut aussi faire partie d'un ensemble plus large (snapd) : le premier la décrit.
                _byUnit.TryAdd(unit, service);
            }
        }

        Services = services;
        Categories = services.Select(s => s.Category!).Distinct(StringComparer.Ordinal).Order(StringComparer.CurrentCulture).ToList();
    }

    public static LinuxServiceCatalog Default => DefaultCatalog.Value;

    public IReadOnlyList<LinuxServiceInfo> Services { get; }

    public IReadOnlyList<string> Categories { get; }

    public static LinuxServiceCatalog FromJson(string json) => new(NtlikeJson.Deserialize<Document>(json)?.Services ?? []);

    /// <summary>Service auquel appartient une unité (<c>cups</c>, <c>cups.socket</c>, <c>getty@tty1.service</c>, <c>user/pipewire.service</c>), ou null.</summary>
    public LinuxServiceInfo? Find(string? unit) => string.IsNullOrWhiteSpace(unit)
        ? null
        : _byUnit.GetValueOrDefault(LinuxUnitName.Full(unit)) ?? (LinuxUnitName.Template(unit) is { } template ? _byUnit.GetValueOrDefault(template) : null);

    private sealed record Document(List<LinuxServiceInfo> Services);
}
