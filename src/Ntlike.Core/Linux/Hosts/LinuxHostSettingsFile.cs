using System.Text.Json;
using System.Text.Json.Nodes;
using Ntlike.Core.Serialization;

namespace Ntlike.Core.Linux.Hosts;

/// <summary>
/// Réglages du système Linux gardés pour l'utilisateur : propriété <c>linux</c> du fichier de réglages de l'application, que la ligne de
/// commande lit et change aussi.
/// </summary>
/// <param name="path">Fichier ; null : <c>%APPDATA%\NTLike\settings.json</c>.</param>
public sealed class LinuxHostSettingsFile(string? path = null)
{
    private const string Property = "linux";

    public string Path { get; } = path ?? System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify), "NTLike", "settings.json");

    /// <summary>Réglages gardés, ou réglages par défaut.</summary>
    public LinuxHostSettings Load()
    {
        try
        {
            return Read()?[Property]?.Deserialize<LinuxHostSettings>(NtlikeJson.Options) ?? new LinuxHostSettings();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or InvalidOperationException)
        {
            return new LinuxHostSettings();
        }
    }

    /// <summary>Garde ces réglages ; les autres propriétés du fichier restent.</summary>
    public void Save(LinuxHostSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        JsonObject root;
        try
        {
            root = Read() ?? [];
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            root = [];
        }

        root[Property] = JsonSerializer.SerializeToNode(settings, NtlikeJson.Options);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        File.WriteAllText(Path, root.ToJsonString(NtlikeJson.Options));
    }

    private JsonObject? Read() => File.Exists(Path)
        ? JsonNode.Parse(File.ReadAllText(Path), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject
        : null;
}
