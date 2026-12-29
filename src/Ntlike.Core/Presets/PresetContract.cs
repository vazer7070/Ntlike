using System.Collections;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Ntlike.Core.Files;
using Ntlike.Core.Serialization;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Presets;

/// <summary>
/// Contrat JSON du preset (métadonnées de <see cref="NtlikeJson.Options"/>) : propriétés connues, nullabilité, parcours
/// générique du texte (<see cref="JsonNode"/>) et des objets en mémoire avec des chemins pointés en camelCase.
/// </summary>
internal static class PresetContract
{
    private static readonly NullabilityInfoContext Nullability = new();
    private static readonly Lock NullabilityLock = new();

    public static JsonSerializerOptions Options => NtlikeJson.Options;

    public static JsonTypeInfo PresetTypeInfo => Options.GetTypeInfo(typeof(Preset));

    public static JsonTypeInfo TypeInfo(Type type) => Options.GetTypeInfo(type);

    public static JsonPropertyInfo? FindProperty(JsonTypeInfo typeInfo, string name)
    {
        foreach (var property in typeInfo.Properties)
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return property;
            }
        }

        return null;
    }

    /// <summary>Vrai si <c>null</c> est une valeur légitime pour la propriété (type valeur nullable ou référence annotée <c>?</c>).</summary>
    public static bool AcceptsNull(JsonPropertyInfo property)
    {
        var type = property.PropertyType;
        if (type.IsValueType)
        {
            return Nullable.GetUnderlyingType(type) is not null;
        }

        return property.IsSetNullable;
    }

    /// <summary>Vrai si les éléments de la collection portée par <paramref name="property"/> peuvent être null.</summary>
    public static bool ElementsAcceptNull(JsonPropertyInfo property, Type elementType)
    {
        if (elementType.IsValueType)
        {
            return Nullable.GetUnderlyingType(elementType) is not null;
        }

        if (property.AttributeProvider is not PropertyInfo member)
        {
            return false;
        }

        NullabilityInfo info;
        lock (NullabilityLock)
        {
            info = Nullability.Create(member);
        }

        var element = info.ElementType ?? (info.GenericTypeArguments.Length == 1 ? info.GenericTypeArguments[0] : null);
        return element is not null && element.ReadState != NullabilityState.NotNull;
    }

    /// <summary>Type .NET attendu au chemin pointé indiqué (null si le chemin ne correspond à aucune propriété).</summary>
    public static Type? ResolveType(string path)
    {
        Type type = typeof(Preset);
        foreach (var segment in Segments(path))
        {
            var info = TypeInfo(type);
            if (segment.Name is { } name)
            {
                if (info.Kind != JsonTypeInfoKind.Object || FindProperty(info, name) is not { } property)
                {
                    return null;
                }

                type = property.PropertyType;
            }
            else
            {
                if (info.ElementType is not { } element)
                {
                    return null;
                }

                type = element;
            }
        }

        return type;
    }

    /// <summary>Nœud JSON au chemin pointé indiqué (noms comparés sans tenir compte de la casse).</summary>
    public static JsonNode? FindNode(JsonNode? root, string path)
    {
        var node = root;
        foreach (var segment in Segments(path))
        {
            node = segment.Name is { } name
                ? (node as JsonObject)?[name]
                : node is JsonArray array && segment.Index < array.Count ? array[segment.Index] : null;
            if (node is null)
            {
                return null;
            }
        }

        return node;
    }

    internal static IEnumerable<(string? Name, int Index)> Segments(string path)
    {
        var i = 0;
        while (i < path.Length)
        {
            if (path[i] == '.')
            {
                i++;
                continue;
            }

            if (path[i] == '[')
            {
                var close = path.IndexOf(']', i);
                if (close < 0)
                {
                    yield break;
                }

                yield return (null, int.TryParse(path.AsSpan(i + 1, close - i - 1), out var index) ? index : int.MaxValue);
                i = close + 1;
                continue;
            }

            var end = path.IndexOfAny(['.', '['], i);
            if (end < 0)
            {
                end = path.Length;
            }

            yield return (path[i..end], 0);
            i = end;
        }
    }

    /// <summary>
    /// Parcourt le texte du preset selon le contrat : signale les propriétés inconnues (ignorées, donc perdues à l'enregistrement) et retire
    /// les valeurs <c>null</c> là où le modèle n'en accepte pas (la valeur par défaut est alors conservée).
    /// </summary>
    public static void Clean(JsonObject node, JsonTypeInfo typeInfo, string path, PresetSourceMap map, List<ValidationIssue> issues)
    {
        foreach (var (name, value) in node.ToList())
        {
            var childPath = PresetPath.Property(path, name);
            var property = FindProperty(typeInfo, name);
            if (property is null)
            {
                var suggestion = Suggest(typeInfo, name);
                issues.Add(new ValidationIssue(
                    IssueSeverity.Warning,
                    PresetIssueCodes.UnknownProperty,
                    $"Propriété inconnue ignorée : {ShortText.Quote(name)}{PresetPath.Describe(map.Find(childPath))}.")
                {
                    Path = childPath,
                    Detail = (suggestion is null ? string.Empty : $"Vouliez-vous écrire « {suggestion} » ? ") + "Elle ne sera pas conservée si le preset est enregistré.",
                });
                continue;
            }

            if (value is null)
            {
                if (!AcceptsNull(property))
                {
                    node.Remove(name);
                    issues.Add(new ValidationIssue(
                        IssueSeverity.Warning,
                        PresetIssueCodes.NullValueIgnored,
                        $"Valeur null ignorée{PresetPath.Describe(map.Find(childPath))} : la valeur par défaut est conservée.")
                    {
                        Path = childPath,
                    });
                }

                continue;
            }

            CleanValue(value, property, TypeInfo(property.PropertyType), childPath, map, issues);
        }
    }

    private static void CleanValue(JsonNode value, JsonPropertyInfo owner, JsonTypeInfo typeInfo, string path, PresetSourceMap map, List<ValidationIssue> issues)
    {
        switch (typeInfo.Kind)
        {
            case JsonTypeInfoKind.Object when value is JsonObject obj:
                Clean(obj, typeInfo, path, map, issues);
                break;

            case JsonTypeInfoKind.Enumerable when value is JsonArray array && typeInfo.ElementType is { } elementType:
            {
                var elementInfo = TypeInfo(elementType);
                var acceptsNull = ElementsAcceptNull(owner, elementType);
                var removed = new List<int>();
                for (var i = 0; i < array.Count; i++)
                {
                    var elementPath = PresetPath.Index(path, i);
                    if (array[i] is null)
                    {
                        if (!acceptsNull)
                        {
                            removed.Add(i);
                            issues.Add(new ValidationIssue(
                                IssueSeverity.Warning,
                                PresetIssueCodes.NullValueIgnored,
                                $"Élément null ignoré{PresetPath.Describe(map.Find(elementPath))}.")
                            {
                                Path = elementPath,
                            });
                        }

                        continue;
                    }

                    if (array[i] is JsonObject element && elementInfo.Kind == JsonTypeInfoKind.Object)
                    {
                        Clean(element, elementInfo, elementPath, map, issues);
                    }
                }

                for (var i = removed.Count - 1; i >= 0; i--)
                {
                    array.RemoveAt(removed[i]);
                }

                break;
            }

            case JsonTypeInfoKind.Dictionary when value is JsonObject dictionary && typeInfo.ElementType is { } valueType:
            {
                var valueInfo = TypeInfo(valueType);
                if (valueInfo.Kind != JsonTypeInfoKind.Object)
                {
                    break;
                }

                foreach (var (key, item) in dictionary)
                {
                    if (item is JsonObject itemObject)
                    {
                        Clean(itemObject, valueInfo, PresetPath.Property(path, key), map, issues);
                    }
                }

                break;
            }
        }
    }

    /// <summary>Nom de propriété connu le plus proche (casse, tirets et soulignés ignorés, ou distance d'édition ≤ 2).</summary>
    private static string? Suggest(JsonTypeInfo typeInfo, string name)
    {
        static string Simplify(string s) => s.Replace("_", string.Empty, StringComparison.Ordinal).Replace("-", string.Empty, StringComparison.Ordinal).ToLowerInvariant();

        var simple = Simplify(name);
        string? best = null;
        var bestDistance = int.MaxValue;
        foreach (var property in typeInfo.Properties)
        {
            var candidate = Simplify(property.Name);
            var distance = candidate == simple ? 0 : Distance(candidate, simple);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = property.Name;
            }
        }

        return bestDistance <= Math.Min(2, Math.Max(0, simple.Length / 3)) ? best : null;
    }

    private static int Distance(string a, string b)
    {
        if (Math.Abs(a.Length - b.Length) > 2)
        {
            return int.MaxValue;
        }

        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++)
        {
            previous[j] = j;
        }

        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + cost);
            }

            (previous, current) = (current, previous);
        }

        return previous[b.Length];
    }

    /// <summary>
    /// Parcourt un objet en mémoire selon le contrat JSON : appelle <paramref name="visit"/> pour chaque valeur
    /// (propriété ou élément de collection) avec son chemin pointé et la propriété qui la porte.
    /// </summary>
    public static void Visit(object root, Action<PresetValueVisit> visit) =>
        VisitObject(root, TypeInfo(root.GetType()), string.Empty, visit, depth: 0);

    private static void VisitObject(object obj, JsonTypeInfo typeInfo, string path, Action<PresetValueVisit> visit, int depth)
    {
        if (depth > 32)
        {
            return;
        }

        foreach (var property in typeInfo.Properties)
        {
            if (property.Get is not { } getter)
            {
                continue;
            }

            var value = getter(obj);
            var childPath = PresetPath.Property(path, property.Name);
            visit(new PresetValueVisit(childPath, property, value, IsElement: false));
            if (value is null)
            {
                continue;
            }

            var valueInfo = TypeInfo(property.PropertyType);
            switch (valueInfo.Kind)
            {
                case JsonTypeInfoKind.Object:
                    VisitObject(value, valueInfo, childPath, visit, depth + 1);
                    break;

                case JsonTypeInfoKind.Enumerable when value is IEnumerable items && valueInfo.ElementType is { } elementType:
                {
                    var elementInfo = TypeInfo(elementType);
                    var index = 0;
                    foreach (var item in items)
                    {
                        var elementPath = PresetPath.Index(childPath, index++);
                        visit(new PresetValueVisit(elementPath, property, item, IsElement: true));
                        if (item is not null && elementInfo.Kind == JsonTypeInfoKind.Object)
                        {
                            VisitObject(item, elementInfo, elementPath, visit, depth + 1);
                        }
                    }

                    break;
                }
            }
        }
    }
}

/// <summary>Valeur rencontrée lors du parcours d'un preset en mémoire.</summary>
/// <param name="Path">Chemin pointé (ex. <c>unattend.localAccounts[0].password</c>).</param>
/// <param name="Property">Propriété JSON qui porte la valeur (la collection pour un élément).</param>
/// <param name="Value">Valeur (peut être null).</param>
/// <param name="IsElement">Vrai pour un élément de collection.</param>
internal readonly record struct PresetValueVisit(string Path, JsonPropertyInfo Property, object? Value, bool IsElement);
