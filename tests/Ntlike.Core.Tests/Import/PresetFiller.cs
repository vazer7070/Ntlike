using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Ntlike.Core.Import;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Tests.Import;

/// <summary>
/// Donne à chaque réglage d'un preset une valeur différente de celle de départ, d'après sa seule description : une propriété
/// ajoutée au modèle est essayée sans rien écrire de plus.
/// </summary>
internal static class PresetFiller
{
    /// <summary>Chemin de chaque réglage ; <c>[]</c> désigne un élément de liste, <c>?</c> un objet facultatif.</summary>
    public static IReadOnlyList<string> Paths { get; } = Walk(PresetContract.PresetTypeInfo, string.Empty).Where(p => p != "schemaVersion").ToList();

    /// <summary>Preset de départ avec un seul réglage changé.</summary>
    /// <param name="path">Chemin tiré de <see cref="Paths"/>.</param>
    /// <param name="variant">Deux variantes donnent deux valeurs différentes.</param>
    /// <param name="text">Texte des propriétés libres.</param>
    public static Preset With(string path, int variant = 0, Func<string, string>? text = null)
    {
        var document = PresetTree.ToJson(new Preset());
        Put(document, path, variant, text ?? (p => $"valeur {variant} de {p}"));
        return PresetTree.FromJson(document);
    }

    /// <summary>Preset où tous les réglages sont changés.</summary>
    public static Preset Full(int variant = 0, Func<string, string>? text = null)
    {
        var document = PresetTree.ToJson(new Preset());
        foreach (var path in Paths)
        {
            Put(document, path, variant, text ?? (p => $"valeur {variant} de {p}"));
        }

        return PresetTree.FromJson(document);
    }

    /// <summary>Copie d'un preset écrit en JSON, avec un seul réglage changé.</summary>
    public static JsonObject Changed(JsonObject document, string path, int variant, Func<string, string> text)
    {
        var copy = (JsonObject)document.DeepClone();
        Put(copy, path, variant, text);
        return copy;
    }

    private static IEnumerable<string> Walk(JsonTypeInfo type, string path)
    {
        foreach (var property in PresetTree.Properties(type))
        {
            var child = PresetPath.Property(path, property.Name);
            var info = PresetContract.TypeInfo(property.PropertyType);
            switch (info.Kind)
            {
                case JsonTypeInfoKind.Object:
                    foreach (var inner in Walk(info, child))
                    {
                        yield return inner;
                    }

                    break;
                case JsonTypeInfoKind.Enumerable when PresetContract.TypeInfo(info.ElementType!).Kind == JsonTypeInfoKind.Object:
                    foreach (var inner in Walk(PresetContract.TypeInfo(info.ElementType!), child + "[]"))
                    {
                        yield return inner;
                    }

                    break;
                default:
                    yield return child;
                    break;
            }
        }
    }

    private static void Put(JsonObject root, string path, int variant, Func<string, string> text)
    {
        var node = root;
        var type = typeof(Preset);
        var parts = path.Split('.');
        for (var i = 0; i < parts.Length; i++)
        {
            var isList = parts[i].EndsWith("[]", StringComparison.Ordinal);
            var name = isList ? parts[i][..^2] : parts[i];
            var property = PresetContract.FindProperty(PresetContract.TypeInfo(type), name)!;
            type = property.PropertyType;
            if (i == parts.Length - 1)
            {
                node[name] = Value(type, node[name], variant, () => text(path));
                return;
            }

            if (isList)
            {
                type = PresetContract.TypeInfo(type).ElementType!;
                if (node[name] is not JsonArray { Count: > 0 } array)
                {
                    node[name] = array = [PresetTree.DefaultsOf(type)];
                }

                node = array[0]!.AsObject();
            }
            else
            {
                node = (node[name] ??= PresetTree.DefaultsOf(type)).AsObject();
            }
        }
    }

    private static JsonNode Value(Type declared, JsonNode? initial, int variant, Func<string> text)
    {
        var type = Nullable.GetUnderlyingType(declared) ?? declared;
        if (PresetContract.TypeInfo(type) is { Kind: JsonTypeInfoKind.Enumerable, ElementType: { } element })
        {
            return new JsonArray(Value(element, null, variant, text));
        }

        if (type == typeof(string))
        {
            return text();
        }

        if (type == typeof(bool))
        {
            return !((bool?)initial ?? false);
        }

        if (type == typeof(int))
        {
            return ((int?)initial ?? 0) + 1 + variant;
        }

        if (type == typeof(DateTimeOffset))
        {
            return new DateTimeOffset(2026, 1, 1 + variant, 0, 0, 0, TimeSpan.Zero);
        }

        if (type.IsEnum)
        {
            var names = Enum.GetNames(type).Select(n => System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(n)).Where(n => n != (string?)initial).ToList();
            return names[Math.Min(variant, names.Count - 1)];
        }

        throw new NotSupportedException($"Type de réglage à ajouter ici : {type}.");
    }
}
