using System.Globalization;
using System.Text.RegularExpressions;
using Ntlike.Core.Imaging;

namespace Ntlike.Core.Downloads.Drivers;

/// <summary>Système d'un pack de pilotes.</summary>
/// <param name="Name">Numéro de Windows (<c>11</c>, <c>10</c>, <c>8.1</c>…) ou de Windows PE.</param>
/// <param name="Version">Version (<c>24H2</c>) ; null si le pack vaut pour toutes.</param>
/// <param name="IsWinPE">Pack de Windows PE, pour les images de démarrage.</param>
/// <param name="Architecture">Architecture.</param>
public sealed partial record DriverPackOs(string Name, string? Version, bool IsWinPE = false, ImageArchitecture Architecture = ImageArchitecture.Amd64)
{
    /// <summary>Plus ancienne version possible, quand le fichier de l'image n'en dit pas une seule ; <see cref="Version"/> est alors la plus récente.</summary>
    internal string? Since { get; init; }

    /// <summary>« Windows 11 24H2 », « Windows PE 11 ».</summary>
    public string Text => (IsWinPE ? "Windows PE " : "Windows ") + Suffix;

    /// <summary>Écriture du preset (<c>11 24H2</c>, <c>PE 11</c>).</summary>
    public string ShortText => (IsWinPE ? "PE " : string.Empty) + Suffix;

    private string Suffix => Name
        + (Version is null ? string.Empty : Since is null ? " " + Version : $" {Since} à {Version}")
        + (Architecture is ImageArchitecture.Amd64 or ImageArchitecture.Unknown ? string.Empty : " " + ImageArchitectures.Tag(Architecture));

    /// <summary>Rang du numéro : 11, 10, 8.1…</summary>
    internal double Rank => double.TryParse(Name, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var rank) ? rank : 0;

    /// <summary>Un pack de cette version va à ce système.</summary>
    internal bool Covers(string? version) => Version is null || version == Version || (Since is not null && VersionRankOf(version) >= VersionRankOf(Since) && VersionRankOf(version) <= VersionRank);

    /// <summary>Rang de la version, en année et mois (<c>1909</c>, <c>24H2</c> → 2410).</summary>
    internal int VersionRank => VersionRankOf(Version);

    /// <summary>
    /// Lit l'écriture d'un constructeur ou d'un preset : <c>Windows 11 64-bit, 24H2</c>, <c>Windows11</c>, <c>win10</c>, <c>WinPE10x64</c>,
    /// <c>11 24H2</c>. Null si elle ne désigne aucun Windows.
    /// </summary>
    /// <param name="text">Texte à lire.</param>
    /// <param name="version">Version donnée à part ; <c>*</c> et vide valent toutes les versions.</param>
    public static DriverPackOs? Parse(string? text, string? version = null)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var architecture = Arm().IsMatch(text) ? ImageArchitecture.Arm64
            : X64().IsMatch(text) ? ImageArchitecture.Amd64
            : X86().IsMatch(text) ? ImageArchitecture.X86
            : ImageArchitecture.Amd64;
        var rest = X86().Replace(X64().Replace(Arm().Replace(text, " "), " "), " ");
        var own = VersionPattern().Match(rest);
        var ltsc = Ltsc().Match(rest);
        var label = Clean(version) ?? (own.Success ? own.Value.ToUpperInvariant() : ltsc.Success ? LtscVersion(ltsc.Groups[1].Value + ltsc.Groups[2].Value) : null);
        rest = VersionPattern().Replace(Ltsc().Replace(rest, " "), " ");
        var isPE = Preinstallation().IsMatch(rest);
        var number = Number().Match(rest);
        if (!number.Success)
        {
            return null;
        }

        var name = number.Value.EndsWith(".0", StringComparison.Ordinal) ? number.Value[..^2] : number.Value;
        return new DriverPackOs(name, label == "2009" ? "20H2" : label, isPE, architecture);
    }

    /// <summary>Système d'une édition ; une édition serveur reçoit les pilotes du Windows client de même génération. Null si le build est inconnu.</summary>
    public static DriverPackOs? From(WimImageInfo image)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (image.Build is not { } build || build < 7600)
        {
            return null;
        }

        var release = (image.IsServer ? WindowsReleases.Find(build, isServer: false) : WindowsReleases.Of(image))
            ?? WindowsReleases.All.Where(r => r.Family != WindowsFamily.Server && r.Build <= build).MaxBy(r => r.Build);
        var name = build switch { < 9200 => "7", < 9600 => "8", < 10240 => "8.1", < 22000 => "10", _ => "11" };
        var versions = release?.Candidates ?? [];
        return new DriverPackOs(name, build < 10240 ? null : versions.Count > 0 ? versions[^1].Label : release?.Label, false, image.Architecture == ImageArchitecture.Unknown ? ImageArchitecture.Amd64 : image.Architecture)
        {
            Since = versions.Count > 0 ? versions[0].Label : null,
        };
    }

    internal static int VersionRankOf(string? version)
    {
        if (version is null || version.Length != 4)
        {
            return 0;
        }

        if (int.TryParse(version, NumberStyles.None, CultureInfo.InvariantCulture, out var month))
        {
            return month;
        }

        return int.TryParse(version.AsSpan(0, 2), NumberStyles.None, CultureInfo.InvariantCulture, out var year) ? (year * 100) + (version[3] == '1' ? 5 : 10) : 0;
    }

    private static string? Clean(string? version)
    {
        var text = version?.Trim();
        return string.IsNullOrEmpty(text) || text == "*" ? null : VersionPattern().Match(text) is { Success: true } match ? match.Value.ToUpperInvariant() : null;
    }

    private static string? LtscVersion(string year) => year switch
    {
        "2016" => "1607",
        "2019" => "1809",
        "2021" => "21H2",
        "2024" => "24H2",
        _ => null,
    };

    [GeneratedRegex(@"arm\s*64", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Arm();

    [GeneratedRegex(@"64[\s-]*bits?|x64|amd64|x86[_-]64", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex X64();

    [GeneratedRegex(@"32[\s-]*bits?|x86|x32", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex X86();

    [GeneratedRegex(@"(?<!\d)(?:\d{2}H[12]|1[5-9](?:0[1-9]|1[0-2])|2004|2009)(?!\d)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VersionPattern();

    [GeneratedRegex(@"LTS[CB]\D{0,3}(20\d\d)|(20\d\d)\s*LTS[CB]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Ltsc();

    [GeneratedRegex(@"win(?:dows)?[\s_-]*pe|preinstall|^\s*pe\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Preinstallation();

    [GeneratedRegex(@"(?<![\d.])(?:11|10|8\.1|8|7|[345])(?:\.[01](?!\d))?(?![\d])", RegexOptions.CultureInvariant)]
    private static partial Regex Number();
}
