using System.Text.RegularExpressions;
using Ntlike.Core.Registry;
using Ntlike.Core.Validation;

namespace Ntlike.App.Services.Registry;

/// <summary>Opérations reprises d'un fichier .reg dans le preset, et celles qui ne peuvent pas l'être.</summary>
/// <param name="Operations">Copies modifiables, clés à racine courte (<c>HKLM\…</c>).</param>
/// <param name="SkippedCount">Nombre d'opérations non reprises.</param>
/// <param name="SkipReasons">Raisons, sans doublon (clé et explication).</param>
/// <param name="Remarks">Avertissements de lecture (ex. type de valeur sans équivalent).</param>
public sealed partial record RegFileImport(
    IReadOnlyList<RegistryOperation> Operations,
    int SkippedCount,
    IReadOnlyList<string> SkipReasons,
    IReadOnlyList<string> Remarks)
{
    /// <summary>Convertit le contenu d'un fichier déjà examiné. Un fichier qui contient des erreurs de syntaxe ne donne rien.</summary>
    public static RegFileImport From(RegFileInspection inspection)
    {
        ArgumentNullException.ThrowIfNull(inspection);
        var operations = new List<RegistryOperation>();
        var reasons = new List<string>();
        var skipped = 0;
        foreach (var preview in inspection.Operations)
        {
            var problem = preview.IsRefused ? preview.Message
                : preview.Key.Contains('/') ? "le nom de la clé contient « / », lu comme un séparateur dans une opération : gardez cette clé dans un fichier .reg."
                : null;
            if (problem is not null)
            {
                skipped++;
                reasons.Add($"{preview.Key} : {problem}");
                continue;
            }

            // Un jeu de contrôle écrit en dur est refusé dans une opération : CurrentControlSet désigne le jeu actif de l'image.
            var key = ExplicitControlSet().Replace(preview.Key, @"$1\CurrentControlSet");
            operations.Add(OfflineRegistryTranslator.WithKey(preview.Operation, key));
        }

        return new RegFileImport(
            operations,
            skipped,
            reasons.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            inspection.Messages.Where(m => m.Severity == IssueSeverity.Warning).Select(m => m.Text).ToList());
    }

    [GeneratedRegex(@"^(HKLM\\SYSTEM)\\ControlSet[0-9]{3}(?=\\|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExplicitControlSet();
}
