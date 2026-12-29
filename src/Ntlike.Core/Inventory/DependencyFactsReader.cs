using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Ntlike.Core.Inventory.Hives;
using Ntlike.Core.Registry;

namespace Ntlike.Core.Inventory;

/// <summary>Lit dans une image les liens entre ses éléments (<see cref="ImageDependencyFacts"/>).</summary>
/// <remarks>
/// Les manifestes de paquets n'ont pas de schéma publié : seuls les éléments reconnus sont retenus, par leur nom local, et un
/// document inattendu donne un paquet sans lien plutôt qu'une erreur.
/// </remarks>
internal sealed partial class DependencyFactsReader(ImageFileTree files, ImageHives hives)
{
    private const string AppsFolder = @"Program Files\WindowsApps";
    private const string SystemAppsFolder = @"Windows\SystemApps";
    private const string PackagesFolder = @"Windows\servicing\Packages";
    private const string AppManifest = "AppxManifest.xml";

    public ImageDependencyFacts Read(IReadOnlyList<ImageServiceInfo> services, IReadOnlyList<ImageTaskInfo> tasks, CancellationToken cancellationToken)
    {
        var apps = new List<ImageAppManifest>();
        var unreadApps = 0;
        foreach (var (parent, isSystem) in new[] { (AppsFolder, false), (SystemAppsFolder, true), (SystemAppsFolder + @"\SxS", true) })
        {
            foreach (var folder in files.FindDirectory(parent) is { } directory ? files.Enumerate(directory).OfType<DirectoryInfo>() : [])
            {
                cancellationToken.ThrowIfCancellationRequested();
                var path = $@"{parent}\{folder.Name}";
                if (files.FindFile($@"{path}\{AppManifest}") is not { } manifest)
                {
                    continue;
                }

                if (ImageFileTree.TryRead(manifest) is { } content && ParseApp(path, isSystem, content) is { } app)
                {
                    apps.Add(app);
                }
                else
                {
                    unreadApps++;
                }
            }
        }

        var packages = new List<ImagePackageManifest>();
        var unread = 0;
        foreach (var file in files.FindDirectory(PackagesFolder) is { } store ? files.Enumerate(store, "*.mum").OfType<FileInfo>() : [])
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ImageFileTree.TryRead(file) is { } content && ParsePackage(Path.GetFileNameWithoutExtension(file.Name), content) is { } package)
            {
                packages.Add(package);
            }
            else
            {
                unread++;
            }
        }

        var classes = hives.TryOpen(OfflineHiveKind.Software)?.OpenKey("Classes");
        return new ImageDependencyFacts
        {
            Services = services,
            Tasks = [.. tasks.Select(t => ReadTask(t, classes)).Where(t => t.Files.Count + t.Services.Count > 0)],
            Apps = apps,
            Packages = packages,
            UnreadPackages = unread,
            UnreadApps = unreadApps,
        };
    }

    /// <summary>Fichiers de l'image cités par une ligne de commande, le programme en premier.</summary>
    internal static IEnumerable<string> FilesOf(string command)
    {
        // Le programme, dont le chemin peut contenir des espaces, puis les bibliothèques passées à rundll32 ou regsvr32.
        var program = ProgramPath().Match(command);
        var rest = program.Success ? command[program.Length..] : command;
        foreach (var path in (program.Success ? [program.Groups[1].Value] : Array.Empty<string>()).Concat(FilePath().Matches(rest).Select(m => m.Value)))
        {
            if (IndirectStringResolver.ToImagePath(path) is { } relative)
            {
                yield return relative.Contains('\\', StringComparison.Ordinal) ? relative : @"Windows\System32\" + relative;
            }
        }
    }

    /// <summary>Manifeste d'un paquet ; null s'il est illisible.</summary>
    internal static ImagePackageManifest? ParsePackage(string identity, byte[] content)
    {
        if (Load(content) is not { } root)
        {
            return null;
        }

        var package = root.Name.LocalName == "package" ? root : root.Elements().FirstOrDefault(e => e.Name.LocalName == "package");
        if (package is null)
        {
            return new ImagePackageManifest(identity);
        }

        var capabilities = package.Descendants().Where(e => e.Name.LocalName == "capabilityIdentity").ToLookup(e => e.Ancestors().Any(a => a.Name.LocalName == "dependency"), CapabilityName);
        return new ImagePackageManifest(identity)
        {
            Parents = [.. Children(package, "parent").SelectMany(p => Children(p, "assemblyIdentity")).Select(PackageName).Distinct(StringComparer.OrdinalIgnoreCase)],
            Children = [.. Children(package, "update").SelectMany(u => Children(u, "package")).SelectMany(p => Children(p, "assemblyIdentity")).Select(PackageName).Distinct(StringComparer.OrdinalIgnoreCase)],
            Capabilities = [.. capabilities[false].Distinct(StringComparer.OrdinalIgnoreCase)],
            RequiredCapabilities = [.. capabilities[true].Distinct(StringComparer.OrdinalIgnoreCase)],
            Features =
            [
                .. Children(package, "update")
                    .Where(u => u.Attribute("name") is not null && u.Descendants().Any(e => e.Name.LocalName == "selectable"))
                    .Select(u => ((string)u.Attribute("name")!, FeatureParents(u))),
            ],
            SizeBytes = package.Descendants().Where(e => e.Name.LocalName == "packageExtended")
                .Select(e => long.TryParse((string?)e.Attribute("packageSize"), NumberStyles.None, CultureInfo.InvariantCulture, out var size) ? size : (long?)null)
                .FirstOrDefault(s => s > 0),
        };
    }

    /// <summary>Manifeste d'une application ; null s'il est illisible ou n'est pas celui d'une application.</summary>
    internal static ImageAppManifest? ParseApp(string folder, bool isSystem, byte[] content)
    {
        var root = Load(content);
        var identity = Children(root, "Identity").FirstOrDefault();
        if ((string?)identity?.Attribute("Name") is not { Length: > 0 } name)
        {
            return null;
        }

        var properties = Children(root, "Properties").FirstOrDefault();
        return new ImageAppManifest(name, folder)
        {
            Version = ToVersion((string?)identity!.Attribute("Version")),
            Architecture = (string?)identity.Attribute("ProcessorArchitecture"),
            IsFramework = IsTrue(properties, "Framework"),
            IsResource = IsTrue(properties, "ResourcePackage"),
            IsSystem = isSystem,
            Dependencies =
            [
                .. Children(root, "Dependencies").SelectMany(d => d.Elements())
                    .Where(d => d.Name.LocalName is "PackageDependency" or "HostRuntimeDependency" or "MainPackageDependency" && d.Attribute("Name") is not null)
                    .Select(d => ((string)d.Attribute("Name")!, ToVersion((string?)d.Attribute("MinVersion")))),
            ],
        };
    }

    private static ImageTaskProgram ReadTask(ImageTaskInfo task, RegistryHiveKey? classes)
    {
        var found = new List<string>();
        var services = new List<string>();
        foreach (var action in (task.Action ?? string.Empty).Split(" ; "))
        {
            if (!Guid.TryParse(action.Trim(), out var id))
            {
                found.AddRange(FilesOf(action));
                continue;
            }

            var handler = classes?.OpenSubKey($@"CLSID\{id.ToString("B")}");
            var server = handler?.OpenSubKey("InprocServer32")?.GetString(string.Empty) ?? handler?.OpenSubKey("LocalServer32")?.GetString(string.Empty);
            if (server is not null)
            {
                found.AddRange(FilesOf(server));
            }

            if (handler?.GetString("AppID") is { } application && classes?.OpenSubKey($@"AppID\{application}")?.GetString("LocalService") is { Length: > 0 } service)
            {
                services.Add(service);
            }
        }

        return new ImageTaskProgram(task.Path, [.. found.Distinct(StringComparer.OrdinalIgnoreCase)], [.. services.Distinct(StringComparer.OrdinalIgnoreCase)]);
    }

    private static XElement? Load(byte[] content)
    {
        try
        {
            using var reader = XmlReader.Create(new MemoryStream(content), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            return XDocument.Load(reader).Root;
        }
        catch (XmlException)
        {
            return null;
        }
    }

    private static List<string> FeatureParents(XElement update) =>
        update.Descendants().Where(e => e.Name.LocalName == "parent").SelectMany(p => p.Descendants())
            .Where(e => e.Name.LocalName is "update" or "updateName" && e.Attribute("name") is not null)
            .Select(e => (string)e.Attribute("name")!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static string PackageName(XElement identity)
    {
        var language = (string?)identity.Attribute("language");
        return string.Join('~', identity.Attribute("name")?.Value, identity.Attribute("publicKeyToken")?.Value, identity.Attribute("processorArchitecture")?.Value, Neutral(language), identity.Attribute("version")?.Value);
    }

    private static string CapabilityName(XElement identity) =>
        $"{identity.Attribute("name")?.Value}~~~{Neutral((string?)identity.Attribute("language"))}~{identity.Attribute("version")?.Value}";

    private static string Neutral(string? language) => language is null or "*" || language.Equals("neutral", StringComparison.OrdinalIgnoreCase) ? string.Empty : language;

    private static IEnumerable<XElement> Children(XElement? parent, string name) => (parent?.Elements() ?? []).Where(e => e.Name.LocalName == name);

    private static bool IsTrue(XElement? parent, string name) =>
        string.Equals(Children(parent, name).FirstOrDefault()?.Value.Trim(), "true", StringComparison.OrdinalIgnoreCase);

    private static Version? ToVersion(string? text) => Version.TryParse(text, out var version) ? version : null;

    [GeneratedRegex("""^\s*"?([^"]*?\.(?:exe|com|cmd|bat|dll))(?=["\s]|$)"?""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ProgramPath();

    [GeneratedRegex("""[^\s",;=]+\.(?:exe|dll)(?=[\s",;]|$)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FilePath();
}
