using Ntlike.Core.Catalog;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Components;

/// <summary>
/// Motifs d'une liste de retrait, communs à toutes les listes : jokers <c>*</c> et <c>?</c> insensibles à la casse ; précédé de
/// <c>!</c>, un motif conserve ce qu'il désigne, quelle que soit sa place dans la liste.
/// </summary>
/// <remarks>
/// Les scripts utilisent les fonctions PowerShell équivalentes (<see cref="PowerShellFunctions"/>), écrites une seule fois dans
/// les fonctions communes des scripts exportés.
/// </remarks>
public sealed class RemovalPatterns
{
    /// <summary>Préfixe d'un motif qui conserve ce qu'il désigne.</summary>
    public const char KeepPrefix = '!';

    private const string FunctionsStart = "# ----- Motifs de retrait";

    private const string FunctionsEnd = "# ----- Fin des motifs";

    private static readonly Lazy<string> Functions = new(ReadFunctions);

    private RemovalPatterns(IReadOnlyList<string> remove, IReadOnlyList<string> keep)
    {
        Remove = remove;
        Keep = keep;
    }

    /// <summary>Motifs de ce qui est retiré.</summary>
    public IReadOnlyList<string> Remove { get; }

    /// <summary>Motifs de ce qui est conservé, sans leur <c>!</c>.</summary>
    public IReadOnlyList<string> Keep { get; }

    /// <summary>Vrai si rien n'est retiré.</summary>
    public bool IsEmpty => Remove.Count == 0;

    /// <summary>Tous les motifs, avec le <c>!</c> de ceux qui conservent.</summary>
    public IReadOnlyList<string> All => [.. Remove, .. Keep.Select(ToKeep)];

    /// <summary>Lit une liste : entrées vides ignorées, espaces de bord et doublons supprimés.</summary>
    public static RemovalPatterns Parse(IEnumerable<string?>? patterns)
    {
        var remove = new List<string>();
        var keep = new List<string>();
        foreach (var pattern in Normalize(patterns))
        {
            if (IsKeep(pattern))
            {
                keep.Add(Bare(pattern));
            }
            else
            {
                remove.Add(pattern);
            }
        }

        return new RemovalPatterns(remove, keep);
    }

    /// <summary>
    /// Motifs utilisables dans leur ordre : entrées vides (<c>!</c> seul compris) ignorées, espaces de bord et doublons supprimés,
    /// <c>!</c> conservé.
    /// </summary>
    public static IReadOnlyList<string> Normalize(IEnumerable<string?>? patterns) =>
        (patterns ?? [])
            .Select(p => p?.Trim() ?? string.Empty)
            .Select(p => IsKeep(p) ? ToKeep(p) : p)
            .Where(p => p.Length > 0 && p != KeepPrefix.ToString())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>Vrai si le motif conserve ce qu'il désigne.</summary>
    public static bool IsKeep(string? pattern) => pattern is not null && pattern.AsSpan().TrimStart() is [KeepPrefix, ..];

    /// <summary>Motif sans son <c>!</c> ni espaces de bord.</summary>
    public static string Bare(string pattern)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        return IsKeep(pattern) ? pattern.Trim()[1..].Trim() : pattern.Trim();
    }

    /// <summary>Motif qui conserve ce que <paramref name="pattern"/> désigne.</summary>
    public static string ToKeep(string pattern) => KeepPrefix + Bare(pattern);

    /// <summary>
    /// Premier motif qui retire un élément désigné par l'un de ses noms, ou null s'il n'est désigné par aucun ou s'il est conservé.
    /// </summary>
    public string? Match(params string?[] names)
    {
        ArgumentNullException.ThrowIfNull(names);
        var pattern = Matching(names).FirstOrDefault();
        return pattern is null || IsKept(names) ? null : pattern;
    }

    /// <summary>Tous les motifs de retrait qui désignent l'un des noms, même si l'élément est conservé.</summary>
    public IEnumerable<string> Matching(params string?[] names)
    {
        ArgumentNullException.ThrowIfNull(names);
        return Remove.Where(p => names.Any(n => Wildcard.IsMatch(n, p)));
    }

    /// <summary>Vrai si l'un des noms est désigné par un motif <c>!</c>.</summary>
    public bool IsKept(params string?[] names)
    {
        ArgumentNullException.ThrowIfNull(names);
        return Keep.Any(p => names.Any(n => Wildcard.IsMatch(n, p)));
    }

    /// <summary>Fonctions PowerShell <c>New-NtlPatternSet</c> et <c>Find-NtlPattern</c>, de même effet que cette classe.</summary>
    internal static string PowerShellFunctions => Functions.Value;

    private static string ReadFunctions()
    {
        var text = EmbeddedTemplates.ReadText("Execution/ScriptPrelude.ps1").Replace("\r\n", "\n", StringComparison.Ordinal);
        var start = text.IndexOf(FunctionsStart, StringComparison.Ordinal);
        var end = text.IndexOf(FunctionsEnd, StringComparison.Ordinal);
        return start >= 0 && end > start
            ? text[start..end].TrimEnd()
            : throw new InvalidDataException("Fonctions PowerShell des motifs de retrait introuvables.");
    }
}
