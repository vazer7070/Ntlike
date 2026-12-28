using System.Globalization;

namespace Ntlike.Core.Deployment.Disks;

/// <summary>Type d'un disque : à mémoire flash, à plateaux ou inconnu.</summary>
public enum DiskMediaKind
{
    /// <summary>Non indiqué par le poste.</summary>
    Unknown,

    /// <summary>SSD.</summary>
    Ssd,

    /// <summary>Disque à plateaux.</summary>
    HardDisk,
}

/// <summary>Disque d'un poste, tel que la règle le voit.</summary>
/// <param name="Number">Numéro (diskpart).</param>
/// <param name="Model">Modèle.</param>
/// <param name="SizeBytes">Taille ; 0 = lecteur vide, null = inconnue.</param>
public sealed record DiskFacts(int Number, string Model, long? SizeBytes)
{
    /// <summary>Numéros de série connus (celui du disque et celui de son contrôleur peuvent différer).</summary>
    public IReadOnlyList<string> SerialNumbers { get; init; } = [];

    /// <summary>Bus (<c>NVMe</c>, <c>SATA</c>, <c>SAS</c>, <c>RAID</c>, <c>eMMC</c>…) ; vide = inconnu.</summary>
    public string Bus { get; init; } = string.Empty;

    public DiskMediaKind Media { get; init; }

    /// <summary>Disque USB, carte mémoire ou disque amovible.</summary>
    public bool IsRemovable { get; init; }

    /// <summary>Porte le support d'installation ou le partage de déploiement.</summary>
    public bool IsSource { get; init; }

    /// <summary>Nombre de partitions ; 0 = disque vide.</summary>
    public int PartitionCount { get; init; }

    /// <summary>Ce qui empêche d'effacer ce disque sans réponse (disque dynamique, membre d'un RAID…) ; null = rien.</summary>
    public string? Concern { get; init; }
}

/// <summary>Résultat de la règle.</summary>
public enum TargetDiskOutcome
{
    /// <summary>Disque désigné, effacé sans question.</summary>
    Chosen,

    /// <summary>Disque désigné, effacé après une réponse.</summary>
    Confirm,

    /// <summary>Aucun disque désigné avec certitude : à demander.</summary>
    Ask,

    /// <summary>Arrêt, rien n'est effacé.</summary>
    Stop,
}

/// <summary>Décision de la règle et son motif.</summary>
/// <param name="Outcome">Résultat.</param>
/// <param name="Number">Disque désigné ou proposé ; null = aucun.</param>
/// <param name="Reason">Motif, dans les mots du journal du poste.</param>
/// <param name="Ignored">Motif d'exclusion de chaque disque écarté.</param>
public sealed record TargetDiskDecision(TargetDiskOutcome Outcome, int? Number, string Reason, IReadOnlyDictionary<int, string> Ignored);

/// <summary>
/// Choix du disque cible d'après <see cref="TargetDiskOptions"/>. Le script <c>TargetDisk.vbs</c> applique la même règle sur le
/// poste, avec les mêmes motifs ; un test compare les deux.
/// </summary>
public static class TargetDiskRule
{
    /// <summary>Taille en Go du fabricant (1 Go = 10⁹ octets), arrondie.</summary>
    public static long Gigabytes(long bytes) => (long)Math.Round(bytes / 1e9);

    /// <summary>Applique la règle aux disques d'un poste.</summary>
    /// <param name="options">Règle.</param>
    /// <param name="disks">Disques du poste.</param>
    /// <param name="number">Numéro de <see cref="TargetDiskChoice.Number"/>.</param>
    /// <param name="requiredGb">Taille nécessaire à l'image et aux partitions ; 0 = non vérifiée.</param>
    public static TargetDiskDecision Decide(TargetDiskOptions options, IReadOnlyList<DiskFacts> disks, int number = 0, long requiredGb = 0)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(disks);
        var ignored = new SortedDictionary<int, string>();
        var kept = new List<DiskFacts>();
        foreach (var disk in disks.OrderBy(d => d.Number))
        {
            if (WhyIgnored(options, disk, requiredGb) is { } reason)
            {
                ignored[disk.Number] = reason;
            }
            else
            {
                kept.Add(disk);
            }
        }

        var (picked, why) = Pick(options, disks, kept, number);
        if (picked is null)
        {
            return new TargetDiskDecision(TargetDiskOutcome.Ask, null, why, ignored);
        }

        var outcome = TargetDiskOutcome.Chosen;
        var text = $"Disque {picked.Number} retenu : {why}";
        if (picked.Concern is not null)
        {
            outcome = TargetDiskOutcome.Confirm;
            text += ", " + picked.Concern;
        }

        if (picked.PartitionCount > 0 && options.UsedDisk != UsedDiskAction.Erase)
        {
            outcome = options.UsedDisk == UsedDiskAction.EmptyOnly ? TargetDiskOutcome.Stop : TargetDiskOutcome.Confirm;
            text += options.UsedDisk == UsedDiskAction.EmptyOnly ? ", mais il n'est pas vide" : ", déjà employé";
        }

        return new TargetDiskDecision(outcome, picked.Number, text, ignored);
    }

    /// <summary>Le modèle est accepté par <see cref="TargetDiskOptions.Models"/>.</summary>
    public static bool MatchesModel(TargetDiskOptions options, string model) =>
        Patterns(options.Models) is { Count: 0 } || Patterns(options.Models).Any(p => Like(Normalize(model), p.Contains('*', StringComparison.Ordinal) ? p : $"*{p}*"));

    /// <summary>Un des numéros de série est accepté par <see cref="TargetDiskOptions.SerialNumbers"/>.</summary>
    public static bool MatchesSerial(TargetDiskOptions options, IEnumerable<string> serials) =>
        Patterns(options.SerialNumbers) is { Count: 0 } || serials.Any(s => Patterns(options.SerialNumbers).Any(p => Like(Normalize(s), p)));

    /// <summary>Texte comparé : sans espace aux extrémités ni point final (numéros NVMe de Windows), en majuscules.</summary>
    internal static string Normalize(string text) => text.Trim().TrimEnd('.').ToUpperInvariant();

    internal static IReadOnlyList<string> Patterns(IEnumerable<string>? values) =>
        (values ?? []).Where(v => !string.IsNullOrWhiteSpace(v)).Select(Normalize).ToList();

    private static string? WhyIgnored(TargetDiskOptions options, DiskFacts disk, long requiredGb)
    {
        if (disk.IsSource)
        {
            return "support d'installation";
        }

        if (disk.SizeBytes is 0)
        {
            return "lecteur vide";
        }

        if (disk.IsRemovable && !options.AllowUsb)
        {
            return "USB ou amovible";
        }

        if (!MatchesModel(options, disk.Model))
        {
            return "autre modèle";
        }

        if (!MatchesSerial(options, disk.SerialNumbers))
        {
            return "autre numéro de série";
        }

        if (disk.SizeBytes is not { } bytes)
        {
            return null;
        }

        var size = Gigabytes(bytes);
        return size < options.MinSizeGb || size > options.MaxSizeGb ? "autre taille"
            : size < requiredGb ? string.Create(CultureInfo.InvariantCulture, $"trop petit, {requiredGb} Go nécessaires")
            : null;
    }

    private static (DiskFacts? Disk, string Reason) Pick(TargetDiskOptions options, IReadOnlyList<DiskFacts> all, List<DiskFacts> kept, int number)
    {
        static string List(IEnumerable<DiskFacts> disks) => string.Join(", ", disks.Select(d => d.Number));

        if (options.Choice == TargetDiskChoice.Number && all.All(d => d.Number != number))
        {
            return (null, $"Disque {number} absent");
        }

        if (kept.Count == 0)
        {
            return (null, "Aucun disque ne convient");
        }

        if (kept.Count == 1)
        {
            return options.Choice == TargetDiskChoice.Number && kept[0].Number != number
                ? (null, $"Le seul disque qui convient est le disque {kept[0].Number}, pas le disque {number}")
                : (kept[0], "seul disque qui convient");
        }

        switch (options.Choice)
        {
            case TargetDiskChoice.Smallest or TargetDiskChoice.Largest when kept.All(d => d.SizeBytes is not null):
                var smallest = options.Choice == TargetDiskChoice.Smallest;
                var size = smallest ? kept.Min(d => Gigabytes(d.SizeBytes!.Value)) : kept.Max(d => Gigabytes(d.SizeBytes!.Value));
                var same = kept.Where(d => Gigabytes(d.SizeBytes!.Value) == size).ToList();
                return same.Count == 1
                    ? (same[0], smallest ? "le plus petit" : "le plus grand")
                    : (null, $"Disques de même taille : {List(same)}");

            case TargetDiskChoice.NvmeThenSsd:
                return kept.Find(d => string.Equals(d.Bus, "NVMe", StringComparison.OrdinalIgnoreCase)) is { } nvme ? (nvme, "premier NVMe")
                    : kept.Find(d => d.Media == DiskMediaKind.Ssd) is { } ssd ? (ssd, "premier SSD")
                    : (null, "Ni NVMe ni SSD reconnu");

            default:
                return (null, $"Plusieurs disques conviennent : {List(kept)}");
        }
    }

    /// <summary>Compare un texte à un motif : <c>*</c> = plusieurs caractères, <c>?</c> = un seul.</summary>
    internal static bool Like(string text, string pattern)
    {
        int t = 0, p = 0, star = -1, mark = 0;
        while (t < text.Length)
        {
            if (p < pattern.Length && pattern[p] == '*')
            {
                star = p++;
                mark = t;
            }
            else if (p < pattern.Length && (pattern[p] == '?' || pattern[p] == text[t]))
            {
                p++;
                t++;
            }
            else if (star >= 0)
            {
                p = star + 1;
                t = ++mark;
            }
            else
            {
                return false;
            }
        }

        while (p < pattern.Length && pattern[p] == '*')
        {
            p++;
        }

        return p == pattern.Length;
    }
}
