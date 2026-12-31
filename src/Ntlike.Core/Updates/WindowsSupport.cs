using System.Globalization;
using Ntlike.Core.Imaging;

namespace Ntlike.Core.Updates;

/// <summary>Jusqu'à quand Microsoft publie des mises à jour pour une édition, et lesquelles s'intègrent à une image.</summary>
/// <remarks>
/// Dates du cycle de vie de Microsoft (12/2026). Après la fin du support, les mises à jour de sécurité étendues (ESU) ne s'installent que sur
/// un poste inscrit : la maintenance d'une image les refuse (« ESU: Offline is not supported »).
/// </remarks>
/// <param name="End">Dernier jour des mises à jour de cette édition.</param>
/// <param name="IsExtended">Des mises à jour ESU continuent après, qui ne s'intègrent pas à une image.</param>
public sealed record WindowsSupport(DateOnly End, bool IsExtended = false)
{
    /// <summary>Dernière date d'une mise à jour que l'on peut intégrer ; null = aucune limite.</summary>
    public DateOnly? IntegrableUntil => IsExtended ? End : null;

    /// <summary>Support d'une édition ; null s'il n'est pas connu.</summary>
    /// <param name="release">Version de Windows.</param>
    /// <param name="editionId">Identifiant d'édition ; sans lui, la fin la plus tardive, ou null si elle dépend trop de l'édition.</param>
    public static WindowsSupport? For(WindowsRelease release, string? editionId)
    {
        ArgumentNullException.ThrowIfNull(release);
        if (release.Candidates.Count > 0)
        {
            // Plusieurs versions possibles : la fin la plus tardive, pour ne jamais dire terminé un support qui dure peut-être.
            var all = release.Candidates.Select(r => For(r, editionId)).ToList();
            return all.Contains(null) ? null : all.MaxBy(s => s!.End);
        }

        var edition = editionId?.Trim() ?? string.Empty;
        var isLongTerm = IsLongTerm(edition);
        var isIot = edition.StartsWith("IoT", StringComparison.OrdinalIgnoreCase);
        var isEnterprise = edition.StartsWith("Enterprise", StringComparison.OrdinalIgnoreCase) || edition.StartsWith("Education", StringComparison.OrdinalIgnoreCase)
            || edition.Equals("ServerRdsh", StringComparison.OrdinalIgnoreCase) || isIot || edition.Length == 0;
        return (release.Family, release.Build) switch
        {
            (WindowsFamily.Windows11, 26300) => Modern(2028, 10, 10, 2029, 10, 9),
            (WindowsFamily.Windows11, 28000) => Modern(2028, 3, 14, 2029, 3, 13),
            (WindowsFamily.Windows11, 26200) => Modern(2027, 10, 12, 2028, 10, 10),
            (WindowsFamily.Windows11, 26100) when isLongTerm => On(isIot ? 2034 : 2029, 10, isIot ? 10 : 9),
            (WindowsFamily.Windows11, 26100) => Modern(2026, 10, 13, 2027, 10, 12),
            (WindowsFamily.Windows11, 22631) => Modern(2025, 11, 11, 2026, 11, 10),
            (WindowsFamily.Windows11, 22621) => Modern(2024, 10, 8, 2025, 10, 14),
            (WindowsFamily.Windows11, 22000) => Modern(2023, 10, 10, 2024, 10, 8),
            (WindowsFamily.Windows10, 19044) when edition.Length == 0 => null,
            (WindowsFamily.Windows10, 19044) when isLongTerm => isIot ? On(2032, 1, 13) : On(2027, 1, 12),
            (WindowsFamily.Windows10, >= 19041 and <= 19045) => On(2025, 10, 14, isExtended: true),
            (WindowsFamily.Windows10, 17763) when isLongTerm => On(2029, 1, 9),
            (WindowsFamily.Windows10, 14393) when isLongTerm => On(2026, 10, 13, isExtended: true),
            (WindowsFamily.Windows10, 10240) when isLongTerm => On(2025, 10, 14),
            (WindowsFamily.Server, 26100) => On(2034, 11, 14),
            (WindowsFamily.Server, 25398) => On(2025, 10, 24),
            (WindowsFamily.Server, 20348) => On(2031, 10, 14),
            (WindowsFamily.Server, 17763) => On(2029, 1, 9),
            (WindowsFamily.Server, 14393) => On(2027, 1, 12, isExtended: true),
            (WindowsFamily.Server, 9600 or 9200) => On(2023, 10, 10, isExtended: true),
            (WindowsFamily.Server, 7601) => On(2020, 1, 14, isExtended: true),
            _ => null,
        };

        WindowsSupport Modern(int homeYear, int homeMonth, int homeDay, int year, int month, int day) =>
            isEnterprise ? On(year, month, day) : On(homeYear, homeMonth, homeDay);

        static WindowsSupport On(int year, int month, int day, bool isExtended = false) => new(new DateOnly(year, month, day), isExtended);
    }

    /// <summary>Édition LTSC.</summary>
    internal static bool IsLongTerm(string? editionId) =>
        editionId?.Trim() is { } edition && (edition.StartsWith("EnterpriseS", StringComparison.OrdinalIgnoreCase) || edition.StartsWith("IoTEnterpriseS", StringComparison.OrdinalIgnoreCase));

    /// <summary>Le support est terminé ce jour-là.</summary>
    public bool IsOver(DateOnly today) => today > End;

    /// <summary>« Windows 10 22H2 : les mises à jour postérieures au 14/10/2025 ne s'intègrent pas à une image. » ; null tant que le support dure.</summary>
    public string? Describe(string windows, DateOnly today) =>
        !IsOver(today) ? null
        : IsExtended ? $"{windows} : les mises à jour postérieures au {Text(End)} (ESU) ne s'intègrent pas à une image."
        : $"{windows} : plus de mises à jour depuis le {Text(End)}.";

    /// <summary>Ce que l'on peut faire.</summary>
    public string Advice => IsExtended
        ? $"La dernière mise à jour intégrable, du {Text(End)} au plus tard, est utilisée. Les suivantes ne s'installent que sur un poste inscrit aux mises à jour de sécurité étendues."
        : "Les dernières publiées sont utilisées. Une version plus récente de Windows continue d'en recevoir.";

    private static string Text(DateOnly date) => date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
}
