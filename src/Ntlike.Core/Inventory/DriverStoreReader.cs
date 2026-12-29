using System.Buffers.Binary;
using System.Globalization;
using System.Text.RegularExpressions;
using Ntlike.Core.Drivers;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory.Hives;
using Ntlike.Core.Registry;

namespace Ntlike.Core.Inventory;

/// <summary>
/// Pilotes d'une image : bases <c>DriverDatabase</c> des ruches SYSTEM et DRIVERS, complétées par les .inf du magasin
/// (<c>DriverStore\FileRepository</c>) qu'elles ne connaissent pas. Windows 11 garde dans SYSTEM les pilotes nécessaires au démarrage
/// (stornvme, storahci, pci, usbxhci) et dans DRIVERS tous les autres ; un Windows plus ancien a tout dans SYSTEM.
/// </summary>
internal sealed partial class DriverStoreReader(ImageFileTree files, ImageHives hives)
{
    private const string Repository = @"Windows\System32\DriverStore\FileRepository";
    private const string PublishedFolder = @"Windows\INF";
    private const string Database = "DriverDatabase";

    public IReadOnlyList<ImageDriverInfo> Read(CancellationToken cancellationToken)
    {
        var drivers = new List<ImageDriverInfo>();
        var folders = (files.FindDirectory(Repository) is { } repository ? files.Enumerate(repository) : [])
            .OfType<DirectoryInfo>()
            .ToDictionary(d => d.Name, StringComparer.OrdinalIgnoreCase);
        var classes = new Dictionary<Guid, string?>();
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var database in Databases())
        {
            var (active, published) = InfFiles(database);
            foreach (var package in database.OpenSubKey("DriverPackages")?.EnumerateSubKeys() ?? [])
            {
                cancellationToken.ThrowIfCancellationRequested();
                folders.Remove(package.Name, out var folder);
                if (known.Add(package.Name))
                {
                    drivers.Add(FromDatabase(package, active, published, classes, folder, cancellationToken));
                }
            }
        }

        if (folders.Count > 0)
        {
            var published = PublishedInfs();
            foreach (var folder in folders.Values)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (FromFolder(folder, published, cancellationToken) is { } driver)
                {
                    drivers.Add(driver);
                }
            }
        }

        return [.. drivers
            .OrderBy(d => d.IsInbox)
            .ThenBy(d => d.InfName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(d => d.PackageFolder, StringComparer.OrdinalIgnoreCase)];
    }

    private List<RegistryHiveKey> Databases() =>
        [.. new[] { OfflineHiveKind.Drivers, OfflineHiveKind.System }.Select(h => hives.TryOpen(h)?.OpenKey(Database)).OfType<RegistryHiveKey>()];

    /// <summary>
    /// Pilotes et identifiants des bases ; null si l'image n'en a pas. Clé <c>DeviceIds</c> : une sous-clé par identifiant (un niveau par <c>\</c>), une
    /// valeur par .inf : comment il nomme l'identifiant (bit 0 : matériel, bit 1 : compatible), le score de fonction, puis la place parmi ses
    /// compatibles, sur deux octets.
    /// </summary>
    public DriverDatabase? ReadDatabase(CancellationToken cancellationToken)
    {
        var roots = Databases().Select(d => d.OpenSubKey("DeviceIds")).OfType<RegistryHiveKey>().ToList();
        if (roots.Count == 0)
        {
            return null;
        }

        var matches = new List<(string, DriverDatabaseMatch)>();
        void Visit(RegistryHiveKey key, string path)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var value in key.GetValues())
            {
                if (value.Name is { Length: > 0 } inf && value.GetData() is [var kind, var score, .. var position])
                {
                    matches.Add((path, new DriverDatabaseMatch(inf, score, (kind & 1) != 0, position is [var low, var high, ..] ? low | (high << 8) : 0)));
                }
            }

            foreach (var child in key.EnumerateSubKeys())
            {
                Visit(child, path.Length == 0 ? child.Name : path + "\\" + child.Name);
            }
        }

        roots.ForEach(ids => Visit(ids, string.Empty));
        var drivers = Read(cancellationToken);
        var version = hives.TryOpen(OfflineHiveKind.Software)?.OpenKey(@"Microsoft\Windows NT\CurrentVersion");
        int? build = int.TryParse(version?.GetString("CurrentBuildNumber"), CultureInfo.InvariantCulture, out var number) ? number : null;
        var isServer = version?.GetString("InstallationType")?.StartsWith("Server", StringComparison.OrdinalIgnoreCase) == true;
        var known = matches.Select(m => m.Item2.InfName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var driver in drivers.Where(d => d is { IsInbox: false, PackageFolder: not null } && !known.Contains(d.PublishedName!)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            matches.AddRange(MatchesOfInf(driver, build, isServer));
        }

        return new DriverDatabase(drivers, matches);
    }

    /// <summary>Identifiants d'un pilote tiers que la base ne donne pas encore : lus dans son .inf, dans le magasin de l'image.</summary>
    private IEnumerable<(string, DriverDatabaseMatch)> MatchesOfInf(ImageDriverInfo driver, int? build, bool isServer)
    {
        if (files.TryRead($@"{Repository}\{driver.PackageFolder}\{driver.InfName}") is not { } content)
        {
            yield break;
        }

        var platform = DriverPlatform.Of(
            driver.Architecture?.ToLowerInvariant() switch { "x86" => ImageArchitecture.X86, "arm64" => ImageArchitecture.Arm64, _ => ImageArchitecture.Amd64 }, build, isServer);
        foreach (var model in InfModels.Read(InfParser.Parse(InfParser.Decode(content)), platform))
        {
            if (model.HardwareId.Length > 0)
            {
                yield return (model.HardwareId, new DriverDatabaseMatch(driver.PublishedName!, model.FeatureScore, true));
            }

            for (var i = 0; i < model.CompatibleIds.Count; i++)
            {
                yield return (model.CompatibleIds[i], new DriverDatabaseMatch(driver.PublishedName!, model.FeatureScore, false, i));
            }
        }
    }

    /// <summary>
    /// Champs de la valeur <c>Version</c> d'un paquet : architecture (décalage 2), classe (8), date (24) et version (32, du plus
    /// faible au plus fort).
    /// </summary>
    internal static (string? Architecture, Guid Class, DateOnly? Date, string? Version) DecodeVersion(ReadOnlySpan<byte> data)
    {
        if (data.Length < 40)
        {
            return default;
        }

        var time = BinaryPrimitives.ReadInt64LittleEndian(data[24..]);
        return (
            BinaryPrimitives.ReadUInt16LittleEndian(data[2..]) switch
            {
                0 => "x86",
                5 => "arm",
                9 => "amd64",
                12 => "arm64",
                _ => null,
            },
            new Guid(data.Slice(8, 16)),
            time > 0 && time <= DateTime.MaxValue.ToFileTimeUtc() ? DateOnly.FromDateTime(DateTime.FromFileTimeUtc(time)) : null,
            string.Create(CultureInfo.InvariantCulture, $"{Part(data, 38)}.{Part(data, 36)}.{Part(data, 34)}.{Part(data, 32)}"));

        static ushort Part(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);
    }

    private ImageDriverInfo FromDatabase(
        RegistryHiveKey package,
        Dictionary<string, string> active,
        Dictionary<string, string> publishedNames,
        Dictionary<Guid, string?> classes,
        DirectoryInfo? folder,
        CancellationToken cancellationToken)
    {
        var name = package.GetString(null);
        var version = DecodeVersion(package.GetValue("Version")?.GetData());
        if (!classes.TryGetValue(version.Class, out var className))
        {
            className = classes[version.Class] = hives.OpenControlSetKey(@"Control\Class\" + version.Class.ToString("B"))?.GetString("Class");
        }

        var published = publishedNames.GetValueOrDefault(package.Name) ?? (name is not null && PublishedName().IsMatch(name) ? name : null);
        var infName = InfNameOf(package.Name) ?? name ?? package.Name;
        return new ImageDriverInfo(infName)
        {
            PublishedName = published,
            PackageFolder = package.Name,
            IsActive = !active.TryGetValue(published ?? infName, out var current) || current.Equals(package.Name, StringComparison.OrdinalIgnoreCase),
            ClassName = className,
            Provider = package.GetString("Provider"),
            Version = version.Version,
            Date = version.Date,
            Architecture = version.Architecture,
            SizeBytes = package.GetNumber("FileSize") is { } size ? (long)size : folder is null ? null : files.Measure(folder, cancellationToken),
        };
    }

    private ImageDriverInfo? FromFolder(DirectoryInfo folder, List<FileInfo> published, CancellationToken cancellationToken)
    {
        var name = InfNameOf(folder.Name);
        var inf = files.Enumerate(folder, "*.inf").OfType<FileInfo>().FirstOrDefault(f => name is null || f.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (inf is null || ImageFileTree.TryRead(inf) is not { } content)
        {
            return null;
        }

        var info = InfDriverInfo.FromDocument(inf.Name, InfParser.Parse(InfParser.Decode(content)));
        return new ImageDriverInfo(inf.Name)
        {
            PublishedName = published.FirstOrDefault(p => p.Length == content.Length && ImageFileTree.TryRead(p).AsSpan().SequenceEqual(content))?.Name,
            PackageFolder = folder.Name,
            ClassName = info.Class,
            Provider = info.Provider,
            Version = info.DriverVersion,
            Date = DateOnly.TryParseExact(info.DriverDate, ["MM/dd/yyyy", "M/d/yyyy", "MM-dd-yyyy", "M-d-yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null,
            Architecture = FolderName().Match(folder.Name) is { Success: true } match ? match.Groups[2].Value.ToLowerInvariant() : null,
            SizeBytes = files.Measure(folder, cancellationToken),
        };
    }

    /// <summary>
    /// Clé <c>DriverInfFiles</c> : paquet retenu pour chaque .inf (<c>Active</c>) et nom publié (<c>oem12.inf</c>) de chaque paquet
    /// tiers (valeur par défaut).
    /// </summary>
    private static (Dictionary<string, string> Active, Dictionary<string, string> Published) InfFiles(RegistryHiveKey database)
    {
        var active = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var published = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var inf in database.OpenSubKey("DriverInfFiles")?.EnumerateSubKeys() ?? [])
        {
            if (inf.GetString("Active") is { Length: > 0 } package)
            {
                active[inf.Name] = package;
            }

            if (PublishedName().IsMatch(inf.Name))
            {
                foreach (var name in inf.GetValue(null)?.AsStrings() ?? [])
                {
                    published[name] = inf.Name;
                }
            }
        }

        return (active, published);
    }

    private List<FileInfo> PublishedInfs() =>
        files.FindDirectory(PublishedFolder) is { } folder
            ? [.. files.Enumerate(folder, "oem*.inf").OfType<FileInfo>().Where(f => PublishedName().IsMatch(f.Name))]
            : [];

    private static string? InfNameOf(string folder) => FolderName().Match(folder) is { Success: true } match ? match.Groups[1].Value : null;

    [GeneratedRegex(@"^(.+\.inf)_([a-z0-9]+)_[a-z0-9_-]+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FolderName();

    [GeneratedRegex(@"^oem[0-9]+\.inf$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PublishedName();
}
