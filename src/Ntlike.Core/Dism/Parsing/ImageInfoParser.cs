using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Ntlike.Core.Imaging;

namespace Ntlike.Core.Dism.Parsing;

/// <summary>
/// Analyse de <c>dism /Get-ImageInfo</c> : résumé (un bloc Index/Name/Description/Size par édition) ou détail
/// (<c>/Index:n</c> : architecture, version, édition, langues, dates...).
/// </summary>
/// <remarks>
/// La build est la 3ᵉ composante de <c>Version</c> (<c>10.0.26100</c> → 26100) ; la révision (UBR) est
/// <c>ServicePack Build</c>. Les tailles et compteurs ne gardent que les chiffres (séparateurs de milliers variables).
/// Les dates suivent les paramètres régionaux de l'hôte : le texte brut est conservé dans
/// <see cref="WimImageInfo.CreatedText"/>/<see cref="WimImageInfo.ModifiedText"/> et la date n'est renseignée que si elle
/// est interprétable (une date ambiguë jour/mois suit l'ordre de <c>dateCulture</c>, sinon l'ordre américain).
/// </remarks>
public static partial class ImageInfoParser
{
    private static readonly string[] DetailKeys =
    [
        "Architecture", "Version", "Edition", "Installation", "ProductType", "Languages", "ServicePack Build", "WIM Bootable", "System Root",
    ];

    /// <summary>Toutes les éditions décrites par la sortie (ordre d'affichage). Les blocs sans index valide sont ignorés.</summary>
    /// <param name="text">Sortie de <c>dism /English /Get-ImageInfo</c>.</param>
    /// <param name="dateCulture">Culture de l'hôte qui a produit la sortie (ordre jour/mois des dates ambiguës), ou null.</param>
    public static IReadOnlyList<WimImageInfo> Parse(string? text, CultureInfo? dateCulture = null)
    {
        var result = new List<WimImageInfo>();
        foreach (var record in DismRecordReader.Read(text))
        {
            if (FromRecord(record, dateCulture) is { } info)
            {
                result.Add(info);
            }
        }

        return result;
    }

    /// <summary>
    /// Édition d'index donné (sortie de <c>/Get-ImageInfo /Index:n</c>) ; à défaut d'index correspondant, l'unique bloc
    /// de la sortie ; sinon null.
    /// </summary>
    public static WimImageInfo? ParseSingle(string? text, int index, CultureInfo? dateCulture = null)
    {
        var images = Parse(text, dateCulture);
        return images.FirstOrDefault(i => i.Index == index) ?? (images.Count == 1 ? images[0] : null);
    }

    /// <summary>Version complète <c>10.0.26100.1742</c> (Version + ServicePack Build), ou <see cref="WimImageInfo.Version"/> seule.</summary>
    public static string? GetFullVersion(this WimImageInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        if (string.IsNullOrWhiteSpace(info.Version))
        {
            return null;
        }

        var parts = info.Version.Split('.');
        if (parts.Length == 3 && info.ServicePackBuild is { } ubr)
        {
            return info.Version + "." + ubr.ToString(CultureInfo.InvariantCulture);
        }

        return info.Version;
    }

    /// <summary>Convertit un bloc en édition, ou null si l'index est absent ou invalide.</summary>
    public static WimImageInfo? FromRecord(DismRecord record, CultureInfo? dateCulture = null)
    {
        ArgumentNullException.ThrowIfNull(record);
        var index = ParseInt(record.Get("Index"));
        if (index is null or <= 0)
        {
            return null;
        }

        var info = new WimImageInfo
        {
            Index = index.Value,
            Name = record.Get("Name") ?? string.Empty,
            Description = EmptyToNull(record.Get("Description")),
            SizeBytes = ParseLong(record.Get("Size")) ?? 0,
            HasDetails = DetailKeys.Any(record.Contains),
        };

        if (record.Contains("Architecture"))
        {
            info.Architecture = DismStates.ParseArchitecture(record.Get("Architecture"));
        }

        info.WimBoot = DismStates.ParseYesNo(record.GetAny("WIM Bootable", "Bootable"));
        info.Hal = Undefined(record.Get("Hal"));
        info.Version = EmptyToNull(record.Get("Version"));
        info.ServicePackBuild = ParseInt(record.Get("ServicePack Build"));
        info.ServicePackLevel = ParseInt(record.Get("ServicePack Level"));
        ApplyVersion(info);
        info.EditionId = EmptyToNull(record.GetAny("Edition", "Edition ID", "EditionId"));
        info.InstallationType = EmptyToNull(record.GetAny("Installation", "Installation Type", "InstallationType"));
        info.ProductType = EmptyToNull(record.Get("ProductType"));
        info.ProductSuite = EmptyToNull(record.Get("ProductSuite"));
        info.SystemRoot = EmptyToNull(record.Get("System Root"));
        info.DirectoryCount = ParseInt(record.Get("Directories"));
        info.FileCount = ParseInt(record.Get("Files"));
        info.CreatedText = EmptyToNull(record.Get("Created"));
        info.ModifiedText = EmptyToNull(record.Get("Modified"));
        info.Created = ParseDate(info.CreatedText, dateCulture);
        info.Modified = ParseDate(info.ModifiedText, dateCulture);
        ApplyLanguages(info, record.GetValues("Languages"));
        return info;
    }

    /// <summary>
    /// Interprète une date affichée par DISM (<c>9/6/2024 - 3:44:05 AM</c>, <c>06/09/2024 - 15:44:05</c>,
    /// <c>2024-09-06 15:44:05</c>...). Retourne null si le texte n'est pas interprétable.
    /// </summary>
    public static DateTime? ParseDate(string? text, CultureInfo? culture = null)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var value = DismOutput.CollapseSpaces(text);
        value = DateTimeSeparatorRegex().Replace(value, " ");

        var yearFirst = YearFirstRegex().Match(value);
        if (yearFirst.Success
            && Build(
                int.Parse(yearFirst.Groups["y"].Value, CultureInfo.InvariantCulture),
                int.Parse(yearFirst.Groups["m"].Value, CultureInfo.InvariantCulture),
                int.Parse(yearFirst.Groups["d"].Value, CultureInfo.InvariantCulture),
                yearFirst.Groups["t"].Value) is { } isoDate)
        {
            return isoDate;
        }

        var numeric = NumericDateRegex().Match(value);
        if (numeric.Success)
        {
            var a = int.Parse(numeric.Groups["a"].Value, CultureInfo.InvariantCulture);
            var b = int.Parse(numeric.Groups["b"].Value, CultureInfo.InvariantCulture);
            var year = int.Parse(numeric.Groups["y"].Value, CultureInfo.InvariantCulture);
            if (year < 100)
            {
                year += 2000;
            }

            bool dayFirst;
            if (a > 12 && b <= 12)
            {
                dayFirst = true;
            }
            else if (b > 12 && a <= 12)
            {
                dayFirst = false;
            }
            else if (a > 12 && b > 12)
            {
                return null;
            }
            else
            {
                dayFirst = culture is not null && IsDayFirst(culture);
            }

            var built = dayFirst
                ? Build(year, b, a, numeric.Groups["t"].Value)
                : Build(year, a, b, numeric.Groups["t"].Value);
            if (built is not null)
            {
                return built;
            }
        }

        const DateTimeStyles styles = DateTimeStyles.AllowWhiteSpaces;
        if (culture is not null && DateTime.TryParse(value, culture, styles, out var local))
        {
            return local;
        }

        return DateTime.TryParse(value, CultureInfo.InvariantCulture, styles, out var invariant) ? invariant : null;
    }

    private static DateTime? Build(int year, int month, int day, string time)
    {
        if (year is < 1601 or > 9999 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month))
        {
            return null;
        }

        var date = new DateTime(year, month, day, 0, 0, 0, DateTimeKind.Unspecified);
        if (string.IsNullOrWhiteSpace(time))
        {
            return date;
        }

        var match = TimeRegex().Match(time.Trim());
        if (!match.Success)
        {
            return null;
        }

        var hour = int.Parse(match.Groups["h"].Value, CultureInfo.InvariantCulture);
        var minute = int.Parse(match.Groups["min"].Value, CultureInfo.InvariantCulture);
        var second = match.Groups["s"].Success ? int.Parse(match.Groups["s"].Value, CultureInfo.InvariantCulture) : 0;
        if (match.Groups["ampm"].Success)
        {
            if (hour is < 1 or > 12)
            {
                return null;
            }

            var pm = match.Groups["ampm"].Value.StartsWith('P') || match.Groups["ampm"].Value.StartsWith('p');
            hour = (hour % 12) + (pm ? 12 : 0);
        }

        if (hour > 23 || minute > 59 || second > 59)
        {
            return null;
        }

        return date.Add(new TimeSpan(hour, minute, second));
    }

    private static bool IsDayFirst(CultureInfo culture)
    {
        var pattern = culture.DateTimeFormat.ShortDatePattern;
        var day = pattern.IndexOf('d', StringComparison.Ordinal);
        var month = pattern.IndexOf('M', StringComparison.Ordinal);
        return day >= 0 && month >= 0 && day < month;
    }

    private static void ApplyVersion(WimImageInfo info)
    {
        if (info.Version is null)
        {
            return;
        }

        var parts = info.Version.Split('.', StringSplitOptions.TrimEntries);
        if (parts.Length >= 3 && int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var build))
        {
            info.Build = build;
        }

        if (parts.Length >= 4 && info.ServicePackBuild is null
            && int.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out var revision))
        {
            info.ServicePackBuild = revision;
        }
    }

    private static void ApplyLanguages(WimImageInfo info, IReadOnlyList<string> values)
    {
        foreach (var item in values.SelectMany(v => v.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)))
        {
            var match = LanguageRegex().Match(item);
            if (!match.Success)
            {
                continue;
            }

            var language = match.Groups["lang"].Value;
            if (!info.Languages.Contains(language, StringComparer.OrdinalIgnoreCase))
            {
                info.Languages.Add(language);
            }

            if (match.Groups["default"].Success && info.DefaultLanguage is null)
            {
                info.DefaultLanguage = language;
            }
        }

        if (info.DefaultLanguage is null && info.Languages.Count == 1)
        {
            info.DefaultLanguage = info.Languages[0];
        }
    }

    private static string? EmptyToNull(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? Undefined(string? value)
    {
        var text = EmptyToNull(value);
        return text is null || string.Equals(text, "<undefined>", StringComparison.OrdinalIgnoreCase) ? null : text;
    }

    /// <summary>Entier composé des seuls chiffres du texte (séparateurs ignorés), ou null.</summary>
    internal static int? ParseInt(string? value)
    {
        var digits = Digits(value);
        return digits.Length is > 0 and <= 9 ? int.Parse(digits, CultureInfo.InvariantCulture) : null;
    }

    /// <summary>Entier long composé des seuls chiffres du texte, ou null.</summary>
    internal static long? ParseLong(string? value)
    {
        var digits = Digits(value);
        return digits.Length is > 0 and <= 18 ? long.Parse(digits, CultureInfo.InvariantCulture) : null;
    }

    private static string Digits(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(value.Length);
        foreach (var c in value)
        {
            if (c is >= '0' and <= '9')
            {
                sb.Append(c);
            }
            else if (char.IsLetter(c) && sb.Length > 0)
            {
                // « 1742 (foo) » ou « 6,653,342,051 bytes » : les lettres terminent le nombre.
                break;
            }
        }

        return sb.ToString();
    }

    [GeneratedRegex(@"\s+-\s+", RegexOptions.CultureInvariant)]
    private static partial Regex DateTimeSeparatorRegex();

    [GeneratedRegex(@"^(?<y>\d{4})[/.\-](?<m>\d{1,2})[/.\-](?<d>\d{1,2})(?:[ T]+(?<t>.+))?$", RegexOptions.CultureInvariant)]
    private static partial Regex YearFirstRegex();

    [GeneratedRegex(@"^(?<a>\d{1,2})[/.\-](?<b>\d{1,2})[/.\-](?<y>\d{4}|\d{2})\.?(?:\s+(?<t>.+))?$", RegexOptions.CultureInvariant)]
    private static partial Regex NumericDateRegex();

    [GeneratedRegex(@"^(?<h>\d{1,2})[:.](?<min>\d{2})(?:[:.](?<s>\d{2}))?(?:\s*(?<ampm>[AaPp]\.?\s?[Mm]\.?))?$", RegexOptions.CultureInvariant)]
    private static partial Regex TimeRegex();

    [GeneratedRegex(@"^(?<lang>[A-Za-z]{2,3}(?:-[A-Za-z0-9]{1,8})*)(?:\s*\((?<default>Default)\))?$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex LanguageRegex();
}
