using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;
using Ntlike.Core.Dism;
using Ntlike.Core.Registry;
using Ntlike.Core.Utilities;

namespace Ntlike.Platform.Windows.Mounts;

/// <summary>
/// Programmes qui tiennent un dossier de montage : ruches chargées, programmes lancés de ce dossier ou dont il est le dossier courant, puis fichiers
/// ouverts, demandés au Gestionnaire de redémarrage (<c>RmGetList</c>). Un dossier ouvert dans l'Explorateur n'est pas un fichier : il n'est pas trouvé.
/// </summary>
public sealed class WindowsMountHolders : IMountHolders
{
    /// <summary>Fichiers par demande : assez pour avancer, assez peu pour s'arrêter à temps.</summary>
    private const int BatchSize = 500;

    /// <summary>Sert l'image montée : il part avec le démontage, le fermer la rendrait illisible.</summary>
    private const string MountServer = "wimserv";

    public async Task<IReadOnlyList<MountHolder>> FindAsync(string mountDirectory, TimeSpan limit, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mountDirectory);
        if (!OperatingSystem.IsWindows() || limit <= TimeSpan.Zero)
        {
            return [];
        }

        var found = new ConcurrentDictionary<string, MountHolder>(StringComparer.OrdinalIgnoreCase);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var search = Task.Run(
            () =>
            {
                if (OperatingSystem.IsWindows())
                {
                    Search(mountDirectory, found, stop.Token);
                }
            },
            CancellationToken.None);
        try
        {
            await search.WaitAsync(limit, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            // Une demande à Windows ne s'interrompt pas : la recherche s'arrête après celle en cours.
        }

        await stop.CancelAsync().ConfigureAwait(false);
        return [.. found.Values.OrderBy(h => h.ProcessId is null).ThenBy(h => h.Name, StringComparer.OrdinalIgnoreCase).ThenBy(h => h.ProcessId)];
    }

    [SupportedOSPlatform("windows")]
    private static void Search(string mount, ConcurrentDictionary<string, MountHolder> found, CancellationToken token)
    {
        void Add(MountHolder holder) => found.TryAdd(holder.ProcessId?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? holder.Name, holder);

        foreach (var hive in LoadedHives(mount))
        {
            Add(new MountHolder(hive));
        }

        foreach (var holder in RunningFrom(mount, token))
        {
            Add(holder);
        }

        foreach (var batch in MountFiles.MostLikely(mount).Chunk(BatchSize).Concat(MountFiles.All(mount).Chunk(BatchSize)))
        {
            if (token.IsCancellationRequested)
            {
                return;
            }

            foreach (var process in Users(batch))
            {
                if (Named(process.ProcessId, process.Name) is { } holder)
                {
                    Add(holder);
                }
            }
        }
    }

    /// <summary>Racines des ruches chargées dont le fichier est sous le montage.</summary>
    [SupportedOSPlatform("windows")]
    private static List<string> LoadedHives(string mount)
    {
        try
        {
            using var list = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(OfflineHives.LoadedHivesKey[(OfflineHives.LoadedHivesKey.IndexOf('\\') + 1)..]);
            return list is null
                ? []
                : [.. list.GetValueNames()
                    .Where(name => list.GetValue(name) is string file && OfflineHives.IsLoadedFrom(file, mount))
                    .Select(name => name.Replace(@"\REGISTRY\MACHINE\", @"HKLM\", StringComparison.OrdinalIgnoreCase).Replace(@"\REGISTRY\USER\", @"HKU\", StringComparison.OrdinalIgnoreCase))];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return [];
        }
    }

    /// <summary>Processus dont le programme ou le dossier courant est sous le montage ; ceux qui ne se laissent pas lire sont passés.</summary>
    [SupportedOSPlatform("windows")]
    private static IEnumerable<MountHolder> RunningFrom(string mount, CancellationToken token)
    {
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                if (token.IsCancellationRequested)
                {
                    yield break;
                }

                if (new[] { ProcessFolder.ProgramOf(process.Id), ProcessFolder.CurrentOf(process.Id) }.Any(path => path is not null && IsInside(path, mount))
                    && Named(process.Id, null) is { } holder)
                {
                    yield return holder;
                }
            }
        }
    }

    internal static bool IsInside(string path, string mount) => WinPath.EqualsPath(path, mount) || WinPath.IsUnder(path, mount);

    /// <summary>Nom du programme ; null pour Windows lui-même et pour le service du montage.</summary>
    private static MountHolder? Named(int processId, string? description)
    {
        if (processId <= 4)
        {
            return null;
        }

        string? name = null;
        try
        {
            using var process = Process.GetProcessById(processId);
            name = process.ProcessName;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            // Fini entre-temps.
        }

        return string.Equals(name, MountServer, StringComparison.OrdinalIgnoreCase) ? null
            : name is not null ? new MountHolder(name + ".exe", processId)
            : string.IsNullOrWhiteSpace(description) ? null : new MountHolder(description, processId);
    }

    /// <summary>Processus qui ont l'un de ces fichiers ouvert ; une session par demande, pour que chacune reste courte.</summary>
    [SupportedOSPlatform("windows")]
    private static List<(int ProcessId, string Name)> Users(string[] files)
    {
        if (RmStartSession(out var session, 0, new char[SessionKeyLength + 1]) != 0)
        {
            return [];
        }

        try
        {
            if (RmRegisterResources(session, (uint)files.Length, files, 0, 0, 0, 0) != 0)
            {
                return [];
            }

            for (uint capacity = 16; ;)
            {
                var processes = new ProcessInfo[capacity];
                var count = capacity;
                var result = RmGetList(session, out var needed, ref count, processes, out _);
                if (result == ErrorMoreData && needed > capacity)
                {
                    capacity = needed + 4;
                    continue;
                }

                return result == 0 ? [.. processes.Take((int)count).Select(p => (p.ProcessId, p.AppName))] : [];
            }
        }
        finally
        {
            _ = RmEndSession(session);
        }
    }

    private const int SessionKeyLength = 32;
    private const int ErrorMoreData = 234;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessInfo
    {
        public int ProcessId;
        public uint StartTimeLow;
        public uint StartTimeHigh;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string AppName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string ServiceShortName;

        public int ApplicationType;
        public uint AppStatus;
        public uint SessionId;

        [MarshalAs(UnmanagedType.Bool)]
        public bool Restartable;
    }

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int RmStartSession(out uint session, int flags, [Out] char[] sessionKey);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int RmRegisterResources(uint session, uint fileCount, string[] files, uint applicationCount, nint applications, uint serviceCount, nint services);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int RmGetList(uint session, out uint needed, ref uint count, [In, Out] ProcessInfo[] processes, out uint rebootReasons);

    [DllImport("rstrtmgr.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int RmEndSession(uint session);
}
