using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;
using Ntlike.Core.Languages.Sources;
using Ntlike.Core.Linux.Images.FileSystems;
using Ntlike.Core.Planning;
using Ntlike.Core.SecureBoot.Sources;
using Ntlike.Core.Updates;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Compose;

/// <summary>
/// Éditions et mises à jour d'une image Windows (ISO, dossier de support, .wim, .esd, .swm), lues sans DISM, sans la monter et sans droits
/// d'administrateur. Le contenu n'est pas fiable : tout ce qui est lu est contrôlé.
/// </summary>
public static class WindowsImageReader
{
    private const int HeaderSize = 208;
    private const int XmlResource = 72;
    private const int MaxXmlSize = 16 * 1024 * 1024;
    private const int MaxHiveSize = 1 << 30;
    private const string SoftwareHive = "Windows/System32/config/SOFTWARE";
    private const string Manifests = "Windows/servicing/Packages/";
    private const string RecoveryImage = "Windows/System32/Recovery/Winre.wim";

    private static readonly string[] InstallFiles = ["install.wim", "install.esd", "install.swm"];

    /// <summary>Éditions, avec leur version, leur architecture et leurs langues.</summary>
    /// <exception cref="InvalidDataException">Le fichier n'est pas une image Windows, ou il est abîmé.</exception>
    /// <exception cref="IOException">Image absente ou illisible.</exception>
    public static IReadOnlyList<WimImageInfo> ReadEditions(string path)
    {
        using var image = Open(path);
        try
        {
            return Editions(image.Source);
        }
        catch (Exception ex) when (ex is EndOfStreamException or XmlException or OverflowException or FormatException)
        {
            throw new InvalidDataException("Image Windows abîmée.", ex);
        }
    }

    /// <summary>
    /// Mises à jour installées dans une édition et dans son WinRE, d'après leurs magasins de composants. Null si le format ne peut pas être lu
    /// ainsi : .esd (compression solide), .swm.
    /// </summary>
    /// <param name="path">Image.</param>
    /// <param name="index">Édition.</param>
    /// <param name="folder">Dossier de travail, supprimé à la fin.</param>
    /// <param name="inventory">Lecture des ruches.</param>
    /// <param name="cancellationToken">Annulation.</param>
    /// <exception cref="InvalidDataException">Image abîmée.</exception>
    /// <exception cref="IOException">Image absente ou illisible.</exception>
    public static async Task<SourceUpdates?> ReadUpdatesAsync(string path, int index, string folder, IImageInventory inventory, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        ArgumentNullException.ThrowIfNull(inventory);
        using var file = Open(path);
        try
        {
            var image = new WimImage(file.Source);
            var edition = Path.Combine(folder, "edition");
            var recovery = Path.Combine(folder, "winre");
            var found = await Task.Run(() => Extract(image, index, edition, cancellationToken), cancellationToken).ConfigureAwait(false);
            var installed = await ImageUpdates.ReadAsync($"install.wim #{index}", edition, inventory, cancellationToken).ConfigureAwait(false);
            ImageUpdates? repair = null;
            if (found is not null)
            {
                await Task.Run(() => Extract(new WimImage(image.Open(found)), 1, recovery, cancellationToken), cancellationToken).ConfigureAwait(false);
                repair = await ImageUpdates.ReadAsync("WinRE", recovery, inventory, cancellationToken).ConfigureAwait(false);
            }

            return new SourceUpdates(installed, repair, null);
        }
        catch (NotSupportedException)
        {
            return null;
        }
        catch (Exception ex) when (ex is EndOfStreamException or ArgumentOutOfRangeException or IndexOutOfRangeException)
        {
            throw new InvalidDataException("Image Windows abîmée.", ex);
        }
        finally
        {
            FileTree.Delete(folder);
        }
    }

    /// <summary>Copie la ruche SOFTWARE et les manifestes des mises à jour : de quoi lire le magasin de composants.</summary>
    /// <returns>WinRE, si l'édition en a un.</returns>
    private static WimFile? Extract(WimImage image, int index, string folder, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(folder);
        WimFile? recovery = null;
        foreach (var file in image.Files(index, IsUseful))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (file.Path.Equals(RecoveryImage, StringComparison.OrdinalIgnoreCase))
            {
                recovery = file;
            }
            else if (file.Path.Equals(SoftwareHive, StringComparison.OrdinalIgnoreCase))
            {
                Copy(image, file, Path.Combine(folder, "Windows", "System32", "config", "SOFTWARE"));
            }
            else if (file.Path.StartsWith(Manifests, StringComparison.OrdinalIgnoreCase) && file.Path.EndsWith(".mum", StringComparison.OrdinalIgnoreCase)
                && file.Path[Manifests.Length..^4] is var identity && SafeName(identity) && CbsIdentity.TryParse(identity) is { IsUpdate: true })
            {
                Copy(image, file, Path.Combine(folder, "Windows", "servicing", "Packages", identity + ".mum"));
            }
        }

        return recovery;

        static bool IsUseful(string directory) => new[] { SoftwareHive, Manifests, RecoveryImage }.Any(p => p.StartsWith(directory.TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase));

        // Le nom vient de l'image : il ne sort pas du dossier.
        static bool SafeName(string name) => name.Length is > 0 and < 240 && !name.Contains("..", StringComparison.Ordinal) && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '~' or '.' or '_' or '-');
    }

    private static void Copy(WimImage image, WimFile file, string destination)
    {
        if (file.Size > MaxHiveSize)
        {
            throw new InvalidDataException("Image Windows abîmée.");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        using var output = File.Create(destination);
        using var input = image.Open(file).OpenRead();
        input.CopyTo(output);
    }

    private static List<WimImageInfo> Editions(ImageSource source)
    {
        var header = source.Length >= HeaderSize ? source.Read(0, HeaderSize) : [];
        if (!header.AsSpan().StartsWith("MSWIM\0\0\0"u8))
        {
            throw new InvalidDataException("Ce fichier n'est pas une image Windows.");
        }

        // Ressource XML : taille sur 7 octets, 1 octet d'indicateurs, puis position sur 8 octets ; jamais compressée.
        var size = BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(XmlResource)) & 0x00FF_FFFF_FFFF_FFFF;
        var offset = BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(XmlResource + 8));
        if (size is <= 0 or > MaxXmlSize)
        {
            throw new InvalidDataException("Image Windows sans description de ses éditions.");
        }

        var text = Encoding.Unicode.GetString(source.Read(offset, (int)size)).TrimStart('\uFEFF').TrimEnd('\0');
        using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        return [.. XDocument.Load(reader).Root!.Elements("IMAGE").Select(Edition).Where(i => i.Index > 0).OrderBy(i => i.Index)];
    }

    private static WimImageInfo Edition(XElement image)
    {
        var windows = image.Element("WINDOWS");
        var version = windows?.Element("VERSION");
        int? build = Number(version?.Element("BUILD"));
        return new WimImageInfo
        {
            Index = Number(image.Attribute("INDEX")?.Value) ?? 0,
            Name = Text(image, "NAME") ?? Text(image, "DISPLAYNAME") ?? string.Empty,
            Description = Text(image, "DESCRIPTION") ?? Text(image, "DISPLAYDESCRIPTION"),
            SizeBytes = long.TryParse(Text(image, "TOTALBYTES"), NumberStyles.None, CultureInfo.InvariantCulture, out var bytes) ? bytes : 0,
            Architecture = Number(windows?.Element("ARCH")) switch
            {
                0 => ImageArchitecture.X86,
                9 => ImageArchitecture.Amd64,
                12 => ImageArchitecture.Arm64,
                _ => ImageArchitecture.Unknown,
            },
            Version = build is null ? null : string.Create(CultureInfo.InvariantCulture, $"{Number(version?.Element("MAJOR"))}.{Number(version?.Element("MINOR"))}.{build}"),
            Build = build,
            ServicePackBuild = Number(version?.Element("SPBUILD")),
            ServicePackLevel = Number(version?.Element("SPLEVEL")),
            EditionId = Text(windows, "EDITIONID"),
            InstallationType = Text(windows, "INSTALLATIONTYPE"),
            ProductType = Text(windows, "PRODUCTTYPE"),
            ProductSuite = Text(windows, "PRODUCTSUITE"),
            SystemRoot = Text(windows, "SYSTEMROOT"),
            Hal = Text(windows, "HAL"),
            Languages = [.. windows?.Element("LANGUAGES")?.Elements("LANGUAGE").Select(l => l.Value.Trim()).Where(l => l.Length > 0) ?? []],
            DefaultLanguage = Text(windows?.Element("LANGUAGES"), "DEFAULT"),
            Created = Date(image.Element("CREATIONTIME")),
            Modified = Date(image.Element("LASTMODIFICATIONTIME")),
            DirectoryCount = Number(image.Element("DIRCOUNT")),
            FileCount = Number(image.Element("FILECOUNT")),
            HasDetails = build is not null,
        };
    }

    private static string? Text(XElement? parent, string name) => parent?.Element(name)?.Value.Trim() is { Length: > 0 } text ? text : null;

    private static int? Number(XElement? element) => Number(element?.Value);

    private static int? Number(string? text) => int.TryParse(text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : null;

    /// <summary>Date en deux moitiés hexadécimales (<c>0x01DB…</c>).</summary>
    private static DateTime? Date(XElement? element)
    {
        if (Part("HIGHPART") is not { } high || Part("LOWPART") is not { } low)
        {
            return null;
        }

        var ticks = ((long)high << 32) | low;
        return ticks > 0 && ticks < DateTime.MaxValue.Ticks - DateTime.FromFileTimeUtc(0).Ticks ? DateTime.FromFileTimeUtc(ticks).ToLocalTime() : null;

        uint? Part(string name) => element?.Element(name)?.Value.Trim() is { } text
            && uint.TryParse(text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? text[2..] : text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value) ? value : null;
    }

    /// <summary>Fichier d'installation d'un support ouvert en dossier ; null s'il n'y en a pas.</summary>
    public static string? InstallFileOf(string folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        return Directory.Exists(folder)
            ? Directory.EnumerateDirectories(folder).Where(d => Path.GetFileName(d).Equals("sources", StringComparison.OrdinalIgnoreCase))
                .SelectMany(Directory.EnumerateFiles)
                .Where(f => InstallFiles.Contains(Path.GetFileName(f), StringComparer.OrdinalIgnoreCase))
                .MinBy(f => Array.FindIndex(InstallFiles, n => n.Equals(Path.GetFileName(f), StringComparison.OrdinalIgnoreCase)))
            : null;
    }

    private static Opened Open(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (Directory.Exists(path))
        {
            return new Opened(new FileSource(InstallFileOf(path) ?? throw new InvalidDataException("Ce dossier n'est pas un support de Windows : sources\\install.wim manque.")), null);
        }

        if (!Path.GetExtension(path).Equals(".iso", StringComparison.OrdinalIgnoreCase))
        {
            return new Opened(new FileSource(path), null);
        }

        var disc = DiscImage.Open(path);
        try
        {
            var stream = InstallFiles.Select(n => disc.OpenRead(@"sources\" + n)).FirstOrDefault(s => s is not null)
                ?? throw new InvalidDataException("Cette ISO n'est pas un support de Windows : sources\\install.wim manque.");
            return new Opened(new StreamSource(stream), disc);
        }
        catch
        {
            disc.Dispose();
            throw;
        }
    }

    private sealed class Opened(ImageSource source, DiscImage? disc) : IDisposable
    {
        public ImageSource Source { get; } = source;

        public void Dispose()
        {
            Source.Dispose();
            disc?.Dispose();
        }
    }

    private sealed class StreamSource(Stream stream) : ImageSource
    {
        private readonly Lock _lock = new();

        public override long Length => stream.Length;

        public override void Read(long offset, Span<byte> buffer)
        {
            Check(offset, buffer.Length);
            lock (_lock)
            {
                stream.Position = offset;
                stream.ReadExactly(buffer);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                stream.Dispose();
            }
        }
    }
}
