using Ntlike.Core.Inventory;

namespace Ntlike.App.Services.Registry;

/// <summary>Clés de registre de l'image montée, lues à la demande et gardées jusqu'au prochain changement d'image.</summary>
public sealed class ImageRegistryReader
{
    private readonly ProjectSession _session;
    private readonly IImageInventory _inventory;
    private readonly Dictionary<string, OfflineRegistryKey?> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _lock = new();
    private int _generation;

    public ImageRegistryReader(ProjectSession session, IImageInventory inventory)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _inventory = inventory ?? throw new ArgumentNullException(nameof(inventory));
        session.Contents.Invalidated += (_, _) => Clear();
    }

    /// <summary>Clé « en ligne » (<c>HKLM\SOFTWARE\…</c>) ; null si elle n'existe pas ou si aucune image n'est montée.</summary>
    /// <exception cref="IOException">Ruche illisible ou utilisée par un autre programme.</exception>
    public async Task<OfflineRegistryKey?> ReadAsync(string key, bool refresh = false, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (_session.Mounted is not { } image)
        {
            return null;
        }

        int generation;
        lock (_lock)
        {
            if (!refresh && _cache.TryGetValue(key, out var known))
            {
                return known;
            }

            generation = _generation;
        }

        var result = await _inventory.ReadRegistryKeyAsync(image.MountDirectory, key, cancellationToken).ConfigureAwait(false);
        lock (_lock)
        {
            // Une image démontée pendant la lecture ne laisse rien dans le cache de la suivante.
            if (generation == _generation)
            {
                _cache[key] = result;
            }
        }

        return result;
    }

    public void Clear()
    {
        lock (_lock)
        {
            _cache.Clear();
            _generation++;
        }
    }
}
