using System.Globalization;
using System.Text;

namespace Ntlike.Core.Linux.Install;

/// <summary>Lignes d'un preseed : « d-i question type valeur », une seule espace avant la valeur.</summary>
internal sealed class PreseedText(IReadOnlyList<string> asked)
{
    private readonly StringBuilder _text = new();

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

    public void Raw(string? lines)
    {
        if (!string.IsNullOrWhiteSpace(lines))
        {
            Title("Lignes ajoutées");
            _text.Append(lines.ReplaceLineEndings("\n").Trim('\n')).Append('\n');
        }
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
