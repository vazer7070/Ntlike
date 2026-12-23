using System.Text.RegularExpressions;

namespace Ntlike.Core.Linux.Services;

/// <summary>Noms d'unités systemd du preset : <c>cups</c> vaut <c>cups.service</c>, <c>user/NOM</c> désigne une unité des sessions.</summary>
public static partial class LinuxUnitName
{
    /// <summary>Début du nom d'une unité des sessions.</summary>
    public const string User = "user/";

    /// <summary>Genres d'unités.</summary>
    public static IReadOnlyList<string> Kinds { get; } = ["service", "socket", "timer", "path", "target", "mount", "automount", "swap", "slice", "scope", "device"];

    [GeneratedRegex(@"^(user/)?[A-Za-z0-9:_.\\@*?-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex Allowed();

    /// <summary>Raison pour laquelle ce nom, ou ce motif, est impossible ; sinon null.</summary>
    public static string? Problem(string? name) => name switch
    {
        null or "" or User => "nom vide",
        { Length: > 255 } => "nom trop long",
        _ when !Allowed().IsMatch(name) => "caractère interdit",
        _ => null,
    };

    /// <summary>Raison pour laquelle aucun fichier d'unité ne peut porter ce nom ; sinon null.</summary>
    public static string? FileProblem(string? name) => Problem(name) ?? (IsPattern(name!) ? "jokers interdits" : null);

    public static bool IsPattern(string name) => name.AsSpan().ContainsAny('*', '?');

    /// <summary>Nom complet : <c>.service</c> s'ajoute à un nom sans genre ; un motif sans genre reste tel quel et les désigne tous.</summary>
    public static string Full(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var text = name.Trim();
        return IsPattern(text) || (text.Contains('.', StringComparison.Ordinal) && Kinds.Contains(text[(text.LastIndexOf('.') + 1)..], StringComparer.Ordinal)) ? text : text + ".service";
    }

    /// <summary>Modèle d'une instance (<c>getty@tty1.service</c> → <c>getty@.service</c>), ou null.</summary>
    public static string? Template(string name)
    {
        var full = Full(name);
        var at = full.IndexOf('@', StringComparison.Ordinal);
        var dot = full.LastIndexOf('.');
        return at > 0 && dot > at + 1 ? full[..(at + 1)] + full[dot..] : null;
    }

    /// <summary>Le motif ou le nom du preset désigne cette unité.</summary>
    /// <param name="pattern">Nom ou motif (<c>snap*</c>).</param>
    /// <param name="unit">Nom complet.</param>
    public static bool Matches(string pattern, string unit)
    {
        var full = Full(pattern);
        return IsPattern(full)
            ? full.StartsWith(User, StringComparison.Ordinal) == unit.StartsWith(User, StringComparison.Ordinal)
                && Regex.IsMatch(unit, "^" + Regex.Escape(full).Replace("\\*", ".*", StringComparison.Ordinal).Replace("\\?", ".", StringComparison.Ordinal) + "$", RegexOptions.CultureInvariant)
            : full == unit;
    }
}
