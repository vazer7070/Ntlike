using System.Reflection;
using System.Text.RegularExpressions;

namespace Ntlike.Core.Utilities;

/// <summary>Version de NTLike, avec le commit dont vient le programme.</summary>
public static partial class NtlikeVersion
{
    /// <summary>
    /// Version que lit une machine : journaux, rapports, image (<c>0.1.0+3fd8e2d8</c>) ; sans commit connu, le numéro seul. Deux programmes
    /// du même numéro n'ont donc pas le même texte : il ne se compare pas.
    /// </summary>
    public static string Current { get; } = Shorten(
        typeof(NtlikeVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(NtlikeVersion).Assembly.GetName().Version?.ToString()
        ?? "0.0.0");

    /// <summary>Numéro sans le commit (<c>0.1.0</c>).</summary>
    internal static string Number { get; } = Current.Split('+')[0];

    /// <summary>Version affichée : <c>0.1.0 (3fd8e2d8)</c> ; celle d'un programme plus ancien, sans commit, reste telle quelle.</summary>
    public static string Display(string? version) =>
        version?.Split('+', 2) is [var number, { Length: > 0 } commit] ? $"{number} ({commit})" : version ?? string.Empty;

    /// <summary>Huit premiers caractères du commit que le SDK écrit après « + » ; rien si ce n'est pas un commit.</summary>
    internal static string Shorten(string version)
    {
        var parts = version.Split('+', 2);
        return parts.Length == 2 && Commit().IsMatch(parts[1]) ? $"{parts[0]}+{parts[1][..8]}" : parts[0];
    }

    [GeneratedRegex("^[0-9a-f]{8,}$", RegexOptions.CultureInvariant)]
    private static partial Regex Commit();
}
