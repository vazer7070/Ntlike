using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Tests.Media;

/// <summary>Outils simulés : ADK présent (oscdimg) ou absent.</summary>
public sealed class FakeTools : IToolLocator
{
    public const string AdkOscdimg = @"C:\Program Files (x86)\Windows Kits\10\Assessment and Deployment Kit\Deployment Tools\amd64\Oscdimg\oscdimg.exe";

    public static FakeTools WithAdk { get; } = new() { OscdimgPath = AdkOscdimg };

    public static FakeTools WithoutAdk { get; } = new();

    public string DismPath { get; init; } = "dism.exe";

    public string RegPath { get; init; } = "reg.exe";

    public string PowerShellPath { get; init; } = "powershell.exe";

    public string? OscdimgPath { get; init; }

    public string? WinPEAddonPath { get; init; }
}

/// <summary>Entrées de plan dont seules les tailles de fichiers sont simulées (fichiers de plusieurs Go).</summary>
public sealed class SizedPlanInputs : IPlanInputs
{
    private readonly Dictionary<string, long> _sizes = new(StringComparer.OrdinalIgnoreCase);

    public SizedPlanInputs Add(string path, long size)
    {
        _sizes[WinPath.Normalize(path)] = size;
        return this;
    }

    public bool IsAvailable => true;

    public bool FileExists(string path) => _sizes.ContainsKey(WinPath.Normalize(path));

    public bool DirectoryExists(string path)
    {
        var prefix = WinPath.TrimTrailingSeparator(WinPath.Normalize(path)) + @"\";
        return _sizes.Keys.Any(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }

    public string? TryReadText(string path) => null;

    public byte[]? TryReadBytes(string path) => null;

    public long? GetFileSize(string path) => _sizes.TryGetValue(WinPath.Normalize(path), out var size) ? size : null;

    public IReadOnlyList<string> EnumerateFiles(string directory, string searchPattern, bool recurse) => [];
}

internal static class MediaTestData
{
    public static WimImageInfo Edition(ImageArchitecture architecture, int index = 1) => new()
    {
        Index = index,
        Name = "Windows 11 Pro",
        Architecture = architecture,
        Build = 26200,
    };

    /// <summary>Valeur d'une variable <c>$Nom = …</c> d'un script généré (ligne complète, sans le nom).</summary>
    public static string Variable(string script, string name)
    {
        var prefix = "$" + name + " = ";
        var line = script.Split("\r\n").FirstOrDefault(l => l.StartsWith(prefix, StringComparison.Ordinal));
        Assert.True(line is not null, $"Variable ${name} absente du script.");
        return line![prefix.Length..];
    }
}
