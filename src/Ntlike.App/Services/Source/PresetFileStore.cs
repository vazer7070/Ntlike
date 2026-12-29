using System.Security.Cryptography;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;

namespace Ntlike.App.Services.Source;

/// <summary>Preset lu dans un fichier.</summary>
/// <param name="Preset">Preset, à la version courante du format.</param>
/// <param name="Issues">Problèmes non bloquants relevés à la lecture (propriétés inconnues, valeurs ignorées, conversion).</param>
/// <param name="SourceSchemaVersion">Version du format lue dans le fichier.</param>
/// <param name="WasMigrated">Vrai si le preset a été converti depuis un format plus ancien.</param>
public sealed record LoadedPreset(Preset Preset, IReadOnlyList<ValidationIssue> Issues, int SourceSchemaVersion, bool WasMigrated);

/// <summary>Lecture et écriture des fichiers de preset (remplaçable dans les tests).</summary>
public interface IPresetFileStore
{
    /// <exception cref="PresetFormatException">Le fichier n'est pas un preset lisible (message français complet).</exception>
    /// <exception cref="IOException">Le fichier est absent ou illisible.</exception>
    /// <exception cref="UnauthorizedAccessException">Accès refusé.</exception>
    LoadedPreset Load(string path);

    /// <exception cref="IOException">Le fichier n'a pas pu être écrit.</exception>
    /// <exception cref="UnauthorizedAccessException">Accès refusé.</exception>
    void Save(string path, Preset preset);

    /// <summary>Empreinte du contenu du fichier, pour savoir s'il change ; null s'il ne se lit pas.</summary>
    string? Fingerprint(string path) => null;
}

/// <summary>Implémentation par <see cref="PresetSerializer"/>.</summary>
public sealed class PresetFileStore : IPresetFileStore
{
    public LoadedPreset Load(string path)
    {
        var result = PresetSerializer.LoadFile(path);
        return new LoadedPreset(result.Preset, result.Issues, result.SourceSchemaVersion, result.WasMigrated);
    }

    public void Save(string path, Preset preset) => PresetSerializer.SaveFile(path, preset);

    public string? Fingerprint(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(file));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>Modèle choisi et nom à donner au nouveau preset.</summary>
public sealed record PresetTemplateChoice(string TemplateId, string Name);

/// <summary>Propriétés générales d'un preset, modifiables dans une boîte de dialogue.</summary>
public sealed record PresetProperties(string Name, string? Description, string? Author)
{
    /// <summary>Fichier et dates, à titre d'information (français, une ligne par élément) ; ignoré au retour.</summary>
    public string? Details { get; init; }
}

/// <summary>Raisons de prévenir l'utilisateur avant d'écrire un fichier de preset.</summary>
/// <param name="Path">Fichier qui serait écrit.</param>
/// <param name="Reasons">Phrases françaises complètes, une par problème.</param>
/// <param name="ReplacesFile">Vrai si un fichier existant serait remplacé.</param>
public sealed record PresetSaveWarning(string Path, IReadOnlyList<string> Reasons, bool ReplacesFile);

/// <summary>Réponse à un <see cref="PresetSaveWarning"/>.</summary>
public enum PresetSaveChoice
{
    /// <summary>Ne rien écrire.</summary>
    Cancel,

    /// <summary>Écrire quand même dans ce fichier.</summary>
    Save,

    /// <summary>Choisir un autre fichier.</summary>
    SaveAs,
}

/// <summary>Boîtes de dialogue propres aux presets (WPF dans Ntlike.Gui, simulées dans les tests).</summary>
public interface IPresetDialogs
{
    /// <summary>Choix d'un modèle et du nom du nouveau preset ; null si annulé.</summary>
    PresetTemplateChoice? ChooseTemplate(IReadOnlyList<PresetTemplateInfo> templates);

    /// <summary>Modification du nom, de la description et de l'auteur ; null si annulé.</summary>
    PresetProperties? EditProperties(PresetProperties current);

    PresetSaveChoice ConfirmSave(PresetSaveWarning warning);
}

/// <summary>
/// Repli sur <see cref="IDialogService"/> lorsque l'hôte ne fournit pas de boîtes dédiées : le modèle est choisi par son
/// identifiant et seul le nom du preset est modifiable.
/// </summary>
public sealed class BasicPresetDialogs : IPresetDialogs
{
    private readonly IDialogService _dialogs;

    public BasicPresetDialogs(IDialogService dialogs)
    {
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
    }

    public PresetTemplateChoice? ChooseTemplate(IReadOnlyList<PresetTemplateInfo> templates)
    {
        ArgumentNullException.ThrowIfNull(templates);
        if (templates.Count == 0)
        {
            return null;
        }

        var id = _dialogs.PromptText("Nouveau preset", "Identifiant du modèle : " + string.Join(", ", templates.Select(t => t.Id)), templates[0].Id);
        var template = templates.FirstOrDefault(t => string.Equals(t.Id, id?.Trim(), StringComparison.OrdinalIgnoreCase));
        return template is null ? null : new PresetTemplateChoice(template.Id, template.Name);
    }

    public PresetProperties? EditProperties(PresetProperties current)
    {
        ArgumentNullException.ThrowIfNull(current);
        var name = _dialogs.PromptText("Propriétés du preset", "Nom du preset", current.Name);
        return string.IsNullOrWhiteSpace(name) ? null : current with { Name = name.Trim() };
    }

    public PresetSaveChoice ConfirmSave(PresetSaveWarning warning)
    {
        ArgumentNullException.ThrowIfNull(warning);
        return _dialogs.Confirm("Enregistrer le preset", "Enregistrer quand même ?\n" + string.Join('\n', warning.Reasons), isDanger: true)
            ? PresetSaveChoice.Save
            : PresetSaveChoice.Cancel;
    }
}
