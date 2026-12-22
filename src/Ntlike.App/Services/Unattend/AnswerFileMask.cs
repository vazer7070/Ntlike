using System.Text.RegularExpressions;
using Ntlike.App.Services;

namespace Ntlike.App.Services.Unattend;

/// <summary>Masque les mots de passe d'un fichier de réponses, y compris masqués en base64, et le contenu d'un blob de jonction.</summary>
public static partial class AnswerFileMask
{
    public static string Apply(string xml)
    {
        ArgumentNullException.ThrowIfNull(xml);
        var text = Value().Replace(xml, m => m.Groups["before"].Value + BuildService.PreviewSecret);
        return Leaf().Replace(text, m => m.Groups["before"].Value + BuildService.PreviewSecret);
    }

    /// <summary><c>&lt;Password&gt;&lt;Value&gt;…&lt;/Value&gt;</c> et variantes (<c>AdministratorPassword</c>…).</summary>
    [GeneratedRegex(@"(?<before><(?:\w+:)?(?<name>\w*Password)\b[^>]*>(?:(?!</(?:\w+:)?\k<name>\b).)*?<(?:\w+:)?Value\b[^>]*>)[^<]+", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex Value();

    /// <summary>Valeur écrite directement dans l'élément.</summary>
    [GeneratedRegex(@"(?<before><(?:\w+:)?(?:\w*Password|AccountData)(?:\s[^>]*)?(?<!/)>)(?!\s*<)[^<]+", RegexOptions.IgnoreCase)]
    private static partial Regex Leaf();
}
