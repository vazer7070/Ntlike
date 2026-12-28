using Ntlike.Core.Catalog;
using Ntlike.Core.Deployment.Disks;

namespace Ntlike.Core.Presets;

/// <summary>Modèle de preset livré avec NTLike (commande « Nouveau à partir d'un modèle »).</summary>
/// <param name="Id">Identifiant stable : nom du fichier sans l'extension <c>.ntlike.json</c> (ex. <c>windows11-pro-allege</c>).</param>
/// <param name="FileName">Nom du fichier (ex. <c>windows11-pro-allege.ntlike.json</c>), identique à celui du dossier <c>samples</c> du dépôt.</param>
/// <param name="Name">Nom affiché : champ <c>name</c> du modèle.</param>
/// <param name="Description">Description affichée : champ <c>description</c> du modèle.</param>
/// <param name="System">Système des images que le modèle modifie.</param>
public sealed record PresetTemplateInfo(string Id, string FileName, string Name, string? Description, PresetSystem System = PresetSystem.Windows);

/// <summary>
/// Modèles de presets intégrés à l'assembly (<c>Templates/Presets/*.ntlike.json</c>). Le dossier <c>samples</c> du dépôt en contient
/// des copies identiques à l'octet près. Chaque chargement renvoie une nouvelle instance que l'appelant peut modifier librement.
/// </summary>
public static class PresetTemplates
{
    /// <summary>Dossier des modèles de presets parmi les modèles intégrés (<see cref="EmbeddedTemplates"/>).</summary>
    public const string Folder = "Presets";

    private static readonly Lazy<IReadOnlyList<PresetTemplateInfo>> Templates = new(Discover);

    /// <summary>Modèles disponibles, ceux de Windows puis ceux de Linux, triés par identifiant.</summary>
    /// <exception cref="PresetFormatException">Un modèle intégré est illisible (défaut de construction de NTLike).</exception>
    public static IReadOnlyList<PresetTemplateInfo> List() => Templates.Value;

    /// <summary>Modèles, ceux de ce système d'abord.</summary>
    public static IReadOnlyList<PresetTemplateInfo> For(PresetSystem system) => List().OrderBy(t => t.System != system).ToList();

    /// <summary>Recherche un modèle par identifiant ou par nom de fichier (insensible à la casse) ; <see langword="null"/> s'il n'existe pas.</summary>
    public static PresetTemplateInfo? Find(string idOrFileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(idOrFileName);
        var wanted = idOrFileName.Trim();
        return List().FirstOrDefault(t =>
            string.Equals(t.Id, wanted, StringComparison.OrdinalIgnoreCase)
            || string.Equals(t.FileName, wanted, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Texte JSON du modèle, tel qu'il est livré.</summary>
    /// <exception cref="KeyNotFoundException">Modèle inconnu.</exception>
    public static string ReadText(string idOrFileName) => EmbeddedTemplates.ReadText(ResourceName(Get(idOrFileName)));

    /// <summary>Charge le modèle avec <see cref="PresetSerializer"/> (nouvelle instance à chaque appel).</summary>
    /// <exception cref="KeyNotFoundException">Modèle inconnu.</exception>
    public static PresetLoadResult Load(string idOrFileName)
    {
        var template = Get(idOrFileName);
        return PresetSerializer.Load(EmbeddedTemplates.ReadText(ResourceName(template)), template.FileName);
    }

    /// <summary>
    /// Preset vide. Le disque des postes y est leur seul disque interne, demandé s'il y en a plusieurs : un numéro, gardé par les
    /// presets existants, peut désigner une clé USB.
    /// </summary>
    public static Preset CreateEmpty(PresetSystem system, DateTimeOffset createdAt)
    {
        var preset = new Preset { System = system, CreatedAt = createdAt, ModifiedAt = createdAt };
        if (system == PresetSystem.Windows)
        {
            preset.Unattend.TargetDisk.Choice = TargetDiskChoice.Only;
            preset.Deployment.Network.TargetDisk.Choice = TargetDiskChoice.Only;
        }

        return preset;
    }

    /// <summary>
    /// Crée un nouveau preset à partir du modèle. Les dates de création et de modification valent <paramref name="createdAt"/>
    /// (aucune date si <see langword="null"/>) ; le reste est le contenu du modèle.
    /// </summary>
    /// <exception cref="KeyNotFoundException">Modèle inconnu.</exception>
    public static Preset Create(string idOrFileName, DateTimeOffset? createdAt = null)
    {
        var preset = Load(idOrFileName).Preset;
        preset.CreatedAt = createdAt;
        preset.ModifiedAt = createdAt;
        return preset;
    }

    private static PresetTemplateInfo Get(string idOrFileName) =>
        Find(idOrFileName)
        ?? throw new KeyNotFoundException(
            $"Modèle de preset inconnu : « {idOrFileName.Trim()} ». Modèles disponibles : {string.Join(", ", List().Select(t => t.Id))}.");

    private static string ResourceName(PresetTemplateInfo template) => Folder + "/" + template.FileName;

    private static IReadOnlyList<PresetTemplateInfo> Discover()
    {
        var templates = new List<PresetTemplateInfo>();
        foreach (var name in EmbeddedTemplates.ListFiles())
        {
            if (name.Length <= Folder.Length + 1
                || !name.StartsWith(Folder, StringComparison.OrdinalIgnoreCase)
                || name[Folder.Length] is not ('/' or '\\' or '.'))
            {
                continue;
            }

            var fileName = name[(Folder.Length + 1)..];
            if (fileName.Contains('/') || fileName.Contains('\\')
                || fileName.Length <= PresetSerializer.FileExtension.Length
                || !fileName.EndsWith(PresetSerializer.FileExtension, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var preset = PresetSerializer.Load(EmbeddedTemplates.ReadText(name), fileName).Preset;
            templates.Add(new PresetTemplateInfo(fileName[..^PresetSerializer.FileExtension.Length], fileName, preset.Name, preset.Description, preset.System));
        }

        return templates.OrderBy(t => t.System).ThenBy(t => t.Id, StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
