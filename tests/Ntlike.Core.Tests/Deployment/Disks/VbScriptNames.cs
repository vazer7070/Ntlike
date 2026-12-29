using System.Text.RegularExpressions;

namespace Ntlike.Core.Tests.Deployment.Disks;

/// <summary>
/// Noms d'un script VBScript, lus sans le lancer : un nom jamais déclaré arrête le script (<c>Option Explicit</c>), et la seconde de
/// deux fonctions de même nom remplace la première sans un mot.
/// </summary>
internal static partial class VbScriptNames
{
    private static readonly HashSet<string> Known = new(
        [
            // Mots du langage.
            "And", "Array", "ByRef", "ByVal", "Call", "Case", "Class", "Const", "Dim", "Do", "Each", "Else", "ElseIf", "Empty", "End", "Error", "Exit", "Explicit", "False",
            "For", "Function", "GoTo", "If", "In", "Is", "Loop", "Mod", "New", "Next", "Not", "Nothing", "Null", "On", "Option", "Or", "Private", "Public", "ReDim", "Resume",
            "Select", "Set", "Step", "Sub", "Then", "To", "True", "Until", "Wend", "While", "Xor",

            // Fonctions et objets du moteur.
            "Abs", "Asc", "AscW", "CBool", "CDbl", "Chr", "ChrW", "CInt", "CLng", "CreateObject", "CStr", "Err", "Fix", "GetObject", "Hex", "InStr", "InStrRev", "Int",
            "IsArray", "IsEmpty", "IsNull", "IsNumeric", "IsObject", "Join", "LBound", "LCase", "Left", "Len", "LTrim", "Mid", "RegExp", "Replace", "Right", "Round", "RTrim",
            "Space", "Split", "String", "Trim", "UBound", "UCase", "vbCr", "vbCrLf", "vbLf", "vbTab", "WScript",
        ],
        StringComparer.OrdinalIgnoreCase);

    /// <summary>Noms jamais déclarés et fonctions définies deux fois.</summary>
    public static IReadOnlyList<string> Problems(string script)
    {
        var lines = script.ReplaceLineEndings("\n").Split('\n').Select(l => Texts().Replace(l, "\"\"")).Select(l => l.Split('\'')[0]).ToList();
        var declared = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var routines = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var problems = new List<string>();
        foreach (var line in lines)
        {
            if (Routine().Match(line) is { Success: true } routine)
            {
                var name = routine.Groups["name"].Value;
                if (!routine.Groups["member"].Success && !routines.Add(name))
                {
                    problems.Add(name + " défini deux fois");
                }

                declared.Add(name);
                declared.UnionWith(Names(routine.Groups["parameters"].Value));
            }
            else if (Declaration().Match(line) is { Success: true } declaration)
            {
                declared.UnionWith(Names(declaration.Groups["names"].Value.Split('=')[0]));
            }
        }

        var unknown = lines
            .SelectMany((l, i) => Word().Matches(l).Select(m => (Name: m.Value, Line: i + 1)))
            .Where(w => !declared.Contains(w.Name) && !Known.Contains(w.Name))
            .GroupBy(w => w.Name, StringComparer.OrdinalIgnoreCase);
        return [.. problems, .. unknown.Select(g => $"{g.Key} jamais déclaré (ligne {g.First().Line})")];
    }

    private static IEnumerable<string> Names(string text) => Word().Matches(text).Select(m => m.Value);

    [GeneratedRegex("\"(?:[^\"]|\"\")*\"")]
    private static partial Regex Texts();

    [GeneratedRegex(@"^(?<member>\s+)?(?:Public\s+|Private\s+)?(?:Function|Sub)\s+(?<name>\w+)\s*(?:\((?<parameters>[^)]*)\))?", RegexOptions.IgnoreCase)]
    private static partial Regex Routine();

    [GeneratedRegex(@"(?:^|:)\s*(?:Dim|Const|Class|Public|Private)\s+(?<names>[^:]+)", RegexOptions.IgnoreCase)]
    private static partial Regex Declaration();

    /// <summary>Nom qui n'est ni un membre (<c>x.Name</c>), ni un nombre, ni la suite de <c>&amp;H</c>.</summary>
    [GeneratedRegex(@"(?<![\w.&])[A-Za-z]\w*")]
    private static partial Regex Word();
}
