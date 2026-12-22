using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Ntlike.Core.Drivers;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Inventory;

/// <summary>
/// Textes que Windows désigne par une ressource : <c>@%SystemRoot%\System32\x.dll,-100</c> (fichier ou son satellite .mui),
/// <c>$(@…)</c> des tâches planifiées et <c>@x.inf,%clé%;texte</c> des pilotes. Les fichiers ouverts servent à toute la durée de
/// vie de l'objet.
/// </summary>
internal sealed partial class IndirectStringResolver : IDisposable
{
    private const string FallbackLanguage = "en-US";
    private const int MaxOpenFiles = 64;

    private readonly ImageFileTree _files;
    private readonly IReadOnlyList<string> _languages;
    private readonly Dictionary<string, PeStringTable?> _tables = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, InfDocument?> _infs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string?> _resolved = new(StringComparer.OrdinalIgnoreCase);

    public IndirectStringResolver(ImageFileTree files, IReadOnlyList<string> languages)
    {
        _files = files;
        _languages = [.. languages.Append(FallbackLanguage).Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Langues de l'interface de l'image, celle par défaut d'abord (<c>Nls\Language</c>, <c>MUI\UILanguages</c>).</summary>
    public static IReadOnlyList<string> ReadLanguages(ImageHives hives)
    {
        var installed = hives.OpenControlSetKey(@"Control\MUI\UILanguages")?.EnumerateSubKeys().Select(k => k.Name).ToList() ?? [];
        var language = hives.OpenControlSetKey(@"Control\Nls\Language");
        foreach (var value in new[] { "InstallLanguage", "Default" })
        {
            if (int.TryParse(language?.GetString(value), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var lcid) && CultureName(lcid) is { } name)
            {
                installed.RemoveAll(l => l.Equals(name, StringComparison.OrdinalIgnoreCase));
                installed.Insert(0, name);
            }
        }

        return installed;
    }

    /// <summary>Texte désigné ; le texte lui-même s'il ne désigne pas de ressource, null si la ressource est introuvable.</summary>
    public string? Resolve(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var trimmed = text.Trim();
        if (trimmed.Contains("$(@", StringComparison.Ordinal))
        {
            var missing = false;
            var replaced = TaskReference().Replace(trimmed, m =>
            {
                var value = Resolve(m.Groups[1].Value);
                missing |= value is null;
                return value ?? string.Empty;
            });
            return missing ? null : replaced;
        }

        if (!trimmed.StartsWith('@'))
        {
            return trimmed;
        }

        if (!_resolved.TryGetValue(trimmed, out var result))
        {
            result = _resolved[trimmed] = Clean(ResolveReference(trimmed[1..]));
        }

        return result;
    }

    public void Dispose()
    {
        CloseTables();
        _infs.Clear();
    }

    /// <summary>Chemin relatif à l'image d'un fichier désigné par Windows (variables, <c>\SystemRoot</c>, lettre de lecteur) ; null s'il ne peut pas en faire partie.</summary>
    public static string? ToImagePath(string path)
    {
        var text = path.Trim().Trim('"').Replace('/', '\\');
        foreach (var prefix in new[] { @"\??\", @"\\?\" })
        {
            if (text.StartsWith(prefix, StringComparison.Ordinal))
            {
                text = text[prefix.Length..];
            }
        }

        foreach (var (variable, folder) in Folders)
        {
            if (text.StartsWith(variable, StringComparison.OrdinalIgnoreCase))
            {
                text = folder + "\\" + text[variable.Length..].TrimStart('\\');
                break;
            }
        }

        if (text.Length >= 2 && text[1] == ':')
        {
            text = text[2..];
        }

        text = text.Trim('\\');
        return text.Length == 0 || text.Contains('%') || text.Contains(':') || text.Split('\\').Contains("..") ? null : text;
    }

    private static readonly (string Variable, string Folder)[] Folders =
    [
        ("%SystemRoot%", "Windows"),
        ("%windir%", "Windows"),
        (@"\SystemRoot\", "Windows"),
        ("%ProgramFiles%", "Program Files"),
        ("%ProgramW6432%", "Program Files"),
        ("%ProgramFiles(x86)%", "Program Files (x86)"),
        ("%CommonProgramFiles%", @"Program Files\Common Files"),
        ("%CommonProgramFiles(x86)%", @"Program Files (x86)\Common Files"),
        ("%ProgramData%", "ProgramData"),
        ("%ALLUSERSPROFILE%", "ProgramData"),
        ("%SystemDrive%", string.Empty),
    ];

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static string? CultureName(int lcid)
    {
        try
        {
            return CultureInfo.GetCultureInfo(lcid).Name;
        }
        catch (Exception ex) when (ex is CultureNotFoundException or ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private static int Lcid(string language)
    {
        try
        {
            return CultureInfo.GetCultureInfo(language).LCID;
        }
        catch (CultureNotFoundException)
        {
            return 0;
        }
    }

    private string? ResolveReference(string reference)
    {
        var semicolon = reference.IndexOf(';');
        var fallback = semicolon < 0 ? null : reference[(semicolon + 1)..];
        var target = semicolon < 0 ? reference : reference[..semicolon];
        var comma = target.LastIndexOf(',');
        if (comma <= 0)
        {
            return fallback;
        }

        var file = target[..comma].Trim();
        var resource = target[(comma + 1)..].Trim();
        if (resource is ['%', .., '%'] && resource.Length > 2)
        {
            return FindInfString(file, resource[1..^1]) ?? fallback;
        }

        return int.TryParse(resource, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var id) && id < 0
            ? FindString(file, -id) ?? fallback
            : fallback;
    }

    private string? FindString(string file, int id)
    {
        if (ToImagePath(file) is not { } path)
        {
            return null;
        }

        string[] candidates = path.Contains('\\') ? [path] : [@"Windows\System32\" + path, @"Windows\System32\drivers\" + path, @"Windows\" + path];
        foreach (var candidate in candidates)
        {
            var folder = WinPath.GetDirectoryName(candidate);
            var name = WinPath.GetFileName(candidate);
            foreach (var language in _languages)
            {
                if (Table($@"{folder}\{language}\{name}.mui", language)?.Find(id) is { } localized)
                {
                    return localized;
                }
            }

            if (Table(candidate, _languages[0])?.Find(id) is { } text)
            {
                return text;
            }
        }

        return null;
    }

    private PeStringTable? Table(string path, string language)
    {
        if (_tables.TryGetValue(path, out var table))
        {
            return table;
        }

        if (_tables.Values.Count(t => t is not null) >= MaxOpenFiles)
        {
            CloseTables();
        }

        return _tables[path] = _files.FindFile(path) is { } file ? PeStringTable.TryOpen(file.FullName, Lcid(language)) : null;
    }

    private void CloseTables()
    {
        foreach (var table in _tables.Values)
        {
            table?.Dispose();
        }

        _tables.Clear();
    }

    /// <summary>Chaîne d'un INF : fichiers de langue du magasin de pilotes (<c>.inf_loc</c>), puis l'INF lui-même.</summary>
    private string? FindInfString(string inf, string key)
    {
        var name = WinPath.GetFileName(inf);
        foreach (var language in _languages)
        {
            if (Lookup($@"Windows\System32\DriverStore\{language}\{name}_loc", language) is { } localized)
            {
                return localized;
            }
        }

        return Lookup(@"Windows\INF\" + name, _languages[0]);

        string? Lookup(string path, string language)
        {
            if (!_infs.TryGetValue(path, out var document))
            {
                document = _infs[path] = _files.TryRead(path) is { Length: > 0 } content ? InfParser.Parse(InfParser.Decode(content)) : null;
            }

            return document is null
                ? null
                : new[] { $"Strings.{Lcid(language):X4}", "Strings" }
                    .Select(section => document.GetSection(section).FirstOrDefault(l => string.Equals(l.Key, key, StringComparison.OrdinalIgnoreCase)))
                    .Where(line => line is { Values.Count: > 0 })
                    .Select(line => string.Join(", ", line!.Values))
                    .FirstOrDefault(value => value.Length > 0);
        }
    }

    [GeneratedRegex(@"\$\((@.+?,\s*-?[^,)]+)\)", RegexOptions.CultureInvariant)]
    private static partial Regex TaskReference();
}
