using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ntlike.Core.Security;
using Ntlike.Core.Serialization;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Presets;

/// <summary>Résultat du chargement d'un preset : le preset et les problèmes non bloquants relevés.</summary>
public sealed class PresetLoadResult
{
    internal PresetLoadResult(Preset preset, IReadOnlyList<ValidationIssue> issues, int sourceSchemaVersion, bool wasMigrated, string? sourceName)
    {
        Preset = preset;
        Issues = issues;
        SourceSchemaVersion = sourceSchemaVersion;
        WasMigrated = wasMigrated;
        SourceName = sourceName;
    }

    /// <summary>Preset chargé (toujours à la version <see cref="Preset.CurrentSchemaVersion"/>).</summary>
    public Preset Preset { get; }

    /// <summary>
    /// Problèmes de chargement non bloquants : propriétés inconnues (<c>NTL-PRESET-010</c>), valeurs null ignorées
    /// (<c>NTL-PRESET-011</c>), migrations (<c>NTL-PRESET-012</c>), version absente (<c>NTL-PRESET-013</c>).
    /// Ne contient pas les résultats de <see cref="PresetValidator"/>.
    /// </summary>
    public IReadOnlyList<ValidationIssue> Issues { get; }

    /// <summary>Version de schéma lue dans la source (1 si elle était absente).</summary>
    public int SourceSchemaVersion { get; }

    /// <summary>Vrai si au moins une migration a été appliquée (penser à réenregistrer le preset).</summary>
    public bool WasMigrated { get; }

    /// <summary>Nom de la source (chemin du fichier) indiqué au chargement.</summary>
    public string? SourceName { get; }

    /// <summary>Vrai si <see cref="Issues"/> contient au moins un avertissement.</summary>
    public bool HasWarnings => Issues.Any(i => i.Severity >= IssueSeverity.Warning);
}

/// <summary>
/// Lecture et écriture des fichiers preset (<c>*.ntlike.json</c>) avec les conventions de <see cref="NtlikeJson.Options"/> :
/// camelCase, énumérations en texte, commentaires et virgules finales tolérés en lecture. L'écriture est déterministe
/// (UTF‑8 sans BOM, fins de ligne LF, indentation de deux espaces, saut de ligne final).
/// </summary>
/// <remarks>
/// <para>Chargement : contrôle de syntaxe (erreurs avec ligne et colonne), refus des propriétés en double, version de schéma
/// (absente = 1, plus récente que <see cref="Preset.CurrentSchemaVersion"/> = erreur), migrations
/// (<see cref="PresetMigrator"/>), propriétés inconnues signalées par un avertissement puis ignorées (elles ne sont donc pas
/// réécrites à l'enregistrement), désérialisation. La propriété <c>$schema</c> (référence au schéma pour les éditeurs) est
/// acceptée et ignorée.</para>
/// <para>Les secrets (<see cref="SecretValue"/>) sont lus et écrits tels quels, y compris en clair : c'est
/// <see cref="PresetValidator"/> qui le signale. Les erreurs bloquantes lèvent <see cref="PresetFormatException"/>.</para>
/// </remarks>
public static class PresetSerializer
{
    /// <summary>Extension conventionnelle des fichiers preset.</summary>
    public const string FileExtension = ".ntlike.json";

    /// <summary>Taille maximale acceptée pour un fichier preset (16 Mio).</summary>
    public const int MaxFileSizeBytes = 16 * 1024 * 1024;

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly JsonNodeOptions NodeOptions = new() { PropertyNameCaseInsensitive = true };

    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        MaxDepth = PresetJsonScanner.MaxDepth,
    };

    /// <summary>Options d'écriture : <see cref="NtlikeJson.Options"/> avec des fins de ligne LF quel que soit l'OS.</summary>
    internal static JsonSerializerOptions WriteOptions { get; } = CreateWriteOptions();

    /// <summary>Charge un preset depuis du texte JSON.</summary>
    /// <param name="json">Texte du preset.</param>
    /// <param name="sourceName">Nom de la source (chemin du fichier) repris dans les messages d'erreur, facultatif.</param>
    /// <exception cref="PresetFormatException">Preset illisible (syntaxe, type de valeur, version de schéma…).</exception>
    public static PresetLoadResult Load(string json, string? sourceName = null) => Load(json, sourceName, PresetMigrator.Default);

    /// <summary>Charge un preset depuis des octets (UTF‑8, ou UTF‑16/UTF‑32 avec BOM).</summary>
    /// <exception cref="PresetFormatException">Encodage invalide ou preset illisible.</exception>
    public static PresetLoadResult Load(ReadOnlySpan<byte> data, string? sourceName = null) =>
        Load(Decode(data, sourceName), sourceName, PresetMigrator.Default);

    /// <summary>Charge un fichier preset.</summary>
    /// <exception cref="PresetFormatException">Fichier trop volumineux, encodage invalide ou preset illisible.</exception>
    /// <exception cref="FileNotFoundException">Fichier introuvable.</exception>
    /// <exception cref="UnauthorizedAccessException">Accès refusé.</exception>
    /// <exception cref="IOException">Erreur de lecture.</exception>
    public static PresetLoadResult LoadFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        byte[] data;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                throw new FileNotFoundException($"Fichier preset introuvable : {path}", path);
            }

            if (info.Length > MaxFileSizeBytes)
            {
                throw Fail(
                    PresetIssueCodes.InvalidFile,
                    $"Fichier trop volumineux pour un preset ({FormatSize(info.Length)}, au plus {FormatSize(MaxFileSizeBytes)}).",
                    null,
                    null,
                    path);
            }

            data = File.ReadAllBytes(path);
        }
        catch (DirectoryNotFoundException ex)
        {
            throw new FileNotFoundException($"Fichier preset introuvable : {path}", path, ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new UnauthorizedAccessException($"Accès refusé au fichier preset : {path}", ex);
        }
        catch (IOException ex) when (ex is not FileNotFoundException)
        {
            throw new IOException($"Impossible de lire le fichier preset « {path} » : {ex.Message}", ex);
        }

        return Load(data, path);
    }

    /// <summary>Sérialise un preset (texte JSON déterministe, fins de ligne LF, saut de ligne final).</summary>
    /// <remarks><c>schemaVersion</c> est toujours écrit avec <see cref="Preset.CurrentSchemaVersion"/> ; le preset n'est pas modifié.</remarks>
    public static string Save(Preset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        var node = JsonSerializer.SerializeToNode(preset, WriteOptions) as JsonObject
            ?? throw new InvalidOperationException("La sérialisation du preset n'a pas produit d'objet JSON.");
        node["schemaVersion"] = Preset.CurrentSchemaVersion;
        PresetSections.RemoveUnused(node, preset.System);
        return node.ToJsonString(WriteOptions) + "\n";
    }

    /// <summary>Sérialise un preset en UTF‑8 sans BOM.</summary>
    public static byte[] SaveToUtf8Bytes(Preset preset) => Utf8NoBom.GetBytes(Save(preset));

    /// <summary>
    /// Enregistre un preset (UTF‑8 sans BOM). L'écriture passe par un fichier temporaire du même dossier puis un
    /// remplacement : un fichier existant n'est jamais laissé à moitié écrit. Le dossier est créé au besoin.
    /// </summary>
    /// <exception cref="UnauthorizedAccessException">Accès refusé.</exception>
    /// <exception cref="IOException">Erreur d'écriture.</exception>
    public static void SaveFile(string path, Preset preset)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var bytes = SaveToUtf8Bytes(preset);
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath) ?? Directory.GetCurrentDirectory();
        var temporary = Path.Combine(directory, "." + Path.GetFileName(fullPath) + "." + Guid.NewGuid().ToString("N")[..12] + ".tmp");
        try
        {
            Directory.CreateDirectory(directory);
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }

            FileTree.Replace(temporary, fullPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDelete(temporary);
            if (ex is UnauthorizedAccessException)
            {
                throw new UnauthorizedAccessException($"Accès refusé : impossible d'enregistrer le preset « {path} ».", ex);
            }

            throw new IOException($"Impossible d'enregistrer le preset « {path} » : {ex.Message}", ex);
        }
    }

    /// <summary>Chargement avec une chaîne de migrations donnée (tests et futures versions du schéma).</summary>
    internal static PresetLoadResult Load(string json, string? sourceName, PresetMigrator migrator)
    {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(migrator);
        if (json.Length > MaxFileSizeBytes)
        {
            throw Fail(PresetIssueCodes.InvalidFile, $"Texte trop volumineux pour un preset (au plus {FormatSize(MaxFileSizeBytes)}).", null, null, sourceName);
        }

        if (json.Length > 0 && json[0] == '\uFEFF')
        {
            json = json[1..];
        }

        if (string.IsNullOrWhiteSpace(json))
        {
            throw Fail(PresetIssueCodes.NotAnObject, "Le document est vide : un preset est un objet JSON ({ … }).", string.Empty, null, sourceName);
        }

        var utf8 = Encoding.UTF8.GetBytes(json);
        var map = PresetJsonScanner.Scan(utf8, sourceName);
        var root = JsonNode.Parse(utf8, NodeOptions, DocumentOptions) as JsonObject
            ?? throw Fail(PresetIssueCodes.NotAnObject, "Un preset est un objet JSON ({ … }).", string.Empty, null, sourceName);

        var issues = new List<ValidationIssue>();
        var sourceVersion = ReadSchemaVersion(root, map, issues, migrator.TargetVersion, sourceName);
        var applied = migrator.Migrate(root, sourceVersion, new PresetMigrationContext(issues, sourceName));
        root.Remove("$schema");
        PresetContract.Clean(root, PresetContract.PresetTypeInfo, string.Empty, map, issues);

        Preset preset;
        try
        {
            preset = root.Deserialize<Preset>(PresetContract.Options)
                ?? throw Fail(PresetIssueCodes.NotAnObject, "Un preset est un objet JSON ({ … }).", string.Empty, null, sourceName);
        }
        catch (JsonException ex) when (ex is not PresetFormatException)
        {
            throw InvalidValue(root, ex, map, sourceName);
        }

        preset.SchemaVersion = migrator.TargetVersion;
        return new PresetLoadResult(preset, issues, sourceVersion, applied.Count > 0, sourceName);
    }

    internal static PresetFormatException Fail(
        string code,
        string message,
        string? propertyPath,
        PresetTextLocation? location,
        string? sourceName,
        Exception? innerException = null) =>
        new(code, string.IsNullOrEmpty(sourceName) ? message : $"{sourceName} : {message}", propertyPath, location, innerException)
        {
            SourceName = sourceName,
        };

    private static JsonSerializerOptions CreateWriteOptions()
    {
        var options = new JsonSerializerOptions(NtlikeJson.Options) { NewLine = "\n", WriteIndented = true };
        options.MakeReadOnly();
        return options;
    }

    private static string Decode(ReadOnlySpan<byte> data, string? sourceName)
    {
        Encoding encoding;
        var bom = 0;
        if (data.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
        {
            encoding = Utf8NoBom;
            bom = 3;
        }
        else if (data.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE, 0x00, 0x00]))
        {
            encoding = new UTF32Encoding(bigEndian: false, byteOrderMark: false, throwOnInvalidCharacters: true);
            bom = 4;
        }
        else if (data.StartsWith((ReadOnlySpan<byte>)[0x00, 0x00, 0xFE, 0xFF]))
        {
            encoding = new UTF32Encoding(bigEndian: true, byteOrderMark: false, throwOnInvalidCharacters: true);
            bom = 4;
        }
        else if (data.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]))
        {
            encoding = new UnicodeEncoding(bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: true);
            bom = 2;
        }
        else if (data.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]))
        {
            encoding = new UnicodeEncoding(bigEndian: true, byteOrderMark: false, throwOnInvalidBytes: true);
            bom = 2;
        }
        else
        {
            if (data.IndexOf((byte)0) >= 0)
            {
                throw Fail(
                    PresetIssueCodes.InvalidFile,
                    "Le fichier contient des octets nuls (texte UTF‑16 ou UTF‑32 sans BOM ?) : enregistrez le preset en UTF‑8.",
                    null,
                    null,
                    sourceName);
            }

            encoding = Utf8NoBom;
        }

        if (data.Length - bom > MaxFileSizeBytes)
        {
            throw Fail(PresetIssueCodes.InvalidFile, $"Fichier trop volumineux pour un preset (au plus {FormatSize(MaxFileSizeBytes)}).", null, null, sourceName);
        }

        try
        {
            return encoding.GetString(data[bom..]);
        }
        catch (DecoderFallbackException ex)
        {
            var where = ex.Index >= 0 ? $" (octet {(ex.Index + bom).ToString(CultureInfo.InvariantCulture)})" : string.Empty;
            throw Fail(
                PresetIssueCodes.InvalidFile,
                $"Encodage invalide{where} : le fichier n'est pas un texte {encoding.WebName.ToUpperInvariant()} valide. Enregistrez le preset en UTF‑8.",
                null,
                null,
                sourceName,
                ex);
        }
    }

    private static int ReadSchemaVersion(JsonObject root, PresetSourceMap map, List<ValidationIssue> issues, int targetVersion, string? sourceName)
    {
        const string path = "schemaVersion";
        if (!root.TryGetPropertyValue(path, out var node) || node is null)
        {
            issues.Add(new ValidationIssue(
                IssueSeverity.Info,
                PresetIssueCodes.SchemaVersionMissing,
                "Version de schéma absente : version 1 supposée.")
            {
                Path = path,
            });
            return 1;
        }

        long version = 0;
        var valid = node is JsonValue value
            && (value.TryGetValue(out long number)
                ? (version = number) == number
                : value.TryGetValue(out string? text)
                  && long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out version));
        if (!valid || version < 1)
        {
            throw Fail(
                PresetIssueCodes.InvalidSchemaVersion,
                $"Version de schéma invalide{PresetPath.Describe(map.Find(path))} : nombre entier supérieur ou égal à 1 attendu.",
                path,
                map.Find(path),
                sourceName);
        }

        if (version > targetVersion)
        {
            throw Fail(
                PresetIssueCodes.UnsupportedSchemaVersion,
                $"Ce preset utilise la version de schéma {version.ToString(CultureInfo.InvariantCulture)}, plus récente que celle prise en charge "
                + $"par cette version de NTLike ({targetVersion.ToString(CultureInfo.InvariantCulture)}). Mettez NTLike à jour pour l'ouvrir.",
                path,
                map.Find(path),
                sourceName);
        }

        return (int)version;
    }

    private static PresetFormatException InvalidValue(JsonObject root, JsonException ex, PresetSourceMap map, string? sourceName)
    {
        var path = PresetPath.FromSerializerPath(ex.Path) ?? string.Empty;
        var location = map.Find(path);
        var expected = PresetContract.ResolveType(path);
        var found = PresetContract.FindNode(root, path);
        var target = path.Length == 0 ? "la racine du preset" : $"« {path} »";
        string detail;
        var enumType = expected is null ? null : Nullable.GetUnderlyingType(expected) ?? expected;
        if (enumType is { IsEnum: true })
        {
            var names = string.Join(", ", Enum.GetNames(enumType).Select(n => JsonNamingPolicy.CamelCase.ConvertName(n)));
            var raw = found is JsonValue v && v.TryGetValue(out string? text) ? text : found?.ToJsonString();
            var shown = raw is null ? "la valeur" : $"« {Truncate(raw)} »";
            detail = enumType.IsDefined(typeof(FlagsAttribute), inherit: false)
                ? $"{shown} n'est pas reconnue. Valeurs possibles (plusieurs séparées par des virgules) : {names}."
                : $"{shown} n'est pas reconnue. Valeurs possibles : {names}.";
        }
        else
        {
            detail = $"attendu {DescribeExpected(expected)}, trouvé {DescribeFound(found)}.";
        }

        return Fail(PresetIssueCodes.InvalidValue, $"Valeur invalide pour {target}{PresetPath.Describe(location)} : {detail}", path, location, sourceName, ex);
    }

    private static string DescribeExpected(Type? type)
    {
        if (type is null)
        {
            return "une valeur d'un autre type";
        }

        var t = Nullable.GetUnderlyingType(type) ?? type;
        if (t == typeof(bool))
        {
            return "true ou false";
        }

        if (t == typeof(int) || t == typeof(long) || t == typeof(short) || t == typeof(byte) || t == typeof(uint) || t == typeof(ulong))
        {
            return "un nombre entier";
        }

        if (t == typeof(double) || t == typeof(float) || t == typeof(decimal))
        {
            return "un nombre";
        }

        if (t == typeof(string))
        {
            return "un texte entre guillemets";
        }

        if (t == typeof(DateTimeOffset) || t == typeof(DateTime))
        {
            return "une date au format ISO 8601 (ex. « 2026-12-21T10:00:00+01:00 »)";
        }

        if (t == typeof(SecretValue))
        {
            return "un objet secret ({ \"storage\": \"prompt\" }, { \"storage\": \"environment\", \"data\": \"NOM_VARIABLE\" }…)";
        }

        return PresetContract.TypeInfo(t).Kind switch
        {
            System.Text.Json.Serialization.Metadata.JsonTypeInfoKind.Enumerable => "un tableau [ … ]",
            System.Text.Json.Serialization.Metadata.JsonTypeInfoKind.Object or System.Text.Json.Serialization.Metadata.JsonTypeInfoKind.Dictionary => "un objet { … }",
            _ => "une valeur d'un autre type",
        };
    }

    private static string DescribeFound(JsonNode? node) => node switch
    {
        null => "null",
        JsonObject => "un objet",
        JsonArray => "un tableau",
        JsonValue value => value.GetValueKind() switch
        {
            JsonValueKind.String => "un texte",
            JsonValueKind.Number => "un nombre",
            JsonValueKind.True or JsonValueKind.False => "un booléen",
            _ => "une valeur",
        },
        _ => "une valeur",
    };

    private static string Truncate(string value) => value.Length <= 40 ? value : value[..40] + "…";

    private static string FormatSize(long bytes) =>
        (bytes / (1024.0 * 1024.0)).ToString("0.#", CultureInfo.GetCultureInfo("fr-FR")) + " Mio";

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Fichier temporaire laissé en place : sans conséquence pour le preset.
        }
    }
}
