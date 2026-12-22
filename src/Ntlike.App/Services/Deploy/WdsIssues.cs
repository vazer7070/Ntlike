using Ntlike.App.Services.Registry;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;

namespace Ntlike.App.Services.Deploy;

/// <summary>Remarques du moteur sur une section du preset, rangées par propriété.</summary>
internal static class WdsIssues
{
    /// <param name="section">Chemin de la section (<c>deployment.wds</c>).</param>
    /// <returns>Chemin relatif à la section, et remarque.</returns>
    public static IReadOnlyList<(string Path, ValidationIssue Issue)> Read(PresetSectionValidator validator, Preset preset, string section)
    {
        ArgumentNullException.ThrowIfNull(validator);
        return validator.Validate(preset, section)
            .Select(i => (i.Path!.Length > section.Length ? i.Path[(section.Length + 1)..] : string.Empty, i))
            .ToList();
    }
}
