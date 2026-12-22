using Ntlike.Core.Files;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Presets;

public static partial class PresetValidator
{
    private sealed partial class Checker
    {
        /// <summary>Erreur dont l'explication figure dans <see cref="ValidationIssue.Detail"/>.</summary>
        private void ErrorDetailed(string code, string path, string message, string? detail = null) => ReportDetailed(IssueSeverity.Error, code, path, message, detail);

        /// <summary>Avertissement dont l'explication figure dans <see cref="ValidationIssue.Detail"/>.</summary>
        private void WarningDetailed(string code, string path, string message, string? detail = null) => ReportDetailed(IssueSeverity.Warning, code, path, message, detail);

        /// <summary>Information dont l'explication figure dans <see cref="ValidationIssue.Detail"/>.</summary>
        private void InfoDetailed(string code, string path, string message, string? detail = null) => ReportDetailed(IssueSeverity.Info, code, path, message, detail);

        private void ReportDetailed(IssueSeverity severity, string code, string path, string message, string? detail)
        {
            var (text, rest) = ShortText.Fit(message, detail);
            _issues.Add(new ValidationIssue(severity, code, text) { Path = path, Detail = rest });
        }

        /// <summary>Valeur entre guillemets, assez courte pour un message de 120 caractères.</summary>
        private static string Brief(string? value, int max = 40) => ShortText.Quote(value, max);
    }
}
