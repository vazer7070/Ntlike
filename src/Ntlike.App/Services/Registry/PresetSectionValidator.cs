using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;

namespace Ntlike.App.Services.Registry;

/// <summary>
/// Validation d'une section du preset avec les règles de NTLike (<see cref="PresetValidator"/>) et l'édition visée, pour
/// afficher les problèmes à côté des champs concernés.
/// </summary>
public sealed class PresetSectionValidator
{
    private readonly ProjectSession _session;

    public PresetSectionValidator(ProjectSession session)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
    }

    /// <summary>Problèmes dont le chemin commence par <paramref name="pathPrefix"/> (ex. <c>registry.operations[2]</c>).</summary>
    public IReadOnlyList<ValidationIssue> Validate(string pathPrefix) => Validate(_session.Preset, pathPrefix);

    /// <summary>Même validation pour un autre preset (ex. un réglage étudié isolément).</summary>
    public IReadOnlyList<ValidationIssue> Validate(Preset preset, string pathPrefix)
    {
        ArgumentNullException.ThrowIfNull(preset);
        ArgumentException.ThrowIfNullOrWhiteSpace(pathPrefix);
        return PresetValidator.Validate(preset, PresetValidationContexts.FromCatalogs(TargetEdition.Of(_session)))
            .Where(i => i.Path is { } path && path.StartsWith(pathPrefix, StringComparison.Ordinal))
            .ToList();
    }
}
