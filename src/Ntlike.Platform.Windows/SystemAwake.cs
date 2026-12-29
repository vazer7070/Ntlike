using System.Runtime.InteropServices;

namespace Ntlike.Platform.Windows;

/// <summary>Retarde la mise en veille de cet ordinateur pendant un long travail ; sans effet hors de Windows.</summary>
public static class SystemAwake
{
    private const uint SystemRequired = 0x00000001;

    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    /// <summary>Jusqu'à la libération du résultat ; l'écran peut s'éteindre.</summary>
    public static IDisposable Begin() => new Timer(static _ => KeepAwake(), null, TimeSpan.Zero, Interval);

    private static void KeepAwake()
    {
        if (OperatingSystem.IsWindows())
        {
            _ = SetThreadExecutionState(SystemRequired);
        }
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint SetThreadExecutionState(uint flags);
}
