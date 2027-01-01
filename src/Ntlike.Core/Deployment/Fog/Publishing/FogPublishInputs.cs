using System.Text.Json;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Utilities;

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

    /// <summary>Architecture de l'image, si elle est connue.</summary>
    public ImageArchitecture Architecture { get; init; }

    /// <summary>Système FOG retenu par la construction ; prioritaire sur <see cref="Build"/>.</summary>
    public int? OsId { get; init; }

    /// <summary>Dossier des paquets de snapins (<c>{output}\FOG\Snapins</c>), ou null.</summary>
    public string? SnapinsDirectory { get; init => field = value is null ? null : LocalPathFileSystem.PathForThisComputer(value); }

    /// <summary>Support WinPE du kit réseau (<c>{output}\NetworkKit\Media</c>), ou null.</summary>
    public string? WinPEMediaDirectory { get; init => field = value is null ? null : LocalPathFileSystem.PathForThisComputer(value); }

    /// <summary>Dossier du preset, valeur de <c>{preset}</c>.</summary>
    public string? PresetDirectory { get; init; }

    /// <summary>Dossier de sortie, valeur de <c>{output}</c>.</summary>
    public string? OutputDirectory { get; init; }

    /// <summary>Espace de travail, valeur de <c>{workspace}</c> : la construction y garde les installateurs récupérés.</summary>
    public string? WorkspaceDirectory { get; init; }

    /// <summary>L'étape d'avant crée l'image dans FOG : le contrôle fait avant la construction ne l'y cherche pas encore.</summary>
    internal bool ImageComesBefore { get; init; }

    /// <summary>Une capture suit et remplira l'image ; null = d'après le preset.</summary>
    internal bool? CaptureFollows { get; init; }

    /// <summary>Les avertissements du preset sont déjà dits : la publication ne les répète pas.</summary>
    internal bool IsValidated { get; init; }

    /// <summary>Entrées d'une publication sans construction en cours ; les dossiers peuvent être null, absents ou incomplets.</summary>
    public static FogPublishInputs FromOutput(string? outputDirectory, string? presetDirectory = null, string? workspaceDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(outputDirectory))
        {
            return new FogPublishInputs { PresetDirectory = presetDirectory, WorkspaceDirectory = workspaceDirectory };
        }

        var output = outputDirectory.Trim();
        var fog = Path.Combine(output, DeploymentLayout.FogFolder);
        return new FogPublishInputs
        {
            OutputDirectory = output,
            PresetDirectory = presetDirectory,
            WorkspaceDirectory = workspaceDirectory,
            SnapinsDirectory = Path.Combine(fog, "Snapins"),
            WinPEMediaDirectory = Path.Combine(output, DeploymentLayout.NetworkKitFolder, "Media"),
            OsId = ReadOsId(Path.Combine(fog, "CaptureKit", DeploymentLayout.FogImageDefinitionFileName)),
        };
    }

    /// <summary>Définition de l'image d'après le preset et ces entrées.</summary>
    internal FogImageDefinition ImageDefinition(Preset preset) =>
        FogImageDefinition.FromOptions(preset.Deployment.Fog, preset.Name, Build, IsServer, OsId ?? (preset.System == PresetSystem.Linux ? FogOperatingSystems.Linux : null));

    /// <summary>Nom de l'image du preset sur le serveur.</summary>
    public string ImageName(Preset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        return ImageDefinition(preset).Name ?? preset.Name;
    }

    /// <summary>Le système d'exploitation vient du preset ou de la construction, pas d'une supposition.</summary>
    internal bool KnowsOs(Preset preset) => preset.Deployment.Fog.OsId is not null || OsId is not null || Build is not null || IsServer || preset.System == PresetSystem.Linux;

    /// <summary>Chemin du preset, jetons remplacés ; un jeton sans valeur ici est laissé, le fichier sera dit introuvable.</summary>
    internal string Expand(string path)
    {
        var result = path.Trim();
        foreach (var (token, value) in new[] { ("{preset}", PresetDirectory), ("{output}", OutputDirectory), ("{workspace}", WorkspaceDirectory) })
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                result = result.Replace(token, value.Trim().TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
            }
        }

        if (PresetDirectory?.Trim() is { Length: > 0 } preset && !result.Contains('{', StringComparison.Ordinal) && !WinPath.IsRooted(result) && !Path.IsPathRooted(result))
        {
            result = preset.TrimEnd('\\', '/') + "\\" + result;
        }

        return LocalPathFileSystem.PathForThisComputer(result);
    }

    /// <summary>Contexte d'analyse du preset, hors construction. Les secrets n'y sont pas lus.</summary>
    internal PlanContext CreateContext(Preset preset)
    {
        var request = new BuildRequest
        {
            PresetDirectory = PresetDirectory,
            KnownImages = [new WimImageInfo { Index = 1, Architecture = Architecture, Build = Build }],
        };
        if (!string.IsNullOrWhiteSpace(WorkspaceDirectory))
        {
            request.WorkspaceRoot = WorkspaceDirectory;
        }

        return new PlanContext(preset, request, new WorkspaceLayout(request.WorkspaceRoot), new UnreadSecrets());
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

    private sealed class UnreadSecrets : ISecretResolver
    {
        public string? Resolve(SecretValue? secret, string purpose) => null;
    }
}
