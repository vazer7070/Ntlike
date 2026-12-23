using System.Text;

namespace Ntlike.Core.Linux.Install;

/// <summary>Lignes d'un kickstart : « commande --option=valeur », découpées comme par un shell.</summary>
internal sealed class KickstartText
{
    private readonly StringBuilder _text = new();

    public void Title(string title) => _text.Append(_text.Length > 0 ? "\n" : string.Empty).Append("# ").Append(title).Append('\n');

    /// <summary>Commande et ses parties non vides.</summary>
    public void Line(params IEnumerable<string?> parts) => _text.AppendJoin(' ', parts.Where(p => !string.IsNullOrEmpty(p))).Append('\n');

    /// <summary>Section fermée par <c>%end</c>.</summary>
    public void Section(string header, string body)
    {
        _text.Append(_text.Length > 0 ? "\n" : string.Empty).Append('%').Append(header).Append('\n');
        body = body.ReplaceLineEndings("\n").Trim('\n');
        if (body.Length > 0)
        {
            _text.Append(body).Append('\n');
        }

        _text.Append("%end\n");
    }

    public void Raw(string? lines)
    {
        if (!string.IsNullOrWhiteSpace(lines))
        {
            Title("Lignes ajoutées");
            _text.Append(lines.ReplaceLineEndings("\n").Trim('\n')).Append('\n');
        }
    }

    public override string ToString() => _text.ToString();

    /// <summary>« --nom=valeur », ou null sans valeur.</summary>
    public static string? Option(string name, string? value) => string.IsNullOrWhiteSpace(value) ? null : $"--{name}={Quote(value.Trim())}";

    /// <summary>Valeur telle quelle, ou entre guillemets.</summary>
    public static string Quote(string value)
    {
        value = value.ReplaceLineEndings(" ");
        return value.Length > 0 && value.All(c => char.IsAsciiLetterOrDigit(c) || "_-./:@,+=$%^~*".Contains(c, StringComparison.Ordinal))
            ? value
            : "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
    }
}
