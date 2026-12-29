namespace Ntlike.App.Services;

/// <summary>Étoiles de l'utilisateur, gardées dans ses réglages : elles valent pour toutes les images et tous les presets.</summary>
public sealed class Favorites(AppSettings settings, IAppSettingsStore store, ActivityLog log)
{
    private readonly Dictionary<string, FavoriteList> _lists = new(StringComparer.Ordinal);

    /// <summary>Étoiles d'une liste (<c>tweaks</c>, <c>components</c>…).</summary>
    public FavoriteList this[string list]
    {
        get
        {
            if (!_lists.TryGetValue(list, out var favorites))
            {
                _lists.Add(list, favorites = new FavoriteList(settings.Favorites.GetValueOrDefault(list) ?? [], ids => Save(list, ids)));
            }

            return favorites;
        }
    }

    private void Save(string list, IReadOnlyList<string> ids)
    {
        if (ids.Count == 0)
        {
            settings.Favorites.Remove(list);
        }
        else
        {
            settings.Favorites[list] = [.. ids];
        }

        try
        {
            store.Save(settings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Warning($"Favori non enregistré : {ex.Message}");
        }
    }
}

/// <summary>Éléments préférés d'une liste.</summary>
public sealed class FavoriteList
{
    private readonly HashSet<string> _ids;
    private readonly Action<IReadOnlyList<string>> _save;

    internal FavoriteList(IEnumerable<string> ids, Action<IReadOnlyList<string>> save)
    {
        _ids = new HashSet<string>(ids, StringComparer.OrdinalIgnoreCase);
        _save = save;
    }

    /// <summary>Une étoile a changé.</summary>
    public event EventHandler? Changed;

    public bool Contains(string id) => _ids.Contains(id);

    public void Set(string id, bool isFavorite)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (isFavorite ? _ids.Add(id) : _ids.Remove(id))
        {
            _save(_ids.Order(StringComparer.OrdinalIgnoreCase).ToList());
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
