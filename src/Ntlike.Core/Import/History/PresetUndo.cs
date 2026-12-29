using Ntlike.Core.Presets;

namespace Ntlike.Core.Import;

/// <summary>Modification d'un preset qu'on peut annuler.</summary>
/// <param name="Name">Ce qui a changé, en quelques mots.</param>
/// <param name="Paths">Réglages changés, les premiers seulement s'il y en a beaucoup.</param>
public sealed record PresetEdit(string Name, IReadOnlyList<string> Paths);

/// <summary>
/// Annule et rétablit les modifications d'un preset en mémoire. Le preset est comparé en entier : un réglage ajouté au modèle
/// n'a rien à déclarer. Seul ce qui sépare deux états est gardé.
/// </summary>
/// <remarks>N'est pas protégé contre les appels simultanés.</remarks>
public sealed class PresetUndo
{
    /// <summary>Modifications gardées au plus.</summary>
    public const int MaxEdits = 500;

    /// <summary>Modifications toujours gardées, quelle que soit leur taille.</summary>
    public const int MinEdits = 50;

    /// <summary>Texte gardé au plus au-delà de <see cref="MinEdits"/> modifications (64 Mo).</summary>
    internal const long MaxCharacters = 32L * 1024 * 1024;

    private const int MaxPaths = 50;

    private readonly List<Step> _done = [];
    private readonly Stack<Step> _undone = [];
    private PresetSnapshot _current;
    private long _characters;

    /// <summary>État enregistré, en nombre de modifications depuis le premier état gardé ; -1 s'il n'existe plus.</summary>
    private int _saved;

    /// <param name="preset">Premier état.</param>
    public PresetUndo(Preset preset) => _current = PresetSnapshot.Of(preset);

    /// <summary>Modification que <see cref="Undo"/> annule ; null s'il n'y en a pas.</summary>
    public PresetEdit? Last => _done.Count == 0 ? null : _done[^1].Edit;

    /// <summary>Modification que <see cref="Redo"/> rétablit ; null s'il n'y en a pas.</summary>
    public PresetEdit? Next => _undone.TryPeek(out var step) ? step.Edit : null;

    /// <summary>Nombre de modifications qu'on peut annuler.</summary>
    public int Count => _done.Count;

    /// <summary>Le preset est dans l'état enregistré.</summary>
    public bool IsSaved => _saved == _done.Count;

    /// <summary>Caractères gardés pour revenir en arrière et en avant.</summary>
    internal long Characters => _characters;

    /// <summary>Oublie tout et repart de ce preset, tel qu'il est enregistré.</summary>
    public void Reset(Preset preset)
    {
        _current = PresetSnapshot.Of(preset);
        _done.Clear();
        _undone.Clear();
        _characters = 0;
        _saved = 0;
    }

    /// <summary>Note que l'état actuel est enregistré.</summary>
    public void MarkSaved() => _saved = _done.Count;

    /// <summary>Note que l'état actuel n'est pas celui du fichier, sans modification à annuler (ancien format converti).</summary>
    public void MarkUnsaved()
    {
        if (IsSaved)
        {
            _saved = -1;
        }
    }

    /// <summary>Note l'état du preset après une modification.</summary>
    /// <param name="preset">Preset modifié.</param>
    /// <param name="group">
    /// Saisie en cours : tant qu'elle change le même réglage, elle ne fait qu'une modification. Null = modification à part.
    /// </param>
    /// <param name="name">Nom de la modification ; null = d'après ce qui a changé.</param>
    /// <returns>Faux si rien n'a changé.</returns>
    public bool Record(Preset preset, object? group = null, string? name = null)
    {
        var after = PresetSnapshot.Of(preset);
        if (after.IsSame(_current))
        {
            return false;
        }

        var changes = after.ChangesSince(_current);
        var setting = group is null ? null : SettingOf(changes);
        ForgetUndone();
        if (setting is not null && _done.Count > 0 && _done[^1] is { } last && ReferenceEquals(last.Group, group) && last.Setting == setting && _saved != _done.Count)
        {
            // La saisie continue : la modification part de l'état qui la précédait.
            var before = PresetSnapshot.Parse(last.Change.Revert(_current.Text));
            _done.RemoveAt(_done.Count - 1);
            _characters -= last.Change.Length;
            _current = before;
            if (after.IsSame(before))
            {
                return true;
            }

            changes = after.ChangesSince(before);
        }

        var step = new Step(
            new PresetEdit(name ?? PresetChangeText.Of(changes), changes.Take(MaxPaths).Select(c => c.Path).ToList()),
            TextChange.Between(_current.Text, after.Text),
            group,
            setting);
        _done.Add(step);
        _characters += step.Change.Length;
        _current = after;
        while (_done.Count > MaxEdits || (_done.Count > MinEdits && _characters > MaxCharacters))
        {
            _characters -= _done[0].Change.Length;
            _done.RemoveAt(0);
            _saved = Math.Max(_saved - 1, -1);
        }

        return true;
    }

    /// <summary>Termine la saisie en cours : la suivante fera une autre modification.</summary>
    public void Seal()
    {
        if (_done.Count > 0 && _done[^1] is { Group: not null } last)
        {
            _done[^1] = last with { Group = null };
        }
    }

    /// <summary>Preset d'avant la dernière modification ; null s'il n'y en a pas.</summary>
    public Preset? Undo()
    {
        if (_done.Count == 0)
        {
            return null;
        }

        Seal();
        var step = _done[^1];
        _done.RemoveAt(_done.Count - 1);
        _undone.Push(step);
        _current = PresetSnapshot.Parse(step.Change.Revert(_current.Text));
        return _current.ToPreset();
    }

    /// <summary>Preset d'après la modification annulée en dernier ; null s'il n'y en a pas.</summary>
    public Preset? Redo()
    {
        if (!_undone.TryPop(out var step))
        {
            return null;
        }

        _done.Add(step);
        _current = PresetSnapshot.Parse(step.Change.Apply(_current.Text));
        return _current.ToPreset();
    }

    private void ForgetUndone()
    {
        _characters -= _undone.Sum(s => s.Change.Length);
        _undone.Clear();
        if (_saved > _done.Count)
        {
            _saved = -1;
        }
    }

    /// <summary>Réglage unique de ces différences, une liste comptant pour un seul ; null s'il y en a plusieurs.</summary>
    private static string? SettingOf(IReadOnlyList<PresetDifference> changes)
    {
        var settings = changes.Select(c => c.Path.EndsWith(']') ? c.Path[..c.Path.LastIndexOf('[')] : c.Path).Distinct(StringComparer.Ordinal).Take(2).ToList();
        return settings.Count == 1 ? settings[0] : null;
    }

    private sealed record Step(PresetEdit Edit, TextChange Change, object? Group, string? Setting);

    /// <summary>Morceau de texte remplacé par un autre à la même place.</summary>
    private sealed record TextChange(int Start, string Before, string After)
    {
        public int Length => Before.Length + After.Length;

        public static TextChange Between(string before, string after)
        {
            var start = before.AsSpan().CommonPrefixLength(after);
            var left = before.AsSpan(start);
            var right = after.AsSpan(start);
            var end = 0;
            while (end < left.Length && end < right.Length && left[^(end + 1)] == right[^(end + 1)])
            {
                end++;
            }

            return new TextChange(start, left[..^end].ToString(), right[..^end].ToString());
        }

        public string Apply(string text) => string.Concat(text.AsSpan(0, Start), After, text.AsSpan(Start + Before.Length));

        public string Revert(string text) => string.Concat(text.AsSpan(0, Start), Before, text.AsSpan(Start + After.Length));
    }
}
