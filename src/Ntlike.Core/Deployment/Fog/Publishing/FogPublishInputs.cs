using System.Text.Json;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Deployment.Fog.Publishing;

/// <summary>
/// Ce que la publication lit hors du preset : version de Windows et fichiers produits par la construction. Sans construction,
/// les paquets des snapins sont faits à partir des fichiers d'installation.
/// </summary>
public sealed class FogPublishInputs
{
    /// <summary>Build de Windows de l'image ; null = inconnue.</summary>
    public int? Build { get; init; }

    public bool IsServer { get; init; }

    /// <summary>Système FOG retenu par la construction ; prioritaire sur <see cref="Build"/>.</summary>
    public int? OsId { get; init; }

    /// <summary>Dossier des paquets de snapins (<c>{output}\FOG\Snapins</c>), ou null.</summary>
    public string? SnapinsDirectory { get; init; }

    /// <summary>Support WinPE du kit réseau (<c>{output}\NetworkKit\Media</c>), ou null.</summary>
    public string? WinPEMediaDirectory { get; init; }

    /// <summary>Dossier du preset, valeur de <c>{preset}</c>.</summary>
    public string? PresetDirectory { get; init; }

    /// <summary>Dossier de sortie, valeur de <c>{output}</c>.</summary>
    public string? OutputDirectory { get; init; }

    /// <summary>Entrées d'une publication sans construction en cours ; <paramref name="outputDirectory"/> peut être null ou incomplet.</summary>
    public static FogPublishInputs FromOutput(string? outputDirectory, string? presetDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(outputDirectory))
        {
            return new FogPublishInputs { PresetDirectory = presetDirectory };
        }

        var output = outputDirectory.Trim();
        var fog = Path.Combine(output, DeploymentLayout.FogFolder);
        return new FogPublishInputs
        {
            OutputDirectory = output,
            PresetDirectory = presetDirectory,
            SnapinsDirectory = Path.Combine(fog, "Snapins"),
            WinPEMediaDirectory = Path.Combine(output, DeploymentLayout.NetworkKitFolder, "Media"),
            OsId = ReadOsId(Path.Combine(fog, "CaptureKit", DeploymentLayout.FogImageDefinitionFileName)),
        };
    }

    /// <summary>Définition de l'image d'après le preset et ces entrées.</summary>
    internal FogImageDefinition ImageDefinition(Preset preset) =>
        FogImageDefinition.FromOptions(preset.Deployment.Fog, preset.Name, Build, IsServer, OsId);

    /// <summary>Le système d'exploitation vient du preset ou de la construction, pas d'une supposition.</summary>
    internal bool KnowsOs(Preset preset) => preset.Deployment.Fog.OsId is not null || OsId is not null || Build is not null || IsServer;

    /// <summary>Chemin du preset, jetons remplacés ; un jeton sans valeur ici est laissé, le fichier sera dit introuvable.</summary>
    internal string Expand(string path)
    {
        var result = path.Trim();
        foreach (var (token, value) in new[] { ("{preset}", PresetDirectory), ("{output}", OutputDirectory) })
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                result = result.Replace(token, value.Trim().TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
            }
        }

        return OperatingSystem.IsWindows() ? result : result.Replace('\\', '/');
    }

    private static int? ReadOsId(string path)
    {
        try
        {
            return File.Exists(path) ? FogJson.Deserialize<FogImage>(File.ReadAllText(path))?.OsId : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }
}
