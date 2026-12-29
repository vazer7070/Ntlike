using System.Text.RegularExpressions;
using Ntlike.Core.Execution;

namespace Ntlike.Core.Import;

internal sealed partial class AnonymousNames
{
    /// <summary>
    /// Masque les mots de passe que des commandes connues prennent sans les nommer. Un export et une comparaison quittent l'ordinateur : ils
    /// en masquent plus que <see cref="SecretMasker"/>, qui sert aux journaux. Une variable (<c>$motDePasse</c>, <c>%MDP%</c>) ou <c>*</c> n'est pas un secret.
    /// </summary>
    internal static string WithoutCommandSecrets(string text)
    {
        foreach (var pattern in (Regex[])[NetUser(), NetUse(), ScheduledTask(), StoredCredential(), SharedKey(), UserAndPassword(), PipedPassword(), HerePassword(), SshPassword(), XmlSecret(), .. Tools])
        {
            text = pattern.Replace(text, m => m.Groups["prefix"].Value + SecretMasker.Mask);
        }

        return HereDocument().Replace(text, m => m.Groups["open"].Value + PasswordLine().Replace(m.Groups["body"].Value, l => l.Groups["prefix"].Value + SecretMasker.Mask));
    }

    /// <summary>Valeur entière, entre guillemets ou non.</summary>
    private const string Value = @"(?<value>""[^""\r\n$%*][^""\r\n]*""|'[^'\r\n$%*][^'\r\n]*'|[^\s""'$%*/&|<>][^\s&|<>]*)";

    /// <summary>Compte suivi de « : », puis le mot de passe.</summary>
    private const string Pair = @"[""']?[^\s:""'$%]+:)(?<value>[^\s""'$%*|:/][^\s""'|]*)";

    /// <summary><c>net user nom motdepasse /add</c></summary>
    [GeneratedRegex(@"(?<prefix>\bnet1?(?:\.exe)?[ \t]+user[ \t]+(?:""[^""\r\n]+""|[^\s""/&|<>]+)[ \t]+)" + Value, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NetUser();

    /// <summary><c>net use Z: \\serveur\partage motdepasse /user:nom</c>, le mot de passe avant ou après les options.</summary>
    [GeneratedRegex(@"(?<prefix>\bnet1?(?:\.exe)?[ \t]+use[ \t][^\r\n&|<>]*?(?:""\\\\[^""\r\n]+""|\\\\[^\s""]+)(?:[ \t]+/[^\s""]+(?:""[^""\r\n]*"")?)*[ \t]+)" + Value, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NetUse();

    [GeneratedRegex(@"(?<prefix>\bschtasks(?:\.exe)?\b[^\r\n]*?\s/rp[ \t]+)" + Value, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ScheduledTask();

    /// <summary><c>cmdkey /pass:motdepasse</c></summary>
    [GeneratedRegex(@"(?<prefix>(?<![\w/])/pass:)" + Value, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex StoredCredential();

    /// <summary><c>psk=clé</c>, <c>wpa_psk = "clé"</c></summary>
    [GeneratedRegex(@"(?<prefix>(?<![A-Za-z0-9])psk[ \t]*=[ \t]*)" + Value, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SharedKey();

    /// <summary><c>curl -u nom:motdepasse</c></summary>
    [GeneratedRegex(@"(?<prefix>\bcurl(?:\.exe)?\b[^\r\n]*?\s(?:-u|-U|--user|--proxy-user)[ \t=]*" + Pair, RegexOptions.CultureInvariant)]
    private static partial Regex UserAndPassword();

    /// <summary><c>echo nom:motdepasse | chpasswd</c></summary>
    [GeneratedRegex(@"(?<prefix>\b(?:echo|printf)[ \t]+(?:-\w+[ \t]+)*" + Pair + @"(?=[""']?[ \t]*\|[^\r\n]*\bchpasswd\b)", RegexOptions.CultureInvariant)]
    private static partial Regex PipedPassword();

    /// <summary><c>chpasswd &lt;&lt;&lt; nom:motdepasse</c></summary>
    [GeneratedRegex(@"(?<prefix>\bchpasswd\b[^\r\n]*<<<[ \t]*" + Pair, RegexOptions.CultureInvariant)]
    private static partial Regex HerePassword();

    [GeneratedRegex(@"(?<open>\bchpasswd\b[^\r\n]*<<-?[ \t]*[""']?(?<end>\w+)[""']?[^\r\n]*\r?\n)(?<body>.*?)(?=^\s*\k<end>\s*$|\z)", RegexOptions.CultureInvariant | RegexOptions.Singleline | RegexOptions.Multiline)]
    private static partial Regex HereDocument();

    [GeneratedRegex(@"(?<prefix>^[ \t]*[^\s:]+:)[^\r\n$*][^\r\n]*", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex PasswordLine();

    [GeneratedRegex(@"(?<prefix>\bsshpass[ \t]+-p[ \t]*)" + Value, RegexOptions.CultureInvariant)]
    private static partial Regex SshPassword();

    /// <summary>Élément secret d'un XML écrit par un script, un profil Wi-Fi par exemple.</summary>
    [GeneratedRegex(@"(?<prefix><(?:\w+:)?(?:\w*Password|AccountData|keyMaterial)>\s*(?:<Value>\s*)?)(?<value>[^<\s$%*][^<]*)(?=</)", RegexOptions.CultureInvariant)]
    private static partial Regex XmlSecret();
}
