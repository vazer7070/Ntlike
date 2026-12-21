using Ntlike.Core.Validation;

namespace Ntlike.Core.Presets;

/// <summary>Contexte optionnel de validation (catalogues connus, informations sur l'image).</summary>
public sealed class PresetValidationContext
{
    /// <summary>Retourne vrai si l'identifiant de réglage existe dans le catalogue (null = non vérifié).</summary>
    public Func<string, bool>? IsKnownTweak { get; init; }

    /// <summary>Build de l'image cible, si connue.</summary>
    public int? TargetBuild { get; init; }

    /// <summary>Vrai si la cible est une édition serveur.</summary>
    public bool? TargetIsServer { get; init; }
}

/// <summary>
/// Validation d'un preset (incohérences, risques, champs manquants), messages en français.
/// MODULE : Presets. Stub du squelette : à implémenter.
/// </summary>
public static class PresetValidator
{
    public static IReadOnlyList<ValidationIssue> Validate(Preset preset, PresetValidationContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(preset);
        return [];
    }
}
