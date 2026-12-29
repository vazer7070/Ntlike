using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Ntlike.Core.Serialization;

namespace Ntlike.Core.Presets;

/// <summary>
/// Schéma JSON (draft 2020-12) des fichiers preset, généré à partir du type <see cref="Preset"/> par
/// <see cref="JsonSchemaExporter"/> : structure, énumérations, valeurs par défaut et propriétés inconnues refusées.
/// Le fichier publié <c>docs/presets.schema.json</c> est vérifié par les tests (régénération : variable
/// d'environnement <c>NTLIKE_UPDATE_SCHEMA=1</c> lors de l'exécution des tests).
/// </summary>
/// <remarks>
/// Le schéma décrit la forme canonique écrite par <see cref="PresetSerializer.Save"/>. Le chargement reste plus tolérant :
/// noms de propriétés sans tenir compte de la casse, énumérations en nombres, nombres entre guillemets, commentaires.
/// </remarks>
public static class PresetSchema
{
    /// <summary>Métaschéma utilisé (JSON Schema draft 2020-12).</summary>
    public const string MetaSchemaUri = "https://json-schema.org/draft/2020-12/schema";

    private static readonly Dictionary<string, string> RootDescriptions = new(StringComparer.Ordinal)
    {
        ["schemaVersion"] = "Version du format de fichier (absente = 1).",
        ["name"] = "Nom du preset.",
        ["system"] = "Système des images à personnaliser (absent = Windows).",
        ["description"] = "Description libre.",
        ["author"] = "Auteur.",
        ["createdAt"] = "Date de création (ISO 8601).",
        ["modifiedAt"] = "Date de dernière modification (ISO 8601).",
        ["components"] = "Suppression d'ensembles, d'applications, de capacités, de fonctionnalités, de paquets, de tâches et de fichiers.",
        ["features"] = "Activation de fonctionnalités, ajout de capacités et d'applications provisionnées.",
        ["updates"] = "Intégration de mises à jour (.msu/.cab).",
        ["drivers"] = "Intégration et suppression de pilotes.",
        ["registry"] = "Réglages du registre hors ligne (catalogue, fichiers .reg, opérations personnalisées).",
        ["services"] = "Mode de démarrage et suppression des services.",
        ["settings"] = "Paramètres système hors ligne (langue, fuseau, associations, fichiers, OEM).",
        ["unattend"] = "Fichier de réponses (unattend.xml / autounattend.xml).",
        ["domain"] = "Jonction au domaine.",
        ["postSetup"] = "Logiciels et scripts exécutés après l'installation.",
        ["secureBoot"] = "Certificats Secure Boot des ordinateurs installés.",
        ["bootImage"] = "Images de démarrage (boot.wim) et de récupération (WinRE).",
        ["media"] = "Contenu du support d'installation : fichiers ajoutés et retirés, édition et canal, clé.",
        ["output"] = "Reconstruction, compression, découpage, création d'ISO et de disque virtuel.",
        ["build"] = "Rapport, inventaires, identité et points de reprise de la construction.",
        ["deployment"] = "Intégrations FOG, WDS, kit de déploiement réseau et démarrage PXE.",
        ["trial"] = "Essai de l'image construite dans une machine virtuelle.",
        ["additions"] = "Éléments ajoutés à Windows : certificats, cartes et lecteurs réseau, proxy, services, tâches, raccourcis, polices, stratégies, alimentation.",
        ["commands"] = "Commandes libres exécutées pendant la construction.",
        ["linux"] = "Modifications d'une image Linux.",
    };

    private static readonly JsonSerializerOptions SchemaOptions = CreateSchemaOptions();

    /// <summary>Texte du schéma (indentation de deux espaces, fins de ligne LF, saut de ligne final).</summary>
    public static string Generate() => GenerateNode().ToJsonString(PresetSerializer.WriteOptions) + "\n";

    /// <summary>Schéma d'un réglage, d'une section ou d'un élément de liste, sans renvoi vers le reste du document.</summary>
    /// <param name="path">Chemin sans numéro : <c>unattend.localAccounts</c>, <c>unattend.localAccounts[].password</c>.</param>
    /// <returns>Null si le chemin n'existe pas.</returns>
    public static JsonObject? Of(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var root = GenerateNode();
        JsonObject? node = root;
        foreach (var segment in path.Replace("[", ".[", StringComparison.Ordinal).Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            node = Follow(root, node);
            node = segment[0] == '['
                ? node?["items"] as JsonObject
                : (node?["properties"] as JsonObject)?.FirstOrDefault(p => string.Equals(p.Key, segment, StringComparison.OrdinalIgnoreCase)).Value as JsonObject;
        }

        return node is null ? null : Expand(root, node);
    }

    private static JsonObject? Follow(JsonObject root, JsonObject? node) => (string?)node?["$ref"] is { } reference
        ? Follow(root, reference.TrimStart('#').Split('/', StringSplitOptions.RemoveEmptyEntries).Aggregate((JsonNode?)root, (at, name) => at?[name.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal)]) as JsonObject)
        : node;

    private static JsonObject Expand(JsonObject root, JsonObject node)
    {
        var result = new JsonObject();
        foreach (var (name, value) in node["$ref"] is null ? node : (Follow(root, node) ?? []).Concat(node.Where(p => p.Key != "$ref")))
        {
            result[name] = value switch
            {
                JsonObject child => Expand(root, child),
                JsonArray list => new JsonArray([.. list.Select(i => i is JsonObject child ? Expand(root, child) : i?.DeepClone())]),
                _ => value?.DeepClone(),
            };
        }

        return result;
    }

    /// <summary>Schéma sous forme d'arbre JSON.</summary>
    public static JsonObject GenerateNode()
    {
        var exporterOptions = new JsonSchemaExporterOptions
        {
            TreatNullObliviousAsNonNullable = true,
            TransformSchemaNode = Transform,
        };
        var generated = JsonSchemaExporter.GetJsonSchemaAsNode(SchemaOptions, typeof(Preset), exporterOptions).AsObject();

        var schema = new JsonObject
        {
            ["$schema"] = MetaSchemaUri,
            ["title"] = "Preset NTLike",
            ["description"] = "Fichier de personnalisation d'image Windows (*.ntlike.json). Documentation : docs/presets.md.",
        };
        foreach (var (key, value) in generated.ToList())
        {
            generated.Remove(key);
            if (key == "properties" && value is JsonObject properties)
            {
                var ordered = new JsonObject
                {
                    ["$schema"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["description"] = "Adresse du schéma JSON (aide à la saisie dans les éditeurs) ; ignorée par NTLike.",
                    },
                };
                foreach (var (name, property) in properties.ToList())
                {
                    properties.Remove(name);
                    ordered[name] = property;
                }

                schema[key] = ordered;
            }
            else
            {
                schema[key] = value;
            }
        }

        return schema;
    }

    private static JsonSerializerOptions CreateSchemaOptions()
    {
        var options = new JsonSerializerOptions(NtlikeJson.Options)
        {
            NumberHandling = JsonNumberHandling.Strict,
            RespectNullableAnnotations = true,
        };
        options.MakeReadOnly();
        return options;
    }

    private static JsonNode Transform(JsonSchemaExporterContext context, JsonNode node)
    {
        if (node is not JsonObject schema)
        {
            return node;
        }

        var type = Nullable.GetUnderlyingType(context.TypeInfo.Type) ?? context.TypeInfo.Type;
        if (type.IsEnum && type.IsDefined(typeof(FlagsAttribute), inherit: false))
        {
            schema = FlagsSchema(type, nullable: Nullable.GetUnderlyingType(context.TypeInfo.Type) is not null);
        }

        if (context.TypeInfo.Kind == JsonTypeInfoKind.Object && schema.ContainsKey("properties"))
        {
            schema["additionalProperties"] = false;
        }

        if (context.PropertyInfo is { } property)
        {
            if (property.DeclaringType == typeof(Preset))
            {
                if (RootDescriptions.TryGetValue(property.Name, out var description))
                {
                    schema["description"] = description;
                }

                if (property.Name == "schemaVersion")
                {
                    schema["minimum"] = 1;
                    schema["maximum"] = Preset.CurrentSchemaVersion;
                }
            }

            if (DefaultValue(property) is { } defaultValue)
            {
                schema["default"] = defaultValue;
            }
        }

        return schema;
    }

    /// <summary>Énumération combinable : noms séparés par des virgules (forme écrite par NTLike) ou valeur numérique.</summary>
    private static JsonObject FlagsSchema(Type type, bool nullable)
    {
        var names = Enum.GetNames(type).Select(n => JsonNamingPolicy.CamelCase.ConvertName(n)).ToList();
        var alternatives = string.Join('|', names);
        var maximum = Enum.GetValues(type).Cast<object>().Select(Convert.ToInt64).Aggregate(0L, (a, b) => a | b);
        var anyOf = new JsonArray
        {
            new JsonObject
            {
                ["type"] = "string",
                ["pattern"] = $"^\\s*({alternatives})(\\s*,\\s*({alternatives}))*\\s*$",
            },
            new JsonObject
            {
                ["type"] = "integer",
                ["minimum"] = 0,
                ["maximum"] = maximum,
            },
        };
        if (nullable)
        {
            anyOf.Add(new JsonObject { ["type"] = "null" });
        }

        return new JsonObject
        {
            ["description"] = "Valeurs combinables, séparées par des virgules : " + string.Join(", ", names) + ".",
            ["anyOf"] = anyOf,
        };
    }

    /// <summary>Valeur par défaut d'une propriété simple (texte non vide, nombre, booléen, énumération, liste non vide de valeurs simples).</summary>
    private static JsonNode? DefaultValue(JsonPropertyInfo property)
    {
        if (property.Get is not { } getter
            || property.DeclaringType.GetConstructor(Type.EmptyTypes) is not { } constructor)
        {
            return null;
        }

        var kind = SchemaOptions.GetTypeInfo(property.PropertyType).Kind;
        if (kind is JsonTypeInfoKind.Object or JsonTypeInfoKind.Dictionary)
        {
            return null;
        }

        var value = getter(constructor.Invoke(null));
        if (value is null or "")
        {
            return null;
        }

        var node = JsonSerializer.SerializeToNode(value, property.PropertyType, NtlikeJson.Options);
        if (node is JsonArray { Count: 0 })
        {
            return null;
        }

        if (node is JsonArray array && array.Any(item => item is JsonObject or JsonArray))
        {
            return null;
        }

        return node;
    }
}
