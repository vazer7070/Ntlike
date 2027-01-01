using System.Globalization;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Installed;

/// <summary>Preset écrit d'après un Windows installé, avec ce qui n'a pas pu l'être.</summary>
public sealed record DraftResult(Preset Preset, IReadOnlyList<string> Notes)
{
    /// <summary>Le Windows installé est resté comme l'image d'origine.</summary>
    public bool IsEmpty => Preset is { Components: { RemoveAppx.Count: 0, RemoveCapabilities.Count: 0, DisableFeatures.Count: 0, RemoveSystemApps.Count: 0, RemoveTasks.Count: 0, DisableTasks.Count: 0, EnableTasks.Count: 0 }, Features: { EnableFeatures.Count: 0, AddCapabilities.Count: 0 }, Services: { Changes.Count: 0, Remove.Count: 0 }, Registry.Tweaks.Count: 0 };
}

/// <summary>
/// Reprend l'état d'un Windows installé dans un preset : ce qui a été retiré, activé et réglé depuis l'image d'origine, montée en lecture
/// seule. Rien n'est modifié.
/// </summary>
public sealed class InstalledDraft(IDismService dism, IImageInventory inventory, IRegistryEditor registry, IFileSystem files)
{
    /// <summary>Édition de l'image d'origine à comparer : <paramref name="index"/>, sinon la même que celle du Windows installé.</summary>
    /// <exception cref="InstalledHostException">Aucune image montable, ou édition absente.</exception>
    public async Task<(string File, int Index)> FindOriginalAsync(InstalledWindows windows, string path, int? index = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(windows);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var file = files.DirectoryExists(path)
            ? new[] { @"sources\install.wim", "install.wim" }.Select(n => WinPath.Combine(path, n)).FirstOrDefault(files.FileExists)
            : files.FileExists(path) && path.EndsWith(".wim", StringComparison.OrdinalIgnoreCase) ? path : null;
        if (file is null)
        {
            throw new InstalledHostException("Donnez un install.wim, ou le dossier d'un support qui en a un.", "Un .esd ne se monte pas : exportez-le d'abord en .wim.");
        }

        if (index is { } asked)
        {
            return (file, asked);
        }

        var images = await dism.GetImageInfoAsync(file, cancellationToken).ConfigureAwait(false);
        var details = new List<WimImageInfo>();
        foreach (var image in images)
        {
            details.Add(await dism.GetImageInfoAsync(file, image.Index, cancellationToken).ConfigureAwait(false));
        }

        return details.FirstOrDefault(i => string.Equals(i.EditionId, windows.EditionId, StringComparison.OrdinalIgnoreCase)) is { } found
            ? (file, found.Index)
            : throw new InstalledHostException($"Édition {windows.EditionId} absente de cette image.", "Elle contient : " + string.Join(", ", details.Select(i => i.EditionId).Distinct(StringComparer.OrdinalIgnoreCase)));
    }

    /// <summary>Compare <paramref name="windows"/> à l'image <paramref name="file"/>, montée le temps de la lecture.</summary>
    public async Task<DraftResult> ReadAsync(InstalledWindows windows, string file, int index, WorkspaceLayout layout, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(windows);
        ArgumentNullException.ThrowIfNull(layout);
        var info = await dism.GetImageInfoAsync(file, index, cancellationToken).ConfigureAwait(false);
        var mount = WinPath.Combine(layout.TempDirectory, "Installed", "origine");
        files.CreateDirectory(mount);
        await dism.MountAsync(file, index, mount, readOnly: true, progress, cancellationToken).ConfigureAwait(false);
        try
        {
            var before = await ReadStateAsync(mount, DismImageRef.Offline(mount), cancellationToken).ConfigureAwait(false);
            var now = await ReadStateAsync(windows.Root, windows.Online ? DismImageRef.Online : DismImageRef.Offline(windows.Root), cancellationToken).ConfigureAwait(false);
            var preset = new Preset { Name = windows.Computer.Length == 0 ? "Windows installé" : windows.Computer };
            Compare(preset, before, now);
            await AddTweaksAsync(preset, windows, mount, cancellationToken).ConfigureAwait(false);
            var notes = new List<string>();
            if (info.Build is { } build and > 0 && windows.Build != 0 && build != windows.Build)
            {
                notes.Add($"L'image est en {build.ToString(CultureInfo.InvariantCulture)}, Windows en {windows.Build.ToString(CultureInfo.InvariantCulture)} : des différences viennent de la version.");
            }

            notes.Add("Non repris : logiciels, pilotes, comptes, fichiers et réglages hors du catalogue.");
            return new DraftResult(preset, notes);
        }
        finally
        {
            await dism.UnmountAsync(mount, commit: false, cancellationToken: CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static void Compare(Preset preset, State before, State now)
    {
        preset.Components.RemoveAppx.AddRange(Missing(before.Apps, now.Apps));
        preset.Components.RemoveSystemApps.AddRange(Missing(before.SystemApps, now.SystemApps));
        preset.Components.RemoveCapabilities.AddRange(Missing(before.Capabilities, now.Capabilities));
        preset.Features.AddCapabilities.AddRange(Missing(now.Capabilities, before.Capabilities));

        // Une fonctionnalité absente de l'un des deux vient de sa version, pas d'un choix.
        preset.Components.DisableFeatures.AddRange(before.Features.Where(f => f.Value && now.Features.TryGetValue(f.Key, out var on) && !on).Select(f => f.Key).Order(StringComparer.OrdinalIgnoreCase));
        preset.Features.EnableFeatures.AddRange(before.Features.Where(f => !f.Value && now.Features.TryGetValue(f.Key, out var on) && on).Select(f => f.Key).Order(StringComparer.OrdinalIgnoreCase));

        // Windows change lui-même des modes de démarrage : seuls un arrêt et une remise en marche sont des choix.
        foreach (var (name, mode) in before.Services.OrderBy(s => s.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (!now.Services.TryGetValue(name, out var current))
            {
                preset.Services.Remove.Add(name);
            }
            else if (current != mode && (current == ServiceStartMode.Disabled || mode == ServiceStartMode.Disabled) && current is { } wanted)
            {
                preset.Services.Changes.Add(new ServiceChange { Name = name, StartMode = wanted });
            }
        }

        // Windows supprime lui-même ses tâches d'installation.
        preset.Components.RemoveTasks.AddRange(Missing(before.Tasks.Keys, now.Tasks.Keys).Where(t => !t.StartsWith(@"\Microsoft\Windows\Setup\", StringComparison.OrdinalIgnoreCase)));
        preset.Components.DisableTasks.AddRange(before.Tasks.Where(t => t.Value && now.Tasks.TryGetValue(t.Key, out var on) && !on).Select(t => t.Key).Order(StringComparer.OrdinalIgnoreCase));
        preset.Components.EnableTasks.AddRange(before.Tasks.Where(t => !t.Value && now.Tasks.TryGetValue(t.Key, out var on) && on).Select(t => t.Key).Order(StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>Réglages du catalogue que Windows a et que l'image n'avait pas.</summary>
    private async Task AddTweaksAsync(Preset preset, InstalledWindows windows, string mount, CancellationToken cancellationToken)
    {
        var info = windows.ToImageInfo();
        var here = new Dictionary<string, OfflineRegistryKey?>(StringComparer.OrdinalIgnoreCase);
        var original = new Dictionary<string, OfflineRegistryKey?>(StringComparer.OrdinalIgnoreCase);
        foreach (var tweak in TweakCatalog.Default.Entries)
        {
            var operations = tweak.Resolve(windows.Build == 0 ? null : windows.Build, info) is { IsApplicable: true } resolved ? resolved.Operations : [];
            if (operations.Count == 0)
            {
                continue;
            }

            if (await IsSetAsync(operations, windows.Root, here, windows.Online, cancellationToken).ConfigureAwait(false)
                && !await IsSetAsync(operations, mount, original, live: false, cancellationToken).ConfigureAwait(false))
            {
                preset.Registry.Tweaks.Add(tweak.Id);
            }
        }
    }

    private async Task<bool> IsSetAsync(IReadOnlyList<RegistryOperation> operations, string root, Dictionary<string, OfflineRegistryKey?> keys, bool live, CancellationToken cancellationToken)
    {
        var concerned = false;
        foreach (var operation in operations)
        {
            // Les réglages personnels d'un Windows démarré sont ceux du compte qui a lancé NTLike.
            if (live && operation.Key.StartsWith(@"HKCU\", StringComparison.OrdinalIgnoreCase))
            {
                if (operation.OnlyIfKeyExists && !registry.KeyExists(operation.Key))
                {
                    continue;
                }

                concerned = true;
                if (!IsSetLive(operation))
                {
                    return false;
                }

                continue;
            }

            if (!keys.TryGetValue(operation.Key, out var key))
            {
                key = keys[operation.Key] = await ReadKeyAsync(root, operation.Key, cancellationToken).ConfigureAwait(false);
            }

            if (operation.OnlyIfKeyExists && key is null)
            {
                continue;
            }

            concerned = true;
            var value = key?.Values.FirstOrDefault(v => string.Equals(v.Name ?? string.Empty, operation.Name ?? string.Empty, StringComparison.OrdinalIgnoreCase));
            var done = operation.Kind switch
            {
                RegistryOperationKind.SetValue => value is not null && value.Type == operation.Type && Same(operation, value.Data),
                RegistryOperationKind.DeleteValue => value is null,
                RegistryOperationKind.CreateKey => key is not null,
                _ => key is null,
            };
            if (!done)
            {
                return false;
            }
        }

        return concerned;
    }

    private bool IsSetLive(RegistryOperation operation) => operation.Kind switch
    {
        RegistryOperationKind.SetValue when operation.Type == RegistryValueType.DWord => registry.ReadDword(operation.Key, operation.Name ?? string.Empty) is { } number && Same(operation, number.ToString(CultureInfo.InvariantCulture)),
        RegistryOperationKind.SetValue when operation.Type is RegistryValueType.String or RegistryValueType.ExpandString => registry.ReadString(operation.Key, operation.Name ?? string.Empty) is { } text && Same(operation, text),
        RegistryOperationKind.DeleteValue => registry.ReadDword(operation.Key, operation.Name ?? string.Empty) is null && registry.ReadString(operation.Key, operation.Name ?? string.Empty) is null,
        RegistryOperationKind.CreateKey => registry.KeyExists(operation.Key),
        RegistryOperationKind.DeleteKey => !registry.KeyExists(operation.Key),
        _ => false,
    };

    private async Task<OfflineRegistryKey?> ReadKeyAsync(string root, string key, CancellationToken cancellationToken)
    {
        try
        {
            return await inventory.ReadRegistryKeyAsync(root, key, cancellationToken).ConfigureAwait(false);
        }
        catch (ArgumentException)
        {
            // Racine qu'aucune ruche ne porte.
            return null;
        }
    }

    private static bool Same(RegistryOperation operation, string data)
    {
        try
        {
            return RegistryValueEncoder.Encode(operation.Type, operation.Data).AsSpan().SequenceEqual(RegistryValueEncoder.Encode(operation.Type, data));
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static IEnumerable<string> Missing(IEnumerable<string> from, IEnumerable<string> than) =>
        from.Except(than, StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase);

    private async Task<State> ReadStateAsync(string root, DismImageRef image, CancellationToken cancellationToken)
    {
        var apps = await dism.GetProvisionedAppxAsync(image, cancellationToken).ConfigureAwait(false);
        var capabilities = await dism.GetCapabilitiesAsync(image, cancellationToken).ConfigureAwait(false);
        var features = await dism.GetFeaturesAsync(image, cancellationToken).ConfigureAwait(false);
        var services = await inventory.GetServicesAsync(root, cancellationToken).ConfigureAwait(false);
        var tasks = await inventory.GetTasksAsync(root, cancellationToken).ConfigureAwait(false);
        var system = await inventory.GetSystemAppsAsync(root, cancellationToken).ConfigureAwait(false);
        return new State(
            [.. apps.Select(a => a.DisplayName).Distinct(StringComparer.OrdinalIgnoreCase)],
            [.. system.Select(a => a.FolderName).Distinct(StringComparer.OrdinalIgnoreCase)],
            [.. capabilities.Where(c => c.State is InstallState.Installed or InstallState.InstallPending).Select(c => c.Name)],
            features.GroupBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().State is FeatureState.Enabled or FeatureState.EnablePending, StringComparer.OrdinalIgnoreCase),
            services.Where(s => !s.IsDriver && !IsUserCopy(s.Name)).GroupBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().StartMode, StringComparer.OrdinalIgnoreCase),
            tasks.GroupBy(t => t.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Enabled, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>« CDPUserSvc_5a3f1 » : copie d'un service pour une session.</summary>
    private static bool IsUserCopy(string name) =>
        name.LastIndexOf('_') is > 0 and var at && at < name.Length - 1 && name[(at + 1)..].All(char.IsAsciiHexDigitLower);

    private sealed record State(
        IReadOnlyList<string> Apps,
        IReadOnlyList<string> SystemApps,
        IReadOnlyList<string> Capabilities,
        Dictionary<string, bool> Features,
        Dictionary<string, ServiceStartMode?> Services,
        Dictionary<string, bool> Tasks);
}
