using Ntlike.Core.Deployment.Reports;
using Ntlike.Core.Presets;

namespace Ntlike.Core.SecureBoot;

/// <summary>Ce que les rapports disent des certificats d'un parc, modèle par modèle.</summary>
public sealed record SecureBootFleet
{
    /// <summary>Modèles dont Secure Boot a été lu.</summary>
    public int Models { get; init; }

    /// <summary>Modèles dont un ordinateur au moins ne fait confiance qu'à 2011.</summary>
    public IReadOnlyList<string> Only2011 { get; init; } = [];

    /// <summary>Modèles dont un ordinateur au moins refuse 2011 : révoqué, ou jamais accepté.</summary>
    public IReadOnlyList<string> Refuses2011 { get; init; } = [];

    /// <summary>Chargeur qui démarre tout le parc ; null sans rapport.</summary>
    public IsoBootCertificate? Loader => Models == 0 ? null
        : (Only2011.Count > 0, Refuses2011.Count > 0) switch
        {
            (true, true) => IsoBootCertificate.Both,
            (true, false) => IsoBootCertificate.Pca2011,
            _ => IsoBootCertificate.UefiCa2023,
        };

    /// <summary>« 3 modèles sur 5 ne font confiance qu'à 2011 » ; vide sans rapport.</summary>
    public string Text => Models == 0 ? string.Empty : string.Join(", ", new[]
    {
        Only2011.Count == 0 ? null : $"{Count(Only2011.Count)} sur {Models} ne {(Only2011.Count > 1 ? "font" : "fait")} confiance qu'à 2011",
        Refuses2011.Count == 0 ? null : $"{Count(Refuses2011.Count)} sur {Models} {(Refuses2011.Count > 1 ? "refusent" : "refuse")} 2011",
        Only2011.Count == 0 && Refuses2011.Count == 0 ? $"{Count(Models)} : 2011 et 2023 acceptés" : null,
    }.OfType<string>());

    /// <summary>Lit les rapports ; ceux qui n'ont pas les certificats ne comptent pas.</summary>
    public static SecureBootFleet Of(IEnumerable<ComputerReportEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var models = entries
            .Select(e => (e.Model, e.Report?.SecureBoot?.Family))
            .Where(e => e.Family is not null)
            .GroupBy(e => e.Model.Length == 0 ? "modèle inconnu" : e.Model, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return new SecureBootFleet
        {
            Models = models.Count,
            Only2011 = [.. models.Where(m => m.Any(e => e.Family == FirmwareTrust.Only2011)).Select(m => m.Key)],
            Refuses2011 = [.. models.Where(m => m.Any(e => e.Family!.Refuses2011)).Select(m => m.Key)],
        };
    }

    private static string Count(int count) => count > 1 ? $"{count} modèles" : $"{count} modèle";
}
