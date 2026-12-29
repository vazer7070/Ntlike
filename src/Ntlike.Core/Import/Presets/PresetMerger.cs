using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Security;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Import;

/// <summary>Façon de reprendre une partie d'un autre preset.</summary>
public enum PresetMergeMode
{
    /// <summary>Garde l'existant et ajoute ce qui manque.</summary>
    Complete,

    /// <summary>La partie devient celle de l'autre preset, valeurs par défaut comprises.</summary>
    Replace,
}

/// <summary>Réglage rempli différemment des deux côtés.</summary>
/// <param name="Path">Réglage dans le preset d'arrivée.</param>
/// <param name="Item">Élément de liste concerné, ou null.</param>
/// <param name="Current">Valeur du preset d'arrivée ; un secret est masqué.</param>
/// <param name="Other">Valeur de l'autre preset.</param>
/// <param name="TookOther">Vrai si la valeur de l'autre preset a été retenue.</param>
public sealed record PresetConflict(PresetPart Part, string Path, string? Item, string? Current, string? Other, bool TookOther)
{
    /// <summary>Emplacement dans l'autre preset : le numéro d'un élément de liste peut différer.</summary>
    public string OtherPath { get; init; } = Path;

    /// <summary>Nom du réglage, comme sur sa page.</summary>
    public string Name { get; init; } = PresetNames.Of(Path);

    /// <summary><see cref="Current"/> comme la page l'écrit.</summary>
    public string? CurrentText { get; init; } = Current;

    /// <summary><see cref="Other"/> comme la page l'écrit.</summary>
    public string? OtherText { get; init; } = Other;

    public override string ToString() => $"{Name} : {PresetNamesText.OrEmpty(CurrentText)} / {PresetNamesText.OrEmpty(OtherText)}";
}

/// <summary>Ce qui est repris d'un autre preset, et comment.</summary>
public sealed class PresetMergeOptions
{
    /// <summary>Parties ou réglages repris (voir <see cref="PresetParts.Resolve"/>) ; null = toutes les parties remplies.</summary>
    public IReadOnlyCollection<string>? Parts { get; init; }

    /// <summary>Mode de chaque partie ; sans entrée, <see cref="PresetMergeMode.Complete"/>.</summary>
    public Func<string, PresetMergeMode> Mode { get; init; } = _ => PresetMergeMode.Complete;

    /// <summary>En cas de conflit, retient la valeur de l'autre preset ; sans précision, l'existant est gardé.</summary>
    public Func<string, bool> TakeOther { get; init; } = _ => false;

    /// <summary>Réglages que l'autre preset donne, même à leur valeur de départ (voir <see cref="PresetImport.Given"/>).</summary>
    public IReadOnlyCollection<string>? Given { get; init; }

    /// <summary>Conflits réglés pour l'autre preset, nommés par leur chemin chez lui.</summary>
    internal IReadOnlySet<string>? TakeOtherAt { get; init; }

    /// <summary>Un élément présent des deux côtés est toujours un choix, même quand l'un dit tout ce que dit l'autre.</summary>
    internal bool AlwaysChoose { get; init; }
}

/// <summary>Résultat d'une fusion ; les presets d'origine ne sont pas modifiés.</summary>
/// <param name="Preset">Preset obtenu.</param>
/// <param name="Changes">Ce qui change dans le preset d'arrivée.</param>
/// <param name="Conflicts">Réglages remplis des deux côtés.</param>
public sealed record PresetMergeResult(Preset Preset, IReadOnlyList<PresetDifference> Changes, IReadOnlyList<PresetConflict> Conflicts)
{
    /// <summary>Remarques sur la fusion entière (codes <c>NTL-IMP-*</c>).</summary>
    public IReadOnlyList<ValidationIssue> Issues { get; init; } = [];
}

/// <summary>
/// Reprend tout ou partie d'un preset dans un autre, d'après la description JSON : aucun réglage n'a besoin d'être connu ici.
/// Un réglage resté à sa valeur par défaut d'un côté prend la valeur de l'autre ; les listes s'ajoutent, sans doublon.
/// </summary>
public static class PresetMerger
{
    public static PresetMergeResult Merge(Preset current, Preset other, PresetMergeOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(other);
        options ??= new PresetMergeOptions();
        var before = PresetTree.ToJson(current);
        var result = PresetTree.ToJson(current);
        var source = PresetTree.ToJson(other);
        var run = new Run(options, before, source);
        foreach (var path in options.Parts ?? PresetParts.Filled(other, options.Given).Select(p => p.Id).ToList())
        {
            // Un réglage précis suit le mode donné à sa partie.
            var mode = options.Mode(path);
            var value = PresetContract.FindNode(source, path);
            if (mode == PresetMergeMode.Replace)
            {
                PresetTree.Put(result, path, value);
                continue;
            }

            var property = PropertyOf(path);
            var merged = run.Value(property, PresetContract.FindNode(result, path), value, PresetContract.FindNode(PresetParts.Defaults, path), path, null);
            PresetTree.Put(result, path, merged);
        }

        var preset = PresetTree.FromJson(result);
        var changes = PresetComparison.Compare(before, result, includeHeader: false);
        preset.System = SystemOf(current, other, changes);
        return new PresetMergeResult(preset, changes, run.Conflicts) { Issues = Check(current, other, options.Parts) };
    }

    /// <summary>Remarques à montrer avant de reprendre un preset : des réglages d'un autre système n'auraient aucun effet.</summary>
    /// <param name="current">Preset d'arrivée.</param>
    /// <param name="other">Preset repris.</param>
    /// <param name="parts">Parties reprises ; null = toutes.</param>
    public static IReadOnlyList<ValidationIssue> Check(Preset current, Preset other, IReadOnlyCollection<string>? parts = null)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(other);
        if (current.System == other.System || IsEmpty(current))
        {
            return [];
        }

        var moved = PresetTree.FromJson(PresetTree.ToJson(other));
        moved.System = current.System;
        var unused = PresetSections.FilledButUnused(moved).Where(s => parts is null || parts.Any(p => PresetParts.IsWithin(p, s) || PresetParts.IsWithin(s, p))).ToList();
        return unused.Count == 0 ? [] :
        [
            new ValidationIssue(IssueSeverity.Warning, ImportIssueCodes.OtherSystem, $"Réglages {other.System} sans effet dans un preset {current.System}.")
            {
                Path = "system",
                Detail = $"Parties : {string.Join(" ; ", unused.SelectMany(Titles).Distinct(StringComparer.Ordinal))}. Repris dans un preset vide, ils en feraient un preset {other.System}.",
            },
        ];

        // « deployment.wds » est une partie, « linux » en réunit plusieurs.
        IEnumerable<string> Titles(string section) => PresetParts.Filled(moved).Where(p => PresetParts.IsWithin(p.Id, section) || PresetParts.IsWithin(section, p.Id)).Select(p => p.Title);
    }

    /// <summary>Un preset encore vide prend le système de ce qu'il reçoit.</summary>
    internal static PresetSystem SystemOf(Preset current, Preset other, IReadOnlyList<PresetDifference> changes) => changes.Count > 0 && IsEmpty(current) ? other.System : current.System;

    private static bool IsEmpty(Preset preset) => PresetParts.Filled(preset).Count == 0;

    private static JsonPropertyInfo PropertyOf(string path)
    {
        var type = typeof(Preset);
        JsonPropertyInfo? property = null;
        foreach (var name in path.Split('.'))
        {
            property = PresetContract.FindProperty(PresetContract.TypeInfo(type), name) ?? throw new ArgumentException($"Partie de preset inconnue : {path}.", nameof(path));
            type = property.PropertyType;
        }

        return property!;
    }

    private sealed class Run(PresetMergeOptions options, JsonObject root, JsonObject source)
    {
        public List<PresetConflict> Conflicts { get; } = [];

        public JsonNode? Value(JsonPropertyInfo property, JsonNode? current, JsonNode? other, JsonNode? initial, string path, string? item)
        {
            if (PresetTree.Same(current, other) || (PresetTree.Same(other, initial) && !PresetParts.HasGiven(options.Given, path)))
            {
                return current?.DeepClone();
            }

            var info = PresetContract.TypeInfo(property.PropertyType);
            if (info.Kind == JsonTypeInfoKind.Enumerable && info.ElementType is { } element)
            {
                return List(property, element, current as JsonArray ?? [], other as JsonArray ?? [], initial as JsonArray, path);
            }

            if (PresetTree.Same(current, initial))
            {
                return other?.DeepClone();
            }

            // Un objet toujours présent est une suite de réglages indépendants ; un objet facultatif (compte, détection, condition) un tout.
            if (info.Kind == JsonTypeInfoKind.Object && property.PropertyType != typeof(SecretValue) && current is JsonObject left && other is JsonObject right && initial is JsonObject defaults)
            {
                return Object(info, left, right, defaults, path, item);
            }

            if (current is JsonObject whole && other is JsonObject wholeOther && info.Kind == JsonTypeInfoKind.Object && property.PropertyType != typeof(SecretValue)
                && !options.AlwaysChoose && Superset(property.PropertyType, whole, wholeOther) is { } superset)
            {
                return superset;
            }

            return Choose(property, current, other, path, item);
        }

        private JsonObject Object(JsonTypeInfo info, JsonObject current, JsonObject other, JsonObject initial, string path, string? item)
        {
            var result = new JsonObject();
            var conflicts = Conflicts.Count;
            var secrets = new List<JsonPropertyInfo>();
            foreach (var property in PresetTree.Properties(info))
            {
                // Le mot de passe d'un autre compte ne complète pas celui-ci : les secrets se décident après leurs voisins.
                if (property.PropertyType == typeof(SecretValue))
                {
                    secrets.Add(property);
                }

                var value = secrets.Contains(property)
                    ? current[property.Name]?.DeepClone()
                    : Value(property, current[property.Name], other[property.Name], initial[property.Name], path + "." + property.Name, item);
                if (value is not null)
                {
                    result[property.Name] = value;
                }
            }

            var mixed = Conflicts.Count > conflicts;
            foreach (var property in secrets)
            {
                var (left, right) = (current[property.Name], other[property.Name]);
                var childPath = path + "." + property.Name;
                var value = mixed && right is not null && !PresetTree.Same(left, right)
                    ? Choose(property, left, right, childPath, item)
                    : Value(property, left, right, initial[property.Name], childPath, item);
                result.Remove(property.Name);
                if (value is not null)
                {
                    result[property.Name] = value;
                }
            }

            return result;
        }

        private JsonArray List(JsonPropertyInfo property, Type elementType, JsonArray current, JsonArray other, JsonArray? initial, string path)
        {
            // Une liste remplie d'office (langues, types de mise à jour) n'a rien d'un choix à compléter.
            if (initial is { Count: > 0 } && PresetTree.Same(current, initial))
            {
                return (JsonArray)other.DeepClone();
            }

            var kept = current.Select(e => e?.DeepClone()).ToList();
            var pairs = PresetLists.Match(elementType, current, other, PresetLists.ComparerOf(path)).Where(p => p.Right >= 0).ToList();
            foreach (var pair in pairs.Where(p => p.Left >= 0))
            {
                if (current[pair.Left] is JsonObject left && PresetLists.Align(elementType, left, other[pair.Right]) is JsonObject right && !PresetTree.Same(left, right))
                {
                    kept[pair.Left] = (options.AlwaysChoose ? null : Superset(elementType, left, right)) ?? Choose(property, left, right, PresetPath.Index(path, pair.Left), pair.Label, PresetPath.Index(path, pair.Right));
                }
            }

            // Une clé supprimée par l'autre preset l'est après ce qui était là : ce qu'il y écrit ensuite passe derrière la suppression.
            var moved = elementType == typeof(RegistryOperation) ? pairs.Where(p => p.Left >= 0 && IsErased(p, pairs, other)).ToList() : [];
            var added = pairs.Where(p => p.Left < 0).Concat(moved).OrderBy(p => p.Right).Select(p => p.Left < 0 ? other[p.Right]?.DeepClone() : kept[p.Left]).ToList();
            var result = new JsonArray([.. kept.Where((_, i) => moved.All(m => m.Left != i))]);
            Renumber(result, added);
            added.ForEach(result.Add);
            return result;
        }

        /// <summary>Une suppression ajoutée par l'autre preset, avant cet élément chez lui, porte sur sa clé ou une clé qui la contient.</summary>
        private static bool IsErased(PresetLists.Pair pair, List<PresetLists.Pair> pairs, JsonArray other)
        {
            var key = Key(other[pair.Right]);
            return pairs.Any(p => p.Left < 0 && p.Right < pair.Right && (string?)other[p.Right]?["kind"] == "deleteKey"
                && key.StartsWith(Key(other[p.Right]), StringComparison.OrdinalIgnoreCase));

            static string Key(JsonNode? operation) => (string?)operation?["key"] is { } text ? (OfflineRegistryTranslator.NormalizeKey(text) ?? text) + '\\' : string.Empty;
        }

        private JsonNode? Choose(JsonPropertyInfo property, JsonNode? current, JsonNode? other, string path, string? item, string? otherPath = null)
        {
            var takeOther = options.TakeOther(path) || options.TakeOtherAt?.Contains(otherPath ?? path) == true;
            var (currentText, otherText) = PresetNamesText.Pair(path, property, current, other, first: root, second: source);
            Conflicts.Add(new PresetConflict(PresetParts.Of(path), path, item, PresetComparison.Show(property, current, other), PresetComparison.Show(property, other, current), takeOther)
            {
                OtherPath = otherPath ?? path,
                Name = PresetNamesText.Name(root, path),
                CurrentText = currentText,
                OtherText = otherText,
            });
            return (takeOther ? other : current)?.DeepClone();
        }

        /// <summary>
        /// Celui des deux qui contient tout ce que dit l'autre, ou null s'ils se contredisent. Seul un champ vide ne dit rien : un mode, un
        /// oui ou non et un nombre sont des choix, même à leur valeur de départ.
        /// </summary>
        private static JsonObject? Superset(Type type, JsonObject left, JsonObject right)
        {
            var different = PresetTree.Properties(PresetContract.TypeInfo(type)).Where(p => !PresetTree.Same(left[p.Name], right[p.Name])).ToList();
            return different.All(p => SaysNothing(right, p)) ? (JsonObject)left.DeepClone()
                : different.All(p => SaysNothing(left, p)) ? (JsonObject)right.DeepClone()
                : null;

            bool SaysNothing(JsonObject item, JsonPropertyInfo property) => PresetTree.IsBlank(item[property.Name]) && !PresetComparison.HasMeaningWhenAbsent(type, property.Name);
        }

        /// <summary>Les éléments numérotés ajoutés passent après ceux qui étaient là.</summary>
        private static void Renumber(JsonArray current, List<JsonNode?> added)
        {
            var orders = current.Select(Order).OfType<int>().ToList();
            var others = added.Select(Order).OfType<int>().ToList();
            if (orders.Count == 0 || others.Count == 0 || (orders.Max() == 0 && others.All(o => o == 0)) || others.Min() > orders.Max())
            {
                return;
            }

            var shift = orders.Max() - others.Min() + 1;
            foreach (var element in added.OfType<JsonObject>().Where(e => Order(e) is not null))
            {
                element["order"] = Order(element)!.Value + shift;
            }

            static int? Order(JsonNode? element) => element is JsonObject item && item["order"] is JsonValue value && value.TryGetValue(out int order) ? order : null;
        }
    }
}
