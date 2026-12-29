using System.Text.RegularExpressions;

namespace Ntlike.Core.Import;

/// <summary>Mots de passe, clés et jetons que les outils courants prennent dans leurs options.</summary>
internal sealed partial class AnonymousNames
{
    /// <summary>Reste d'une commande, lignes continuées par « ^ », « ` » ou « \ » comprises.</summary>
    private const string Line = @"(?:[^\r\n]|(?<=[\^`\\])\r?\n)*";

    /// <summary>Nom d'une valeur de registre qui contient un mot de passe.</summary>
    private const string SecretName = @"[""']?[^\s""']*(?:password|passwd|passphrase|pwd|secret|token|apikey|credential)";

    /// <summary>Un nombre court (« DisablePasswordReveal » = 1) n'est pas un mot de passe.</summary>
    private const string NotSmall = @"(?![""']?\d{1,2}[""']?(?:\s|$))";

    private static Regex[] Tools { get; } =
    [
        SqlPassword(), GluedPassword(), PuttyPassword(), ZipPassword(), OpenSslKey(), SeparatePassword(), DialPassword(), PipedAnswer(), SecureText(),
        RegistryFile(), RegistryProperty(), ProductProperty(), LicenseSetting(), Authorization(), SignedAddress(), PrivateKeyBlock(),
    ];

    /// <summary><c>sqlcmd -U sa -P motdepasse</c></summary>
    [GeneratedRegex(@"(?<=\b(?i:sqlcmd|osql|isql|bcp|unzip|zip)(?i:\.exe)?\b" + Line + @")(?<prefix>\s-P[ \t]*)" + Value, RegexOptions.CultureInvariant)]
    private static partial Regex SqlPassword();

    /// <summary><c>mysql -umoi -pmotdepasse</c> : séparé, « -p » demande le mot de passe.</summary>
    [GeneratedRegex(@"(?<=\b(?i:mysql\w*|mariadb(?:-\w+)?)(?i:\.exe)?\b" + Line + @")(?<prefix>\s-p)" + Value, RegexOptions.CultureInvariant)]
    private static partial Regex GluedPassword();

    /// <summary><c>plink -pw motdepasse</c></summary>
    [GeneratedRegex(@"(?<=\b(?:plink|pscp|psftp|k?putty|klink|kitty)(?:\.exe)?\b" + Line + @")(?<prefix>\s-pw[ \t]+)" + Value, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PuttyPassword();

    /// <summary><c>7z a -pmotdepasse</c>, <c>rar a -hpmotdepasse</c></summary>
    [GeneratedRegex(@"(?<=\b(?i:7z\w?|7zz|rar|unrar|winrar)(?i:\.exe)?\b" + Line + @")(?<prefix>\s-h?p)" + Value, RegexOptions.CultureInvariant)]
    private static partial Regex ZipPassword();

    /// <summary><c>openssl enc -k motdepasse</c>, <c>-passin pass:motdepasse</c></summary>
    [GeneratedRegex(@"(?<=\bopenssl(?:\.exe)?\b" + Line + @")(?<prefix>\s(?:-k[ \t]+|-pass(?:in|out)?[ \t]+[""']?pass:))" + Value, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OpenSslKey();

    /// <summary><c>psexec -p motdepasse</c>, <c>docker login -p motdepasse</c>, <c>az login -p motdepasse</c></summary>
    [GeneratedRegex(@"(?<=\b(?:psexec(?:64)?(?:\.exe)?\b|(?:docker|podman|buildah|skopeo|helm|oc|az)(?:\.exe|\.cmd)?\b" + Line + @"\slogin\b)" + Line + @")(?<prefix>\s(?:-p|--password)[ \t=]+)" + Value, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SeparatePassword();

    /// <summary><c>rasdial "Connexion" compte motdepasse</c></summary>
    [GeneratedRegex(@"(?<prefix>\brasdial(?:\.exe)?[ \t]+(?:""[^""\r\n]+""|[^\s""/&|<>]+)[ \t]+(?:""[^""\r\n]+""|[^\s""/&|<>]+)[ \t]+)" + Value, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DialPassword();

    /// <summary><c>echo motdepasse | sudo -S …</c>, et les autres programmes qui lisent un mot de passe sur leur entrée.</summary>
    [GeneratedRegex(@"(?<prefix>\b(?:echo|printf|Write-Output)[ \t]+(?:-\w+[ \t]+)*)" + Value + @"(?=[ \t]*\|[^\r\n]*(?:\bsudo\b[^\r\n]*\s-\w*S\b|--password-stdin\b|\bpasswd\b[^\r\n]*\s--stdin\b|\b(?:cryptsetup|kinit)\b))", RegexOptions.CultureInvariant)]
    private static partial Regex PipedAnswer();

    /// <summary><c>ConvertTo-SecureString motdepasse -AsPlainText</c></summary>
    [GeneratedRegex(@"(?<prefix>\bConvertTo-SecureString[ \t]+(?:-(?:AsPlainText|Force|String)[ \t]+)*)(?![-(\[])" + Value, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SecureText();

    /// <summary><c>reg add … /v DefaultPassword /t REG_SZ /d motdepasse</c></summary>
    [GeneratedRegex(@"(?<=\breg(?:\.exe)?[ \t]+add\b(?=" + Line + @"\s/v[ \t]+" + SecretName + ")" + Line + @")(?<prefix>\s/d[ \t]+)" + NotSmall + Value, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RegistryFile();

    /// <summary><c>Set-ItemProperty … -Name DefaultPassword -Value motdepasse</c></summary>
    [GeneratedRegex(@"(?<=\b(?:Set|New)-ItemProperty\b(?=" + Line + @"\s-Name[ \t]+" + SecretName + ")" + Line + @")(?<prefix>\s-Value[ \t]+)(?![(\[])" + NotSmall + Value, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RegistryProperty();

    /// <summary>Propriété d'un programme d'installation : <c>PIDKEY=…</c>, <c>SERIAL=…</c></summary>
    [GeneratedRegex(@"(?<prefix>(?<![\w$-])(?:SERIAL|SERIALNO|SN|LICEN[CS]E|CDKEY|PIDKEY)=)(?![(\[{])" + Value, RegexOptions.CultureInvariant)]
    private static partial Regex ProductProperty();

    /// <summary><c>LICENSEKEY=…</c>, <c>$licenseKey = "…"</c>, <c>/ipk …</c></summary>
    [GeneratedRegex(@"(?<prefix>(?:\w*(?:licen[cs]e|serial|activation|registration|product)_?(?:key|code|number)[""']?[ \t]*[=:]|\bslmgr(?:\.vbs)?\b[^\r\n]*?\s/ipk\s)[ \t]*)(?![(\[{@])" + Value, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LicenseSetting();

    /// <summary><c>Authorization: Basic …</c></summary>
    [GeneratedRegex(@"(?<prefix>\bAuthorization[""']?[ \t]*[:=][ \t]*[""']?(?:Basic|Bearer|Digest|Negotiate|Token)[ \t]+)(?<value>[^\s""'$%*][^\s""']*)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Authorization();

    /// <summary>Signature d'une adresse Azure (<c>…&amp;sig=…</c>), qui commence souvent par « %2B ».</summary>
    [GeneratedRegex(@"(?<prefix>[?&]sig=)(?!%[A-Za-z_]\w*%(?:[""'\s&]|$))(?<value>[^\s""'&$<>]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SignedAddress();

    [GeneratedRegex(@"(?<prefix>-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY(?: BLOCK)?-----)(?<value>.+?)(?=-----END |\z)", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex PrivateKeyBlock();
}
