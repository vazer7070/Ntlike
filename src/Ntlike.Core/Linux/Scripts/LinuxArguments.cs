using System.Text;

namespace Ntlike.Core.Linux.Scripts;

/// <summary>Arguments d'une ligne de commande, découpés comme par un shell : espaces, apostrophes, guillemets et « \ ».</summary>
public static class LinuxArguments
{
    /// <summary>Découpe une ligne ; aucune variable ni aucun motif n'est développé.</summary>
    /// <param name="line">Ligne ; null = aucun argument.</param>
    /// <returns>Arguments, ou null si une apostrophe ou un guillemet n'est pas fermé.</returns>
    public static IReadOnlyList<string>? Split(string? line)
    {
        var arguments = new List<string>();
        StringBuilder? current = null;
        var text = line ?? string.Empty;
        var quote = '\0';
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quote == '\0' && c is (' ' or '\t' or '\r' or '\n'))
            {
                if (current is not null)
                {
                    arguments.Add(current.ToString());
                    current = null;
                }

                continue;
            }

            current ??= new StringBuilder();
            if (c == quote)
            {
                quote = '\0';
            }
            else if (quote == '\0' && c is ('\'' or '"'))
            {
                quote = c;
            }
            else if (c == '\\' && quote != '\'' && i + 1 < text.Length && (quote == '\0' || text[i + 1] is '"' or '\\' or '$' or '`'))
            {
                current.Append(text[++i]);
            }
            else
            {
                current.Append(c);
            }
        }

        if (quote != '\0')
        {
            return null;
        }

        if (current is not null)
        {
            arguments.Add(current.ToString());
        }

        return arguments;
    }
}
