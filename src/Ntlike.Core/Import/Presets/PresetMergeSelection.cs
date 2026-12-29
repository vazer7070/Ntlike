using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.Core.Import;

/// <summary>Un réglage de l'autre preset qui changerait le preset actuel : à prendre ou à laisser.</summary>
/// <param name="Part">Partie du preset.</param>
/// <param name="Path">Emplacement : dans l'autre preset, ou dans l'actuel si <paramref name="IsRemoval"/>.</param>
/// <param name="Item">Élément de liste ; null pour un réglage simple.</param>
/// <param name="Current">Valeur actuelle ; null si le réglage n'en a pas.</param>
/// <param name="Other">Valeur de l'autre preset ; null si elle est retirée.</param>
/// <param name="IsConflict">Les deux presets ont chacun choisi une valeur.</param>
/// <param name="IsRemoval">En remplaçant : réglage que seul le preset actuel a.</param>
public sealed record PresetMergeItem(PresetPart Part, string Path, string? Item, string? Current, string? Other, bool IsConflict, bool IsRemoval)
{
    /// <summary>Nom du réglage, comme sur sa page.</summary>
    public string Name { get; init; } = PresetNames.Of(Path);

    /// <summary><see cref="Current"/> comme la page l'écrit.</summary>
    public string? CurrentText { get; init; } = Current;

    /// <summary><see cref="Other"/> comme la page l'écrit.</summary>
    public string? OtherText { get; init; } = Other;
}

/// <summary>Fusion choisie réglage par réglage.</summary>
public static class PresetMergeSelection
{
    /// <summary>Ce que l'autre preset change dans une partie. Rien n'est appliqué.</summary>
    /// <param name="current">Preset actuel.</param>
    /// <param name="other">Autre preset.</param>
    /// <param name="part">Partie.</param>
    /// <param name="mode">Mode de la partie.</param>
    /// <param name="given">Réglages que l'autre preset donne, même à leur valeur de départ (voir <see cref="PresetImport.Given"/>).</param>
    public static IReadOnlyList<PresetMergeItem> Items(Preset current, Preset other, string part, PresetMergeMode mode, IReadOnlyCollection<string>? given = null)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(other);
        var (left, right) = (PresetTree.ToJson(current), PresetTree.ToJson(other));
        var items = new List<PresetMergeItem>();
        var conflicts = mode == PresetMergeMode.Replace ? [] : PresetMerger.Merge(current, other, new PresetMergeOptions { Parts = [part], Given = given }).Conflicts.Select(c => c.OtherPath).ToHashSet(StringComparer.Ordinal);
        var counterpart = Counterpart(right, left);
        foreach (var leaf in Leaves(right, part, given))
        {
            var (value, isKnown) = counterpart(leaf);
            // Même élément écrit avec une autre casse : rien à choisir.
            var wanted = leaf.IsElement && isKnown ? PresetLists.Align(PresetContract.TypeInfo(leaf.Property.PropertyType).ElementType!, value, leaf.Value) : leaf.Value;
            if (isKnown && (PresetTree.Same(value, wanted) || (leaf.IsElement && value is JsonValue)))
            {
                continue;
            }

            // Un réglage actuel resté à sa valeur d'origine n'est pas un choix.
            var chosen = leaf.IsElement ? isKnown : !PresetTree.Same(value, leaf.Initial);
            var isConflict = mode == PresetMergeMode.Complete ? conflicts.Contains(leaf.Path) : chosen;
            items.Add(Item(right, (left, right), leaf, value, leaf.Value, isConflict, isRemoval: false));
        }

        if (mode == PresetMergeMode.Replace)
        {
            counterpart = Counterpart(left, right);
            items.AddRange(Leaves(left, part)
                .Where(leaf => leaf.IsElement ? !counterpart(leaf).IsKnown : PresetTree.Same(counterpart(leaf).Value, leaf.Initial) && !PresetParts.HasGiven(given, leaf.Path))
                .Select(leaf => Item(left, (left, right), leaf, leaf.Value, leaf.Initial, isConflict: false, isRemoval: true)));
        }

        return items;
    }

    /// <param name="root">Preset où l'élément se trouve.</param>
    /// <param name="roots">Preset actuel et autre preset.</param>
    /// <param name="leaf">Réglage.</param>
    private static PresetMergeItem Item(JsonObject root, (JsonObject Current, JsonObject Other) roots, Leaf leaf, JsonNode? current, JsonNode? other, bool isConflict, bool isRemoval)
    {
        var (currentText, otherText) = PresetNamesText.Pair(leaf.Path, leaf.Property, current, other, first: roots.Current, second: roots.Other);
        return new PresetMergeItem(PresetParts.Of(leaf.Path), leaf.Path, leaf.Label, PresetComparison.Show(leaf.Property, current, other), PresetComparison.Show(leaf.Property, other, current), isConflict, isRemoval)
        {
            Name = PresetNamesText.Name(root, leaf.Path),
            CurrentText = currentText,
            OtherText = otherText,
        };
    }

    /// <summary>Applique les éléments choisis ; les parties sans élément choisi ne changent pas.</summary>
    /// <param name="current">Preset actuel, inchangé.</param>
    /// <param name="other">Autre preset.</param>
    /// <param name="mode">Mode de chaque partie, celui donné à <see cref="Items"/>.</param>
    /// <param name="chosen">Éléments pris.</param>
    /// <param name="given">Réglages donnés, ceux indiqués à <see cref="Items"/>.</param>
    public static PresetMergeResult Merge(Preset current, Preset other, Func<string, PresetMergeMode> mode, IEnumerable<PresetMergeItem> chosen, IReadOnlyCollection<string>? given = null)
    {
        ArgumentNullException.ThrowIfNull(mode);
        ArgumentNullException.ThrowIfNull(chosen);
        var result = current;
        var conflicts = new List<PresetConflict>();
        foreach (var part in chosen.GroupBy(i => i.Part.Id))
        {
            var merged = MergePart(result, other, part.Key, mode(part.Key), part.ToList(), given);
            result = merged.Preset;
            conflicts.AddRange(merged.Conflicts);
        }

        result = ReferenceEquals(result, current) ? PresetTree.FromJson(PresetTree.ToJson(current)) : result;
        var changes = PresetComparison.Compare(current, result, includeHeader: false);
        result.System = PresetMerger.SystemOf(current, other, changes);
        return new PresetMergeResult(result, changes, conflicts) { Issues = PresetMerger.Check(current, other) };
    }

    private static PresetMergeResult MergePart(Preset current, Preset other, string part, PresetMergeMode mode, List<PresetMergeItem> chosen, IReadOnlyCollection<string>? given)
    {
        var offered = Items(current, other, part, mode, given);
        if (mode == PresetMergeMode.Replace && offered.All(chosen.ToHashSet().Contains))
        {
            return PresetMerger.Merge(current, other, new PresetMergeOptions { Parts = [part], Mode = _ => PresetMergeMode.Replace });
        }

        var (left, right) = (PresetTree.ToJson(current), PresetTree.ToJson(other));
        var (removed, taken) = (Paths(chosen, isRemoval: true), Paths(chosen, isRemoval: false));
        Remove(left, Leaves(left, part).Where(leaf => removed.Contains(leaf.Path)));
        // Ce que les deux presets ont déjà n'est pas proposé, mais peut suivre un élément pris.
        var refused = Paths(offered, isRemoval: false);
        refused.ExceptWith(taken);
        Remove(right, Leaves(right, part).Where(leaf => refused.Contains(leaf.Path)), out var moved);
        return PresetMerger.Merge(PresetTree.FromJson(left), PresetTree.FromJson(right), new PresetMergeOptions
        {
            Parts = [part],
            Given = given?.Where(g => taken.Any(p => PresetParts.IsWithin(g, p))).ToList(),
            AlwaysChoose = mode == PresetMergeMode.Replace,
            TakeOtherAt = chosen.Where(c => !c.IsRemoval && (c.IsConflict || mode == PresetMergeMode.Replace)).Select(c => moved(c.Path)).ToHashSet(StringComparer.Ordinal),
        });

        static HashSet<string> Paths(IEnumerable<PresetMergeItem> items, bool isRemoval) => items.Where(i => i.IsRemoval == isRemoval).Select(i => i.Path).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>Un réglage à prendre d'un bloc.</summary>
    private sealed record Leaf(JsonPropertyInfo Property, string Path, string? Label, JsonNode? Value, JsonNode? Initial, string? List, int Index)
    {
        public bool IsElement => List is not null;
    }

    /// <summary>Réglages choisis d'une partie : élément d'une liste, objet facultatif ou valeur.</summary>
    private static List<Leaf> Leaves(JsonObject root, string part, IReadOnlyCollection<string>? given = null)
    {
        var leaves = new List<Leaf>();
        var type = typeof(Preset);
        JsonPropertyInfo? property = null;
        foreach (var name in part.Split('.'))
        {
            property = PresetContract.FindProperty(PresetContract.TypeInfo(type), name) ?? throw new ArgumentException($"Partie de preset inconnue : {part}.", nameof(part));
            type = property.PropertyType;
        }

        Visit(property!, PresetContract.FindNode(root, part), PresetContract.FindNode(PresetParts.Defaults, part), part);
        return leaves;

        void Visit(JsonPropertyInfo current, JsonNode? value, JsonNode? initial, string path)
        {
            if (PresetTree.Same(value, initial) && !PresetParts.HasGiven(given, path))
            {
                return;
            }

            var info = PresetContract.TypeInfo(current.PropertyType);
            if (info.Kind == JsonTypeInfoKind.Object && current.PropertyType != typeof(SecretValue) && value is JsonObject item && initial is JsonObject defaults)
            {
                foreach (var child in PresetTree.Properties(info))
                {
                    Visit(child, item[child.Name], defaults[child.Name], path + "." + child.Name);
                }
            }
            else if (info.Kind == JsonTypeInfoKind.Enumerable && value is JsonArray list && initial is null or JsonArray { Count: 0 })
            {
                for (var i = 0; i < list.Count; i++)
                {
                    leaves.Add(new Leaf(current, PresetPath.Index(path, i), PresetElementKey.Of(info.ElementType!, list[i]).Label, list[i], null, path, i));
                }
            }
            else
            {
                leaves.Add(new Leaf(current, path, null, value, initial, null, -1));
            }
        }
    }

    /// <summary>
    /// Même réglage d'un arbre dans l'autre ; un élément de liste se retrouve par son nom. Chaque liste n'est mise en face de l'autre qu'une
    /// fois : le registre d'un preset peut compter des milliers d'opérations.
    /// </summary>
    private static Func<Leaf, (JsonNode? Value, bool IsKnown)> Counterpart(JsonObject from, JsonObject to)
    {
        var lists = new Dictionary<string, Dictionary<int, JsonNode?>>(StringComparer.Ordinal);
        return leaf =>
        {
            if (!leaf.IsElement)
            {
                return (PresetContract.FindNode(to, leaf.Path), true);
            }

            if (!lists.TryGetValue(leaf.List!, out var matched))
            {
                var other = List(to);
                matched = PresetLists.Match(PresetContract.TypeInfo(leaf.Property.PropertyType).ElementType!, other, List(from), PresetLists.ComparerOf(leaf.Path))
                    .Where(p => p is { Left: >= 0, Right: >= 0 }).ToDictionary(p => p.Right, p => other[p.Left]);
                lists[leaf.List!] = matched;
            }

            return matched.TryGetValue(leaf.Index, out var value) ? (value, true) : (null, false);

            JsonArray List(JsonObject root) => PresetContract.FindNode(root, leaf.List!) as JsonArray ?? [];
        };
    }

    private static void Remove(JsonObject root, IEnumerable<Leaf> leaves) => Remove(root, leaves, out _);

    /// <summary>Retire des réglages ; <paramref name="moved"/> donne le nouveau chemin d'un élément dont la liste a raccourci.</summary>
    private static void Remove(JsonObject root, IEnumerable<Leaf> leaves, out Func<string, string> moved)
    {
        var removed = leaves.ToList();
        foreach (var leaf in removed.Where(l => !l.IsElement))
        {
            PresetTree.Put(root, leaf.Path, leaf.Initial);
        }

        var elements = removed.Where(l => l.IsElement).GroupBy(l => l.List!, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Select(l => l.Index).Order().ToList(), StringComparer.Ordinal);
        foreach (var (path, indexes) in elements)
        {
            if (PresetContract.FindNode(root, path) is JsonArray list)
            {
                for (var i = indexes.Count - 1; i >= 0; i--)
                {
                    list.RemoveAt(indexes[i]);
                }
            }
        }

        moved = path =>
        {
            var bracket = path.LastIndexOf('[');
            if (bracket <= 0 || !elements.TryGetValue(path[..bracket], out var indexes) || !int.TryParse(path[(bracket + 1)..^1], out var index))
            {
                return path;
            }

            var before = indexes.BinarySearch(index);
            return PresetPath.Index(path[..bracket], index - (before < 0 ? ~before : before));
        };
    }
}
