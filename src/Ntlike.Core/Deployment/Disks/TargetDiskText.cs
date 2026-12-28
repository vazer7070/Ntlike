using System.Globalization;

namespace Ntlike.Core.Deployment.Disks;

/// <summary>Mots de la règle du disque cible, les mêmes dans l'interface, la ligne de commande et les rapports.</summary>
public static class TargetDiskText
{
    /// <summary>Façons de choisir, dans l'ordre où l'interface les montre.</summary>
    public static IReadOnlyList<(TargetDiskChoice Choice, string Label)> Choices { get; } =
    [
        (TargetDiskChoice.Only, "Seul disque interne"),
        (TargetDiskChoice.Smallest, "Le plus petit"),
        (TargetDiskChoice.Largest, "Le plus grand"),
        (TargetDiskChoice.NvmeThenSsd, "Premier NVMe, sinon premier SSD"),
        (TargetDiskChoice.Number, "Par numéro"),
    ];

    /// <summary>Conduites devant un disque déjà employé, dans l'ordre où l'interface les montre.</summary>
    public static IReadOnlyList<(UsedDiskAction Action, string Label)> UsedDiskActions { get; } =
    [
        (UsedDiskAction.Erase, "L'effacer"),
        (UsedDiskAction.Ask, "Demander"),
        (UsedDiskAction.EmptyOnly, "S'arrêter"),
    ];

    /// <summary>Règle en une ligne, ex. « le plus petit disque interne, modèle Samsung*, 200 à 600 Go ».</summary>
    /// <param name="options">Règle.</param>
    /// <param name="number">Numéro de <see cref="TargetDiskChoice.Number"/>.</param>
    public static string Describe(TargetDiskOptions options, int number)
    {
        ArgumentNullException.ThrowIfNull(options);
        var kind = options.AllowUsb ? "disque" : "disque interne";
        var parts = new List<string>
        {
            options.Choice switch
            {
                TargetDiskChoice.Only => "le seul " + kind,
                TargetDiskChoice.Smallest => "le plus petit " + kind,
                TargetDiskChoice.Largest => "le plus grand " + kind,
                TargetDiskChoice.NvmeThenSsd => "le premier NVMe, sinon le premier SSD",
                _ => "le disque " + number.ToString(CultureInfo.InvariantCulture),
            },
        };

        void Add(string label, IEnumerable<string>? values)
        {
            var list = (values ?? []).Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim()).ToList();
            if (list.Count > 0)
            {
                parts.Add(label + " " + string.Join(" ou ", list));
            }
        }

        Add("modèle", options.Models);
        Add("série", options.SerialNumbers);
        if (options.MinSizeGb is not null || options.MaxSizeGb is not null)
        {
            parts.Add((options.MinSizeGb, options.MaxSizeGb) switch
            {
                ({ } min, { } max) => $"{min} à {max} Go",
                ({ } min, null) => $"{min} Go au moins",
                var (_, max) => $"{max} Go au plus",
            });
        }

        switch (options.UsedDisk)
        {
            case UsedDiskAction.Ask:
                parts.Add("demandé s'il est déjà employé");
                break;
            case UsedDiskAction.EmptyOnly:
                parts.Add("seulement s'il est vide");
                break;
        }

        if (options.AllowUsb && options.Choice is (TargetDiskChoice.Number or TargetDiskChoice.NvmeThenSsd))
        {
            parts.Add("USB accepté");
        }

        if (options.KeepOtherPartitions)
        {
            parts.Add("partitions autres que Windows gardées");
        }

        return string.Join(", ", parts);
    }

    /// <summary>
    /// Ce que la règle ne reconnaît pas sans WinPE-StorageWMI, absent du boot.wim des supports Windows ; null si elle s'en passe. Les
    /// types de partitions sont alors lus par diskpart.
    /// </summary>
    internal static (string Message, string? Detail)? WithoutStorage(TargetDiskOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return TargetDiskRule.Patterns(options.SerialNumbers).Count > 0
            ? ("Sans WinPE-StorageWMI, le numéro de série d'un NVMe peut différer : le disque sera alors demandé.", "Numéro alors lu, à ajouter à la règle : Get-CimInstance Win32_DiskDrive | Select-Object Model, SerialNumber.")
            : options.Choice == TargetDiskChoice.NvmeThenSsd ? ("Sans WinPE-StorageWMI, un SSD SATA n'est pas reconnu : faute de NVMe, le disque sera demandé.", null)
            : null;
    }

    /// <summary>Taille minimale ou maximale impossible ; null si elles conviennent.</summary>
    public static string? SizeProblem(TargetDiskOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.MinSizeGb < 1 || options.MaxSizeGb < 1 ? "Taille du disque : 1 Go au moins."
            : options.MinSizeGb > options.MaxSizeGb ? $"Taille du disque : {options.MinSizeGb} à {options.MaxSizeGb} Go, plage vide."
            : null;
    }
}
