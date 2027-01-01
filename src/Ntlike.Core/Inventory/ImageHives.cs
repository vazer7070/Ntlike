using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory.Hives;
using Ntlike.Core.Registry;

namespace Ntlike.Core.Inventory;

/// <summary>Ruches d'une image montée, ouvertes à la demande et fermées ensemble ; clés désignées « en ligne ».</summary>
/// <param name="files">Fichiers de l'image.</param>
/// <param name="copyOf">Copie d'une ruche que Windows utilise, ou null.</param>
/// <param name="turn">Attend la fin des commandes DISM sur la même image (<see cref="ImageTurn"/>) ; rendu quand les ruches sont fermées.</param>
internal sealed class ImageHives(ImageFileTree files, Func<string, string?>? copyOf = null, Func<IDisposable>? turn = null) : IDisposable
{
    /// <summary>Classes de l'utilisateur par défaut, le plus souvent absentes d'une image.</summary>
    private const string UserClassesPath = @"Users\Default\AppData\Local\Microsoft\Windows\UsrClass.dat";

    private const string CurrentControlSet = "CurrentControlSet";
    private const string LinkValue = "SymbolicLinkValue";
    private const string MachineLinkPrefix = @"\REGISTRY\MACHINE\";
    private const int MaxLinks = 8;

    private static readonly (string Name, OfflineHiveKind Kind)[] MachineHives =
    [
        ("COMPONENTS", OfflineHiveKind.Components),
        ("DRIVERS", OfflineHiveKind.Drivers),
        ("SAM", OfflineHiveKind.Sam),
        ("SECURITY", OfflineHiveKind.Security),
        ("SOFTWARE", OfflineHiveKind.Software),
        ("SYSTEM", OfflineHiveKind.System),
    ];

    private readonly Dictionary<string, RegistryHive> _open = new(StringComparer.OrdinalIgnoreCase);
    private IDisposable? _turn;
    private string? _controlSet;

    /// <summary>Jeu de contrôle démarré par l'image (<c>Select\Current</c>).</summary>
    public string ControlSet => _controlSet ??= ReadControlSet();

    /// <summary>Ouvre une ruche.</summary>
    /// <exception cref="FileNotFoundException">L'image n'a pas ce fichier.</exception>
    /// <exception cref="IOException">Ruche chargée dans un registre, donc verrouillée.</exception>
    public RegistryHive Open(OfflineHiveKind kind) =>
        TryOpen(OfflineHives.RelativeHivePath(kind)) ?? throw new FileNotFoundException($"Ruche introuvable dans l'image : {OfflineHives.RelativeHivePath(kind)}");

    public RegistryHive? TryOpen(OfflineHiveKind kind) => TryOpen(OfflineHives.RelativeHivePath(kind));

    /// <summary>Clé du jeu de contrôle courant (ex. <c>Services</c>) ; null si elle n'existe pas.</summary>
    public RegistryHiveKey? OpenControlSetKey(string path) => TryOpen(OfflineHiveKind.System)?.OpenKey(ControlSet + "\\" + path);

    /// <summary>Lit une clé « en ligne » ; null si elle n'existe pas dans l'image.</summary>
    public OfflineRegistryKey? Read(string key)
    {
        var parts = Split(key);
        if (parts.Count == 0)
        {
            return null;
        }

        var name = string.Join('\\', parts);
        switch (parts[0], parts.Count)
        {
            case ("HKLM", 1):
                return Container(name, MachineHives.Where(h => files.FindFile(OfflineHives.RelativeHivePath(h.Kind)) is not null).Select(h => h.Name));
            case ("HKU", 1):
                return Container(name, files.FindFile(OfflineHives.RelativeHivePath(OfflineHiveKind.Default)) is null ? [] : [".DEFAULT"]);
        }

        if (Locate(parts) is not { } found)
        {
            return null;
        }

        IEnumerable<string> children = found.EnumerateSubKeys().Select(k => k.Name);
        if (parts is ["HKLM", var hive] && hive.Equals("SYSTEM", StringComparison.OrdinalIgnoreCase))
        {
            children = children.Append(CurrentControlSet);
        }

        return new OfflineRegistryKey(
            name,
            [.. children.Order(StringComparer.OrdinalIgnoreCase)],
            [.. found.GetValues().OrderBy(v => v.Name is not null).ThenBy(v => v.Name, StringComparer.OrdinalIgnoreCase).Select(v => v.ToOfflineValue())]);
    }

    public void Dispose()
    {
        foreach (var hive in _open.Values)
        {
            hive.Dispose();
        }

        _open.Clear();
        _turn?.Dispose();
        _turn = null;
    }

    private static OfflineRegistryKey Container(string name, IEnumerable<string> children) => new(name, [.. children], []);

    /// <summary>Segments d'une clé, racine en forme courte ; <c>/</c> est un caractère ordinaire.</summary>
    private static List<string> Split(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var parts = key.Trim().Split('\\', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (parts.Count > 0)
        {
            parts[0] = parts[0].TrimEnd(':').ToUpperInvariant() switch
            {
                "HKEY_LOCAL_MACHINE" => "HKLM",
                "HKEY_CURRENT_USER" => "HKCU",
                "HKEY_CLASSES_ROOT" => "HKCR",
                "HKEY_USERS" => "HKU",
                var root => root,
            };
        }

        return parts;
    }

    private RegistryHiveKey? Locate(IReadOnlyList<string> parts)
    {
        var rest = parts.Skip(1).ToList();
        switch (parts[0])
        {
            case "HKLM":
                var hive = MachineHives.FirstOrDefault(h => h.Name.Equals(rest[0], StringComparison.OrdinalIgnoreCase));
                if (hive.Name is null)
                {
                    return null;
                }

                rest.RemoveAt(0);
                if (hive.Kind == OfflineHiveKind.System && rest.Count > 0 && rest[0].Equals(CurrentControlSet, StringComparison.OrdinalIgnoreCase))
                {
                    rest[0] = ControlSet;
                }

                return Follow(OfflineHives.RelativeHivePath(hive.Kind), rest);
            case "HKCR":
                return Follow(OfflineHives.RelativeHivePath(OfflineHiveKind.Software), ["Classes", .. rest]);
            case "HKCU" when rest.Count >= 2
                && rest[0].Equals("Software", StringComparison.OrdinalIgnoreCase)
                && rest[1].Equals("Classes", StringComparison.OrdinalIgnoreCase)
                && files.FindFile(UserClassesPath) is not null:
                return Follow(UserClassesPath, rest.Skip(2));
            case "HKCU":
                return Follow(OfflineHives.RelativeHivePath(OfflineHiveKind.DefaultUser), rest);
            case "HKU" when rest[0].Equals(".DEFAULT", StringComparison.OrdinalIgnoreCase) || rest[0].Equals("S-1-5-18", StringComparison.OrdinalIgnoreCase):
                return Follow(OfflineHives.RelativeHivePath(OfflineHiveKind.Default), rest.Skip(1));
            default:
                return null;
        }
    }

    /// <summary>Suit les liens internes du registre (ex. <c>WOW6432Node\Classes</c>) comme le fait un Windows démarré.</summary>
    private RegistryHiveKey? Follow(string hivePath, IEnumerable<string> path, int links = 0)
    {
        var key = TryOpen(hivePath)?.Root;
        var remaining = new Queue<string>(path);
        while (key is not null)
        {
            if (key.IsLink && links < MaxLinks && key.GetString(LinkValue) is { } target
                && target.StartsWith(MachineLinkPrefix, StringComparison.OrdinalIgnoreCase))
            {
                var parts = Split(@"HKLM\" + target[MachineLinkPrefix.Length..]);
                var hive = parts.Count > 1 ? MachineHives.FirstOrDefault(h => h.Name.Equals(parts[1], StringComparison.OrdinalIgnoreCase)) : default;
                return hive.Name is null
                    ? null
                    : Follow(
                        OfflineHives.RelativeHivePath(hive.Kind),
                        parts.Skip(2).Select((p, i) => i == 0 && p.Equals(CurrentControlSet, StringComparison.OrdinalIgnoreCase) ? ControlSet : p).Concat(remaining),
                        links + 1);
            }

            if (!remaining.TryDequeue(out var name))
            {
                return key;
            }

            key = key.OpenSubKey(name);
        }

        return null;
    }

    private RegistryHive? TryOpen(string relativePath)
    {
        if (_open.TryGetValue(relativePath, out var hive))
        {
            return hive;
        }

        if (files.FindFile(relativePath) is not { } file)
        {
            return null;
        }

        var copy = copyOf?.Invoke(relativePath);
        if (copy is null)
        {
            _turn ??= turn?.Invoke();
        }

        try
        {
            return _open[relativePath] = RegistryHive.Open(copy ?? file.FullName);
        }
        catch (IOException ex) when (ex is not (FileNotFoundException or DirectoryNotFoundException))
        {
            throw new IOException($"Ruche utilisée par un autre programme : {relativePath}", ex);
        }
        catch (InvalidDataException ex)
        {
            throw new InvalidDataException($"Ruche illisible : {relativePath}", ex);
        }
    }

    private string ReadControlSet()
    {
        var root = TryOpen(OfflineHiveKind.System)?.Root;
        var select = root?.OpenSubKey("Select");
        foreach (var value in new[] { "Current", "Default", "LastKnownGood" })
        {
            if (select?.GetNumber(value) is { } number and > 0 and < 1000)
            {
                var name = OfflineHives.ResolveControlSet(OfflineHives.ControlSetToken, (uint)number);
                if (root!.OpenSubKey(name) is not null)
                {
                    return name;
                }
            }
        }

        return "ControlSet001";
    }
}
