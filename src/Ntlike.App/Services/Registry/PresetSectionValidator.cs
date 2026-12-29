using Ntlike.Core.Imaging;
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

    /// <summary>Résultat commun aux pages qui relisent le même preset.</summary>
    private Shared? _shared;

    public PresetSectionValidator(ProjectSession session)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
    }

    /// <summary>Problèmes dont le chemin commence par <paramref name="pathPrefix"/> (ex. <c>registry.operations[2]</c>).</summary>
    public IReadOnlyList<ValidationIssue> Validate(string pathPrefix) => Validate(_session.Preset, pathPrefix);

    /// <summary>Problèmes du preset courant dont le code commence par <paramref name="codePrefix"/> (ex. <c>NTL-SB-</c>).</summary>
    public IReadOnlyList<ValidationIssue> ValidateCodes(string codePrefix)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(codePrefix);
        return [.. All(_session.Preset).Where(i => i.Code.StartsWith(codePrefix, StringComparison.Ordinal))];
    }

    /// <summary>Même validation pour un autre preset (ex. un réglage étudié isolément).</summary>
    public IReadOnlyList<ValidationIssue> Validate(Preset preset, string pathPrefix)
    {
        ArgumentNullException.ThrowIfNull(preset);
        ArgumentException.ThrowIfNullOrWhiteSpace(pathPrefix);
        return All(preset)
            .Where(i => i.Path is { } path && path.StartsWith(pathPrefix, StringComparison.Ordinal))
            .ToList();
    }

    private IReadOnlyList<ValidationIssue> All(Preset preset)
    {
        var edition = TargetEdition.Of(_session);
        if (_session.ReloadedState is not { } state || !ReferenceEquals(preset, _session.Preset))
        {
            return PresetValidator.Validate(preset, PresetValidationContexts.FromCatalogs(edition));
        }

        if (_shared is not { } shared || shared.State != state || !ReferenceEquals(shared.Edition, edition))
        {
            _shared = shared = new Shared(state, edition, PresetValidator.Validate(preset, PresetValidationContexts.FromCatalogs(edition)));
        }

        return shared.Issues;
    }

    private sealed record Shared(int State, WimImageInfo? Edition, IReadOnlyList<ValidationIssue> Issues);
}
