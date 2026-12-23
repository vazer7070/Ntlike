using System.Text;
using System.Text.RegularExpressions;

namespace Ntlike.Core.Linux.Packages;

/// <summary>
/// Choix de paquets écrit dans un preset : nom exact, motif (<c>libreoffice-*</c>, <c>gcc-[0-9]*</c>), section (<c>section:games</c>) ou groupe d'une seule
/// langue (<c>hunspell-{l}</c>). Un <c>!</c> devant sort du choix ce que les lignes précédentes y ont mis.
/// </summary>
/// <remarks>Mêmes règles que <c>Templates/Linux/common/packages-effect.sh</c>, qui les applique dans l'image.</remarks>
public sealed class LinuxPackagePattern
{
    private const string SectionPrefix = "section:";
    private const string AnyLanguage = "{l}";

    /// <summary>Codes de langue à trois lettres des distributions ; tous les codes à deux lettres sont admis.</summary>
    public const string LongLanguages = "ast|ber|bho|ckb|crh|csb|dsb|fil|fur|gez|haw|hne|hsb|kab|kmr|kok|lij|lzh|mag|mai|mni|nan|nds|nso|sat|sco|szl|tig|trv|wae|wal|yue|zgh";

    private readonly Regex? _pattern;
    private readonly Regex? _kept;
    private readonly string _text;

    /// <param name="text">Ligne du preset.</param>
    /// <param name="keptLanguages">Codes des langues gardées (<c>fr</c>, <c>pt_BR</c>) : <c>{l}</c> ne les désigne pas. L'anglais l'est toujours.</param>
    public LinuxPackagePattern(string text, IEnumerable<string>? keptLanguages = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        IsExcluded = text.StartsWith('!');
        _text = IsExcluded ? text[1..] : text;
        IsSection = _text.StartsWith(SectionPrefix, StringComparison.Ordinal);
        _text = IsSection ? _text[SectionPrefix.Length..] : _text;
        if (IsWildcard(_text))
        {
            _pattern = Compile(_text, "[a-z][a-z]|" + LongLanguages);
            _kept = _text.Contains(AnyLanguage, StringComparison.Ordinal) ? Compile(_text, string.Join('|', LanguageCodes(keptLanguages).Select(Regex.Escape))) : null;
        }
    }

    /// <summary>Ligne commencée par <c>!</c>.</summary>
    public bool IsExcluded { get; }

    /// <summary>Désigne une section et non un nom.</summary>
    public bool IsSection { get; }

    /// <summary>Codes des langues gardées, sans pays ni doublon, triés ; <c>en</c> en fait toujours partie.</summary>
    public static IReadOnlyList<string> LanguageCodes(IEnumerable<string>? languages) =>
        [.. (languages ?? []).Append("en").Select(l => l.Split('-', '_', '@', '.')[0].Trim().ToLowerInvariant()).Where(l => l.Length is 2 or 3 && l.All(char.IsAsciiLetter)).Distinct().Order(StringComparer.Ordinal)];

    /// <summary>Vrai si le texte peut désigner plusieurs paquets.</summary>
    public static bool IsWildcard(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.AsSpan().IndexOfAny("*?[") >= 0 || text.Contains(AnyLanguage, StringComparison.Ordinal);
    }

    /// <summary>Vrai si la ligne désigne ce paquet, sans tenir compte de <see cref="IsExcluded"/>.</summary>
    public bool Matches(LinuxPackage package)
    {
        ArgumentNullException.ThrowIfNull(package);
        return Matches(IsSection ? package.Section[(package.Section.LastIndexOf('/') + 1)..] : package.Name);
    }

    /// <summary>Vrai si le motif désigne ce nom.</summary>
    public bool Matches(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return _pattern is null ? string.Equals(name, _text, StringComparison.Ordinal) : _pattern.IsMatch(name) && _kept?.IsMatch(name) != true;
    }

    private static Regex Compile(string text, string languages)
    {
        var expression = new StringBuilder("^");
        for (var i = 0; i < text.Length; i++)
        {
            if (string.CompareOrdinal(text, i, AnyLanguage, 0, AnyLanguage.Length) == 0)
            {
                expression.Append("(?:").Append(languages).Append(")(?:[-_@][A-Za-z0-9]+)?");
                i += AnyLanguage.Length - 1;
            }
            else if (text[i] == '[' && text.IndexOf(']', i + 1) is var end && end > i + 1)
            {
                expression.Append('[').Append(text, i + 1, end - i - 1).Append(']');
                i = end;
            }
            else
            {
                expression.Append(text[i] switch { '*' => ".*", '?' => ".", var c => Regex.Escape(c.ToString()) });
            }
        }

        return new Regex(expression.Append('$').ToString(), RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    }
}
