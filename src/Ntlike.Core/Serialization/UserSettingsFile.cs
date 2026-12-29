using System.Text.Json;
using System.Text.Json.Nodes;

namespace Ntlike.Core.Serialization;

/// <summary>
/// Fichier de réglages de l'application pour l'utilisateur, que l'interface et la ligne de commande partagent : chacune change sa
/// propriété et laisse les autres.
/// </summary>
public static class UserSettingsFile
{
    /// <summary><c>%APPDATA%\NTLike\settings.json</c></summary>
    public static string DefaultPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify), "NTLike", "settings.json");

    /// <summary>Propriété du fichier, ou null si elle est absente ou illisible.</summary>
    public static T? Read<T>(string path, string property)
        where T : class
    {
        try
        {
            return Parse(path)?[property]?.Deserialize<T>(NtlikeJson.Options);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Écrit cette propriété ; les autres restent.</summary>
    public static void Write<T>(string path, string property, T value)
    {
        JsonObject root;
        try
        {
            root = Parse(path) ?? [];
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            root = [];
        }

        root[property] = JsonSerializer.SerializeToNode(value, NtlikeJson.Options);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, root.ToJsonString(NtlikeJson.Options));
    }

    private static JsonObject? Parse(string path) => File.Exists(path)
        ? JsonNode.Parse(File.ReadAllText(path), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject
        : null;
}
