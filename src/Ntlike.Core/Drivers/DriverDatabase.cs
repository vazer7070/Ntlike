using Ntlike.Core.Inventory;

namespace Ntlike.Core.Drivers;

/// <summary>Correspondance entre un identifiant et un pilote du magasin d'une image.</summary>
/// <param name="InfName">Nom du .inf (<c>stornvme.inf</c>, <c>oem3.inf</c>).</param>
/// <param name="FeatureScore">Score de fonction.</param>
/// <param name="IsHardwareId">L'identifiant est celui du matériel dans le .inf ; faux = compatible.</param>
/// <param name="Position">Place de l'identifiant parmi les compatibles du .inf.</param>
public readonly record struct DriverDatabaseMatch(string InfName, int FeatureScore, bool IsHardwareId, int Position = 0);

/// <summary>
/// Base de pilotes d'une image (<c>DriverDatabase</c>) : tous les pilotes de son magasin et les identifiants que chacun reconnaît, déjà filtrés pour sa
/// version de Windows. C'est ce que Windows consulte quand il découvre un périphérique.
/// </summary>
public sealed class DriverDatabase
{
    private readonly Dictionary<string, List<DriverDatabaseMatch>> _matches;
    private readonly Dictionary<string, ImageDriverInfo> _drivers = new(StringComparer.OrdinalIgnoreCase);

    public DriverDatabase(IReadOnlyList<ImageDriverInfo> drivers, IEnumerable<(string Id, DriverDatabaseMatch Match)> matches)
    {
        ArgumentNullException.ThrowIfNull(drivers);
        ArgumentNullException.ThrowIfNull(matches);
        Drivers = drivers;
        foreach (var driver in drivers.OrderBy(d => d.IsActive))
        {
            _drivers[driver.PublishedName ?? driver.InfName] = driver;
        }

        _matches = matches.GroupBy(m => m.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Select(m => m.Match).ToList(), StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyList<ImageDriverInfo> Drivers { get; }

    /// <summary>Nombre d'identifiants connus.</summary>
    public int IdCount => _matches.Count;

    /// <summary>Même base sans certains pilotes.</summary>
    public DriverDatabase Without(Func<ImageDriverInfo, bool> removed)
    {
        ArgumentNullException.ThrowIfNull(removed);
        var gone = Drivers.Where(removed).Select(d => d.PublishedName ?? d.InfName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return gone.Count == 0 ? this : new DriverDatabase(
            [.. Drivers.Where(d => !gone.Contains(d.PublishedName ?? d.InfName))],
            _matches.SelectMany(m => m.Value.Where(v => !gone.Contains(v.InfName)).Select(v => (m.Key, v))));
    }

    /// <summary>Pilotes qui reconnaissent un identifiant.</summary>
    public IReadOnlyList<DriverDatabaseMatch> Find(string id) => _matches.TryGetValue(id, out var matches) ? matches : [];

    /// <summary>Pilote d'un nom de .inf, dans sa version retenue par Windows ; null s'il n'est pas dans la liste.</summary>
    public ImageDriverInfo? DriverOf(string infName) => _drivers.GetValueOrDefault(infName);
}
