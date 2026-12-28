namespace Ntlike.Core.Linux.Install;

/// <summary>Façon de choisir un disque.</summary>
public enum LinuxDiskChoice
{
    /// <summary>Le plus grand.</summary>
    Largest,

    /// <summary>Le plus petit.</summary>
    Smallest,

    /// <summary>Le plus grand SSD.</summary>
    Ssd,

    /// <summary>Le plus grand disque à plateaux.</summary>
    HardDisk,

    /// <summary>Le premier.</summary>
    First,

    /// <summary>Chemin (<c>/dev/nvme0n1</c>), <c>*</c> accepté.</summary>
    Path,

    /// <summary>Modèle ou numéro de série, <c>*</c> accepté.</summary>
    Name,
}

/// <summary>Règle de <see cref="LinuxInstallOptions.Disk"/>, lue de la même façon par toutes les réponses.</summary>
/// <param name="Choice">Façon de choisir.</param>
/// <param name="Value">Chemin ou motif ; vide pour les autres.</param>
public sealed record LinuxDiskRule(LinuxDiskChoice Choice, string Value = "")
{
    /// <summary>Mots reconnus, dans l'ordre où l'interface les montre.</summary>
    public static IReadOnlyList<(string Word, LinuxDiskChoice Choice)> Words { get; } =
    [
        ("largest", LinuxDiskChoice.Largest),
        ("smallest", LinuxDiskChoice.Smallest),
        ("ssd", LinuxDiskChoice.Ssd),
        ("hdd", LinuxDiskChoice.HardDisk),
        ("first", LinuxDiskChoice.First),
    ];

    /// <summary>Règle écrite dans un preset ; vide = le plus grand disque.</summary>
    public static LinuxDiskRule Parse(string? text)
    {
        var value = text?.Trim() ?? string.Empty;
        return value.Length == 0 ? new LinuxDiskRule(LinuxDiskChoice.Largest)
            : Words.FirstOrDefault(w => string.Equals(w.Word, value, StringComparison.OrdinalIgnoreCase)) is { Word: not null } known ? new LinuxDiskRule(known.Choice)
            : value.StartsWith('/') ? new LinuxDiskRule(LinuxDiskChoice.Path, value)
            : new LinuxDiskRule(LinuxDiskChoice.Name, value);
    }

    /// <summary>Chemin d'un seul disque, laissé tel quel.</summary>
    public bool IsExact => Choice == LinuxDiskChoice.Path && !Value.Contains('*', StringComparison.Ordinal);

    /// <summary>Motif du modèle ou du numéro de série : contient le texte s'il n'a pas de <c>*</c> ; une espace convient à tout caractère.</summary>
    public string Pattern => Choice != LinuxDiskChoice.Name ? Value : (Value.Contains('*', StringComparison.Ordinal) ? Value : $"*{Value}*").Replace(' ', '?');
}
