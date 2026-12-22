using Ntlike.Core.Additions;

namespace Ntlike.Core.Presets;

public static partial class PresetValidator
{
    private sealed partial class Checker
    {
        /// <summary>
        /// Ajouts à Windows (<c>additions</c>, <c>settings.appearance</c>) : contrôles partagés avec la planification
        /// (<see cref="AdditionPresetIssues"/>).
        /// </summary>
        private void CheckAdditions() => _issues.AddRange(AdditionChecks.Check(P));
    }
}
