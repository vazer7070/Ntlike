using System.Reflection;
using Spectre.Console.Cli;

namespace Ntlike.Cli;

/// <summary>
/// Contrôle des arguments avant leur analyse par Spectre.Console.Cli, qui laisse passer deux écritures trompeuses :
/// <list type="bullet">
/// <item>une option sans valeur (<c>ntlike preset new -o</c>) : en mode strict, l'analyseur tente de réparer la ligne en y
/// insérant le nom interne <c>__default_command</c>, qui devient alors la valeur de l'option ;</item>
/// <item>les arguments placés après <c>--</c>, ignorés sans avertissement (<c>ntlike build … -- --what-if</c>).</item>
/// </list>
/// </summary>
internal static class ArgumentGuard
{
    private static readonly Lazy<HashSet<string>> OptionsWithValue = new(ReadOptionsWithValue);

    /// <summary>Premier problème rencontré, en français ; null si les arguments peuvent être analysés.</summary>
    public static string? FindProblem(IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        for (var i = 0; i < arguments.Count; i++)
        {
            var argument = arguments[i];
            if (argument == "--")
            {
                return "« -- » n'est pas pris en charge : les arguments qui le suivent seraient ignorés.";
            }

            if (!OptionsWithValue.Value.Contains(argument))
            {
                continue;
            }

            if (i + 1 == arguments.Count)
            {
                return $"L'option {argument} attend une valeur.";
            }

            if (IsOption(arguments[i + 1]))
            {
                return $"L'option {argument} attend une valeur ; une valeur qui commence par un tiret s'écrit {argument}={arguments[i + 1]}.";
            }
        }

        return null;
    }

    /// <summary>Pour l'analyseur, un argument qui commence par un tiret est une option, sauf un nombre négatif.</summary>
    private static bool IsOption(string argument) =>
        argument.StartsWith('-') && !(argument.Length > 1 && char.IsAsciiDigit(argument[1]));

    /// <summary>Noms (<c>--output</c>, <c>-o</c>) des options de toutes les commandes qui exigent une valeur.</summary>
    private static HashSet<string> ReadOptionsWithValue() => typeof(ArgumentGuard).Assembly.GetTypes()
        .Where(t => typeof(CommandSettings).IsAssignableFrom(t))
        .SelectMany(t => t.GetProperties(BindingFlags.Instance | BindingFlags.Public))
        .Select(p => p.GetCustomAttribute<CommandOptionAttribute>())
        .OfType<CommandOptionAttribute>()
        .Where(o => o.ValueName is not null && !o.ValueIsOptional)
        .SelectMany(o => o.LongNames.Select(n => "--" + n).Concat(o.ShortNames.Select(n => "-" + n)))
        .ToHashSet(StringComparer.Ordinal);
}
