using System.Text;

namespace Ntlike.Core.Utilities;

/// <summary>
/// Construction et analyse de lignes de commande Windows selon les règles de <c>CommandLineToArgvW</c> / MSVCRT.
/// </summary>
public static class CommandLine
{
    /// <summary>Met l'argument entre guillemets uniquement si nécessaire (espaces, tabulations, guillemets ou vide).</summary>
    public static string Quote(string argument)
    {
        ArgumentNullException.ThrowIfNull(argument);
        if (argument.Length > 0 && argument.IndexOfAny([' ', '\t', '\n', '\v', '"']) < 0)
        {
            return argument;
        }

        return QuoteAlways(argument);
    }

    /// <summary>Met toujours l'argument entre guillemets en échappant guillemets et barres obliques inverses finales.</summary>
    public static string QuoteAlways(string argument)
    {
        ArgumentNullException.ThrowIfNull(argument);
        var sb = new StringBuilder(argument.Length + 2);
        sb.Append('"');
        var backslashes = 0;
        foreach (var c in argument)
        {
            if (c == '\\')
            {
                backslashes++;
                continue;
            }

            if (c == '"')
            {
                sb.Append('\\', (backslashes * 2) + 1);
                sb.Append('"');
            }
            else
            {
                sb.Append('\\', backslashes);
                sb.Append(c);
            }

            backslashes = 0;
        }

        sb.Append('\\', backslashes * 2);
        sb.Append('"');
        return sb.ToString();
    }

    /// <summary>Assemble des arguments (chacun quoté si nécessaire) séparés par des espaces.</summary>
    public static string Join(IEnumerable<string> arguments) => string.Join(' ', arguments.Select(Quote));

    /// <summary>
    /// Option de style DISM/outils Microsoft : <c>/Nom:"valeur"</c>. La valeur est toujours quotée,
    /// ce qui est accepté par dism.exe, oscdimg et la plupart des outils de déploiement.
    /// Une barre oblique inverse finale (ex. <c>C:\</c>) est doublée pour ne pas échapper le guillemet fermant.
    /// </summary>
    public static string Option(string name, string value)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(value);
        return "/" + name.TrimStart('/') + ":" + QuoteAlways(value);
    }

    /// <summary>Découpe une ligne de commande comme <c>CommandLineToArgvW</c> (hors nom de programme).</summary>
    public static IReadOnlyList<string> Split(string commandLine)
    {
        ArgumentNullException.ThrowIfNull(commandLine);
        var result = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;
        var hasToken = false;
        var i = 0;
        while (i < commandLine.Length)
        {
            var c = commandLine[i];
            if (c == '\\')
            {
                var start = i;
                while (i < commandLine.Length && commandLine[i] == '\\')
                {
                    i++;
                }

                var count = i - start;
                if (i < commandLine.Length && commandLine[i] == '"')
                {
                    current.Append('\\', count / 2);
                    if (count % 2 == 1)
                    {
                        current.Append('"');
                        i++;
                    }
                }
                else
                {
                    current.Append('\\', count);
                }

                hasToken = true;
                continue;
            }

            if (c == '"')
            {
                if (inQuotes && i + 1 < commandLine.Length && commandLine[i + 1] == '"')
                {
                    current.Append('"');
                    i += 2;
                    hasToken = true;
                    continue;
                }

                inQuotes = !inQuotes;
                hasToken = true;
                i++;
                continue;
            }

            if (!inQuotes && (c == ' ' || c == '\t'))
            {
                if (hasToken)
                {
                    result.Add(current.ToString());
                    current.Clear();
                    hasToken = false;
                }

                i++;
                continue;
            }

            current.Append(c);
            hasToken = true;
            i++;
        }

        if (hasToken)
        {
            result.Add(current.ToString());
        }

        return result;
    }
}
