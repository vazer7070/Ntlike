using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Ntlike.Core.Linux.Hosts;

namespace Ntlike.Core.Linux.Install;

/// <summary>Lignes d'un preseed : « d-i question type valeur », une seule espace avant la valeur.</summary>
/// <param name="asked">Écrans et questions gardés.</param>
/// <param name="extra">Lignes de l'utilisateur, écrites à la fin par <see cref="Extra"/>.</param>
internal sealed class PreseedText(IReadOnlyList<string> asked, string? extra)
{
    private readonly StringBuilder _text = new();

    private readonly List<string> _extra = [.. (extra ?? string.Empty).ReplaceLineEndings("\n").Trim('\n').Split('\n')];

    public void Title(string title) => _text.Append(_text.Length > 0 ? "\n" : string.Empty).Append("# ").Append(title).Append('\n');

    /// <param name="question">Question, avec sa barre oblique.</param>
    /// <param name="type"><c>string</c>, <c>boolean</c>, <c>select</c>, <c>multiselect</c>, <c>password</c>, <c>note</c>.</param>
    /// <param name="value">Valeur, sur une ligne.</param>
    /// <param name="owner">Paquet à qui la question appartient.</param>
    public void Line(string question, string type, string? value, string owner = "d-i")
    {
        var text = (value ?? string.Empty).ReplaceLineEndings(" ");
        _text.Append(owner).Append(' ').Append(question).Append(' ').Append(type);
        if (text.Length > 0)
        {
            _text.Append(' ').Append(text);
        }

        _text.Append('\n');
        if (asked.Any(a => question == a || (!a.Contains('/', StringComparison.Ordinal) && Areas.TryGetValue(a, out var starts) && starts.Any(s => question.StartsWith(s, StringComparison.Ordinal)))))
        {
            // La réponse reste proposée, et la question est posée.
            _text.Append(owner).Append(' ').Append(question).Append(" seen false\n");
        }
    }

    public void Line(string question, bool value) => Line(question, "boolean", value ? "true" : "false");

    public void Line(string question, int value) => Line(question, "string", value.ToString(CultureInfo.InvariantCulture));

    /// <summary>
    /// Commandes d'une question. Celles que l'utilisateur y met aussi dans ses lignes les suivent : une seconde réponse remplacerait la première.
    /// </summary>
    /// <param name="question">Question, avec sa barre oblique.</param>
    /// <param name="commands">Commandes ; <see cref="Command"/> pour celles de l'utilisateur.</param>
    /// <param name="owner">Paquet à qui la question appartient.</param>
    public void Commands(string question, IReadOnlyList<string> commands, string owner = "d-i")
    {
        if (commands.Count > 0)
        {
            Line(question, "string", string.Join("; ", commands.Concat(Take(question).Select(Command))) + "; true", owner);
        }
    }

    /// <summary>
    /// Commande de l'utilisateur, à réunir à d'autres sur une ligne : un commentaire, une fin en « &amp; » ou un saut de ligne n'emporte pas les suivantes.
    /// </summary>
    internal static string Command(string command)
    {
        var text = command.ReplaceLineEndings("\n").Trim();
        if (text.Contains('\n', StringComparison.Ordinal))
        {
            return $"eval \"$(printf {LinuxShell.Quote(text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "%%", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal))})\"";
        }

        return text.Contains('#', StringComparison.Ordinal) || text.EndsWith('&') || text.EndsWith(';') || text.EndsWith('\\') ? "eval " + LinuxShell.Quote(text) : text;
    }

    public void Extra()
    {
        if (_extra.Any(l => !string.IsNullOrWhiteSpace(l)))
        {
            Title("Lignes ajoutées");
            _text.AppendJoin('\n', _extra).Append('\n');
        }
    }

    /// <summary>Retire des lignes de l'utilisateur les commandes d'une question, et les rend.</summary>
    private List<string> Take(string question)
    {
        var found = new List<string>();
        for (var i = 0; i < _extra.Count; i++)
        {
            var (line, count) = (_extra[i], 1);
            while (line.EndsWith('\\') && i + count < _extra.Count)
            {
                line = line[..^1].TrimEnd() + " " + _extra[i + count++].TrimStart();
            }

            if (Regex.Match(line, $@"^\s*[^\s#]\S*\s+{Regex.Escape(question)}\s+string\s+(\S.*)$", RegexOptions.CultureInvariant) is { Success: true } match)
            {
                found.Add(match.Groups[1].Value);
                _extra.RemoveRange(i--, count);
            }
            else
            {
                i += count - 1;
            }
        }

        return found;
    }

    public override string ToString() => _text.ToString();

    /// <summary>Questions de chaque écran que <see cref="LinuxInstallOptions.Questions"/> peut garder.</summary>
    internal static IReadOnlyDictionary<string, string[]> Areas { get; } = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["locale"] = ["debian-installer/language", "debian-installer/country", "debian-installer/locale", "localechooser/"],
        ["keyboard"] = ["keyboard-configuration/"],
        ["timezone"] = ["time/zone", "clock-setup/"],
        ["network"] = ["netcfg/"],
        ["mirror"] = ["mirror/", "apt-setup/"],
        ["identity"] = ["passwd/"],
        ["storage"] = ["partman/confirm", "partman/choose_partition", "partman-auto/", "partman-partitioning/"],
        ["packages"] = ["tasksel/", "pkgsel/"],
        ["bootloader"] = ["grub-installer/"],
    };
}
