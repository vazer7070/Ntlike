using System.Text.Json;
using System.Text.Json.Nodes;
using Ntlike.Core.Assistants;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Serialization;

namespace Ntlike.App.Services;

/// <summary>Réglages de l'application (par utilisateur).</summary>
public sealed class AppSettings
{
    /// <summary>Racine de l'espace de travail (Media, Mount, Scratch, Temp, Logs, Output).</summary>
    public string WorkspaceRoot { get; set; } = @"C:\NTLike";

    /// <summary>Racine de l'ADK si installé ailleurs que l'emplacement par défaut.</summary>
    public string? AdkRoot { get; set; }

    public List<string> RecentPresets { get; set; } = new();

    public string? LastSourcePath { get; set; }

    public string? LastPresetDirectory { get; set; }

    public string? LastFogServer { get; set; }

    public string? LastWdsServer { get; set; }

    /// <summary>Demande confirmation avant les suppressions marquées « Risqué » ou « Dangereux ».</summary>
    public bool ConfirmRiskyRemovals { get; set; }

    /// <summary>Monte les images en lecture seule pour la simple consultation.</summary>
    public bool ReadOnlyBrowse { get; set; }

    /// <summary>Processeurs laissés aux programmes d'une construction ; null = automatique (tous).</summary>
    public int? Processors { get; set; }

    public void AddRecentPreset(string path)
    {
        RecentPresets.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        RecentPresets.Insert(0, path);
        if (RecentPresets.Count > 10)
        {
            RecentPresets.RemoveRange(10, RecentPresets.Count - 10);
        }
    }

    /// <summary>Dernières sources ouvertes (ISO, dossiers de support, images), de la plus récente à la plus ancienne.</summary>
    public List<string> RecentSources { get; set; } = new();

    /// <summary>Place la source en tête de <see cref="RecentSources"/> (dix au plus, sans doublon).</summary>
    public void AddRecentSource(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        RecentSources.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        RecentSources.Insert(0, path);
        if (RecentSources.Count > 10)
        {
            RecentSources.RemoveRange(10, RecentSources.Count - 10);
        }
    }

    /// <summary>Dossier des images téléchargées ; null = <c>Images</c> dans l'espace de travail.</summary>
    public string? ImagesFolder { get; set; }

    /// <summary>Garde le fichier <c>.esd</c> téléchargé après la préparation du support.</summary>
    public bool KeepDownloadedEsd { get; set; }

    /// <summary>Ouvre comme source une image dont le téléchargement se termine.</summary>
    public bool OpenDownloadedImage { get; set; }

    /// <summary>Système Linux des constructions, commun avec la ligne de commande.</summary>
    public LinuxHostSettings Linux { get; set; } = new();

    /// <summary>Certificats Secure Boot du site (.cer, .pem, .esl) : les fichiers qu'ils signent sont reconnus.</summary>
    public List<string> SecureBootCertificates { get; set; } = new();

    /// <summary>Révocations (dbx) appliquées en plus aux supports contrôlés.</summary>
    public string? SecureBootRevocations { get; set; }

    /// <summary>Éléments à étoile, par liste (voir <see cref="Services.Favorites"/>).</summary>
    public Dictionary<string, List<string>> Favorites { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Ouvre comme source l'image qu'une composition vient de construire.</summary>
    public bool OpenComposedImage { get; set; }
}

public interface IAppSettingsStore
{
    AppSettings Load();

    void Save(AppSettings settings);
}

/// <summary>Réglages persistés en JSON (par défaut <c>%APPDATA%\NTLike\settings.json</c>).</summary>
public sealed class JsonAppSettingsStore : IAppSettingsStore
{
    private readonly string _path;

    public JsonAppSettingsStore(string? path = null)
    {
        _path = path ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify),
            "NTLike",
            "settings.json");
    }

    public AppSettings Load()
    {
        try
        {
            if (File.Exists(_path))
            {
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_path), NtlikeJson.Options) ?? new AppSettings();
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // Réglages illisibles : on repart des valeurs par défaut.
        }

        return new AppSettings();
    }

    public void Save(AppSettings settings)
    {
        var directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var content = JsonSerializer.SerializeToNode(settings, NtlikeJson.Options)!;

        // Les droits des assistants viennent du fichier, pas de la mémoire : un droit retiré pendant que la fenêtre est ouverte le reste.
        if (UserSettingsFile.Read<JsonArray>(_path, AssistantAccessFile.Property) is { } assistants)
        {
            content[AssistantAccessFile.Property] = assistants.DeepClone();
        }

        File.WriteAllText(_path, content.ToJsonString(NtlikeJson.Options));
    }
}

/// <summary>Réglages en mémoire (tests).</summary>
public sealed class InMemoryAppSettingsStore : IAppSettingsStore
{
    private AppSettings _settings = new();

    public AppSettings Load() => _settings;

    public void Save(AppSettings settings) => _settings = settings;
}
