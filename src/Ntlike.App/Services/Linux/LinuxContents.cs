using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.Core.Linux.Images;

namespace Ntlike.App.Services.Linux;

/// <summary>
/// Systèmes de l'image Linux ouverte et leur contenu (paquets, services, fichiers), lu sans monter l'image et gardé tant qu'elle reste
/// ouverte.
/// </summary>
public sealed partial class LinuxContents : ObservableObject
{
    private readonly ProjectSession _session;
    private readonly ILinuxRootReader _reader;
    private Cache _cache = new();

    public LinuxContents(ProjectSession session, ILinuxRootReader reader)
    {
        ArgumentNullException.ThrowIfNull(session);
        _session = session;
        _reader = reader;
        session.PresetReplaced += (_, _) => Refresh();
        session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(ProjectSession.LinuxImage) or nameof(ProjectSession.SourcePath))
            {
                // Une lecture en cours finit avant que ses fichiers soient fermés.
                _ = Interlocked.Exchange(ref _cache, new Cache()).CloseAsync();
                Refresh();
                Invalidated?.Invoke(this, EventArgs.Empty);
            }
        };
        Refresh();
    }

    /// <summary>Systèmes modifiés d'après le preset, dans l'ordre du plan ; vide sans image.</summary>
    [ObservableProperty]
    private IReadOnlyList<LinuxTarget> _targets = [];

    /// <summary>Système dont les pages montrent le contenu.</summary>
    [ObservableProperty]
    private LinuxTarget? _target;

    /// <summary>Une autre image est ouverte : les pages relisent leur contenu à leur prochaine ouverture.</summary>
    public event EventHandler? Invalidated;

    /// <summary>À appeler quand les choix de <c>linux.image</c> changent.</summary>
    public void Refresh()
    {
        var id = Target?.Id;
        Targets = _session.LinuxImage is { } image ? LinuxTargets.Of(image, _session.Preset.Linux.Image) : [];
        Target = Targets.FirstOrDefault(t => t.Id == id) ?? (Targets.Count > 0 ? Targets[0] : null);
    }

    /// <summary>Lit une fois le système <see cref="Target"/> avec <paramref name="read"/>, hors du fil de l'interface.</summary>
    /// <param name="key">Nom de ce qui est lu (<c>packages</c>), commun aux pages qui partagent la lecture.</param>
    /// <param name="read">Lecture.</param>
    /// <param name="cancellationToken">Annulation.</param>
    /// <returns>Ce qui a été lu ; null sans image, ou si elle ne se lit pas ainsi.</returns>
    /// <exception cref="IOException">Lecture impossible.</exception>
    public async Task<T?> ReadAsync<T>(string key, Func<ILinuxRoot, CancellationToken, T> read, CancellationToken cancellationToken = default)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(read);
        if (Target is not { } target || _session.LinuxImage is not { } image || _session.SourcePath is not { } path)
        {
            return null;
        }

        return await _cache.ReadAsync(
            target.Id, key, token => _reader.OpenAsync(path, image, target, token), read, cancellationToken).ConfigureAwait(true);
    }

    /// <summary>Lectures d'une image : les systèmes ouverts et ce qui en a été lu.</summary>
    private sealed class Cache
    {
        private readonly SemaphoreSlim _lock = new(1, 1);
        private readonly Dictionary<string, ILinuxRoot?> _roots = new(StringComparer.Ordinal);
        private readonly Dictionary<(string Target, string Key), object> _values = [];

        public async Task<T?> ReadAsync<T>(
            string target, string key, Func<CancellationToken, Task<ILinuxRoot?>> open, Func<ILinuxRoot, CancellationToken, T> read, CancellationToken cancellationToken)
            where T : class
        {
            await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_values.TryGetValue((target, key), out var known))
                {
                    return (T)known;
                }

                if (!_roots.TryGetValue(target, out var root))
                {
                    root = await Task.Run(() => open(cancellationToken), cancellationToken).ConfigureAwait(false);
                    _roots.Add(target, root);
                }

                if (root is null)
                {
                    return null;
                }

                var value = await Task.Run(() => read(root, cancellationToken), cancellationToken).ConfigureAwait(false);
                _values.Add((target, key), value);
                return value;
            }
            finally
            {
                _lock.Release();
            }
        }

        public async Task CloseAsync()
        {
            await _lock.WaitAsync().ConfigureAwait(false);
            foreach (var root in _roots.Values)
            {
                root?.Dispose();
            }

            _roots.Clear();
            _values.Clear();
            _lock.Release();
        }
    }
}
