using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Ntlike.Core.Execution;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Import;

/// <summary>
/// Preset tel qu'un assistant le lit : jamais la valeur d'un secret et, sauf choix contraire, ni nom de personne, ni compte, ni
/// adresse, ni dossier. Tout texte qui parle de ce preset (plan, contrôle, erreur) passe par <see cref="Clean(string?)"/>.
/// </summary>
/// <remarks>La nature de chaque réglage est celle de l'export anonyme (<see cref="PrivacyMap"/>) : un réglage qu'il ne connaît pas est masqué.</remarks>
public sealed class PresetView
{
    /// <summary>Ce qui remplace un secret.</summary>
    public const string HiddenSecret = SecretMasker.Mask;

    /// <summary>Début de ce qui remplace un nom, une adresse ou un dossier.</summary>
    public const string HiddenName = "[masqué";

    /// <summary>En dessous, une valeur que le preset ne fait que dire secrète se confond avec un mot courant.</summary>
    private const int ShortestMarked = 4;

    private const int ShortestName = 3;

    private readonly SecretMasker _masker;
    private readonly Dictionary<string, string> _names = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _hidden = new(StringComparer.Ordinal);
    private readonly JsonObject _document;
    private readonly Regex? _pattern;

    private PresetView(Preset preset, bool showNames, Func<string, string?> environment)
    {
        Environment = environment;
        var original = PresetTree.ToJson(preset);
        var marked = new List<AnonymizedSetting>();
        _document = PresetTree.ToJson(PresetAnonymizer.WithoutMarkedSecrets(preset, original, marked));
        _hidden.UnionWith(marked.Select(m => m.Path));
        var texts = marked.Select(m => (string?)PresetContract.FindNode(original, m.Path)).ToList();
        PresetAnonymizer.Walk(_document, null, PresetContract.PresetTypeInfo, string.Empty, (path, property, value) =>
        {
            var isKey = PresetComparison.IsSecretName(property.Name) && !string.IsNullOrWhiteSpace(value);
            if (isKey)
            {
                texts.Add(value);
            }

            var shown = isKey ? HiddenSecret : PrivacyMap.Of(path) == PrivacyKind.Free ? AnonymousNames.WithoutSecrets(value) : value;
            if (shown != value)
            {
                _hidden.Add(path);
            }

            return shown;
        });
        Secrets = [.. SecretsOf(preset, environment).Concat(texts.Where(t => t?.Trim().Length >= ShortestMarked)).Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v!).Distinct(StringComparer.Ordinal)];
        _masker = new SecretMasker(Secrets.SelectMany(Forms));
        ShowSecrets(original);
        if (!showNames)
        {
            HideNames();
        }

        _pattern = _names.Count == 0 ? null : new Regex(
            $@"(?<![\w-])(?:{string.Join('|', _names.Keys.OrderByDescending(n => n.Length).Select(Regex.Escape))})(?![\w-])", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        PresetAnonymizer.Walk(_document, null, PresetContract.PresetTypeInfo, string.Empty, (_, _, value) => Clean(value));
    }

    /// <summary>Texte libre sans les mots de passe qu'une commande connue y porte en clair.</summary>
    public static string HideTypedSecrets(string text) => AnonymousNames.WithoutSecrets(text);

    /// <summary>Preset sans ses secrets.</summary>
    /// <param name="preset">Preset ; il n'est pas modifié.</param>
    /// <param name="showNames">Garde les noms, les comptes, les adresses et les dossiers.</param>
    /// <param name="environment">Lecture d'une variable d'environnement, pour en masquer la valeur ; celles de ce programme par défaut.</param>
    public static PresetView Of(Preset preset, bool showNames = false, Func<string, string?>? environment = null)
    {
        ArgumentNullException.ThrowIfNull(preset);
        return new PresetView(preset, showNames, environment ?? System.Environment.GetEnvironmentVariable);
    }

    /// <summary>Copie qui donne le même plan et le même contrôle, sans aucun secret : elle peut être écrite dans un fichier temporaire.</summary>
    public static Preset WithoutSecrets(Preset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        var copy = PresetAnonymizer.WithoutMarkedSecrets(preset, PresetTree.ToJson(preset), []);
        foreach (var secret in PresetSecrets.Find(copy).Select(s => s.Secret).Where(s => s.Storage != SecretStorage.Prompt))
        {
            (secret.Storage, secret.Data, secret.Protector) = (SecretStorage.Prompt, null, null);
        }

        return copy;
    }

    /// <summary>Valeurs qui ne sortent jamais.</summary>
    internal IReadOnlyList<string> Secrets { get; }

    internal Func<string, string?> Environment { get; }

    /// <summary>Preset, ou une de ses parties.</summary>
    /// <param name="path">Chemin d'un réglage (<c>unattend.localAccounts[0]</c>) ; null pour tout.</param>
    /// <returns>Null si rien n'est à ce chemin.</returns>
    public JsonNode? Read(string? path = null) => (string.IsNullOrEmpty(path) ? _document : PresetContract.FindNode(_document, path))?.DeepClone();

    /// <summary>Vrai si ce réglage est masqué, ou contient un réglage masqué.</summary>
    public bool Hides(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return path.Length == 0 ? _hidden.Count > 0 : _hidden.Any(h => PresetParts.IsWithin(h, path) || PresetParts.IsWithin(path, h));
    }

    /// <summary>Texte sans les secrets ni les noms de ce preset.</summary>
    public string Clean(string? text)
    {
        var clean = _masker.Apply(text);
        return _pattern is null ? clean : _pattern.Replace(clean, m => _names[m.Value]);
    }

    /// <summary>Même contenu, chaque texte passé par <see cref="Clean(string?)"/>.</summary>
    public JsonNode? Clean(JsonNode? node) => CleanAll(node, Clean);

    /// <summary>Même contenu, chaque texte passé par <paramref name="clean"/> ; celui d'une propriété dont le nom annonce un secret est masqué.</summary>
    public static JsonNode? CleanAll(JsonNode? node, Func<string, string> clean)
    {
        ArgumentNullException.ThrowIfNull(clean);
        return node switch
        {
            JsonObject item => new JsonObject(item.Select(p => KeyValuePair.Create(p.Key, SecretMasker.IsSensitiveName(p.Key) && p.Value is JsonValue value && value.TryGetValue(out string? text) && !string.IsNullOrEmpty(text) ? HiddenSecret : CleanAll(p.Value, clean)))),
            JsonArray array => new JsonArray([.. array.Select(i => CleanAll(i, clean))]),
            JsonValue value when value.TryGetValue(out string? text) => JsonValue.Create(clean(text)),
            _ => node?.DeepClone(),
        };
    }

    private static IEnumerable<string?> SecretsOf(Preset preset, Func<string, string?> environment) => PresetSecrets.Find(preset).Select(s => s.Secret.Storage switch
    {
        SecretStorage.Plain or SecretStorage.Protected => s.Secret.Data,
        SecretStorage.Environment when !string.IsNullOrWhiteSpace(s.Secret.Data) => environment(s.Secret.Data),
        _ => null,
    });

    /// <summary>Un secret, et les écritures sous lesquelles un fichier de réponses, un script ou une adresse le porte.</summary>
    private static IEnumerable<string> Forms(string secret)
    {
        yield return secret;
        if (secret.Length < ShortestMarked)
        {
            yield break;
        }

        yield return Convert.ToBase64String(Encoding.UTF8.GetBytes(secret));
        yield return Convert.ToBase64String(Encoding.Unicode.GetBytes(secret));
        yield return Uri.EscapeDataString(secret);
        yield return System.Security.SecurityElement.Escape(secret);
        yield return JsonValue.Create(secret).ToJsonString()[1..^1];
    }

    /// <summary>Un secret ne montre que d'où il vient : « demandé à la construction », variable d'environnement…</summary>
    private void ShowSecrets(JsonObject original)
    {
        var secrets = new List<string>();
        PresetAnonymizer.Walk(_document, null, PresetContract.PresetTypeInfo, string.Empty, (_, _, value) => value, (path, _) => secrets.Add(path));
        foreach (var path in secrets.Where(p => PresetContract.FindNode(_document, p) is JsonObject))
        {
            var before = (JsonObject)PresetContract.FindNode(original, path)!;
            var shown = (JsonObject)PresetContract.FindNode(_document, path)!;
            shown["storage"] = before["storage"]?.DeepClone();
            if ((string?)before["storage"] == "environment")
            {
                shown["data"] = before["data"]?.DeepClone();
            }
            else if ((string?)before["storage"] != "prompt")
            {
                shown["data"] = HiddenSecret;
                _hidden.Add(path);
            }
        }
    }

    private void HideNames()
    {
        var known = new AnonymousNames();
        PresetAnonymizer.Walk(_document, PresetParts.Defaults, PresetContract.PresetTypeInfo, string.Empty, (path, _, value) =>
        {
            var kind = PrivacyMap.Of(path);
            if (_hidden.Contains(path) || kind is PrivacyKind.Public or PrivacyKind.Free or PrivacyKind.Name || string.IsNullOrWhiteSpace(value) || known.Replace(kind, value, path) == value)
            {
                return value;
            }

            var shown = kind is PrivacyKind.Path or PrivacyKind.Location ? HidePath(value) : $"{HiddenName} : {Label(kind)}]";
            if (value.Length >= ShortestName && !AnonymousNames.IsWellKnown(value))
            {
                _names.TryAdd(value, shown);
            }

            _hidden.Add(path);
            return shown;
        });
    }

    /// <summary>Le dernier nom reste : il dit de quel fichier il s'agit.</summary>
    private static string HidePath(string value)
    {
        var separator = value.Contains('/') && !value.Contains(WinPath.Separator) ? '/' : WinPath.Separator;
        var end = value.TrimEnd('/', '\\').LastIndexOfAny(['/', '\\']);
        var name = end < 0 ? string.Empty : value[(end + 1)..];
        var query = name.IndexOf('?', StringComparison.Ordinal);
        name = query < 0 ? name : name[..query];
        return name.Contains('.') ? $"{HiddenName}]{separator}{name}" : HiddenName + "]";
    }

    private static string Label(PrivacyKind kind) => kind switch
    {
        PrivacyKind.Address => "adresse",
        PrivacyKind.Computer => "ordinateur",
        PrivacyKind.Account => "compte",
        PrivacyKind.Email => "courriel",
        PrivacyKind.Domain => "domaine",
        PrivacyKind.Unit => "unité",
        PrivacyKind.Organization => "organisation",
        PrivacyKind.Person => "personne",
        PrivacyKind.Group => "groupe",
        PrivacyKind.Ssid => "réseau Wi-Fi",
        PrivacyKind.Mac => "adresse MAC",
        PrivacyKind.Serial or PrivacyKind.Disk => "numéro de série",
        _ => "texte",
    };
}
