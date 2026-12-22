using System.Runtime.InteropServices;
using Ntlike.Platform.Windows;

namespace Ntlike.Core.Tests.Platform;

/// <summary>Hôte Windows simulé (fichiers, versions, registre HKLM) pour tester les décisions de localisation.</summary>
internal sealed class FakeHost
{
    public const string DefaultKitsRoot = @"C:\Program Files (x86)\Windows Kits\10\";
    public const string DefaultAdkRoot = DefaultKitsRoot + @"Assessment and Deployment Kit";

    private readonly HashSet<string> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _directories = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Version> _versions = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Dictionary<string, string>> _registry = new(StringComparer.OrdinalIgnoreCase);

    public string? SystemRoot { get; set; } = @"C:\Windows";

    public string? ProgramFilesX86 { get; set; } = @"C:\Program Files (x86)";

    public Architecture Architecture { get; set; } = Architecture.X64;

    public bool Is64BitProcess { get; set; } = true;

    /// <summary>Windows avec dism.exe, reg.exe, powershell.exe, djoin.exe, expand.exe et icacls.exe dans System32 (ou Sysnative).</summary>
    public static FakeHost WithSystemTools(string? dismVersion = "10.0.26100.1", string systemFolder = "System32")
    {
        var host = new FakeHost();
        host.File($@"C:\Windows\{systemFolder}\dism.exe", dismVersion)
            .File($@"C:\Windows\{systemFolder}\reg.exe")
            .File($@"C:\Windows\{systemFolder}\WindowsPowerShell\v1.0\powershell.exe")
            .File($@"C:\Windows\{systemFolder}\djoin.exe")
            .File($@"C:\Windows\{systemFolder}\expand.exe")
            .File($@"C:\Windows\{systemFolder}\icacls.exe")
            .File($@"C:\Windows\{systemFolder}\takeown.exe")
            .File($@"C:\Windows\{systemFolder}\cmd.exe");
        return host;
    }

    /// <summary>ADK sous <paramref name="kitsRoot"/> : DISM et oscdimg pour <paramref name="architectures"/>, module WinPE en option.</summary>
    public FakeHost WithAdk(
        string kitsRoot = DefaultKitsRoot,
        string? dismVersion = "10.0.26100.2454",
        bool dism = true,
        bool oscdimg = true,
        bool winPE = true,
        bool registry = true,
        string[]? architectures = null)
    {
        var root = kitsRoot.TrimEnd('\\') + @"\Assessment and Deployment Kit";
        Directory(root);
        var folders = architectures is null || architectures.Length == 0 ? new[] { "amd64" } : architectures;
        foreach (var folder in folders)
        {
            if (dism)
            {
                File($@"{root}\Deployment Tools\{folder}\DISM\dism.exe", dismVersion);
            }

            if (oscdimg)
            {
                File($@"{root}\Deployment Tools\{folder}\Oscdimg\oscdimg.exe");
            }

            if (winPE)
            {
                File($@"{root}\Windows Preinstallation Environment\{folder}\en-us\winpe.wim");
            }
        }

        if (registry)
        {
            Registry(AdkLocator.InstalledRootsKeyWow64, AdkLocator.KitsRootValueName, kitsRoot);
        }

        return this;
    }

    public FakeHost File(string path, string? version = null)
    {
        _files.Add(path);
        if (version is not null)
        {
            _versions[path] = Version.Parse(version);
        }

        var parent = Parent(path);
        if (parent is not null)
        {
            Directory(parent);
        }

        return this;
    }

    public FakeHost Directory(string path)
    {
        for (var current = Trim(path); current is not null; current = Parent(current))
        {
            _directories.Add(current);
        }

        return this;
    }

    public FakeHost Registry(string key, string name, string value)
    {
        if (!_registry.TryGetValue(key, out var values))
        {
            values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            _registry[key] = values;
        }

        values[name] = value;
        return this;
    }

    /// <summary>Entrée de désinstallation (DisplayName / DisplayVersion), vue 32 bits par défaut.</summary>
    public FakeHost Uninstall(string subKey, string displayName, string displayVersion, bool wow64 = true)
    {
        var key = (wow64
            ? @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\"
            : @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\") + subKey;
        return Registry(key, "DisplayName", displayName).Registry(key, "DisplayVersion", displayVersion);
    }

    public ToolProbe ToProbe() => new()
    {
        FileExists = path => _files.Contains(path),
        DirectoryExists = path => _directories.Contains(Trim(path)),
        GetFileVersion = path => _versions.TryGetValue(path, out var version) ? version : null,
        ReadMachineString = (key, name) =>
            _registry.TryGetValue(key, out var values) && values.TryGetValue(name, out var value) ? value : null,
        GetMachineSubKeyNames = key => _registry.Keys
            .Where(k => k.StartsWith(key + @"\", StringComparison.OrdinalIgnoreCase))
            .Select(k => k[(key.Length + 1)..].Split('\\')[0])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList(),
        SystemRoot = SystemRoot,
        ProgramFilesX86 = ProgramFilesX86,
        OSArchitecture = Architecture,
        Is64BitProcess = Is64BitProcess,
    };

    private static string Trim(string path) => path.Length > 3 ? path.TrimEnd('\\') : path;

    private static string? Parent(string path)
    {
        var trimmed = Trim(path);
        var index = trimmed.LastIndexOf('\\');
        if (trimmed.Length <= 3 || index <= 0)
        {
            return null;
        }

        // « C:\dossier » a pour parent « C:\ ».
        return index == 2 && trimmed[1] == ':' ? trimmed[..3] : trimmed[..index];
    }
}
