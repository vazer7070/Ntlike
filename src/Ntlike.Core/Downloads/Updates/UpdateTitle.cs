using System.Globalization;
using System.Text.RegularExpressions;
using Ntlike.Core.Imaging;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Downloads.Updates;

/// <summary>Ce que le titre d'une mise à jour du catalogue dit d'elle.</summary>
public sealed partial record UpdateTitle
{
    /// <summary>Type de paquet ; null s'il n'est pas de ceux que NTLike propose pour une image.</summary>
    public UpdateKind? Kind { get; private init; }

    /// <summary>Numéro de l'article KB.</summary>
    public int? Kb { get; private init; }

    /// <summary>Build et révision obtenues (<c>26200</c> et <c>7462</c>), si le titre les donne.</summary>
    public int? Build { get; private init; }

    public int? Revision { get; private init; }

    /// <summary>Mois du titre (<c>2025-12</c>).</summary>
    public string? Month { get; private init; }

    public bool IsPreview { get; private init; }

    public ImageArchitecture Architecture { get; private init; } = ImageArchitecture.Unknown;

    public WindowsFamily? Family { get; private init; }

    /// <summary>Versions nommées (<c>24H2</c>, <c>1809</c>, <c>2019</c>) ; vide si le titre n'en donne pas.</summary>
    public IReadOnlyList<string> Versions { get; private init; } = [];

    /// <summary>Titre court en français : type, version .NET, version de Windows.</summary>
    public string Short { get; private init; } = string.Empty;

    /// <summary>Lit un titre ; les produits servent à reconnaître les mises à jour dynamiques de Windows 10.</summary>
    public static UpdateTitle Parse(string title, string? products = null)
    {
        ArgumentNullException.ThrowIfNull(title);
        var (family, system) = FindSystem(title);
        var kind = FindKind(title, products ?? string.Empty);
        var level = Level().Matches(title).LastOrDefault();
        var preview = title.Contains("Preview", StringComparison.OrdinalIgnoreCase);
        var versions = family is { } known ? FindVersions(known, system) : [];
        return new UpdateTitle
        {
            Kind = kind,
            Kb = Article().Match(title) is { Success: true } kb ? Number(kb.Groups[1].Value) : null,
            Build = level is null ? null : Number(level.Groups[1].Value),
            Revision = level is null ? null : Number(level.Groups[2].Value),
            Month = MonthPrefix().Match(title) is { Success: true } month ? month.Value : null,
            IsPreview = preview,
            Architecture = FindArchitecture(title),
            Family = family,
            Versions = versions,
            Short = kind is null ? WithoutMarks(title) : ShortTitle(kind.Value, title, family, versions, preview),
        };
    }

    /// <summary>Vrai si le titre vise cette version et cette architecture.</summary>
    public bool IsFor(WindowsRelease release, ImageArchitecture architecture)
    {
        ArgumentNullException.ThrowIfNull(release);
        if (release.Candidates.Count > 0)
        {
            return release.Candidates.Any(r => IsFor(r, architecture));
        }

        if (Family != release.Family || Architecture != architecture)
        {
            return false;
        }

        // Les premiers titres de Windows 10 et de Windows 11 ne donnent pas de version.
        return Versions.Count == 0
            ? release.Build is 10240 or 22000
            : Versions.Contains(VersionToken(release), StringComparer.OrdinalIgnoreCase) || Versions.Contains(release.Label, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Version telle qu'elle est écrite dans les titres : Windows Server 2025 y est « version 24H2 ».</summary>
    internal static string VersionToken(WindowsRelease release) => release switch
    {
        { Family: WindowsFamily.Server, Build: 26100 } => "24H2",
        { Family: WindowsFamily.Server, Build: 20348 } => "21H2",
        { Family: WindowsFamily.Server, Build: 7601 } => "2008 R2",
        _ => release.Label,
    };

    private static (WindowsFamily? Family, string Text) FindSystem(string title)
    {
        // Le dernier nom compte : « … .NET Framework 4.8 for Windows 10 Version 1809 ».
        return SystemName().Matches(title).LastOrDefault() is { } match
            ? (match.Value.EndsWith("11", StringComparison.Ordinal) ? WindowsFamily.Windows11
                : match.Value.EndsWith("10", StringComparison.Ordinal) ? WindowsFamily.Windows10
                : WindowsFamily.Server, title[match.Index..])
            : (null, string.Empty);
    }

    private static IReadOnlyList<string> FindVersions(WindowsFamily family, string system)
    {
        if (family == WindowsFamily.Server && ServerName().Match(system) is { Success: true } server)
        {
            return [server.Groups[1].Value + (server.Groups[2].Success ? " R2" : string.Empty)];
        }

        return VersionList().Match(system) is { Success: true } list
            ? VersionName().Matches(list.Value).Select(m => m.Value.ToUpperInvariant()).ToList()
            : [];
    }

    private static UpdateKind? FindKind(string title, string products)
    {
        bool Has(string text) => title.Contains(text, StringComparison.OrdinalIgnoreCase);
        if (Has("Hotpatch") || Has("Internet Explorer") || Has("Security Only") || Has("Azure Stack") || Has("Dynamic Cumulative") || Has("Feature Update"))
        {
            return null;
        }

        if (Has("Out of Box Experience") || Has("Out-of-Box Experience") || Has("OOBE"))
        {
            return UpdateKind.Oobe;
        }

        if (Has(".NET"))
        {
            return Has(".NET Framework") && (Has("Cumulative Update") || Has("Rollup")) ? UpdateKind.DotNet : null;
        }

        if (Has("Servicing Stack"))
        {
            return UpdateKind.ServicingStack;
        }

        if (Has("Dynamic Update"))
        {
            return Has("Safe OS") || (!Has("Setup") && products.Contains("Safe OS", StringComparison.OrdinalIgnoreCase))
                ? UpdateKind.SafeOS
                : UpdateKind.SetupDynamicUpdate;
        }

        return Has("Cumulative Update") || Has("Monthly Quality Rollup") || Has("Monthly Rollup") ? UpdateKind.Cumulative : null;
    }

    private static ImageArchitecture FindArchitecture(string title) => ArchitectureName().Matches(title).LastOrDefault()?.Value.ToUpperInvariant() switch
    {
        "X64" or "AMD64" => ImageArchitecture.Amd64,
        "ARM64" => ImageArchitecture.Arm64,
        "X86" => ImageArchitecture.X86,
        _ => ImageArchitecture.Unknown,
    };

    private static string ShortTitle(UpdateKind kind, string title, WindowsFamily? family, IReadOnlyList<string> versions, bool preview)
    {
        var name = kind switch
        {
            UpdateKind.Cumulative => "Cumulative",
            UpdateKind.DotNet => Framework().Match(title) is { Success: true } net ? ".NET " + net.Groups[1].Value.Replace(" and ", " et ", StringComparison.OrdinalIgnoreCase) : ".NET",
            UpdateKind.ServicingStack => "Pile de maintenance",
            UpdateKind.SafeOS => "Safe OS (WinRE)",
            UpdateKind.Oobe => "Premier démarrage (OOBE)",
            _ => "Programme d'installation",
        };
        var system = family switch
        {
            WindowsFamily.Windows11 => "Windows 11",
            WindowsFamily.Windows10 => "Windows 10",
            WindowsFamily.Server => "Windows Server",
            _ => null,
        };
        return name
            + (preview ? " (préversion)" : string.Empty)
            + (system is null ? string.Empty : " – " + system + (versions.Count == 0 ? string.Empty : " " + string.Join(", ", versions.Select(v => ServerLabel(family, v)))));
    }

    private static string ServerLabel(WindowsFamily? family, string version) => family == WindowsFamily.Server
        ? version switch { "24H2" => "2025", "21H2" => "2022", _ => version }
        : version;

    /// <summary>Titre d'origine sans les mentions affichées à part (KB, révision).</summary>
    private static string WithoutMarks(string title) => Marks().Replace(title, string.Empty).Trim();

    private static int? Number(string digits) => int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;

    [GeneratedRegex(@"Windows 1[01](?!\d)|server operating system|Windows Server", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SystemName();

    [GeneratedRegex(@"^Windows Server,?\s+(20\d\d)(\s+R2)?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ServerName();

    [GeneratedRegex(@"\bversions?\s+(?:\d\dH\d|\d{4})(?:(?:\s*,\s*and\s+|\s*,\s*|\s+and\s+)(?:\d\dH\d|\d{4})\b)*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VersionList();

    [GeneratedRegex(@"\d\dH\d|\d{4}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VersionName();

    [GeneratedRegex(@"\b(?:x64|amd64|arm64|x86)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ArchitectureName();

    [GeneratedRegex(@"\bKB\s?(\d{6,8})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Article();

    [GeneratedRegex(@"\((\d{4,5})\.(\d{1,6})\)", RegexOptions.CultureInvariant)]
    private static partial Regex Level();

    [GeneratedRegex(@"^\s*20\d\d-(?:0[1-9]|1[0-2])\b", RegexOptions.CultureInvariant)]
    private static partial Regex MonthPrefix();

    [GeneratedRegex(@"\.NET Framework\s+(\d[\d., and]*?)\s+for\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Framework();

    [GeneratedRegex(@"\s*\((?:KB\s?\d{6,8}|\d{4,5}\.\d{1,6})\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Marks();
}
