using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Ntlike.Core.Downloads.Linux;

/// <summary>Fichier lu dans une liste d'éditeur, avant d'être rangé dans une version.</summary>
/// <param name="Version">Version annoncée ; null si la liste n'en parle pas.</param>
/// <param name="Address">Adresse.</param>
internal sealed record ListedFile(string? Version, Uri Address)
{
    public string Name => Uri.UnescapeDataString(Address.Segments[^1]);

    public string? Edition { get; init; }

    public string? Architecture { get; init; }

    public long? Size { get; init; }

    public long? ApproximateSize { get; init; }

    public DateOnly? Date { get; init; }

    public string? Checksum { get; init; }

    public Uri? ChecksumAddress { get; init; }
}

/// <summary>Listes propres à un éditeur. Une entrée incomplète ou étrangère est laissée de côté ; une liste d'un autre format est refusée.</summary>
internal static partial class PublisherLists
{
    /// <summary><c>https://fedoraproject.org/releases.json</c> : tableau de <c>version, arch, link, variant, subvariant, sha256, size</c>.</summary>
    public static IReadOnlyList<ListedFile> Fedora(string json) => ReadJson(json, root =>
        Items(root).Select(e => Address(Text(e, "link")) is { } link
            ? new ListedFile(Text(e, "version"), link)
            {
                Edition = (Text(e, "subvariant") ?? Text(e, "variant"))?.Replace('_', ' '),
                Architecture = Text(e, "arch") is { } arch ? LinuxFileNames.ArchitectureIn(arch) : null,
                Checksum = Hash(Text(e, "sha256")),
                Size = Number(e, "size"),
            }
            : null));

    /// <summary><c>https://archlinux.org/releng/releases/json/</c> : <c>releases[]</c> avec <c>version, available, iso_url, sha256_sum</c>.</summary>
    /// <param name="json">Liste.</param>
    /// <param name="mirror">Serveur auquel se rapporte <c>iso_url</c>.</param>
    public static IReadOnlyList<ListedFile> Arch(string json, Uri mirror) => ReadJson(json, root =>
        Items(root, "releases").Select(e => !IsFalse(e, "available") && Text(e, "iso_url") is { } path && Uri.TryCreate(mirror, path, out var address) && IsSafe(address)
            ? new ListedFile(Text(e, "version"), address)
            {
                Checksum = Hash(Text(e, "sha256_sum")),
                Date = DateOnly.TryParseExact(Text(e, "release_date"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null,
            }
            : null));

    /// <summary>
    /// <c>file-info.json</c> de Manjaro : éditions rangées par nature, chacune avec <c>image</c>, et une variante <c>minimal</c>. Toute propriété
    /// <c>image</c> est lue, où qu'elle soit.
    /// </summary>
    public static IReadOnlyList<ListedFile> Manjaro(string json) => ReadJson(json, root => Walk(root, []));

    /// <summary><c>https://api.pop-os.org/builds/&lt;version&gt;/&lt;canal&gt;</c> : <c>version, url, size, sha_sum</c>.</summary>
    public static IReadOnlyList<ListedFile> PopOs(string json) => ReadJson(json, e =>
        [Address(Text(e, "url")) is { } url ? new ListedFile(Text(e, "version"), url) { Checksum = Hash(Text(e, "sha_sum")), Size = Number(e, "size") } : null]);

    /// <summary>Page d'une version de NixOS : tableau « File name | Size | SHA-256 hash », daté dans « Released on ».</summary>
    public static IReadOnlyList<ListedFile> NixOs(string html, Uri page)
    {
        DateOnly? date = ReleasedOn().Match(html) is { Success: true } released
            && DateOnly.TryParseExact(released.Groups["date"].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null;
        return NixRow().Matches(html)
            .Where(r => Uri.TryCreate(page, WebUtility.HtmlDecode(r.Groups["address"].Value), out var address) && IsSafe(address) && address.Host == page.Host)
            .Select(r => new ListedFile(null, new Uri(page, WebUtility.HtmlDecode(r.Groups["address"].Value)))
            {
                Date = date,
                Size = long.Parse(r.Groups["size"].Value, CultureInfo.InvariantCulture),
                Checksum = r.Groups["hash"].Value,
            })
            .ToList();
    }

    /// <summary><c>latest-releases.yaml</c> d'Alpine : une suite d'objets plats, dont <c>file, size, sha256, date</c>.</summary>
    public static IReadOnlyDictionary<string, (string? Checksum, long? Size)> Alpine(string yaml)
    {
        var files = new Dictionary<string, (string?, long?)>(StringComparer.Ordinal);
        var item = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in yaml.Split('\n').Append("-"))
        {
            if (line.TrimEnd() == "-" || line.StartsWith("- ", StringComparison.Ordinal))
            {
                if (item.TryGetValue("file", out var file))
                {
                    files[file] = (Hash(item.GetValueOrDefault("sha256")), long.TryParse(item.GetValueOrDefault("size"), NumberStyles.None, CultureInfo.InvariantCulture, out var size) ? size : null);
                }

                item.Clear();
            }

            // « desc: | » ouvre un bloc dont les lignes, plus en retrait, ne sont pas des propriétés.
            if (YamlProperty().Match(line) is { Success: true } property)
            {
                item[property.Groups["name"].Value] = property.Groups["value"].Value.Trim().Trim('"', '\'');
            }
        }

        return files;
    }

    private static IEnumerable<ListedFile?> Walk(JsonElement element, string[] path)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            yield break;
        }

        foreach (var property in element.EnumerateObject())
        {
            if (property.NameEquals("image") && property.Value.ValueKind == JsonValueKind.String)
            {
                if (Address(property.Value.GetString()) is { } address)
                {
                    yield return new ListedFile(null, address) { Edition = string.Join(' ', path.Skip(1)), ChecksumAddress = new Uri(address.AbsoluteUri + ".sha512") };
                }
            }
            else
            {
                foreach (var file in Walk(property.Value, [.. path, property.Name]))
                {
                    yield return file;
                }
            }
        }
    }

    private static List<ListedFile> ReadJson(string json, Func<JsonElement, IEnumerable<ListedFile?>> read)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return read(document.RootElement).OfType<ListedFile>().ToList();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            throw new DownloadException(DownloadErrorKind.InvalidCatalog, "Liste illisible : son format a changé.", ex);
        }
    }

    private static IEnumerable<JsonElement> Items(JsonElement root, string? property = null) =>
        (property is null ? root : root.GetProperty(property)).EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object);

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) ? value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() is { Length: > 0 } text ? text : null,
            JsonValueKind.Number => value.GetRawText(),
            _ => null,
        }
        : null;

    private static long? Number(JsonElement element, string name) =>
        long.TryParse(Text(element, name), NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0 ? number : null;

    private static bool IsFalse(JsonElement element, string name) => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.False;

    private static string? Hash(string? text) => FileChecksum.AlgorithmOf(text) is null ? null : text!.Trim().ToLowerInvariant();

    private static Uri? Address(string? text) => DownloadHttp.ParseAddress(text) is { } address && IsSafe(address) ? address : null;

    private static bool IsSafe(Uri address) => address.Scheme == Uri.UriSchemeHttps && address.AbsolutePath.Length > 1 && !address.AbsolutePath.EndsWith('/');

    [GeneratedRegex(@"Released on (?<date>\d{4}-\d{2}-\d{2})")]
    private static partial Regex ReleasedOn();

    [GeneratedRegex(
        """<tr><td><a href=['"](?<address>[^'"]+)['"]>[^<]*</a></td><td[^>]*>(?<size>\d{1,15})</td><td>(?:<tt>|<code>)?(?<hash>[0-9a-f]{64})""", RegexOptions.IgnoreCase)]
    private static partial Regex NixRow();

    [GeneratedRegex(@"^(?:- | {0,4})(?<name>[a-z0-9_]+):\s*(?<value>\S.*)$")]
    private static partial Regex YamlProperty();
}
