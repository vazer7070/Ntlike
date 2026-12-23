using Ntlike.Core.Linux.Services;

namespace Ntlike.App.ViewModels.Linux.Units;

/// <summary>Ce que le preset fait d'une unité.</summary>
public enum LinuxUnitChoice
{
    None,

    Enable,

    Disable,

    Mask,

    Unmask,
}

/// <summary>Lit et écrit les choix de la page « Services » dans les listes de <c>linux.services</c>.</summary>
internal static class LinuxUnitChoices
{
    /// <summary>Listes, de la plus forte à la plus faible : une unité bloquée ne démarre pas, même activée ; activée et désactivée, elle démarre.</summary>
    private static readonly LinuxUnitChoice[] Order = [LinuxUnitChoice.Mask, LinuxUnitChoice.Enable, LinuxUnitChoice.Disable, LinuxUnitChoice.Unmask];

    public static List<string> ListOf(LinuxServiceOptions services, LinuxUnitChoice choice) => choice switch
    {
        LinuxUnitChoice.Enable => services.Enable,
        LinuxUnitChoice.Disable => services.Disable,
        LinuxUnitChoice.Mask => services.Mask,
        LinuxUnitChoice.Unmask => services.Unmask,
        _ => throw new ArgumentOutOfRangeException(nameof(choice)),
    };

    /// <summary>Noms et motifs du preset, sans doublon.</summary>
    public static IEnumerable<string> Names(LinuxServiceOptions services) =>
        Order.SelectMany(c => ListOf(services, c)).Where(n => LinuxUnitName.Problem(n) != "nom vide").Select(LinuxUnitName.Full).Distinct(StringComparer.Ordinal);

    /// <summary>Choix en vigueur et le nom ou le motif du preset qui l'exprime.</summary>
    public static (LinuxUnitChoice Choice, string? Name) Get(LinuxServiceOptions services, LinuxUnitNames unit)
    {
        foreach (var choice in Order)
        {
            if (ListOf(services, choice) is { Count: > 0 } list && (list.Find(unit.IsNamedBy) ?? list.Find(unit.IsHitBy)) is { } name)
            {
                return (choice, name);
            }
        }

        return default;
    }

    /// <summary>Écrit un choix. Un motif qui dit autre chose est remplacé par les autres unités qu'il désigne.</summary>
    /// <param name="known">Unités connues de la page.</param>
    public static void Set(LinuxServiceOptions services, LinuxUnitNames unit, LinuxUnitChoice choice, IEnumerable<LinuxUnitNames> known)
    {
        foreach (var each in Order)
        {
            ListOf(services, each).RemoveAll(unit.IsNamedBy);
        }

        while (Get(services, unit) is ({ } current and not LinuxUnitChoice.None, { } pattern) && current != choice && Outranks(current, choice))
        {
            var list = ListOf(services, current);
            var index = list.IndexOf(pattern);
            var others = known.Where(u => !ReferenceEquals(u, unit) && !u.IsPattern && u.IsHitBy(pattern) && !list.Exists(u.IsNamedBy)).Select(u => u.Name).ToList();
            list.RemoveAt(index);
            list.InsertRange(index, others);
        }

        if (choice != LinuxUnitChoice.None && Get(services, unit).Choice != choice)
        {
            ListOf(services, choice).Add(unit.Name);
        }
    }

    private static bool Outranks(LinuxUnitChoice current, LinuxUnitChoice choice) => choice == LinuxUnitChoice.None || Array.IndexOf(Order, current) < Array.IndexOf(Order, choice);
}

/// <summary>Nom complet d'une unité, ou motif du preset, et ses autres noms.</summary>
internal sealed class LinuxUnitNames(string name, IReadOnlyList<string>? aliases = null)
{
    private readonly IReadOnlyList<string> _aliases = aliases ?? [];

    public string Name { get; } = name;

    public bool IsPattern { get; } = LinuxUnitName.IsPattern(name);

    /// <summary>Le preset désigne l'unité par un de ses noms.</summary>
    public bool IsNamedBy(string? text) => text is not null && LinuxUnitName.Full(text) is var full && (full == Name || _aliases.Contains(full, StringComparer.Ordinal));

    /// <summary>Le nom ou le motif du preset atteint l'unité ; un motif n'en atteint pas un autre.</summary>
    public bool IsHitBy(string? text) => IsNamedBy(text) || (text is not null && !IsPattern && LinuxUnitName.IsPattern(text) && LinuxUnitName.Matches(text, Name));
}
