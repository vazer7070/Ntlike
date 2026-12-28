using System.Text;
using System.Text.Json;

namespace Ntlike.Core.PostSetup;

/// <summary>
/// Sort les secrets du texte d'un extrait. PowerShell peut journaliser le texte des scripts (événement 4104, transcription
/// imposée par stratégie), pas ce qu'ils lisent : l'extrait ne contient plus qu'une référence à <see cref="Variable"/>, et
/// <c>Read-NtlikeHookSecrets</c> lit les valeurs dans un fichier à côté de lui.
/// </summary>
internal static class HookSecrets
{
    /// <summary>Tableau des secrets pendant l'exécution de l'extrait (<c>Templates/PostSetup/Common.ps1</c>).</summary>
    public const string Variable = "$script:NtlikeHookSecrets";

    /// <summary>Extension ajoutée au nom de l'extrait.</summary>
    public const string FileSuffix = ".json";

    /// <summary>
    /// Remplace chaque texte entre apostrophes égal à un secret. Un secret écrit autrement reste où il est ; il n'est pas renvoyé.
    /// </summary>
    public static (string Code, IReadOnlyList<string> Values) Extract(string code, IReadOnlyList<string>? secrets)
    {
        ArgumentNullException.ThrowIfNull(code);
        var known = (secrets ?? []).Where(s => !string.IsNullOrEmpty(s)).Distinct(StringComparer.Ordinal).ToList();
        if (known.Count == 0)
        {
            return (code, []);
        }

        var values = new List<string>();
        var result = new StringBuilder(code.Length);
        var position = 0;
        while (position < code.Length)
        {
            var end = TokenEnd(code, position, out var literal);
            if (literal is not null && known.Contains(literal, StringComparer.Ordinal))
            {
                var index = values.IndexOf(literal);
                if (index < 0)
                {
                    index = values.Count;
                    values.Add(literal);
                }

                result.Append(Variable).Append('[').Append(PowerShellLiteral.Int(index)).Append(']');
            }
            else
            {
                result.Append(code, position, end - position);
            }

            position = end;
        }

        return (result.ToString(), values);
    }

    /// <summary>
    /// Contenu du fichier lu par <c>Read-NtlikeHookSecrets</c> ; « = » en tête de chaque texte empêche ConvertFrom-Json d'en faire
    /// une date.
    /// </summary>
    public static string File(IReadOnlyList<string> values) => JsonSerializer.Serialize(values.Select(v => "=" + v));

    /// <summary>Fin de l'élément qui commence ici : commentaire, texte ou caractère. <paramref name="literal"/> : valeur d'un texte entre apostrophes.</summary>
    private static int TokenEnd(string code, int start, out string? literal)
    {
        literal = null;
        var c = code[start];
        if (c == '`')
        {
            return Math.Min(start + 2, code.Length);
        }

        if (c == '<' && At(code, start + 1) == '#')
        {
            return After(code, "#>", start + 2);
        }

        if (c == '#' && (start == 0 || char.IsWhiteSpace(code[start - 1]) || code[start - 1] is ';' or '(' or ')' or '{' or '}' or ','))
        {
            var line = code.IndexOf('\n', start);
            return line < 0 ? code.Length : line;
        }

        if (c == '@' && (IsSingle(At(code, start + 1)) || IsDouble(At(code, start + 1))) && At(code, start + 2) is '\r' or '\n')
        {
            return After(code, IsSingle(code[start + 1]) ? "\n'@" : "\n\"@", start + 2);
        }

        if (IsDouble(c))
        {
            for (var i = start + 1; i < code.Length; i++)
            {
                if (code[i] == '`')
                {
                    i++;
                }
                else if (IsDouble(code[i]))
                {
                    if (!IsDouble(At(code, i + 1)))
                    {
                        return i + 1;
                    }

                    i++;
                }
            }

            return code.Length;
        }

        if (!IsSingle(c))
        {
            return start + 1;
        }

        var text = new StringBuilder();
        for (var i = start + 1; i < code.Length; i++)
        {
            if (IsSingle(code[i]))
            {
                if (!IsSingle(At(code, i + 1)))
                {
                    literal = text.ToString();
                    return i + 1;
                }

                i++;
            }

            text.Append(code[i]);
        }

        return code.Length;
    }

    private static char At(string code, int index) => index < code.Length ? code[index] : '\0';

    private static int After(string code, string mark, int from)
    {
        var index = from < code.Length ? code.IndexOf(mark, from, StringComparison.Ordinal) : -1;
        return index < 0 ? code.Length : index + mark.Length;
    }

    /// <summary>Apostrophes acceptées par PowerShell, typographiques comprises.</summary>
    private static bool IsSingle(char c) => c is '\'' or '\u2018' or '\u2019' or '\u201A' or '\u201B';

    private static bool IsDouble(char c) => c is '"' or '\u201C' or '\u201D' or '\u201E';
}
