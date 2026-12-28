namespace Ntlike.Core.Deployment.Fog;

/// <summary>Arguments du noyau de FOS donnés à un hôte : « nom » ou « nom=valeur », séparés par des espaces.</summary>
internal static class FogKernelArguments
{
    /// <summary>Arguments de l'hôte avec ceux du preset : un argument du même nom est remplacé, les autres restent.</summary>
    /// <param name="current">Arguments actuels ; rendus tels quels s'ils contiennent déjà ceux du preset.</param>
    /// <param name="added">Arguments du preset.</param>
    /// <param name="replaced">Autres noms que le preset remplace, même sans les donner.</param>
    public static string Merge(string? current, string? added, params string[] replaced)
    {
        var given = Words(added);
        var names = given.Select(Name).Concat(replaced).ToHashSet(StringComparer.Ordinal);
        var before = Words(current);
        string[] after = [.. before.Where(a => !names.Contains(Name(a))), .. given];
        return string.Join(' ', HaveSameWords(before, after) ? before : after);
    }

    /// <summary>L'hôte a déjà ces arguments, à l'ordre et aux espaces près.</summary>
    public static bool AreSame(string? left, string? right) => HaveSameWords(Words(left), Words(right));

    /// <summary>Un de ces arguments est donné, avec ou sans valeur.</summary>
    public static bool HasAny(string? arguments, IEnumerable<string> names) => Words(arguments).Select(Name).Intersect(names, StringComparer.Ordinal).Any();

    private static bool HaveSameWords(string[] left, string[] right) =>
        left.Order(StringComparer.Ordinal).SequenceEqual(right.Order(StringComparer.Ordinal), StringComparer.Ordinal);

    private static string[] Words(string? text) => (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    private static string Name(string argument) => argument.Split('=')[0];
}
