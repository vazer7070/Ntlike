using System.Text.RegularExpressions;
using Ntlike.Core.Linux.Identity;

namespace Ntlike.Core.Linux.Install;

/// <summary>Contrôle la forme d'un preseed : quatre parties par ligne, type connu, valeurs des questions fermées.</summary>
internal static partial class PreseedValidator
{
    [GeneratedRegex(@"^(\S+)\s+(\S+)\s+(\S+)(?:\s(.*))?$", RegexOptions.CultureInvariant)]
    private static partial Regex Answer();

    private static readonly HashSet<string> Types = new(StringComparer.Ordinal) { "string", "boolean", "select", "multiselect", "password", "note", "text", "error", "title", "seen" };

    public static IReadOnlyList<LinuxAnswerProblem> Validate(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var problems = new List<LinuxAnswerProblem>();
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        var answers = 0;
        var isUserMade = true;
        LinuxAnswerProblem? user = null;
        for (var i = 0; i < lines.Length; i++)
        {
            var (number, line) = (i + 1, lines[i]);
            while (line.EndsWith('\\') && i + 1 < lines.Length)
            {
                line = line[..^1].TrimEnd() + " " + lines[++i].TrimStart();
            }

            if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith('#'))
            {
                continue;
            }

            if (Answer().Match(line) is not { Success: true } match)
            {
                problems.Add(new LinuxAnswerProblem(number, "Ligne incomplète : propriétaire, question, type, valeur."));
                continue;
            }

            answers++;
            var (question, type, value) = (match.Groups[2].Value, match.Groups[3].Value, match.Groups[4].Value.Trim());
            if (!question.Contains('/', StringComparison.Ordinal))
            {
                problems.Add(new LinuxAnswerProblem(number, $"Question sans « / » : {question}."));
            }

            if (!Types.Contains(type))
            {
                problems.Add(new LinuxAnswerProblem(number, $"{question} : type inconnu : {type}."));
            }
            else if (type is "boolean" or "seen" && value is not ("true" or "false"))
            {
                problems.Add(new LinuxAnswerProblem(number, $"{question} : true ou false attendu."));
            }
            else if (question == "partman-auto/expert_recipe" && !IsRecipe(value))
            {
                problems.Add(new LinuxAnswerProblem(number, "Recette incorrecte : « nom :: minimum priorité maximum type … . »"));
            }
            else if (question == "passwd/username" && type == "string")
            {
                user = value.Length > 0 && InstallerNames.Problem(value) is { } refusal ? new LinuxAnswerProblem(number, "passwd/username : " + refusal) : null;
            }
            else if (question == "passwd/make-user" && type == "boolean")
            {
                isUserMade = value == "true";
            }
        }

        if (user is not null && isUserMade)
        {
            problems.Add(user);
            problems = [.. problems.OrderBy(p => p.Line)];
        }

        return answers == 0 && problems.Count == 0 ? [new LinuxAnswerProblem(0, "Aucune réponse.")] : problems;
    }

    [GeneratedRegex(@"^\S+ ::( -?\d+%? \d+%? -?\d+%? \S+( \S+\{ [^{}]*\})* \.)+$", RegexOptions.CultureInvariant)]
    private static partial Regex Recipe();

    private static bool IsRecipe(string value) => Recipe().IsMatch(string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Replace("{ }", "{ }", StringComparison.Ordinal));
}
