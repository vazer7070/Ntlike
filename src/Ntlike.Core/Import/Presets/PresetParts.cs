using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Import;

/// <summary>Partie d'un preset qu'on peut reprendre, comparer ou remplacer seule.</summary>
/// <param name="Id">Chemin dans le fichier : <c>unattend</c>, <c>deployment.fog</c>, <c>linux.packages</c>.</param>
/// <param name="Title">Nom affiché.</param>
public sealed record PresetPart(string Id, string Title);

/// <summary>
/// Parties d'un preset, déduites de sa description JSON : une section ajoutée au modèle apparaît ici sans autre changement.
/// Une section faite seulement de sous-sections (<c>deployment</c>, <c>linux</c>) est découpée.
/// </summary>
public static class PresetParts
{
    /// <summary>Partie des propriétés qui décrivent le preset (nom, auteur…).</summary>
    public const string HeaderId = "preset";

    private static readonly string[] HeaderProperties = ["schemaVersion", "name", "system", "description", "author", "createdAt", "modifiedAt"];

    /// <summary>Noms affichés ; une partie absente d'ici est montrée sous son nom dans le fichier.</summary>
    private static readonly Dictionary<string, string> Titles = new(StringComparer.Ordinal)
    {
        [HeaderId] = "Description du preset",
        ["components"] = "Composants, fichiers et tâches retirés",
        ["features"] = "Fonctionnalités et applications",
        ["languages"] = "Langues",
        ["updates"] = "Mises à jour",
        ["drivers"] = "Pilotes",
        ["registry"] = "Réglages et registre",
        ["services"] = "Services",
        ["settings"] = "Paramètres système",
        ["additions"] = "Ajouts",
        ["commands"] = "Commandes",
        ["unattend"] = "Fichier de réponses",
        ["domain"] = "Domaine",
        ["postSetup"] = "Logiciels et post-installation",
        ["secureBoot"] = "Secure Boot des ordinateurs",
        ["bootImage"] = "Images de démarrage",
        ["media"] = "Support",
        ["output"] = "Sortie",
        ["build"] = "Construction",
        ["deployment.fog"] = "FOG",
        ["deployment.wds"] = "WDS",
        ["deployment.network"] = "Kit réseau",
        ["deployment.pxe"] = "PXE",
        ["deployment.upgrade"] = "Mise à niveau",
        ["trial"] = "Essai",
        ["linux.image"] = "Linux : image",
        ["linux.repositories"] = "Linux : dépôts",
        ["linux.registration"] = "Linux : abonnement",
        ["linux.packages"] = "Linux : paquets",
        ["linux.snaps"] = "Linux : snaps",
        ["linux.flatpaks"] = "Linux : flatpaks",
        ["linux.kernel"] = "Linux : noyau",
        ["linux.identity"] = "Linux : identité et comptes",
        ["linux.settings"] = "Linux : réglages",
        ["linux.services"] = "Linux : services",
        ["linux.network"] = "Linux : réseau",
        ["linux.security"] = "Linux : sécurité",
        ["linux.boot"] = "Linux : démarrage",
        ["linux.desktop"] = "Linux : bureau",
        ["linux.files"] = "Linux : fichiers",
        ["linux.domain"] = "Linux : annuaire",
        ["linux.printers"] = "Linux : imprimantes",
        ["linux.shares"] = "Linux : partages",
        ["linux.software"] = "Linux : logiciels",
        ["linux.scripts"] = "Linux : scripts",
        ["linux.firstBoot"] = "Linux : premier démarrage",
        ["linux.install"] = "Linux : installation",
        ["linux.media"] = "Linux : support",
        ["linux.output"] = "Linux : sortie",
    };

    private static readonly Lazy<IReadOnlyList<PresetPart>> Parts = new(() => Build(PresetContract.PresetTypeInfo).ToList());

    private static readonly Lazy<JsonObject> DefaultDocument = new(() => PresetTree.ToJson(new Preset()));

    /// <summary>Toutes les parties, dans l'ordre du fichier, sans les propriétés qui décrivent le preset.</summary>
    public static IReadOnlyList<PresetPart> All => Parts.Value;

    /// <summary>Partie d'un chemin : <c>deployment.fog.menu.timeoutSeconds</c> donne <c>deployment.fog</c>.</summary>
    public static PresetPart Of(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return All.FirstOrDefault(p => IsWithin(path, p.Id)) ?? new PresetPart(HeaderId, Titles[HeaderId]);
    }

    /// <summary>Parties qui portent au moins un réglage différent des valeurs de départ, ou donné (voir <see cref="PresetImport.Given"/>).</summary>
    public static IReadOnlyList<PresetPart> Filled(Preset preset, IReadOnlyCollection<string>? given = null)
    {
        ArgumentNullException.ThrowIfNull(preset);
        var document = PresetTree.ToJson(preset);
        return All.Where(p => HasGiven(given, p.Id) || !PresetTree.Same(PresetContract.FindNode(document, p.Id), PresetContract.FindNode(DefaultDocument.Value, p.Id))).ToList();
    }

    /// <summary>Un des réglages donnés est <paramref name="path"/>, ou se trouve à l'intérieur.</summary>
    internal static bool HasGiven(IReadOnlyCollection<string>? given, string path) => given?.Any(g => IsWithin(g, path)) == true;

    /// <summary>
    /// Chemins désignés par l'utilisateur : une partie, un groupe (<c>deployment</c>, <c>linux</c>) ou un réglage précis
    /// (<c>registry.tweaks</c>).
    /// </summary>
    /// <param name="names">Chemins demandés.</param>
    /// <param name="unknown">Chemins qui n'existent pas.</param>
    public static IReadOnlyList<string> Resolve(IEnumerable<string> names, out IReadOnlyList<string> unknown)
    {
        ArgumentNullException.ThrowIfNull(names);
        var found = new List<string>();
        var missing = new List<string>();
        foreach (var name in names.SelectMany(n => n.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)))
        {
            if (PresetTree.Normalize(name) is { } path && !HeaderProperties.Contains(path, StringComparer.Ordinal))
            {
                found.Add(path);
            }
            else
            {
                missing.Add(name);
            }
        }

        unknown = missing;
        return found.Distinct(StringComparer.Ordinal).Where(p => !found.Any(o => o != p && IsWithin(p, o))).ToList();
    }

    internal static JsonObject Defaults => DefaultDocument.Value;

    internal static bool IsHeader(string property) => HeaderProperties.Contains(property, StringComparer.Ordinal);

    /// <summary>Vrai si <paramref name="path"/> est <paramref name="parent"/> ou un réglage à l'intérieur.</summary>
    public static bool IsWithin(string path, string parent)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(parent);
        return path.StartsWith(parent, StringComparison.Ordinal) && (path.Length == parent.Length || path[parent.Length] is '.' or '[');
    }

    internal static IEnumerable<PresetPart> Build(JsonTypeInfo preset)
    {
        foreach (var property in preset.Properties.Where(p => p.Get is not null && !IsHeader(p.Name)))
        {
            var info = PresetContract.TypeInfo(property.PropertyType);
            var children = info.Kind == JsonTypeInfoKind.Object ? info.Properties.Where(p => p.Get is not null).ToList() : [];
            if (children.Count > 1 && children.All(c => PresetContract.TypeInfo(c.PropertyType).Kind == JsonTypeInfoKind.Object || PresetTree.IsObjectList(c.PropertyType)))
            {
                foreach (var child in children)
                {
                    yield return Part(property.Name + "." + child.Name);
                }
            }
            else
            {
                yield return Part(property.Name);
            }
        }
    }

    private static PresetPart Part(string id) => new(id, Titles.GetValueOrDefault(id, id));
}

/// <summary>Lecture d'un preset comme arbre JSON, guidée par sa description.</summary>
internal static class PresetTree
{
    public static JsonObject ToJson(Preset preset) => JsonSerializer.SerializeToNode(preset, PresetSerializer.WriteOptions)!.AsObject();

    public static Preset FromJson(JsonObject document) => document.Deserialize<Preset>(PresetContract.Options)!;

    public static bool Same(JsonNode? left, JsonNode? right) => JsonNode.DeepEquals(left, right);

    /// <summary>Rien n'est rempli : ni valeur, ni texte, ni élément.</summary>
    public static bool IsBlank(JsonNode? value) => value is null or JsonArray { Count: 0 } || (value is JsonValue text && text.TryGetValue(out string? s) && s.Length == 0);

    public static bool IsObjectList(Type type) =>
        PresetContract.TypeInfo(type) is { Kind: JsonTypeInfoKind.Enumerable, ElementType: { } element } && PresetContract.TypeInfo(element).Kind == JsonTypeInfoKind.Object;

    /// <summary>Propriétés écrites dans le fichier.</summary>
    public static IEnumerable<JsonPropertyInfo> Properties(JsonTypeInfo type) => type.Properties.Where(p => p.Get is not null && p.Set is not null);

    /// <summary>Valeurs de départ d'un élément de liste ou d'un objet facultatif.</summary>
    public static JsonObject DefaultsOf(Type type) => JsonSerializer.SerializeToNode(PresetContract.TypeInfo(type).CreateObject!(), type, PresetSerializer.WriteOptions)!.AsObject();

    /// <summary>Chemin écrit avec la casse du modèle, ou null s'il n'existe pas ; les listes ne se parcourent pas.</summary>
    public static string? Normalize(string path)
    {
        var type = typeof(Preset);
        var result = new List<string>();
        foreach (var name in path.Split('.'))
        {
            var info = PresetContract.TypeInfo(type);
            if (info.Kind != JsonTypeInfoKind.Object || PresetContract.FindProperty(info, name) is not { Get: not null, Set: not null } property)
            {
                return null;
            }

            result.Add(property.Name);
            type = property.PropertyType;
        }

        return string.Join('.', result);
    }

    /// <summary>Remplace la valeur d'un chemin sans élément de liste ; null retire la propriété.</summary>
    public static void Put(JsonObject root, string path, JsonNode? value)
    {
        var parts = path.Split('.');
        var node = root;
        foreach (var part in parts[..^1])
        {
            if (node[part] is not JsonObject child)
            {
                node[part] = child = [];
            }

            node = child;
        }

        if (value is null)
        {
            node.Remove(parts[^1]);
        }
        else
        {
            node[parts[^1]] = value.DeepClone();
        }
    }
}
