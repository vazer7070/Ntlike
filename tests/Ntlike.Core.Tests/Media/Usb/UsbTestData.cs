using System.Text;
using System.Text.Json;
using Ntlike.Core.Media.Usb;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Tests.Media.Usb;

/// <summary>Disques et fichiers d'essai.</summary>
internal static class UsbTestData
{
    public const long Gigabyte = 1024L * 1024 * 1024;

    public static UsbDisk Key(int number = 2, long size = 30 * Gigabyte) => new()
    {
        Number = number,
        Model = "SanDisk Ultra",
        SerialNumber = "4C530001",
        SizeBytes = size,
        Bus = UsbDiskBus.Usb,
        BusName = "USB",
        DevicePath = @"\\?\usbstor#disk&ven_sandisk&prod_ultra#4c530001&0#{53f56307-b6bf-11d0-94f2-00a0c91efb8b}",
        DiskId = "305419896",
        Partitions =
        [
            new UsbPartition { Number = 1, Letter = 'E', Label = "ANCIENNE", FileSystem = "FAT32", SizeBytes = size, FreeBytes = size / 2, AccessPaths = [@"E:\"] },
        ],
    };

    public static UsbKeyRequest Request(string source = @"C:\NTLike\Media", UsbKeyLayout layout = UsbKeyLayout.MbrFat32, UsbDisk? disk = null, string? label = "WIN11") => new()
    {
        Source = source,
        Disk = disk ?? Key(),
        Label = label,
        Layout = layout,
        Timestamp = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero),
    };

    /// <summary>Support d'installation dont install.wim a la taille indiquée.</summary>
    public static SizedFiles Media(long installSize, string install = "install.wim", string root = @"C:\NTLike\Media") => new SizedFiles()
        .Add(root + @"\bootmgr", 1000)
        .Add(root + @"\efi\boot\bootx64.efi", 1000)
        .Add(root + @"\sources\boot.wim", 500_000_000)
        .Add(root + @"\sources\" + install, installSize);

    /// <summary>Ligne écrite par <c>ListDisks.ps1</c> pour ce JSON.</summary>
    public static string Line(string json) => UsbDiskReader.ResultPrefix + Convert.ToBase64String(Encoding.UTF8.GetBytes(json));

    public static JsonElement Decode(string output) =>
        JsonDocument.Parse(Convert.FromBase64String(output.Split('\n').Single(l => l.StartsWith(UsbDiskReader.ResultPrefix, StringComparison.Ordinal))[UsbDiskReader.ResultPrefix.Length..].Trim())).RootElement;
}

/// <summary>Fichiers dont seuls le nom et la taille existent.</summary>
internal sealed class SizedFiles : IPlanInputs
{
    private readonly Dictionary<string, long> _sizes = new(StringComparer.OrdinalIgnoreCase);

    public SizedFiles Add(string path, long size)
    {
        _sizes[path] = size;
        return this;
    }

    public bool IsAvailable => true;

    public bool FileExists(string path) => _sizes.ContainsKey(path);

    public bool DirectoryExists(string path) => !FileExists(path) && EnumerateFiles(path, "*", true).Count > 0;

    public string? TryReadText(string path) => null;

    public byte[]? TryReadBytes(string path) => null;

    public long? GetFileSize(string path) => _sizes.TryGetValue(path, out var size) ? size : null;

    public IReadOnlyList<string> EnumerateFiles(string directory, string searchPattern, bool recurse) =>
        _sizes.Keys.Where(k => WinPath.IsUnder(k, directory)).ToList();
}
