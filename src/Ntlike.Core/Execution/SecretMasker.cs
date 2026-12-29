using System.Text.RegularExpressions;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Execution;

/// <summary>
/// Masque les secrets dans un texte destiné au journal, à l'observateur ou à l'aperçu : valeurs connues (secrets résolus)
/// et détection des formes usuelles (<c>/password:…</c>, <c>-Token …</c>, <c>password=…</c>,
/// <c>ConvertTo-SecureString '…'</c>).
/// </summary>
/// <remarks>
/// La détection automatique ne reconnaît pas un mot de passe passé en argument positionnel (ex. <c>net use … motdepasse</c>) :
/// les modules ne doivent jamais placer un secret dans une ligne de commande (utiliser un fichier
/// <see cref="Planning.WriteTextFileAction.Sensitive"/>).
/// </remarks>
public sealed partial class SecretMasker
{
    /// <summary>Texte de remplacement d'un secret.</summary>
    public const string Mask = "********";

    private const string SensitiveWords = "password|passwd|passphrase|pwd|secret|token|apikey|api-key|api_key|credential";

    private readonly string[] _knownSecrets;
    private readonly Regex? _localPaths;

    /// <param name="knownSecrets">Valeurs à masquer partout où elles apparaissent (les valeurs vides sont ignorées).</param>
    public SecretMasker(IEnumerable<string>? knownSecrets = null)
    {
        _knownSecrets = (knownSecrets ?? [])
            .Where(s => !string.IsNullOrEmpty(s))
            .Distinct(StringComparer.Ordinal)
            .OrderByDescending(s => s.Length)
            .ToArray();
    }

    private SecretMasker(string[] knownSecrets, Regex localPaths) => (_knownSecrets, _localPaths) = (knownSecrets, localPaths);

    /// <summary>
    /// Même masqueur, qui écrit aussi les chemins d'un ordinateur Linux comme on les y tape : le moteur les tient au format Windows
    /// (<c>\home\admin\NTLike</c>). Sans effet sur les chemins avec lettre de lecteur et les partages.
    /// </summary>
    /// <param name="folders">Dossiers et fichiers de cet ordinateur ; leur contenu suit.</param>
    public SecretMasker WithLocalPaths(params IEnumerable<string?> folders)
    {
        ArgumentNullException.ThrowIfNull(folders);
        var roots = folders
            .Where(f => !string.IsNullOrWhiteSpace(f) && f.Length > 1 && f[0] is '\\' or '/' && !WinPath.IsUnc(f))
            .Select(f => WinPath.TrimTrailingSeparator(WinPath.Normalize(f!)))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(f => f.Length)
            .ToList();
        var kept = roots.Where((f, i) => !roots.Take(i).Any(r => f.StartsWith(r + WinPath.Separator, StringComparison.Ordinal))).ToList();
        return kept.Count == 0
            ? this
            : new SecretMasker(_knownSecrets, new Regex(
                $@"(?<![\w.~:\\/-])(?:{string.Join('|', kept.OrderByDescending(f => f.Length).Select(Regex.Escape))})(?![\w-])(?:\\[^\\""'«»\r\n\t<>|;]+)*",
                RegexOptions.CultureInvariant));
    }

    /// <summary>Même masqueur, avec les chemins de ce plan.</summary>
    /// <param name="plan">Plan de la construction.</param>
    /// <param name="others">Autres dossiers et fichiers de cet ordinateur.</param>
    public SecretMasker WithLocalPaths(BuildPlan plan, params IEnumerable<string?> others)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return WithLocalPaths(plan.Steps.SelectMany(s => s.Actions.Concat(s.Finally)).SelectMany(a => a switch
        {
            LinuxScriptAction linux => linux.Script.Inputs.Select(i => i.HostPath),
            CopyAction copy => [copy.Source, copy.Destination],
            WriteTextFileAction file => [file.Path],
            _ => Enumerable.Empty<string?>(),
        }).Prepend(plan.Layout.Root).Concat(others));
    }

    /// <summary>Masqueur sans valeur connue (détection automatique seule).</summary>
    public static SecretMasker Default { get; } = new();

    /// <summary>Retourne le texte avec les secrets remplacés par <see cref="Mask"/>.</summary>
    public string Apply(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text ?? string.Empty;
        }

        var result = text;
        foreach (var secret in _knownSecrets)
        {
            result = result.Replace(secret, Mask, StringComparison.Ordinal);
        }

        if (_localPaths is not null)
        {
            result = _localPaths.Replace(result, m => m.Value.Replace(WinPath.Separator, '/'));
        }

        result = OptionValue().Replace(result, m => m.Groups["prefix"].Value + Mask);
        result = KeyValue().Replace(result, m => m.Groups["prefix"].Value + Mask);
        result = SecureStringLiteral().Replace(result, m => m.Groups["prefix"].Value + "'" + Mask + "'");
        return result;
    }

    /// <summary>Le nom (valeur de registre, option, variable) évoque un secret (password, pwd, token, secret…).</summary>
    public static bool IsSensitiveName(string? name) => !string.IsNullOrEmpty(name) && SensitiveName().IsMatch(name);

    /// <summary>
    /// La valeur est à cacher, d'après le nom qui la porte : « PasswordAuthentication no » dit un choix, pas un mot de passe, et une valeur
    /// vide ne révèle rien.
    /// </summary>
    public static bool IsSensitiveValue(string? name, string? value) => IsSensitiveName(name) && !string.IsNullOrWhiteSpace(value) && !PlainWord().IsMatch(value);

    [GeneratedRegex(@"^\s*(?:yes|no|true|false|on|off|enabled?|disabled?|[01])\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PlainWord();

    [GeneratedRegex(SensitiveWords, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SensitiveName();

    /// <summary><c>/Password:valeur</c>, <c>-Token valeur</c>, <c>--api-key=valeur</c>…</summary>
    [GeneratedRegex(
        @"(?<prefix>(?<![\w-])(?:/|--?)[\w.-]*(?:" + SensitiveWords + @")[\w.-]*(?:[:=]\s*|\s+))(?<value>""(?:[^""\\]|\\.)*""|'(?:[^']|'')*'|[^\s""']+)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OptionValue();

    /// <summary><c>password=valeur</c>, <c>"token": "valeur"</c>… ; un code de problème (<c>NTL-SECRET-001 : …</c>) n'est pas un nom.</summary>
    [GeneratedRegex(
        @"(?<prefix>(?<![\w/-])(?!NTL-[A-Z0-9]+-\d+\s*:)[""']?[\w.-]*(?:" + SensitiveWords + @")[\w.-]*[""']?\s*[=:]\s*)(?<value>""[^""]*""|'[^']*'|[^\s;&,""']+)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex KeyValue();

    /// <summary><c>ConvertTo-SecureString 'valeur'</c> ou <c>ConvertTo-SecureString -String "valeur"</c>.</summary>
    [GeneratedRegex(
        @"(?<prefix>ConvertTo-SecureString\s+(?:-String\s+)?)(?<value>'(?:[^']|'')*'|""[^""]*"")",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SecureStringLiteral();
}
